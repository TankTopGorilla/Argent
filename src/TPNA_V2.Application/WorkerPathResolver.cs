namespace TPNA_V2.Application;

/// <summary>
/// Locates the isolated recognition worker. Explicit path wins; otherwise the repo root is
/// found by walking up to <c>TPNA_V2.sln</c> and the Release worker is used. A missing
/// worker is a hard error with the build command in the message — never a silent fallback.
/// </summary>
public static class WorkerPathResolver
{
    public static string Resolve(string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            string full = Path.GetFullPath(explicitPath);
            if (!File.Exists(full))
                throw new FileNotFoundException($"worker executable not found: {full}", full);
            return full;
        }

        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TPNA_V2.sln")))
            dir = dir.Parent;

        if (dir is null)
            throw new InvalidOperationException(
                "TPNA_V2.sln not found above the CLI output directory; pass --worker <path>");

        foreach (string configuration in new[] { "Release", "Debug" })
        {
            string candidate = Path.Combine(
                dir.FullName, "src", "TPNA_V2.Recognition.Worker", "bin", configuration,
                "net8.0-windows7.0", "TPNA_V2.Recognition.Worker.exe");
            if (File.Exists(candidate)) return candidate;
        }

        throw new FileNotFoundException(
            "recognition worker not built; run 'dotnet build TPNA_V2.sln -c Release' or pass --worker <path>");
    }
}
