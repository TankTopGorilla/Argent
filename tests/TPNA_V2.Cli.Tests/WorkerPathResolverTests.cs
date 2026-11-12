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

    [Fact]
    public void A_worker_in_the_apps_own_worker_folder_wins_over_the_repo_walk()
    {
        string root = NewTempDirectory();
        try
        {
            string worker = Path.Combine(root, "worker");
            Directory.CreateDirectory(worker);
            string exe = Path.Combine(worker, "TPNA_V2.Recognition.Worker.exe");
            File.WriteAllText(exe, string.Empty);

            Assert.Equal(exe, WorkerPathResolver.Resolve(null, root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void A_worker_one_level_above_the_app_is_found()
    {
        string root = NewTempDirectory();
        try
        {
            string app = Path.Combine(root, "app");
            Directory.CreateDirectory(app);
            string worker = Path.Combine(root, "worker");
            Directory.CreateDirectory(worker);
            string exe = Path.Combine(worker, "TPNA_V2.Recognition.Worker.exe");
            File.WriteAllText(exe, string.Empty);

            Assert.Equal(exe, WorkerPathResolver.Resolve(null, app));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void The_repo_walk_finds_the_net10_worker()
    {
        // Guards the TFM the worker is built under: a stale net8.0-windows7.0 path silently
        // misses the worker after the .NET 10 retarget.
        string root = NewTempDirectory();
        try
        {
            File.WriteAllText(Path.Combine(root, "TPNA_V2.sln"), string.Empty);
            string app = Path.Combine(root, "app");
            Directory.CreateDirectory(app);
            string workerDir = Path.Combine(
                root, "src", "TPNA_V2.Recognition.Worker", "bin", "Release", "net10.0-windows");
            Directory.CreateDirectory(workerDir);
            string exe = Path.Combine(workerDir, "TPNA_V2.Recognition.Worker.exe");
            File.WriteAllText(exe, string.Empty);

            Assert.Equal(exe, WorkerPathResolver.Resolve(null, app));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static string NewTempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "tpna-worker-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
