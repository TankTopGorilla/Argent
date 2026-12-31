using System.Collections.Immutable;

namespace Argent.Recognition.Isolation.Export;

/// <summary>
/// Structural validation for both ends of the export wire. The parent validates the request
/// before staging it (a malformed request is a caller error, never sent to a child process)
/// and validates the worker's response before any stock file is trusted.
///
/// <para><b>Fail-closed.</b> Validation returns EVERY violation it finds and never repairs
/// anything; a non-empty result means the message must be rejected wholesale. A stock that
/// claims to be written but whose file is outside the requested output directory, whose
/// counts disagree with the request or whose bbox is not a real interval is rejected — the
/// parent never falls back to "probably fine".</para>
/// </summary>
public static class ExportValidator
{
    /// <summary>Absolute tolerance on the stock-containment arithmetic (mm), matching <c>PlanDocument</c>.</summary>
    private const double ContainmentEpsilonMm = 5e-6;

    /// <summary>Validates one request. Empty result means the request may be staged.</summary>
    public static ImmutableArray<string> Validate(ExportRequest? request)
    {
        var violations = ImmutableArray.CreateBuilder<string>();
        if (request is null)
        {
            violations.Add("request is null");
            return violations.ToImmutable();
        }

        if (!string.Equals(request.ProtocolVersion, ExportProtocol.ProtocolVersion, StringComparison.Ordinal))
        {
            violations.Add(
                $"protocol version '{request.ProtocolVersion ?? "null"}' is not '{ExportProtocol.ProtocolVersion}'");
        }

        if (string.IsNullOrWhiteSpace(request.CorrelationId))
            violations.Add("correlation id is empty");

        ValidateOutputDirectory(request.OutputDirectory, violations);

        if (!ExportProtocol.IsKnownFrameConvention(request.FrameConvention))
        {
            violations.Add(
                $"unknown frame convention '{request.FrameConvention}' (expected '{ExportProtocol.FramePlusXStart}', '{ExportProtocol.FramePlusXEnd}', or '{ExportProtocol.FramePlusZStart}')");
        }

        if (!ExportProtocol.IsKnownFormat(request.Format))
        {
            violations.Add(
                $"unknown export format '{request.Format}' (expected '{ExportProtocol.FormatStep}', '{ExportProtocol.FormatGCode}', or '{ExportProtocol.FormatBoth}')");
        }

        if (request.Laser is not null && !request.Laser.TryToDomain(out _, out string? laserError))
        {
            violations.Add($"invalid laser configuration: {laserError}");
        }

        if (request.Stocks is null || request.Stocks.Length == 0)
        {
            violations.Add("request carries no stocks");
            return violations.ToImmutable();
        }

        var stockKeys = new HashSet<string>(StringComparer.Ordinal);
        for (int s = 0; s < request.Stocks.Length; s++)
        {
            ExportStockDto? stock = request.Stocks[s];
            if (stock is null)
            {
                violations.Add($"stock[{s}] is null");
                continue;
            }

            string label = $"stock[{s}] (index {stock.Index}, job '{stock.JobId}')";
            if (string.IsNullOrWhiteSpace(stock.JobId))
                violations.Add($"{label}: job id is empty");

            string key = StockKey(stock.Index, stock.JobId);
            if (!stockKeys.Add(key))
                violations.Add($"{label}: duplicate (jobId, index) pair");

            if (!double.IsFinite(stock.StockLengthMm) || stock.StockLengthMm <= 0)
                violations.Add($"{label}: stock length must be finite and positive (got {stock.StockLengthMm})");

            if (!double.IsFinite(stock.StartGapMm) || stock.StartGapMm < 0)
                violations.Add($"{label}: start gap must be finite and non-negative (got {stock.StartGapMm})");

            if (!double.IsFinite(stock.HeadTrimMm) || stock.HeadTrimMm < 0)
                violations.Add($"{label}: head trim must be finite and non-negative (got {stock.HeadTrimMm})");

            if (!double.IsFinite(stock.KerfMm) || stock.KerfMm < 0)
                violations.Add($"{label}: kerf must be finite and non-negative (got {stock.KerfMm})");

            if (!double.IsFinite(stock.RightClampDeadzoneMm) || stock.RightClampDeadzoneMm < 0)
                violations.Add($"{label}: right clamp deadzone must be finite and non-negative (got {stock.RightClampDeadzoneMm})");

            if (stock.Items is null || stock.Items.Length == 0)
            {
                violations.Add($"{label}: no placements");
                continue;
            }

            var instanceIds = new HashSet<string>(StringComparer.Ordinal);
            var validItems = new List<ExportItemDto>(stock.Items.Length);
            for (int i = 0; i < stock.Items.Length; i++)
            {
                ExportItemDto? item = stock.Items[i];
                if (item is null)
                {
                    violations.Add($"{label}: item[{i}] is null");
                    continue;
                }

                string itemLabel = $"{label}: item[{i}] ('{item.InstanceId}')";
                if (string.IsNullOrWhiteSpace(item.InstanceId))
                    violations.Add($"{itemLabel}: instance id is empty");
                else if (!instanceIds.Add(item.InstanceId))
                    violations.Add($"{itemLabel}: duplicate instance id within the stock");

                if (string.IsNullOrWhiteSpace(item.SourcePath) ||
                    !Path.IsPathFullyQualified(item.SourcePath))
                {
                    violations.Add($"{itemLabel}: source path is not absolute ('{item.SourcePath}')");
                }

                if (!double.IsFinite(item.AllowedOverlapBeforeMm) || item.AllowedOverlapBeforeMm < 0)
                {
                    violations.Add(
                        $"{itemLabel}: allowed overlap {item.AllowedOverlapBeforeMm} must be finite and non-negative");
                    continue;
                }

                if (!double.IsFinite(item.RollDegrees))
                {
                    violations.Add(
                        $"{itemLabel}: roll angle {item.RollDegrees} must be finite");
                    continue;
                }

                if (!double.IsFinite(item.StartMm) || !double.IsFinite(item.ExpectedLengthMm))
                {
                    violations.Add($"{itemLabel}: start/length is not finite");
                    continue;
                }

                if (item.StartMm < 0)
                    violations.Add($"{itemLabel}: start {item.StartMm} is negative");

                if (item.ExpectedLengthMm <= 0)
                    violations.Add($"{itemLabel}: expected length {item.ExpectedLengthMm} is not positive");

                if (item.StartMm + item.ExpectedLengthMm >
                    stock.StockLengthMm + ContainmentEpsilonMm)
                {
                    violations.Add(
                        $"{itemLabel}: placement ends at {item.StartMm + item.ExpectedLengthMm:F6} mm, " +
                        $"beyond the stock length {stock.StockLengthMm:F6} mm");
                }

                if (item.StartMm >= 0 && item.ExpectedLengthMm > 0)
                    validItems.Add(item);
            }

            if (validItems.Count > 0)
            {
                validItems.Sort((a, b) => a.StartMm.CompareTo(b.StartMm));
                for (int i = 0; i < validItems.Count; i++)
                {
                    ExportItemDto curr = validItems[i];
                    if (curr.IsTailPiece && i != validItems.Count - 1)
                    {
                        violations.Add(
                            $"{label}: tail piece '{curr.InstanceId}' must be the last placement on the stock");
                    }

                    if (i == 0)
                    {
                        if (curr.CommonCutPartnerId is not null)
                        {
                            violations.Add(
                                $"{label}: first item '{curr.InstanceId}' cannot name common-cut partner '{curr.CommonCutPartnerId}'");
                        }

                        continue;
                    }

                    ExportItemDto prev = validItems[i - 1];
                    if (curr.CommonCutPartnerId is not null &&
                        !string.Equals(curr.CommonCutPartnerId, prev.InstanceId, StringComparison.Ordinal))
                    {
                        violations.Add(
                            $"{label}: item '{curr.InstanceId}' names common-cut partner '{curr.CommonCutPartnerId}' but its left neighbour is '{prev.InstanceId}'");
                    }

                    double minPartLength = Math.Min(prev.ExpectedLengthMm, curr.ExpectedLengthMm);
                    if (curr.AllowedOverlapBeforeMm >= minPartLength)
                    {
                        violations.Add(FormattableString.Invariant(
                            $"{label}: item '{curr.InstanceId}' allowed overlap {curr.AllowedOverlapBeforeMm:F6} mm must be strictly less than both its length {curr.ExpectedLengthMm:F6} mm and previous item '{prev.InstanceId}' length {prev.ExpectedLengthMm:F6} mm"));
                    }

                    double actual = curr.StartMm - (prev.StartMm + prev.ExpectedLengthMm);
                    double minAllowed = curr.AllowedOverlapBeforeMm > 0
                        ? -curr.AllowedOverlapBeforeMm
                        : 0;
                    if (actual < minAllowed - ContainmentEpsilonMm)
                    {
                        violations.Add(FormattableString.Invariant(
                            $"{label}: item '{curr.InstanceId}' overlaps '{prev.InstanceId}' (separation {actual:F6} mm < allowed {minAllowed:F6} mm)"));
                    }
                }
            }
        }

        return violations.ToImmutable();
    }

