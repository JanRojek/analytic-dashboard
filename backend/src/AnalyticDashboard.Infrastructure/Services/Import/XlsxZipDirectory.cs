using System.Buffers.Binary;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal static class XlsxZipDirectory
{
    // Both ZIP readers allocate their entry collections before exposing Count.
    // Walk the bounded directory first, including when its advertised count is false.
    internal static int Check(Stream source, int maxEntries, CancellationToken cancellationToken)
    {
        const int endSize = 22;
        var tail = new byte[(int)Math.Min(source.Length, endSize + ushort.MaxValue)];
        source.Position = source.Length - tail.Length;
        source.ReadExactly(tail);
        for (var i = tail.Length - endSize; i >= 0; i--)
        {
            var end = tail.AsSpan(i);
            if (BinaryPrimitives.ReadUInt32LittleEndian(end) != 0x06054b50
                || BinaryPrimitives.ReadUInt16LittleEndian(end[20..]) != end.Length - endSize)
            {
                continue;
            }

            var endOffset = source.Length - end.Length;
            if (BinaryPrimitives.ReadUInt32LittleEndian(end[4..]) != 0)
            {
                throw new InvalidDataException("Multi-volume XLSX archives are unsupported.");
            }

            long count = BinaryPrimitives.ReadUInt16LittleEndian(end[10..]);
            long size = BinaryPrimitives.ReadUInt32LittleEndian(end[12..]);
            long offset = BinaryPrimitives.ReadUInt32LittleEndian(end[16..]);
            if (count != BinaryPrimitives.ReadUInt16LittleEndian(end[8..]))
            {
                throw new InvalidDataException("Inconsistent XLSX ZIP entry counts.");
            }

            if (count == ushort.MaxValue || size == uint.MaxValue || offset == uint.MaxValue)
            {
                (count, size, offset, endOffset) = ReadZip64(source, endOffset);
            }

            if (count > maxEntries)
            {
                throw new ImportResourceLimitException("XLSX ZIP", "entries", maxEntries, count);
            }

            if (count < 0 || offset < 0 || size < 0 || offset > endOffset || size != endOffset - offset)
            {
                throw new InvalidDataException("Invalid XLSX ZIP directory bounds.");
            }

            source.Position = offset;
            Span<byte> header = stackalloc byte[46];
            var actual = 0;
            while (source.Position < endOffset)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (endOffset - source.Position < header.Length)
                {
                    throw new InvalidDataException("Truncated XLSX ZIP directory.");
                }

                source.ReadExactly(header);
                if (BinaryPrimitives.ReadUInt32LittleEndian(header) != 0x02014b50)
                {
                    throw new InvalidDataException("Invalid XLSX ZIP directory entry.");
                }

                actual++;
                if (actual > maxEntries)
                {
                    throw new ImportResourceLimitException("XLSX ZIP", "entries", maxEntries, actual);
                }

                var next = source.Position + BinaryPrimitives.ReadUInt16LittleEndian(header[28..])
                    + BinaryPrimitives.ReadUInt16LittleEndian(header[30..])
                    + BinaryPrimitives.ReadUInt16LittleEndian(header[32..]);
                if (next > endOffset)
                {
                    throw new InvalidDataException("Invalid XLSX ZIP directory entry length.");
                }

                CheckLocalHeader(source, header, offset);
                source.Position = next;
            }

            if (actual != count || source.Position != endOffset)
            {
                throw new InvalidDataException("Inconsistent XLSX ZIP directory.");
            }

            source.Position = 0;
            return actual;
        }

        throw new InvalidDataException("Missing XLSX ZIP directory.");
    }

    private static void CheckLocalHeader(Stream source, ReadOnlySpan<byte> central, long directoryStart)
    {
        var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(central[28..]);
        var extraLength = BinaryPrimitives.ReadUInt16LittleEndian(central[30..]);
        var name = new byte[nameLength];
        source.ReadExactly(name);
        long offset = BinaryPrimitives.ReadUInt32LittleEndian(central[42..]);
        if (offset == uint.MaxValue)
        {
            var extra = new byte[extraLength];
            source.ReadExactly(extra);
            offset = ReadZip64Offset(central, extra);
        }

        if (offset < 0 || offset > directoryStart - 30 - nameLength)
        {
            throw new InvalidDataException("Invalid XLSX ZIP local header offset.");
        }

        source.Position = offset;
        Span<byte> local = stackalloc byte[30];
        source.ReadExactly(local);
        if (BinaryPrimitives.ReadUInt32LittleEndian(local) != 0x04034b50
            || !local[6..10].SequenceEqual(central[8..12])
            || BinaryPrimitives.ReadUInt16LittleEndian(local[26..]) != nameLength)
        {
            throw new InvalidDataException("Inconsistent XLSX ZIP local header.");
        }

        var localName = new byte[nameLength];
        source.ReadExactly(localName);
        if (!localName.AsSpan().SequenceEqual(name))
        {
            throw new InvalidDataException("Inconsistent XLSX ZIP entry names.");
        }
    }

    private static long ReadZip64Offset(ReadOnlySpan<byte> central, ReadOnlySpan<byte> extra)
    {
        while (extra.Length >= 4)
        {
            var id = BinaryPrimitives.ReadUInt16LittleEndian(extra);
            var length = BinaryPrimitives.ReadUInt16LittleEndian(extra[2..]);
            if (length > extra.Length - 4)
            {
                break;
            }

            if (id == 1)
            {
                var index = 4;
                if (BinaryPrimitives.ReadUInt32LittleEndian(central[24..]) == uint.MaxValue)
                {
                    index += 8;
                }

                if (BinaryPrimitives.ReadUInt32LittleEndian(central[20..]) == uint.MaxValue)
                {
                    index += 8;
                }

                if (index + 8 <= length + 4)
                {
                    return BinaryPrimitives.ReadInt64LittleEndian(extra[index..]);
                }

                break;
            }

            extra = extra[(4 + length)..];
        }

        throw new InvalidDataException("Missing XLSX ZIP64 local header offset.");
    }

    private static (long Count, long Size, long Offset, long End) ReadZip64(Stream source, long end)
    {
        Span<byte> locator = stackalloc byte[20];
        if (end < locator.Length)
        {
            throw new InvalidDataException("Missing XLSX ZIP64 locator.");
        }

        source.Position = end - locator.Length;
        source.ReadExactly(locator);
        var position = BinaryPrimitives.ReadInt64LittleEndian(locator[8..]);
        if (BinaryPrimitives.ReadUInt32LittleEndian(locator) != 0x07064b50
            || BinaryPrimitives.ReadUInt32LittleEndian(locator[4..]) != 0
            || BinaryPrimitives.ReadUInt32LittleEndian(locator[16..]) != 1
            || position < 0 || position > end - locator.Length - 56)
        {
            throw new InvalidDataException("Invalid XLSX ZIP64 locator.");
        }

        source.Position = position;
        Span<byte> record = stackalloc byte[56];
        source.ReadExactly(record);
        var count = BinaryPrimitives.ReadInt64LittleEndian(record[32..]);
        if (BinaryPrimitives.ReadUInt32LittleEndian(record) != 0x06064b50
            || BinaryPrimitives.ReadInt64LittleEndian(record[4..]) != end - locator.Length - position - 12
            || BinaryPrimitives.ReadUInt64LittleEndian(record[16..]) != 0
            || BinaryPrimitives.ReadInt64LittleEndian(record[24..]) != count)
        {
            throw new InvalidDataException("Invalid XLSX ZIP64 directory.");
        }

        return (count, BinaryPrimitives.ReadInt64LittleEndian(record[40..]),
            BinaryPrimitives.ReadInt64LittleEndian(record[48..]), position);
    }
}
