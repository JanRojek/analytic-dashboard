using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Domain.ValueObjects;

using Microsoft.Extensions.Logging;

namespace AnalyticDashboard.Infrastructure.Services.Import;

public sealed class XlsxWorkbookValidator
{
    private const int MaxReportedIssues = 100;

    private readonly XlsxWorkbookReader _workbookReader;
    private readonly ILogger<XlsxWorkbookValidator> _logger;
    private readonly ImportAnalysisContext? _analysis;

    public XlsxWorkbookValidator(
        XlsxWorkbookReader workbookReader,
        ILogger<XlsxWorkbookValidator> logger,
        ImportAnalysisContext? analysis = null)
    {
        _analysis = analysis;
        _workbookReader = workbookReader;
        _logger = logger;
    }

    public XlsxValidationSummary Validate(
        string sourcePath,
        XlsxImportPlan plan,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!ImportColumnSchema.HasSupportedTypes(plan.Columns))
        {
            throw new InvalidDataException("The import plan contains unsupported column types.");
        }

        _workbookReader.Resources.CheckRange(plan.Configuration);
        _analysis?.Index?.Bind(plan);

        var workspace = Directory.CreateTempSubdirectory("aperture-xlsx-validation-");

        try
        {
            var snapshotPath = Path.Combine(workspace.FullName, "source.xlsx");
            var sha256 = XlsxSourceSnapshot.CopyAndHash(sourcePath, snapshotPath, cancellationToken);
            if (plan.CorrectionSourceSha256 is not null && plan.CorrectionSourceSha256 != sha256)
            {
                throw new XlsxPreviewException(XlsxPreviewFailure.InvalidWorkbook,
                    "The workbook changed after correction.");
            }
            if (_analysis?.Index is { } index)
            {
                index.SourceSha256 = sha256;
            }
            var diagnostics = ValidateCells(snapshotPath, plan, cancellationToken);

            return new XlsxValidationSummary(
                diagnostics,
                diagnostics.IssueCount == 0 ? sha256 : null
            );
        }
        finally
        {
            try
            {
                workspace.Delete(recursive: true);
            }
            catch (Exception exception)
            {
                _logger.LogWarning(
                    "Could not delete XLSX validation workspace. ErrorType {ErrorType}.",
                    exception.GetType().Name
                );
            }
        }
    }

    private XlsxValidationDiagnostics ValidateCells(
        string path,
        XlsxImportPlan plan,
        CancellationToken cancellationToken)
    {
        var configuration = plan.Configuration;
        var range = configuration.Range;
        var rowCount = range.RowCount - (configuration.HasHeader ? 1 : 0);
        var issueCounts = new long[range.ColumnCount];
        var rawFormattedCounts = new long[range.ColumnCount];
        var issues = new List<XlsxValidationIssue>();
        var projection = new XlsxImportPreviewProjection();
        var totalIssues = 0L;
        var diagnosticRow = _analysis?.Index is { } sink ? new XlsxDiagnosticRow(sink, configuration) : null;

        var appliedCorrections = 0;
        var nullCorrections = 0;

        // Missing cells remain NULL unless explicitly corrected. The reader
        // still checks the full worksheet structure.
        foreach (var prepared in XlsxPreparedCellReader.ReadCells(
            _workbookReader,
            path,
            plan,
            cancellationToken
        ))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var cell = prepared.Cell;
            if (_analysis?.Undo?.UndoneCell is { } undone && cell.Row == undone.Row && cell.Column == undone.Column)
            {
                _analysis.RecoveredBefore = [XlsxDiagnosticRow.Project(XlsxPreparedCellReader.ApplyCorrection(undone, cell))];
            }

            if (prepared.IsManualCorrection)
            {
                appliedCorrections++;

                if (cell.SourceValue.Kind == XlsxCellValueKind.Blank)
                {
                    nullCorrections++;
                }
            }

            var index = cell.Column - range.StartColumn;
            var column = plan.Columns[index];
            var conversion = XlsxValueConverter.Convert(cell, column);

            diagnosticRow?.Observe(prepared, conversion.Issue);

            if (conversion.UsesRawFormattedText)
            {
                rawFormattedCounts[index]++;
            }

            if (conversion.Issue is not { } issue)
            {
                continue;
            }

            totalIssues++;
            issueCounts[index]++;

            if (issues.Count < MaxReportedIssues)
            {
                issues.Add(new XlsxValidationIssue(
                    cell.Row,
                    cell.Column,
                    column.Name,
                    column.Type,
                    issue,
                    projection.ProjectCell(cell),
                    prepared.IsManualCorrection,
                    prepared.OriginalCell is { } original ? projection.ProjectCell(original) : null
                ));
            }
        }

        cancellationToken.ThrowIfCancellationRequested();

        diagnosticRow?.Flush();
        if (_analysis?.Index is { } complete)
        {
            complete.LastCertifiedRow = range.EndRow;
        }
        var columns = Enumerable.Range(0, range.ColumnCount)
            .Select(index => new XlsxValidationColumnDiagnostics(
                range.StartColumn + index,
                issueCounts[index],
                rawFormattedCounts[index]
            ))
            .ToArray();

        return new XlsxValidationDiagnostics(
            rowCount,
            totalIssues,
            issues.AsReadOnly(),
            Array.AsReadOnly(columns),
            totalIssues > issues.Count,
            appliedCorrections,
            nullCorrections
        );
    }
}
