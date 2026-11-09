using TPNA_V2.Application;
using TPNA_V2.Cli;

namespace TPNA_V2.Cli.Tests;

public class WorkerPathResolverTests
{
    [Fact]
    public void An_explicit_existing_path_wins()
    {
        string me = typeof(WorkerPathResolverTests).Assembly.Location;

        string resolved = WorkerPathResolver.Resolve(me);

        Assert.Equal(Path.GetFullPath(me), resolved);
    }

    [Fact]
    public void A_missing_explicit_path_is_an_error_not_a_silent_fallback()
    {
        string missing = Path.Combine(Path.GetTempPath(), "nope-" + Guid.NewGuid().ToString("N") + ".exe");

        Assert.Throws<FileNotFoundException>(() => WorkerPathResolver.Resolve(missing));
    }
}
