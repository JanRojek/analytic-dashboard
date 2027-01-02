using System.Security.Cryptography;
using System.Text;

namespace AnalyticDashboard.Domain.ValueObjects;

public static class DelimitedPlanFingerprint
{
    public const int CurrentVersion = 1;

    // V1 uses BinaryWriter's little-endian primitives and length-prefixed UTF-8.
    // Keep this field order fixed, independently of JSONB and serialization options.
    public static int VersionFor(DelimitedTextImportPlan plan) =>
        plan.ManualCorrections.Any(c => c.OriginalCells is not null) ? 3
            : plan.CorrectionSourceSha256 is not null ? 2 : CurrentVersion;

    public static string Compute(DelimitedTextImportPlan plan) => Compute(plan, VersionFor(plan));

    public static string Compute(DelimitedTextImportPlan plan, int version)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (version != VersionFor(plan))
        {
            throw new ArgumentOutOfRangeException(nameof(version));
        }

        if (plan.ValidatedRowCount is not { } rows || plan.ValidatedContentSha256 is not { } digest)
        {
            throw new ArgumentException("A validated plan with a source digest is required.", nameof(plan));
        }

        using var hash = SHA256.Create();
        using var stream = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write);
        using var writer = new BinaryWriter(stream, new UTF8Encoding(false, true));
        writer.Write("aperture/delimited-plan");
        writer.Write(version);
        var configuration = plan.Configuration;
        writer.Write((int?)configuration.Delimiter ?? -1);
        writer.Write((int)configuration.Encoding);
        writer.Write(configuration.HasHeader);
        writer.Write((int?)configuration.Quote ?? -1);
        writer.Write((int?)configuration.Escape ?? -1);
        writer.Write(configuration.ImportAllColumnsAsText);
        writer.Write(configuration.SkipLeadingLines);

        writer.Write(plan.Columns.Count);
        foreach (var column in plan.Columns)
        {
            writer.Write(column.Name);
            writer.Write(column.Type);
            WriteNullable(writer, column.DateFormat);
        }

        var options = plan.RepairOptions;
        writer.Write(options.PadMissingTrailingFields);
        writer.Write(options.TrimExtraEmptyTrailingFields);
        writer.Write(options.SkipBlankRecords);
        writer.Write(options.SkipRepeatedHeaders);

        writer.Write(plan.FragmentCorrections.Count);
        foreach (var correction in plan.FragmentCorrections)
        {
            writer.Write(correction.Offset);
            writer.Write(correction.OriginalText);
            writer.Write(correction.Replacement);
        }

        writer.Write(plan.ManualCorrections.Count);
        foreach (var correction in plan.ManualCorrections)
        {
            writer.Write(correction.RecordNumber);
            writer.Write(correction.Skip);
            WriteNullable(writer, correction.Replacement);
            if (version >= 2)
            {
                WriteNullable(writer, correction.OriginalRecordSha256);
            }

            if (version == 3)
            {
                writer.Write(correction.HasRecordReplacement);
                writer.Write(correction.OriginalCells?.Count ?? 0);
                foreach (var cell in correction.OriginalCells ?? [])
                {
                    writer.Write(cell.Column);
                    writer.Write(cell.Lexeme);
                }
            }
        }

        if (version >= 2)
        {
            writer.Write(plan.CorrectionSourceSha256!);
        }
        writer.Write(rows);
        writer.Write(digest);
        writer.Write(plan.PreservesLeadingFeff);
        writer.Write(plan.RepairSummary is not null);
        if (plan.RepairSummary is { } summary)
        {
            writer.Write(summary.PaddedRecordCount);
            writer.Write(summary.PaddedFieldCount);
            writer.Write(summary.TrimmedRecordCount);
            writer.Write(summary.TrimmedFieldCount);
            writer.Write(summary.SkippedBlankRecordCount);
            writer.Write(summary.SkippedRepeatedHeaderCount);
            writer.Write(summary.ManuallyReplacedRecordCount);
            writer.Write(summary.ManuallySkippedRecordCount);
            writer.Write(summary.FragmentCorrectionCount);
        }

        writer.Flush();
        stream.FlushFinalBlock();
        return Convert.ToHexString(hash.Hash!);
    }

    private static void WriteNullable(BinaryWriter writer, string? value)
    {
        writer.Write(value is not null);
        if (value is not null)
        {
            writer.Write(value);
        }
    }
}
