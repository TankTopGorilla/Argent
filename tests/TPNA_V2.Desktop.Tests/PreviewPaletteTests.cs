using System;
using System.Linq;
using System.Windows.Media;
using TPNA_V2.Application;
using TPNA_V2.Desktop.Controls;
using TPNA_V2.Desktop.ViewModels;
using TPNA_V2.Recognition.Isolation.Export;

namespace TPNA_V2.Desktop.Tests;

/// <summary>
/// One palette, two screens. These tests exist because the failure mode is silent and pretty: a 3D
/// view that looks right while using its own colours makes the same part two colours in one product.
/// </summary>
public sealed class PreviewPaletteTests
{
    [Fact]
    public void Preview_palette_part_colour_is_the_2d_bar_fill()
    {
        Assert.Equal(unchecked((int)0xFF4B8DF8), PreviewPalette.PartArgb);
        Assert.Equal(1, PreviewPalette.PaletteSize);
        Assert.Equal(0, PreviewPalette.ColourKeyFor("P3-40x40x4"));
        Assert.Equal(PreviewPalette.PartArgb, PreviewPalette.ArgbAt(0));

        var brush = Assert.IsType<SolidColorBrush>(StockBarItem.PartFill);
        Assert.Equal(Color.FromArgb(0xFF, 0x4B, 0x8D, 0xF8), brush.Color);
        Assert.True(brush.IsFrozen, "the 2D bar brush must stay frozen");
    }

    [Fact]
    public void Preview_palette_cut_colour_is_the_2d_bars_red()
    {
        Assert.Equal(unchecked((int)0xFFFF5252), PreviewPalette.CutArgb);
    }

    [Fact]
    public void Distinct_palette_has_six_deterministic_entries_wrapping_safely()
    {
        Assert.Equal(6, PreviewPalette.DistinctPaletteSize);
        Assert.Equal(PreviewPalette.PartArgb, PreviewPalette.DistinctArgbAt(0));

        int[] firstSix = Enumerable.Range(0, 6).Select(PreviewPalette.DistinctArgbAt).ToArray();
        Assert.Equal(6, firstSix.Distinct().Count());
        Assert.DoesNotContain(PreviewPalette.CutArgb, firstSix);

        Assert.Equal(firstSix[0], PreviewPalette.DistinctArgbAt(6));
        Assert.Equal(firstSix[1], PreviewPalette.DistinctArgbAt(7));
        Assert.Equal(firstSix[5], PreviewPalette.DistinctArgbAt(-1));
    }

    [Fact]
    public void Synthetic_scene_carries_the_documented_body_and_triangle_counts()
    {
        PreviewMeshFile mesh = PreviewMeshSynthetic.CreateMesh();

        Assert.Equal(PreviewMeshSynthetic.StockLengthMm, mesh.Stocks[0].LengthMm);
        Assert.Equal(PreviewMeshSynthetic.BodyCount, mesh.BodyCount);
        Assert.Equal(PreviewMeshSynthetic.TotalTriangles, mesh.TriangleCount);
        Assert.Equal(76, mesh.TriangleCount);

        PreviewBodyMesh[] bodies = mesh.Stocks[0].Bodies;
        Assert.Equal(PreviewMeshSynthetic.BoxTriangles, bodies[0].TriangleCount);
        Assert.Equal(12, bodies[0].TriangleCount);
        Assert.Equal(PreviewMeshSynthetic.TubeTriangles, bodies[1].TriangleCount);
        Assert.Equal(32, bodies[1].TriangleCount);
        Assert.Equal(32, bodies[2].TriangleCount);
        Assert.Equal(bodies[0].TriangleCount * 9, bodies[0].Vertices.Length);
        Assert.All(bodies, b => Assert.Equal(b.TriangleCount * 3, b.Indices.Length));
        Assert.True(PreviewMeshJson.Parse(PreviewMeshJson.Serialize(mesh)).IsAvailable);
    }

    [Fact]
    public void Synthetic_result_marks_the_cut_where_the_two_tubes_meet()
    {
        var viewModel = new PreviewViewModel(
            () => PreviewMeshLoad.Ok(PreviewMeshSynthetic.CreateMesh()),
            PreviewMeshSynthetic.CreateResult);

        viewModel.Refresh();

        Assert.True(viewModel.HasScene);
        Assert.Equal(3, viewModel.Scene!.BodyCount);
        Assert.Equal(76, viewModel.Scene.TotalTriangles);
        Assert.Equal(new[] { 300d }, viewModel.Scene.SharedCutsXmm.ToArray());
        Assert.Equal(20f, viewModel.Scene.HalfYMm);
        Assert.Equal(20f, viewModel.Scene.HalfZMm);
        Assert.Equal(160d, viewModel.Scene.RemnantMm); // 600 mm bar - (120 + 160 + 160) mm used
        Assert.Equal(2, viewModel.Legend.Length);
    }

    [Fact]
    public void Scene_builder_drops_cut_stations_that_are_not_on_the_bar()
    {
        PreviewStockMesh stock = PreviewMeshSynthetic.CreateMesh().Stocks[0];

        PreviewSceneView scene = PreviewSceneBuilder.Build(stock, new[] { 0d, -5, 300, 300, 900, double.NaN });

        Assert.Equal(new[] { 300d }, scene.SharedCutsXmm.ToArray());
    }
}
