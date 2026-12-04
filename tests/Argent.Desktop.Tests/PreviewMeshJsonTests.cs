using System;
using System.IO;
using Argent.Recognition.Isolation.Export;

namespace Argent.Desktop.Tests;

/// <summary>
/// The preview payload contract: what the worker writes beside the STEP files and what the desktop
/// is allowed to assume when it reads it back. Every rejection path here has to end in the honest
/// message, never an exception — a corrupt or stale payload must not take the UI down.
/// </summary>
public sealed class PreviewMeshJsonTests
{
    private const string Unavailable = "3D preview unavailable for this export";

    [Fact]
    public void PreviewMeshJson_Builds_and_reloads_a_stock_of_three_triangles()
    {
        PreviewBodyMesh body = Body(triangles: 3);
        PreviewMeshFile file = PreviewMeshFile.Create(
            new PreviewStockMesh("job-a", 1, "job-a_001.step", 6000, new[] { body }));

        PreviewMeshLoad loaded = PreviewMeshJson.Parse(PreviewMeshJson.Serialize(file));

        Assert.True(loaded.IsAvailable, loaded.Message);
        PreviewMeshFile read = loaded.File!;
        Assert.Equal(1, read.Schema);
        Assert.Equal("x", read.Axis);
        Assert.Equal("mm", read.Unit);
        Assert.Equal("argent-preview-mesh", read.Kind);
        Assert.Single(read.Stocks);
        PreviewBodyMesh reloaded = read.Stocks[0].Bodies[0];
        Assert.Equal(27, reloaded.Vertices.Length);
        Assert.Equal(9, reloaded.Indices.Length);
        Assert.Equal(3, reloaded.TriangleCount);
        Assert.Equal("inst-1", reloaded.InstanceId);
        Assert.Equal(6000d, read.Stocks[0].LengthMm);
    }

    [Fact]
    public void PreviewMeshJson_rounds_vertices_to_two_decimals()
    {
        PreviewBodyMesh body = new(
            "inst-1", "P1", 0, 100, 30,
            new[] { 12.977939563284068, 0.0049999, -0.0049999, 1, 2, 3, 4, 5, 6 },
            new[] { 0, 1, 2 });
        PreviewMeshFile file = PreviewMeshFile.Create(
            new PreviewStockMesh("job-a", 1, "job-a_001.step", 6000, new[] { body }));

        PreviewMeshFile read = PreviewMeshJson.Parse(PreviewMeshJson.Serialize(file)).File!;

        Assert.Equal(12.98, read.Stocks[0].Bodies[0].Vertices[0]);
        Assert.Equal(0.0, read.Stocks[0].Bodies[0].Vertices[1]);
        Assert.Equal(0.0, read.Stocks[0].Bodies[0].Vertices[2]);
    }

