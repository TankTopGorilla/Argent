using System.Globalization;
using TPNA_V2.Domain;
using TPNA_V2.Geometry.Mapping;
using TPNA_V2.Recognition.Isolation;

namespace TPNA_V2.Application;

/// <summary>
/// Per-part recognition summary surfaced in the desktop Import Parts dialog before a full nest runs.
/// Pure data — no OCCT or Geometry types cross this boundary.
/// </summary>
public sealed record PartRecognitionInfo(
    bool Succeeded,
    string ProfileLabel,
    double? LengthMm,
    string? FailureReason);

/// <summary>
/// Inspects one or more picked CAD files through the isolated recognition worker and evaluates the
/// same binding gate <see cref="PrototypeRunner"/> uses, so a part that would fail at run time is
/// already visibly flagged with its reason inside the Import Parts dialog.
/// </summary>
public static class PartInspectionService
{
    public static async Task<IReadOnlyList<PartRecognitionInfo>> InspectBatchAsync(
        IReadOnlyList<string> filePaths,
        string workerPath,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filePaths);
        if (filePaths.Count == 0)
        {
            return Array.Empty<PartRecognitionInfo>();
        }

        // Assign unique request ids even if two picked paths share a stem — the dialog still flags
        // duplicate stems on its own, while the worker requires unique ids within one request batch.
        var inputs = new List<(PartDefinitionId Id, string Name, string Path)>(filePaths.Count);
        for (int i = 0; i < filePaths.Count; i++)
        {
            string path = filePaths[i];
            string stem = Path.GetFileNameWithoutExtension(path);
            string uniqueId = string.Create(CultureInfo.InvariantCulture, $"import-{i}-{stem}");
            inputs.Add((new PartDefinitionId(uniqueId), stem, path));
        }

        var recognizer = new IsolatedPartRecognizer(new IsolatedRecognitionOptions
        {
            WorkerPath = workerPath,
            Timeout = timeout,
        });

        IReadOnlyList<RecognitionOutcome> outcomes =
            await recognizer.RecognizeBatchAsync(inputs, cancellationToken).ConfigureAwait(false);

        var results = new PartRecognitionInfo[filePaths.Count];
        for (int i = 0; i < filePaths.Count; i++)
        {
            if (i >= outcomes.Count)
            {
                results[i] = new PartRecognitionInfo(
                    false, string.Empty, null, "recognition returned no outcome for this part");
                continue;
            }

            results[i] = Summarize(outcomes[i]);
        }

        return results;
    }

    internal static PartRecognitionInfo Summarize(RecognitionOutcome outcome)
    {
        if (outcome.Definition is null)
        {
            return new PartRecognitionInfo(
                false,
                string.Empty,
                null,
                outcome.ReviewReason ?? "recognition did not produce a definition");
        }

        ImportedPartDefinition definition = outcome.Definition;
        string label = PrototypeRunner.CrossSectionLabel(
            definition.Profile.Effective.Shape,
            definition.Profile.Effective.Dimensions);
        BindingDecision decision = BindingDecision.Evaluate(PrototypeRunner.FactsOf(definition));

        if (!decision.PlacementReady)
        {
            string reason = string.Join(
                "; ",
                decision.Failures.Select(f => $"{f.Rule}: {f.Detail}"));
            return new PartRecognitionInfo(
                false,
                label,
                definition.LengthMm,
                string.IsNullOrWhiteSpace(reason) ? "part is not placement-ready" : reason);
        }

        return new PartRecognitionInfo(true, label, definition.LengthMm, null);
    }
}
