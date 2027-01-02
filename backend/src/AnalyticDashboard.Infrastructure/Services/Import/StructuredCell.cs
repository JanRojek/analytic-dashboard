using System.Text.Json.Serialization;

namespace AnalyticDashboard.Infrastructure.Services.Import;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record StructuredCell(int Column, [property: JsonRequired] string? Value);

