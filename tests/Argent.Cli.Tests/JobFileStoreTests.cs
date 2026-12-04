using System.Collections.Immutable;
using System.Text;
using Argent.Application;
using Argent.Domain;

namespace Argent.Cli.Tests;

public class JobFileStoreTests
{
    private static string NewTempDirectory() =>
        Path.Combine(Path.GetTempPath(), "argent-jobfile-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Save_and_load_round_trips_parts_multi_length_rack_and_multiplier()
    {
        string directory = NewTempDirectory();
        string path = Path.Combine(directory, "nested", "chassis.argent");

        var doc = new JobDocument(
            Version: 1,
            PartsDirectory: @"C:\Workshop\Chassis\STEP",
            OutputDirectory: @"C:\Workshop\Chassis\Out",
            Parts: ImmutableArray.Create(
                new SavedPartEntry(@"C:\Workshop\Chassis\STEP\Rail_Left.step", 4),
                new SavedPartEntry(@"C:\Workshop\Chassis\STEP\Crossbar.stp", 2),
                new SavedPartEntry(@"C:\Workshop\Chassis\STEP\OptionalBrace.step", 0)),
            AssemblyMultiplier: 3,
            StockLengthMm: 6000,
            StockBatches: ImmutableArray.Create(
                new StockBatch(3000, 5),
                new StockBatch(6000, 12),
                new StockBatch(12000, int.MaxValue)),
            RemnantThresholdMm: 450,
            StartGapMm: 15,
            InterPartGapMm: 4.5,
            RightClampDeadzoneMm: 80,
            KerfMm: 2.2,
            Strategy: "ffd",
            CommonCuts: true,
            PreviewMesh: true);

        try
        {
            JobFileStore.Save(path, doc);

            Assert.True(File.Exists(path));

            // Verify UTF-8 without BOM and indented formatting.
            byte[] rawBytes = File.ReadAllBytes(path);
            Assert.False(
                rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF,
                "Job file must be UTF-8 without BOM.");
            string json = Encoding.UTF8.GetString(rawBytes);
            Assert.Contains("\n", json, StringComparison.Ordinal);

            // Atomic move must not leave temporary files behind.
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!));

            JobDocument loaded = JobFileStore.Load(path);
            Assert.Equal(doc, loaded);
            Assert.Equal(doc.GetHashCode(), loaded.GetHashCode());
            Assert.Equal(3, loaded.Parts.Length);
            Assert.Equal(3, loaded.AssemblyMultiplier);
            Assert.Equal(3, loaded.StockBatches.Length);
            Assert.Equal(new StockBatch(12000, int.MaxValue), loaded.StockBatches[2]);

            // Second save atomically overwrites existing file.
            JobDocument updated = doc with { AssemblyMultiplier = 5 };
            JobFileStore.Save(path, updated);
            Assert.Equal(updated, JobFileStore.Load(path));
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!));
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Minimal_version_1_document_loads_with_expected_defaults()
    {
        string directory = NewTempDirectory();
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "minimal.argent");

        try
        {
            File.WriteAllText(path, """{ "version": 1 }""");

            JobDocument loaded = JobFileStore.Load(path);

            Assert.Equal(1, loaded.Version);
            Assert.Equal("", loaded.PartsDirectory);
            Assert.Equal("", loaded.OutputDirectory);
            Assert.True(loaded.Parts.IsDefaultOrEmpty);
            Assert.Equal(1, loaded.AssemblyMultiplier);
            Assert.Equal(6000, loaded.StockLengthMm);
            Assert.True(loaded.StockBatches.IsDefaultOrEmpty);
            Assert.Equal(300, loaded.RemnantThresholdMm);
            Assert.Equal(0, loaded.StartGapMm);
            Assert.Equal(3, loaded.InterPartGapMm);
            Assert.Equal(0, loaded.RightClampDeadzoneMm);
            Assert.Equal(0, loaded.KerfMm);
            Assert.Equal(0, loaded.HeadTrimMm);
            Assert.Equal("best-fit", loaded.Strategy);
            Assert.False(loaded.CommonCuts);
            Assert.False(loaded.PreviewMesh);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Missing_file_throws_FileNotFoundException()
    {
        string path = Path.Combine(NewTempDirectory(), "missing.argent");

        Assert.Throws<FileNotFoundException>(() => JobFileStore.Load(path));
    }

    [Theory]
    [InlineData("{ not valid json")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("42")]
    public void Bad_json_throws_InvalidDataException(string badJson)
    {
        string directory = NewTempDirectory();
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "corrupt.argent");

        try
        {
            File.WriteAllText(path, badJson);

            Assert.Throws<InvalidDataException>(() => JobFileStore.Load(path));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("""{ "version": 2 }""")]
    [InlineData("""{ "version": 0 }""")]
    [InlineData("""{ "stockLengthMm": 6000 }""")]
    [InlineData("""{ "version": "1" }""")]
    public void Unsupported_or_missing_version_throws_InvalidDataException(string json)
    {
        string directory = NewTempDirectory();
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "version.argent");

        try
        {
            File.WriteAllText(path, json);

            var ex = Assert.Throws<InvalidDataException>(() => JobFileStore.Load(path));
            Assert.Contains("version", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Negative_part_quantity_throws_InvalidDataException()
    {
        string directory = NewTempDirectory();
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "neg-qty.argent");

        try
        {
            File.WriteAllText(path, """
                {
                  "version": 1,
                  "parts": [
                    { "filePath": "C:\\parts\\TubeA.step", "quantity": -2 }
                  ]
                }
                """);

            var ex = Assert.Throws<InvalidDataException>(() => JobFileStore.Load(path));
            Assert.Contains("negative", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("""{ "version": 1, "assemblyMultiplier": 0 }""")]
    [InlineData("""{ "version": 1, "assemblyMultiplier": -1 }""")]
    [InlineData("""{ "version": 1, "stockLengthMm": 0 }""")]
    [InlineData("""{ "version": 1, "stockLengthMm": -6000 }""")]
    [InlineData("""{ "version": 1, "kerfMm": -0.5 }""")]
    [InlineData("""{ "version": 1, "headTrimMm": -2 }""")]
    [InlineData("""{ "version": 1, "startGapMm": -1 }""")]
    [InlineData("""{ "version": 1, "interPartGapMm": -2 }""")]
    [InlineData("""{ "version": 1, "rightClampDeadzoneMm": -5 }""")]
    [InlineData("""{ "version": 1, "remnantThresholdMm": -10 }""")]
    [InlineData("""{ "version": 1, "stockBatches": [ { "lengthMm": 0, "count": 2 } ] }""")]
    [InlineData("""{ "version": 1, "stockBatches": [ { "lengthMm": 6000, "count": 0 } ] }""")]
    [InlineData("""{ "version": 1, "stockBatches": [ { "lengthMm": 6000, "count": 2 }, { "lengthMm": 6000, "count": 3 } ] }""")]
    [InlineData("""{ "version": 1, "parts": [ { "filePath": "   ", "quantity": 1 } ] }""")]
    [InlineData("""{ "version": 1, "parts": [ { "filePath": "a.step", "quantity": 1.5 } ] }""")]
    public void Invalid_numbers_or_entries_throw_InvalidDataException(string json)
    {
        string directory = NewTempDirectory();
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "invalid.argent");

        try
        {
            File.WriteAllText(path, json);

            Assert.Throws<InvalidDataException>(() => JobFileStore.Load(path));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Objective_and_profile_stock_racks_round_trip_through_job_file()
    {
        string directory = NewTempDirectory();
        string path = Path.Combine(directory, "racks.argent");
        var doc = new JobDocument(
            Version: 1,
            Strategy: "auto",
            Objective: NestObjective.MaximizeLongestRemnant,
            ProfileStockRacks: ImmutableArray.Create(
                new ProfileStockRack(
                    "Square 50x50x3",
                    ImmutableArray.Create(new StockBatch(3000, 2), new StockBatch(6000, 5))),
                new ProfileStockRack(
                    "Channel 80x45x7.789w5.5",
                    ImmutableArray.Create(new StockBatch(12000, int.MaxValue)))));

        try
        {
            JobFileStore.Save(path, doc);
            JobDocument loaded = JobFileStore.Load(path);

            Assert.Equal(doc, loaded);
            Assert.Equal(doc.GetHashCode(), loaded.GetHashCode());
            Assert.Equal(NestObjective.MaximizeLongestRemnant, loaded.Objective);
            Assert.Equal(2, loaded.ProfileStockRacks.Length);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("""{ "version": 1, "objective": "bogus" }""")]
    [InlineData("""{ "version": 1, "objective": 99 }""")]
    [InlineData("""{ "version": 1, "profileStockRacks": [ { "profileLabel": "  ", "stockBatches": [] } ] }""")]
    [InlineData("""{ "version": 1, "profileStockRacks": [ { "profileLabel": "Square 40x40x4", "stockBatches": [] }, { "profileLabel": "square 40x40x4", "stockBatches": [] } ] }""")]
    [InlineData("""{ "version": 1, "profileStockRacks": [ { "profileLabel": "Square 40x40x4", "stockBatches": [ { "lengthMm": -10, "count": 1 } ] } ] }""")]
    public void Invalid_objective_or_profile_stock_racks_throw_InvalidDataException(string json)
    {
        string directory = NewTempDirectory();
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "bad-racks.argent");
        try
        {
            File.WriteAllText(path, json);
            Assert.Throws<InvalidDataException>(() => JobFileStore.Load(path));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void HeadTrimMm_round_trips_through_job_file_and_participates_in_equality()
    {
        string directory = NewTempDirectory();
        string path = Path.Combine(directory, "headtrim.argent");
        var doc = new JobDocument(Version: 1, KerfMm: 2.5, HeadTrimMm: 18.25);
        var other = doc with { HeadTrimMm = 0 };
        Assert.NotEqual(doc, other);

        try
        {
            JobFileStore.Save(path, doc);
            JobDocument loaded = JobFileStore.Load(path);

            Assert.Equal(18.25, loaded.HeadTrimMm, 6);
            Assert.Equal(doc, loaded);
            Assert.Equal(doc.GetHashCode(), loaded.GetHashCode());
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Legacy_tpna_extension_job_file_loads_cleanly()
    {
        string directory = NewTempDirectory();
        Directory.CreateDirectory(directory);
        string legacyPath = Path.Combine(directory, "legacy-chassis.tpna");

        try
        {
            File.WriteAllText(
                legacyPath,
                """
                {
                  "version": 1,
                  "partsDirectory": "C:\\legacy\\parts",
                  "stockLengthMm": 6000,
                  "kerfMm": 2,
                  "rightClampDeadzoneMm": 250,
                  "commonCuts": true
                }
                """);

            JobDocument loaded = JobFileStore.Load(legacyPath);
            Assert.Equal(@"C:\legacy\parts", loaded.PartsDirectory);
            Assert.Equal(6000, loaded.StockLengthMm);
            Assert.Equal(2, loaded.KerfMm);
            Assert.Equal(250, loaded.RightClampDeadzoneMm);
            Assert.True(loaded.CommonCuts);
            Assert.False(loaded.ClampTailRecovery);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }
}
