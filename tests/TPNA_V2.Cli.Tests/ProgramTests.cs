using TPNA_V2.Application;
using TPNA_V2.Cli;
using TPNA_V2.Domain;

namespace TPNA_V2.Cli.Tests;

/// <summary>
/// Drives the real entry point: `Main` is internal (not private) so the command surface can be
/// tested without reflection. Console redirection is process-wide, so every case is serialised.
/// </summary>
public class ProgramTests
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private static async Task<(int ExitCode, string Out, string Error)> InvokeAsync(params string[] args)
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
        Assert.Contains("tpna nest", stdout);
        Assert.DoesNotContain("tpna export", stdout);
    }

    [Fact]
    public async Task Export_help_after_the_subcommand_prints_the_export_usage()
    {
        (int exitCode, string stdout, _) = await InvokeAsync("export", "--help");

        Assert.Equal(0, exitCode);
        Assert.Contains("tpna export", stdout);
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
        string directory = Directory.CreateTempSubdirectory("tpna-stale-flag-").FullName;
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
        string directory = Directory.CreateTempSubdirectory("tpna-qty-").FullName;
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
        string directory = Directory.CreateTempSubdirectory("tpna-qty-bad-").FullName;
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
        string directory = Directory.CreateTempSubdirectory("tpna-qty-wire-").FullName;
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
        string directory = Directory.CreateTempSubdirectory("tpna-qty-none-").FullName;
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
        string directory = Directory.CreateTempSubdirectory("tpna-empty-parts-").FullName;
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
        string directory = Directory.CreateTempSubdirectory("tpna-obj-wire-").FullName;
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
        string directory = Directory.CreateTempSubdirectory("tpna-obj-def-").FullName;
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
}
