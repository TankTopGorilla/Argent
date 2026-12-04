using System.IO;

namespace Argent.Desktop;

/// <summary>
/// The repository root, found by walking up from the binary to <c>Argent.sln</c>. Both headless
/// entry points resolve relative paths and write their artifacts against it, so a run started
/// from any working directory produces the same files in the same place.
/// </summary>
internal static class RepoRoot
{
    public static string Locate()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Argent.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        // A published binary outside the repo: the caller's directory is the best available base.
        return Directory.GetCurrentDirectory();
    }
}
