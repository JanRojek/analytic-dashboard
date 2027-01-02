using System.Text;

using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal static class StructuredCorrectionBuilder
{
    internal static StructuredEdit Build(ImportDiagnosticIndex index, StructuredCorrection request)
    {
        var operations = (request.Cell is not null ? 1 : 0) + (request.Fields is not null ? 1 : 0)
            + (request.Skip ? 1 : 0) + (request.Undo ? 1 : 0);
        if (request.Row <= 0 || operations != 1 || request.DiscardExtraFields && request.Fields is null
            || request.UndoColumn.HasValue && !request.Undo || request.UndoColumn is <= 0
            || index.SourceSha256 is not { } digest)
        {
            throw new ArgumentException("Provide one operation on a verified record.");
        }

        if (request.Undo)
            return StructuredUndo.Build(index, request, digest);

        var row = index.Find(request.Row, request.Cell?.Column);
        if (row is null || !row.ReliableFields || row.RawTruncated)
        {
            throw new ArgumentException("The selected record has no reliable, indexed address.");
        }

        if (request.Cell is { } cell && !row.Issues.Any(i =>
                i.Column == cell.Column && i.Code.StartsWith("value.", StringComparison.Ordinal)))
        {
            throw new ArgumentException("Only a cell with a blocking value issue can be edited directly.");
        }

        return index.Plan switch
        {
            XlsxImportPlan xlsx when request.Cell is { } target => CorrectXlsx(xlsx, digest, row, target),
            DelimitedTextImportPlan csv => CorrectDelimited(csv, digest, row, request),
            _ => throw new ArgumentException("XLSX supports cell corrections only.")
        };
    }

    private static StructuredEdit CorrectXlsx(XlsxImportPlan plan, string digest, DiagnosticRecord row, StructuredCell cell)
    {
        var previous = row.Cells!.Single(c => c.Column == cell.Column);
        var replacement = new XlsxManualCorrection(checked((int)row.Row), cell.Column, cell.Value);
        var corrections = plan.ManualCorrections.Where(c => c.Row != row.Row || c.Column != cell.Column);
        return new StructuredEdit(plan.WithManualCorrections([.. corrections, replacement], digest),
            row.Row, [previous], [cell.Value], digest);
    }

    private static StructuredEdit CorrectDelimited(DelimitedTextImportPlan plan, string digest,
        DiagnosticRecord row, StructuredCorrection request)
    {
        var width = plan.Columns.Count;
        if (plan.Configuration.HasHeader && row.Row == 1 || row.Raw is null)
        {
            throw new ArgumentException("The header cannot be corrected as data.");
        }

        var structural = row.Issues.Any(i => i.Code.StartsWith("structure.", StringComparison.Ordinal));

        if (request.Fields is not null && !structural)
        {
            throw new ArgumentException("Whole-record corrections require a structural issue.");
        }

        var before = DiagnosticRecordView.Fields(row, 1, width + 1, plan.FragmentCorrections).ToArray();
        var existing = plan.ManualCorrections.SingleOrDefault(c => c.RecordNumber == row.Row);
        var corrections = plan.ManualCorrections.Where(c => c.RecordNumber != row.Row);
        if (request.Skip)
        {
            if (!structural || existing is not null)
                throw new ArgumentException("Only a structurally damaged data record can be skipped.");
            var skip = new CsvManualCorrection(row.Row, true, null)
            {
                OriginalRecordSha256 = CsvRepairProcessor.RecordDigest(row.Raw)
            };
            return new StructuredEdit(plan.WithManualCorrections([.. corrections, skip], digest),
                row.Row, before, [], digest);
        }

        var extra = row.ActualFields > width;
        if (extra != request.DiscardExtraFields || request.Cell is not null && structural)
        {
            throw new ArgumentException("Repair the record first and explicitly approve removal of extra fields.");
        }

        var values = request.Fields ?? before.Select(c => c.Value).ToArray();
        if (values.Length != width)
        {
            throw new ArgumentException("Supply exactly one value for each column.");
        }

        if (request.Cell is { } cell)
        {
            if (before[cell.Column - 1].Value == cell.Value)
            {
                throw new ArgumentException("The selected cell has not changed.");
            }

            values[cell.Column - 1] = cell.Value;
        }

        var source = row.Prepared ?? row.Raw;
        var originals = existing?.OriginalCells?.ToList() ?? [];
        var result = new StringBuilder();
        var pos = 0;
        for (var i = 0; i < width; i++)
        {
            if (i != 0)
                result.Append(plan.Configuration.Delimiter!.Value);

            var previous = before[i];
            var length = previous.LexicalLength ?? 0;
            // Retain original lexical spelling, including quoting, for every unchanged field.
            if (previous.Kind != "missing" && previous.Value == values[i])
            {
                result.Append(source, pos, length);
            }
            else
            {
                if (!structural && !row.Issues.Any(issue => issue.Column == i + 1))
                    throw new ArgumentException("A cell without an issue cannot be changed.");
                if (request.Cell is not null && !originals.Any(c => c.Column == i + 1))
                    originals.Add(new CsvCellOriginal(i + 1, source.Substring(pos, length)));
                WriteField(result, values[i], plan.Configuration);
            }
            pos += length + 1;
            if (result.Length > DelimitedTextImportPlan.MaxReplacementChars)
                throw new ArgumentException("The serialized record exceeds the correction limit.");
        }

        var correction = new CsvManualCorrection(row.Row, false, result.ToString())
        {
            OriginalRecordSha256 = CsvRepairProcessor.RecordDigest(row.Raw),
            OriginalCells = request.Cell is null ? null : originals,
            HasRecordReplacement = request.Cell is not null && existing is not null
                && (existing.OriginalCells is null || existing.HasRecordReplacement)
        };
        return new StructuredEdit(plan.WithManualCorrections([.. corrections, correction], digest),
            row.Row, before, values, digest);
    }

    private static void WriteField(StringBuilder result, string? value, DelimitedTextImportConfiguration config)
    {
        if (value is null)
            return;
        if (value.Length > DelimitedTextImportPlan.MaxReplacementChars || XlsxTextValue.HasInvalidText(value))
            throw new ArgumentException("Invalid field text.");

        var quote = config.Quote;
        var escape = config.Escape;
        var needsQuotes = value.Length == 0 || value.Contains('\r') || value.Contains('\n')
            || config.Delimiter is { } separator && value.Contains(separator)
            || quote is { } q && value.Contains(q);
        if (!needsQuotes)
        {
            result.Append(value);
            return;
        }

        if (quote is null || escape is null && value.Contains(quote.Value))
            throw new ArgumentException("The selected dialect cannot represent this value.");

        result.Append(quote.Value);
        foreach (var ch in value)
        {
            if (ch == quote || ch == escape)
                result.Append(escape!.Value);
            result.Append(ch);
        }
        result.Append(quote.Value);
    }
}

