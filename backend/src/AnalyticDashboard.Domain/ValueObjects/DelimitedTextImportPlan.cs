using System.Text.Json.Serialization;

namespace AnalyticDashboard.Domain.ValueObjects;

public sealed class DelimitedTextImportPlan : IImportPlan
{
    private static readonly HashSet<string> SupportedTypes = new(StringComparer.Ordinal)
    {
        "VARCHAR", "BOOLEAN", "TINYINT", "SMALLINT", "INTEGER", "BIGINT",
        "HUGEINT", "UTINYINT", "USMALLINT", "UINTEGER", "UBIGINT", "UHUGEINT",
        "FLOAT", "DOUBLE", "DATE", "TIME", "TIMESTAMP", "TIMESTAMP_S",
        "TIMESTAMP_MS", "TIMESTAMP_NS", "TIMESTAMP WITH TIME ZONE", "TIMESTAMPTZ"
    };

    public DelimitedTextImportConfiguration Configuration { get; }

    IImportConfiguration IImportPlan.Configuration => Configuration;

    public IReadOnlyList<CsvImportColumn> Columns { get; }

    public int? ValidatedRowCount { get; }

    public CsvRepairOptions RepairOptions { get; }

    public CsvRepairSummary? RepairSummary { get; }

    public string? ValidatedContentSha256 { get; }

    [JsonIgnore]
    public bool PreservesLeadingFeff { get; private init; }

    public IReadOnlyList<CsvManualCorrection> ManualCorrections { get; }

    public IReadOnlyList<CsvFragmentCorrection> FragmentCorrections { get; }

    public const int MaxFragmentCorrections = 1000;

    public const int MaxManualCorrections = 10_000;

    public const int MaxReplacementChars = 16 * 1024;

    public const int MaxTotalReplacementChars = 4 * 1024 * 1024;

    public bool HasSameColumnNamesAs(IImportPlan other)
    {
        return other is DelimitedTextImportPlan plan && Columns.Select(column => column.Name)
            .SequenceEqual(plan.Columns.Select(column => column.Name));
    }

    [JsonConstructor]
    public DelimitedTextImportPlan(
        DelimitedTextImportConfiguration configuration,
        IReadOnlyList<CsvImportColumn> columns,
        int? validatedRowCount = null,
        CsvRepairOptions? repairOptions = null,
        CsvRepairSummary? repairSummary = null,
        string? validatedContentSha256 = null,
        IReadOnlyList<CsvManualCorrection>? manualCorrections = null,
        IReadOnlyList<CsvFragmentCorrection>? fragmentCorrections = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(columns);

        if (columns.Count is < 1 or > 512
            || (configuration.Delimiter is null && columns.Count != 1)
            || ContainsNull(columns)
            || columns.Any(column => string.IsNullOrWhiteSpace(column.Name)
                || column.Name.Contains('\0')
                || !IsSupportedType(column.Type))
            || columns.Select(column => column.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase).Count() != columns.Count)
        {
            throw new ArgumentException("Invalid CSV column schema.", nameof(columns));
        }

        if (configuration.ImportAllColumnsAsText
            && columns.Any(column => column.Type != "VARCHAR"))
        {
            throw new ArgumentException("Text mode requires VARCHAR columns.", nameof(columns));
        }

        if (validatedRowCount is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(validatedRowCount));
        }

        repairOptions ??= new CsvRepairOptions();

        if (repairOptions.SkipRepeatedHeaders && !configuration.HasHeader)
        {
            throw new ArgumentException("Repeated header removal requires a header.", nameof(repairOptions));
        }

        manualCorrections ??= [];

