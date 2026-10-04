using TPNA_V2.Domain;
using TPNA_V2.Geometry.Mapping;

namespace TPNA_V2.Geometry.IntegrationTests;

/// <summary>
/// The 26 approved real fixtures (13 parts × STEP + IGES) are recognized ONCE per test
/// process as one batch — every test here runs against real CAD recognition output, not
/// hand-built domain objects. Expectations come from the committed fixture manifest and
/// the Phase-0.1 report's measured values.
/// </summary>
public static class RealFixtures
{
    public static readonly IReadOnlyList<(PartDefinitionId Id, string Name, string Path)> Rows =
        TestPaths.ManifestRows
            .Select(r => (new PartDefinitionId($"{r.Group}/{r.Part}"), r.FileName, r.Path))
            .ToList();

    public static readonly Lazy<IReadOnlyList<RecognitionOutcome>> All =
        new(() => PartRecognizer.RecognizeBatch(Rows), LazyThreadSafetyMode.ExecutionAndPublication);

    public static RecognitionOutcome For(string group, string part, string format) =>
        All.Value.Single(o => o.Observation.SourcePath ==
            TestPaths.RowsFor(group, part).Single(r => r.Format == format).Path);

    public static IEnumerable<object[]> PartKeys() =>
        TestPaths.PartKeys.Select(k => new object[] { k.Group, k.Part });
}
