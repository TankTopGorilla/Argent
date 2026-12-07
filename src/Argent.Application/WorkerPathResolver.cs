namespace Argent.Application;

/// <summary>
/// Locates the isolated recognition worker. Explicit path wins; then the publish layout
/// (<c>&lt;app&gt;/worker</c>, then <c>&lt;app&gt;/../worker</c>), so a copied publish folder runs
/// without the repo; finally the repo root found by walking up to <c>Argent.sln</c> for
/// <c>dotnet run</c>. A missing worker is a hard error with the build command in the message —
/// never a silent fallback.
/// </summary>
public static class WorkerPathResolver
{
    private const string WorkerExeName = "Argent.Recognition.Worker.exe";

    public static string Resolve(string? explicitPath) => Resolve(explicitPath, AppContext.BaseDirectory);

    internal static string Resolve(string? explicitPath, string baseDirectory)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            string full = Path.GetFullPath(explicitPath);
            if (!File.Exists(full))
                throw new FileNotFoundException($"worker executable not found: {full}", full);
            return full;
        }

        foreach (string candidate in PublishedCandidates(baseDirectory))
        {
            if (File.Exists(candidate)) return candidate;
        }

        DirectoryInfo? dir = new(Path.GetFullPath(baseDirectory));
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Argent.sln")))
            dir = dir.Parent;

        if (dir is null)
            throw new InvalidOperationException(
                $"recognition worker not found beside the application ('{Path.Combine(Path.GetFullPath(baseDirectory), "worker")}') " +
                "and Argent.sln not found above it; pass --worker <path>");

#if DEBUG
        string[] configurations = ["Debug", "Release"];
#else
        string[] configurations = ["Release", "Debug"];
#endif
        foreach (string configuration in configurations)
        {
            string candidate = Path.Combine(
                dir.FullName, "src", "Argent.Recognition.Worker", "bin", configuration,
                "net10.0-windows", "Argent.Recognition.Worker.exe");
            if (File.Exists(candidate)) return candidate;
        }

        throw new FileNotFoundException(
            "recognition worker not built; run 'dotnet build Argent.sln -c Release' or pass --worker <path>");
    }

    /// <summary>
    /// The two worker locations a published app uses, in order: the worker folder shipped beside
    /// the desktop exe (<c>publish/worker</c>), then a launcher-style layout one level up
    /// (<c>app/../worker</c>). Neither has a solution file to walk to.
    /// </summary>
    internal static IEnumerable<string> PublishedCandidates(string baseDirectory)
    {
        string applicationDirectory = Path.GetFullPath(baseDirectory);
        yield return Path.Combine(applicationDirectory, "worker", WorkerExeName);
        yield return Path.GetFullPath(Path.Combine(applicationDirectory, "..", "worker", WorkerExeName));
    }
}
