using System;
using System.Collections.Immutable;
using System.Threading;
using System.Windows;
using TPNA_V2.Application;
using TPNA_V2.Desktop.Controls;
using TPNA_V2.Desktop.Localization;
using TPNA_V2.Desktop.ViewModels;
using TPNA_V2.Domain;
using TPNA_V2.Recognition.Isolation.Export;

namespace TPNA_V2.Desktop.Tests;

[Collection("WpfSta")]
public sealed class ClampTailDesktopUiTests
{
    private static PrototypeResult CreateTailResult(double intermediateGapMm, double remnantThresholdMm = 300)
    {
        var settings = new PrototypeRunSettings(
            Strategy: "best-fit",
            StockLengthMm: 6000,
            StartGapMm: 0,
            InterPartGapMm: 3,
            RightClampDeadzoneMm: 250,
            Format: "STEP",
            KerfMm: 0,
            Inventory: null,
            RemnantThresholdMm: remnantThresholdMm,
            Objective: NestObjective.MinimizeStocks,
            HeadTrimMm: 0,
            AllowClampTailRecovery: true);

        var sq = new EndCutDto(EndCutDto.SquareKind, 0, ImmutableArray<CutFaceDto>.Empty, null);
        double tailLen = 600;
        double tailStart = 6000 - tailLen; // 5400
        double gapStart = tailStart - intermediateGapMm;
        double? rem = intermediateGapMm >= remnantThresholdMm ? intermediateGapMm : 0;

        var placements = ImmutableArray.Create(
            new PlacedRow("P1#1", "P1", gapStart, 0, null, sq, sq, false, 0, 0, IsTailPiece: false),
            new PlacedRow("P2#1", "P2", tailLen, tailStart, null, sq, sq, false, 0, 0, IsTailPiece: true));

        var stock = new StockRow(
            Index: 1,
            Placements: placements,
            WasteMm: intermediateGapMm,
            CommonCutCount: 0,
            RemnantMm: rem,
            StockLengthMm: 6000,
            IntermediateGapStartMm: gapStart,
            IntermediateGapMm: intermediateGapMm,
            RecoveredClampMm: 250);

        var job = new JobReport(
            JobId: "job-01",
            CrossSection: "RectangularTube 40x40x4",
            Stocks: ImmutableArray.Create(stock),
            Unplaced: ImmutableArray<UnplacedPart>.Empty,
            Utilization: (gapStart + tailLen) / 6000.0,
            Consumed: ImmutableArray.Create(new StockConsumption(6000, 1)));

        return new PrototypeResult(
            settings,
            ImmutableArray<DefinitionReport>.Empty,
            ImmutableArray.Create(job),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);
    }

    private static PreviewMeshFile CreateTailMesh(double gapStartMm)
    {
        static double[] BoxVertices(double x0, double x1) =>
        [
            x0, -20, -20,
            x1, -20, -20,
            x1,  20, -20,
            x0,  20,  20,
        ];

        int[] indices = [0, 1, 2, 0, 2, 3];

        return PreviewMeshFile.Create(
            new PreviewStockMesh(
                JobId: "job-01",
                Index: 1,
                File: "stock-01.step",
                LengthMm: 6000,
                Bodies:
                [
                    new PreviewBodyMesh(
                        InstanceId: "P1#1",
                        PartId: "P1",
                        ColourKey: 0,
                        StartMm: 0,
                        LengthMm: gapStartMm,
                        Vertices: BoxVertices(0, gapStartMm),
                        Indices: indices),
                    new PreviewBodyMesh(
                        InstanceId: "P2#1",
                        PartId: "P2",
                        ColourKey: 0,
                        StartMm: 5400,
                        LengthMm: 600,
                        Vertices: BoxVertices(5400, 6000),
                        Indices: indices),
                ]));
    }

    [Fact]
    public void SetupViewModel_wires_AllowClampTailRecovery_through_settings_options_and_job_document()
    {
        AppSettings? saved = null;
        var defaults = new AppSettings(
            PartsDirectory: @"C:\parts",
            OutputDirectory: @"C:\out",
            RightClampDeadzoneMm: 250,
            ClampTailRecovery: true);

        var vm = new SetupViewModel(() => null, defaults, s => saved = s);
        Assert.True(vm.AllowClampTailRecovery);
        Assert.True(vm.BuildOptions().AllowClampTailRecovery);
        Assert.True(vm.ToJobDocument().ClampTailRecovery);

        vm.AllowClampTailRecovery = false;
        Assert.False(vm.BuildOptions().AllowClampTailRecovery);

        var loadedDoc = new JobDocument(
            PartsDirectory: @"C:\parts",
            OutputDirectory: @"C:\out",
            RightClampDeadzoneMm: 250,
            ClampTailRecovery: true);
        vm.ApplyJobDocument(loadedDoc);
        Assert.True(vm.AllowClampTailRecovery);
        Assert.True(vm.BuildOptions().AllowClampTailRecovery);
        Assert.Null(saved);
    }

