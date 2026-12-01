using System.Text;

using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal static class CsvStructureInspector
{
    private const int MaxReportedIssues = 100;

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
        CsvImportPlan plan,
        CancellationToken cancellationToken)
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

        var configuration = plan.Configuration;
        var expectedFields = plan.Columns.Count;
        var buffer = new char[64 * 1024];

        var issues = new List<CsvStructuralIssue>();
        var issuesTruncated = false;

        var state = FieldState.Start;
        var fields = 1L;
        var records = 0L;

        var missingFieldRecords = 0L;
        var extraFieldRecords = 0L;
        var blankRecords = 0L;

        var hasContent = false;
        var skipLf = false;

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

                if (skipLf)
                {
                    skipLf = false;

                    if (character == '\n')
                    {
                        continue;
                    }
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
                    hasContent = true;
                    state = FieldState.Start;

                    continue;
                }

                if (character is '\r' or '\n')
                {
                    CompleteRecord();
                    skipLf = character == '\r';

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
                }
                else
                {
                    state = FieldState.Unquoted;
                }

                hasContent = true;
            }
        }

        if (state is FieldState.Quoted or FieldState.Escaped)
        {
            return StopAtUncertainRecord(
                CsvStructuralIssueKind.UnclosedQuote
            );
        }

        if (hasContent)
        {
            CompleteRecord();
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

        void CompleteRecord()
        {
            var recordNumber = records + 1;
            var isHeader = configuration.HasHeader && recordNumber == 1;

            if (!hasContent)
            {
                blankRecords++;

                AddIssue(new CsvStructuralIssue(
                    CsvStructuralIssueKind.BlankRecord,
                    recordNumber,
                    isHeader,
                    null
                ));
            }
            else if (fields < expectedFields)
            {
                missingFieldRecords++;

                AddIssue(new CsvStructuralIssue(
                    CsvStructuralIssueKind.MissingFields,
                    recordNumber,
                    isHeader,
                    fields
                ));
            }
            else if (fields > expectedFields)
            {
                extraFieldRecords++;

                AddIssue(new CsvStructuralIssue(
                    CsvStructuralIssueKind.ExtraFields,
                    recordNumber,
                    isHeader,
                    fields
                ));
            }

            records++;
            fields = 1;
            hasContent = false;
            state = FieldState.Start;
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

            AddIssue(new CsvStructuralIssue(
                kind,
                records + 1,
                configuration.HasHeader && records == 0,
                null
            ));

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
                issues.AsReadOnly()
            );
        }
    }
}
