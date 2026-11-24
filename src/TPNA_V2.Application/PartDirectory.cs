using System.Collections.Immutable;

namespace TPNA_V2.Application;

/// <summary>
/// One per-part quantity override, as <c>--qty &lt;stem&gt;=&lt;n&gt;</c> spells it. The stem is the
/// file name without its extension, because that is how a STEP export names the design and the only
/// stable key a shop's folder gives us.
/// </summary>
public sealed record PartQuantity(string Stem, int Quantity);

/// <summary>
/// One part the run will ask recognition to measure: the discovered CAD file, the identity the
/// report and the plan use (its stem), and how many pieces the job needs.
/// </summary>
public sealed record SelectedPart(string Id, string Name, string Path, int Quantity);

/// <summary>
/// The parts directory <b>is</b> the part list.
///
/// <para><b>Why this replaced a CSV reader.</b> A shop exports STEP from SolidWorks; nobody there
/// hand-authors a <c>PartTable.csv</c>. The directory therefore defines what to nest, every
/// discovered file defaults to one piece, and the only remaining per-part input is a repeatable
/// <c>--qty</c> override. There is deliberately no fallback that keeps the CSV alive: a second input
/// path would be the one people actually use.</para>
///
/// <para><b>Recursive, ordinal-sorted.</b> Recursive because a SolidWorks export lands in a
/// <c>STEP/</c> subfolder of the part group (<c>TestFiles/&lt;group&gt;/STEP/*.step</c>) and that
/// layout must work as-is. Ordinal because the request order has to be reproducible on every
/// machine, or two runs of the same folder produce plans that cannot be compared.</para>
///
/// <para><b>Refusal over guessing.</b> A missing directory, an empty part list, and two files that
/// share a stem are all hard errors naming what is wrong. Each of them has a plausible-looking
/// fallback (nest nothing, pick one file) and each of those fallbacks produces a confident plan for
/// the wrong job.</para>
/// </summary>
public static class PartDirectory
{
    /// <summary>The extensions one <c>--format</c> names, without the leading dot.</summary>
    public static ImmutableArray<string> ExtensionsFor(string format) =>
        format.Equals("IGES", StringComparison.OrdinalIgnoreCase)
            ? ImmutableArray.Create(".igs", ".iges")
            : ImmutableArray.Create(".step", ".stp");

    /// <summary>
    /// Every part file under <paramref name="partsDirectory"/>, absolute and ordinal-sorted.
    /// </summary>
    /// <exception cref="DirectoryNotFoundException">The directory does not exist.</exception>
    /// <exception cref="InvalidOperationException">
    /// No part matched the format, or two files share a stem (an ambiguous <c>--qty</c> key).
    /// </exception>
    public static IReadOnlyList<string> Discover(string partsDirectory, string format)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(partsDirectory);
        if (!Directory.Exists(partsDirectory))
        {
            throw new DirectoryNotFoundException($"parts directory not found: {partsDirectory}");
        }

        ImmutableArray<string> extensions = ExtensionsFor(format);
        List<string> found = Directory
            .EnumerateFiles(partsDirectory, "*", SearchOption.AllDirectories)
            .Where(path => extensions.Contains(
                Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            .Select(Path.GetFullPath)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToList();

        if (found.Count == 0)
        {
            throw new InvalidOperationException(
                $"no {format.ToUpperInvariant()} part found under '{partsDirectory}' " +
                $"(looked for {string.Join(", ", extensions)}); an empty part list is not a job");
        }

        // A stem is the --qty key and the plan's definition id. Two files behind one stem make that
        // key ambiguous, so the operator has to resolve it in the folder, not in a flag.
        List<string> duplicates = found
            .GroupBy(Path.GetFileNameWithoutExtension, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => $"{group.Key} ({string.Join(", ", group.Select(Path.GetFileName))})")
            .ToList();

        if (duplicates.Count > 0)
        {
            throw new InvalidOperationException(
                $"two part files share a stem under '{partsDirectory}': " +
                $"{string.Join("; ", duplicates)} — --qty addresses a part by its stem, so the " +
                "folder must not contain two files with the same name");
        }

        return found;
    }

    /// <summary>
    /// Validates an explicit selection of part files (e.g. from the Import Parts dialog, which may
    /// pick a subset of one folder or span several folders). Preserves the caller's order, resolves
    /// full paths, refuses an empty list or any missing file by name, and applies the same
    /// duplicate-stem refusal as <see cref="Discover"/> so <see cref="Select"/> stays unambiguous.
    /// </summary>
    public static IReadOnlyList<string> FromFiles(ImmutableArray<string> partFiles)
    {
        if (partFiles.IsDefaultOrEmpty)
        {
            throw new InvalidOperationException(
                "no part files were selected; an empty part list is not a job");
        }

        var resolved = new List<string>(partFiles.Length);
        foreach (string raw in partFiles)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                throw new ArgumentException("part file path must not be blank.", nameof(partFiles));
            }

            string full = Path.GetFullPath(raw);
            if (!File.Exists(full))
            {
                throw new FileNotFoundException($"part file not found: {full}", full);
            }

            resolved.Add(full);
        }

