using System.Collections.Immutable;
using TPNA_V2.Application;
using TPNA_V2.Recognition.Isolation;

namespace TPNA_V2.Cli.Tests;

/// <summary>
/// WIRING, not logic. <see cref="PartDirectory.Discover"/> and <see cref="PartDirectory.Select"/> are
/// covered on their own; this file exists because three earlier phases on this project shipped a
/// correct function behind a call site that never used it while every suite stayed green.
///
/// <para><b>How a real run is reached without a CAD worker.</b> The runner's contract is that
/// recognition failures are reported, not thrown: a missing executable yields one
/// <see cref="RecognitionOutcome"/> per input with no definition. So a run against a bogus worker
/// still produces a <see cref="PrototypeResult"/> whose <c>Definitions</c> carry exactly the parts
/// the discovery selected, with the quantities the override declared — which is precisely what
/// would silently regress if <see cref="PrototypeRunner"/> stopped consuming
/// <see cref="PrototypeOptions.Quantities"/>.</para>
/// </summary>
public class PartSelectionWiringTests : IDisposable
{
    private readonly string _directory =
        Directory.CreateTempSubdirectory("tpna-selection-").FullName;

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private string Touch(string fileName)
    {
        string path = Path.Combine(_directory, fileName);
        File.WriteAllText(path, "ISO-10303-21;");
        return path;
    }

    private PrototypeOptions Options(ImmutableArray<PartQuantity> quantities) => new(
        PartsDirectory: _directory,
        StockLengthMm: 6000,
        StartGapMm: 0,
        InterPartGapMm: 3,
        RightClampDeadzoneMm: 0,
        Strategy: "best-fit",
        Format: "STEP",
        // Absent on purpose: the worker start fails, and every part comes back as a review row.
        WorkerPath: Path.Combine(_directory, "no-worker.exe"),
        Timeout: TimeSpan.FromSeconds(5),
        OutputDirectory: Path.Combine(_directory, "out"),
        Quantities: quantities);

    // ---------------------------------------------------------------- 1. discovery count

    /// <summary>
    /// The directory alone defines the part list. Three files must reach recognition as three
    /// inputs — with no quantity flag anywhere — which is the whole replacement for a CSV row per
    /// part.
    /// </summary>
    [Fact]
    public async Task Every_discovered_file_reaches_the_run_once_with_no_quantity_flags()
    {
        Touch("P1.step");
        Touch("P2.step");
        Touch("P3.step");

        PrototypeResult result = await PrototypeRunner.RunAsync(
            Options(default(ImmutableArray<PartQuantity>)), CancellationToken.None);

        Assert.Equal(3, result.Definitions.Length);
        Assert.Equal(
            new[] { "P1", "P2", "P3" },
            result.Definitions.Select(d => d.DefinitionId).OrderBy(id => id, StringComparer.Ordinal).ToArray());
        Assert.All(result.Definitions, d => Assert.Equal(1, d.Quantity));
    }

    // ---------------------------------------------------------------- 2. override applies

    /// <summary>
    /// An override written as <c>--qty P1=6</c> must survive parsing, the options record, and the
    /// runner's own selection. This is the seam that can be dead while every pure-function test
    /// stays green.
    /// </summary>
    [Fact]
    public async Task An_explicit_quantity_reaches_the_definition_report()
    {
        Touch("P1.step");
        Touch("P2.step");

        PrototypeResult result = await PrototypeRunner.RunAsync(
            Options(ImmutableArray.Create(new PartQuantity("P1", 6))),
            CancellationToken.None);

        Assert.Equal(6, result.Definitions.Single(d => d.DefinitionId == "P1").Quantity);
        Assert.Equal(1, result.Definitions.Single(d => d.DefinitionId == "P2").Quantity);
    }

    // ---------------------------------------------------------------- 3. zero skips

