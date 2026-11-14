using TPNA_V2.Cli;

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
            "nest", "--parts", "x", "--cutting-list", "y", "--stock", "6000", "--kerf", kerf);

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
            "nest", "--parts", "x", "--cutting-list", "y", "--stock-batch", spec);

        Assert.Equal(2, exitCode);
        // The option must be understood and its VALUE rejected, not the flag itself.
        Assert.Contains("--stock-batch", stderr);
        Assert.DoesNotContain("unknown option", stderr);
    }

    [Fact]
    public async Task Stock_and_stock_batch_together_are_a_usage_error()
    {
        (int exitCode, _, string stderr) = await InvokeAsync(
            "nest", "--parts", "x", "--cutting-list", "y", "--stock", "6000", "--stock-batch", "6000x4");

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

    [Fact]
    public async Task A_duplicated_stock_batch_length_is_a_usage_error()
    {
        (int exitCode, _, string stderr) = await InvokeAsync(
            "nest", "--parts", "x", "--cutting-list", "y",
            "--stock-batch", "6000x4", "--stock-batch", "6000x2");

        Assert.Equal(2, exitCode);
        Assert.Contains("--stock-batch", stderr);
        Assert.Contains("6000", stderr);
    }

    [Fact]
    public async Task Nest_reports_every_cutting_list_problem_in_one_run()
    {
        string directory = Path.Combine(Path.GetTempPath(), "tpna-gap2-cli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string list = Path.Combine(directory, "PartTable.csv");
        File.WriteAllText(
            list,
            "Dosya Ad\u0131;Adet;Uzunluk;Sol Kesim;Sa\u011f Kesim\n" +
            "A.step;iki;260;90;90\n" +
            "B.step;1;abc;90;90\n");
        try
        {
            (int exitCode, _, string stderr) = await InvokeAsync(
                "nest", "--parts", directory, "--cutting-list", list, "--out", directory);

            Assert.Equal(2, exitCode);
            Assert.Contains("line 2", stderr, StringComparison.Ordinal);
            Assert.Contains("line 3", stderr, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