        if (manualCorrections.Count > MaxManualCorrections
            || ContainsNull(manualCorrections)
            || manualCorrections.Any(correction => correction.RecordNumber < 1
                || (configuration.HasHeader && correction.RecordNumber == 1)
                || (correction.Skip ? correction.Replacement is not null
                    : string.IsNullOrEmpty(correction.Replacement)
                        || correction.Replacement.Length > MaxReplacementChars
                        || correction.Replacement.Contains('\0')
                        || correction.Replacement[0] == '\uFEFF'
                        || correction.Replacement[^1] is '\r' or '\n'))
            || manualCorrections.Select(correction => correction.RecordNumber).Distinct().Count()
                != manualCorrections.Count
            || manualCorrections.Sum(correction => (long)(correction.Replacement?.Length ?? 0))
                > MaxTotalReplacementChars)
        {
            throw new ArgumentException("Invalid manual CSV corrections.", nameof(manualCorrections));
        }

        fragmentCorrections ??= [];

        if (fragmentCorrections.Count > MaxFragmentCorrections
            || ContainsNull(fragmentCorrections)
            || ContainsNull(fragmentCorrections.Select(correction => correction.Replacement))
            || fragmentCorrections.Any(correction => correction.Offset < 0
                || string.IsNullOrEmpty(correction.OriginalText)
                || correction.OriginalText.Length > MaxReplacementChars
                || correction.Replacement.Length > MaxReplacementChars
                || correction.Replacement.Contains('\0')
                || (correction.Offset == 0 && correction.Replacement.StartsWith('\uFEFF'))
                || correction.OriginalText == correction.Replacement
                || correction.Offset > long.MaxValue - correction.OriginalText.Length)
            || fragmentCorrections.Sum(correction =>
                (long)correction.OriginalText.Length + correction.Replacement.Length)
                + manualCorrections.Sum(correction => (long)(correction.Replacement?.Length ?? 0))
                > MaxTotalReplacementChars)
        {
            throw new ArgumentException("Invalid CSV fragment corrections.", nameof(fragmentCorrections));
        }

        var orderedFragments = fragmentCorrections.OrderBy(correction => correction.Offset).ToArray();

        for (var index = 1; index < orderedFragments.Length; index++)
        {
            var previous = orderedFragments[index - 1];

            if (previous.Offset + previous.OriginalText.Length > orderedFragments[index].Offset)
            {
                throw new ArgumentException("CSV fragment corrections overlap.", nameof(fragmentCorrections));
            }
        }

        if (validatedRowCount is not null
            && (repairOptions.HasEnabledRules || manualCorrections.Count > 0
                || orderedFragments.Length > 0)
            && repairSummary is null)
        {
            throw new ArgumentException("Validated repair options require a repair summary.", nameof(repairSummary));
        }

        if (repairSummary is not null && (
            validatedRowCount is null
            || repairSummary.PaddedRecordCount < 0
            || repairSummary.TrimmedRecordCount < 0
            || repairSummary.SkippedBlankRecordCount < 0
            || repairSummary.SkippedRepeatedHeaderCount < 0
            || repairSummary.PaddedFieldCount < repairSummary.PaddedRecordCount
            || repairSummary.TrimmedFieldCount < repairSummary.TrimmedRecordCount
            || (repairSummary.PaddedRecordCount == 0 && repairSummary.PaddedFieldCount != 0)
            || (repairSummary.TrimmedRecordCount == 0 && repairSummary.TrimmedFieldCount != 0)
            || repairSummary.FragmentCorrectionCount != orderedFragments.Length
            || repairSummary.ManuallyReplacedRecordCount != manualCorrections.Count(correction => !correction.Skip)
            || repairSummary.ManuallySkippedRecordCount != manualCorrections.Count(correction => correction.Skip)
            || repairSummary.ManuallyReplacedRecordCount > validatedRowCount.Value
            || repairSummary.PaddedRecordCount > validatedRowCount.Value - repairSummary.ManuallyReplacedRecordCount
            || repairSummary.TrimmedRecordCount > validatedRowCount.Value
                - repairSummary.PaddedRecordCount - repairSummary.ManuallyReplacedRecordCount
            || (!repairOptions.PadMissingTrailingFields && repairSummary.PaddedRecordCount != 0)
            || (!repairOptions.TrimExtraEmptyTrailingFields && repairSummary.TrimmedRecordCount != 0)
            || (!repairOptions.SkipBlankRecords && repairSummary.SkippedBlankRecordCount != 0)
            || (!repairOptions.SkipRepeatedHeaders && repairSummary.SkippedRepeatedHeaderCount != 0)))
        {
            throw new ArgumentException("Invalid CSV repair summary.", nameof(repairSummary));
        }

