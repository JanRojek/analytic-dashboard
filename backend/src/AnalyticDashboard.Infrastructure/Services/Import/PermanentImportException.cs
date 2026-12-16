namespace AnalyticDashboard.Infrastructure.Services.Import;

public sealed class PermanentImportException : Exception
{
    public string? DiagnosticCode { get; }

    public PermanentImportException(
        string safeMessage,
        Exception innerException,
        string? diagnosticCode = null)
        : base(safeMessage, innerException)
    {
        DiagnosticCode = diagnosticCode;
    }
}
