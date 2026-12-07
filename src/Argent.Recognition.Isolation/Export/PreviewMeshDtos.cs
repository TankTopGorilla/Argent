using System.Collections.Immutable;
using System.Text;
using System.Text.Json;

namespace Argent.Recognition.Isolation.Export;

/// <summary>
/// Constants of the preview-mesh file the export worker writes beside the stock STEP files.
///
/// <para><b>Why a file and not the response.</b> The mesh is display data, not a verdict: it can be
/// megabytes, and <see cref="ExportProtocol.MaxResponseBytes"/> exists so a wire message stays tiny.
/// A file also lets the desktop draw a preview long after the exchange ended.</para>
///
/// <para><b>Frame.</b> Every vertex is STOCK-LOCAL millimetres: stations run along <c>+X</c> exactly
/// as the STEP stock frame does (<c>x = startMm .. startMm + lengthMm</c>), and the section is
/// centred on <c>Y = 0, Z = 0</c>, so the view needs no per-body transform at all.</para>
/// </summary>
public static class PreviewMeshFormat
{
    /// <summary>File name, in the export's own output directory, next to the STEP files.</summary>
    public const string FileName = "preview.json";

    /// <summary>Payload schema version. A reader that does not know this number says so, never guesses.</summary>
    public const int Schema = 1;

    /// <summary>Discriminator, so a stray JSON file is not mistaken for a mesh payload.</summary>
    public const string Kind = "argent-preview-mesh";

    /// <summary>The stock axis: stations run along +X.</summary>
    public const string Axis = "x";

    /// <summary>The axis the camera treats as up when it opens.</summary>
    public const string Up = "z";

    /// <summary>
    /// Coordinate unit of every vertex.
    /// </summary>
    public const string Unit = "mm";

    /// <summary>
    /// <see cref="PreviewMeshFile.Frame"/> of an EXPORT payload: vertices are in the stock's own
    /// frame, where <c>x</c> runs along the bar from its start. This is what every payload written
    /// before the <c>--preview</c> verb meant, so it is also the value a payload that omits the field
    /// is read as — an absent frame can never be mistaken for a part frame.
    /// </summary>
    public const string StockFrame = "stock";

    /// <summary>
    /// <see cref="PreviewMeshFile.Frame"/> of a single-PART payload (the <c>--preview</c> verb):
    /// vertices are in the PART's own frame, <b>not</b> a stock frame. There is no stock, no station,
    /// no start clearance and no remnant — the part spans <c>-length/2 .. +length/2</c> along <c>+X</c>
    /// and is centred on <c>Y = Z = 0</c>. A view drawing this must not draw a capacity track or a
    /// remnant envelope: those would describe a bar that does not exist.
    /// </summary>
    public const string PartFrame = "part";

    /// <summary>Right-handed frame, matching the exported STEP.</summary>
    public const string Handedness = "right";

    /// <summary>
    /// Vertices are written with this many decimals: 0.01 mm, twenty times finer than the 0.5 mm
    /// display deflection, and the difference between a ~500 KB payload and a ~1.5 MB one.
    /// </summary>
    public const int VertexDecimals = 2;

    /// <summary>
    /// Above this the worker drops the payload and says so on stderr instead of filling a disk.
    /// A 19-part job measures ~0.5 MB, so this is two orders of magnitude of headroom.
    /// </summary>
    public const long MaxPayloadBytes = 32L * 1024 * 1024;
}

