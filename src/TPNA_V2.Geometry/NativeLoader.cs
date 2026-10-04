using System.Runtime.InteropServices;

namespace TPNA_V2.Geometry;

/// <summary>
/// Registers the native OpenCASCADE DLL directory BEFORE any Occt type is touched.
/// Ported from the validated Phase-0 spike (spike/Phase0.CadSpike/NativeLoader.cs),
/// suitable for product code as-is: the Occt.NET package's own OcctConfiguration.cs.pp
/// is broken on .NET 8 (Assembly.CodeBase returns null; its static ctor swallows the
/// failure), so the native DLLs copied to bin\...\occt\x64 are never registered and the
/// first Occt call throws DllNotFoundException. This loader exists in the CAD layer;
/// Domain must never see it.
/// </summary>
public static class NativeLoader
{
    [DllImport("kernel32", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern bool SetDefaultDllDirectories(uint directoryFlags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AddDllDirectory(string lpPathName);

    private const uint LoadLibrarySearchDefaultDirs = 0x00001000;

    private static bool _configured;

    /// <summary>
    /// Throws <see cref="NativeEnvironmentException"/> when the native runtime cannot be
    /// registered — callers map that to an ENVIRONMENT failure, never to a geometry failure.
    /// </summary>
    public static void Configure()
    {
        if (_configured) return;
        try
        {
            string baseDir = AppContext.BaseDirectory;
            string platform = Environment.Is64BitProcess ? "x64" : "x86";
            string nativePath = Path.Combine(baseDir, "occt", platform);

            if (!Directory.Exists(nativePath))
                throw new NativeEnvironmentException(
                    $"Occt.NET native DLL directory not found: '{nativePath}' " +
                    "(the package targets should have copied it to the output directory)");
            if (!File.Exists(Path.Combine(nativePath, "TKernel.dll")))
                throw new NativeEnvironmentException("TKernel.dll missing in " + nativePath);

            if (!SetDefaultDllDirectories(LoadLibrarySearchDefaultDirs))
                throw new NativeEnvironmentException(
                    "SetDefaultDllDirectories failed: " + Marshal.GetLastWin32Error());
            if (!AddDllDirectory(nativePath))
                throw new NativeEnvironmentException(
                    "AddDllDirectory failed: " + Marshal.GetLastWin32Error());

            _configured = true;
        }
        catch (DllNotFoundException ex)
        {
            throw new NativeEnvironmentException("kernel32 unavailable: " + ex.Message, ex);
        }
    }
}

/// <summary>The CAD native runtime cannot load in this environment (not a geometry verdict).</summary>
public sealed class NativeEnvironmentException : Exception
{
    public NativeEnvironmentException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}
