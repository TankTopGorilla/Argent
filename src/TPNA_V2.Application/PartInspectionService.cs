using System.Collections.Immutable;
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
    string? FailureReason,
    ImmutableArray<string> Warnings = default);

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

        var outcomes = new RecognitionOutcome?[filePaths.Count];
        var misses = new List<(int Index, (PartDefinitionId Id, string Name, string Path) Input)>();

        for (int i = 0; i < inputs.Count; i++)
        {
            (PartDefinitionId id, string name, string path) = inputs[i];
            if (RecognitionCache.TryGet(workerPath, path, out RecognitionOutcome? cached))
            {
                outcomes[i] = RecognitionCache.Rebind(cached, id, name);
            }
            else
            {
                misses.Add((i, inputs[i]));
            }
        }

        if (misses.Count > 0)
        {
            var recognizer = new IsolatedPartRecognizer(new IsolatedRecognitionOptions
            {
                WorkerPath = workerPath,
                Timeout = timeout,
            });

            var missInputs = misses.Select(m => m.Input).ToList();
            IReadOnlyList<RecognitionOutcome> missOutcomes =
                await recognizer.RecognizeBatchAsync(missInputs, cancellationToken).ConfigureAwait(false);

            for (int m = 0; m < misses.Count && m < missOutcomes.Count; m++)
            {
                RecognitionOutcome outcome = missOutcomes[m];
                outcomes[misses[m].Index] = outcome;
                RecognitionCache.Set(workerPath, misses[m].Input.Path, outcome);
            }
        }

        var results = new PartRecognitionInfo[filePaths.Count];
        for (int i = 0; i < filePaths.Count; i++)
        {
            RecognitionOutcome? outcome = outcomes[i];
            if (outcome is null)
            {
                results[i] = new PartRecognitionInfo(
                    false, string.Empty, null, "recognition returned no outcome for this part");
                continue;
            }

            results[i] = Summarize(outcome);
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
        BindingFacts facts = PrototypeRunner.FactsOf(definition);
        BindingDecision decision = BindingDecision.Evaluate(facts);
        SanityCheckResult sanity = DimensionSanityGuard.Check(
            definition.LengthMm,
            DimensionSanityGuard.MinSectionExtentOf(definition.Profile.Effective.Dimensions));

        if (!decision.PlacementReady)
        {
            string reason = string.Join(
                "; ",
                decision.Failures.Select(f => $"{f.Rule}: {f.Detail}"));
            return new PartRecognitionInfo(
                false,
                label,
                definition.LengthMm,
                string.IsNullOrWhiteSpace(reason) ? "part is not placement-ready" : reason,
                sanity.Warnings);
        }

        return new PartRecognitionInfo(true, label, definition.LengthMm, null, sanity.Warnings);
    }
}
