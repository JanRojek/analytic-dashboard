using System.Text;

using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal static class CsvStructureInspector
{
    internal const int MaxReportedIssues = 100;
    private const int MaxRawRecordChars = DelimitedTextImportPlan.MaxReplacementChars;
    private const int MaxComparableHeaderChars = 64 * 1024;

    private enum FieldState
    {
        Start,
        Unquoted,
        Quoted,
        AfterQuote,
        Escaped
    }

    public static async Task<CsvStructuralDiagnostics> InspectAsync(
        string utf8Path,
        DelimitedTextImportPlan plan,
        CancellationToken cancellationToken,
        Action<CsvRecordInfo>? onRecord = null)
    {
        using var reader = new StreamReader(
            utf8Path,
            new UTF8Encoding(
                encoderShouldEmitUTF8Identifier: true,
                throwOnInvalidBytes: true
            ),
            detectEncodingFromByteOrderMarks: false,
            bufferSize: 64 * 1024
        );

        return await InspectAsync(reader, plan, cancellationToken, onRecord);
    }

    internal static async Task<CsvStructuralDiagnostics> InspectAsync(
        TextReader reader,
        DelimitedTextImportPlan plan,
        CancellationToken cancellationToken,
        Action<CsvRecordInfo>? onRecord = null)
    {
        var configuration = plan.Configuration;
        var expectedFields = plan.Columns.Count;
        var buffer = new char[reader is StringReader ? 4096 : 64 * 1024];

        var issues = new List<CsvStructuralIssue>();
        var issuesTruncated = false;

        var state = FieldState.Start;
        var fields = 1L;
        var records = 0L;

        var missingFieldRecords = 0L;
        var extraFieldRecords = 0L;
        var blankRecords = 0L;
        var missingDataRecords = 0L;
        var missingDataFields = 0L;
        var trimmableExtraRecords = 0L;
        var trimmableExtraFields = 0L;
        var blankDataRecords = 0L;
        var repeatedHeaders = 0L;
        var headerHasIssues = false;

        var header = configuration.HasHeader ? new StringBuilder() : null;
        string? comparableHeader = null;
        var headerDetectionLimited = false;
        var matchesHeader = false;
        var contentLength = 0L;
        var sourceOffset = 0L;
        var recordStartOffset = 0L;
        long? openingQuoteOffset = null;
        var lastNonEmptyField = 0L;

        var rawRecord = new StringBuilder();

        var hasContent = false;
        var pendingCr = false;

        int read;

        while ((read = await reader.ReadAsync(
            buffer.AsMemory(),
            cancellationToken
        )) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();

            for (var index = 0; index < read; index++)
            {
                var character = buffer[index];

                if (pendingCr)
                {
                    pendingCr = false;

                    if (character == '\n')
                    {
                        sourceOffset++;
                        CompleteRecord("\r\n");
                        continue;
                    }

                    CompleteRecord("\r");
                }

                sourceOffset++;

                if (state is not (FieldState.Quoted or FieldState.Escaped)
                    && character is ('\r' or '\n'))
                {
                    if (character == '\r')
                    {
                        pendingCr = true;
                    }
                    else
                    {
                        CompleteRecord("\n");
                    }

                    continue;
                }

                if (configuration.HasHeader && records == 0 && !headerDetectionLimited)
                {
                    if (contentLength < MaxComparableHeaderChars)
                    {
                        header!.Append(character);
                    }
                    else
                    {
                        headerDetectionLimited = true;
                        header = null;
                    }
                }
                else if (matchesHeader && comparableHeader is not null)
                {
                    matchesHeader = contentLength < comparableHeader.Length
                        && character == comparableHeader[(int)contentLength];
                }

                if (contentLength < MaxRawRecordChars)
                {
                    rawRecord.Append(character);
                }

                contentLength++;

                if (character != configuration.Delimiter
                    || state is FieldState.Quoted or FieldState.Escaped)
                {
                    lastNonEmptyField = fields;
                }

                if (state == FieldState.Escaped)
                {
                    if (character != configuration.Quote
                        && character != configuration.Escape)
                    {
                        return StopAtUncertainRecord(
                            CsvStructuralIssueKind.InvalidEscape
                        );
                    }

                    state = FieldState.Quoted;
                    continue;
                }

                if (state == FieldState.Quoted)
                {
                    if (character == configuration.Quote)
                    {
                        state = FieldState.AfterQuote;
                    }
                    else if (character == configuration.Escape)
                    {
                        state = FieldState.Escaped;
                    }

                    continue;
                }

                if (state == FieldState.AfterQuote
                    && character == configuration.Quote
                    && configuration.Quote == configuration.Escape)
                {
                    state = FieldState.Quoted;
                    continue;
                }

                if (character == configuration.Delimiter)
                {
                    fields++;
                    openingQuoteOffset = null;
                    hasContent = true;
                    state = FieldState.Start;

                    continue;
                }

                if (state == FieldState.AfterQuote)
                {
                    return StopAtUncertainRecord(
                        CsvStructuralIssueKind.UnexpectedCharacterAfterQuote
                    );
                }

                if (character == configuration.Quote)
                {
                    if (state != FieldState.Start)
                    {
                        return StopAtUncertainRecord(
                            CsvStructuralIssueKind.UnexpectedQuote
                        );
                    }

                    state = FieldState.Quoted;
                    openingQuoteOffset = sourceOffset - 1;
                }
                else
                {
                    state = FieldState.Unquoted;
                }

                hasContent = true;
            }
        }

        if (pendingCr)
        {
            CompleteRecord("\r");
        }

        if (state is FieldState.Quoted or FieldState.Escaped)
        {
            return StopAtUncertainRecord(
                CsvStructuralIssueKind.UnclosedQuote
            );
        }

        if (hasContent)
        {
            CompleteRecord(null);
        }

        if (records == 0)
        {
            AddIssue(new CsvStructuralIssue(
                CsvStructuralIssueKind.NoRecords,
                null,
                false,
                null
            ));
        }

        return CreateReport(isComplete: true);

        void CompleteRecord(string? terminator)
        {
            var recordNumber = records + 1;
            var isHeader = configuration.HasHeader && recordNumber == 1;
            var isRepeatedHeader = !isHeader && hasContent && fields == expectedFields
                && matchesHeader && comparableHeader is not null
                && contentLength == comparableHeader.Length;

            if (isHeader)
            {
                headerHasIssues = !hasContent || fields != expectedFields;
                comparableHeader = headerHasIssues ? null : header?.ToString();
                header = null;
            }

            if (isRepeatedHeader)
            {
                repeatedHeaders++;
            }

            CsvStructuralIssue? issue = null;

            if (!hasContent)
            {
                blankRecords++;

                if (!isHeader)
                {
                    blankDataRecords++;
                }

                issue = CreateRecordIssue(CsvStructuralIssueKind.BlankRecord, null);
            }
            else if (fields < expectedFields)
            {
                missingFieldRecords++;

                if (!isHeader)
                {
                    missingDataRecords++;
                    missingDataFields += expectedFields - fields;
                }

                issue = CreateRecordIssue(CsvStructuralIssueKind.MissingFields, fields);
            }
            else if (fields > expectedFields)
            {
                extraFieldRecords++;

                if (!isHeader && lastNonEmptyField <= expectedFields)
                {
                    trimmableExtraRecords++;
                    trimmableExtraFields += fields - expectedFields;
                }

                issue = CreateRecordIssue(CsvStructuralIssueKind.ExtraFields, fields);
            }

            if (issue is not null)
            {
                AddIssue(issue);
            }

            onRecord?.Invoke(new CsvRecordInfo(
                recordNumber,
                fields,
                contentLength,
                lastNonEmptyField,
                terminator,
                !hasContent,
                isRepeatedHeader,
                issue
            ));

            records++;
            recordStartOffset = sourceOffset;
            openingQuoteOffset = null;
            fields = 1;
            contentLength = 0;
            rawRecord.Clear();
            lastNonEmptyField = 0;
            matchesHeader = comparableHeader is not null;
            hasContent = false;
            state = FieldState.Start;

            CsvStructuralIssue CreateRecordIssue(CsvStructuralIssueKind kind, long? actualFields)
            {
                var length = rawRecord.Length;

                if (length > 0 && char.IsHighSurrogate(rawRecord[length - 1]))
                {
                    length--;
                }

                return new CsvStructuralIssue(
                    kind,
                    recordNumber,
                    isHeader,
                    actualFields,
                    rawRecord.ToString(0, length),
                    contentLength > length,
                    recordStartOffset
                );
            }
        }

        void AddIssue(CsvStructuralIssue issue)
        {
            if (issues.Count < MaxReportedIssues)
            {
                issues.Add(issue);
            }
            else
            {
                issuesTruncated = true;
            }
        }

        CsvStructuralDiagnostics StopAtUncertainRecord(
            CsvStructuralIssueKind kind)
        {
            if (issues.Count == MaxReportedIssues)
            {
                issues.RemoveAt(issues.Count - 1);
                issuesTruncated = true;
            }

            var length = rawRecord.Length;

            if (length > 0 && char.IsHighSurrogate(rawRecord[length - 1]))
            {
                length--;
            }

            AddIssue(new CsvStructuralIssue(
                kind,
                records + 1,
                configuration.HasHeader && records == 0,
                null,
                rawRecord.ToString(0, length),
                contentLength > length || kind != CsvStructuralIssueKind.UnclosedQuote,
                recordStartOffset,
                kind == CsvStructuralIssueKind.UnclosedQuote
                    ? openingQuoteOffset ?? sourceOffset
                    : sourceOffset - 1
            ));

            if (configuration.HasHeader && records == 0)
            {
                headerHasIssues = true;
            }

            return CreateReport(isComplete: false);
        }

        CsvStructuralDiagnostics CreateReport(bool isComplete)
        {
            return new CsvStructuralDiagnostics(
                expectedFields,
                configuration.HasHeader,
                records,
                missingFieldRecords,
                extraFieldRecords,
                blankRecords,
                isComplete,
                !isComplete,
                issuesTruncated,
                issues.AsReadOnly(),
                headerHasIssues,
                missingDataRecords,
                missingDataFields,
                trimmableExtraRecords,
                trimmableExtraFields,
                blankDataRecords,
                repeatedHeaders,
                headerDetectionLimited
            );
        }
    }
}
