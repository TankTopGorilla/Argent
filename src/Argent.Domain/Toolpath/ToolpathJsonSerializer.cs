using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Argent.Domain.Toolpath;

/// <summary>
/// Strict JSON serializer and atomic UTF-8 (no BOM) file writer for <see cref="StockToolpath"/>
/// and G-code artifacts. Uses <see cref="JsonNumberHandling.Strict"/> so any NaN/Infinity throws fail-closed.
/// </summary>
public static class ToolpathJsonSerializer
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static JsonSerializerOptions SerializerOptions { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        NumberHandling = JsonNumberHandling.Strict,
        Converters =
        {
            new JsonStringEnumConverter(JsonNamingPolicy.CamelCase),
        },
    };

    public static string Serialize(StockToolpath toolpath)
    {
        ArgumentNullException.ThrowIfNull(toolpath);
        return JsonSerializer.Serialize(toolpath, SerializerOptions);
    }

    public static StockToolpath Deserialize(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        return JsonSerializer.Deserialize<StockToolpath>(json, SerializerOptions)
            ?? throw new JsonException("Deserialized StockToolpath was null.");
    }

    /// <summary>
    /// Atomically writes UTF-8 (without BOM) text to <paramref name="path"/> by creating any
    /// missing parent directory, writing to <c>path + ".tmp"</c>, and replacing via
    /// <see cref="File.Move(string, string, bool)"/>.
    /// </summary>
    public static void WriteAtomicUtf8(string path, string content)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(content);

        string fullPath = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string tempPath = fullPath + ".tmp";
        try
        {
            File.WriteAllText(tempPath, content, Utf8NoBom);
            File.Move(tempPath, fullPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch
            {
                // Preserve the original exception if cleanup fails.
            }

            throw;
        }
    }
}
