using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;

using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Data.Serialization;

namespace AnalyticDashboard.Infrastructure.Services.Import;

public sealed record DiagnosticIssue(string Code, int? Column = null, long Count = 1);
public sealed record DiagnosticCell(int Column, string Kind, string? Value, string? SourceKind = null,
    string? OriginalValue = null, string? Interpretation = null, long? WorkingOffset = null,
    long? OriginalOffset = null, int? LexicalLength = null, bool EscapedUtf16 = false,
    bool OriginalEscapedUtf16 = false, bool IsCorrection = false, bool IsExtra = false,
    string? BeforeRepairKind = null, string? BeforeRepairValue = null);
public sealed record DiagnosticRecord(long Row, int FirstColumn, int Width, long? ActualFields,
    DiagnosticIssue[] Issues, string? Raw = null, string? Prepared = null, long? WorkingOffset = null,
    long? OriginalOffset = null, string? Sheet = null, DiagnosticCell[]? Cells = null,
    bool ReliableFields = true, char? Delimiter = null, char? Quote = null, char? Escape = null,
    bool Replaced = false, bool RawTruncated = false, long? RowAfterApprovedSkips = null,
    long? ErrorOffset = null, long? OriginalErrorOffset = null,
    long? RawFieldCount = null);

public sealed record DiagnosticGroup(string Code, long Occurrences, long Records, long Available);

public sealed class DiagnosticIndexStorageException(Exception inner)
    : IOException("Diagnostic record storage is unavailable.", inner);

