using System.Security.Cryptography;
using System.Text;

using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal static class CsvRepairProcessor
{
    private const long MaxRepairedBytes = 4L * 1024 * 1024 * 1024;

    private const int BufferSize = 64 * 1024;

    internal enum RepairAction
    {
        None,
        Pad,
        Trim,
        SkipBlank,
        SkipHeader,
        Replace,
        SkipManual
    }

    internal static void CheckSize(long bytes, string stage)
    {
        if (bytes > MaxRepairedBytes)
        {
            throw new CsvPreviewException(
                CsvPreviewFailure.ResourceLimitExceeded,
                ImportResourceLimitException.Describe(stage, "bytes", MaxRepairedBytes, bytes)
            );
        }
    }

    public static async Task<CsvPreparedSource> PrepareAsync(
        CsvUtf8Source source,
        string workspacePath,
        DelimitedTextImportPlan plan,
        CancellationToken cancellationToken,
        bool normalizeTerminators = true,
        bool writePreamble = true,
        Action<CsvUtf8Source>? onWorkingSource = null)
    {
        source = await CsvFragmentRepairProcessor.ApplyAsync(
            source,
            workspacePath,
            plan.FragmentCorrections,
            cancellationToken,
            writePreamble
        );

        onWorkingSource?.Invoke(source);
        var corrections = plan.ManualCorrections.ToDictionary(correction => correction.RecordNumber);

        var strictUtf8 = new UTF8Encoding(false, true);

        foreach (var correction in corrections.Values)
        {
            if (correction.Skip)
            {
                continue;
            }

            try
            {
                _ = strictUtf8.GetByteCount(correction.Replacement!);
            }
            catch (EncoderFallbackException)
            {
                throw new CsvPreviewException(
                    CsvPreviewFailure.InvalidCsv,
                    $"Replacement for record {correction.RecordNumber} contains invalid Unicode."
                );
            }

            using var replacementReader = new StringReader(correction.Replacement!);
            var replacement = await CsvStructureInspector.InspectAsync(
                replacementReader,
                plan,
                cancellationToken
            );

            if (!replacement.IsComplete || replacement.HasIssues
                || replacement.CompletedRecordCount != 1)
            {
                throw new CsvPreviewException(
                    CsvPreviewFailure.InvalidCsv,
                    $"Replacement for record {correction.RecordNumber} must contain exactly one complete record matching the schema."
                );
            }
        }

        string? firstTerminator = null;
        var mixedTerminators = false;

        var (diagnostics, summary) = await AnalyzeAsync(
            source.Path,
            plan,
            corrections,
            cancellationToken,
            onRecord: (record, action) =>
            {
                if (action is RepairAction.SkipBlank or RepairAction.SkipHeader or RepairAction.SkipManual
                    || record.Terminator is null)
                {
                    return;
                }

                firstTerminator ??= record.Terminator;

                mixedTerminators |= record.Terminator != firstTerminator;
            }
        );

        if (!diagnostics.IsComplete || diagnostics.HasUncertainRecordBoundaries
            || diagnostics.HeaderHasIssues || diagnostics.CompletedRecordCount == 0
            || diagnostics.UnresolvedIssueCount != 0)
        {
            throw new CsvStructuralValidationException(diagnostics);
        }

        var expectedRows = diagnostics.CompletedRecordCount
            - (plan.Configuration.HasHeader ? 1 : 0)
            - summary.SkippedRecordCount;

        if (expectedRows < 0 || expectedRows > int.MaxValue)
        {
            throw new CsvPreviewException(
                CsvPreviewFailure.InvalidCsv,
                "The dataset exceeds the supported row count."
            );
        }

        if (!plan.Configuration.HasHeader && expectedRows == 0)
        {
            throw new CsvPreviewException(
                CsvPreviewFailure.InvalidCsv,
                "The selected repairs would remove every source record."
            );
        }

        // DuckDB can return a wrong row count with an explicit CRLF.
        var rewriteTerminators = normalizeTerminators && (mixedTerminators || firstTerminator == "\r\n");
        var terminator = rewriteTerminators ? "\n" : mixedTerminators ? null : firstTerminator ?? "\n";

        if (summary is { RepairedRecordCount: 0, SkippedRecordCount: 0 } && !rewriteTerminators)
        {
            return new CsvPreparedSource(source, diagnostics, summary, expectedRows, terminator);
        }

        var repairedPath = Path.Combine(workspacePath, "repaired.csv");

        var repaired = await WriteRepairedAsync(
            source.Path,
            repairedPath,
            plan,
            rewriteTerminators,
            corrections,
            diagnostics,
            summary,
            cancellationToken,
            writePreamble
        );

        var repairedDiagnostics = await CsvStructureInspector.InspectAsync(
            repairedPath,
            plan,
            cancellationToken
        );

        if (!repairedDiagnostics.IsComplete || repairedDiagnostics.HasIssues
            || repairedDiagnostics.CompletedRecordCount
                != expectedRows + (plan.Configuration.HasHeader ? 1 : 0))
        {
            throw new CsvPreviewException(
                CsvPreviewFailure.InvalidCsv,
                "The repaired source did not pass independent structural verification."
            );
        }

        return new CsvPreparedSource(
            repaired,
            diagnostics,
            summary,
            expectedRows,
            terminator,
            rewriteTerminators
        );
    }

    private static async Task<(CsvStructuralDiagnostics Diagnostics, CsvRepairSummary Summary)> AnalyzeAsync(
        string sourcePath,
        DelimitedTextImportPlan plan,
        IReadOnlyDictionary<long, CsvManualCorrection> corrections,
        CancellationToken cancellationToken,
        Action<CsvRecordInfo, RepairAction>? onRecord = null)
    {
        var unresolved = new List<CsvStructuralIssue>();
        long unresolvedCount = 0;
        long paddedRecords = 0;
        long paddedFields = 0;
        long trimmedRecords = 0;
        long trimmedFields = 0;
        long skippedBlankRecords = 0;
        long skippedHeaders = 0;
        long manuallyReplaced = 0;
        long manuallySkipped = 0;
        long? invalidTarget = null;

        var structured = plan.CorrectionSourceSha256 is not null;
        var diagnostics = await CsvStructureInspector.InspectAsync(
            sourcePath,
            plan,
            cancellationToken,
            record =>
            {
                var action = GetAction(record, plan, corrections);

                if (corrections.ContainsKey(record.RecordNumber)
                    && action is not (RepairAction.Replace or RepairAction.SkipManual))
                {
                    invalidTarget ??= record.RecordNumber;
                }

                switch (action)
                {
                    case RepairAction.Pad:
                        paddedRecords++;
                        paddedFields += plan.Columns.Count - record.FieldCount;
                        break;
                    case RepairAction.Trim:
                        trimmedRecords++;
                        trimmedFields += record.FieldCount - plan.Columns.Count;
                        break;
                    case RepairAction.SkipBlank:
                        skippedBlankRecords++;
                        break;
                    case RepairAction.SkipHeader:
                        skippedHeaders++;
                        break;
                    case RepairAction.Replace:
                        manuallyReplaced++;
                        break;
                    case RepairAction.SkipManual:
                        manuallySkipped++;
                        break;
                    case RepairAction.None when record.Issue is not null:
                        AddUnresolved(record.Issue);
                        break;
                }

                onRecord?.Invoke(record, action);
            },
            captureRecord: structured
                ? number => corrections.TryGetValue(number, out var c) && c.OriginalRecordSha256 is not null
                : null
        );

        if (!diagnostics.IsComplete || diagnostics.CompletedRecordCount == 0)
        {
            var terminalIssue = diagnostics.Issues.LastOrDefault();

            if (terminalIssue is not null)
            {
                if (unresolved.Count == CsvStructureInspector.MaxReportedIssues)
                {
                    unresolved.RemoveAt(unresolved.Count - 1);
                }

                AddUnresolved(terminalIssue);
            }
        }

        diagnostics = diagnostics with
        {
            Issues = diagnostics.Issues.Select(MapIssue).ToArray(),
            UnresolvedIssues = unresolved.Select(MapIssue).ToArray(),
            UnresolvedIssueCount = unresolvedCount
        };

        if (diagnostics.IsComplete && (invalidTarget is not null
            || manuallyReplaced + manuallySkipped != corrections.Count))
        {
            throw new CsvPreviewException(
                CsvPreviewFailure.InvalidCsv,
                invalidTarget is { } number
                    ? $"Record {number} is not a structurally damaged data record."
                    : "A manual correction targets a record that does not exist.",
                diagnostics
            );
        }

        return (diagnostics, new CsvRepairSummary(
            paddedRecords,
            paddedFields,
            trimmedRecords,
            trimmedFields,
            skippedBlankRecords,
            skippedHeaders,
            manuallyReplaced,
            manuallySkipped,
            plan.FragmentCorrections.Count
        ));

        CsvStructuralIssue MapIssue(CsvStructuralIssue issue)
        {
            return issue with
            {
                OriginalRawRecordStartOffset = MapToOriginalOffset(issue.RawRecordStartOffset),
                OriginalErrorOffset = MapToOriginalOffset(issue.ErrorOffset),
                IsPreparedRecord = plan.FragmentCorrections.Count > 0
            };
        }

        long? MapToOriginalOffset(long? workingOffset) => OriginalOffset(plan, workingOffset);

        void AddUnresolved(CsvStructuralIssue issue)
        {
            unresolvedCount++;
            if (unresolved.Count < CsvStructureInspector.MaxReportedIssues)
            {
                unresolved.Add(issue);
            }
        }
    }

    internal static long? OriginalOffset(DelimitedTextImportPlan plan, long? workingOffset) =>
        OriginalOffset(plan.FragmentCorrections, workingOffset, 0);

    internal static long? OriginalOffset(IReadOnlyList<CsvFragmentCorrection> corrections,
        long? workingOffset, int length)
    {
        if (workingOffset is not { } offset)
        {
            return null;
        }

        var shift = 0L;
        foreach (var correction in corrections)
        {
            var replacementStart = correction.Offset + shift;
            if (offset < replacementStart)
            {
                return offset + length > replacementStart ? null : offset - shift;
            }
            if (offset < replacementStart + correction.Replacement.Length)
            {
                return null;
            }
            shift += correction.Replacement.Length - correction.OriginalText.Length;
        }

        return offset - shift;
    }

    internal static string RecordDigest(string raw) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));

    internal static RepairAction GetAction(
        CsvRecordInfo record,
        DelimitedTextImportPlan plan,
        IReadOnlyDictionary<long, CsvManualCorrection> corrections)
    {
        if (plan.Configuration.HasHeader && record.RecordNumber == 1)
        {
            return RepairAction.None;
        }

        // Only a server-issued correction may target a structurally valid record.
        if (corrections.TryGetValue(record.RecordNumber, out var correction))
        {
            if (correction.OriginalRecordSha256 is { } digest)
            {
                if (record.Contents is null || RecordDigest(record.Contents) != digest)
                {
                    throw new CsvPreviewException(CsvPreviewFailure.InvalidCsv,
                        "The original record no longer matches the structured correction.");
                }
                if (!correction.Skip)
                    return RepairAction.Replace;
            }

            if (record.Issue is not null)
            {
                return correction.Skip ? RepairAction.SkipManual : RepairAction.Replace;
            }
        }

        var options = plan.RepairOptions;

        if (record.IsBlank && options.SkipBlankRecords)
        {
            return RepairAction.SkipBlank;
        }

        if (record.IsRepeatedHeader && options.SkipRepeatedHeaders)
        {
            return RepairAction.SkipHeader;
        }

        if (!record.IsBlank && record.FieldCount < plan.Columns.Count
            && options.PadMissingTrailingFields)
        {
            return RepairAction.Pad;
        }

        if (record.FieldCount > plan.Columns.Count && record.LastNonEmptyField <= plan.Columns.Count
            && options.TrimExtraEmptyTrailingFields)
        {
            return RepairAction.Trim;
        }

        return RepairAction.None;
    }

    private static async Task<CsvUtf8Source> WriteRepairedAsync(
        string sourcePath,
        string repairedPath,
        DelimitedTextImportPlan plan,
        bool normalizeTerminators,
        IReadOnlyDictionary<long, CsvManualCorrection> corrections,
        CsvStructuralDiagnostics originalDiagnostics,
        CsvRepairSummary originalSummary,
        CancellationToken cancellationToken,
        bool writePreamble)
    {
        using var source = new StreamReader(
            sourcePath,
            new UTF8Encoding(true, true),
            detectEncodingFromByteOrderMarks: false,
            bufferSize: BufferSize
        );

        await using var destination = new FileStream(
            repairedPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: BufferSize,
            FileOptions.SequentialScan
        );

        using var writer = new CsvUtf8Writer(
            destination,
            writePreamble,
            bufferSize: BufferSize,
            leaveOpen: true
        );

        var buffer = new char[BufferSize];

        var (replay, replaySummary) = await AnalyzeAsync(
            sourcePath,
            plan,
            corrections,
            cancellationToken,
            CopyRecord
        );

        cancellationToken.ThrowIfCancellationRequested();

        if (!replay.IsComplete || replay.UnresolvedIssueCount != 0 || source.Peek() != -1
            || replay.CompletedRecordCount != originalDiagnostics.CompletedRecordCount
            || replaySummary != originalSummary)
        {
            throw SourceMismatch();
        }

        await writer.FlushAsync(cancellationToken);
        CheckOutputSize();
        return new CsvUtf8Source(repairedPath, writer.HasGeneratedPreamble);

        void CopyRecord(CsvRecordInfo record, RepairAction action)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var skip = action is RepairAction.SkipBlank
                or RepairAction.SkipHeader or RepairAction.SkipManual;
            var replace = action == RepairAction.Replace;
            var trim = action == RepairAction.Trim ? record.FieldCount - plan.Columns.Count : 0;
            var pad = action == RepairAction.Pad ? plan.Columns.Count - record.FieldCount : 0;

            CopyCharacters(record.ContentLength - trim, write: !skip && !replace);
            CopyCharacters(trim, write: false);

            if (replace)
            {
                writer.Write(corrections[record.RecordNumber].Replacement!);
            }

            for (var index = 0L; index < pad; index++)
            {
                writer.Write(plan.Configuration.Delimiter!.Value);
            }

            if (record.Terminator is { } terminator)
            {
                foreach (var character in terminator)
                {
                    if (source.Read() != character)
                    {
                        throw SourceMismatch();
                    }
                }

                if (!skip)
                {
                    writer.Write(normalizeTerminators ? "\n" : terminator);
                }
            }

            CheckOutputSize();
        }

        void CopyCharacters(long count, bool write)
        {
            while (count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var read = source.Read(buffer, 0, (int)Math.Min(count, buffer.Length));

                if (read == 0)
                {
                    throw SourceMismatch();
                }

                if (write)
                {
                    writer.Write(buffer.AsSpan(0, read));
                    CheckOutputSize();
                }

                count -= read;
            }
        }

        void CheckOutputSize() =>
            CsvRepairProcessor.CheckSize(destination.Position, "CSV/TSV record repair");
    }

    private static CsvPreviewException SourceMismatch()
    {
        return new CsvPreviewException(
            CsvPreviewFailure.InvalidCsv,
            "The source changed or did not match its inspected record boundaries."
        );
    }
}
