using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Argent.Application;
using Argent.Desktop.Models;
using Argent.Desktop.ViewModels;
using Argent.Desktop.Views;
using Argent.Recognition.Isolation.Export;

namespace Argent.Desktop.Tests;

/// <summary>
/// Behaviour contract for the Import Parts dialog view model and its hand-off into Setup.
/// Covers all seven brief §6 scenarios, plus unavailable preview handling, setup wiring, and
/// offscreen rendering of the modal window in part-frame 3D mode.
/// </summary>
[Collection("WpfSta")]
public sealed class ImportPartsViewModelTests
{
    private static PartRecognitionInfo Ready(string profile = "RectangularTube 40x40x4", double lengthMm = 860) =>
        new(true, profile, lengthMm, null);

    private static PartRecognitionInfo Failed(string reason) =>
        new(false, string.Empty, null, reason);

    private static PartPreviewOutcome SamplePreview(string partId, double lengthMm = 500)
    {
        double half = lengthMm / 2.0;
        var body = new PreviewBodyMesh(
            InstanceId: partId,
            PartId: partId,
            ColourKey: 0,
            StartMm: -half,
            LengthMm: lengthMm,
            Vertices: new double[]
            {
                -half, -20, -20,
                 half, -20, -20,
                 half,  20, -20,
                -half,  20, -20,
                -half, -20,  20,
                 half, -20,  20,
                 half,  20,  20,
                -half,  20,  20,
            },
            Indices: new[]
            {
                0, 1, 2, 0, 2, 3,
                4, 6, 5, 4, 7, 6,
                0, 4, 5, 0, 5, 1,
                2, 6, 7, 2, 7, 3,
                0, 3, 7, 0, 7, 4,
                1, 5, 6, 1, 6, 2,
            });
        var stock = new PreviewStockMesh(partId, 1, partId + ".step", lengthMm, new[] { body });
        PreviewMeshFile file = PreviewMeshFile.Create(new[] { stock }) with
        {
            Frame = PreviewMeshFormat.PartFrame,
        };
        return new PartPreviewOutcome(file, string.Empty);
    }

    private static ImportPartsViewModel CreateVm(
        Func<IReadOnlyList<string>?> pickFiles,
        Func<string, PartRecognitionInfo>? recognizeOne = null,
        Func<string, PartPreviewOutcome>? previewOne = null,
        Func<string?>? pickFolder = null,
        Func<IReadOnlyDictionary<string, int>?>? importBomQuantities = null,
        Func<CancellationToken, Task<AssemblySplitResponse?>>? splitAssembly = null)
    {
        Func<string, PartRecognitionInfo> rec = recognizeOne ?? (_ => Ready());
        Func<string, PartPreviewOutcome> prev = previewOne ?? (p => SamplePreview(Path.GetFileNameWithoutExtension(p)));

        return new ImportPartsViewModel(
            pickFiles,
            (paths, _) => Task.FromResult<IReadOnlyList<PartRecognitionInfo>>(paths.Select(rec).ToArray()),
            (path, _) => Task.FromResult(prev(path)),
            uiContext: null,
            pickFolder: pickFolder,
            importBomQuantities: importBomQuantities,
            splitAssembly: splitAssembly);
    }

    // ---------------------------------------------------------------- 1. selection order

    [Fact]
    public async Task Plus_accepting_three_files_yields_three_rows_in_selection_order()
    {
        string[] picked = { @"C:\cad\Zeta.step", @"C:\cad\Alpha.step", @"C:\cad\Middle.step" };
        using ImportPartsViewModel vm = CreateVm(() => picked);

        await vm.AddFilesCommand.ExecuteAsync();

        Assert.Equal(3, vm.Rows.Count);
        Assert.Equal(new[] { "Zeta", "Alpha", "Middle" }, vm.Rows.Select(r => r.Stem).ToArray());
        Assert.All(vm.Rows, row =>
        {
            Assert.Equal(PartRowStatus.Ready, row.Status);
            Assert.Equal(1, row.Quantity);
        });
    }

    // ---------------------------------------------------------------- 2. failed recognition stays visible & excluded

