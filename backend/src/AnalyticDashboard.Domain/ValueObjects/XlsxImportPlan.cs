using System.Text.Json.Serialization;

namespace AnalyticDashboard.Domain.ValueObjects;

public sealed class XlsxImportPlan : IImportPlan
{
    public const int MaxManualCorrections = 1_000;
    public const int MaxTotalCorrectionCharacters = 1_000_000;

    public XlsxImportConfiguration Configuration { get; }

    IImportConfiguration IImportPlan.Configuration => Configuration;

    public IReadOnlyList<ImportColumnDefinition> Columns { get; }

    public IReadOnlyList<XlsxManualCorrection> ManualCorrections { get; }

    public int? ValidatedRowCount { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CorrectionSourceSha256 { get; }

    public string? ValidatedSourceSha256 { get; }

    [JsonConstructor]
    public XlsxImportPlan(
        XlsxImportConfiguration configuration,
        IReadOnlyList<ImportColumnDefinition> columns,
        int? validatedRowCount = null,
        string? validatedSourceSha256 = null,
        IReadOnlyList<XlsxManualCorrection>? manualCorrections = null,
        string? correctionSourceSha256 = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        ImportColumnSchema.ValidateStored(columns);

        if (columns.Count != configuration.Range.ColumnCount)
        {
            throw new ArgumentException(
                $"Column count ({columns.Count}) does not match the configured range " +
                $"({configuration.Range.ColumnCount}).",
                nameof(columns));
        }

        var expectedRowCount = configuration.Range.RowCount - (configuration.HasHeader ? 1 : 0);

        if (validatedRowCount is { } count && count != expectedRowCount)
        {
            throw new ArgumentOutOfRangeException(nameof(validatedRowCount));
        }

        if ((validatedRowCount is null) != (validatedSourceSha256 is null))
        {
            throw new ArgumentException("Validated row count and source digest must be provided together.");
        }

        if (validatedSourceSha256 is not null
            && (validatedSourceSha256.Length != 64
            || !validatedSourceSha256.All(char.IsAsciiHexDigit)))
        {
            throw new ArgumentException("Invalid SHA-256 digest.", nameof(validatedSourceSha256));
        }

        ManualCorrections = ValidateCorrections(configuration, manualCorrections);
        Configuration = configuration;
        Columns = Array.AsReadOnly(columns.ToArray());
        if (correctionSourceSha256 is not null && (correctionSourceSha256.Length != 64
            || !correctionSourceSha256.All(char.IsAsciiHexDigit)))
        {
            throw new ArgumentException("Invalid correction source digest.", nameof(correctionSourceSha256));
        }

        CorrectionSourceSha256 = correctionSourceSha256;
        ValidatedRowCount = validatedRowCount;
        ValidatedSourceSha256 = validatedSourceSha256?.ToUpperInvariant();
    }

    public bool HasSameColumnNamesAs(IImportPlan other)
    {
        return other is XlsxImportPlan plan && Columns.Select(column => column.Name)
            .SequenceEqual(plan.Columns.Select(column => column.Name));
    }

    public XlsxImportPlan WithTypes(IReadOnlyList<string>? types, IReadOnlyList<string?>? dateFormats = null)
    {
        var columns = ImportColumnSchema.ApplyTypes(Columns, types, dateFormats);

        return new XlsxImportPlan(
            Configuration,
            columns,
            manualCorrections: ManualCorrections,
            correctionSourceSha256: CorrectionSourceSha256
        );
    }

    public XlsxImportPlan WithManualCorrections(IReadOnlyList<XlsxManualCorrection> corrections,
        string? sourceSha256 = null)
    {
        ArgumentNullException.ThrowIfNull(corrections);

        return new XlsxImportPlan(
            Configuration,
            Columns,
            manualCorrections: corrections,
            correctionSourceSha256: corrections.Count == 0 ? null : sourceSha256 ?? CorrectionSourceSha256
        );
    }

    private static IReadOnlyList<XlsxManualCorrection> ValidateCorrections(
        XlsxImportConfiguration configuration,
        IReadOnlyList<XlsxManualCorrection?>? manualCorrections)
    {
        if (manualCorrections is null || manualCorrections.Count == 0)
        {
            return Array.Empty<XlsxManualCorrection>();
        }

        if (manualCorrections.Count > MaxManualCorrections)
        {
            throw new ArgumentException("Too many manual corrections.", nameof(manualCorrections));
        }

        var range = configuration.Range;
        var firstDataRow = range.StartRow + (configuration.HasHeader ? 1 : 0);
        var coordinates = new HashSet<(int Row, int Column)>();
        var totalCharacters = 0;

        foreach (var correction in manualCorrections)
        {
            if (correction is null
                || correction.Row < firstDataRow
                || correction.Row > range.EndRow
                || correction.Column < range.StartColumn
                || correction.Column > range.EndColumn
                || !coordinates.Add((correction.Row, correction.Column)))
            {
                throw new ArgumentException("Invalid or duplicate correction coordinate.", nameof(manualCorrections));
            }

            totalCharacters += correction.Replacement?.Length ?? 0;

            if (totalCharacters > MaxTotalCorrectionCharacters)
            {
                throw new ArgumentException("Manual corrections exceed the text limit.", nameof(manualCorrections));
            }
        }

        return Array.AsReadOnly(manualCorrections
            .Select(correction => correction!)
            .OrderBy(correction => correction.Row)
            .ThenBy(correction => correction.Column)
            .ToArray());
    }

    public XlsxImportPlan WithValidation(
        int rowCount,
        string validatedSourceSha256)
    {
        if (CorrectionSourceSha256 is not null && CorrectionSourceSha256 != validatedSourceSha256)
        {
            throw new ArgumentException("The workbook changed after correction.");
        }

        return new XlsxImportPlan(
            Configuration,
            Columns,
            rowCount,
            validatedSourceSha256,
            ManualCorrections,
            CorrectionSourceSha256
        );
    }
}
