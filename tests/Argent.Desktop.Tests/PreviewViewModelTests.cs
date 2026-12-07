using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Argent.Application;
using Argent.Desktop.ViewModels;
using Argent.Domain;
using Argent.Recognition.Isolation.Export;

namespace Argent.Desktop.Tests;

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
        using var payload = TempPayload.FromStocks(("job-1", 1, new[] { 1, 2 }));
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
        using var payload = TempPayload.Empty();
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
        PrototypeResult result = ResultsFixture.Create();
        using var payload = TempPayload.ForResult(result);
        var viewModel = new PreviewViewModel(
            () => PreviewMeshJson.Read(payload.Path),
            () => result);

        viewModel.Refresh();

        Assert.Equal(new[] { 1000d }, viewModel.Scene!.SharedCutsXmm.ToArray());
    }

    [Fact]
    public void Preview_view_model_marks_no_cut_on_a_stock_the_result_calls_cut_free()
    {
        PrototypeResult result = ResultsFixture.Create();
        using var payload = TempPayload.ForResult(result);
        var viewModel = new PreviewViewModel(
            () => PreviewMeshJson.Read(payload.Path),
            () => result);

        viewModel.Refresh();
        Assert.True(viewModel.SelectStock("job-1", 2));

        Assert.Empty(viewModel.Scene!.SharedCutsXmm);
    }

    [Fact]
    public void Preview_view_model_selects_a_stock_and_rebuilds_the_scene()
    {
        using var payload = TempPayload.FromStocks(("job-1", 1, new[] { 1 }), ("job-1", 2, new[] { 1, 1 }));
        var viewModel = new PreviewViewModel(() => PreviewMeshJson.Read(payload.Path));

        viewModel.Refresh();

        Assert.Equal(2, viewModel.Stocks.Length);
        Assert.Single(viewModel.Scene!.Bodies);

        viewModel.SelectedStock = viewModel.Stocks[1];

        Assert.Equal(2, viewModel.Scene!.Bodies.Length);
        Assert.Equal(2, viewModel.Scene.TotalTriangles);
    }

    [Fact]
    public void Preview_view_model_lists_one_legend_row_per_part_id()
    {
        using var payload = TempPayload.FromBodies(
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
        using var payload = TempPayload.FromStocks(("job-1", 1, new[] { 1 }));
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
        using var payload = TempPayload.FromStocks(("job-9", 1, new[] { 1 }));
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
        PrototypeResult result = ResultsFixture.Create();
        using var payload = TempPayload.ForResult(result);
        var viewModel = new PreviewViewModel(
            () => PreviewMeshJson.Read(payload.Path),
            () => result);

        viewModel.Refresh();

        Assert.True(viewModel.HasScene);
        Assert.Equal(ResultsFixture.StockCount, viewModel.Stocks.Length);
    }

    [Fact]
    public void Matches_returns_false_when_same_stock_differs_in_count_instance_id_or_station()
    {
        PrototypeResult result = PreviewMeshSynthetic.CreateResult();
        PreviewMeshFile exact = PreviewMeshSynthetic.CreateMesh();
        Assert.True(PreviewViewModel.Matches(result, exact));

        PreviewStockMesh s0 = exact.Stocks[0];

        // 1. Different total stock count.
        PreviewMeshFile extraStock = PreviewMeshFile.Create(
            s0,
            new PreviewStockMesh(s0.JobId, 2, "synthetic_002.step", s0.LengthMm, s0.Bodies));
        Assert.False(PreviewViewModel.Matches(result, extraStock));

        // 2. Same (JobId, Index), different placement count (2 instead of 3).
        PreviewMeshFile fewerBodies = PreviewMeshFile.Create(
            new PreviewStockMesh(s0.JobId, s0.Index, s0.File, s0.LengthMm, s0.Bodies[..2]));
        Assert.False(PreviewViewModel.Matches(result, fewerBodies));

        // 3. Same (JobId, Index) and count, different InstanceId.
        PreviewBodyMesh[] renamedBodies = s0.Bodies.ToArray();
        renamedBodies[1] = renamedBodies[1] with { InstanceId = "OTHER-PART#1" };
        PreviewMeshFile renamed = PreviewMeshFile.Create(
            new PreviewStockMesh(s0.JobId, s0.Index, s0.File, s0.LengthMm, renamedBodies));
        Assert.False(PreviewViewModel.Matches(result, renamed));

        // 4. Same (JobId, Index), count, and InstanceId, but shifted StartMm (> 0.5 mm).
        PreviewBodyMesh[] shiftedBodies = s0.Bodies.ToArray();
        shiftedBodies[1] = shiftedBodies[1] with { StartMm = shiftedBodies[1].StartMm + 4.0 };
        PreviewMeshFile shifted = PreviewMeshFile.Create(
            new PreviewStockMesh(s0.JobId, s0.Index, s0.File, s0.LengthMm, shiftedBodies));
        Assert.False(PreviewViewModel.Matches(result, shifted));

        // 5. Empty stock list must still fail.
        PreviewMeshFile empty = PreviewMeshFile.Create();
        Assert.False(PreviewViewModel.Matches(result, empty));
    }

    [Fact]
    public void Partial_subset_export_matches_result_and_surfaces_subset_detail_while_preserving_selection_on_refresh()
    {
        PrototypeResult result = ResultsFixture.Create(); // 4 stocks in job-1
        PreviewMeshFile full = BuildMeshForResult(result);
        Assert.Equal(4, full.Stocks.Length);

        // Partial export of just stock 3 (1 of 4 stocks) must be accepted as valid for this run.
        PreviewMeshFile partial = PreviewMeshFile.Create(full.Stocks[2]);
        Assert.True(PreviewViewModel.Matches(result, partial));

        var partialVm = new PreviewViewModel(() => PreviewMeshLoad.Ok(partial), () => result);
        partialVm.Refresh();
        Assert.True(partialVm.HasScene);
        Assert.Single(partialVm.Stocks);
        Assert.Equal(3, partialVm.Scene!.Index);
        Assert.Contains("Showing 1 of 4 exported stocks", partialVm.Detail, StringComparison.Ordinal);

        // Refreshing a multi-stock preview must preserve the previously selected stock.
        var fullVm = new PreviewViewModel(() => PreviewMeshLoad.Ok(full), () => result);
        fullVm.Refresh();
        Assert.True(fullVm.SelectStock("job-1", 3));
        Assert.Equal(3, fullVm.SelectedStock!.Index);

        fullVm.Refresh();
        Assert.NotNull(fullVm.SelectedStock);
        Assert.Equal(3, fullVm.SelectedStock!.Index);
        Assert.Equal(3, fullVm.Scene!.Index);
    }

    [Fact]
    public void Preview_scene_RemnantMm_uses_plan_WasteMm_when_result_is_matched()
    {
        var stockRow = new StockRow(
            Index: 1,
            Placements: ImmutableArray.Create(new PlacedRow("p#1", "p", 1000, 100)),
            WasteMm: 4650, // e.g. 6000 - 100 startGap - 1000 part - 250 rightClamp
            CommonCutCount: 0,
            RemnantMm: 4650,
            StockLengthMm: 6000);
        var result = new PrototypeResult(
            new PrototypeRunSettings("best-fit", 6000, 100, 3, 250, "STEP", 3),
            ImmutableArray<DefinitionReport>.Empty,
            ImmutableArray.Create(new JobReport(
                "job-rem", "40x40x4", ImmutableArray.Create(stockRow), ImmutableArray<UnplacedPart>.Empty, 1000.0 / 5650.0)),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);
        PreviewMeshFile mesh = BuildMeshForResult(result);

        var vm = new PreviewViewModel(() => PreviewMeshLoad.Ok(mesh), () => result);
        vm.Refresh();

        Assert.True(vm.HasScene);
        Assert.Equal(4650d, vm.Scene!.RemnantMm, precision: 3);
        Assert.Contains("4650 mm left on the bar", vm.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GeneratePreviewCommand_generates_mesh_and_reloads_scene()
    {
        PrototypeResult result = ResultsFixture.Create();
        using var payload = TempPayload.Empty();
        int generateCalls = 0;
        var viewModel = new PreviewViewModel(
            () => PreviewMeshJson.Read(payload.Path),
            () => result,
            generatePreview: ct =>
            {
                _ = ct;
                generateCalls++;
                PreviewMeshFile generated = BuildMeshForResult(result);
                PreviewMeshJson.TryWriteAtomic(payload.Path, generated, out _, out string? error);
                if (error is not null) throw new InvalidOperationException(error);
                return Task.CompletedTask;
            });

        viewModel.Refresh();

        Assert.False(viewModel.HasScene);
        Assert.True(viewModel.CanGeneratePreview);
        Assert.True(viewModel.GeneratePreviewCommand.CanExecute(null));

        await viewModel.GeneratePreviewCommand.ExecuteAsync();

        Assert.Equal(1, generateCalls);
        Assert.False(viewModel.IsGeneratingPreview);
        Assert.True(viewModel.HasScene);
        Assert.Equal(string.Empty, viewModel.UnavailableMessage);
        Assert.Equal(5, viewModel.Bodies.Length);
    }

    [Fact]
    public async Task GeneratePreviewCommand_regenerates_scene_for_a_second_nest()
    {
        PrototypeResult currentResult = PreviewMeshSynthetic.CreateResult();
        using var payload = TempPayload.Empty();
        int generateCalls = 0;

        var viewModel = new PreviewViewModel(
            () => PreviewMeshJson.Read(payload.Path),
            () => currentResult,
            generatePreview: ct =>
            {
                _ = ct;
                generateCalls++;
                PreviewMeshFile generated = BuildMeshForResult(currentResult);
                PreviewMeshJson.TryWriteAtomic(payload.Path, generated, out _, out string? error);
                if (error is not null) throw new InvalidOperationException(error);
                return Task.CompletedTask;
            });

        // Nest #1: generate and load.
        await viewModel.GeneratePreviewCommand.ExecuteAsync();
        Assert.Equal(1, generateCalls);
        Assert.True(viewModel.HasScene);
        Assert.Equal(PreviewMeshSynthetic.JobId, viewModel.Scene!.JobId);
        Assert.Equal(3, viewModel.Bodies.Length);

        // Nest #2: different result; old preview.json on disk is rejected until Regenerate runs.
        currentResult = ResultsFixture.Create();
        viewModel.Refresh();
        Assert.False(viewModel.HasScene);
        Assert.True(viewModel.CanGeneratePreview);

        await viewModel.GeneratePreviewCommand.ExecuteAsync();
        Assert.Equal(2, generateCalls);
        Assert.True(viewModel.HasScene);
        Assert.Equal("job-1", viewModel.Scene!.JobId);
        Assert.Equal(5, viewModel.Bodies.Length);
    }

    [Fact]
    public async Task GeneratePreviewCommand_reports_failure_without_throwing()
    {
        using var payload = TempPayload.Empty();
        var viewModel = new PreviewViewModel(
            () => PreviewMeshJson.Read(payload.Path),
            () => ResultsFixture.Create(),
            generatePreview: _ => Task.FromException(new InvalidOperationException("worker missing")));

        viewModel.Refresh();
        await viewModel.GeneratePreviewCommand.ExecuteAsync();

        Assert.False(viewModel.HasScene);
        Assert.False(viewModel.IsGeneratingPreview);
        Assert.Contains("worker missing", viewModel.UnavailableMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void SelectStock_switches_to_matching_job_and_stock_index()
    {
        using var payload = TempPayload.FromStocks(("job-1", 1, new[] { 1 }), ("job-1", 2, new[] { 1, 1 }));
        var viewModel = new PreviewViewModel(() => PreviewMeshJson.Read(payload.Path));
        viewModel.Refresh();

        Assert.True(viewModel.SelectStock("job-1", 2));
        Assert.Equal(2, viewModel.SelectedStock!.Index);
        Assert.Equal(2, viewModel.Scene!.Index);
        Assert.Equal(2, viewModel.Bodies.Length);

        Assert.False(viewModel.SelectStock("job-9", 1));
        Assert.Equal(2, viewModel.Scene!.Index);
    }

    [Fact]
    public void NextPart_PreviousPart_Legend_and_ColorByPart_drive_selection_and_focus()
    {
        using var payload = TempPayload.FromBodies(
            Tri("P1#1", "P1", 1, 0, 500),
            Tri("P2#1", "P2", 1, 600, 800),
            Tri("P1#2", "P1", 1, 1500, 500));
        var viewModel = new PreviewViewModel(() => PreviewMeshJson.Read(payload.Path));
        var focusEvents = new List<(double StartMm, double LengthMm)>();
        viewModel.FocusIntervalRequested += (_, e) => focusEvents.Add(e);

        viewModel.Refresh();

        Assert.Equal(3, viewModel.Bodies.Length);
        Assert.True(viewModel.NextPartCommand.CanExecute(null));
        Assert.True(viewModel.PreviousPartCommand.CanExecute(null));

        viewModel.NextPartCommand.Execute(null);
        Assert.Equal("P1#1", viewModel.SelectedBody!.InstanceId);
        Assert.Equal("P1#1", viewModel.SelectedInstanceId);
        Assert.Null(viewModel.SelectedPartId);

        viewModel.NextPartCommand.Execute(null);
        Assert.Equal("P2#1", viewModel.SelectedBody!.InstanceId);

        viewModel.PreviousPartCommand.Execute(null);
        Assert.Equal("P1#1", viewModel.SelectedBody!.InstanceId);

        viewModel.PreviousPartCommand.Execute(null);
        Assert.Equal("P1#2", viewModel.SelectedBody!.InstanceId);

        Assert.Equal(
            new[] { (0d, 500d), (600d, 800d), (0d, 500d), (1500d, 500d) },
            focusEvents);

        // Legend selection highlights by PartId and focuses the first instance of that part.
        viewModel.SelectedLegendItem = viewModel.Legend[1];
        Assert.Null(viewModel.SelectedBody);
        Assert.Null(viewModel.SelectedInstanceId);
        Assert.Equal("P2", viewModel.SelectedPartId);
        Assert.Equal((600d, 800d), focusEvents[^1]);

        // Toggling ColorByPart updates swatches without firing another camera focus event.
        int countBeforeColorToggle = focusEvents.Count;
        viewModel.ColorByPart = true;
        Assert.Equal(countBeforeColorToggle, focusEvents.Count);
        Assert.Equal(PreviewPalette.DistinctArgbAt(0), viewModel.Legend[0].Argb);
        Assert.Equal(PreviewPalette.DistinctArgbAt(1), viewModel.Legend[1].Argb);
        Assert.Equal(PreviewPalette.DistinctArgbAt(1), viewModel.Bodies[1].Argb);
        Assert.Equal("P2", viewModel.SelectedPartId);
    }

    /// <summary>A real payload on real disk in a real temp folder, deleted on dispose.</summary>
    private sealed class TempPayload : IDisposable
    {
        private readonly string _directory;

        private TempPayload(PreviewStockMesh[] stocks)
        {
            _directory = Directory.CreateTempSubdirectory("argent-preview-vm-").FullName;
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

        public static TempPayload ForResult(PrototypeResult result) =>
            new(BuildMeshForResult(result).Stocks);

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

    internal static PreviewMeshFile BuildMeshForResult(PrototypeResult result)
    {
        var stocks = new List<PreviewStockMesh>();
        foreach (JobReport job in result.Jobs)
        {
            foreach (StockRow row in job.Stocks)
            {
                PreviewBodyMesh[] bodies = row.Placements
                    .Select(p => Tri(p.InstanceId, p.DefinitionId, 2, p.StartMm, p.LengthMm))
                    .ToArray();
                stocks.Add(new PreviewStockMesh(
                    job.JobId,
                    row.Index,
                    $"{job.JobId}_{row.Index:000}.step",
                    row.StockLengthMm > 0 ? row.StockLengthMm : result.Settings.StockLengthMm,
                    bodies));
            }
        }

        return PreviewMeshFile.Create(stocks.ToArray());
    }

    /// <summary>A flat body of <paramref name="triangles"/> triangles spread along X and Y/Z.</summary>
    private static PreviewBodyMesh Tri(
        string instanceId,
        string partId,
        int triangles,
        double startMm = 0,
        double lengthMm = 6000)
    {
        var positions = new double[triangles * 9];
        for (int t = 0; t < triangles; t++)
        {
            double x = startMm + (t * 10);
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
        return new PreviewBodyMesh(instanceId, partId, 0, startMm, lengthMm, positions, indices);
    }
}
