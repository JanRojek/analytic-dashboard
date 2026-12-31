using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Infrastructure.Data.Serialization;

public static class ImportJsonSerializer
{
    private static readonly JsonSerializerOptions Options = CreateOptions();

    public static string SerializeConfiguration(IImportConfiguration configuration)
    {
        return JsonSerializer.Serialize(configuration, Options);
    }

    public static IImportConfiguration DeserializeConfiguration(string json)
    {
        return JsonSerializer.Deserialize<IImportConfiguration>(json, Options)
            ?? throw new JsonException("Import configuration cannot be null.");
    }

    internal static void WritePlan(Stream target, IImportPlan plan) => JsonSerializer.Serialize(target, plan, Options);

    public static string SerializePlan(IImportPlan plan)
    {
        return JsonSerializer.Serialize(plan, Options);
    }

    public static IImportPlan DeserializePlan(string json)
    {
        return JsonSerializer.Deserialize<IImportPlan>(json, Options)
            ?? throw new JsonException("Import plan cannot be null.");
    }

    private static JsonSerializerOptions CreateOptions()
    {
        var resolver = new DefaultJsonTypeInfoResolver();

        resolver.Modifiers.Add(typeInfo =>
        {
            if (typeInfo.Type == typeof(IImportConfiguration))
            {
                typeInfo.PolymorphismOptions = new JsonPolymorphismOptions
                {
                    DerivedTypes =
                    {
                        new JsonDerivedType(
                            typeof(DelimitedTextImportConfiguration),
                            "delimited-text"
                        ),
                        new JsonDerivedType(
                            typeof(XlsxImportConfiguration),
                            "xlsx"
                        )
                    }
                };
            }
            else if (typeInfo.Type == typeof(IImportPlan))
            {
                typeInfo.PolymorphismOptions = new JsonPolymorphismOptions
                {
                    DerivedTypes =
                    {
                        new JsonDerivedType(
                            typeof(DelimitedTextImportPlan),
                            "delimited-text"
                        ),
                        new JsonDerivedType(
                            typeof(XlsxImportPlan),
                            "xlsx"
                        )
                    }
                };
            }
            else if (typeInfo.Type == typeof(DelimitedTextImportPlan))
            {
                var preparation = typeInfo.Properties.Single(property =>
                    property.Name == nameof(DelimitedTextImportPlan.PreservesLeadingFeff));
                var member = (PropertyInfo)preparation.AttributeProvider!;
                preparation.Get = plan => ((DelimitedTextImportPlan)plan).PreservesLeadingFeff;
                preparation.Set = member.SetValue;
                preparation.ShouldSerialize = (_, value) => (bool)value!;
            }
        });

        return new JsonSerializerOptions
        {
            TypeInfoResolver = resolver,
            AllowOutOfOrderMetadataProperties = true
        };
    }
}