    [Fact]
    public void PreviewMeshJson_rejects_an_index_outside_the_vertex_list()
    {
        PreviewBodyMesh body = new(
            "inst-1", "P1", 0, 100, 30,
            new[] { 0d, 0, 0, 1, 0, 0, 0, 1, 0 },
            new[] { 0, 1, 9 });
        PreviewMeshFile file = PreviewMeshFile.Create(
            new PreviewStockMesh("job-a", 1, "job-a_001.step", 6000, new[] { body }));

        PreviewMeshLoad loaded = PreviewMeshJson.Parse(PreviewMeshJson.Serialize(file));

        Assert.False(loaded.IsAvailable);
        Assert.StartsWith(Unavailable, loaded.Message, StringComparison.Ordinal);
        Assert.Contains("index", loaded.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PreviewMeshJson_reports_the_honest_message_for_a_missing_file()
    {
        string path = Path.Combine(Path.GetTempPath(), "argent-missing-" + Guid.NewGuid().ToString("N") + ".json");

        PreviewMeshLoad loaded = PreviewMeshJson.Read(path);

        Assert.False(loaded.IsAvailable);
        Assert.Equal(Unavailable + " (preview.json was not found in the export folder)", loaded.Message);
    }

    [Fact]
    public void PreviewMeshJson_reads_a_payload_without_a_frame_as_a_stock_payload()
    {
        // BACKWARD COMPATIBILITY, and the reason the field is optional. Every payload written before
        // the --preview verb existed has no "frame" property, and those payloads are STOCK meshes. If
        // the field were required, every export already on disk would stop parsing.
        const string legacy =
            "{\"schema\":1,\"kind\":\"argent-preview-mesh\",\"unit\":\"mm\",\"axis\":\"x\",\"up\":\"z\"," +
            "\"handedness\":\"right\",\"stocks\":[{\"jobId\":\"job-a\",\"index\":1," +
            "\"file\":\"job-a_001.step\",\"lengthMm\":6000,\"bodies\":[{\"instanceId\":\"inst-1\"," +
            "\"partId\":\"P1\",\"colourKey\":0,\"startMm\":0,\"lengthMm\":100," +
            "\"vertices\":[0,0,0,1,0,0,0,1,0],\"indices\":[0,1,2]}]}]}";

        PreviewMeshLoad loaded = PreviewMeshJson.Parse(legacy);

        Assert.True(loaded.IsAvailable, loaded.Message);
        Assert.Equal(PreviewMeshFormat.StockFrame, loaded.File!.Frame);
    }

    [Fact]
    public void PreviewMeshJson_round_trips_the_part_frame()
    {
        PreviewMeshFile file = PreviewMeshFile.Create(
            new PreviewStockMesh("part.step", 1, "part.step", 860,
                new[] { Body(triangles: 3) })) with { Frame = PreviewMeshFormat.PartFrame };

        PreviewMeshLoad loaded = PreviewMeshJson.Parse(PreviewMeshJson.Serialize(file));

        Assert.True(loaded.IsAvailable, loaded.Message);
        Assert.Equal(PreviewMeshFormat.PartFrame, loaded.File!.Frame);
    }

    [Fact]
    public void PreviewMeshJson_rejects_a_payload_naming_an_unknown_frame()
    {
        PreviewMeshFile file = PreviewMeshFile.Create(
            new PreviewStockMesh("job-a", 1, "job-a_001.step", 6000,
                new[] { Body(triangles: 3) })) with { Frame = "assembly" };

        PreviewMeshLoad loaded = PreviewMeshJson.Parse(PreviewMeshJson.Serialize(file));

        Assert.False(loaded.IsAvailable);
        Assert.StartsWith(Unavailable, loaded.Message, StringComparison.Ordinal);
        Assert.Contains("frame", loaded.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PreviewMeshJson_rejects_a_payload_from_an_unknown_schema()
    {
        PreviewMeshFile file = PreviewMeshFile.Create(
            new PreviewStockMesh("job-a", 1, "job-a_001.step", 6000,
                new[] { Body(triangles: 3) })) with { Schema = 2 };

        PreviewMeshLoad loaded = PreviewMeshJson.Parse(PreviewMeshJson.Serialize(file));

        Assert.False(loaded.IsAvailable);
        Assert.StartsWith(Unavailable, loaded.Message, StringComparison.Ordinal);
        Assert.Contains("schema", loaded.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PreviewMeshJson_rejects_a_payload_with_no_bodies()
    {
        PreviewMeshFile file = PreviewMeshFile.Create(
            new PreviewStockMesh("job-a", 1, "job-a_001.step", 6000, Array.Empty<PreviewBodyMesh>()));

        PreviewMeshLoad loaded = PreviewMeshJson.Parse(PreviewMeshJson.Serialize(file));

        Assert.False(loaded.IsAvailable);
        Assert.StartsWith(Unavailable, loaded.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PreviewMeshJson_rejects_garbage_without_throwing()
    {
        PreviewMeshLoad loaded = PreviewMeshJson.Parse("{ this is not json");

        Assert.False(loaded.IsAvailable);
        Assert.StartsWith(Unavailable, loaded.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PreviewMeshJson_writes_atomically_and_leaves_no_temp_file()
    {
        string directory = Directory.CreateTempSubdirectory("argent-preview-").FullName;
        string path = Path.Combine(directory, PreviewMeshFormat.FileName);
        try
        {
            PreviewMeshFile file = PreviewMeshFile.Create(
                new PreviewStockMesh("job-a", 1, "job-a_001.step", 6000,
                    new[] { Body(triangles: 3) }));

            Assert.True(PreviewMeshJson.TryWriteAtomic(path, file, out long bytes, out string? error), error);
            Assert.True(bytes > 0);
            Assert.True(File.Exists(path));
            Assert.False(File.Exists(path + ".tmp"));
            Assert.True(PreviewMeshJson.Read(path).IsAvailable);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>A body of <paramref name="triangles"/> triangles: 9 coordinates and 3 indices per
    /// triangle, indexed as the identity sequence — the shape OCCT's triangle soup actually produces.</summary>
    private static PreviewBodyMesh Body(int triangles)
    {
        var positions = new double[triangles * 9];
        for (int i = 0; i < positions.Length; i++) positions[i] = i;
        var indices = new int[triangles * 3];
        for (int i = 0; i < indices.Length; i++) indices[i] = i;
        return new PreviewBodyMesh("inst-1", "P1", 0, 100, 30, positions, indices);
    }
}
