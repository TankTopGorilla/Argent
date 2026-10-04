using System.Collections.Immutable;
using System.Reflection;
using System.Text;
using System.Text.Json;
using TPNA_V2.Geometry.Mapping;
using TPNA_V2.Recognition.Isolation.Protocol;

namespace TPNA_V2.Recognition.Isolation.Tests;

public class ProtocolTests
{
    private static readonly string[] ExpectedInputs = ["SQ/P3#1", "SQ/P3#2"];

    private static PartRecognitionResult ObservedResult(string id, double[] outer, double[] inner) =>
        new(
            id,
            "Part",
            "/parts/" + id + ".step",
            RecognitionStatus.Observed.ToString(),
            null,
            "STEP",
            800.0,
            new SectionWireDto("SQUARE", 40.0, 40.0, 4.0, 4.0, 90.0, outer, inner, 400.0),
            new EndWireDto("SQUARE", null, Array.Empty<CutFaceRegionWireDto>(), ""),
            new EndWireDto("SQUARE", null, Array.Empty<CutFaceRegionWireDto>(), ""),
            ContourSampleValid: true,
            Array.Empty<string>());

    private static RecognitionResponse BuildResponse(string correlationId, string[] ids, double[] outer, double[] inner) =>
        new(RecognitionProtocol.ProtocolVersion, correlationId,
            ids.Select(id => ObservedResult(id, outer, inner)).ToArray());

