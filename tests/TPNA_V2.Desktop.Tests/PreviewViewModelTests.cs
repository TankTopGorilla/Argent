using System;
using System.IO;
using System.Linq;
using TPNA_V2.Application;
using TPNA_V2.Desktop.ViewModels;
using TPNA_V2.Recognition.Isolation.Export;

namespace TPNA_V2.Desktop.Tests;

/// <summary>
/// The seam the whole feature hangs on: the payload on disk has to become the scene the viewport
/// draws. These tests load REAL bytes from a REAL temp file through the same reader the app uses,
/// because the HD-1 lesson was a pure function that was tested while the call to it was not.
/// </summary>
public sealed class PreviewViewModelTests
{
    private const string Unavailable = PreviewMeshLoad.UnavailableMessage;

    [Fact]
    public void Preview_view_model_loads_the_payload_file_into_the_scene()
    {
        var payload = TempPayload.FromStocks(("job-1", 1, new[] { 1, 2 }));
        var viewModel = new PreviewViewModel(() => PreviewMeshJson.Read(payload.Path));

        viewModel.Refresh();

        Assert.True(viewModel.HasScene);
        Assert.Equal(string.Empty, viewModel.UnavailableMessage);
        Assert.NotNull(viewModel.Scene);
        Assert.Equal(2, viewModel.Scene!.Bodies.Length);
        Assert.Equal(3, viewModel.Scene.TotalTriangles);
        Assert.Equal(9, viewModel.Scene.Bodies[0].Positions.Length);
        Assert.Equal(18, viewModel.Scene.Bodies[1].Positions.Length);
        Assert.Contains("2 bodies", viewModel.Stats, StringComparison.Ordinal);
        Assert.Contains("3 triangles", viewModel.Stats, StringComparison.Ordinal);
    }

    [Fact]
    public void Preview_view_model_reports_unavailable_rather_than_a_blank_scene()
    {
        var payload = TempPayload.Empty();
        var viewModel = new PreviewViewModel(() => PreviewMeshJson.Read(payload.Path));

        viewModel.Refresh();

        Assert.False(viewModel.HasScene);
        Assert.Null(viewModel.Scene);
        Assert.Empty(viewModel.Stocks);
        Assert.Equal(Unavailable + " (preview.json was not found in the export folder)", viewModel.UnavailableMessage);
    }

    [Fact]
    public void Preview_view_model_marks_the_same_cut_stations_as_the_2d_bar()
    {
        // The fixture's stock 1 shares one cut at the boundary before its second part, 1000 mm:
        // exactly the station the 2D bar's red mark sits at.
        var payload = TempPayload.FromStocks(("job-1", 1, new[] { 2 }));
        var viewModel = new PreviewViewModel(
            () => PreviewMeshJson.Read(payload.Path),
            () => ResultsFixture.Create());

        viewModel.Refresh();

        Assert.Equal(new[] { 1000d }, viewModel.Scene!.SharedCutsXmm.ToArray());
    }

    [Fact]
    public void Preview_view_model_marks_no_cut_on_a_stock_the_result_calls_cut_free()
    {
        var payload = TempPayload.FromStocks(("job-1", 2, new[] { 2 }));
        var viewModel = new PreviewViewModel(
            () => PreviewMeshJson.Read(payload.Path),
            () => ResultsFixture.Create());

        viewModel.Refresh();

        Assert.Empty(viewModel.Scene!.SharedCutsXmm);
    }

    [Fact]
    public void Preview_view_model_selects_a_stock_and_rebuilds_the_scene()
    {
        var payload = TempPayload.FromStocks(("job-1", 1, new[] { 1 }), ("job-1", 2, new[] { 1, 1 }));
        var viewModel = new PreviewViewModel(() => PreviewMeshJson.Read(payload.Path));

        viewModel.Refresh();

        Assert.Equal(2, viewModel.Stocks.Length);
        Assert.Equal(1, viewModel.Scene!.Bodies.Length);

        viewModel.SelectedStock = viewModel.Stocks[1];

        Assert.Equal(2, viewModel.Scene!.Bodies.Length);
        Assert.Equal(2, viewModel.Scene.TotalTriangles);
    }

    [Fact]
    public void Preview_view_model_lists_one_legend_row_per_part_id()
    {
        var payload = TempPayload.FromBodies(
            Tri("P1-40x40x4#1", "P1-40x40x4", 1),
            Tri("P2-40x40x4#1", "P2-40x40x4", 1),
            Tri("P1-40x40x4#2", "P1-40x40x4", 1));
        var viewModel = new PreviewViewModel(() => PreviewMeshJson.Read(payload.Path));

        viewModel.Refresh();

        Assert.Equal(2, viewModel.Legend.Length);
        Assert.Equal("P1-40x40x4", viewModel.Legend[0].PartId);
        Assert.Equal(2, viewModel.Legend[0].InstanceCount);
        Assert.Equal(PreviewPalette.PartArgb, viewModel.Legend[0].Argb);
    }