    /// <summary>
    /// Validates a worker response against the request it answers. Empty result means every
    /// stock result is structurally sound and every claimed file is inside the requested
    /// output directory.
    /// </summary>
    public static ImmutableArray<string> ValidateResponse(ExportRequest request, ExportResponse? response)
    {
        ArgumentNullException.ThrowIfNull(request);
        var violations = ImmutableArray.CreateBuilder<string>();
        if (response is null)
        {
            violations.Add("response is null");
            return violations.ToImmutable();
        }

        if (!string.Equals(response.ProtocolVersion, ExportProtocol.ProtocolVersion, StringComparison.Ordinal))
        {
            violations.Add(
                $"response protocol version '{response.ProtocolVersion ?? "null"}' is not '{ExportProtocol.ProtocolVersion}'");
        }

        if (!string.Equals(response.CorrelationId, request.CorrelationId, StringComparison.Ordinal))
            violations.Add("response correlation id does not match the request");

        if (response.Results is null)
        {
            violations.Add("response carries no results array");
            return violations.ToImmutable();
        }

        if (request.Stocks is null || request.Stocks.Length == 0)
        {
            violations.Add("request carries no stocks to match results against");
            return violations.ToImmutable();
        }

        var expected = new Dictionary<string, ExportStockDto>(StringComparer.Ordinal);
        foreach (ExportStockDto stock in request.Stocks)
        {
            if (stock is null)
            {
                violations.Add("request contains a null stock entry");
                continue;
            }

            expected[StockKey(stock.Index, stock.JobId)] = stock;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var writtenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int r = 0; r < response.Results.Length; r++)
        {
            ExportStockResultDto? result = response.Results[r];
            if (result is null)
            {
                violations.Add($"result[{r}] is null");
                continue;
            }

            string key = StockKey(result.Index, result.JobId);
            string label = $"result[{r}] (index {result.Index}, job '{result.JobId}')";
            if (!seen.Add(key))
                violations.Add($"{label}: duplicate result for this stock");

            if (!expected.TryGetValue(key, out ExportStockDto? stock))
            {
                violations.Add($"{label}: no such stock was requested");
                continue;
            }

            if (string.Equals(result.Status, ExportProtocol.WrittenStatus, StringComparison.Ordinal))
            {
                ValidateWrittenResult(request, result, stock, request.OutputDirectory, writtenPaths, label, violations);
            }
            else if (string.Equals(result.Status, ExportProtocol.FailedStatus, StringComparison.Ordinal))
            {
                if (string.IsNullOrWhiteSpace(result.FailureReason))
                    violations.Add($"{label}: a failed stock must carry a non-empty reason");
            }
            else
            {
                violations.Add($"{label}: unknown status '{result.Status}'");
            }
        }

        foreach (string expectedKey in expected.Keys)
        {
            if (!seen.Contains(expectedKey))
            {
                ExportStockDto stock = expected[expectedKey];
                violations.Add($"no result for requested stock (index {stock.Index}, job '{stock.JobId}')");
            }
        }

        return violations.ToImmutable();
    }