    [Fact]
    public async Task A_recognition_failure_stays_visible_with_its_reason_and_is_excluded_from_ok()
    {
        string[] picked = { @"C:\cad\Good.step", @"C:\cad\Sigma.step" };
        using ImportPartsViewModel vm = CreateVm(
            () => picked,
            recognizeOne: path => path.EndsWith("Sigma.step", StringComparison.OrdinalIgnoreCase)
                ? Failed("sigma profile is not laser-cuttable (257 faces)")
                : Ready());

        await vm.AddFilesCommand.ExecuteAsync();

        Assert.Equal(2, vm.Rows.Count);
        PartImportRowViewModel bad = vm.Rows[1];
        Assert.True(bad.IsFailed);
        Assert.Equal("sigma profile is not laser-cuttable (257 faces)", bad.FailureReason);
        Assert.Contains("sigma", bad.Subtitle, StringComparison.OrdinalIgnoreCase);

        Assert.True(vm.ConfirmCommand.CanExecute(null));
        vm.ConfirmCommand.Execute(null);

        Assert.NotNull(vm.Result);
        SelectedPart only = Assert.Single(vm.Result.SelectedParts);
        Assert.Equal("Good", only.Id);
        Assert.DoesNotContain(vm.Result.SelectedParts, p => p.Id == "Sigma");
    }

    // ---------------------------------------------------------------- 3. quantity commit / revert / zero skips

    [Fact]
    public async Task Quantity_edit_commits_valid_reverts_invalid_and_esc_and_marks_zero_skipped_while_keeping_row()
    {
        using ImportPartsViewModel vm = CreateVm(() => new[] { @"C:\cad\P1.step" });
        await vm.AddFilesCommand.ExecuteAsync();

        PartImportRowViewModel row = Assert.Single(vm.Rows);
        Assert.Equal(1, row.Quantity);

        // Valid commit
        row.BeginEditQuantity();
        Assert.True(row.IsEditingQuantity);
        row.QuantityDraft = "10";
        row.CommitEditQuantity();
        Assert.False(row.IsEditingQuantity);
        Assert.Equal(10, row.Quantity);
        Assert.False(row.IsSkipped);

        // Non-numeric reverts
        row.BeginEditQuantity();
        row.QuantityDraft = "abc";
        row.CommitEditQuantity();
        Assert.False(row.IsEditingQuantity);
        Assert.Equal(10, row.Quantity);

        // Negative reverts
        row.BeginEditQuantity();
        row.QuantityDraft = "-3";
        row.CommitEditQuantity();
        Assert.Equal(10, row.Quantity);

        // Escape cancels and reverts
        row.BeginEditQuantity();
        row.QuantityDraft = "7";
        row.CancelEditQuantity();
        Assert.False(row.IsEditingQuantity);
        Assert.Equal(10, row.Quantity);

        // Zero marks skipped AND keeps the row in the list
        row.BeginEditQuantity();
        row.QuantityDraft = "0";
        row.CommitEditQuantity();
        Assert.Equal(0, row.Quantity);
        Assert.True(row.IsSkipped);
        Assert.Single(vm.Rows);
        Assert.Same(row, vm.Rows[0]);
        Assert.Contains("Skipped", row.QuantityDisplay, StringComparison.OrdinalIgnoreCase);
    }

    // ---------------------------------------------------------------- 4. remove vs skip

    [Fact]
    public async Task Remove_deletes_only_that_row_while_skip_keeps_it()
    {
        using ImportPartsViewModel vm = CreateVm(() => new[] { @"C:\cad\A.step", @"C:\cad\B.step", @"C:\cad\C.step" });
        await vm.AddFilesCommand.ExecuteAsync();

        // Skip B (quantity 0) -> still 3 rows
        vm.Rows[1].BeginEditQuantity();
        vm.Rows[1].QuantityDraft = "0";
        vm.Rows[1].CommitEditQuantity();
        Assert.Equal(3, vm.Rows.Count);
        Assert.True(vm.Rows[1].IsSkipped);

        // Remove A -> 2 rows left (B skipped, C active)
        vm.RemoveRowCommand.Execute(vm.Rows[0]);
        Assert.Equal(2, vm.Rows.Count);
        Assert.Equal(new[] { "B", "C" }, vm.Rows.Select(r => r.Stem).ToArray());
        Assert.True(vm.Rows[0].IsSkipped);
    }

    // ---------------------------------------------------------------- 5. OK hand-off through PartDirectory.Select

