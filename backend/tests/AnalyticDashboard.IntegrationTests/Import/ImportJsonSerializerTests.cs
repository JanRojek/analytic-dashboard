using System.Text.Json;

using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Data.Serialization;

namespace AnalyticDashboard.IntegrationTests.Import;

public sealed class ImportJsonSerializerTests
{
    [Fact]
    public void Configuration_ShouldRoundTripThroughInterface()
    {
        var configuration = CreateConfiguration();

        var json = ImportJsonSerializer.SerializeConfiguration(configuration);

        using var document = JsonDocument.Parse(json);

        Assert.Equal(
            "delimited-text",
            document.RootElement.GetProperty("$type").GetString()
        );

        var restored = Assert.IsType<DelimitedTextImportConfiguration>(
            ImportJsonSerializer.DeserializeConfiguration(json)
        );

        Assert.Equal(configuration, restored);
    }

    [Fact]
    public void Plan_ShouldRoundTripThroughInterface()
    {
        var plan = new DelimitedTextImportPlan(
            CreateConfiguration(),
            [
                new("Id", "BIGINT"),
                new("Name", "VARCHAR")
            ],
            validatedRowCount: 100,
            validatedContentSha256: new string('A', 64)
        );

        var json = ImportJsonSerializer.SerializePlan(plan);

        using var document = JsonDocument.Parse(json);

        Assert.Equal(
            "delimited-text",
            document.RootElement.GetProperty("$type").GetString()
        );

        var restored = Assert.IsType<DelimitedTextImportPlan>(
            ImportJsonSerializer.DeserializePlan(json)
        );

        Assert.Equal(plan.Configuration, restored.Configuration);
        Assert.Equal(plan.Columns.ToArray(), restored.Columns.ToArray());
        Assert.Equal(plan.ValidatedRowCount, restored.ValidatedRowCount);
        Assert.False(restored.PreservesLeadingFeff);
        Assert.Equal(
            plan.ValidatedContentSha256,
            restored.ValidatedContentSha256
        );

        var current = plan.WithValidation(100, validatedContentSha256: plan.ValidatedContentSha256);
        var stored = ImportJsonSerializer.DeserializePlan(ImportJsonSerializer.SerializePlan(current));
        Assert.True(Assert.IsType<DelimitedTextImportPlan>(stored).PreservesLeadingFeff);
        Assert.DoesNotContain(nameof(DelimitedTextImportPlan.PreservesLeadingFeff), JsonSerializer.Serialize(current));
    }

    [Fact]
    public void Configuration_ShouldAcceptDiscriminatorAfterRegularProperties()
    {
        var configuration = CreateConfiguration();

        var json = JsonSerializer.Serialize(configuration);

        json = json.Insert(
            json.Length - 1,
            ",\"$type\":\"delimited-text\""
        );

        var restored = Assert.IsType<DelimitedTextImportConfiguration>(
            ImportJsonSerializer.DeserializeConfiguration(json)
        );

        Assert.Equal(configuration, restored);
    }

    [Fact]
    public void Plan_ShouldAcceptDiscriminatorAfterRegularProperties()
    {
        var plan = new DelimitedTextImportPlan(
            CreateConfiguration(),
            [new("Id", "VARCHAR")]
        );

        var json = JsonSerializer.Serialize(plan);

        json = json.Insert(
            json.Length - 1,
            ",\"$type\":\"delimited-text\""
        );

        var restored = Assert.IsType<DelimitedTextImportPlan>(
            ImportJsonSerializer.DeserializePlan(json)
        );

        Assert.Equal(plan.Configuration, restored.Configuration);
        Assert.Equal(plan.Columns.ToArray(), restored.Columns.ToArray());
        Assert.Null(restored.ValidatedRowCount);
    }

    [Fact]
    public void Deserialization_ShouldRejectUnknownDiscriminators()
    {
        const string json = """
            {
                "$type": "unknown"
            }
            """;

        Assert.Throws<JsonException>(
            () => ImportJsonSerializer.DeserializeConfiguration(json)
        );

        Assert.Throws<JsonException>(
            () => ImportJsonSerializer.DeserializePlan(json)
        );
    }

    [Fact]
    public void Serializer_ShouldRoundTripXlsxPlan()
    {
        var configuration = new XlsxImportConfiguration(
            "Sales",
            new XlsxCellRange(4, 6, 2, 3),
            true
        );

        var plan = new XlsxImportPlan(
            configuration,
            [new("Id", "BIGINT"),
                new("Name", "VARCHAR")],
            2,
            new string('A', 64)
        );

        var restored = Assert.IsType<XlsxImportPlan>(
            ImportJsonSerializer.DeserializePlan(
                ImportJsonSerializer.SerializePlan(plan)
            )
        );

        Assert.Equal(plan.Configuration, restored.Configuration);
        Assert.Equal(plan.Columns.ToArray(), restored.Columns.ToArray());
        Assert.Equal(plan.ValidatedRowCount, restored.ValidatedRowCount);
        Assert.Equal(plan.ValidatedSourceSha256, restored.ValidatedSourceSha256);

        Assert.Equal(
            configuration,
            Assert.IsType<XlsxImportConfiguration>(
                ImportJsonSerializer.DeserializeConfiguration(
                    ImportJsonSerializer.SerializeConfiguration(configuration)
                )
            )
        );
    }

    [Fact]
    public void Serializer_ShouldPreserveXlsxCorrectionsAndAcceptPlansWithoutThem()
    {
        var plan = new XlsxImportPlan(
            new XlsxImportConfiguration("Sales", new XlsxCellRange(4, 6, 2, 3), true),
            [new("Id", "BIGINT"), new("Name", "VARCHAR")]
        );

        // Older plans did not contain a manual correction list.
        var oldJson = ImportJsonSerializer.SerializePlan(plan);
        var node = System.Text.Json.Nodes.JsonNode.Parse(oldJson)!.AsObject();
        Assert.True(node.Remove(nameof(XlsxImportPlan.ManualCorrections)));
        var oldPlan = Assert.IsType<XlsxImportPlan>(ImportJsonSerializer.DeserializePlan(node.ToJsonString()));
        Assert.Empty(oldPlan.ManualCorrections);

        var validated = plan.WithManualCorrections([new(5, 2, null), new(6, 3, "")])
            .WithValidation(2, new string('A', 64));
        var restored = Assert.IsType<XlsxImportPlan>(
            ImportJsonSerializer.DeserializePlan(ImportJsonSerializer.SerializePlan(validated)));

        Assert.Equal(validated.ManualCorrections.ToArray(), restored.ManualCorrections.ToArray());
        Assert.Null(restored.ManualCorrections[0].Replacement);
        Assert.Equal("", restored.ManualCorrections[1].Replacement);
        Assert.Equal(validated.ValidatedSourceSha256, restored.ValidatedSourceSha256);
    }

    private static DelimitedTextImportConfiguration CreateConfiguration()
    {
        return new DelimitedTextImportConfiguration(
            ',',
            CsvFileEncoding.Utf8,
            true,
            '"',
            '"',
            false
        );
    }
}