internal sealed class ImportDiagnosticIndex(string directory, long budget) : IDisposable
{
    private const int EntrySize = 16;
    private static readonly JsonSerializerOptions Json = new()
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };
    private readonly Dictionary<string, Group> _groups = new(StringComparer.Ordinal);
    private FileStream? _payload;
    private FileStream? _rows;
    private long _lastRow;
    internal bool BudgetExceeded { get; private set; }
    internal bool UncertainBoundaries { get; set; }
    internal long? LastCertifiedRow { get; set; }
    internal long? BoundaryOffset { get; set; }
    internal long Bytes { get; private set; }
    internal IReadOnlyList<CsvFragmentCorrection> Corrections { get; set; } = [];

    internal string? SettingsKey { get; private set; }

    private sealed record CellAddress(int Column, long Offset);

    private sealed record StoredRecord(
        DiagnosticRecord Record,
        CellAddress[]? CellAddresses
    );

    internal void Bind(IImportPlan plan)
    {
        using var sha = SHA256.Create();
        using var stream = new CryptoStream(Stream.Null, sha, CryptoStreamMode.Write);
        ImportJsonSerializer.WritePlan(stream, plan);
        stream.FlushFinalBlock();
        SettingsKey = Convert.ToHexString(sha.Hash!);
    }

    internal DiagnosticGroup[] Groups() => _groups.Select(pair =>
        new DiagnosticGroup(pair.Key, pair.Value.Occurrences, pair.Value.Records, pair.Value.Available)).ToArray();

    internal bool CanStoreDetail(long minimumBytes)
    {
        if (minimumBytes > budget - Bytes)
            BudgetExceeded = true;
        return !BudgetExceeded;
    }

    internal void AddSourceIssue(string code)
    {
        GetGroup(code).Occurrences++;
    }

    private Group GetGroup(string code)
    {
        if (!_groups.TryGetValue(code, out var item))
        {
            _groups.Add(code, item = new Group(_groups.Count));
        }
        return item;
    }

    internal void Append(DiagnosticRecord row)
    {
        if (row.Row <= _lastRow || row.Issues.Length == 0)
        {
            throw new InvalidDataException("Expected a distinct affected record in source order.");
        }
        _lastRow = row.Row;
        var codes = row.Issues.GroupBy(i => i.Code).ToArray();
        foreach (var group in codes)
        {
            var item = GetGroup(group.Key);
            item.Records++;
            item.Occurrences += group.Sum(i => i.Count);
        }

        if (BudgetExceeded)
        {
            return;
        }

        try
        {
            WriteRecord(row, codes);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new DiagnosticIndexStorageException(exception);
        }
    }

    private void WriteRecord(
        DiagnosticRecord row,
        IGrouping<string, DiagnosticIssue>[] codes)
    {
        var overhead = EntrySize + (long)sizeof(long) * codes.Length;
        var available = budget - Bytes - overhead;

        if (available <= sizeof(int))
        {
            BudgetExceeded = true;
            return;
        }

        _payload ??= Create("records");
        _rows ??= Create("offsets");

        var start = _payload.Position;
        var limit = start + available;

        long recordOffset;

        try
        {
            CellAddress[]? addresses = null;

            if (row.Cells is { } cells)
            {
                addresses = new CellAddress[cells.Length];

                for (var i = 0; i < cells.Length; i++)
                {
                    var cell = cells[i];

                    addresses[i] = new CellAddress(
                        cell.Column,
                        WriteCell(cell, limit)
                    );
                }
            }

            recordOffset = WriteHeader(
                new StoredRecord(
                    row with { Cells = null },
                    addresses
                ),
                limit
            );
        }
        catch (IndexFullException)
        {
            _payload.SetLength(start);
            _payload.Position = start;

            BudgetExceeded = true;
            return;
        }

        var end = _payload.Position;

        WriteEntry(_rows, row.Row, recordOffset);

        foreach (var group in codes)
        {
            var item = _groups[group.Key];

            item.Index ??= Create($"group-{item.Ordinal}");

            WriteRow(item.Index, row.Row);

            item.Available++;
        }

        Bytes += end - start + overhead;
    }

    private long WriteCell(DiagnosticCell cell, long limit)
    {
        var payload = _payload!;
        var position = payload.Position;

        if (limit - position <= sizeof(int))
        {
            throw new IndexFullException();
        }

        var bytes = JsonSerializer.SerializeToUtf8Bytes(cell, Json);

        if (bytes.Length > limit - position - sizeof(int))
        {
            throw new IndexFullException();
        }

        Span<byte> size = stackalloc byte[sizeof(int)];

        BinaryPrimitives.WriteInt32LittleEndian(size, bytes.Length);

        payload.Write(size);
        payload.Write(bytes);

        return position;
    }

    private long WriteHeader(StoredRecord record, long limit)
    {
        var payload = _payload!;
        var position = payload.Position;

        if (limit - position <= sizeof(int))
        {
            throw new IndexFullException();
        }

        Span<byte> size = stackalloc byte[sizeof(int)];

        size.Clear();

        payload.Write(size);

        using var output = new BoundedOutput(payload, limit);

        JsonSerializer.Serialize(output, record, Json);

        var end = payload.Position;

        payload.Position = position;

        BinaryPrimitives.WriteInt32LittleEndian(
            size,
            checked((int)(end - position - sizeof(int)))
        );

        payload.Write(size);
        payload.Position = end;

        return position;
    }

    private FileStream Create(string name) =>
        new(Path.Combine(directory, name), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
            4096, FileOptions.DeleteOnClose);

    private static void WriteRow(Stream stream, long row)
    {
        Span<byte> data = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64LittleEndian(data, row);
        stream.Write(data);
    }

    private static void WriteEntry(Stream stream, long row, long offset)
    {
        Span<byte> bytes = stackalloc byte[EntrySize];
        BinaryPrimitives.WriteInt64LittleEndian(bytes, row);
        BinaryPrimitives.WriteInt64LittleEndian(bytes[8..], offset);
        stream.Write(bytes);
    }

    internal long[]? Page(string code, int start, int count)
    {
        if (!_groups.TryGetValue(code, out var group))
        {
            return null;
        }
        var result = new long[Math.Min(count, Math.Max(0, group.Available - start))];
        if (result.Length == 0)
        {
            return result;
        }
        var stream = group.Index!;
        stream.Position = (long)start * sizeof(long);
        Span<byte> entry = stackalloc byte[sizeof(long)];
        for (var i = 0; i < result.Length; i++)
        {
            stream.ReadExactly(entry);
            result[i] = BinaryPrimitives.ReadInt64LittleEndian(entry);
        }
        return result;
    }

    internal DiagnosticRecord? Find(
        long row,
        int? column = null,
        int start = 0,
        int count = int.MaxValue)
    {
        if (_rows is null || _payload is null)
        {
            return null;
        }

        long lo = 0;
        long hi = _rows.Length / EntrySize;

        Span<byte> entry = stackalloc byte[EntrySize];

        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;

            _rows.Position = mid * EntrySize;
            _rows.ReadExactly(entry);

            var candidate = BinaryPrimitives.ReadInt64LittleEndian(entry);

            if (candidate == row)
            {
                var offset = BinaryPrimitives.ReadInt64LittleEndian(
                    entry[8..]
                );

                var stored = ReadJson<StoredRecord>(offset);

                if (stored.Record.Row != row)
                {
                    throw new InvalidDataException(
                        "Invalid diagnostic row address."
                    );
                }

                // CSV/TSV: the raw record is parsed by DiagnosticRecordView.
                if (stored.CellAddresses is null)
                {
                    return stored.Record;
                }

                // XLSX: only read the requested cells.
                var first = column ?? (long)stored.Record.FirstColumn + start;
                var end = first + (column.HasValue ? 1 : count);

                var cells = new List<DiagnosticCell>();

                foreach (var address in stored.CellAddresses)
                {
                    if (address.Column < first || address.Column >= end)
                    {
                        continue;
                    }

                    if (address.Offset >= offset)
                    {
                        throw new InvalidDataException(
                            "Invalid diagnostic cell offset."
                        );
                    }

                    var cell = ReadJson<DiagnosticCell>(address.Offset);

                    if (cell.Column != address.Column)
                    {
                        throw new InvalidDataException(
                            "Invalid diagnostic cell address."
                        );
                    }

                    cells.Add(cell);
                }

                return stored.Record with
                {
                    Cells = cells.ToArray()
                };
            }

            if (candidate < row)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return null;
    }

    private T ReadJson<T>(long offset) where T : class
    {
        var payload = _payload!;

        if (offset < 0 || offset > payload.Length - sizeof(int))
        {
            throw new InvalidDataException(
                "Invalid diagnostic record offset."
            );
        }

        Span<byte> size = stackalloc byte[sizeof(int)];

        payload.Position = offset;
        payload.ReadExactly(size);

        var length = BinaryPrimitives.ReadInt32LittleEndian(size);

        if (length <= 0
            || length > budget
            || length > payload.Length - payload.Position)
        {
            throw new InvalidDataException(
                "Invalid diagnostic record length."
            );
        }

        using var input = new BoundedInput(payload, length);

        return JsonSerializer.Deserialize<T>(input, Json)
               ?? throw new InvalidDataException(
                   "Missing diagnostic record."
               );
    }

    public void Dispose()
    {
        foreach (var group in _groups.Values)
        {
            group.Index?.Dispose();
        }
        _rows?.Dispose();
        _payload?.Dispose();
    }

    private sealed class IndexFullException : Exception;

    private sealed class BoundedOutput(FileStream file, long end) : Stream
    {
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (buffer.Length > end - file.Position)
                throw new IndexFullException();
            file.Write(buffer);
        }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => file.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    private sealed class BoundedInput(
        Stream source,
        int length) : Stream
    {
        private int _remaining = length;

        public override int Read(
            byte[] buffer,
            int offset,
            int count)
        {
            return Read(buffer.AsSpan(offset, count));
        }

        public override int Read(Span<byte> buffer)
        {
            if (_remaining == 0 || buffer.IsEmpty)
            {
                return 0;
            }

            var read = source.Read(
                buffer[..Math.Min(buffer.Length, _remaining)]
            );

            if (read == 0)
            {
                throw new EndOfStreamException();
            }

            _remaining -= read;

            return read;
        }

        public override bool CanRead => true;
        public override bool CanWrite => false;
        public override bool CanSeek => false;

        public override long Length =>
            throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() =>
            throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException();

        public override void SetLength(long value) =>
            throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();
    }

    private sealed class Group(int ordinal)
    {
        internal readonly int Ordinal = ordinal;
        internal long Occurrences, Records, Available;
        internal FileStream? Index;
    }
}