    [Fact]
    public async Task Ok_with_quantities_3_1_0_produces_A3_B1_and_omits_C_via_part_directory_select()
    {
        using ImportPartsViewModel vm = CreateVm(() => new[] { @"C:\cad\A.step", @"C:\cad\B.step", @"C:\cad\C.step" });
        await vm.AddFilesCommand.ExecuteAsync();

        SetQuantity(vm.Rows[0], "3");
        SetQuantity(vm.Rows[1], "1");
        SetQuantity(vm.Rows[2], "0");

        bool? dialogResult = null;
        vm.CloseRequested += (_, accepted) => dialogResult = accepted;

        Assert.True(vm.ConfirmCommand.CanExecute(null));
        vm.ConfirmCommand.Execute(null);

        Assert.True(dialogResult);
        Assert.NotNull(vm.Result);
        Assert.Equal(2, vm.Result.SelectedParts.Count);
        Assert.Equal(3, vm.Result.SelectedParts.Single(p => p.Id == "A").Quantity);
        Assert.Equal(1, vm.Result.SelectedParts.Single(p => p.Id == "B").Quantity);
        Assert.DoesNotContain(vm.Result.SelectedParts, p => p.Id == "C");

        Assert.Equal(
            new[] { new PartQuantity("A", 3), new PartQuantity("B", 1) },
            vm.Result.Quantities.ToArray());
        Assert.Equal(
            new[] { @"C:\cad\A.step", @"C:\cad\B.step" },
            vm.Result.PartFiles.ToArray());

        // Snapshot keeps all 3 rows (including skipped C) so re-opening the dialog restores them.
        Assert.Equal(3, vm.Result.Rows.Length);
        Assert.Equal(0, vm.Result.Rows[2].Quantity);
    }

    [Fact]
    public async Task Skipping_every_row_disables_ok_with_a_clear_hint()
    {
        using ImportPartsViewModel vm = CreateVm(() => new[] { @"C:\cad\A.step" });
        await vm.AddFilesCommand.ExecuteAsync();

        SetQuantity(vm.Rows[0], "0");

        Assert.False(vm.ConfirmCommand.CanExecute(null));
        Assert.Contains("skipped", vm.ConfirmHint, StringComparison.OrdinalIgnoreCase);
    }

    // ---------------------------------------------------------------- 6. Cancel

    [Fact]
    public async Task Cancel_produces_no_result_and_leaves_setup_unchanged()
    {
        using ImportPartsViewModel vm = CreateVm(() => new[] { @"C:\cad\A.step" });
        await vm.AddFilesCommand.ExecuteAsync();

        bool? dialogResult = null;
        vm.CloseRequested += (_, accepted) => dialogResult = accepted;

        vm.CancelCommand.Execute(null);

        Assert.False(dialogResult);
        Assert.Null(vm.Result);

        var setup = new SetupViewModel(
            () => null,
            new AppSettings(OutputDirectory: @"C:\out"),
            importParts: _ => vm.Result);

        setup.ImportPartsCommand.Execute(null);

        Assert.False(setup.HasImportedParts);
        Assert.False(setup.CanRun);
    }

    // ---------------------------------------------------------------- 7. Per-row preview cache

    [Fact]
    public async Task Selecting_a_row_loads_its_mesh_once_and_reselecting_hits_the_cache()
    {
        var callsByPath = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        using ImportPartsViewModel vm = CreateVm(
            () => new[] { @"C:\cad\A.step", @"C:\cad\B.step" },
            previewOne: path =>
            {
                callsByPath[path] = callsByPath.GetValueOrDefault(path) + 1;
                return SamplePreview(Path.GetFileNameWithoutExtension(path));
            });

        await vm.AddFilesCommand.ExecuteAsync();
        await vm.WaitForPendingPreviewAsync();

        // Auto-selected A on add -> loaded once.
        Assert.Same(vm.Rows[0], vm.SelectedRow);
        Assert.NotNull(vm.PreviewScene);
        Assert.True(vm.PreviewScene.IsPartFrame);
        Assert.Equal(1, callsByPath[@"C:\cad\A.step"]);

        // Switch to B -> B loads once.
        vm.SelectedRow = vm.Rows[1];
        await vm.WaitForPendingPreviewAsync();
        Assert.Equal(1, callsByPath[@"C:\cad\B.step"]);
        Assert.Equal("B", vm.PreviewScene!.JobId);

        // Switch back to A -> cache hit, A is NOT loaded again.
        vm.SelectedRow = vm.Rows[0];
        await vm.WaitForPendingPreviewAsync();
        Assert.Equal(1, callsByPath[@"C:\cad\A.step"]);
        Assert.Equal("A", vm.PreviewScene!.JobId);
    }

