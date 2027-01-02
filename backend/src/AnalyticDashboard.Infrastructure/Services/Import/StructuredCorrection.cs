using System.Text.Json.Serialization;

namespace AnalyticDashboard.Infrastructure.Services.Import;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record StructuredCorrection(
    long ExpectedRevision,
    string SettingsKey,
    Guid NextAnalysisId,
    long Row,
    StructuredCell? Cell = null,
    string?[]? Fields = null,
    bool DiscardExtraFields = false,
    bool Skip = false,
    bool Undo = false,
    int? UndoColumn = null
);