    /// <summary>
    /// Validates one "Written" stock against the disk, not just against its own claims: the
    /// path must be inside the output directory, must not have been claimed by an earlier
    /// stock in the same response, and must exist as a non-empty file. The count checks stay
    /// a sanity gate — the solid-level proof is the worker's post-write re-read (F5).
    /// </summary>
    private static void ValidateWrittenResult(
        ExportRequest request,
        ExportStockResultDto result,
        ExportStockDto stock,
        string outputDirectory,
        HashSet<string> writtenPaths,
        string label,
        ImmutableArray<string>.Builder violations)
    {
        bool includesStep = ExportProtocol.IncludesStep(request.Format);
        bool includesGCode = ExportProtocol.IncludesGCode(request.Format);
        bool emitToolpathJson = includesGCode && (request.Laser?.EmitToolpathJson ?? true);

        if (includesStep)
        {
            ValidateWrittenFile(result.Path, "file", outputDirectory, writtenPaths, label, violations);
        }
        else if (!string.IsNullOrWhiteSpace(result.Path))
        {
            ValidateWrittenFile(result.Path, "file", outputDirectory, writtenPaths, label, violations);
        }

        if (includesGCode)
        {
            ValidateWrittenFile(result.GCodePath, "G-code file", outputDirectory, writtenPaths, label, violations);

            if (emitToolpathJson)
            {
                ValidateWrittenFile(result.ToolpathJsonPath, "toolpath JSON file", outputDirectory, writtenPaths, label, violations);
            }
            else if (!string.IsNullOrWhiteSpace(result.ToolpathJsonPath))
            {
                ValidateWrittenFile(result.ToolpathJsonPath, "toolpath JSON file", outputDirectory, writtenPaths, label, violations);
            }

            ValidateToolpathSummary(result.ToolpathSummary, label, violations);
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(result.GCodePath))
                ValidateWrittenFile(result.GCodePath, "G-code file", outputDirectory, writtenPaths, label, violations);
            if (!string.IsNullOrWhiteSpace(result.ToolpathJsonPath))
                ValidateWrittenFile(result.ToolpathJsonPath, "toolpath JSON file", outputDirectory, writtenPaths, label, violations);
        }