    private static byte[] Encode<T>(T value) =>
        Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, RecognitionProtocol.SharedOptions));

    [Fact]
    public void SerializeResponseThenParseEchoesAllFields()
    {
        var outer = Enumerable.Range(1, 360).Select(i => (double)i).ToArray();
        var inner = Enumerable.Range(1, 360).Select(i => (double)(i + 0.5)).ToArray();
        var response = BuildResponse("corr-1", ExpectedInputs, outer, inner);

        var bytes = Encode(response);
        var parsed = JsonSerializer.Deserialize<RecognitionResponse>(bytes, RecognitionProtocol.SharedOptions);

        Assert.NotNull(parsed);
        Assert.Equal(RecognitionProtocol.ProtocolVersion, parsed!.ProtocolVersion);
        Assert.Equal("corr-1", parsed.CorrelationId);
        Assert.Equal(2, parsed.Results.Length);

        var section = parsed.Results[0].Section!;
        Assert.Equal("SQUARE", section.Family);
        Assert.Equal(40.0, section.D1Mm);
        Assert.Equal(90.0, section.ProfileAngleDeg);
        Assert.Equal(400.0, section.StationMm);
        Assert.Equal(360, section.OuterWidths.Length);
        Assert.Equal(360, section.InnerWidths.Length);
        Assert.Equal(outer[100], section.OuterWidths[100]);
        Assert.Equal(inner[250], section.InnerWidths[250]);

        Assert.Equal(RecognitionStatus.Observed.ToString(), parsed.Results[0].Status);
        Assert.Equal("STEP", parsed.Results[0].Format);
        Assert.Equal(800.0, parsed.Results[0].LengthMm);
        Assert.True(parsed.Results[0].ContourSampleValid);
    }

    [Fact]
    public void RoundTripPreservesEndRegionsAndEvidence()
    {
        var response = new RecognitionResponse(
            RecognitionProtocol.ProtocolVersion,
            "corr-2",
            new[]
            {
                new PartRecognitionResult(
                    "SQ/P3#1",
                    "Part",
                    "/parts/SQ/P3#1.step",
                    RecognitionStatus.Observed.ToString(),
                    null,
                    "IGES",
                    null,
                    new SectionWireDto("RECT", 60.0, 40.0, 3.2, 3.2, 45.0,
                        Enumerable.Repeat(60.0, 360).ToArray(),
                        Enumerable.Repeat(53.6, 360).ToArray(),
                        300.0),
                    new EndWireDto("MITER", 37.5,
                        new[]
                        {
                            new CutFaceRegionWireDto(20.0, 100.0),
                            new CutFaceRegionWireDto(55.0, 175.0),
                        },
                        ""),
                    new EndWireDto("REVIEW_REQUIRED", null, Array.Empty<CutFaceRegionWireDto>(), "complex end"),
                    true,
                    new[] { "region count 2", "miter 37.5" }),
            });

        var parsed = JsonSerializer.Deserialize<RecognitionResponse>(
            Encode(response), RecognitionProtocol.SharedOptions);

        var endA = parsed!.Results[0].EndA!;
        Assert.Equal("MITER", endA.Kind);
        Assert.Equal(37.5, endA.NormalAngleDeg);
        Assert.Equal(2, endA.Regions.Length);
        Assert.Equal(20.0, endA.Regions[0].NormalAngleDeg);
        Assert.Equal(100.0, endA.Regions[0].AreaMm2);
        Assert.Equal(55.0, endA.Regions[1].NormalAngleDeg);

        var endB = parsed.Results[0].EndB!;
        Assert.Equal("REVIEW_REQUIRED", endB.Kind);
        Assert.Equal("complex end", endB.Note);

        Assert.Equal(new[] { "region count 2", "miter 37.5" }, parsed.Results[0].Evidence);
    }

    [Fact]
    public void EmptyResponseIsRejected()
    {
        var result = ResponseValidator.Validate(Array.Empty<byte>(), "corr", ExpectedInputs);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Failures, f => f.Code == ProtocolViolationCode.EmptyResponse);
    }

    [Fact]
    public void OversizedResponseIsRejected()
    {
        var big = new byte[RecognitionProtocol.MaxResponseBytes + 1];
        Array.Fill(big, (byte)'{');
        var result = ResponseValidator.Validate(big, "corr", ExpectedInputs);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Failures, f => f.Code == ProtocolViolationCode.ResponseOversized);
    }

    [Fact]
    public void UnparseableJsonIsRejected()
    {
        var result = ResponseValidator.Validate(
            Encoding.UTF8.GetBytes("this is not json"), "corr", ExpectedInputs);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Failures, f => f.Code == ProtocolViolationCode.UnparseableJson);
    }

    [Fact]
    public void TruncatedJsonIsRejected()
    {
        var result = ResponseValidator.Validate(
            Encoding.UTF8.GetBytes("{\"protocolVersion\": \"tpna-recognition-v1\",\"correlationId\": \"corr\""),
            "corr", ExpectedInputs);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Failures, f => f.Code == ProtocolViolationCode.TruncatedJson);
    }

    [Fact]
    public void VersionMismatchIsRejected()
    {
        var response = BuildResponse("corr", ExpectedInputs,
            Enumerable.Repeat(10.0, 360).ToArray(), Enumerable.Repeat(5.0, 360).ToArray())
            with { ProtocolVersion = "tpna-recognition-v0" };

        var result = ResponseValidator.Validate(Encode(response), "corr", ExpectedInputs);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Failures, f => f.Code == ProtocolViolationCode.VersionMismatch);
    }

    [Fact]
    public void RequestIdMismatchIsRejected()
    {
        var response = BuildResponse("corr-1", ExpectedInputs,
            Enumerable.Repeat(10.0, 360).ToArray(), Enumerable.Repeat(5.0, 360).ToArray());

        var result = ResponseValidator.Validate(Encode(response), "corr-2", ExpectedInputs);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Failures, f => f.Code == ProtocolViolationCode.RequestIdMismatch);
    }

    [Fact]
    public void MissingInputIdIsRejected()
    {
        var response = BuildResponse("corr", new[] { "SQ/P3#1" },
            Enumerable.Repeat(10.0, 360).ToArray(), Enumerable.Repeat(5.0, 360).ToArray());

        var result = ResponseValidator.Validate(Encode(response), "corr", ExpectedInputs);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Failures, f => f.Code == ProtocolViolationCode.MissingInputIds);
    }

    [Fact]
    public void UnexpectedInputIdIsRejected()
    {
        var response = BuildResponse("corr", new[] { "SQ/P3#1", "SQ/P3#3" },
            Enumerable.Repeat(10.0, 360).ToArray(), Enumerable.Repeat(5.0, 360).ToArray());

        var result = ResponseValidator.Validate(Encode(response), "corr", ExpectedInputs);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Failures, f => f.Code == ProtocolViolationCode.UnexpectedInputIds);
    }

    [Fact]
    public void DuplicateInputIdIsRejected()
    {
        var outer = Enumerable.Repeat(10.0, 360).ToArray();
        var inner = Enumerable.Repeat(5.0, 360).ToArray();
        var response = BuildResponse("corr", new[] { "SQ/P3#1", "SQ/P3#1" }, outer, inner);

        var result = ResponseValidator.Validate(Encode(response), "corr", ExpectedInputs);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Failures, f => f.Code == ProtocolViolationCode.DuplicateInputIds);
    }

    [Fact]
    public void UnparseableStatusIsRejected()
    {
        var response = BuildResponse("corr", ExpectedInputs,
            Enumerable.Repeat(10.0, 360).ToArray(), Enumerable.Repeat(5.0, 360).ToArray());
        response.Results[0] = response.Results[0] with { Status = "MAYBE" };

        var result = ResponseValidator.Validate(Encode(response), "corr", ExpectedInputs);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Failures, f => f.Code == ProtocolViolationCode.UnparseableStatus);
    }

    [Fact]
    public void MismatchedWidthArrayLengthsAreRejected()
    {
        var response = BuildResponse("corr", ExpectedInputs,
            Enumerable.Repeat(10.0, 360).ToArray(), Enumerable.Repeat(5.0, 359).ToArray());

        var result = ResponseValidator.Validate(Encode(response), "corr", ExpectedInputs);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Failures, f => f.Code == ProtocolViolationCode.InvalidSectionPayload);
    }

    [Fact]
    public void NonFiniteWidthIsRejected()
    {
        var outer = Enumerable.Repeat(10.0, 360).ToArray();
        outer[0] = double.NaN;
        var response = BuildResponse("corr", ExpectedInputs, outer, Enumerable.Repeat(5.0, 360).ToArray());

        var result = ResponseValidator.Validate(Encode(response), "corr", ExpectedInputs);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Failures, f => f.Code == ProtocolViolationCode.InvalidSectionPayload);
    }

    [Fact]
    public void NonPositiveWidthIsRejected()
    {
        var inner = Enumerable.Repeat(5.0, 360).ToArray();
        inner[0] = 0.0;
        var response = BuildResponse("corr", ExpectedInputs,
            Enumerable.Repeat(10.0, 360).ToArray(), inner);

        var result = ResponseValidator.Validate(Encode(response), "corr", ExpectedInputs);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Failures, f => f.Code == ProtocolViolationCode.InvalidSectionPayload);
    }

    [Fact]
    public void InvalidCutFaceRegionIsRejected()
    {
        var response = BuildResponse("corr", ExpectedInputs,
            Enumerable.Repeat(10.0, 360).ToArray(), Enumerable.Repeat(5.0, 360).ToArray());
        response.Results[0] = response.Results[0] with
        {
            EndA = new EndWireDto("COMPLEX", null,
                new[] { new CutFaceRegionWireDto(120.0, 100.0) }, ""),
        };

        var result = ResponseValidator.Validate(Encode(response), "corr", ExpectedInputs);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Failures, f => f.Code == ProtocolViolationCode.InvalidEndPayload);
    }

    [Fact]
    public void ValidResponsePassesValidation()
    {
        var response = BuildResponse("corr", ExpectedInputs,
            Enumerable.Repeat(10.0, 360).ToArray(), Enumerable.Repeat(5.0, 360).ToArray());

        var result = ResponseValidator.Validate(Encode(response), "corr", ExpectedInputs);
        Assert.True(result.IsSuccess);
        Assert.Empty(result.Failures);
    }

    [Fact]
    public void CanonicalIdentityStringOnWireIsRejected()
    {
        var response = BuildResponse("corr", ExpectedInputs,
            Enumerable.Repeat(10.0, 360).ToArray(), Enumerable.Repeat(5.0, 360).ToArray());
        response.Results[0] = response.Results[0] with
        {
            Evidence = new[] { RecognitionProtocol.CanonicalFormPrefix + "ow:60,iw:40" },
        };

        var result = ResponseValidator.Validate(Encode(response), "corr", ExpectedInputs);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Failures, f => f.Code == ProtocolViolationCode.IdentityOnWire);
    }

    [Fact]
    public void EmptyWidthArraysAreRejected()
    {
        var response = BuildResponse("corr", ExpectedInputs,
            Array.Empty<double>(), Array.Empty<double>());

        var result = ResponseValidator.Validate(Encode(response), "corr", ExpectedInputs);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Failures, f => f.Code == ProtocolViolationCode.InvalidSectionPayload);
    }

    [Fact]
    public void WrongSampleCountIsRejected()
    {
        // 720 == 720: length equality alone would pass — the sample-count contract must catch it.
        var response = BuildResponse("corr", ExpectedInputs,
            Enumerable.Repeat(10.0, 720).ToArray(), Enumerable.Repeat(5.0, 720).ToArray());

        var result = ResponseValidator.Validate(Encode(response), "corr", ExpectedInputs);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Failures, f => f.Code == ProtocolViolationCode.InvalidSectionPayload);
        Assert.Contains(result.Failures, f => f.Message.Contains("360"));
    }

    [Fact]
    public void NonFiniteDimensionIsRejected()
    {
        var response = BuildResponse("corr", ExpectedInputs,
            Enumerable.Repeat(10.0, 360).ToArray(), Enumerable.Repeat(5.0, 360).ToArray());
        response.Results[0] = response.Results[0] with
        {
            Section = response.Results[0].Section! with { D1Mm = double.NaN },
        };

        var result = ResponseValidator.Validate(Encode(response), "corr", ExpectedInputs);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Failures, f => f.Code == ProtocolViolationCode.InvalidSectionPayload);
    }

    [Fact]
    public void NonPositiveDimensionIsRejected()
    {
        var response = BuildResponse("corr", ExpectedInputs,
            Enumerable.Repeat(10.0, 360).ToArray(), Enumerable.Repeat(5.0, 360).ToArray());
        response.Results[0] = response.Results[0] with
        {
            Section = response.Results[0].Section! with { D2Mm = 0.0 },
        };

        var result = ResponseValidator.Validate(Encode(response), "corr", ExpectedInputs);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Failures, f => f.Code == ProtocolViolationCode.InvalidSectionPayload);
    }

    [Fact]
    public void NonPositiveWallIsRejected()
    {
        var response = BuildResponse("corr", ExpectedInputs,
            Enumerable.Repeat(10.0, 360).ToArray(), Enumerable.Repeat(5.0, 360).ToArray());
        response.Results[0] = response.Results[0] with
        {
            Section = response.Results[0].Section! with { Wall1Mm = -1.0 },
        };

        var result = ResponseValidator.Validate(Encode(response), "corr", ExpectedInputs);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Failures, f => f.Code == ProtocolViolationCode.InvalidSectionPayload);
    }

    [Fact]
    public void UnsupportedSectionFamilyIsRejected()
    {
        var response = BuildResponse("corr", ExpectedInputs,
            Enumerable.Repeat(10.0, 360).ToArray(), Enumerable.Repeat(5.0, 360).ToArray());
        response.Results[0] = response.Results[0] with
        {
            Section = response.Results[0].Section! with { Family = "HEXAGON" },
        };

        var result = ResponseValidator.Validate(Encode(response), "corr", ExpectedInputs);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Failures, f => f.Code == ProtocolViolationCode.UnsupportedSectionFamily);
    }

    [Fact]
    public void SupportedRoundFamilyPassesValidation()
    {
        var response = BuildResponse("corr", ExpectedInputs,
            Enumerable.Repeat(10.0, 360).ToArray(), Enumerable.Repeat(5.0, 360).ToArray());
        response.Results[0] = response.Results[0] with
        {
            Section = response.Results[0].Section! with { Family = "ROUND" },
        };

        var result = ResponseValidator.Validate(Encode(response), "corr", ExpectedInputs);
        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void UnknownEndKindIsRejected()
    {
        var response = BuildResponse("corr", ExpectedInputs,
            Enumerable.Repeat(10.0, 360).ToArray(), Enumerable.Repeat(5.0, 360).ToArray());
        response.Results[0] = response.Results[0] with
        {
            EndA = new EndWireDto("DIAGONAL", null, Array.Empty<CutFaceRegionWireDto>(), ""),
        };

        var result = ResponseValidator.Validate(Encode(response), "corr", ExpectedInputs);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Failures, f => f.Code == ProtocolViolationCode.UnsupportedEndKind);
    }

    [Fact]
    public void MiterWithoutAngleIsRejected()
    {
        var response = BuildResponse("corr", ExpectedInputs,
            Enumerable.Repeat(10.0, 360).ToArray(), Enumerable.Repeat(5.0, 360).ToArray());
        response.Results[0] = response.Results[0] with
        {
            EndA = new EndWireDto("MITER", null, Array.Empty<CutFaceRegionWireDto>(), ""),
        };

        var result = ResponseValidator.Validate(Encode(response), "corr", ExpectedInputs);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Failures, f => f.Code == ProtocolViolationCode.InvalidEndPayload);
    }

    [Fact]
    public void MiterAngleOutsideContractIsRejected()
    {
        var response = BuildResponse("corr", ExpectedInputs,
            Enumerable.Repeat(10.0, 360).ToArray(), Enumerable.Repeat(5.0, 360).ToArray());
        response.Results[0] = response.Results[0] with
        {
            EndA = new EndWireDto("MITER", 95.0, Array.Empty<CutFaceRegionWireDto>(), ""),
        };

        var result = ResponseValidator.Validate(Encode(response), "corr", ExpectedInputs);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Failures, f => f.Code == ProtocolViolationCode.InvalidEndPayload);
    }

    [Fact]
    public void ComplexEndWithSingleRegionIsRejected()
    {
        var response = BuildResponse("corr", ExpectedInputs,
            Enumerable.Repeat(10.0, 360).ToArray(), Enumerable.Repeat(5.0, 360).ToArray());
        response.Results[0] = response.Results[0] with
        {
            EndA = new EndWireDto("COMPLEX", null,
                new[] { new CutFaceRegionWireDto(20.0, 100.0) }, ""),
        };

        var result = ResponseValidator.Validate(Encode(response), "corr", ExpectedInputs);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Failures, f => f.Code == ProtocolViolationCode.InvalidEndPayload);
    }

    [Fact]
    public void ComplexEndWithNullRegionsArrayIsRejected()
    {
        var response = BuildResponse("corr", ExpectedInputs,
            Enumerable.Repeat(10.0, 360).ToArray(), Enumerable.Repeat(5.0, 360).ToArray());
        response.Results[0] = response.Results[0] with
        {
            EndA = new EndWireDto("COMPLEX", null, null!, ""),
        };

        var result = ResponseValidator.Validate(Encode(response), "corr", ExpectedInputs);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Failures, f => f.Code == ProtocolViolationCode.InvalidEndPayload);
    }

    [Fact]
    public void NullRegionElementIsRejected()
    {
        var response = BuildResponse("corr", ExpectedInputs,
            Enumerable.Repeat(10.0, 360).ToArray(), Enumerable.Repeat(5.0, 360).ToArray());
        response.Results[0] = response.Results[0] with
        {
            EndA = new EndWireDto("COMPLEX", null,
                new CutFaceRegionWireDto?[] { null, new CutFaceRegionWireDto(30.0, 50.0) }!, ""),
        };

        var result = ResponseValidator.Validate(Encode(response), "corr", ExpectedInputs);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Failures, f => f.Code == ProtocolViolationCode.InvalidEndPayload);
    }

    [Fact]
    public void NonObservedResultCarryingSectionIsRejected()
    {
        var response = BuildResponse("corr", ExpectedInputs,
            Enumerable.Repeat(10.0, 360).ToArray(), Enumerable.Repeat(5.0, 360).ToArray());
        response.Results[0] = response.Results[0] with { Status = "LoadFailed" };

        var result = ResponseValidator.Validate(Encode(response), "corr", ExpectedInputs);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Failures, f => f.Code == ProtocolViolationCode.IncoherentStatusPayload);
    }

    [Fact]
    public void NonObservedResultCarryingLengthIsRejected()
    {
        var response = BuildResponse("corr", ExpectedInputs,
            Enumerable.Repeat(10.0, 360).ToArray(), Enumerable.Repeat(5.0, 360).ToArray());
        response.Results[0] = response.Results[0] with
        {
            Status = "NotSingleSolid",
            Section = null,
            EndA = null,
            EndB = null,
            ContourSampleValid = false,
            LengthMm = 800.0,   // the only remaining measurement payload
        };

        var result = ResponseValidator.Validate(Encode(response), "corr", ExpectedInputs);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Failures, f => f.Code == ProtocolViolationCode.IncoherentStatusPayload);
    }

    [Fact]
    public void InvalidLengthIsRejected()
    {
        var response = BuildResponse("corr", ExpectedInputs,
            Enumerable.Repeat(10.0, 360).ToArray(), Enumerable.Repeat(5.0, 360).ToArray());
        response.Results[0] = response.Results[0] with { LengthMm = -5.0 };

        var result = ResponseValidator.Validate(Encode(response), "corr", ExpectedInputs);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Failures, f => f.Code == ProtocolViolationCode.InvalidLengthPayload);
    }

    [Fact]
    public void ResponseGraphContainsNoDomainTypes()
    {
        var dtoTypes = new[]
        {
            typeof(RecognitionRequest),
            typeof(PartRequestInput),
            typeof(RecognitionResponse),
            typeof(PartRecognitionResult),
            typeof(SectionWireDto),
            typeof(EndWireDto),
            typeof(CutFaceRegionWireDto),
            typeof(ProtocolViolation),
            typeof(ProtocolValidationResult),
        };

        var domainAssemblies = new HashSet<string>
        {
            "TPNA_V2.Domain",
            "TPNA_V2.Geometry",
            "TPNA_V2.Recognition.Worker",
        };

        foreach (var type in dtoTypes)
        {
            foreach (PropertyInfo prop in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                foreach (var visited in WalkGraph(prop.PropertyType, new HashSet<Type>()))
                {
                    Assert.False(
                        domainAssemblies.Contains(visited.Assembly.GetName().Name),
                        $"DTO graph leaks a Domain/Geometry type: {visited.FullName} (via {type.Name}.{prop.Name}).");
                }
            }
        }
    }

    /// <summary>
    /// Recursively walk a property's type graph, following nested records and the element types
    /// of arrays/lists. Stops when a type has already been visited.
    /// </summary>
    private static IEnumerable<Type> WalkGraph(Type type, HashSet<Type> visited)
    {
        if (!visited.Add(type))
            yield break;

        yield return type;

        if (type.IsArray)
        {
            foreach (var t in WalkGraph(type.GetElementType()!, visited))
                yield return t;
        }
        else if (type.IsGenericType &&
                 (type.GetGenericTypeDefinition() == typeof(List<>) ||
                  type.GetGenericTypeDefinition() == typeof(ImmutableArray<>)))
        {
            foreach (var t in WalkGraph(type.GetGenericArguments()[0], visited))
                yield return t;
        }
    }
}