        List<string> duplicates = resolved
            .GroupBy(Path.GetFileNameWithoutExtension, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => $"{group.Key} ({string.Join(", ", group.Select(Path.GetFileName))})")
            .ToList();

        if (duplicates.Count > 0)
        {
            throw new InvalidOperationException(
                $"two selected part files share a stem: {string.Join("; ", duplicates)} — " +
                "each part is addressed by its file name without extension, so selected files must have unique names");
        }

        return resolved;
    }

    /// <summary>
    /// The discovered files with their quantities: one piece each unless
    /// <paramref name="quantities"/> overrides it, and no part at all when the override is
    /// <c>0</c> (locked decision D-F: a zero quantity SKIPS the part, it does not delete it).
    /// </summary>
    /// <exception cref="ArgumentException">
    /// A quantity names a stem that was not discovered, or the same stem is declared twice.
    /// </exception>
    /// <exception cref="InvalidOperationException">Every discovered part was skipped.</exception>
    public static IReadOnlyList<SelectedPart> Select(
        IReadOnlyList<string> discoveredPaths, ImmutableArray<PartQuantity> quantities)
    {
        ArgumentNullException.ThrowIfNull(discoveredPaths);

        // Stems match case-INSENSITIVELY, the same rule the deleted resolver applied to a cutting
        // list's file name: a shop types `--qty p1=6` for `P1.step` and means the same part. The
        // duplicate-stem refusal in Discover means two case variants cannot both exist, so this
        // cannot make an ambiguous key resolvable.
        Dictionary<string, int> byStem = new(StringComparer.OrdinalIgnoreCase);
        if (!quantities.IsDefaultOrEmpty)
        {
            foreach (PartQuantity quantity in quantities)
            {
                if (!byStem.TryAdd(quantity.Stem, quantity.Quantity))
                {
                    throw new ArgumentException(
                        $"--qty '{quantity.Stem}' is declared more than once; give one number per part",
                        nameof(quantities));
                }
            }
        }

        // The identity a --qty names must exist. Silently ignoring an unmatched stem nests the part
        // once while the operator reads their own command line and believes otherwise.
        HashSet<string> discovered = discoveredPaths
            .Select(Path.GetFileNameWithoutExtension)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        List<string> unknown = byStem.Keys
            .Where(stem => !discovered.Contains(stem))
            .OrderBy(stem => stem, StringComparer.Ordinal)
            .ToList();

        if (unknown.Count > 0)
        {
            throw new ArgumentException(
                $"--qty names {string.Join(", ", unknown.Select(stem => $"'{stem}'"))} but no such part " +
                $"was found under the parts directory (found: " +
                $"{string.Join(", ", discovered.OrderBy(s => s, StringComparer.Ordinal))})",
                nameof(quantities));
        }

        var selected = new List<SelectedPart>(discoveredPaths.Count);
        var skipped = new List<string>();

        foreach (string path in discoveredPaths)
        {
            string stem = Path.GetFileNameWithoutExtension(path);
            int quantity = byStem.TryGetValue(stem, out int declared) ? declared : 1;

            if (quantity == 0)
            {
                // Discovered, not requested. Kept out of the list rather than carried at 0: the
                // recognition batch never sees it, so nothing downstream can nest it by accident.
                skipped.Add(stem);
                continue;
            }

            selected.Add(new SelectedPart(stem, stem, path, quantity));
        }

        if (selected.Count == 0)
        {
            throw new InvalidOperationException(
                $"every discovered part was skipped by --qty 0 ({string.Join(", ", skipped)}); " +
                "there is nothing to nest");
        }

        return selected;
    }
}