    [Fact]
    public async Task An_unavailable_preview_shows_its_reason_and_clears_the_scene()
    {
        using ImportPartsViewModel vm = CreateVm(
            () => new[] { @"C:\cad\Broken.step" },
            previewOne: _ => PartPreviewOutcome.Unavailable("tessellation produced no triangles"));

        await vm.AddFilesCommand.ExecuteAsync();
        await vm.WaitForPendingPreviewAsync();

        Assert.Null(vm.PreviewScene);
        Assert.False(vm.HasPreviewScene);
        Assert.Contains("no triangles", vm.PreviewStatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    // ---------------------------------------------------------------- 8. SetupViewModel hand-off

    [Fact]
    public void Setup_receiving_an_import_result_updates_summary_enables_run_and_populates_part_files()
    {
        IReadOnlyList<SelectedPart> selected = PartDirectory.Select(
            new[] { @"C:\cad\A.step", @"C:\other\B.step", @"C:\other\C.step" },
            ImmutableArray.Create(
                new PartQuantity("A", 3),
                new PartQuantity("B", 1),
                new PartQuantity("C", 0)));

        var imported = new ImportPartsResult(
            selected,
            ImmutableArray.Create(
                new PartImportRowSnapshot(@"C:\cad\A.step", "A", PartRowStatus.Ready, "Tube 40x40x4", 860, null, 3),
                new PartImportRowSnapshot(@"C:\other\B.step", "B", PartRowStatus.Ready, "Tube 40x40x4", 420, null, 1),
                new PartImportRowSnapshot(@"C:\other\C.step", "C", PartRowStatus.Ready, "Tube 40x40x4", 200, null, 0)));

        var setup = new SetupViewModel(
            () => null,
            new AppSettings(OutputDirectory: @"C:\out"),
            importParts: _ => imported);

        Assert.False(setup.CanRun);

        setup.ImportPartsCommand.Execute(null);

        Assert.True(setup.HasImportedParts);
        Assert.True(setup.CanRun);
        Assert.Contains("2 parts", setup.PartsSummary, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("4 pieces", setup.PartsSummary, StringComparison.OrdinalIgnoreCase);

        PrototypeOptions options = setup.BuildOptions();
        Assert.Equal(new[] { @"C:\cad\A.step", @"C:\other\B.step" }, options.PartFiles.ToArray());
        Assert.Equal(
            new[] { new PartQuantity("A", 3), new PartQuantity("B", 1) },
            options.Quantities.ToArray());
    }

    // ---------------------------------------------------------------- 9. Window offscreen STA render

    [Fact]
    public void Import_window_renders_a_part_frame_mesh_with_one_body_and_is_not_blank()
    {
        int bodyCount = 0;
        int triangleCount = 0;
        int nonWhitePixels = 0;
        Exception? failure = null;

        var thread = new Thread(() =>
        {
            try
            {
                using ImportPartsViewModel vm = CreateVm(() => new[] { @"C:\cad\Part1.step" });
                vm.AddFilesCommand.ExecuteAsync().GetAwaiter().GetResult();
                vm.WaitForPendingPreviewAsync().GetAwaiter().GetResult();

                var window = new ImportPartsWindow(vm);
                var content = (FrameworkElement)window.Content;
                window.Content = null;

                const int width = 960;
                const int height = 640;
                var host = new System.Windows.Controls.Border
                {
                    Width = width,
                    Height = height,
                    Background = Brushes.White,
                    Child = content,
                };
                host.DataContext = vm;
                host.Measure(new Size(width, height));
                host.Arrange(new Rect(0, 0, width, height));
                host.UpdateLayout();

                bodyCount = window.PreviewViewportControl.BodyCount;
                triangleCount = window.PreviewViewportControl.TriangleCount;

                var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(host);
                byte[] pixels = new byte[width * height * 4];
                bitmap.CopyPixels(pixels, width * 4, 0);
                for (int i = 0; i < pixels.Length; i += 4)
                {
                    if (pixels[i] != 0xFF || pixels[i + 1] != 0xFF || pixels[i + 2] != 0xFF)
                    {
                        nonWhitePixels++;
                    }
                }
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(failure);
        Assert.Equal(1, bodyCount);
        Assert.Equal(12, triangleCount);
        Assert.True(nonWhitePixels > 0, "ImportPartsWindow render was blank");
    }

    // ---------------------------------------------------------------- 10. Phase 3B UX upgrades

    [Fact]
    public async Task Quantity_display_uses_clear_qty_wording_and_steppers_clamp_and_disable_on_failed()
    {
        using ImportPartsViewModel vm = CreateVm(
            () => new[] { @"C:\cad\Good.step", @"C:\cad\Bad.step" },
            recognizeOne: path => path.EndsWith("Bad.step", StringComparison.OrdinalIgnoreCase)
                ? Failed("broken")
                : Ready());

        await vm.AddFilesCommand.ExecuteAsync();

        PartImportRowViewModel good = vm.Rows[0];
        PartImportRowViewModel bad = vm.Rows[1];

        Assert.Equal("Qty: 1", good.QuantityDisplay);
        Assert.Equal("Excluded", bad.QuantityDisplay);
        Assert.False(bad.IncrementQuantityCommand.CanExecute(null));
        Assert.False(bad.DecrementQuantityCommand.CanExecute(null));

        Assert.True(good.IncrementQuantityCommand.CanExecute(null));
        good.IncrementQuantityCommand.Execute(null);
        Assert.Equal(2, good.Quantity);
        Assert.Equal("Qty: 2", good.QuantityDisplay);

        good.DecrementQuantityCommand.Execute(null);
        good.DecrementQuantityCommand.Execute(null);
        Assert.Equal(0, good.Quantity);
        Assert.True(good.IsSkipped);
        Assert.Equal("Skipped (0)", good.QuantityDisplay);
        Assert.False(good.DecrementQuantityCommand.CanExecute(null));

        // Clamp at upper bound MaxQuantity.
        good.SetQuantity(PartImportRowViewModel.MaxQuantity + 50);
        Assert.Equal(PartImportRowViewModel.MaxQuantity, good.Quantity);
        Assert.False(good.IncrementQuantityCommand.CanExecute(null));
    }

    [Fact]
    public async Task AddPathsAsync_expands_folders_recursively_for_cad_files_and_ignores_other_extensions()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "argent-import-paths-" + Guid.NewGuid().ToString("N"));
        string subDir = Path.Combine(tempDir, "nested");
        Directory.CreateDirectory(subDir);
        try
        {
            string stepFile = Path.Combine(tempDir, "Alpha.step");
            string igesFile = Path.Combine(subDir, "Beta.igs");
            string textFile = Path.Combine(subDir, "readme.txt");
            File.WriteAllText(stepFile, string.Empty);
            File.WriteAllText(igesFile, string.Empty);
            File.WriteAllText(textFile, string.Empty);

            using ImportPartsViewModel vm = CreateVm(() => null, pickFolder: () => tempDir);

            await vm.AddFolderCommand.ExecuteAsync();

            Assert.Equal(2, vm.Rows.Count);
            Assert.Equal(new[] { "Alpha", "Beta" }, vm.Rows.Select(r => r.Stem).ToArray());

            // Dragging an individual CAD file plus a non-CAD file adds only the CAD file.
            await vm.AddPathsAsync(new[] { @"C:\drop\Gamma.stp", @"C:\drop\notes.pdf" });
            Assert.Equal(3, vm.Rows.Count);
            Assert.Equal("Gamma", vm.Rows[2].Stem);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task SearchText_and_SelectedProfileFilter_filter_FilteredRows_without_mutating_Rows()
    {
        using ImportPartsViewModel vm = CreateVm(
            () => new[] { @"C:\cad\BeamA.step", @"C:\cad\PostB.step", @"C:\cad\BeamC.step" },
            recognizeOne: path => path.EndsWith("PostB.step", StringComparison.OrdinalIgnoreCase)
                ? Ready("RoundTube 60x3", 1200)
                : Ready("RectangularTube 40x40x4", 860));

        await vm.AddFilesCommand.ExecuteAsync();

        Assert.Equal(3, vm.Rows.Count);
        Assert.Equal(3, vm.FilteredRows.Count);
        Assert.Equal(
            new[] { ImportPartsViewModel.AllProfilesFilter, "RectangularTube 40x40x4", "RoundTube 60x3" },
            vm.ProfileFilters.ToArray());

        vm.SelectedProfileFilter = "RoundTube 60x3";
        Assert.Single(vm.FilteredRows);
        Assert.Equal("PostB", vm.FilteredRows[0].Stem);
        Assert.Equal(3, vm.Rows.Count);

        vm.SelectedProfileFilter = ImportPartsViewModel.AllProfilesFilter;
        vm.SearchText = "beam";
        Assert.Equal(new[] { "BeamA", "BeamC" }, vm.FilteredRows.Select(r => r.Stem).ToArray());
        Assert.Equal(3, vm.Rows.Count);

        vm.SearchText = string.Empty;
        Assert.Equal(3, vm.FilteredRows.Count);
    }

    [Fact]
    public async Task AssemblyMultiplier_scales_total_pieces_and_confirmed_quantities_while_preserving_per_assembly_snapshot()
    {
        using ImportPartsViewModel vm = CreateVm(() => new[] { @"C:\cad\A.step", @"C:\cad\B.step", @"C:\cad\C.step" });
        await vm.AddFilesCommand.ExecuteAsync();

        SetQuantity(vm.Rows[0], "3");
        SetQuantity(vm.Rows[1], "2");
        SetQuantity(vm.Rows[2], "0");

        vm.AssemblyMultiplier = 0;
        Assert.Equal(1, vm.AssemblyMultiplier);

        vm.AssemblyMultiplier = 4;
        Assert.Equal(4, vm.AssemblyMultiplier);
        Assert.Equal(20, vm.TotalActivePieces);

        vm.ConfirmCommand.Execute(null);

        Assert.NotNull(vm.Result);
        Assert.Equal(4, vm.Result.AssemblyMultiplier);
        Assert.Equal(2, vm.Result.SelectedParts.Count);
        Assert.Equal(12, vm.Result.SelectedParts.Single(p => p.Id == "A").Quantity);
        Assert.Equal(8, vm.Result.SelectedParts.Single(p => p.Id == "B").Quantity);
        Assert.Equal(20, vm.Result.TotalPieces);

        // Snapshot keeps per-assembly quantities so re-opening doesn't double-multiply.
        Assert.Equal(3, vm.Result.Rows.Single(r => r.Stem == "A").Quantity);
        Assert.Equal(2, vm.Result.Rows.Single(r => r.Stem == "B").Quantity);
        Assert.Equal(0, vm.Result.Rows.Single(r => r.Stem == "C").Quantity);
    }

    [Fact]
    public async Task ImportBomCommand_applies_quantities_case_insensitively_to_ready_rows_and_sets_status()
    {
        var bom = new Dictionary<string, int>
        {
            ["parta"] = 6,
            ["PARTB"] = 0,
            ["BadPart"] = 5,
            ["Unknown"] = 9,
        };

        using ImportPartsViewModel vm = CreateVm(
            () => new[] { @"C:\cad\PartA.step", @"C:\cad\PartB.step", @"C:\cad\PartC.step", @"C:\cad\BadPart.step" },
            recognizeOne: path => path.EndsWith("BadPart.step", StringComparison.OrdinalIgnoreCase)
                ? Failed("not cuttable")
                : Ready(),
            importBomQuantities: () => bom);

        await vm.AddFilesCommand.ExecuteAsync();

        Assert.True(vm.ImportBomCommand.CanExecute(null));
        vm.ImportBomCommand.Execute(null);

        Assert.Equal(6, vm.Rows[0].Quantity);
        Assert.Equal(0, vm.Rows[1].Quantity);
        Assert.True(vm.Rows[1].IsSkipped);
        Assert.Equal(1, vm.Rows[2].Quantity);
        Assert.Equal(1, vm.Rows[3].Quantity); // failed row untouched
        Assert.Equal("Applied BOM to 2 of 3 parts", vm.BomStatusMessage);
        Assert.True(vm.HasBomStatus);
    }

    // ---------------------------------------------------------------- 11. Phase 7B assembly split

    [Fact]
    public async Task SplitAssemblyCommand_adds_extracted_parts_with_auto_quantities_and_updates_status()
    {
        using ImportPartsViewModel withoutDelegate = CreateVm(() => null);
        Assert.False(withoutDelegate.CanSplitAssembly);
        Assert.False(withoutDelegate.SplitAssemblyCommand.CanExecute(null));

        var splitResponse = new AssemblySplitResponse(
            AssemblySplitProtocol.ProtocolVersion,
            "corr-1",
            Succeeded: true,
            TotalSolids: 6,
            Parts: new[]
            {
                new SplitPartDto("Leg", @"C:\asm\frame_split\Leg.step", Quantity: 4, VolumeMm3: 1000, SurfaceAreaMm2: 500, LengthApproxMm: 800),
                new SplitPartDto("Rail", @"C:\asm\frame_split\Rail.step", Quantity: 2, VolumeMm3: 2000, SurfaceAreaMm2: 900, LengthApproxMm: 1200),
            },
            FailureReason: null);

        using ImportPartsViewModel vm = CreateVm(
            () => null,
            splitAssembly: _ => Task.FromResult<AssemblySplitResponse?>(splitResponse));

        Assert.True(vm.CanSplitAssembly);
        Assert.True(vm.SplitAssemblyCommand.CanExecute(null));

        await vm.SplitAssemblyCommand.ExecuteAsync();

        Assert.False(vm.IsSplittingAssembly);
        Assert.True(vm.CanSplitAssembly);
        Assert.Equal(2, vm.Rows.Count);
        Assert.Equal("Leg", vm.Rows[0].Stem);
        Assert.Equal(4, vm.Rows[0].Quantity);
        Assert.True(vm.Rows[0].IsReady);
        Assert.Equal("Rail", vm.Rows[1].Stem);
        Assert.Equal(2, vm.Rows[1].Quantity);
        Assert.True(vm.Rows[1].IsReady);
        Assert.Equal(6, vm.TotalActivePieces);
        Assert.True(vm.HasBomStatus);
        Assert.Equal("Split assembly: 6 solids → 2 unique parts", vm.BomStatusMessage);
    }

    [Fact]
    public async Task SplitAssemblyCommand_reports_failure_honestly_and_ignores_cancel()
    {
        AssemblySplitResponse? nextResponse = null;
        using ImportPartsViewModel vm = CreateVm(
            () => null,
            splitAssembly: _ => Task.FromResult(nextResponse));

        // User cancelled file dialog (null response): no rows added, no error banner.
        await vm.SplitAssemblyCommand.ExecuteAsync();
        Assert.Empty(vm.Rows);
        Assert.False(vm.HasBomStatus);
        Assert.False(vm.IsSplittingAssembly);

        // Worker reported failure: honest failure reason surfaced in status message.
        nextResponse = new AssemblySplitResponse(
            AssemblySplitProtocol.ProtocolVersion,
            "corr-2",
            Succeeded: false,
            TotalSolids: 0,
            Parts: Array.Empty<SplitPartDto>(),
            FailureReason: "no solids found in assembly");

        await vm.SplitAssemblyCommand.ExecuteAsync();
        Assert.Empty(vm.Rows);
        Assert.True(vm.HasBomStatus);
        Assert.Contains("no solids found in assembly", vm.BomStatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.False(vm.IsSplittingAssembly);
    }

    [Fact]
    public void Preserves_initial_assembly_multiplier_and_never_selects_hidden_row_on_filtered_remove()
    {
        var initial = new[]
        {
            new PartImportRowSnapshot(@"C:\parts\Alpha.step", "Alpha", PartRowStatus.Ready, "Square 40x40x4", 500, null, 2),
            new PartImportRowSnapshot(@"C:\parts\Beta.step", "Beta", PartRowStatus.Ready, "Square 40x40x4", 800, null, 1),
        };

        using var vm = new ImportPartsViewModel(
            () => null,
            (_, _) => Task.FromResult<IReadOnlyList<PartRecognitionInfo>>(Array.Empty<PartRecognitionInfo>()),
            (_, _) => Task.FromResult(PartPreviewOutcome.Unavailable("stub")),
            initialRows: initial,
            initialAssemblyMultiplier: 4);

        Assert.Equal(4, vm.AssemblyMultiplier);
        Assert.Equal(12, vm.TotalActivePieces);

        // Filter down to Beta only, select Beta, and remove it -> FilteredRows becomes empty,
        // so SelectedRow must become null instead of silently jumping to hidden Alpha.
        vm.SearchText = "Beta";
        Assert.Single(vm.FilteredRows);
        vm.SelectedRow = vm.FilteredRows[0];
        vm.RemoveRowCommand.Execute(null);

        Assert.Empty(vm.FilteredRows);
        Assert.Single(vm.Rows);
        Assert.Null(vm.SelectedRow);
    }

    private static void SetQuantity(PartImportRowViewModel row, string text)
    {
        row.BeginEditQuantity();
        row.QuantityDraft = text;
        row.CommitEditQuantity();
    }
}
