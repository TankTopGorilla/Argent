using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Phase0.CadSpike
{
    /// <summary>
    /// Registers the native OpenCASCADE DLL directory BEFORE any Occt type is touched.
    ///
    /// WHY THIS EXISTS (copied lesson from the v1 Argent app):
    /// The Occt.NET NuGet package ships a `OcctConfiguration.cs.pp` template whose static
    /// constructor uses `Assembly.GetExecutingAssembly().GetName().CodeBase` — this API is
    /// obsolete and returns null on .NET 8, so the template's catch-block swallows the
    /// failure and the native DLLs (copied to `bin\...\occt\x64\` by the package targets)
    /// are never registered for loading. Additionally the template has a `.pp` extension,
    /// so SDK-style projects never even compile it in.
    ///
    /// Fix: call SetDefaultDllDirectories + AddDllDirectory on the `occt\x64` output
    /// subdirectory. This must run before the first reference to any Occt type is JITted.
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

        public static void Configure()
        {
            if (_configured) return;

            string baseDir = AppContext.BaseDirectory;
            string platform = Environment.Is64BitProcess ? "x64" : "x86";
            string nativePath = Path.Combine(baseDir, "occt", platform);

            if (!Directory.Exists(nativePath))
                throw new DirectoryNotFoundException(
                    $"Occt.NET native DLL directory not found: '{nativePath}' " +
                    "(the Occt.NET package targets should have copied it to the output directory)");
            if (!File.Exists(Path.Combine(nativePath, "TKernel.dll")))
                throw new FileNotFoundException("TKernel.dll missing in " + nativePath);

            if (!SetDefaultDllDirectories(LoadLibrarySearchDefaultDirs))
                throw new InvalidOperationException(
                    "SetDefaultDllDirectories failed: " + Marshal.GetLastWin32Error());
            if (!AddDllDirectory(nativePath))
                throw new InvalidOperationException(
                    "AddDllDirectory failed: " + Marshal.GetLastWin32Error());

            Console.WriteLine($"[NativeLoader] native OCCT path registered: {nativePath}");
            _configured = true;
        }
    }
}