        int expectedItems = stock.Items.Length;
        if (result.PlacedCount < 1 || result.PlacedCount > expectedItems)
        {
            violations.Add(
                $"{label}: PlacedCount {result.PlacedCount} is not between 1 and {expectedItems} placements");
        }

        if (result.SolidCount != expectedItems)
            violations.Add($"{label}: SolidCount {result.SolidCount} does not match {expectedItems} placements");

        double[] bounds =
        {
            result.BBoxXMin, result.BBoxXMax, result.BBoxYMin,
            result.BBoxYMax, result.BBoxZMin, result.BBoxZMax,
        };
        if (bounds.Any(v => !double.IsFinite(v)))
        {
            violations.Add($"{label}: bounding box is not finite");
        }
        else
        {
            if (result.BBoxXMax <= result.BBoxXMin)
            {
                violations.Add($"{label}: bounding box X interval is empty ({result.BBoxXMin}..{result.BBoxXMax})");
            }

            if (result.BBoxYMax < result.BBoxYMin || result.BBoxZMax < result.BBoxZMin)
            {
                violations.Add(
                    $"{label}: bounding box Y/Z interval is inverted (Y: {result.BBoxYMin}..{result.BBoxYMax}, Z: {result.BBoxZMin}..{result.BBoxZMax})");
            }
        }

