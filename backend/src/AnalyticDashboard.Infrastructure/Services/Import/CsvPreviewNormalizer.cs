using System.Buffers;
using System.Text;

using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Domain.ValueObjects;

using static AnalyticDashboard.Infrastructure.Services.Import.CsvDialectEvidence;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal static class CsvPreviewNormalizer
{
    private const int BufferSize = 64 * 1024;
    private const int InitialSampleChars = 32 * 1024;
    private const int DialectSampleChars = 256 * 1024;
    private const int ExtendedSampleChars = 2 * DuckDbCsvRecordLimit.Bytes + 4;
    private const int MaxCandidateDelimiters = 24;
    private const int MaxScreenedDelimiters = 128;
    private const int CandidateScreenChars = 4096;

    private static readonly int[] SampleSizes = [InitialSampleChars, DialectSampleChars, 1024 * 1024, ExtendedSampleChars];

    // Conventional settings break ties only when the observed syntax is equivalent.
    private static readonly (char? Quote, char? Escape)[] Quoting =
    [
        ('"', '"'), ('"', '\\'), ('"', null), ('"', '\''),
        ('\'', '\''), ('\'', '\\'), ('\'', null), ('\'', '"'),
        (null, null)
    ];

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly SearchValues<byte> UnquotedSingleColumnBytes =
        SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789 \r\n"u8);
    private static readonly SearchValues<byte> QuotedSingleColumnBytes = SearchValues.Create(
        [.. Enumerable.Range(32, 95)
            .Where(character => character is not ('"' or '\'' or '\\'))
            .Select(character => (byte)character), (byte)'\r', (byte)'\n', (byte)'\t']);

    public static async Task<bool> StartsWithBlankRecordAsync(string path, CancellationToken cancellationToken)
    {
        using var source = OpenUtf8(path);
        var first = new char[1];
        return await source.ReadAsync(first.AsMemory(), cancellationToken) != 0 && first[0] is '\r' or '\n';
    }

    public static async Task<string?> InspectTerminatorAsync(
        string path,
        DelimitedTextImportConfiguration configuration,
        int? maxRecords,
        CancellationToken cancellationToken)
    {
        using var source = OpenUtf8(path);
        string? first = null;
        var mixed = false;
        var records = 0L;

        await CsvStructureInspector.ScanRecordBoundariesAsync(
            source,
            configuration,
            record =>
            {
                if (record.Terminator is { } terminator)
                {
                    first ??= terminator;
                    mixed = terminator != first;
                }

                if (!record.IsBlank)
                {
                    records++;
                }

                return !mixed && records != maxRecords;
            },
            cancellationToken
        );

        return mixed ? null : first ?? "\n";
    }

    public static async Task<(string Path, long Records)?> NormalizeAsync(
        string path,
        string workspace,
        DelimitedTextImportConfiguration configuration,
        CancellationToken cancellationToken,
        int? maxRecords = null)
    {
        using var scanner = OpenUtf8(path);
        using var source = OpenUtf8(path);
        return await CopyAsync(scanner, source, workspace, configuration, cancellationToken, maxRecords);
    }

    public static async Task<(
        string Path,
        long Records,
        DelimitedTextImportConfiguration Configuration,
        long Fields,
        string Terminator
    )?> InferAsync(
        string path,
        string workspace,
        CsvFileEncoding encoding,
        int previewRecords,
        bool hasQuotes,
        List<(DelimitedTextImportConfiguration Configuration, string? Record)> alternatives,
        CancellationToken cancellationToken)
    {
        using var source = OpenUtf8(path);
        var buffer = Array.Empty<char>();
        var read = 0;
        foreach (var size in SampleSizes)
        {
            Array.Resize(ref buffer, size + 1);
            read += await source.ReadBlockAsync(buffer.AsMemory(read), cancellationToken);
            var isPrefix = read > size;
            var sample = new string(buffer, 0, Math.Min(read, size));
            var candidates = await FindCandidatesAsync(
                sample, isPrefix, encoding, size > DialectSampleChars ? previewRecords : null, cancellationToken);

            if (isPrefix && size < ExtendedSampleChars
                && (candidates.Count == 0 || candidates[0].Records < (size == InitialSampleChars || candidates[0].Mixed
                    ? previewRecords
                    : 2)))
            {
                continue;
            }

            return await PreparePreviewAsync(sample, isPrefix, candidates);
        }

        return null;

        async Task<(string Path, long Records, DelimitedTextImportConfiguration Configuration, long Fields, string Terminator)?>
            PreparePreviewAsync(string sample, bool isPrefix, List<DialectCandidate> candidates)
        {
            if (candidates.Count == 0)
            {
                return null;
            }

            var selected = candidates[0];

            // A complete, consistently delimited double-quoted field is positive evidence.
            // Keep competing separators, escapes, quote styles and mixed terminators ambiguous.
            if (selected.UsesQuote && selected.Configuration.Quote == '"' && !selected.Mixed
                && !selected.HasAlternativeQuote && !selected.AmbiguousScalar
                && candidates.All(candidate => candidate.Configuration.Delimiter == selected.Configuration.Delimiter
                    && (candidate.Interpretation == selected.Interpretation
                        || !candidate.UsesQuote && candidate.HasAlternativeQuote)))
            {
                candidates.RemoveAll(candidate => !candidate.UsesQuote);
            }

            if (selected.AmbiguousScalar
                || candidates.Any(candidate => candidate.Interpretation != selected.Interpretation)
                || (!selected.UsesQuote && (selected.HasAlternativeQuote || sample.AsSpan(0, selected.Length).IndexOf('"') >= 0)))
            {
                foreach (var candidate in candidates.DistinctBy(candidate => candidate.Interpretation).Take(4))
                {
                    var configuration = candidate.UsesQuote || !candidate.HasAlternativeQuote ? candidate.Configuration
                        : new DelimitedTextImportConfiguration(candidate.Configuration.Delimiter, encoding, false, null, null, false);
                    alternatives.Add((configuration, null));
                }

                if (selected.AmbiguousScalar)
                {
                    alternatives.Add((new(null, encoding, false, '"', '"', false), null));
                }

                return null;
            }

            // Quote-aware boundaries also avoid DuckDB inferring its newline from inside a quoted field.
            var useSource = !selected.Mixed && !selected.UsesQuote && selected.Records < previewRecords;
            var records = selected.Records;
            var hasUninspectedRecords = isPrefix || selected.Length < sample.Length;
            var needsDialectCheck = selected.Configuration.Delimiter is null
                || hasQuotes && candidates.Count > 1;
            if (hasUninspectedRecords && (useSource || needsDialectCheck
                && await TailRequiresInspectionAsync(path, sample, selected, cancellationToken)))
            {
                using TextReader verificationSource = isPrefix ? OpenUtf8(path) : new StringReader(sample);
                var verifiedRecords = await VerifySampleDialectAsync(
                    verificationSource, selected, useSource, alternatives, cancellationToken);
                if (verifiedRecords is null)
                {
                    return null;
                }

                if (useSource)
                {
                    records = verifiedRecords.Value;
                }
            }

            if (useSource)
            {
                if (selected.Terminator == "\r\n")
                {
                    var prepared = await NormalizeAsync(
                        path, workspace, selected.Configuration, cancellationToken, previewRecords);
                    return prepared is { } normalizedSource
                        ? (normalizedSource.Path, normalizedSource.Records, selected.Configuration, selected.Fields, "\n")
                        : null;
                }

                return (path, records, selected.Configuration, selected.Fields, selected.Terminator ?? "\n");
            }

            var completeRecords = sample[..selected.Length];
            using var sampleScanner = new StringReader(completeRecords);
            using var sampleSource = new StringReader(completeRecords);
            var normalized = await CopyAsync(
                sampleScanner, sampleSource, workspace, selected.Configuration, cancellationToken);
            return normalized is { } result
                ? (result.Path, result.Records, selected.Configuration, selected.Fields, "\n")
                : null;
        }
    }

    private static async Task<List<DialectCandidate>> FindCandidatesAsync(
        string sample,
        bool isPrefix,
        CsvFileEncoding encoding,
        int? maxRecords,
        CancellationToken cancellationToken)
    {
        var delimiters = sample.Where(IsCandidateDelimiter).Distinct().Take(MaxCandidateDelimiters + 1).ToArray();
        var candidates = new List<DialectCandidate>();
        var screened = delimiters.Length > MaxCandidateDelimiters;
        var possibleRagged = false;
        var possibleQuotedRagged = false;

        if (screened)
        {
            var first = sample.AsSpan().TrimStart("\r\n");
            var terminator = first.IndexOfAny('\r', '\n');
            if (terminator >= 0 && first[..terminator].IndexOfAny('"', '\'') < 0)
            {
                // Every consistent multicolumn interpretation must split this complete, unquoted record.
                delimiters = GetScreenDelimiters(first[..terminator]);
            }
            else
            {
                delimiters = GetScreenDelimiters(sample);
            }

            if (delimiters.Length > MaxScreenedDelimiters)
            {
                return candidates;
            }

            var screenLength = Math.Min(sample.Length, CandidateScreenChars);
            var screen = sample[..screenLength];
            var shortlist = new List<char>();
            foreach (var delimiter in delimiters)
            {
                foreach (var (quote, escape) in Quoting)
                {
                    if (delimiter == quote || delimiter == escape)
                    {
                        continue;
                    }

                    var hint = await InspectSampleAsync(
                        screen, isPrefix || screenLength < sample.Length,
                        new(delimiter, encoding, false, quote, escape, false), cancellationToken, maxRecords: 2);
                    if (hint is { Records: 0 } or { Fields: > 1, Consistent: true })
                    {
                        shortlist.Add(delimiter);
                        break;
                    }
                }

                if (shortlist.Count > MaxCandidateDelimiters)
                {
                    return candidates;
                }
            }

            delimiters = shortlist.ToArray();
        }

        foreach (var delimiter in delimiters)
        {
            foreach (var (quote, escape) in Quoting)
            {
                if (delimiter == quote || delimiter == escape)
                {
                    continue;
                }

                var candidate = await InspectSampleAsync(
                    sample, isPrefix, new(delimiter, encoding, false, quote, escape, false), cancellationToken, maxRecords);
                if (candidate is { Fields: > 1, Consistent: true })
                {
                    if (delimiter != ' ' || candidate.UsesQuote)
                    {
                        candidates.Add(candidate);
                    }
                    else
                    {
                        // A space between ordinary words is not evidence of a field boundary.
                        possibleRagged = true;
                    }
                }
                else if (candidate is { SplitRecords: > 0 } uneven)
                {
                    possibleQuotedRagged |= uneven.UsesQuote;
                    possibleRagged |= delimiter != ' ' && (uneven.Fields > 1 || uneven.SplitRecords > 1);
                }
            }
        }

        if (candidates.Count == 0 && !possibleQuotedRagged)
        {
            foreach (var (quote, escape) in Quoting)
            {
                var candidate = await InspectSampleAsync(
                    sample, isPrefix, new(null, encoding, false, quote, escape, false), cancellationToken,
                    maxRecords, checkDelimiter: true);
                if (candidate is { Fields: 1, Records: > 0 } && (candidate.UsesQuote || !possibleRagged)
                    && !candidate.HasConflictingDelimiter
                    && (!screened || candidate.UsesQuote && !candidate.HasAlternativeQuote))
                {
                    candidates.Add(candidate);
                }
            }

            // For a single column, complete quoted records are evidence of the CSV quote syntax.
            if (candidates.Any(candidate => candidate.UsesQuote))
            {
                candidates.RemoveAll(candidate => !candidate.UsesQuote);
            }
        }

        return candidates;
    }

    private static char[] GetScreenDelimiters(ReadOnlySpan<char> sample)
    {
        var delimiters = new HashSet<char>();
        foreach (var character in sample)
        {
            if (IsCandidateDelimiter(character) && delimiters.Add(character) && delimiters.Count > MaxScreenedDelimiters)
            {
                break;
            }
        }

        return delimiters.ToArray();
    }

    private static async Task<DialectCandidate?> InspectSampleAsync(
        string sample,
        bool isPrefix,
        DelimitedTextImportConfiguration configuration,
        CancellationToken cancellationToken,
        int? maxRecords = null,
        bool checkDelimiter = false)
    {
        using var scanner = new StringReader(sample);
        var fields = 0L;
        var records = 0L;
        var length = 0;
        var usesQuote = false;
        var usesEscape = false;
        var consistent = true;
        var mixed = false;
        var alternativeQuote = false;
        var conflictingDelimiter = false;
        var scalarSplits = 0L;
        var otherSplits = 0L;
        var textualHeader = false;
        string? first = null;

        var result = await CsvStructureInspector.ScanRecordBoundariesAsync(
            scanner,
            configuration,
            record =>
            {
                if (!record.IsBlank)
                {
                    if (record.FieldCount > 1)
                    {
                        if (IsScalarValue(sample.AsSpan(length, (int)record.ContentLength), configuration.Delimiter))
                        {
                            scalarSplits++;
                        }
                        else
                        {
                            otherSplits++;
                        }
                    }

                    if (records++ == 0)
                    {
                        fields = record.FieldCount;
                        if (fields == 1 && configuration.Delimiter is ':' or '+' or '-' or '/' or '.' or ',')
                        {
                            var value = sample.AsSpan(length, (int)record.ContentLength);
                            textualHeader = !IsScalarValue(value, configuration.Delimiter) && ContainsLetter(value);
                        }
                    }
                    else
                    {
                        consistent &= fields == record.FieldCount;
                    }
                }

                length += (int)record.ContentLength + (record.Terminator?.Length ?? 0);
                usesQuote |= record.UsesQuote;
                usesEscape |= record.UsesEscape;
                alternativeQuote |= record.HasAlternativeQuote;
                conflictingDelimiter |= record.HasConflictingDelimiter;
                if (record.Terminator is { } terminator)
                {
                    first ??= terminator;
                    mixed |= first != terminator;
                }

                return !conflictingDelimiter && records != maxRecords
                    && (consistent || (otherSplits < 2 && (fields == 1 || otherSplits == 0)));
            },
            cancellationToken,
            isPrefix: isPrefix,
            checkQuote: true,
            checkDelimiter: checkDelimiter
        );

        var scalarOnly = scalarSplits > 0 && otherSplits == 0;
        if (scalarOnly && textualHeader)
        {
            fields = 1;
            consistent = true;
        }

        return result != CsvBoundaryScanResult.UncertainBoundary
            && (records > 0 || result == CsvBoundaryScanResult.EndOfSample && maxRecords.HasValue)
            ? new(configuration, fields, records, length, usesQuote, usesEscape,
                consistent, mixed, textualHeader && scalarOnly ? 0 : scalarSplits + otherSplits,
                alternativeQuote, scalarOnly && !textualHeader, conflictingDelimiter, first)
            : null;
    }

    private static async Task<bool> TailRequiresInspectionAsync(
        string path,
        string sample,
        DialectCandidate selected,
        CancellationToken cancellationToken)
    {
        // The tail starts just after the last inspected record, including any UTF-8 preamble.
        await using var source = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var buffer = new byte[BufferSize + 1];
        var preamble = Encoding.UTF8.Preamble.Length;
        var prefixBytes = await source.ReadAtLeastAsync(
            buffer.AsMemory(0, preamble), preamble, throwOnEndOfStream: false, cancellationToken);
        var bomBytes = prefixBytes == preamble && buffer.AsSpan(0, preamble).SequenceEqual(Encoding.UTF8.Preamble)
            ? preamble
            : 0;
        source.Position = bomBytes + StrictUtf8.GetByteCount(sample.AsSpan(0, selected.Length));
        buffer[0] = 0;

        if (selected.Configuration.Delimiter is null)
        {
            return await SingleColumnTailRequiresInspectionAsync(
                source, buffer, selected.UsesQuote ? selected.Configuration.Quote : null, cancellationToken);
        }

        var quote = (byte)(selected.Configuration.Quote ?? '\0');
        var alternate = quote == (byte)'"' ? (byte)'\'' : (byte)'"';
        var doubledQuote = new[] { quote, quote };
        int read;

        while ((read = await source.ReadAsync(buffer.AsMemory(1), cancellationToken)) > 0)
        {
            var chunk = buffer.AsSpan(0, read + 1);
            if ((!selected.UsesQuote && chunk.IndexOfAny((byte)'"', (byte)'\'') >= 0)
                || (selected.UsesQuote && (chunk.IndexOfAny(alternate, (byte)'\\') >= 0
                    || chunk.IndexOf(doubledQuote) >= 0)))
            {
                return true;
            }

            buffer[0] = chunk[^1];
        }

        return false;
    }

    private static async Task<bool> SingleColumnTailRequiresInspectionAsync(
        Stream source,
        byte[] buffer,
        char? observedQuote,
        CancellationToken cancellationToken)
    {
        // Only plain ASCII and complete quoted fields without escapes can bypass the lexer.
        var atRecordStart = true;
        var quoted = false;
        var needsTerminator = false;
        int read;

        while ((read = await source.ReadAsync(buffer.AsMemory(), cancellationToken)) > 0)
        {
            var chunk = buffer.AsSpan(0, read);
            while (!chunk.IsEmpty)
            {
                if (needsTerminator)
                {
                    if (chunk[0] is not ((byte)'\r' or (byte)'\n'))
                    {
                        return true;
                    }

                    needsTerminator = false;
                    atRecordStart = true;
                }

                var special = chunk.IndexOfAnyExcept(quoted ? QuotedSingleColumnBytes : UnquotedSingleColumnBytes);
                if (special < 0)
                {
                    atRecordStart = chunk[^1] is (byte)'\r' or (byte)'\n';
                    break;
                }

                if (chunk[special] != observedQuote
                    || (!quoted && !(special == 0 ? atRecordStart : chunk[special - 1] is (byte)'\r' or (byte)'\n')))
                {
                    return true;
                }

                quoted = !quoted;
                needsTerminator = !quoted;
                chunk = chunk[(special + 1)..];
            }
        }

        return quoted;
    }

    private static async Task<long?> VerifySampleDialectAsync(
        TextReader source,
        DialectCandidate sample,
        bool requireUniformTerminators,
        List<(DelimitedTextImportConfiguration Configuration, string? Record)> alternatives,
        CancellationToken cancellationToken)
    {
        long offset = 0;
        long records = 0;
        string? firstTerminator = null;
        var standard = sample.Configuration.Delimiter is not null
            && sample.Configuration is { Quote: '"', Escape: '"' };
        var usesQuote = sample.UsesQuote;
        var result = await CsvStructureInspector.ScanRecordBoundariesAsync(
            source,
            sample.Configuration,
            record =>
            {
                var inSample = offset < sample.Length;
                offset += record.ContentLength + (record.Terminator?.Length ?? 0);
                if (!record.IsBlank)
                {
                    records++;
                }

                if (requireUniformTerminators && record.Terminator is { } terminator)
                {
                    firstTerminator ??= terminator;
                    if (firstTerminator != terminator)
                    {
                        return false;
                    }
                }

                if (!inSample && record.AlternativeEscape is { } escape)
                {
                    alternatives.Add((sample.Configuration, record.AmbiguousRecord));
                    alternatives.Add((new(sample.Configuration.Delimiter, sample.Configuration.Encoding, false,
                        sample.Configuration.Quote, escape, false), record.AmbiguousRecord));
                    return false;
                }

                // A late doubled quote is valid CSV syntax. A competing escape, such as
                // two backslashes inside a quoted field, still requires a decision.
                usesQuote |= record.UsesQuote;
                return inSample || (record.IsBlank || record.FieldCount == sample.Fields)
                    && (!record.HasAlternativeQuote || standard && usesQuote)
                    && !record.HasConflictingDelimiter
                    && (standard || sample.UsesQuote || !record.UsesQuote)
                    && (standard || sample.UsesEscape || !record.UsesEscape);
            },
            cancellationToken,
            checkQuote: !sample.UsesQuote,
            checkEscape: !sample.UsesEscape,
            checkDelimiter: sample.Configuration.Delimiter is null
        );
        return result == CsvBoundaryScanResult.EndOfSource ? records : null;
    }

    private sealed record DialectCandidate(
        DelimitedTextImportConfiguration Configuration,
        long Fields,
        long Records,
        int Length,
        bool UsesQuote,
        bool UsesEscape,
        bool Consistent,
        bool Mixed,
        long SplitRecords,
        bool HasAlternativeQuote,
        bool AmbiguousScalar,
        bool HasConflictingDelimiter,
        string? Terminator)
    {
        public (char? Delimiter, char? Quote, char? Escape) Interpretation =>
            (Configuration.Delimiter, UsesQuote ? Configuration.Quote : null, UsesEscape ? Configuration.Escape : null);
    }

    private static StreamReader OpenUtf8(string path) =>
        new(path, new UTF8Encoding(true, true), detectEncodingFromByteOrderMarks: false, bufferSize: BufferSize);

    private static async Task<(string Path, long Records)?> CopyAsync(
        TextReader scanner,
        TextReader source,
        string workspace,
        DelimitedTextImportConfiguration configuration,
        CancellationToken cancellationToken,
        int? maxRecords = null)
    {
        var path = Path.Combine(workspace, "preview-normalized.csv");
        using var file = File.Create(path, BufferSize);
        using var writer = new CsvUtf8Writer(file, protectLeadingFeff: true, BufferSize);
        var buffer = new char[BufferSize];
        var records = 0L;
        var complete = await CsvStructureInspector.ScanRecordBoundariesAsync(
            scanner,
            configuration,
            record =>
            {
                cancellationToken.ThrowIfCancellationRequested();

                var remaining = record.ContentLength;
                while (remaining > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var read = source.Read(buffer, 0, (int)Math.Min(remaining, buffer.Length));
                    if (read == 0)
                    {
                        throw SourceMismatch();
                    }

                    writer.Write(buffer.AsSpan(0, read));
                    remaining -= read;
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

                    writer.Write('\n');
                }

                if (!record.IsBlank)
                {
                    records++;
                }

                return records != maxRecords;
            },
            cancellationToken
        );

        var reachedLimit = complete == CsvBoundaryScanResult.Stopped && records == maxRecords;
        if (!reachedLimit && complete != CsvBoundaryScanResult.EndOfSource)
        {
            return null;
        }

        if (!reachedLimit && source.Peek() != -1)
        {
            throw SourceMismatch();
        }

        await writer.FlushAsync(cancellationToken);
        return (path, records);
    }

    private static CsvPreviewException SourceMismatch() => new(
        CsvPreviewFailure.InvalidCsv, "The source did not match its inspected record boundaries.");
}
