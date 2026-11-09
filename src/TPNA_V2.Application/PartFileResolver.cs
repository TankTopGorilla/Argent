namespace TPNA_V2.Application;

/// <summary>
/// Resolves a cutting-list file name to the actual CAD file. Matching is by STEM
/// (extension ignored, case-insensitive), because the cutting list references the CAD
/// authoring file while the fixtures are STEP/IGES exports of it.
/// </summary>
public static class PartFileResolver
{
    public static string Resolve(string partsDirectory, string cuttingListFileName, string format)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(partsDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(cuttingListFileName);
        if (!Directory.Exists(partsDirectory))
            throw new DirectoryNotFoundException($"parts directory not found: {partsDirectory}");

        string[] extensions = format.Equals("IGES", StringComparison.OrdinalIgnoreCase)
            ? new[] { ".igs", ".iges" }
            : new[] { ".step", ".stp" };

        string stem = Path.GetFileNameWithoutExtension(cuttingListFileName);
        List<string> candidates = Directory
            .EnumerateFiles(partsDirectory, "*", SearchOption.AllDirectories)
            .Where(p => extensions.Contains(Path.GetExtension(p), StringComparer.OrdinalIgnoreCase))
            .Where(p => string.Equals(Path.GetFileNameWithoutExtension(p), stem, StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();

        return candidates.Count switch
        {
            1 => candidates[0],
            0 => throw new FileNotFoundException(
                $"no {format} file for cutting-list row '{cuttingListFileName}' (stem '{stem}') under '{partsDirectory}'"),
            _ => throw new InvalidOperationException(
                $"ambiguous {format} files for '{cuttingListFileName}': {string.Join(", ", candidates)}"),
        };
    }
}