    [Fact]
    public void Preview_view_model_keeps_the_old_state_out_of_a_failed_reload()
    {
        var payload = TempPayload.FromStocks(("job-1", 1, new[] { 1 }));
        var viewModel = new PreviewViewModel(() => PreviewMeshJson.Read(payload.Path));
        viewModel.Refresh();
        Assert.True(viewModel.HasScene);

        File.Delete(payload.Path);
        viewModel.Refresh();

        Assert.False(viewModel.HasScene);
        Assert.Null(viewModel.Scene);
        Assert.StartsWith(Unavailable, viewModel.UnavailableMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void Preview_view_model_refuses_a_payload_written_for_another_run()
    {
        // The fixture's result is job-1 stocks 1..4; this payload claims job-9.
        var payload = TempPayload.FromStocks(("job-9", 1, new[] { 1 }));
        var viewModel = new PreviewViewModel(
            () => PreviewMeshJson.Read(payload.Path),
            () => ResultsFixture.Create());

        viewModel.Refresh();

        Assert.False(viewModel.HasScene);
        Assert.Null(viewModel.Scene);
        Assert.Equal(
            Unavailable + " (the mesh in this folder was written for a different run)",
            viewModel.UnavailableMessage);
    }

    [Fact]
    public void Preview_view_model_accepts_a_payload_of_the_run_it_holds()
    {
        var payload = TempPayload.FromStocks(("job-1", 1, new[] { 2 }), ("job-1", 2, new[] { 1 }));
        var viewModel = new PreviewViewModel(
            () => PreviewMeshJson.Read(payload.Path),
            () => ResultsFixture.Create());

        viewModel.Refresh();

        Assert.True(viewModel.HasScene);
        Assert.Equal(2, viewModel.Stocks.Length);
    }

    /// <summary>A real payload on real disk in a real temp folder, deleted on dispose.</summary>
    private sealed class TempPayload : IDisposable
    {
        private readonly string _directory;

        private TempPayload(PreviewStockMesh[] stocks)
        {
            _directory = Directory.CreateTempSubdirectory("tpna-preview-vm-").FullName;
            if (stocks.Length == 0) return;

            PreviewMeshJson.TryWriteAtomic(Path, PreviewMeshFile.Create(stocks), out _, out string? error);
            if (error is not null) throw new InvalidOperationException(error);
        }

        public string Path => System.IO.Path.Combine(_directory, PreviewMeshFormat.FileName);

        /// <summary>A folder with no payload at all.</summary>
        public static TempPayload Empty() => new(Array.Empty<PreviewStockMesh>());

        public static TempPayload FromStocks(params (string JobId, int Index, int[] Triangles)[] stocks) =>
            new(stocks.Select(s => new PreviewStockMesh(
                s.JobId,
                s.Index,
                $"{s.JobId}_{s.Index:000}.step",
                6000,
                s.Triangles.Select((triangles, i) => Tri($"inst-{i + 1}", "P1-40x40x4", triangles)).ToArray()))
                .ToArray());

        public static TempPayload FromBodies(params PreviewBodyMesh[] bodies) =>
            new(new[] { new PreviewStockMesh("job-1", 1, "job-1_001.step", 6000, bodies) });

        public void Dispose()
        {
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
                // A leftover temp folder is not worth failing a test over.
            }
        }
    }

    /// <summary>A flat body of <paramref name="triangles"/> triangles spread along X and Y/Z.</summary>
    private static PreviewBodyMesh Tri(string instanceId, string partId, int triangles)
    {
        var positions = new double[triangles * 9];
        for (int t = 0; t < triangles; t++)
        {
            double x = t * 10;
            positions[(t * 9) + 0] = x;
            positions[(t * 9) + 1] = 0;
            positions[(t * 9) + 2] = 0;
            positions[(t * 9) + 3] = x + 10;
            positions[(t * 9) + 4] = 20;
            positions[(t * 9) + 5] = 0;
            positions[(t * 9) + 6] = x;
            positions[(t * 9) + 7] = 0;
            positions[(t * 9) + 8] = 20;
        }

        var indices = new int[triangles * 3];
        for (int i = 0; i < indices.Length; i++) indices[i] = i;
        return new PreviewBodyMesh(instanceId, partId, 0, 0, 6000, positions, indices);
    }
}
