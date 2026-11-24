using System.Collections.Immutable;
using TPNA_V2.Application;

namespace TPNA_V2.Cli.Tests;

/// <summary>
/// Directory discovery and quantity selection — the replacement for the cutting list.
///
/// <para><b>Why these tests exist.</b> A shop exports STEP from SolidWorks; nobody hand-authors a
/// CSV. So the parts directory itself is the part list, and the only per-part input left is a
/// quantity override. Both halves are easy to get subtly wrong in ways an end-to-end run would
/// still call a success: a non-recursive search silently drops the parts in a <c>STEP/</c>
/// subfolder, and a dropped zero-filter silently nests a part the operator skipped.</para>
///
/// <para>The fixture directories are the REAL ones under <c>TestFiles/</c>, read-only. Their file
/// counts are a property of the approved fixtures, not of this test's own scratch data — a
/// discovery bug that invented files could otherwise pass against a hand-made directory.</para>
/// </summary>
public class PartDirectoryTests : IDisposable
{
    private readonly string _scratch =
        Directory.CreateTempSubdirectory("tpna-partdir-").FullName;

    public void Dispose()
    {
        if (Directory.Exists(_scratch))
        {
            Directory.Delete(_scratch, recursive: true);
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TPNA_V2.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("TPNA_V2.sln not found");
    }

    private static string Fixture(params string[] parts) =>
        Path.Combine(new[] { RepoRoot(), "TestFiles" }.Concat(parts).ToArray());

    private string Touch(string relativePath)
    {
        string path = Path.Combine(_scratch, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "ISO-10303-21;");
        return path;
    }

    // ---------------------------------------------------------------- discovery

    /// <summary>
    /// The approved square-tube fixture has seven STEP parts, one per <c>P&lt;n&gt;</c> prefix. The
    /// discovery must find ALL of them — this is the count the deleted CSV carried in its rows.
    /// </summary>
    [Fact]
    public void Discovery_finds_every_STEP_file_of_the_square_tube_fixture()
    {
        IReadOnlyList<string> found = PartDirectory.Discover(
            Fixture("40x40x4SquareTubeWorkbenchChasisParts", "naming", "STEP"), "STEP");

        Assert.Equal(7, found.Count);
        Assert.All(found, path => Assert.Equal(".step", Path.GetExtension(path), ignoreCase: true));
    }

    /// <summary>
    /// The U fixture keeps its parts in <c>STEP/</c> under the group folder, which is exactly the
    /// layout a shop's export produces. <b>Recursive</b> discovery is what makes the directory the
    /// part list; a top-directory-only search would find nothing here.
    /// </summary>
    [Fact]
    public void Discovery_is_recursive_so_a_nested_STEP_folder_is_still_a_part_list()
    {
        IReadOnlyList<string> found = PartDirectory.Discover(Fixture("U profile - 80x8"), "STEP");

        Assert.Equal(4, found.Count);
        Assert.All(found, path => Assert.Contains(
            Path.Combine("U profile - 80x8", "STEP"), path, StringComparison.Ordinal));
    }

    /// <summary>
    /// Ordinal order for determinism: the same directory must produce the same request order on
    /// every machine, or a plan cannot be reproduced or compared.
    ///
    /// <para>The names are chosen to distinguish ORDINAL from a natural or culture sort: ordinal
    /// puts <c>P10</c> before <c>P2</c>. They are also created in reverse so directory enumeration
    /// order cannot produce this sequence by accident.</para>
    /// </summary>
    [Fact]
    public void Discovery_is_ordinal_sorted_regardless_of_directory_enumeration_order()
    {
        Touch("P2.step");
        Touch("P10.step");
        Touch("P1.stp");

        IReadOnlyList<string> found = PartDirectory.Discover(_scratch, "STEP");

        Assert.Equal(
            new[] { "P1.stp", "P10.step", "P2.step" },
            found.Select(Path.GetFileName).ToArray());
        Assert.Equal(found.OrderBy(p => p, StringComparer.Ordinal), found);
    }

    /// <summary>
    /// <c>--format IGES</c> selects the IGES extension set, and nothing from the STEP set leaks in.
    /// The brief states <c>*.igs;*.iges</c>; both forms are real exports.
    /// </summary>
    [Fact]
    public void Discovery_under_IGES_finds_igs_and_iges_and_never_a_step_file()
    {
        Touch("p1.igs");
        Touch("P2.IGES");
        Touch("p3.iges");
        Touch("p4.step");

        IReadOnlyList<string> found = PartDirectory.Discover(_scratch, "IGES");

        Assert.Equal(
            new[] { "P2.IGES", "p1.igs", "p3.iges" },
            found.Select(Path.GetFileName).ToArray());
    }

    [Fact]
    public void A_missing_parts_directory_is_refused_by_name()
    {
        string missing = Path.Combine(_scratch, "no-such-folder");

        DirectoryNotFoundException error = Assert.Throws<DirectoryNotFoundException>(
            () => PartDirectory.Discover(missing, "STEP"));

        Assert.Contains(missing, error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// An empty part list must be a refusal, never a successful zero-stock plan: the report for the
    /// two is otherwise indistinguishable to an operator.
    /// </summary>
    [Fact]
    public void A_directory_with_no_matching_part_is_refused_by_name_and_format()
    {
        File.WriteAllText(Path.Combine(_scratch, "readme.txt"), "nothing here");

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => PartDirectory.Discover(_scratch, "STEP"));

        Assert.Contains(_scratch, error.Message, StringComparison.Ordinal);
        Assert.Contains("STEP", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Two files with the same stem are an ambiguity the operator must resolve. A stem is the key
    /// <c>--qty</c> overrides, so guessing one of the two would put the quantity on the wrong file.
    /// </summary>
    [Fact]
    public void Two_files_with_the_same_stem_are_refused_rather_than_guessed()
    {
        Touch("P1.step");
        Touch("P1.stp");

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => PartDirectory.Discover(_scratch, "STEP"));

        Assert.Contains("P1", error.Message, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- selection

    private static ImmutableArray<PartQuantity> Quantities(params (string Stem, int Quantity)[] values) =>
        values.Select(v => new PartQuantity(v.Stem, v.Quantity)).ToImmutableArray();

    /// <summary>
    /// The whole point of removing the CSV: a discovered file needs no quantity row, it is
    /// requested once.
    /// </summary>
    [Fact]
    public void Every_discovered_part_defaults_to_one_piece()
    {
        Touch("P1.step");
        Touch("P2.step");
        IReadOnlyList<string> discovered = PartDirectory.Discover(_scratch, "STEP");

        IReadOnlyList<SelectedPart> selected =
            PartDirectory.Select(discovered, default(ImmutableArray<PartQuantity>));

        Assert.Equal(2, selected.Count);
        Assert.All(selected, part => Assert.Equal(1, part.Quantity));
        Assert.Equal(new[] { "P1", "P2" }, selected.Select(p => p.Id).ToArray());
    }

    [Fact]
    public void A_quantity_override_applies_to_its_stem_and_leaves_the_others_at_one()
    {
        Touch("P1.step");
        Touch("P2.step");
        IReadOnlyList<string> discovered = PartDirectory.Discover(_scratch, "STEP");

        IReadOnlyList<SelectedPart> selected =
            PartDirectory.Select(discovered, Quantities(("P1", 6)));

        Assert.Equal(6, selected.Single(p => p.Id == "P1").Quantity);
        Assert.Equal(1, selected.Single(p => p.Id == "P2").Quantity);
    }

    /// <summary>
    /// <c>0</c> means SKIP (locked decision D-F): the part stays discovered but is not requested, so
    /// it appears in neither the recognition batch nor the plan.
    /// </summary>
    [Fact]
    public void A_zero_quantity_part_is_discovered_but_not_requested()
    {
        Touch("P1.step");
        Touch("P2.step");
        IReadOnlyList<string> discovered = PartDirectory.Discover(_scratch, "STEP");
        Assert.Equal(2, discovered.Count);

        IReadOnlyList<SelectedPart> selected =
            PartDirectory.Select(discovered, Quantities(("P1", 0)));

        Assert.Single(selected);
        Assert.Equal("P2", selected[0].Id);
    }

    /// <summary>
    /// A skip that skips EVERYTHING leaves no job. Refusing is the honest answer — a zero-part run
    /// otherwise reports success with nothing in it.
    /// </summary>
    [Fact]
    public void Skipping_every_part_is_refused_rather_than_nesting_nothing()
    {
        Touch("P1.step");
        IReadOnlyList<string> discovered = PartDirectory.Discover(_scratch, "STEP");

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => PartDirectory.Select(discovered, Quantities(("P1", 0))));

        Assert.Contains("P1", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A quantity for a stem nobody discovered is a typo, not a no-op. Accepting it silently means
    /// the part nests once while the operator believes it nests six times.
    /// </summary>
    [Fact]
    public void A_quantity_for_an_undiscovered_part_is_refused_by_name()
    {
        Touch("P1.step");
        IReadOnlyList<string> discovered = PartDirectory.Discover(_scratch, "STEP");

        ArgumentException error = Assert.Throws<ArgumentException>(
            () => PartDirectory.Select(discovered, Quantities(("TYPO", 6))));

        Assert.Contains("TYPO", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_same_stem_declared_twice_is_refused_rather_than_resolved_by_order()
    {
        Touch("P1.step");
        IReadOnlyList<string> discovered = PartDirectory.Discover(_scratch, "STEP");

        ArgumentException error = Assert.Throws<ArgumentException>(
            () => PartDirectory.Select(discovered, Quantities(("P1", 2), ("P1", 6))));

        Assert.Contains("P1", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A quantity override applies case-insensitively, matching how the deleted resolver matched a
    /// cutting list's file name. A shop typing <c>--qty p1=6</c> for <c>P1.step</c> means the part.
    /// </summary>
    [Fact]
    public void A_quantity_override_matches_its_stem_ignoring_case()
    {
        Touch("P1.step");
        IReadOnlyList<string> discovered = PartDirectory.Discover(_scratch, "STEP");

        IReadOnlyList<SelectedPart> selected =
            PartDirectory.Select(discovered, Quantities(("p1", 6)));

        Assert.Equal(6, Assert.Single(selected).Quantity);
    }

    /// <summary>
    /// The part's identity is its stem, exactly as the CLI spells it — which is also what
    /// <c>--qty</c> addresses and what the report names.
    /// </summary>
    [Fact]
    public void The_part_id_and_name_are_the_file_stem_and_the_path_is_the_discovered_file()
    {
        string path = Touch("P1-C channel 80 X 8 x 860.step");
        IReadOnlyList<string> discovered = PartDirectory.Discover(_scratch, "STEP");

        SelectedPart part = PartDirectory
            .Select(discovered, default(ImmutableArray<PartQuantity>))
            .Single();

        Assert.Equal(path, part.Path);
        Assert.Equal("P1-C channel 80 X 8 x 860", part.Id);
        Assert.Equal("P1-C channel 80 X 8 x 860", part.Name);
    }

    // ---------------------------------------------------------------- explicit file list (Route 2)

    [Fact]
    public void Explicit_files_preserve_order_across_multiple_folders()
    {
        string first = Touch(Path.Combine("dirB", "P2.step"));
        string second = Touch(Path.Combine("dirA", "P1.step"));
        string third = Touch(Path.Combine("dirC", "P3.igs"));

        IReadOnlyList<string> resolved = PartDirectory.FromFiles(
            ImmutableArray.Create(first, second, third));

        Assert.Equal(new[] { first, second, third }, resolved);
    }

    [Fact]
    public void An_empty_explicit_file_list_is_refused()
    {
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => PartDirectory.FromFiles(ImmutableArray<string>.Empty));

        Assert.Contains("empty", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_missing_explicit_file_is_refused_by_name()
    {
        string missing = Path.Combine(_scratch, "ghost.step");

        FileNotFoundException error = Assert.Throws<FileNotFoundException>(
            () => PartDirectory.FromFiles(ImmutableArray.Create(missing)));

        Assert.Contains("ghost.step", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_explicit_files_with_the_same_stem_across_folders_are_refused()
    {
        string a = Touch(Path.Combine("dirA", "P1.step"));
        string b = Touch(Path.Combine("dirB", "p1.stp"));

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => PartDirectory.FromFiles(ImmutableArray.Create(a, b)));

        Assert.Contains("P1", error.Message, StringComparison.OrdinalIgnoreCase);
    }
}
