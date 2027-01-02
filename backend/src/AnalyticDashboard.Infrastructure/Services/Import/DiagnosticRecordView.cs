using System.Text;

using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal static class DiagnosticRecordView
{
    internal static object? Read(DiagnosticRecord record, int? column, int start, int count,
        IReadOnlyList<CsvFragmentCorrection> corrections)
    {
        var first = column ?? (long)record.FirstColumn + start;
        var end = first + (column.HasValue ? 1 : count);
        var last = record.FirstColumn - 1L + Math.Max(record.Width, record.ActualFields ?? 0);
        if (column.HasValue && (first < record.FirstColumn || first > last || !record.ReliableFields))
            return null;

        var cells = new List<DiagnosticCell>();
        if (record.ReliableFields && first <= last)
        {
            if (record.Sheet is null)
            {
                cells.AddRange(Fields(record, first, end, corrections));
            }
            else
            {
                var present = record.Cells!.ToDictionary(c => c.Column);
                for (var c = (int)first; c < end && c <= last; c++)
                    cells.Add(present.GetValueOrDefault(c) ?? new DiagnosticCell(c, "missing", null));
            }
        }
        if (column.HasValue)
            return cells.SingleOrDefault();

        return new
        {
            record.Row, record.RowAfterApprovedSkips, record.Sheet, record.WorkingOffset, record.OriginalOffset,
            record.ErrorOffset, record.OriginalErrorOffset, record.Raw,
            record.Width, record.ActualFields,
            RawFieldCount = record.RawFieldCount ?? record.ActualFields,
            record.FirstColumn, record.ReliableFields, record.RawTruncated, record.Issues,
            Cells = cells, HasMoreCells = record.ReliableFields && end <= last
        };
    }

    internal static IEnumerable<DiagnosticCell> Fields(
        DiagnosticRecord record,
        long first,
        long end,
        IReadOnlyList<CsvFragmentCorrection> corrections)
    {
        var effective = ReadFields(record, first, end, corrections);

        if (record.Prepared is null)
        {
            return effective;
        }

        var beforeRepair = record with
        {
            Prepared = null,
            ActualFields = record.RawFieldCount ?? record.ActualFields,
            Replaced = false
        };

        return effective.Zip(
            ReadFields(beforeRepair, first, end, corrections),
            (cell, previous) => cell with
            {
                BeforeRepairKind = previous.Kind,
                BeforeRepairValue = previous.Value,

                IsCorrection = cell.IsCorrection
                               || cell.Kind != previous.Kind
                               || cell.Value != previous.Value
            }
        );
    }

    internal static IEnumerable<DiagnosticCell> ReadFields(DiagnosticRecord record, long first, long end,
        IReadOnlyList<CsvFragmentCorrection> corrections)
    {
        var raw = record.Prepared ?? record.Raw!;
        var pos = 0;
        var width = Math.Max(record.ActualFields!.Value, record.Width);
        for (var col = 1; col <= width && col < end; col++)
        {
            if (col > record.ActualFields)
            {
                if (col >= first)
                    yield return new DiagnosticCell(col, "missing", null);
                continue;
            }
            var quoted = pos < raw.Length && raw[pos] == record.Quote;
            var begin = pos;
            if (quoted)
            {
                pos++;
                while (pos < raw.Length)
                {
                    if (raw[pos] == record.Escape && pos + 1 < raw.Length
                        && (raw[pos + 1] == record.Quote || raw[pos + 1] == record.Escape))
                    {
                        pos += 2;
                        continue;
                    }
                    if (raw[pos++] == record.Quote)
                        break;
                }
            }
            else
            {
                while (pos < raw.Length && raw[pos] != record.Delimiter)
                    pos++;
            }
            if (col >= first)
            {
                string? value = raw[begin..pos];
                if (quoted)
                {
                    value = value[1..^1];
                    if (record.Escape is { } escape && value.Contains(escape))
                    {
                        var builder = new StringBuilder(value.Length);
                        for (var j = 0; j < value.Length; j++)
                        {
                            if (value[j] == escape && j + 1 < value.Length
                                && (value[j + 1] == record.Quote || value[j + 1] == escape))
                                j++;
                            builder.Append(value[j]);
                        }
                        value = builder.ToString();
                    }
                }
                else if (value.Length == 0)
                    value = null;
                var length = pos - begin;
                var working = !record.Replaced && begin <= record.Raw!.Length && pos <= record.Raw.Length
                    ? record.WorkingOffset + begin : null;
                long? original = working.HasValue ? CsvRepairProcessor.OriginalOffset(corrections, working, length) : null;
                yield return new DiagnosticCell(col, value is null ? "null" : value.Length == 0 ? "emptyText" : "value",
                    value, WorkingOffset: working, OriginalOffset: original, LexicalLength: length,
                    IsExtra: col > record.Width, IsCorrection: record.Replaced);
            }
            pos++;
        }
    }
}

