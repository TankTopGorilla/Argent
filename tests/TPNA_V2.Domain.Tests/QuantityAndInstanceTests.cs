using System.Collections.Immutable;
using TPNA_V2.Domain;

namespace TPNA_V2.Domain.Tests;

public class QuantityAndInstanceTests
{
    private static CrossSectionIdentity SqIdentity =>
        new(SectionShape.RectangularTube, new TubeProfileDimensions(40, 40, 4), TestSupport.SqContour);

    private static CrossSectionIdentity RectIdentity =>
        new(SectionShape.RectangularTube, new TubeProfileDimensions(60, 40, 3.2m), TestSupport.RectContour);

    private static readonly JobSettings AnySettings = new(6000, 0, 3, 0);

    [Fact]
    public void Sq_cutting_list_yields_7_definitions_and_19_instances()
    {
        List<PartRequest> requests = TestSupport.SqRequests();

        Assert.Equal(7, requests.Count);
        Assert.Equal(19, requests.Sum(r => r.Quantity));

        Job job = Job.Create(new JobId("SQ"), SqIdentity, AnySettings, requests);

        Assert.Equal(19, job.Instances.Length);
        Assert.Equal(19, job.Instances.Select(i => i.Id).Distinct().Count());
        Assert.Equal(4, job.Instances.Count(i => i.DefinitionId.Value == "SQ/P3"));
        Assert.Equal(1, job.Instances.Count(i => i.DefinitionId.Value == "SQ/P6"));
    }

    [Fact]
    public void Rect_cutting_list_yields_6_definitions_and_12_instances()
    {
        List<PartRequest> requests = TestSupport.RectRequests();

        Assert.Equal(6, requests.Count);
        Assert.Equal(12, requests.Sum(r => r.Quantity));

        Job job = Job.Create(new JobId("RECT"), RectIdentity, AnySettings, requests);

        Assert.Equal(12, job.Instances.Length);
        Assert.Equal(12, job.Instances.Select(i => i.Id).Distinct().Count());
        Assert.Equal(2, job.Instances.Count(i => i.DefinitionId.Value == "RECT/P6"));
    }

    [Fact]
    public void Instance_ids_are_stable_and_linked_to_their_definition()
    {
        PartRequest request = TestSupport.SqRequests().Single(r => r.Definition.Id.Value == "SQ/P3");

        ImmutableArray<PartInstance> first = PartInstance.Expand(request);
        ImmutableArray<PartInstance> second = PartInstance.Expand(request);

        Assert.Equal(new[] { "SQ/P3#1", "SQ/P3#2", "SQ/P3#3", "SQ/P3#4" }, first.Select(i => i.Id.Value));
        Assert.Equal(first.Select(i => i.Id.Value), second.Select(i => i.Id.Value));
        Assert.All(first, i => Assert.Equal("SQ/P3", i.DefinitionId.Value));
    }

    [Fact]
    public void Quantity_must_be_at_least_one()
    {
        ImportedPartDefinition definition = TestSupport.SqRequests()[0].Definition;

        Assert.Throws<ArgumentException>(() => new PartRequest(definition, 0));
        Assert.Throws<ArgumentException>(() => new PartRequest(definition, -1));
    }
}