    /// <summary>
    /// <c>--qty 0</c> must remove the part from the RUN, not merely from the selection list. A zero
    /// carried through to recognition would show up here as a fourth definition with quantity 0 —
    /// which nests, nests nothing, and reports a part that was never requested.
    /// </summary>
    [Fact]
    public async Task A_zero_quantity_part_is_not_requested_by_the_runner()
    {
        Touch("P1.step");
        Touch("P2.step");

        PrototypeResult result = await PrototypeRunner.RunAsync(
            Options(ImmutableArray.Create(new PartQuantity("P1", 0))),
            CancellationToken.None);

        Assert.Single(result.Definitions);
        Assert.Equal("P2", result.Definitions[0].DefinitionId);
        Assert.DoesNotContain(result.Definitions, d => d.DefinitionId == "P1");
    }

    // ---------------------------------------------------------------- 4. discovery is the list

    /// <summary>
    /// A non-part file in the folder must not become a definition. The discovery is what decides,
    /// so a stray <c>notes.txt</c> cannot reach the worker as a "part".
    /// </summary>
    [Fact]
    public async Task A_non_part_file_in_the_parts_directory_is_never_requested()
    {
        Touch("P1.step");
        File.WriteAllText(Path.Combine(_directory, "notes.txt"), "not a part");

        PrototypeResult result = await PrototypeRunner.RunAsync(
            Options(default(ImmutableArray<PartQuantity>)), CancellationToken.None);

        Assert.Single(result.Definitions);
        Assert.Equal("P1", result.Definitions[0].DefinitionId);
    }

    // ---------------------------------------------------------------- 5. explicit PartFiles (Route 2)

    /// <summary>
    /// When the Import dialog picks a subset of files across multiple folders, the runner must
    /// request ONLY those explicit files (with their quantities, omitting qty 0) and must NEVER
    /// sweep sibling files from the same directories.
    /// </summary>
    [Fact]
    public async Task Explicit_part_files_span_folders_ignore_unpicked_siblings_and_honour_quantities()
    {
        string folderA = Path.Combine(_directory, "folderA");
        string folderB = Path.Combine(_directory, "folderB");
        Directory.CreateDirectory(folderA);
        Directory.CreateDirectory(folderB);

        string partA = Path.Combine(folderA, "A.step");
        string unpicked = Path.Combine(folderA, "Unpicked.step");
        string partB = Path.Combine(folderB, "B.step");
        string skippedC = Path.Combine(folderB, "C.step");

        File.WriteAllText(partA, "ISO-10303-21;");
        File.WriteAllText(unpicked, "ISO-10303-21;");
        File.WriteAllText(partB, "ISO-10303-21;");
        File.WriteAllText(skippedC, "ISO-10303-21;");

        PrototypeOptions options = new(
            PartsDirectory: string.Empty,
            StockLengthMm: 6000,
            StartGapMm: 0,
            InterPartGapMm: 3,
            RightClampDeadzoneMm: 0,
            Strategy: "best-fit",
            Format: "STEP",
            WorkerPath: Path.Combine(_directory, "no-worker.exe"),
            Timeout: TimeSpan.FromSeconds(5),
            OutputDirectory: Path.Combine(_directory, "out"),
            Quantities: ImmutableArray.Create(
                new PartQuantity("A", 3),
                new PartQuantity("B", 1),
                new PartQuantity("C", 0)),
            PartFiles: ImmutableArray.Create(partA, partB, skippedC));

        PrototypeResult result = await PrototypeRunner.RunAsync(options, CancellationToken.None);

        Assert.Equal(2, result.Definitions.Length);
        Assert.Equal(3, result.Definitions.Single(d => d.DefinitionId == "A").Quantity);
        Assert.Equal(1, result.Definitions.Single(d => d.DefinitionId == "B").Quantity);
        Assert.DoesNotContain(result.Definitions, d => d.DefinitionId == "C");
        Assert.DoesNotContain(result.Definitions, d => d.DefinitionId == "Unpicked");
    }
}