/// <summary>
/// One run's display mesh. <see cref="Stocks"/> holds one entry per stock that was actually written;
/// a failed stock has no bodies and is simply absent, because there is nothing on it to draw.
///
/// <para><b><see cref="Frame"/>.</b> Every payload written before the <c>--preview</c> verb existed
/// carried STOCK coordinates, so <see cref="PreviewMeshFormat.StockFrame"/> is both their meaning and
/// the default: a payload that omits the field is a stock payload, never a part one. The
/// <c>--preview</c> verb writes <see cref="PreviewMeshFormat.PartFrame"/> instead, where the single
/// body spans <c>-length/2 .. +length/2</c> along <c>+X</c> and is centred on Y/Z — see
/// <see cref="PreviewMeshFormat.PartFrame"/> for why a view must not add a capacity track to it.</para>
/// </summary>
public sealed record PreviewMeshFile(
    int Schema,
    string Kind,
    string Unit,
    string Axis,
    string Up,
    string Handedness,
    PreviewStockMesh[] Stocks,
    string Frame = PreviewMeshFormat.StockFrame)
{
    /// <summary>An empty payload with every constant filled in from <see cref="PreviewMeshFormat"/>.</summary>
    public static PreviewMeshFile Create(params PreviewStockMesh[] stocks) =>
        new(
            PreviewMeshFormat.Schema,
            PreviewMeshFormat.Kind,
            PreviewMeshFormat.Unit,
            PreviewMeshFormat.Axis,
            PreviewMeshFormat.Up,
            PreviewMeshFormat.Handedness,
            stocks ?? Array.Empty<PreviewStockMesh>());

    /// <summary>How many bodies the whole payload carries.</summary>
    public int BodyCount
    {
        get
        {
            int total = 0;
            foreach (PreviewStockMesh stock in Stocks ?? Array.Empty<PreviewStockMesh>())
            {
                total += stock?.Bodies?.Length ?? 0;
            }

            return total;
        }
    }

    /// <summary>How many triangles the whole payload carries — the size figure that actually matters.</summary>
    public int TriangleCount
    {
        get
        {
            int total = 0;
            foreach (PreviewStockMesh stock in Stocks ?? Array.Empty<PreviewStockMesh>())
            {
                foreach (PreviewBodyMesh body in stock?.Bodies ?? Array.Empty<PreviewBodyMesh>())
                {
                    total += body?.TriangleCount ?? 0;
                }
            }

            return total;
        }
    }
}

/// <summary>One written stock: its identity in the plan, its length, and the bodies standing on it.</summary>
public sealed record PreviewStockMesh(
    string JobId,
    int Index,
    string File,
    double LengthMm,
    PreviewBodyMesh[] Bodies);

/// <summary>
/// One placed body, in stock-local millimetres. <see cref="Vertices"/> is a flat <c>x,y,z</c> triplet
/// list; <see cref="Indices"/> is a triangle list into it. OCCT hands back an unshared triangle soup,
/// so the indices are the identity sequence today — the array is still carried so a future
/// vertex-shared mesh needs no schema change.
/// </summary>
public sealed record PreviewBodyMesh(
    string InstanceId,
    string PartId,
    int ColourKey,
    double StartMm,
    double LengthMm,
    double[] Vertices,
    int[] Indices)
{
    /// <summary>Triangles in this body; 0 for a malformed index list rather than a throw.</summary>
    public int TriangleCount => Indices is null ? 0 : Indices.Length / 3;
}

/// <summary>
/// The result of reading a payload: either a mesh, or the honest sentence the view shows instead of
/// an empty viewport. Never throws — a missing, stale, truncated or hand-edited file is a normal
/// outcome of a folder an operator may have touched.
/// </summary>
public sealed record PreviewMeshLoad(PreviewMeshFile? File, string Message)
{
    /// <summary>The one sentence the view shows when there is nothing honest to draw.</summary>
    public const string UnavailableMessage = "3D preview unavailable for this export";

    /// <summary>True exactly when a validated payload is available.</summary>
    public bool IsAvailable => File is not null;

    public static PreviewMeshLoad Ok(PreviewMeshFile file) => new(file, string.Empty);

    /// <summary>Unavailable, with the sentence first and the reason as a parenthetical.</summary>
    public static PreviewMeshLoad Unavailable(string reason) =>
        new(null, string.IsNullOrWhiteSpace(reason)
            ? UnavailableMessage
            : $"{UnavailableMessage} ({reason})");
}

/// <summary>
/// The payload's only reader and writer. Both ends of the process boundary share this type, so the
/// worker cannot write a shape the desktop does not parse (`RecognitionProtocol.SharedOptions`
/// precedent: one options instance, one contract).
/// </summary>
public static class PreviewMeshJson
{
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>Serializes the payload, rounding every vertex to <see cref="PreviewMeshFormat.VertexDecimals"/>.</summary>
    public static string Serialize(PreviewMeshFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return JsonSerializer.Serialize(Round(file), WriteOptions);
    }

