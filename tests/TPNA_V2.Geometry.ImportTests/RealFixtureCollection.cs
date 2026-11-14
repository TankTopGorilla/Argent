using Xunit;

namespace TPNA_V2.Geometry.ImportTests;

/// <summary>
/// Serialises the real-fixture import tests against each other AND keeps them isolated from the
/// robustness tests, which deliberately read a unit-mismatched IGES/STEP file.
///
/// <para><b>Why a collection is needed.</b> Reading the inch-flagged IGES fixture leaves OCCT's
/// global model state warm; the next IGES read in the same process then fails sewing with
/// "no single valid solid (0 solid(s) in import; conservative sewing recovery failed)". Measured:
/// <c>IgasFlatFitOffsetTests</c> passes 7/7 alone, but fails P2 when <c>ImportRobustnessTests</c>
/// ran first in the same process. The kernel is a single global singleton, so the isolation has to
/// come from the test harness.</para>
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class RealFixtureCollection
{
    public const string Name = "real-fixture-import";
}
