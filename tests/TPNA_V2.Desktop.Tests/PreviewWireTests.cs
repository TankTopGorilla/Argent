using System;
using System.Collections.Immutable;
using System.IO;
using TPNA_V2.Application;
using TPNA_V2.Desktop;
using TPNA_V2.Desktop.ViewModels;
using TPNA_V2.Recognition.Isolation.Export;

namespace TPNA_V2.Desktop.Tests;

/// <summary>
/// The switch has to survive the trip from the desktop's settings to the child process, or the mesh
/// is never written and every screen downstream is dead while still looking green. These are the
/// literals that pin the wire.
/// </summary>
public sealed class PreviewWireTests
{
    [Fact]
    public void Export_request_carries_the_preview_mesh_switch_and_the_v2_protocol()
    {
        Assert.Equal("tpna-export-v2", ExportProtocol.ProtocolVersion);

        ExportRequest on = ExportService.BuildRequest(Plan(), "C:/out", emitPreviewMesh: true);
        ExportRequest off = ExportService.BuildRequest(Plan(), "C:/out");

        Assert.True(on.EmitPreviewMesh);
        Assert.False(off.EmitPreviewMesh, "the mesh must be off unless a caller asks for it");
        Assert.Equal(ExportProtocol.ProtocolVersion, on.ProtocolVersion);
        Assert.Equal("preview.json", PreviewMeshFormat.FileName);
        Assert.Equal(1, PreviewMeshFormat.Schema);
        Assert.Equal("x", PreviewMeshFormat.Axis);
        Assert.Equal("mm", PreviewMeshFormat.Unit);
    }

    [Fact]
    public void An_old_v1_request_is_rejected_rather_than_quietly_exported_without_a_mesh()
    {
        ExportRequest old = ExportService.BuildRequest(Plan(), "C:/out", emitPreviewMesh: true) with
        {
            ProtocolVersion = "tpna-export-v1",
        };

        ImmutableArray<string> violations = ExportValidator.Validate(old);

        Assert.Contains(violations, v => v.Contains("tpna-export-v1", StringComparison.Ordinal));
    }

    [Fact]
    public void The_setup_checkbox_persists_the_switch_and_defaults_to_off()
    {
        AppSettings saved = new();
        var setup = new SetupViewModel(
            () => null,
            () => null,
            new AppSettings(
                PartsDirectory: "C:/parts",
                CuttingListPath: "C:/parts/parts.csv",
                OutputDirectory: "C:/out"),
            settings => saved = settings);

        Assert.False(setup.PreviewMesh, "the mesh must be off for a first launch");

        setup.PreviewMesh = true;
        setup.RunCommand.Execute(null);

        Assert.True(saved.PreviewMesh);
        Assert.Equal("C:/out", saved.OutputDirectory);
    }

    [Fact]
    public void Shell_navigates_to_the_3d_preview_and_reports_it_empty()
    {
        string directory = Directory.CreateTempSubdirectory("tpna-shell-preview-").FullName;
        try
        {
            var shell = new ShellViewModel(
                () => null,
                () => null,
                settingsPath: Path.Combine(directory, "settings.json"));
            shell.Setup.OutputDirectory = directory;

            shell.ShowPreviewCommand.Execute(null);

            Assert.Same(shell.Preview, shell.Current);
            var preview = Assert.IsType<PreviewViewModel>(shell.Current);
            Assert.False(preview.HasScene);
            Assert.StartsWith(PreviewMeshLoad.UnavailableMessage, preview.UnavailableMessage, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static ExportPlan Plan() => new(
        "ffd",
        "STEP",
        6000,
        0,
        3,
        0,
        ImmutableArray.Create(new PlanDefinition("P1-40x40x4", "P1-40x40x4", 1, "C:/parts/p1.step", true)),
        ImmutableArray.Create(new PlanJob(
            "job-1",
            ImmutableArray.Create(new PlanStock(
                1,
                ImmutableArray.Create(new PlanPlacement("P1-40x40x4#1", "P1-40x40x4", 100, 0)))))));
}
