using System.IO.Compression;
using System.Text;
using System.Xml;

using DocumentFormat.OpenXml.Packaging;

using AnalyticDashboard.Application.Datasets.ImportSessions;

using ICSharpCode.SharpZipLib;
using ICSharpCode.SharpZipLib.Checksum;
using ICSharpCode.SharpZipLib.Zip;
using ZipFile = ICSharpCode.SharpZipLib.Zip.ZipFile;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal sealed class XlsxPackageGuard
{
    private const int MaxEntries = 4096;
    private const long MaxExpandedBytes = 1024L * 1024 * 1024;
    private const long MaxPartBytes = 256L * 1024 * 1024;

    internal const long MaxCharactersInPart = 128L * 1024 * 1024;
    internal const long MaxWorksheetCharacters = 192L * 1024 * 1024;

    private readonly Dictionary<string, long> _parts = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationToken _cancellationToken;

    private XlsxPackageGuard(CancellationToken cancellationToken)
    {
        _cancellationToken = cancellationToken;
    }

    internal static XlsxPackageGuard Validate(Stream source, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (source.Length > ImportSessionLimits.MaxXlsxFileBytes)
        {
            throw new ImportResourceLimitException("XLSX upload", "bytes",
                ImportSessionLimits.MaxXlsxFileBytes, source.Length);
        }

        var count = XlsxZipDirectory.Check(source, MaxEntries, cancellationToken);
        using var archive = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
        if (archive.Entries.Count != count)
        {
            throw new InvalidDataException("Inconsistent XLSX ZIP directory.");
        }

        var guard = new XlsxPackageGuard(cancellationToken);
        CheckDeclaredSizes(archive, MaxEntries, MaxExpandedBytes, MaxPartBytes, cancellationToken);
        guard.CheckContents(source, archive, cancellationToken);
        source.Position = 0;
        return guard;
    }

    internal static void Validate(
        ZipArchive archive,
        int maxEntries,
        long maxExpandedBytes,
        long maxPartBytes,
        CancellationToken cancellationToken)
    {
        CheckDeclaredSizes(
            archive, maxEntries, maxExpandedBytes, maxPartBytes, cancellationToken);
    }

    private static void CheckDeclaredSizes(
        ZipArchive archive,
        int maxEntries,
        long maxExpandedBytes,
        long maxPartBytes,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (archive.Entries.Count > maxEntries)
        {
            throw new ImportResourceLimitException("XLSX ZIP", "entries", maxEntries, archive.Entries.Count);
        }

        var total = 0L;
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CheckSize(entry.Length, total, maxPartBytes, maxExpandedBytes);
            total += entry.Length;
        }
    }

    private static void CheckSize(long part, long previous, long maxPart, long maxTotal)
    {
        if (part < 0)
        {
            throw new InvalidDataException("Invalid XLSX ZIP part length.");
        }

        if (part > maxPart)
        {
            throw new ImportResourceLimitException("XLSX expanded ZIP part", "bytes", maxPart, part);
        }

        if (part > maxTotal - previous)
        {
            throw new ImportResourceLimitException("XLSX expanded ZIP package", "bytes", maxTotal, previous + part);
        }
    }

    private void CheckContents(Stream source, ZipArchive archive, CancellationToken cancellationToken)
    {
        // ZipArchiveEntry.Open truncates output to the advertised length on .NET 10.
        // Verify the actual inflater output before handing the same file to the SDK.
        try
        {
            source.Position = 0;
            using var zip = new ZipFile(source, leaveOpen: true);
            if (zip.Count != archive.Entries.Count)
            {
                throw new InvalidDataException("Inconsistent XLSX ZIP directory.");
            }

            var buffer = new byte[64 * 1024];
            var total = 0L;
            for (var index = 0; index < archive.Entries.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var entry = archive.Entries[index];
                var part = zip[index];
                if (!string.Equals(entry.FullName, part.Name, StringComparison.Ordinal)
                    || part.IsCrypted || part.CompressionMethod is not (CompressionMethod.Stored or CompressionMethod.Deflated)
                    || part.Size != entry.Length || part.CompressedSize != entry.CompressedLength
                    || part.Crc != entry.Crc32)
                {
                    throw new InvalidDataException("Inconsistent or unsupported XLSX ZIP entry.");
                }

                if (!_parts.TryAdd(PartName(entry.FullName), entry.Length))
                {
                    throw new InvalidDataException("Duplicate XLSX ZIP part.");
                }

                using var input = zip.GetInputStream(part);
                var crc = new Crc32();
                var bytes = 0L;
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var remaining = Math.Min(entry.Length - bytes,
                        Math.Min(MaxPartBytes - bytes, MaxExpandedBytes - total - bytes));
                    var read = input.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining + 1));
                    if (read == 0)
                    {
                        break;
                    }

                    bytes += read;
                    CheckSize(bytes, total, MaxPartBytes, MaxExpandedBytes);
                    if (bytes > entry.Length)
                    {
                        throw new InvalidDataException("XLSX ZIP part exceeds its declared length.");
                    }

                    crc.Update(new ArraySegment<byte>(buffer, 0, read));
                }

                if (bytes != entry.Length || crc.Value != entry.Crc32)
                {
                    throw new InvalidDataException("XLSX ZIP part length or checksum does not match.");
                }

                total += bytes;
            }
        }
        catch (Exception exception) when (exception is SharpZipBaseException or EndOfStreamException)
        {
            throw new InvalidDataException("Invalid XLSX ZIP data.", exception);
        }
    }

    private static string PartName(string name)
    {
        var key = Uri.UnescapeDataString(name);
        if (key.Length == 0 || key[0] == '/' || key.Contains("//", StringComparison.Ordinal)
            || name.IndexOfAny([':', '?', '#']) >= 0 || key.IndexOfAny(['\\', '\0']) >= 0
            || key.Count(c => c == '/') != name.Count(c => c == '/')
            || key.Split('/').Any(segment => segment.EndsWith('.')))
        {
            throw new InvalidDataException("Ambiguous XLSX ZIP part name.");
        }

        return key;
    }

    internal void CheckXml(OpenXmlPart part, string? sheet = null, long? metadataLimit = null)
    {
        _cancellationToken.ThrowIfCancellationRequested();

        if (!_parts.TryGetValue(PartName(part.Uri.OriginalString.TrimStart('/')), out var bytes))
        {
            throw new InvalidDataException("Missing XLSX ZIP part.");
        }

        if (metadataLimit is { } max && bytes > max)
        {
            throw new ImportResourceLimitException($"XLSX metadata {part.Uri}", "bytes", max, bytes);
        }

        var limit = sheet is null ? MaxCharactersInPart : MaxWorksheetCharacters;
        if (bytes <= limit)
        {
            return;
        }

        Encoding encoding;
        using (var probe = part.GetStream(FileMode.Open, FileAccess.Read))
        using (var xml = new XmlTextReader(probe) { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null })
        {
            if (!xml.Read() || xml.Encoding is not { } detected)
            {
                throw new InvalidDataException("Missing XLSX XML document.");
            }

            encoding = detected;
        }

        using var stream = part.GetStream(FileMode.Open, FileAccess.Read);
        using var reader = new StreamReader(stream, encoding, detectEncodingFromByteOrderMarks: true);
        var buffer = new char[32 * 1024];
        var length = 0L;

        while (true)
        {
            _cancellationToken.ThrowIfCancellationRequested();

            var read = reader.Read(buffer);

            if (read == 0)
            {
                break;
            }

            length += read;

            if (length > limit)
            {
                throw new ImportResourceLimitException(
                    "XLSX XML", "UTF-16 units", limit, length, sheet
                );
            }
        }
    }
}
