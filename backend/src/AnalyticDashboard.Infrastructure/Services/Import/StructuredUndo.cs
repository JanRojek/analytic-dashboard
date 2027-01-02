using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal static class StructuredUndo
{
    internal static StructuredEdit Build(ImportDiagnosticIndex index, StructuredCorrection request, string digest)
    {
        if (index.Plan is XlsxImportPlan workbook && request.UndoColumn is { } column)
        {
            var cell = workbook.ManualCorrections.SingleOrDefault(c => c.Row == request.Row && c.Column == column)
                ?? throw new ArgumentException("No correction exists at this cell.");
            var remaining = workbook.ManualCorrections.Where(c => c != cell).ToArray();
            var before = index.Find(request.Row, column)?.Cells?.SingleOrDefault()
                ?? new DiagnosticCell(column, cell.Replacement is null ? "null"
                    : cell.Replacement.Length == 0 ? "emptyText" : "value", cell.Replacement,
                    SourceKind: "missing", IsCorrection: true);
            return new StructuredEdit(workbook.WithManualCorrections(remaining, digest),
                request.Row, [before], [], digest) { UndoneCell = cell };
        }

        if (index.Plan is not DelimitedTextImportPlan plan)
            throw new ArgumentException("Select the corrected worksheet cell.");

        var correction = plan.ManualCorrections.SingleOrDefault(c => c.RecordNumber == request.Row)
            ?? throw new ArgumentException("No correction exists at this record.");
        var others = plan.ManualCorrections.Where(c => c.RecordNumber != request.Row).ToList();
        var width = plan.Columns.Count;
        var beforeRow = index.Find(request.Row);
        var beforeCells = correction.Skip ? [] : beforeRow is not null
            ? DiagnosticRecordView.Fields(beforeRow, 1, width + 1, plan.FragmentCorrections).ToArray()
            : ReadReplacement(plan, correction);

        if (request.UndoColumn is not { } target)
        {
            if (correction.OriginalCells is not null)
                throw new ArgumentException("Select a single corrected column.");
            return new StructuredEdit(plan.WithManualCorrections(others), request.Row, beforeCells, [], digest)
            {
                UndoneRecord = correction
            };
        }

        var original = correction.OriginalCells?.SingleOrDefault(c => c.Column == target)
            ?? throw new ArgumentException("No independent correction exists at this column.");
        var remainingCells = correction.OriginalCells!.Where(c => c.Column != target).ToArray();
        var start = beforeCells.Take(target - 1).Sum(c => c.LexicalLength!.Value + 1);
        var end = start + beforeCells[target - 1].LexicalLength!.Value;
        var restored = correction.Replacement![..start] + original.Lexeme + correction.Replacement[end..];
        var updated = correction with
        {
            Replacement = restored,
            OriginalCells = remainingCells.Length > 0 ? remainingCells : null,
            HasRecordReplacement = remainingCells.Length > 0 && correction.HasRecordReplacement
        };
        if (remainingCells.Length > 0 || correction.HasRecordReplacement)
            others.Add(updated);

        var after = ReadReplacement(plan, updated).Select(c => c.Value).ToArray();
        return new StructuredEdit(plan.WithManualCorrections(others), request.Row, beforeCells, after, digest)
        {
            UndoneRecord = correction
        };
    }

    private static DiagnosticCell[] ReadReplacement(DelimitedTextImportPlan plan, CsvManualCorrection correction)
    {
        var config = plan.Configuration;
        var width = plan.Columns.Count;
        var record = new DiagnosticRecord(correction.RecordNumber, 1, width, width, [], correction.Replacement,
            Delimiter: config.Delimiter, Quote: config.Quote, Escape: config.Escape, Replaced: true);
        return DiagnosticRecordView.ReadFields(record, 1, width + 1, []).ToArray();
    }
}

