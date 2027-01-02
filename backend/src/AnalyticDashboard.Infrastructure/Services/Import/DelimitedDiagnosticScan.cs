using System.Text;

using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Services.DuckDb;
using DuckDB.NET.Data;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal static class DelimitedDiagnosticScan
{
    internal static async Task RunAsync(string path, string workspace, DelimitedTextImportPlan plan,
        ImportJobOptions options, ImportDiagnosticIndex index, CancellationToken ct, ImportAnalysisContext? analysis = null)
    {
        var config = plan.Configuration;
        index.Corrections = plan.FragmentCorrections;
        var width = plan.Columns.Count;
        var corrections = plan.ManualCorrections.ToDictionary(c => c.RecordNumber);
        var batch = new List<Item>();
        var candidates = new List<Item>();
        var batchChars = 0L;
        var selectedRows = 0L;
        var dataPath = Path.Combine(workspace, "diagnostic-batch.csv");
        using var connection = DuckDbImportConnectionFactory.Create(dataPath, options);
        await connection.OpenAsync(ct);
        using var command = connection.CreateCommand();
        using var cancellation = ct.Register(command.Cancel);
        var checkValues = plan.Columns.Any(c => CsvReadSql.RequiresCheck(c.Type));
        var schema = CsvReadSql.Build(plan, "\n", hasHeader: true);
        command.Parameters.Add(new DuckDBParameter("sourcePath", DuckDbPath.ForFile(dataPath)));

        var structure = await CsvStructureInspector.InspectAsync(path, plan, ct, record =>
        {
            ct.ThrowIfCancellationRequested();
            var raw = record.Contents ?? throw DuckDbCsvRecordLimit.CreateException();
            // A repaired row may have left the index. Recover its original field metadata while
            // scanning the same source, without making healthy rows part of the diagnostic index.
            if (analysis?.Undo?.UndoneRecord is { } undone && record.RecordNumber == undone.RecordNumber)
            {
                var previous = new DiagnosticRecord(record.RecordNumber, 1, width, undone.Skip ? record.FieldCount : width,
                    [], raw, undone.Replacement, record.StartOffset, Delimiter: config.Delimiter,
                    Quote: config.Quote, Escape: config.Escape, Replaced: !undone.Skip, RawFieldCount: record.FieldCount);
                analysis.RecoveredBefore = DiagnosticRecordView.Fields(previous, 1, width + 1, plan.FragmentCorrections).ToArray();
            }

            var action = CsvRepairProcessor.GetAction(record, plan, corrections);
            if (action is CsvRepairProcessor.RepairAction.SkipBlank or CsvRepairProcessor.RepairAction.SkipHeader
                or CsvRepairProcessor.RepairAction.SkipManual)
                return;
            var prepared = action switch
            {
                CsvRepairProcessor.RepairAction.Replace => corrections[record.RecordNumber].Replacement!,
                CsvRepairProcessor.RepairAction.Pad => raw + new string(config.Delimiter!.Value, width - (int)record.FieldCount),
                CsvRepairProcessor.RepairAction.Trim => raw[..(raw.Length - (int)(record.FieldCount - width))],
                _ => raw
            };
            var item = new Item(record.RecordNumber, ++selectedRows, record.StartOffset, raw, prepared,
                record.FieldCount,
                action == CsvRepairProcessor.RepairAction.None ? record.FieldCount : width,
                action == CsvRepairProcessor.RepairAction.Replace);
            if (record.Issue is { } problem && action == CsvRepairProcessor.RepairAction.None)
            {
                var count = problem.Kind is CsvStructuralIssueKind.ExtraFields or CsvStructuralIssueKind.MissingFields
                    ? Math.Abs(record.FieldCount - width) : 1;
                int? column = problem.Kind switch
                {
                    CsvStructuralIssueKind.ExtraFields => width + 1,
                    CsvStructuralIssueKind.MissingFields => (int)record.FieldCount + 1,
                    _ => null
                };
                item.Issues.Add(new DiagnosticIssue("structure." + problem.Kind, column, count));
            }
            else if ((!config.HasHeader || record.RecordNumber != 1) && checkValues)
            {
                candidates.Add(item);
            }
            batch.Add(item);
            batchChars += raw.Length + prepared.Length;
            if (batch.Count >= 2048 || batchChars >= 2 * 1024 * 1024)
                Flush();
        }, captureContents: true);
        Flush();

        index.LastCertifiedRow = structure.CompletedRecordCount;
        if (!structure.IsComplete || structure.CompletedRecordCount == 0)
        {
            var terminal = structure.Issues.Last();
            index.UncertainBoundaries = !structure.IsComplete;
            index.BoundaryOffset = terminal.ErrorOffset;
            if (terminal.RecordNumber is not { } number)
            {
                index.AddSourceIssue("structure." + terminal.Kind);
                return;
            }
            index.Append(new DiagnosticRecord(number, 1, width, null,
                [new DiagnosticIssue("structure." + terminal.Kind)], terminal.RawRecord,
                WorkingOffset: terminal.RawRecordStartOffset,
                OriginalOffset: CsvRepairProcessor.OriginalOffset(plan, terminal.RawRecordStartOffset),
                ReliableFields: false, RawTruncated: terminal.RawRecordTruncated, ErrorOffset: terminal.ErrorOffset,
                OriginalErrorOffset: CsvRepairProcessor.OriginalOffset(plan, terminal.ErrorOffset)));
        }

        void Flush()
        {
            if (candidates.Count > 0)
            {
                using (var stream = new StreamWriter(dataPath, false, new UTF8Encoding(false, true)))
                {
                    stream.Write(CsvReadSql.DiagnosticHeader(plan));
                    stream.Write('\n');
                    foreach (var item in candidates)
                    {
                        stream.Write(item.Prepared);
                        stream.Write('\n');
                    }
                }

                command.CommandText = $"SELECT count(*) FROM {schema}";
                if (Convert.ToInt64(command.ExecuteScalar()) != candidates.Count)
                    throw new CsvPreviewException(CsvPreviewFailure.InvalidCsv, "The diagnostic record map could not be verified.");

                DelimitedValueValidator.CheckAsync(command, schema, plan, ct, false, (number, column, issue) =>
                    candidates[checked((int)number - 1)].Issues.Add(new DiagnosticIssue("value." + issue, column)))
                    .GetAwaiter().GetResult();
            }
            foreach (var item in batch)
            {
                if (item.Issues.Count != 0)
                    index.Append(new DiagnosticRecord(item.Row, 1, width, item.Fields, item.Issues.ToArray(),
                        item.Raw, item.Raw == item.Prepared ? null : item.Prepared, item.Offset,
                        CsvRepairProcessor.OriginalOffset(plan, item.Offset), Delimiter: config.Delimiter,
                        Quote: config.Quote, Escape: config.Escape, Replaced: item.Replaced,
                        RowAfterApprovedSkips: item.SelectedRow,
                        RawFieldCount: item.RawFields));
            }
            batch.Clear();
            candidates.Clear();
            batchChars = 0;
        }
    }

    private sealed record Item(
        long Row,
        long SelectedRow,
        long Offset,
        string Raw,
        string Prepared,
        long RawFields,
        long Fields,
        bool Replaced)
    {
        internal List<DiagnosticIssue> Issues { get; } = [];
    }
}

