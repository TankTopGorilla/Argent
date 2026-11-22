using System.Text;
using TPNA_V2.Geometry;
using TPNA_V2.Geometry.Cad;
using TPNA_V2.Geometry.Export;
using TPNA_V2.Recognition.Isolation.Export;

namespace TPNA_V2.Recognition.Worker;

/// <summary>
/// Child-process entry point for the single-PART preview. Meshes ONE source file — a part that has not
/// been placed on any stock — and writes it as a <see cref="PreviewMeshFile"/> the desktop already knows
/// how to read.
///
/// <para><b>Launch contract</b> (the parent starts this executable WITHOUT a shell, arguments as a list):</para>
/// <list type="bullet">
/// <item><c>--preview &lt;one-part-file&gt; --response &lt;out.json&gt;</c> — absolute paths.</item>
/// <item>Exit 0: a validated mesh payload was published atomically at the response path.</item>
/// <item>Exit 2: usage/contract failure (an argument missing, the source file absent or not STEP/IGES).
/// No payload is written — the same meaning exit 2 already has for <c>--request</c> and <c>--export</c>.</item>
/// <item>Exit 3: the file WAS a supported format but could not be tessellated (import failed, no positive
/// axial extent, the mesh came back empty). The named reason is on stderr. No payload is written, because
/// an empty one would let an operator read "no geometry to show" as "this part is fine".</item>
/// <item>Any other exit: abnormal fault (unhandled exception, native AV) — no payload.</item>
/// </list>
///
/// <para><b>Why the payload IS the response.</b> Unlike recognition and export there is no second
/// process boundary to cross: the desktop reads exactly the file this verb writes, through
/// <see cref="PreviewMeshJson.Parse"/>. Routing it through a request/response envelope would mean
/// writing a second format for no gain, and <see cref="PreviewMeshFormat.MaxPayloadBytes"/> already
/// bounds it.</para>
///
/// <para><b>A stale payload is deleted before work starts.</b> A caller must never read the previous
/// part's mesh under this part's name, and that is true both when this verb fails and while it runs.</para>
/// </summary>
internal static class PartPreviewEntry
{
    /// <summary>The file could not be tessellated. Distinct from 2 so a caller can tell "your file is
    /// unusable" from "our previewer is broken".</summary>
    internal const int MeshFailedExitCode = 3;

    public static int Run(string sourcePath, string responsePath)
    {
        if (string.IsNullOrEmpty(sourcePath) || string.IsNullOrEmpty(responsePath))
        {
            Console.Error.WriteLine("usage: --preview <part.step|part.igs> --response <preview.json>");
            return 2;
        }

        // Before anything else: the answer for this part may not be the previous part's answer.
        DeleteQuietly(responsePath);

        if (!File.Exists(sourcePath))
        {
            Console.Error.WriteLine($"preview failed: file not found: {sourcePath}");
            return 2;
        }

        string extension = Path.GetExtension(sourcePath).ToLowerInvariant();
        if (extension is not (".step" or ".stp" or ".igs" or ".iges"))
        {
            Console.Error.WriteLine(
                $"preview failed: unsupported format '{extension}' — preview accepts STEP (.step/.stp) " +
                "and IGES (.igs/.iges) only");
            return 2;
        }

        string partId = Path.GetFileNameWithoutExtension(sourcePath);
        PartPreviewMesher.Result result;
        try
        {
            result = PartPreviewMesher.Mesh(sourcePath, partId);
        }
        catch (NativeEnvironmentException ex)
        {
            // A statement about the machine, not this part: reported as its own kind of failure so an
            // operator is never told their geometry is bad because a DLL did not load.
            Console.Error.WriteLine($"preview failed: native CAD runtime unavailable: {ex.Message}");
            return 2;
        }

        if (!result.IsAvailable || result.Body is null)
        {
            Console.Error.WriteLine("preview failed: " + (result.Failure ?? "no mesh was produced"));
            return MeshFailedExitCode;
        }

        PreviewBodyMesh body = result.Body;

        // The stock record is only a transport here: PreviewMeshJson already reads this shape, and the
        // payload's frame ("part") tells every consumer that this "stock" is a part, not a bar. The
        // length carries the MEASURED span so a caller showing "used vs length" shows no fiction, and
        // index 1 matches the one-based convention the export writes.
        var stock = new PreviewStockMesh(
            JobId: partId,
            Index: 1,
            File: Path.GetFileName(sourcePath),
            LengthMm: body.LengthMm,
            Bodies: new[] { body });

        PreviewMeshFile file = PreviewMeshFile.Create(new[] { stock }) with
        {
            Frame = PreviewMeshFormat.PartFrame,
        };

        if (!PreviewMeshJson.TryWriteAtomic(responsePath, file, out long bytes, out string? error))
        {
            Console.Error.WriteLine("preview failed: the payload could not be written: " + error);
            return MeshFailedExitCode;
        }

        // The answer to "did it work" must come from reading our own output back, not from the fact
        // that a write returned true.
        PreviewMeshLoad reloaded = PreviewMeshJson.Read(responsePath);
        if (!reloaded.IsAvailable)
        {
            Console.Error.WriteLine("preview failed: the payload did not validate after writing: " +
                                    reloaded.Message);
            DeleteQuietly(responsePath);
            return MeshFailedExitCode;
        }

        Console.Out.WriteLine(
            $"preview: {bytes} bytes, body={body.InstanceId}, triangles={body.TriangleCount}, " +
            FormattableString.Invariant($"length={body.LengthMm:F3} mm, ") +
            $"frame={PreviewMeshFormat.PartFrame}, out={responsePath}");
        return 0;
    }

    private static void DeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: the write that follows overwrites atomically, and a caller that reads
            // before then gets the payload it already had — the same part it asked about.
        }
    }
}