    /// <summary>Parses and validates a payload; never throws for content reasons.</summary>
    public static PreviewMeshLoad Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return PreviewMeshLoad.Unavailable("payload is empty");
        }

        PreviewMeshFile? file;
        try
        {
            file = JsonSerializer.Deserialize<PreviewMeshFile>(json, ReadOptions);
        }
        catch (JsonException ex)
        {
            return PreviewMeshLoad.Unavailable("payload is not valid JSON: " + ex.Message);
        }

        return Validate(file);
    }

    /// <summary>Reads a payload from disk; a missing or unreadable file is an unavailable payload.</summary>
    public static PreviewMeshLoad Read(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return PreviewMeshLoad.Unavailable($"{PreviewMeshFormat.FileName} was not found in the export folder");
        }

        string json;
        try
        {
            json = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return PreviewMeshLoad.Unavailable(
                $"{PreviewMeshFormat.FileName} could not be read: {ex.GetType().Name}");
        }

        return Parse(json);
    }

    /// <summary>
    /// Writes the payload atomically (temp file, then move), so a torn write never lands under the
    /// name the view reads. Returns false with a reason instead of throwing: the preview is never
    /// allowed to fail an export that produced valid STEP files.
    /// </summary>
    public static bool TryWriteAtomic(string path, PreviewMeshFile file, out long bytes, out string? error)
    {
        ArgumentNullException.ThrowIfNull(file);
        bytes = 0;
        error = null;

        byte[] payload;
        try
        {
            payload = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
                .GetBytes(Serialize(file));
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            error = "payload could not be serialized: " + ex.Message;
            return false;
        }

        if (payload.LongLength > PreviewMeshFormat.MaxPayloadBytes)
        {
            error = $"payload of {payload.LongLength} bytes exceeds the {PreviewMeshFormat.MaxPayloadBytes}-byte limit";
            return false;
        }

        string tempPath = path + ".tmp";
        try
        {
            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllBytes(tempPath, payload);
            File.Move(tempPath, path, overwrite: true);
            bytes = payload.LongLength;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = $"{ex.GetType().Name}: {ex.Message}";
            try
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                // Best effort: the caller already reports the failed write.
            }

            return false;
        }
    }

    /// <summary>
    /// The payload with every vertex rounded. Separated from <see cref="Serialize"/> so the rounding
    /// rule is one function a test can name rather than a side effect of the writer.
    /// </summary>
    internal static PreviewMeshFile Round(PreviewMeshFile file)
    {
        PreviewStockMesh[] stocks = new PreviewStockMesh[file.Stocks?.Length ?? 0];
        for (int s = 0; s < stocks.Length; s++)
        {
            PreviewStockMesh stock = file.Stocks![s]!;
            PreviewBodyMesh[] bodies = new PreviewBodyMesh[stock.Bodies?.Length ?? 0];
            for (int b = 0; b < bodies.Length; b++)
            {
                PreviewBodyMesh body = stock.Bodies![b]!;
                double[] vertices = new double[body.Vertices?.Length ?? 0];
                for (int v = 0; v < vertices.Length; v++)
                {
                    vertices[v] = RoundVertex(body.Vertices![v]);
                }

                bodies[b] = body with { Vertices = vertices, Indices = (int[])(body.Indices ?? Array.Empty<int>()).Clone() };
            }

            stocks[s] = stock with { Bodies = bodies };
        }

        return file with { Stocks = stocks };
    }

    /// <summary>
    /// One coordinate, rounded to <see cref="PreviewMeshFormat.VertexDecimals"/>. Negative zero is
    /// normalised to positive zero so the payload has one spelling of "on the centre line".
    /// </summary>
    internal static double RoundVertex(double value)
    {
        if (!double.IsFinite(value))
        {
            // Rejected by TryWriteAtomic's serializer guard; keep the value so the failure is visible
            // rather than silently writing a zero that would look like real geometry.
            return value;
        }

        double rounded = Math.Round(value, PreviewMeshFormat.VertexDecimals, MidpointRounding.AwayFromZero);
        return rounded == 0 ? 0d : rounded;
    }

    /// <summary>
    /// Structural validation. Returns the first violation as the reason, because the view shows one
    /// sentence and a list helps nobody standing at a machine.
    /// </summary>
    internal static PreviewMeshLoad Validate(PreviewMeshFile? file)
    {
        if (file is null)
        {
            return PreviewMeshLoad.Unavailable("payload carries no mesh");
        }

        if (!string.Equals(file.Kind, PreviewMeshFormat.Kind, StringComparison.Ordinal)
            && !string.Equals(file.Kind, "tpna-preview-mesh", StringComparison.Ordinal))
        {
            return PreviewMeshLoad.Unavailable(
                $"payload kind '{file.Kind}' is not '{PreviewMeshFormat.Kind}'");
        }

        if (file.Schema != PreviewMeshFormat.Schema)
        {
            return PreviewMeshLoad.Unavailable(
                $"payload schema {file.Schema} is not {PreviewMeshFormat.Schema}");
        }

        if (!string.Equals(file.Axis, PreviewMeshFormat.Axis, StringComparison.Ordinal))
        {
            return PreviewMeshLoad.Unavailable($"payload axis '{file.Axis}' is not '{PreviewMeshFormat.Axis}'");
        }

        if (!string.Equals(file.Up, PreviewMeshFormat.Up, StringComparison.Ordinal))
        {
            return PreviewMeshLoad.Unavailable($"payload up '{file.Up}' is not '{PreviewMeshFormat.Up}'");
        }

        if (!string.Equals(file.Handedness, PreviewMeshFormat.Handedness, StringComparison.Ordinal))
        {
            return PreviewMeshLoad.Unavailable(
                $"payload handedness '{file.Handedness}' is not '{PreviewMeshFormat.Handedness}'");
        }

        if (!string.Equals(file.Unit, PreviewMeshFormat.Unit, StringComparison.Ordinal))
        {
            return PreviewMeshLoad.Unavailable($"payload unit '{file.Unit}' is not '{PreviewMeshFormat.Unit}'");
        }

        // An absent frame deserializes as the stock frame (the record default), so this rejects only
        // a payload that NAMES a frame the reader does not know — never an older stock payload.
        if (!string.Equals(file.Frame, PreviewMeshFormat.StockFrame, StringComparison.Ordinal)
            && !string.Equals(file.Frame, PreviewMeshFormat.PartFrame, StringComparison.Ordinal))
        {
            return PreviewMeshLoad.Unavailable(
                $"payload frame '{file.Frame}' is neither '{PreviewMeshFormat.StockFrame}' nor '{PreviewMeshFormat.PartFrame}'");
        }

        if (file.Stocks is null || file.Stocks.Length == 0)
        {
            return PreviewMeshLoad.Unavailable("payload carries no stocks");
        }

        for (int s = 0; s < file.Stocks.Length; s++)
        {
            PreviewStockMesh? stock = file.Stocks[s];
            if (stock is null || stock.Bodies is null || stock.Bodies.Length == 0)
            {
                return PreviewMeshLoad.Unavailable($"stock[{s}] carries no bodies");
            }

            for (int b = 0; b < stock.Bodies.Length; b++)
            {
                PreviewBodyMesh? body = stock.Bodies[b];
                string where = $"body[{b}] of stock[{s}]";

                if (body?.Vertices is null || body.Indices is null)
                {
                    return PreviewMeshLoad.Unavailable($"{where} has no mesh");
                }

                if (body.Vertices.Length == 0 || body.Vertices.Length % 3 != 0)
                {
                    return PreviewMeshLoad.Unavailable(
                        $"{where} has {body.Vertices.Length} vertex coordinates, which is not a multiple of three");
                }

                if (body.Indices.Length == 0 || body.Indices.Length % 3 != 0)
                {
                    return PreviewMeshLoad.Unavailable(
                        $"{where} has {body.Indices.Length} indices, which is not a triangle list");
                }

                int vertexCount = body.Vertices.Length / 3;
                for (int i = 0; i < body.Indices.Length; i++)
                {
                    int index = body.Indices[i];
                    if (index < 0 || index >= vertexCount)
                    {
                        return PreviewMeshLoad.Unavailable(
                            $"{where} has index {index} at {i}, outside the {vertexCount} vertices it names");
                    }
                }

                for (int v = 0; v < body.Vertices.Length; v++)
                {
                    if (!double.IsFinite(body.Vertices[v]))
                    {
                        return PreviewMeshLoad.Unavailable($"{where} has a non-finite coordinate at {v}");
                    }
                }
            }
        }

        return PreviewMeshLoad.Ok(file);
    }
}
