using Argent.Application;
using Argent.Cli;
using Argent.Domain;

namespace Argent.Cli.Tests;

/// <summary>
/// Drives the real entry point: `Main` is internal (not private) so the command surface can be
/// tested without reflection. Console redirection is process-wide, so every case is serialised.
/// </summary>
[Collection("RecognitionCache")]
public class ProgramTests
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    internal static async Task<(int ExitCode, string Out, string Error)> InvokeAsync(params string[] args)
    {
        await Gate.WaitAsync();
        TextWriter originalOut = Console.Out;
        TextWriter originalError = Console.Error;
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        try
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
            int exitCode = await Program.Main(args);
            return (exitCode, stdout.ToString(), stderr.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
            Gate.Release();
        }
    }

    [Fact]
    public async Task Nest_help_after_the_subcommand_prints_the_nest_usage()
    {
        (int exitCode, string stdout, _) = await InvokeAsync("nest", "--help");

        Assert.Equal(0, exitCode);
        Assert.Contains("argent nest", stdout);
        Assert.DoesNotContain("argent export", stdout);
    }

    [Fact]
    public async Task Export_help_after_the_subcommand_prints_the_export_usage()
    {
        (int exitCode, string stdout, _) = await InvokeAsync("export", "--help");

        Assert.Equal(0, exitCode);
        Assert.Contains("argent export", stdout);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("abc")]
    public async Task An_invalid_kerf_is_a_usage_error(string kerf)
    {
        (int exitCode, _, string stderr) = await InvokeAsync(
            "nest", "--parts", "x", "--stock", "6000", "--kerf", kerf);

        Assert.Equal(2, exitCode);
        // The option must be understood and its VALUE rejected, not the flag itself.
        Assert.DoesNotContain("unknown option", stderr);
    }

    [Theory]
    [InlineData("6000x")]
    [InlineData("abc")]
    [InlineData("0x2")]
    [InlineData("-6000x2")]
    [InlineData("6000x0")]
    [InlineData("6000x-2")]
    [InlineData("6000x2x3")]
    public async Task An_invalid_stock_batch_is_a_usage_error(string spec)
    {
        (int exitCode, _, string stderr) = await InvokeAsync(
            "nest", "--parts", "x", "--stock-batch", spec);

        Assert.Equal(2, exitCode);
        // The option must be understood and its VALUE rejected, not the flag itself.
        Assert.Contains("--stock-batch", stderr);
        Assert.DoesNotContain("unknown option", stderr);
    }

    [Fact]
    public async Task Stock_and_stock_batch_together_are_a_usage_error()
    {
        (int exitCode, _, string stderr) = await InvokeAsync(
            "nest", "--parts", "x", "--stock", "6000", "--stock-batch", "6000x4");

        Assert.Equal(2, exitCode);
        Assert.Contains("cannot be combined", stderr);
    }

    [Fact]
    public async Task An_unknown_nest_option_is_still_a_usage_error()
    {
        (int exitCode, _, string stderr) = await InvokeAsync("nest", "--bogus");

        Assert.Equal(2, exitCode);
        Assert.Contains("unknown option '--bogus'", stderr);
    }

    /// <summary>
    /// The cutting list was REMOVED, so a stale script that still passes <c>--cutting-list</c> must
    /// fail as an unknown option that NAMES it — and must also name what replaced it. Silently
    /// accepting the flag and nesting every discovered part once would be the worst outcome: the
    /// operator gets a plausible plan with every quantity wrong.
    /// </summary>
    [Fact]
    public async Task A_stale_cutting_list_flag_is_rejected_as_an_unknown_option_naming_it()
    {
        string directory = Directory.CreateTempSubdirectory("argent-stale-flag-").FullName;
        try
        {
            string list = Path.Combine(directory, "PartTable.csv");
            File.WriteAllText(list, "File Name,Quantity\nA.step,1\n");

            (int exitCode, _, string stderr) = await InvokeAsync(
                "nest", "--parts", directory, "--cutting-list", list, "--out", directory);

            Assert.Equal(2, exitCode);
            Assert.Contains("unknown option '--cutting-list'", stderr, StringComparison.Ordinal);

            // A breadcrumb, not just a refusal: the message says what to use instead.
            Assert.Contains("--parts", stderr, StringComparison.Ordinal);
            Assert.Contains("--qty", stderr, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// <c>--qty</c> is part of the new contract, so parsing must get PAST it. An empty parts
    /// directory is not a job, and the error that follows names the directory — which is only
    /// possible if the quantity option was understood.
    /// </summary>
    [Fact]
    public async Task A_quantity_override_is_understood_and_the_run_then_fails_on_discovery()
    {
        string directory = Directory.CreateTempSubdirectory("argent-qty-").FullName;
        try
        {
            (int exitCode, _, string stderr) = await InvokeAsync(
                "nest", "--parts", directory, "--qty", "P1=2", "--out", directory);

            Assert.Equal(2, exitCode);
            Assert.DoesNotContain("unknown option", stderr, StringComparison.Ordinal);
            Assert.Contains(directory, stderr, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// A malformed quantity must be rejected as a VALUE error naming <c>--qty</c>, never mistaken
    /// for an unknown flag — an operator reading "unknown option '--qty'" would conclude the option
    /// does not exist and reach for something else.
    /// </summary>
    [Theory]
    [InlineData("P1")]
    [InlineData("P1=")]
    [InlineData("=2")]
    [InlineData("P1=abc")]
    [InlineData("P1=-1")]
    [InlineData("P1=2.5")]
    public async Task An_invalid_quantity_spec_is_a_usage_error_naming_the_option(string spec)
    {
        string directory = Directory.CreateTempSubdirectory("argent-qty-bad-").FullName;
        try
        {
            (int exitCode, _, string stderr) = await InvokeAsync(
                "nest", "--parts", directory, "--qty", spec);

            Assert.Equal(2, exitCode);
            Assert.Contains("--qty", stderr, StringComparison.Ordinal);
            Assert.DoesNotContain("unknown option", stderr, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// WIRING, and the reason <see cref="Program.ParseNest"/> is internal: parsing is where an option
    /// is ACCEPTED and then dropped. A mutation that parsed <c>--qty</c> into a local list and never
    /// handed it to <see cref="PrototypeOptions"/> left every other test green, because the flag was
    /// understood and the exit code was wrong for an unrelated (discovery) reason.
    ///
    /// <para>This asserts the options record itself, so the parse and the record cannot drift.</para>
    /// </summary>
    [Fact]
    public void Parsing_a_quantity_override_puts_it_on_the_options_record()
    {
        string directory = Directory.CreateTempSubdirectory("argent-qty-wire-").FullName;
        try
        {
            PrototypeOptions options = Program.ParseNest(new[]
            {
                "--parts", directory,
                "--qty", "P1=6",
                "--qty", "P2=0",
            });

            Assert.Equal(2, options.Quantities.Length);
            Assert.Equal(new PartQuantity("P1", 6), options.Quantities[0]);
            Assert.Equal(new PartQuantity("P2", 0), options.Quantities[1]);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>No <c>--qty</c> at all must mean "no overrides", not an empty-but-present list.</summary>
    [Fact]
    public void Parsing_without_a_quantity_override_leaves_the_default()
    {
        string directory = Directory.CreateTempSubdirectory("argent-qty-none-").FullName;
        try
        {
            PrototypeOptions options = Program.ParseNest(new[] { "--parts", directory });

            Assert.True(options.Quantities.IsDefaultOrEmpty);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Nest_help_documents_the_parts_directory_and_the_quantity_override()
    {
        (int exitCode, string stdout, _) = await InvokeAsync("nest", "--help");

        Assert.Equal(0, exitCode);
        Assert.Contains("--parts", stdout, StringComparison.Ordinal);
        Assert.Contains("--qty", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_duplicated_stock_batch_length_is_a_usage_error()
    {
        (int exitCode, _, string stderr) = await InvokeAsync(
            "nest", "--parts", "x",
            "--stock-batch", "6000x4", "--stock-batch", "6000x2");

        Assert.Equal(2, exitCode);
        Assert.Contains("--stock-batch", stderr);
        Assert.Contains("6000", stderr);
    }

    [Fact]
    public async Task A_parts_directory_with_no_matching_files_is_refused_by_name()
    {
        // The old cutting list reported every row problem in one run. The discovery equivalent is
        // the opposite failure mode and just as important: an EMPTY job must refuse loudly. A run
        // that discovered nothing would otherwise write a zero-stock report and exit 0, which reads
        // exactly like a successful plan.
        string directory = Directory.CreateTempSubdirectory("argent-empty-parts-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(directory, "notes.txt"), "not a part");

            (int exitCode, _, string stderr) = await InvokeAsync(
                "nest", "--parts", directory, "--out", directory);

            Assert.Equal(2, exitCode);
            Assert.Contains(directory, stderr, StringComparison.Ordinal);
            Assert.Contains("STEP", stderr, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Parsing_strategy_auto_and_objective_max_remnant_wires_into_options()
    {
        string directory = Directory.CreateTempSubdirectory("argent-obj-wire-").FullName;
        try
        {
            PrototypeOptions options = Program.ParseNest(new[]
            {
                "--parts", directory,
                "--strategy", "auto",
                "--objective", "max-remnant",
            });

            Assert.Equal("auto", options.Strategy);
            Assert.Equal(NestObjective.MaximizeLongestRemnant, options.Objective);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Parsing_without_objective_defaults_to_minimize_stocks()
    {
        string directory = Directory.CreateTempSubdirectory("argent-obj-def-").FullName;
        try
        {
            PrototypeOptions options = Program.ParseNest(new[] { "--parts", directory });

            Assert.Equal(NestObjective.MinimizeStocks, options.Objective);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task An_invalid_objective_is_a_usage_error_naming_the_option()
    {
        (int exitCode, _, string stderr) = await InvokeAsync(
            "nest", "--parts", "x", "--objective", "fastest");

        Assert.Equal(2, exitCode);
        Assert.Contains("--objective", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("unknown option", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nest_help_documents_auto_strategy_and_objective()
    {
        (int exitCode, string stdout, _) = await InvokeAsync("nest", "--help");

        Assert.Equal(0, exitCode);
        Assert.Contains("--objective", stdout, StringComparison.Ordinal);
        Assert.Contains("max-remnant", stdout, StringComparison.Ordinal);
        Assert.Contains("auto", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nest_help_documents_repair_option()
    {
        (int exitCode, string stdout, _) = await InvokeAsync("nest", "--help");

        Assert.Equal(0, exitCode);
        Assert.Contains("--repair", stdout, StringComparison.Ordinal);
        Assert.Contains("reason=", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void Parsing_without_repair_defaults_to_empty_list()
    {
        string directory = Directory.CreateTempSubdirectory("argent-repair-none-").FullName;
        try
        {
            PrototypeOptions options = Program.ParseNest(new[] { "--parts", directory });

            Assert.NotNull(options.Repairs);
            Assert.Empty(options.Repairs);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Parsing_multiple_repairs_wires_all_profile_correction_kinds_into_options()
    {
        string directory = Directory.CreateTempSubdirectory("argent-repair-wire-").FullName;
        try
        {
            PrototypeOptions options = Program.ParseNest(new[]
            {
                "--parts", directory,
                "--repair", "Tube1:dims=40.01x39.99x4.0,reason=caliper verified",
                "--repair", "Tube2:shape=RectangularTube,width=60,height=40,wall=3.2,reason=drawing confirmed",
                "--repair", "ShapeOnly:shape=RectangularTube,reason=family confirmed",
                "--repair", "Pipe1:dims=32x2,reason=pipe measured",
                "--repair", "Pipe2:shape=RoundPipe,od=48.3,wall=3.2,reason=pipe catalog",
                "--repair", "P1-C channel 80 X 8 x 860:shape=Channel,height=80,width=45,web=5.5,flange=7.8,taper=0,clear-span=64,reason=UNP80 verified",
                "--repair", "Angle1:shape=Angle,height=110,width=110,flange=9,clear-span=101,reason=L110x9 verified",
            });

            Assert.Equal(7, options.Repairs.Count);

            PartRepairSpec tube1 = options.Repairs[0];
            Assert.Equal("Tube1", tube1.PartId);
            Assert.Null(tube1.Correction.Shape);
            Assert.Equal(new TubeProfileDimensions(40.01m, 39.99m, 4.0m), tube1.Correction.Dimensions);
            Assert.Equal("caliper verified", tube1.Correction.Reason);

            PartRepairSpec tube2 = options.Repairs[1];
            Assert.Equal("Tube2", tube2.PartId);
            Assert.Equal(SectionShape.RectangularTube, tube2.Correction.Shape);
            Assert.Equal(new TubeProfileDimensions(60m, 40m, 3.2m), tube2.Correction.Dimensions);
            Assert.Equal("drawing confirmed", tube2.Correction.Reason);

            PartRepairSpec shapeOnly = options.Repairs[2];
            Assert.Equal("ShapeOnly", shapeOnly.PartId);
            Assert.Equal(SectionShape.RectangularTube, shapeOnly.Correction.Shape);
            Assert.Null(shapeOnly.Correction.Dimensions);
            Assert.Equal("family confirmed", shapeOnly.Correction.Reason);

            PartRepairSpec pipe1 = options.Repairs[3];
            Assert.Equal("Pipe1", pipe1.PartId);
            Assert.Null(pipe1.Correction.Shape);
            Assert.Equal(new PipeProfileDimensions(32m, 2m), pipe1.Correction.Dimensions);
            Assert.Equal("pipe measured", pipe1.Correction.Reason);

            PartRepairSpec pipe2 = options.Repairs[4];
            Assert.Equal("Pipe2", pipe2.PartId);
            Assert.Equal(SectionShape.RoundPipe, pipe2.Correction.Shape);
            Assert.Equal(new PipeProfileDimensions(48.3m, 3.2m), pipe2.Correction.Dimensions);
            Assert.Equal("pipe catalog", pipe2.Correction.Reason);

            PartRepairSpec channel = options.Repairs[5];
            Assert.Equal("P1-C channel 80 X 8 x 860", channel.PartId);
            Assert.Equal(SectionShape.Channel, channel.Correction.Shape);
            Assert.Equal(new OpenProfileDimensions(80m, 45m, 5.5m, 7.8m, 0m, 64m), channel.Correction.Dimensions);
            Assert.Equal("UNP80 verified", channel.Correction.Reason);

            PartRepairSpec angle = options.Repairs[6];
            Assert.Equal("Angle1", angle.PartId);
            Assert.Equal(SectionShape.Angle, angle.Correction.Shape);
            Assert.Equal(new OpenProfileDimensions(110m, 110m, null, 9m, 0m, 101m), angle.Correction.Dimensions);
            Assert.Equal("L110x9 verified", angle.Correction.Reason);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("P1")]
    [InlineData(":dims=40x40x4,reason=ok")]
    [InlineData("P1:")]
    [InlineData("P1:dims=40x40x4")]
    [InlineData("P1:reason=no shape or dims")]
    [InlineData("P1:dims=40x40x4,,reason=empty segment")]
    [InlineData("P1:dims=40x40x4,reason=ok,foo=bar")]
    [InlineData("P1:shape=Hexagon,reason=ok")]
    [InlineData("P1:dims=40x40,shape=RectangularTube,reason=wrong dims arity")]
    [InlineData("P1:dims=40x40x4,shape=RoundPipe,reason=wrong dims arity")]
    [InlineData("P1:dims=40x40x4x2,reason=too many parts")]
    [InlineData("P1:dims=40xabcx4,reason=bad number")]
    [InlineData("P1:dims=0x40x4,reason=zero dimension")]
    [InlineData("P1:dims=-40x40x4,reason=negative dimension")]
    [InlineData("P1:dims=40x40x4,width=40,reason=cannot combine")]
    [InlineData("P1:width=40,height=40,reason=missing wall")]
    [InlineData("P1:width=40,w=40,height=40,wall=4,reason=duplicate key alias")]
    [InlineData("P1:shape=RoundPipe,od=32,reason=missing wall")]
    [InlineData("P1:shape=RoundPipe,od=32,wall=2,width=32,reason=bad pipe key")]
    [InlineData("P1:shape=Channel,height=80,width=45,flange=8,clear-span=64,reason=missing web")]
    [InlineData("P1:shape=Angle,height=110,width=110,flange=9,web=5,clear-span=101,reason=angle has no web")]
    public async Task An_invalid_repair_spec_is_a_usage_error_naming_the_option(string spec)
    {
        (int exitCode, _, string stderr) = await InvokeAsync(
            "nest", "--parts", "x", "--repair", spec);

        Assert.Equal(2, exitCode);
        Assert.Contains("--repair", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("unknown option", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("not wired", stderr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Duplicate_repair_for_same_part_is_a_usage_error()
    {
        (int exitCode, _, string stderr) = await InvokeAsync(
            "nest", "--parts", "x",
            "--repair", "P1:dims=40x40x4,reason=first",
            "--repair", "p1:dims=40x40x4,reason=second");

        Assert.Equal(2, exitCode);
        Assert.Contains("--repair", stderr, StringComparison.Ordinal);
        Assert.Contains("more than once", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void Parsing_head_trim_wires_value_into_options_and_defaults_to_zero()
    {
        string directory = Directory.CreateTempSubdirectory("argent-headtrim-wire-").FullName;
        try
        {
            PrototypeOptions defaultOpts = Program.ParseNest(new[] { "--parts", directory });
            Assert.Equal(0.0, defaultOpts.HeadTrimMm);

            PrototypeOptions customOpts = Program.ParseNest(new[]
            {
                "--parts", directory,
                "--kerf", "2.5",
                "--start-gap", "10",
                "--head-trim", "15.5",
            });
            Assert.Equal(15.5, customOpts.HeadTrimMm, 6);
            Assert.Equal(2.5, customOpts.KerfMm, 6);
            Assert.Equal(10.0, customOpts.StartGapMm, 6);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("-0.1")]
    [InlineData("abc")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    public async Task An_invalid_head_trim_is_a_usage_error_naming_the_option(string raw)
    {
        (int exitCode, _, string stderr) = await InvokeAsync(
            "nest", "--parts", "x", "--stock", "6000", "--head-trim", raw);

        Assert.Equal(2, exitCode);
        Assert.Contains("--head-trim", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("unknown option", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nest_help_documents_head_trim_option()
    {
        (int exitCode, string stdout, _) = await InvokeAsync("nest", "--help");

        Assert.Equal(0, exitCode);
        Assert.Contains("--head-trim", stdout, StringComparison.Ordinal);
    }
}
