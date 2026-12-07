using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Argent.Application;
using Argent.Desktop.Models;
using Argent.Desktop.ViewModels;
using Argent.Domain;

namespace Argent.Desktop.Tests;

public sealed class SetupViewModelTests
{
    [Fact]
    public void Defaults_come_from_the_supplied_app_settings()
    {
        var settings = new AppSettings(
            PartsDirectory: @"C:\parts",
            OutputDirectory: @"C:\out",
            StockLengthMm: 6500,
            StartGapMm: 12,
            InterPartGapMm: 4,
            RightClampDeadzoneMm: 25,
            KerfMm: 2,
            Strategy: "ffd",
            CommonCuts: true);

        SetupViewModel vm = Create(settings);

        Assert.Equal(@"C:\parts", vm.PartsDirectory);
        Assert.Equal(@"C:\out", vm.OutputDirectory);
        Assert.Equal(6500, vm.StockLengthMm);
        Assert.Equal(12, vm.StartGapMm);
        Assert.Equal(4, vm.InterPartGapMm);
        Assert.Equal(25, vm.RightClampDeadzoneMm);
        Assert.Equal(2, vm.KerfMm);
        Assert.Equal("ffd", vm.Strategy);
        Assert.True(vm.AllowCommonCuts);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-100)]
    public void Invalid_stock_disables_run(double stock)
    {
        SetupViewModel vm = Create();

        vm.StockLengthMm = stock;

        Assert.False(vm.IsValid);
        Assert.False(vm.RunCommand.CanExecute(null));
    }

    [Fact]
    public void Non_finite_stock_disables_run()
    {
        SetupViewModel vm = Create();

        vm.StockLengthMm = double.NaN;

        Assert.False(vm.RunCommand.CanExecute(null));
    }

    [Fact]
    public void Start_gap_plus_clamp_at_or_above_stock_disables_run()
    {
        SetupViewModel vm = Create();
        vm.StockLengthMm = 6000;
        vm.StartGapMm = 5000;
        vm.RightClampDeadzoneMm = 1000;

        Assert.False(vm.IsValid);
        Assert.False(vm.RunCommand.CanExecute(null));

        vm.RightClampDeadzoneMm = 999;

        Assert.True(vm.IsValid);
        Assert.True(vm.RunCommand.CanExecute(null));
    }

    [Fact]
    public void Negative_gap_disables_run()
    {
        SetupViewModel vm = Create();

        vm.InterPartGapMm = -0.5;

        Assert.False(vm.IsValid);
        Assert.False(vm.RunCommand.CanExecute(null));
    }

    [Fact]
    public void Valid_configuration_produces_the_exact_prototype_options()
    {
        SetupViewModel vm = Create();
        vm.PartsDirectory = @"C:\work\parts";
        vm.OutputDirectory = @"C:\work\out";
        vm.StockLengthMm = 4200;
        vm.StartGapMm = 7;
        vm.InterPartGapMm = 2.5;
        vm.RightClampDeadzoneMm = 33;
        vm.KerfMm = 1.2;
        vm.Strategy = "ffd";
        vm.AllowCommonCuts = true;

        PrototypeOptions? captured = null;
        vm.RunRequested += (_, options) => captured = options;

        Assert.True(vm.RunCommand.CanExecute(null));
        vm.RunCommand.Execute(null);

        Assert.NotNull(captured);
        Assert.Equal(@"C:\work\parts", captured.PartsDirectory);
        Assert.Equal(@"C:\work\out", captured.OutputDirectory);
        Assert.Equal(4200, captured.StockLengthMm);
        Assert.Equal(7, captured.StartGapMm);
        Assert.Equal(2.5, captured.InterPartGapMm);
        Assert.Equal(33, captured.RightClampDeadzoneMm);
        Assert.Equal(1.2, captured.KerfMm);
        Assert.Equal("ffd", captured.Strategy);
        Assert.Equal("STEP", captured.Format);
        Assert.Equal(TimeSpan.FromMinutes(15), captured.Timeout);
        Assert.True(captured.AllowCommonCuts);
    }

    [Fact]
    public void Picker_delegates_fill_the_fields()
    {
        var folders = new Queue<string?>(new[] { @"C:\picked\parts", @"C:\picked\out" });
        var vm = new SetupViewModel(() => folders.Dequeue(), new AppSettings());

        vm.BrowsePartsCommand.Execute(null);
        vm.BrowseOutputCommand.Execute(null);

        Assert.Equal(@"C:\picked\parts", vm.PartsDirectory);
        Assert.Equal(@"C:\picked\out", vm.OutputDirectory);
    }

    [Fact]
    public void Missing_paths_disable_run_even_when_settings_are_valid()
    {
        SetupViewModel vm = Create();
        vm.OutputDirectory = "";

        Assert.True(vm.IsValid);
        Assert.False(vm.RunCommand.CanExecute(null));
    }

    [Fact]
    public void Run_is_disabled_while_a_job_is_running()
    {
        SetupViewModel vm = Create();

        Assert.True(vm.RunCommand.CanExecute(null));
        vm.IsRunning = true;

        Assert.False(vm.RunCommand.CanExecute(null));
    }

    [Fact]
    public void Validation_message_names_the_first_blocking_reason()
    {
        SetupViewModel vm = Create();
        vm.PartsDirectory = "";

        Assert.Equal("Import parts and select an output folder.", vm.ValidationMessage);

        vm.PartsDirectory = @"C:\parts";
        vm.StockLengthMm = 0;

        Assert.Equal("Stock length must be a finite number greater than 0.", vm.ValidationMessage);

        vm.StockLengthMm = 6500;

        Assert.Equal(string.Empty, vm.ValidationMessage);
    }

    [Fact]
    public void Per_bar_rack_validation_rejects_short_bar_when_start_gap_plus_clamp_exhausts_it()
    {
        SetupViewModel vm = Create();
        vm.StockRows.Clear();
        vm.StockRows.Add(new StockRowViewModel(6000, 1));
        vm.StockRows.Add(new StockRowViewModel(12000, 1));
        vm.StartGapMm = 0;
        vm.RightClampDeadzoneMm = 6000;

        Assert.False(vm.IsValid);
        Assert.False(vm.RunCommand.CanExecute(null));
        Assert.Contains("row 1", vm.ValidationMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("6000", vm.ValidationMessage, StringComparison.OrdinalIgnoreCase);

        vm.RightClampDeadzoneMm = 5999;

        Assert.True(vm.IsValid);
        Assert.True(vm.RunCommand.CanExecute(null));
    }

    [Fact]
    public void RecentJobItems_are_newest_first_and_LoadRecentJob_sets_folder_and_clears_imported_parts()
    {
        var older = new RecentJob(new DateTimeOffset(2026, 11, 1, 9, 0, 0, TimeSpan.Zero), @"C:\jobs\older", 2);
        var newer = new RecentJob(new DateTimeOffset(2026, 11, 2, 10, 30, 0, TimeSpan.Zero), @"C:\jobs\newer", 5);
        AppSettings settings = new AppSettings(OutputDirectory: @"C:\out")
            .WithRecentJob(older)
            .WithRecentJob(newer);

        IReadOnlyList<SelectedPart> selected = PartDirectory.Select(
            new[] { @"C:\cad\A.step" },
            ImmutableArray.Create(new PartQuantity("A", 2)));
        var imported = new ImportPartsResult(
            selected,
            ImmutableArray.Create(new PartImportRowSnapshot(@"C:\cad\A.step", "A", PartRowStatus.Ready, "Tube", 500, null, 2)));

        var vm = new SetupViewModel(() => null, settings, importParts: _ => imported);

        Assert.True(vm.HasRecentJobs);
        Assert.Equal(2, vm.RecentJobItems.Count);
        Assert.Equal(newer, vm.RecentJobItems[0]);
        Assert.Equal(older, vm.RecentJobItems[1]);

        vm.ImportPartsCommand.Execute(null);
        Assert.True(vm.HasImportedParts);

        Assert.True(vm.LoadRecentJobCommand.CanExecute(older));
        vm.LoadRecentJobCommand.Execute(older);

        Assert.False(vm.HasImportedParts);
        Assert.Equal(@"C:\jobs\older", vm.PartsDirectory);
        Assert.Equal(@"Folder: C:\jobs\older", vm.PartsSummary);
    }

    [Fact]
    public void Save_and_open_job_commands_invoke_delegates_and_events()
    {
        int saved = 0;
        int opened = 0;
        int saveEvents = 0;
        int openEvents = 0;

        var vm = new SetupViewModel(
            () => null,
            new AppSettings(PartsDirectory: @"C:\parts", OutputDirectory: @"C:\out"),
            saveJob: () => saved++,
            openJob: () => opened++);
        vm.SaveJobRequested += (_, _) => saveEvents++;
        vm.OpenJobRequested += (_, _) => openEvents++;

        Assert.True(vm.SaveJobCommand.CanExecute(null));
        Assert.True(vm.OpenJobCommand.CanExecute(null));

        vm.SaveJobCommand.Execute(null);
        vm.OpenJobCommand.Execute(null);

        Assert.Equal(1, saved);
        Assert.Equal(1, opened);
        Assert.Equal(1, saveEvents);
        Assert.Equal(1, openEvents);
    }

    [Fact]
    public void Job_document_and_saved_parts_round_trip_through_setup()
    {
        var saved = new System.Collections.Generic.List<AppSettings>();
        var defaults = new AppSettings(
            PartsDirectory: @"C:\parts",
            OutputDirectory: @"C:\out",
            StockLengthMm: 6000,
            KerfMm: 1.5,
            CommonCuts: true,
            StockBatches: System.Collections.Immutable.ImmutableArray.Create(
                new Argent.Domain.StockBatch(3000, 2),
                new Argent.Domain.StockBatch(6000, int.MaxValue)),
            SavedParts: System.Collections.Immutable.ImmutableArray.Create(
                new SavedPartEntry(@"C:\parts\P1.step", 4),
                new SavedPartEntry(@"C:\parts\P2.step", 0)),
            AssemblyMultiplier: 3);

        var vm = new SetupViewModel(() => null, defaults, saved.Add);

        Assert.True(vm.HasImportedParts);
        Assert.Contains("12 pieces", vm.PartsSummary);
        Assert.Contains("×3", vm.PartsSummary);
        Assert.Contains("1 skipped", vm.PartsSummary);

        JobDocument doc = vm.ToJobDocument();
        var other = Create();
        other.ApplyJobDocument(doc);

        Assert.Equal(vm.OutputDirectory, other.OutputDirectory);
        Assert.Equal(1.5, other.KerfMm);
        Assert.True(other.AllowCommonCuts);
        Assert.Equal(2, other.StockRows.Count);
        Assert.True(other.HasImportedParts);
        Assert.Contains("12 pieces", other.PartsSummary);
    }

    [Fact]
    public void Auto_strategy_is_accepted_and_strategies_match_catalog()
    {
        SetupViewModel vm = Create();

        Assert.Equal(
            StrategyCatalog.All.Select(option => option.Key).ToArray(),
            vm.Strategies);

        vm.Strategy = "auto";
        Assert.True(vm.IsValid);
        Assert.True(vm.RunCommand.CanExecute(null));
        Assert.Equal("auto", vm.BuildOptions().Strategy);
        Assert.False(string.IsNullOrWhiteSpace(vm.StrategyDescription));

        vm.Strategy = "not-a-strategy";
        Assert.False(vm.IsValid);
        Assert.False(vm.RunCommand.CanExecute(null));
    }

    [Fact]
    public void Objective_round_trips_through_settings_job_document_and_build_options()
    {
        var saved = new List<AppSettings>();
        var defaults = new AppSettings(
            PartsDirectory: @"C:\parts",
            OutputDirectory: @"C:\out",
            Strategy: "auto",
            Objective: NestObjective.MaximizeLongestRemnant);

        var vm = new SetupViewModel(() => null, defaults, saved.Add);

        Assert.Equal(NestObjective.MaximizeLongestRemnant, vm.Objective);
        Assert.Equal(2, vm.ObjectiveOptions.Count);
        Assert.Contains(vm.ObjectiveOptions, o => o.Value == NestObjective.MinimizeStocks && o.DisplayName == "Minimize bars used");
        Assert.Contains(vm.ObjectiveOptions, o => o.Value == NestObjective.MaximizeLongestRemnant && o.DisplayName == "Maximize single longest remnant");
        Assert.Equal(NestObjective.MaximizeLongestRemnant, vm.BuildOptions().Objective);

        vm.RunCommand.Execute(null);
        AppSettings snapshot = Assert.Single(saved);
        Assert.Equal(NestObjective.MaximizeLongestRemnant, snapshot.Objective);

        JobDocument doc = vm.ToJobDocument();
        Assert.Equal(NestObjective.MaximizeLongestRemnant, doc.Objective);

        SetupViewModel restored = Create();
        restored.ApplyJobDocument(doc);
        Assert.Equal(NestObjective.MaximizeLongestRemnant, restored.Objective);
        Assert.Equal(NestObjective.MaximizeLongestRemnant, restored.BuildOptions().Objective);
    }

    [Fact]
    public void Profile_rack_rows_prefill_validate_group_and_round_trip()
    {
        IReadOnlyList<SelectedPart> selected = PartDirectory.Select(
            new[] { @"C:\cad\A.step", @"C:\cad\B.step" },
            ImmutableArray.Create(new PartQuantity("A", 1), new PartQuantity("B", 1)));
        var imported = new ImportPartsResult(
            selected,
            ImmutableArray.Create(
                new PartImportRowSnapshot(@"C:\cad\A.step", "A", PartRowStatus.Ready, "Square 50x50x3", 500, null, 1),
                new PartImportRowSnapshot(@"C:\cad\B.step", "B", PartRowStatus.Ready, "Round 60x3", 800, null, 1)));

        var saved = new List<AppSettings>();
        var vm = new SetupViewModel(
            () => null,
            new AppSettings(PartsDirectory: @"C:\parts", OutputDirectory: @"C:\out"),
            persist: saved.Add,
            importParts: _ => imported);

        Assert.False(vm.HasProfileRackRows);
        vm.ImportPartsCommand.Execute(null);

        // First add picks first recognized profile; second picks next; third falls back.
        vm.AddProfileRackRowCommand.Execute(null);
        Assert.True(vm.HasProfileRackRows);
        Assert.Equal("Square 50x50x3", vm.ProfileRackRows[0].ProfileLabel);

        vm.AddProfileRackRowCommand.Execute(null);
        Assert.Equal("Round 60x3", vm.ProfileRackRows[1].ProfileLabel);

        vm.AddProfileRackRowCommand.Execute(null);
        Assert.Equal("RectangularTube 40x40x4", vm.ProfileRackRows[2].ProfileLabel);

        vm.RemoveProfileRackRowCommand.Execute(vm.ProfileRackRows[2]);
        Assert.Equal(2, vm.ProfileRackRows.Count);

        // Validation: blank label, non-positive length, unusable span, zero finite count, duplicate length per profile.
        vm.ProfileRackRows[0].ProfileLabel = "   ";
        Assert.False(vm.IsValid);
        vm.ProfileRackRows[0].ProfileLabel = "Square 50x50x3";
        Assert.True(vm.IsValid);

        vm.ProfileRackRows[0].LengthMm = 0;
        Assert.False(vm.IsValid);
        vm.ProfileRackRows[0].LengthMm = 6000;
        Assert.True(vm.IsValid);

        vm.StartGapMm = 500;
        vm.RightClampDeadzoneMm = 500;
        vm.ProfileRackRows[0].LengthMm = 1000;
        Assert.False(vm.IsValid);
        vm.ProfileRackRows[0].LengthMm = 6000;
        Assert.True(vm.IsValid);

        vm.ProfileRackRows[0].IsUnlimited = false;
        vm.ProfileRackRows[0].FiniteCount = 0;
        Assert.False(vm.IsValid);
        vm.ProfileRackRows[0].FiniteCount = 4;
        Assert.True(vm.IsValid);

        // Add second length for the same profile (different casing) to test case-insensitive grouping.
        vm.ProfileRackRows.Add(new ProfileRackRowViewModel("square 50x50x3", 3000, 2));
        Assert.True(vm.IsValid);

        // Duplicate length for the same profile (case-insensitive) must be rejected.
        vm.ProfileRackRows[2].LengthMm = 6000;
        Assert.False(vm.IsValid);
        vm.ProfileRackRows[2].LengthMm = 3000;
        Assert.True(vm.IsValid);

        PrototypeOptions options = vm.BuildOptions();
        Assert.Equal(2, options.ProfileStockRacks.Length);
        ProfileStockRack squareRack = options.ProfileStockRacks.Single(r =>
            r.ProfileLabel.Equals("Square 50x50x3", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(2, squareRack.StockBatches.Length);
        Assert.Contains(new StockBatch(6000, 4), squareRack.StockBatches);
        Assert.Contains(new StockBatch(3000, 2), squareRack.StockBatches);

        vm.RunCommand.Execute(null);
        AppSettings snapshot = Assert.Single(saved);
        Assert.Equal(2, snapshot.ProfileStockRacks.Length);

        JobDocument doc = vm.ToJobDocument();
        SetupViewModel restored = Create();
        restored.ApplyJobDocument(doc);
        Assert.True(restored.HasProfileRackRows);
        Assert.Equal(3, restored.ProfileRackRows.Count);
        Assert.Equal(2, restored.BuildOptions().ProfileStockRacks.Length);

        var fromSettings = new SetupViewModel(() => null, snapshot);
        Assert.Equal(3, fromSettings.ProfileRackRows.Count);
    }

    [Fact]
    public void ProfileRackRowViewModel_syncs_structured_category_dimensions_and_material_with_profile_label()
    {
        var row = new ProfileRackRowViewModel(
            StockProfileCategory.RectangularTube,
            "40x60x2",
            6000,
            5,
            materialKey: "ss304");

        Assert.Equal(StockProfileCategory.RectangularTube, row.Category);
        Assert.Equal("40x60x2", row.DimensionsSpec);
        Assert.Equal("RectangularTube 60x40x2", row.ProfileLabel);
        Assert.Equal("ss304", row.MaterialKey);
        Assert.False(row.IsUnlimited);
        Assert.Equal(5, row.FiniteCount);
        Assert.Equal(5, row.Count);

        int changeCount = 0;
        row.Changed += (_, _) => changeCount++;

        row.Category = StockProfileCategory.RoundPipe;
        row.DimensionsSpec = "Ø32x2";
        Assert.Equal("RoundPipe 32x2", row.ProfileLabel);

        row.MaterialKey = "al6061";
        Assert.Equal("al6061", row.MaterialKey);
        Assert.True(changeCount >= 3);

        // Setting ProfileLabel directly parses back into Category + DimensionsSpec.
        row.ProfileLabel = "Channel 80x45x7.789w5.5";
        Assert.Equal(StockProfileCategory.Channel, row.Category);
        Assert.Equal("80x45x7.789w5.5", row.DimensionsSpec);

        row.ProfileLabel = "Angle 110x110x9";
        Assert.Equal(StockProfileCategory.Angle, row.Category);
        Assert.Equal("110x110x9", row.DimensionsSpec);

        row.ProfileLabel = "IBeam 96x100x8w5";
        Assert.Equal(StockProfileCategory.IBeam, row.Category);
        Assert.Equal("100x96x8w5", row.DimensionsSpec);
    }

    [Fact]
    public void DefaultMaterialKey_and_categorized_stock_rows_validate_group_and_persist_through_settings_and_job_document()
    {
        var saved = new List<AppSettings>();
        var vm = new SetupViewModel(
            () => null,
            new AppSettings(PartsDirectory: @"C:\parts", OutputDirectory: @"C:\out", MaterialKey: "s355"),
            persist: saved.Add);

        Assert.Equal("s355", vm.DefaultMaterialKey);
        Assert.Equal(7, vm.MaterialPresets.Length);
        Assert.Equal(5, vm.ProfileCategoryOptions.Count);
        Assert.Contains(vm.ProfileCategoryOptions, o => o.Value == StockProfileCategory.IBeam);

        vm.DefaultMaterialKey = "ss304";
        Assert.Equal("ss304", vm.DefaultMaterialKey);
        Assert.Equal(7930.0, vm.MaterialSpec.DensityKgPerM3);
        Assert.Equal("ss304", vm.BuildOptions().DefaultMaterialKey);

        // Two rows using rotated dimension specs "40x60x2" and "60x40x2" normalize to the SAME canonical profile.
        vm.ProfileRackRows.Add(new ProfileRackRowViewModel(StockProfileCategory.RectangularTube, "40x60x2", 6000, 5, "al6061"));
        vm.ProfileRackRows.Add(new ProfileRackRowViewModel(StockProfileCategory.RectangularTube, "60x40x2", 3000, 2, "al6061"));
        Assert.True(vm.IsValid);

        // Duplicate length across "40x60x2" and "60x40x2" must be caught by validation.
        vm.ProfileRackRows[1].LengthMm = 6000;
        Assert.False(vm.IsValid);
        vm.ProfileRackRows[1].LengthMm = 3000;
        Assert.True(vm.IsValid);

        PrototypeOptions opts = vm.BuildOptions();
        ProfileStockRack grouped = Assert.Single(opts.ProfileStockRacks);
        Assert.Equal("RectangularTube 60x40x2", grouped.ProfileLabel);
        Assert.Equal(StockProfileCategory.RectangularTube, grouped.Category);
        Assert.Equal("al6061", grouped.MaterialKey);
        Assert.Equal(2, grouped.StockBatches.Length);

        // Round-trip through AppSettings snapshot and JobDocument.
        vm.RunCommand.Execute(null);
        AppSettings snapshot = Assert.Single(saved);
        Assert.Equal("ss304", snapshot.MaterialKey);
        Assert.Equal("al6061", Assert.Single(snapshot.ProfileStockRacks).MaterialKey);
        Assert.Equal(StockProfileCategory.RectangularTube, Assert.Single(snapshot.ProfileStockRacks).Category);

        var fromSettings = new SetupViewModel(() => null, snapshot);
        Assert.Equal("ss304", fromSettings.DefaultMaterialKey);
        Assert.Equal(2, fromSettings.ProfileRackRows.Count);
        Assert.All(fromSettings.ProfileRackRows, r =>
        {
            Assert.Equal(StockProfileCategory.RectangularTube, r.Category);
            Assert.Equal("al6061", r.MaterialKey);
        });

        JobDocument doc = vm.ToJobDocument();
        Assert.Equal("ss304", doc.MaterialKey);
        var fromDoc = Create();
        fromDoc.ApplyJobDocument(doc);
        Assert.Equal("ss304", fromDoc.DefaultMaterialKey);
        Assert.Equal(2, fromDoc.ProfileRackRows.Count);
        Assert.Equal("al6061", fromDoc.ProfileRackRows[0].MaterialKey);
        Assert.Equal(StockProfileCategory.RectangularTube, fromDoc.ProfileRackRows[0].Category);
    }

    [Fact]
    public void PopulateProfileRackFromImportedCommand_adds_missing_unique_recognized_profiles_with_default_material()
    {
        IReadOnlyList<SelectedPart> selected = PartDirectory.Select(
            new[] { @"C:\cad\A.step", @"C:\cad\B.step", @"C:\cad\C.step", @"C:\cad\D.step" },
            ImmutableArray.Create(
                new PartQuantity("A", 2),
                new PartQuantity("B", 1),
                new PartQuantity("C", 3),
                new PartQuantity("D", 1)));
        var imported = new ImportPartsResult(
            selected,
            ImmutableArray.Create(
                new PartImportRowSnapshot(@"C:\cad\A.step", "A", PartRowStatus.Ready, "RectangularTube 40x40x2", 500, null, 2),
                new PartImportRowSnapshot(@"C:\cad\B.step", "B", PartRowStatus.Ready, "RectangularTube 40x40x2", 800, null, 1),
                new PartImportRowSnapshot(@"C:\cad\C.step", "C", PartRowStatus.Ready, "RectangularTube 60x40x2", 1200, null, 3),
                new PartImportRowSnapshot(@"C:\cad\D.step", "D", PartRowStatus.Failed, "RoundPipe 32x2", null, "bad solid", 1)));

        var vm = new SetupViewModel(
            () => null,
            new AppSettings(PartsDirectory: @"C:\parts", OutputDirectory: @"C:\out"),
            importParts: _ => imported);

        Assert.False(vm.PopulateProfileRackFromImportedCommand.CanExecute(null));

        vm.DefaultMaterialKey = "ss304";
        vm.ImportPartsCommand.Execute(null);
        Assert.True(vm.PopulateProfileRackFromImportedCommand.CanExecute(null));

        // Pre-add 40x40x2 manually so Populate only adds the missing 60x40x2 profile.
        vm.ProfileRackRows.Add(new ProfileRackRowViewModel(StockProfileCategory.RectangularTube, "40x40x2", 6000, 4, "s235"));

        vm.PopulateProfileRackFromImportedCommand.Execute(null);

        Assert.Equal(2, vm.ProfileRackRows.Count);
        Assert.Equal("RectangularTube 40x40x2", vm.ProfileRackRows[0].ProfileLabel);
        Assert.Equal(4, vm.ProfileRackRows[0].FiniteCount);

        ProfileRackRowViewModel added = vm.ProfileRackRows[1];
        Assert.Equal(StockProfileCategory.RectangularTube, added.Category);
        Assert.Equal("60x40x2", added.DimensionsSpec);
        Assert.Equal("RectangularTube 60x40x2", added.ProfileLabel);
        Assert.Equal(6000, added.LengthMm);
        Assert.False(added.IsUnlimited);
        Assert.Equal(1, added.FiniteCount);
        Assert.Equal("ss304", added.MaterialKey);

        // Executing again is idempotent (no duplicate rows added).
        vm.PopulateProfileRackFromImportedCommand.Execute(null);
        Assert.Equal(2, vm.ProfileRackRows.Count);
    }

    [Fact]
    public void LoadRemnantsIntoRackCommand_merges_saved_remnants_and_clear_empties_store()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "argent-setup-rem-" + Guid.NewGuid().ToString("N"));
        string remnantsPath = Path.Combine(tempDir, "remnants.json");
        try
        {
            RemnantInventoryStore.SaveTo(remnantsPath, new[]
            {
                new RemnantStockItem("REM-SQ-001", "40x40x4", 1500, DateTimeOffset.UtcNow, "job-1"),
                new RemnantStockItem("REM-SQ-002", "40x40x4", 1500, DateTimeOffset.UtcNow, "job-1"),
                new RemnantStockItem("REM-SQ-003", "40x40x4", 1250, DateTimeOffset.UtcNow, "job-1"),
                new RemnantStockItem("REM-RECT-001", "RectangularTube 60x40x2", 2100, DateTimeOffset.UtcNow, "job-2"),
            });

            var settings = new AppSettings(
                PartsDirectory: @"C:\parts",
                OutputDirectory: @"C:\out",
                MaterialKey: "ss304",
                ProfileStockRacks: ImmutableArray.Create(
                    new ProfileStockRack(
                        "RectangularTube 40x40x4",
                        ImmutableArray.Create(
                            new StockBatch(1500, 1),
                            new StockBatch(6000, int.MaxValue)),
                        MaterialKey: "s355",
                        Category: StockProfileCategory.RectangularTube)));

            var vm = new SetupViewModel(() => null, settings, remnantsStorePath: remnantsPath);

            Assert.True(vm.HasSavedRemnants);
            Assert.Equal(4, vm.SavedRemnantCount);
            Assert.Equal("4 saved remnants on rack (total 6350 mm)", vm.SavedRemnantsSummary);
            Assert.True(vm.LoadRemnantsIntoRackCommand.CanExecute(null));
            Assert.True(vm.ClearSavedRemnantsCommand.CanExecute(null));

            vm.LoadRemnantsIntoRackCommand.Execute(null);

            Assert.Equal(4, vm.ProfileRackRows.Count);
            ProfileRackRowViewModel merged1500 = vm.ProfileRackRows.Single(r => r.LengthMm == 1500);
            Assert.False(merged1500.IsUnlimited);
            Assert.Equal(3, merged1500.Count); // 1 existing + 2 saved remnants
            Assert.Equal("s355", merged1500.MaterialKey);

            ProfileRackRowViewModel added1250 = vm.ProfileRackRows.Single(r => r.LengthMm == 1250);
            Assert.False(added1250.IsUnlimited);
            Assert.Equal(1, added1250.Count);
            Assert.Equal("s355", added1250.MaterialKey); // inherited from matching 40x40x4 row

            ProfileRackRowViewModel addedRect = vm.ProfileRackRows.Single(r => r.LengthMm == 2100);
            Assert.Equal(StockProfileCategory.RectangularTube, addedRect.Category);
            Assert.Equal("60x40x2", addedRect.DimensionsSpec);
            Assert.Equal(1, addedRect.Count);
            Assert.Equal("ss304", addedRect.MaterialKey);

            ProfileRackRowViewModel kept6000 = vm.ProfileRackRows.Single(r => r.LengthMm == 6000);
            Assert.True(kept6000.IsUnlimited);

            vm.ClearSavedRemnantsCommand.Execute(null);

            Assert.False(vm.HasSavedRemnants);
            Assert.Equal(0, vm.SavedRemnantCount);
            Assert.Equal("No saved remnants", vm.SavedRemnantsSummary);
            Assert.False(vm.LoadRemnantsIntoRackCommand.CanExecute(null));
            Assert.Empty(RemnantInventoryStore.LoadFrom(remnantsPath));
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
    public void Strict_categorized_rack_disables_fallback_validates_rows_and_round_trips()
    {
        var saved = new List<AppSettings>();
        var vm = new SetupViewModel(
            () => null,
            new AppSettings(PartsDirectory: @"C:\parts", OutputDirectory: @"C:\out"),
            persist: saved.Add);

        Assert.True(vm.AllowUnlistedProfileFallback);
        vm.AllowUnlistedProfileFallback = false;

        // Empty categorized rack with fallback off blocks Run.
        Assert.False(vm.IsValid);
        Assert.False(vm.RunCommand.CanExecute(null));
        Assert.Contains("Add at least one stock profile", vm.ValidationMessage);

        // Even an invalid fallback row length should not block when fallback is turned off.
        vm.StockRows[0].LengthMm = 0;

        vm.ProfileRackRows.Add(new ProfileRackRowViewModel(StockProfileCategory.RectangularTube, "40x40x2", 6000, 4, "s235"));
        Assert.True(vm.IsValid);
        Assert.True(vm.RunCommand.CanExecute(null));
        Assert.Equal(6000, vm.StockLengthMm);

        PrototypeOptions opts = vm.BuildOptions();
        Assert.False(opts.AllowUnlistedProfileFallback);
        Assert.True(opts.StockBatches.IsDefaultOrEmpty);
        Assert.Single(opts.ProfileStockRacks);

        vm.RunCommand.Execute(null);
        AppSettings snapshot = Assert.Single(saved);
        Assert.False(snapshot.AllowUnlistedProfileFallback);

        JobDocument doc = vm.ToJobDocument();
        Assert.False(doc.AllowUnlistedProfileFallback);

        SetupViewModel restored = Create();
        restored.ApplyJobDocument(doc);
        Assert.False(restored.AllowUnlistedProfileFallback);
        Assert.Single(restored.ProfileRackRows);
    }

    [Fact]
    public void HeadTrimMm_validates_and_round_trips_through_settings_job_document_and_options()
    {
        var saved = new List<AppSettings>();
        var defaults = new AppSettings(
            PartsDirectory: @"C:\parts",
            OutputDirectory: @"C:\out",
            StockLengthMm: 6000,
            StartGapMm: 10,
            KerfMm: 2,
            HeadTrimMm: 15);

        var vm = new SetupViewModel(() => null, defaults, persist: saved.Add);
        Assert.Equal(15.0, vm.HeadTrimMm, 6);
        Assert.True(vm.IsValid);
        Assert.Equal(15.0, vm.BuildOptions().HeadTrimMm, 6);

        // Negative and non-finite head trim disable Run.
        vm.HeadTrimMm = -1;
        Assert.False(vm.IsValid);
        Assert.Contains("Head trim", vm.ValidationMessage, StringComparison.OrdinalIgnoreCase);

        vm.HeadTrimMm = double.NaN;
        Assert.False(vm.IsValid);

        // StartGap (10) + HeadTrim (5938) + Kerf (2) + RightClamp (50) = 6000 >= StockLength (6000) -> invalid.
        vm.RightClampDeadzoneMm = 50;
        vm.HeadTrimMm = 5938;
        Assert.False(vm.IsValid);
        Assert.Contains("head trim", vm.ValidationMessage, StringComparison.OrdinalIgnoreCase);

        // 1 mm shorter -> valid.
        vm.HeadTrimMm = 5937;
        Assert.True(vm.IsValid);

        // Round-trip through Run (AppSettings snapshot) and JobDocument.
        vm.HeadTrimMm = 20;
        vm.RunCommand.Execute(null);
        AppSettings snapshot = Assert.Single(saved);
        Assert.Equal(20.0, snapshot.HeadTrimMm, 6);

        JobDocument doc = vm.ToJobDocument();
        Assert.Equal(20.0, doc.HeadTrimMm, 6);

        SetupViewModel restored = Create();
        restored.ApplyJobDocument(doc);
        Assert.Equal(20.0, restored.HeadTrimMm, 6);
        Assert.Equal(20.0, restored.BuildOptions().HeadTrimMm, 6);
    }

    [Fact]
    public void LoadRecentJob_with_embedded_JobDocument_restores_all_fields_parts_racks_and_fires_RecentJobLoaded()
    {
        var saved = new List<AppSettings>();
        var doc = new JobDocument(
            Version: JobDocument.CurrentVersion,
            PartsDirectory: @"C:\jobs\alpha",
            OutputDirectory: @"C:\out\alpha",
            Parts: ImmutableArray.Create(
                new SavedPartEntry(@"C:\jobs\alpha\BeamA.igs", 3),
                new SavedPartEntry(@"C:\jobs\alpha\BraceB.igs", 2)),
            AssemblyMultiplier: 4,
            StockLengthMm: 12000,
            StockBatches: ImmutableArray.Create(
                new StockBatch(6000, 5),
                new StockBatch(12000, 2)),
            RemnantThresholdMm: 420,
            StartGapMm: 8,
            InterPartGapMm: 5,
            RightClampDeadzoneMm: 180,
            KerfMm: 2.5,
            Strategy: "ffd",
            CommonCuts: true,
            PreviewMesh: true,
            Objective: NestObjective.MaximizeLongestRemnant,
            ProfileStockRacks: ImmutableArray.Create(
                new ProfileStockRack(
                    "RectangularTube 60x40x3",
                    ImmutableArray.Create(new StockBatch(6000, 4)),
                    "ss304",
                    StockProfileCategory.RectangularTube)),
            MaterialKey: "ss304",
            AllowUnlistedProfileFallback: true,
            HeadTrimMm: 12);

        var recent = new RecentJob(
            new DateTimeOffset(2026, 12, 1, 14, 0, 0, TimeSpan.Zero),
            @"C:\jobs\alpha",
            StockCount: 3,
            Job: doc,
            SnapshotId: "snap-alpha");

        AppSettings initial = new AppSettings(
            PartsDirectory: @"C:\jobs\other",
            OutputDirectory: @"C:\out\other",
            StockLengthMm: 3000,
            KerfMm: 0,
            Strategy: "best-fit",
            CommonCuts: false).WithRecentJob(recent);

        var vm = new SetupViewModel(() => null, initial, persist: saved.Add);
        RecentJob? loadedEventArg = null;
        vm.RecentJobLoaded += (_, job) => loadedEventArg = job;

        Assert.True(vm.LoadRecentJobCommand.CanExecute(recent));
        vm.LoadRecentJobCommand.Execute(recent);

        Assert.Same(recent, loadedEventArg);
        Assert.Equal(@"C:\jobs\alpha", vm.PartsDirectory);
        Assert.Equal(@"C:\out\alpha", vm.OutputDirectory);
        Assert.True(vm.HasImportedParts);
        Assert.Contains("2 parts · 20 pieces (×4)", vm.PartsSummary);
        Assert.Equal(420, vm.RemnantThresholdMm);
        Assert.Equal(8, vm.StartGapMm);
        Assert.Equal(12, vm.HeadTrimMm);
        Assert.Equal(5, vm.InterPartGapMm);
        Assert.Equal(180, vm.RightClampDeadzoneMm);
        Assert.Equal(2.5, vm.KerfMm);
        Assert.Equal("ffd", vm.Strategy);
        Assert.True(vm.AllowCommonCuts);
        Assert.True(vm.PreviewMesh);
        Assert.Equal(NestObjective.MaximizeLongestRemnant, vm.Objective);
        Assert.Equal("ss304", vm.DefaultMaterialKey);
        Assert.Equal(2, vm.StockRows.Count);
        Assert.Single(vm.ProfileRackRows);
        Assert.Equal("RectangularTube 60x40x3", vm.ProfileRackRows[0].ProfileLabel);

        PrototypeOptions opts = vm.BuildOptions();
        Assert.Equal(2, opts.PartFiles.Length);
        Assert.Equal(3 * 4, opts.Quantities.Single(q => q.Stem == "BeamA").Quantity);
        Assert.Equal(2 * 4, opts.Quantities.Single(q => q.Stem == "BraceB").Quantity);
        Assert.Single(saved);
    }

    [Fact]
    public void BuildOptions_infers_IGES_format_when_folder_contains_only_iges_files_and_no_imported_parts()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "argent-iges-infer-" + Guid.NewGuid().ToString("N"));
        string igesDir = Path.Combine(tempDir, "iges");
        string stepDir = Path.Combine(tempDir, "step");
        Directory.CreateDirectory(igesDir);
        Directory.CreateDirectory(stepDir);

        try
        {
            File.WriteAllText(Path.Combine(igesDir, "Part1.igs"), "stub");
            File.WriteAllText(Path.Combine(stepDir, "Part1.step"), "stub");

            var igesVm = Create(new AppSettings(PartsDirectory: igesDir, OutputDirectory: @"C:\out"));
            Assert.Equal("IGES", igesVm.BuildOptions().Format);

            var stepVm = Create(new AppSettings(PartsDirectory: stepDir, OutputDirectory: @"C:\out"));
            Assert.Equal("STEP", stepVm.BuildOptions().Format);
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
    public void Phase4_validation_detects_iges_imported_parts_conflicting_materials_and_clamp_tail_hint()
    {
        // 1. Imported .igs files infer IGES format even when PartsDirectory is empty or synthetic.
        var igesSettings = new AppSettings(
            PartsDirectory: "",
            OutputDirectory: @"C:\out",
            SavedParts: ImmutableArray.Create(new SavedPartEntry(@"C:\parts\Tube1.igs", 2)),
            AssemblyMultiplier: 3);
        var igesVm = Create(igesSettings);
        Assert.Equal("IGES", igesVm.BuildOptions().Format);
        Assert.Equal(3, igesVm.AssemblyMultiplier);

        // 2. Non-blocking hint when clamp tail recovery is checked with 0 mm right clamp.
        Assert.False(igesVm.HasClampTailHint);
        igesVm.AllowClampTailRecovery = true;
        igesVm.RightClampDeadzoneMm = 0;
        Assert.True(igesVm.HasClampTailHint);
        Assert.True(igesVm.IsValid);
        igesVm.RightClampDeadzoneMm = 250;
        Assert.False(igesVm.HasClampTailHint);

        // 3. Conflicting materials for the same profile in categorized rack fail validation.
        var rackVm = Create();
        rackVm.ProfileRackRows.Add(new ProfileRackRowViewModel("40x40x4", 6000, 5, materialKey: "s235"));
        rackVm.ProfileRackRows.Add(new ProfileRackRowViewModel("40x40x4", 3000, 2, materialKey: "ss304"));
        Assert.False(rackVm.IsValid);
        Assert.Contains("conflicting materials", rackVm.ValidationError, StringComparison.OrdinalIgnoreCase);

        // 4. Removing a stock row unsubscribes it so mutating the detached row does not re-trigger Setup.
        var rowVm = Create();
        rowVm.AddStockRowCommand.Execute(null);
        StockRowViewModel removed = rowVm.StockRows[1];
        rowVm.RemoveStockRowCommand.Execute(removed);
        int notifications = 0;
        rowVm.PropertyChanged += (_, _) => notifications++;
        removed.LengthMm = 1234;
        Assert.Equal(0, notifications);
    }

    private static SetupViewModel Create(AppSettings? settings = null) =>
        new(() => null, settings ?? new AppSettings(
            PartsDirectory: @"C:\parts",
            OutputDirectory: @"C:\out"));
}