        if (validatedContentSha256 is not null && (validatedRowCount is null
            || validatedContentSha256.Length != 64
            || !validatedContentSha256.All(char.IsAsciiHexDigit)))
        {
            throw new ArgumentException(
                "A SHA-256 digest requires a validated plan.",
                nameof(validatedContentSha256)
            );
        }

        Configuration = configuration;
        Columns = Array.AsReadOnly(columns.ToArray());
        ValidatedRowCount = validatedRowCount;
        RepairOptions = repairOptions;
        RepairSummary = repairSummary;
        ValidatedContentSha256 = validatedContentSha256?.ToUpperInvariant();
        FragmentCorrections = Array.AsReadOnly(orderedFragments);
        ManualCorrections = Array.AsReadOnly(
            manualCorrections.OrderBy(correction => correction.RecordNumber).ToArray()
        );
    }

    public static bool IsSupportedType(string? type)
    {
        return type is not null && SupportedTypes.Contains(type);
    }

    public DelimitedTextImportPlan WithTypes(IReadOnlyList<string>? types)
    {
        if (types is null)
        {
            return new DelimitedTextImportPlan(
                Configuration,
                Columns,
                repairOptions: RepairOptions,
                manualCorrections: ManualCorrections,
                fragmentCorrections: FragmentCorrections
            );
        }

        if (types.Count != Columns.Count)
        {
            throw new ArgumentException("A type is required for every column.", nameof(types));
        }

        var columns = Columns.Select((column, index) => new CsvImportColumn(
            column.Name,
            types[index]
        )).ToArray();

        return new DelimitedTextImportPlan(
            Configuration,
            columns,
            repairOptions: RepairOptions,
            manualCorrections: ManualCorrections,
            fragmentCorrections: FragmentCorrections
        );
    }

    public DelimitedTextImportPlan WithRepairOptions(CsvRepairOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        return new DelimitedTextImportPlan(
            Configuration,
            Columns,
            repairOptions: options,
            manualCorrections: ManualCorrections,
            fragmentCorrections: FragmentCorrections
        );
    }

    public DelimitedTextImportPlan WithManualCorrections(IReadOnlyList<CsvManualCorrection> corrections)
    {
        ArgumentNullException.ThrowIfNull(corrections);

        return new DelimitedTextImportPlan(
            Configuration,
            Columns,
            repairOptions: RepairOptions,
            manualCorrections: corrections,
            fragmentCorrections: FragmentCorrections
        );
    }

    public DelimitedTextImportPlan WithFragmentCorrections(IReadOnlyList<CsvFragmentCorrection> corrections)
    {
        ArgumentNullException.ThrowIfNull(corrections);

        if (ContainsNull(corrections))
        {
            throw new ArgumentException("Invalid CSV fragment corrections.", nameof(corrections));
        }

        return new DelimitedTextImportPlan(
            Configuration,
            Columns,
            repairOptions: RepairOptions,
            manualCorrections: FragmentCorrections.SequenceEqual(
                corrections.OrderBy(correction => correction.Offset)
            ) ? ManualCorrections : null,
            fragmentCorrections: corrections
        );
    }

    public DelimitedTextImportPlan WithValidation(
        int rowCount,
        CsvRepairSummary? repairSummary = null,
        string? validatedContentSha256 = null)
    {
        return new DelimitedTextImportPlan(
            Configuration,
            Columns,
            rowCount,
            RepairOptions,
            repairSummary,
            validatedContentSha256,
            ManualCorrections,
            FragmentCorrections
        )
        {
            PreservesLeadingFeff = true
        };
    }

    private static bool ContainsNull<T>(IEnumerable<T?> items) where T : class
    {
        return items.Any(item => item is null);
    }
}