        if (result.Warnings is null)
            violations.Add($"{label}: warnings array is null");
    }

    private static void ValidateWrittenFile(
        string? filePath,
        string kindLabel,
        string outputDirectory,
        HashSet<string> writtenPaths,
        string label,
        ImmutableArray<string>.Builder violations)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            violations.Add($"{label}: a written stock must carry its {kindLabel} path");
            return;
        }

        if (!Path.IsPathFullyQualified(filePath) || !IsInsideDirectory(outputDirectory, filePath))
        {
            violations.Add($"{label}: {kindLabel} '{filePath}' is outside the requested output directory");
            return;
        }

        string normalizedPath = Path.GetFullPath(filePath);
        if (!writtenPaths.Add(normalizedPath))
            violations.Add($"{label}: {kindLabel} '{filePath}' was already reported written by another stock");

        if (!File.Exists(filePath))
        {
            violations.Add($"{label}: claimed {kindLabel} '{filePath}' does not exist on disk");
        }
        else if (FileLength(filePath) is not > 0)
        {
            violations.Add($"{label}: claimed {kindLabel} '{filePath}' is empty or unreadable");
        }
    }

    private static void ValidateToolpathSummary(
        ExportToolpathSummaryDto? summary,
        string label,
        ImmutableArray<string>.Builder violations)
    {
        if (summary is null)
        {
            violations.Add($"{label}: G-code export must carry a non-null ToolpathSummary");
            return;
        }

        if (summary.ContourCount < 1)
            violations.Add($"{label}: ToolpathSummary.ContourCount must be >= 1 (got {summary.ContourCount})");
        if (summary.PierceCount < 1)
            violations.Add($"{label}: ToolpathSummary.PierceCount must be >= 1 (got {summary.PierceCount})");
        if (!double.IsFinite(summary.CutLengthMm) || summary.CutLengthMm < 0)
            violations.Add($"{label}: ToolpathSummary.CutLengthMm must be finite and non-negative");
        if (!double.IsFinite(summary.RapidLengthMm) || summary.RapidLengthMm < 0)
            violations.Add($"{label}: ToolpathSummary.RapidLengthMm must be finite and non-negative");
        if (!double.IsFinite(summary.EstimatedTimeSec) || summary.EstimatedTimeSec < 0)
            violations.Add($"{label}: ToolpathSummary.EstimatedTimeSec must be finite and non-negative");
        if (summary.CommonCutSavedCount < 0)
            violations.Add($"{label}: ToolpathSummary.CommonCutSavedCount must be non-negative");
        if (!double.IsFinite(summary.MaxBevelAngleDeg) || summary.MaxBevelAngleDeg < 0)
            violations.Add($"{label}: ToolpathSummary.MaxBevelAngleDeg must be finite and non-negative");
        if (string.IsNullOrWhiteSpace(summary.PostProcessor))
            violations.Add($"{label}: ToolpathSummary.PostProcessor is empty");
        if (string.IsNullOrWhiteSpace(summary.Kinematics))
            violations.Add($"{label}: ToolpathSummary.Kinematics is empty");
        if (string.IsNullOrWhiteSpace(summary.RotaryAxis))
            violations.Add($"{label}: ToolpathSummary.RotaryAxis is empty");
    }

    private static void ValidateOutputDirectory(string? directory, ImmutableArray<string>.Builder violations)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            violations.Add("output directory is empty");
            return;
        }

        if (!Path.IsPathFullyQualified(directory))
        {
            violations.Add($"output directory '{directory}' is not absolute");
            return;
        }

        if (!Directory.Exists(directory))
            violations.Add($"output directory '{directory}' does not exist");
    }

    /// <summary>
    /// File length in bytes, or null when the file vanished or cannot be read — the caller
    /// treats both as a missing payload, never as success.
    /// </summary>
    private static long? FileLength(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? info.Length : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// True when <paramref name="candidate"/> resolves inside <paramref name="directory"/>
    /// (normalized, trailing-separator prefix — a sibling directory sharing the name prefix
    /// does not pass). Invalid path characters are a containment failure, never an exception.
    /// </summary>
    private static bool IsInsideDirectory(string directory, string candidate)
    {
        try
        {
            string root = Path.GetFullPath(directory);
            if (!root.EndsWith(Path.DirectorySeparatorChar))
                root += Path.DirectorySeparatorChar;

            string full = Path.GetFullPath(candidate);
            return full.StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException
                                       or PathTooLongException or IOException)
        {
            return false;
        }
    }

    private static string StockKey(int index, string? jobId) => $"{index}\u001F{jobId}";
}
