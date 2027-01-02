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
        Action<CsvRecordInfo>? onRecord = null,
        bool captureContents = false,
        Func<long, bool>? captureRecord = null)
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

        var result = await InspectCoreAsync(reader, plan.Configuration, plan.Columns.Count, cancellationToken,
            onRecord, captureContents: captureContents, captureRecord: captureRecord);
        return result.Diagnostics;
    }

    internal static async Task<CsvStructuralDiagnostics> InspectAsync(
        TextReader reader,
        DelimitedTextImportPlan plan,
        CancellationToken cancellationToken,
        Action<CsvRecordInfo>? onRecord = null)
    {
        var result = await InspectCoreAsync(reader, plan.Configuration, plan.Columns.Count, cancellationToken, onRecord);
        return result.Diagnostics;
    }

    internal static async Task<CsvBoundaryScanResult> ScanRecordBoundariesAsync(
        TextReader reader,
        DelimitedTextImportConfiguration configuration,
        Func<CsvRecordInfo, bool> onRecord,
        CancellationToken cancellationToken,
        bool isPrefix = false,
        bool checkQuote = false,
        bool checkEscape = false,
        bool checkDelimiter = false)
    {
        var result = await InspectCoreAsync(
            reader, configuration, null, cancellationToken, scanRecord: onRecord, isPrefix: isPrefix,
            checkQuote: checkQuote, checkEscape: checkEscape, checkDelimiter: checkDelimiter);
        return result.Boundary;
    }

    private static async Task<(CsvStructuralDiagnostics Diagnostics, CsvBoundaryScanResult Boundary)> InspectCoreAsync(
        TextReader reader,
        DelimitedTextImportConfiguration configuration,
        int? expectedFields,
        CancellationToken cancellationToken,
        Action<CsvRecordInfo>? onRecord = null,
        Func<CsvRecordInfo, bool>? scanRecord = null,
        bool isPrefix = false,
        bool checkQuote = false,
        bool checkEscape = false,
        bool checkDelimiter = false,
        bool captureContents = false,
        Func<long, bool>? captureRecord = null)
    {
        var capture = captureContents || captureRecord?.Invoke(1) == true;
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

        var header = expectedFields.HasValue && configuration.HasHeader ? new StringBuilder() : null;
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
        var usesQuote = false;
        var usesEscape = false;
        var alternativeQuote = false;
        char? alternativeEscape = null;
        char? possibleEscape = null;
        var delimiterEvidence = checkDelimiter ? new CsvDialectEvidence() : null;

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
                        if (!CompleteRecord("\r\n"))
                        {
                            return CreateReport(CsvBoundaryScanResult.Stopped);
                        }

                        continue;
                    }

                    if (!CompleteRecord("\r"))
                    {
                        return CreateReport(CsvBoundaryScanResult.Stopped);
                    }
                }

                sourceOffset++;

                if (state is not (FieldState.Quoted or FieldState.Escaped)
                    && character is ('\r' or '\n'))
                {
                    if (character == '\r')
                    {
                        pendingCr = true;
                    }
                    else if (!CompleteRecord("\n"))
                    {
                        return CreateReport(CsvBoundaryScanResult.Stopped);
                    }

                    continue;
                }

                if (header is not null)
                {
                    if (contentLength < MaxComparableHeaderChars)
                    {
                        header.Append(character);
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

                if ((expectedFields.HasValue || checkEscape)
                    && contentLength < (capture ? DuckDbCsvRecordLimit.Bytes : MaxRawRecordChars))
                {
                    rawRecord.Append(character);
                }

                contentLength++;

                if (checkQuote && state == FieldState.Start && character is ('"' or '\'')
                    && character != configuration.Quote)
                {
                    alternativeQuote = true;
                }

                delimiterEvidence?.Observe(
                    character, contentLength - 1, state is FieldState.Start or FieldState.Unquoted or FieldState.AfterQuote);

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

                    usesEscape = true;
                    state = FieldState.Quoted;
                    continue;
                }

                if (state == FieldState.Quoted)
                {
                    if (checkEscape)
                    {
                        if (possibleEscape is { } escapeCandidate
                            && (character == escapeCandidate || character == configuration.Quote))
                        {
                            alternativeEscape = escapeCandidate;
                        }
                        possibleEscape = character is ('\\' or '"' or '\'')
                            && character != configuration.Quote && character != configuration.Escape
                            ? character : null;
                    }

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
                    usesEscape = true;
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

                    usesQuote = true;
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

        if (isPrefix)
        {
            return CreateReport(CsvBoundaryScanResult.EndOfSample);
        }

        if (pendingCr && !CompleteRecord("\r"))
        {
            return CreateReport(CsvBoundaryScanResult.Stopped);
        }

        if (state is FieldState.Quoted or FieldState.Escaped)
        {
            return StopAtUncertainRecord(
                CsvStructuralIssueKind.UnclosedQuote
            );
        }

        if (hasContent && !CompleteRecord(null))
        {
            return CreateReport(CsvBoundaryScanResult.Stopped);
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

        return CreateReport(CsvBoundaryScanResult.EndOfSource);

        bool CompleteRecord(string? terminator)
        {
            var recordNumber = records + 1;
            var isHeader = configuration.HasHeader && recordNumber == 1;
            var isRepeatedHeader = !isHeader && hasContent && fields == expectedFields
                && matchesHeader && comparableHeader is not null
                && contentLength == comparableHeader.Length;

            if (isHeader && expectedFields.HasValue)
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
            else if (expectedFields is { } width && fields < width)
            {
                missingFieldRecords++;

                if (!isHeader)
                {
                    missingDataRecords++;
                    missingDataFields += width - fields;
                }

                issue = CreateRecordIssue(CsvStructuralIssueKind.MissingFields, fields);
            }
            else if (expectedFields is { } maxWidth && fields > maxWidth)
            {
                extraFieldRecords++;

                if (!isHeader && lastNonEmptyField <= maxWidth)
                {
                    trimmableExtraRecords++;
                    trimmableExtraFields += fields - maxWidth;
                }

                issue = CreateRecordIssue(CsvStructuralIssueKind.ExtraFields, fields);
            }

            if (issue is not null)
            {
                AddIssue(issue);
            }

            var record = new CsvRecordInfo(
                recordNumber,
                fields,
                contentLength,
                lastNonEmptyField,
                terminator,
                !hasContent,
                isRepeatedHeader,
                issue,
                usesQuote,
                usesEscape,
                alternativeQuote,
                alternativeEscape,
                delimiterEvidence?.CompleteRecord(contentLength) ?? false,
                alternativeEscape.HasValue && rawRecord.Length == contentLength ? rawRecord.ToString() : null,
                capture && contentLength == rawRecord.Length ? rawRecord.ToString() : null,
                recordStartOffset
            );
            onRecord?.Invoke(record);
            var continueScan = scanRecord?.Invoke(record) ?? true;

            records++;
            capture = captureContents || captureRecord?.Invoke(records + 1) == true;
            recordStartOffset = sourceOffset;
            openingQuoteOffset = null;
            fields = 1;
            contentLength = 0;
            rawRecord.Clear();
            lastNonEmptyField = 0;
            matchesHeader = comparableHeader is not null;
            hasContent = false;
            usesQuote = false;
            usesEscape = false;
            alternativeQuote = false;
            alternativeEscape = null;
            possibleEscape = null;
            state = FieldState.Start;
            return continueScan;

            CsvStructuralIssue CreateRecordIssue(CsvStructuralIssueKind kind, long? actualFields)
            {
                var length = Math.Min(rawRecord.Length, MaxRawRecordChars);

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

        (CsvStructuralDiagnostics, CsvBoundaryScanResult) StopAtUncertainRecord(
            CsvStructuralIssueKind kind)
        {
            if (issues.Count == MaxReportedIssues)
            {
                issues.RemoveAt(issues.Count - 1);
                issuesTruncated = true;
            }

            var length = Math.Min(rawRecord.Length, MaxRawRecordChars);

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

            return CreateReport(CsvBoundaryScanResult.UncertainBoundary);
        }

        (CsvStructuralDiagnostics, CsvBoundaryScanResult) CreateReport(CsvBoundaryScanResult boundary)
        {
            return (new CsvStructuralDiagnostics(
                expectedFields ?? 0,
                configuration.HasHeader,
                records,
                missingFieldRecords,
                extraFieldRecords,
                blankRecords,
                boundary == CsvBoundaryScanResult.EndOfSource,
                boundary == CsvBoundaryScanResult.UncertainBoundary,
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
            ), boundary);
        }
    }
}