    [Fact]
    public void ResultsViewModel_separates_tail_piece_isolated_scrap_and_isolated_remnant()
    {
        string prevLang = Loc.Current.Language;
        try
        {
            Loc.Current.Language = Loc.English;

            // Case 1: Intermediate gap 150 mm < 300 mm threshold => isolated intermediate SCRAP.
            var scrapVm = new ResultsViewModel(CreateTailResult(intermediateGapMm: 150, remnantThresholdMm: 300));
            Assert.True(scrapVm.HasTailRecovery);
            Assert.Contains("clamp tail piece", scrapVm.Detail);

            StockResultView scrapStock = Assert.Single(scrapVm.Stocks);
            Assert.True(scrapStock.HasTailPiece);
            Assert.True(scrapStock.HasTailOperatorNotice);
            Assert.Contains("KEEP IN CHUCK", scrapStock.TailOperatorNotice);
            Assert.Contains("ISOLATED INTERMEDIATE SCRAP", scrapStock.TailOperatorNotice);
            Assert.True(scrapStock.IntermediateScrapWidth > 0);
            Assert.Equal(0, scrapStock.RemnantWidth);
            Assert.Equal(2, scrapStock.Segments.Length);
            Assert.False(scrapStock.Segments[0].IsTailPiece);
            Assert.Equal(StockBarItem.PartFill, scrapStock.Segments[0].Fill);
            Assert.True(scrapStock.Segments[1].IsTailPiece);
            Assert.Equal(StockBarItem.TailPartFill, scrapStock.Segments[1].Fill);
            Assert.Contains("KEEP IN CHUCK", scrapStock.Segments[1].Label);
            Assert.True(scrapStock.Placements[1].IsTailPiece);
            Assert.Equal("KEEP IN CHUCK", scrapStock.Placements[1].TailBadge);
            Assert.Equal("Raw 90° (no cut — in chuck)", scrapStock.Placements[1].RightCut);

            // Case 2: Intermediate gap 420 mm >= 300 mm threshold => isolated intermediate REMNANT.
            var remVm = new ResultsViewModel(CreateTailResult(intermediateGapMm: 420, remnantThresholdMm: 300));
            StockResultView remStock = Assert.Single(remVm.Stocks);
            Assert.Equal(0, remStock.IntermediateScrapWidth);
            Assert.True(remStock.RemnantWidth > 0);
            Assert.Contains("ISOLATED INTERMEDIATE REMNANT", remStock.TailOperatorNotice);

            // Case 3: Turkish localization on operator notice and badge.
            Loc.Current.Language = Loc.Turkish;
            var trVm = new ResultsViewModel(CreateTailResult(intermediateGapMm: 150, remnantThresholdMm: 300));
            StockResultView trStock = Assert.Single(trVm.Stocks);
            Assert.Contains("AYNADA SAĞLAM", trStock.TailOperatorNotice);
            Assert.Contains("İZOLE ARA FİREDİR", trStock.TailOperatorNotice);
            Assert.Equal("AYNADA SAĞLAM", trStock.Placements[1].TailBadge);
        }
        finally
        {
            Loc.Current.Language = prevLang;
        }
    }

    [Fact]
    public void StockBar_switches_clamp_zone_to_non_occluding_overlay_when_tail_piece_is_present()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var bar = new StockBar
                {
                    RightClampX = 750,
                    RightClampWidth = 50,
                    HasTailPiece = false,
                };

                Assert.Equal(Visibility.Visible, bar.RightClampVisibility);
                Assert.Equal(Visibility.Collapsed, bar.ClampOverlayVisibility);
                Assert.Equal(Visibility.Collapsed, bar.IntermediateScrapVisibility);

                bar.HasTailPiece = true;
                bar.IntermediateScrapX = 700;
                bar.IntermediateScrapWidth = 20;

                Assert.Equal(Visibility.Collapsed, bar.RightClampVisibility);
                Assert.Equal(Visibility.Visible, bar.ClampOverlayVisibility);
                Assert.Equal(Visibility.Visible, bar.IntermediateScrapVisibility);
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
    }

    [Fact]
    public void PreviewViewModel_and_NestViewport_render_tail_body_and_non_occluding_clamp_wireframe()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            string prevLang = Loc.Current.Language;
            try
            {
                Loc.Current.Language = Loc.English;
                PrototypeResult result = CreateTailResult(intermediateGapMm: 150, remnantThresholdMm: 300);
                PreviewMeshFile mesh = CreateTailMesh(gapStartMm: 5250);

                var vm = new PreviewViewModel(() => PreviewMeshLoad.Ok(mesh), () => result);
                vm.Refresh();

                Assert.NotNull(vm.Scene);
                Assert.True(vm.Scene!.HasTailPiece);
                Assert.Equal(250, vm.Scene.RightClampDeadzoneMm);
                Assert.Equal(150, vm.Scene.IntermediateGapMm);
                Assert.False(vm.Scene.IntermediateGapIsRemnant);
                Assert.True(vm.HasTailOperatorNotice);
                Assert.Contains("KEEP IN CHUCK", vm.TailOperatorNotice);
                Assert.Equal(2, vm.Bodies.Length);
                Assert.Equal(PreviewPalette.PartArgb, vm.Bodies[0].Argb);
                Assert.Equal(PreviewPalette.TailPieceArgb, vm.Bodies[1].Argb);
                Assert.Contains("[KEEP IN CHUCK]", vm.Bodies[1].Label);

                var viewport = new NestViewport { Scene = vm.Scene };
                Assert.Equal(2, viewport.BodyCount);
                Assert.Equal(1, viewport.TailBodyCount);
                Assert.True(viewport.HasClampBoundaryMarker);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                Loc.Current.Language = prevLang;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(failure);
    }
}
