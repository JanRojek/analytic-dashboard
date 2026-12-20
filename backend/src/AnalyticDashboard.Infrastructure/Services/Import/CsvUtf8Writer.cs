using System.Text;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal sealed class CsvUtf8Writer : IDisposable, IAsyncDisposable
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    private readonly StreamWriter _writer;
    private bool _protectFirstCharacter;

    public CsvUtf8Writer(Stream stream, bool protectLeadingFeff, int bufferSize = 1024, bool leaveOpen = false)
    {
        _writer = new StreamWriter(stream, Utf8, bufferSize, leaveOpen);
        _protectFirstCharacter = protectLeadingFeff;
    }

    public bool HasGeneratedPreamble { get; private set; }

    public void Write(char value)
    {
        ProtectFirstCharacter(value);
        _writer.Write(value);
    }

    public void Write(ReadOnlySpan<char> value)
    {
        if (!value.IsEmpty)
        {
            ProtectFirstCharacter(value[0]);
            _writer.Write(value);
        }
    }

    public Task WriteAsync(ReadOnlyMemory<char> value, CancellationToken cancellationToken)
    {
        if (!value.IsEmpty)
        {
            ProtectFirstCharacter(value.Span[0]);
        }

        return _writer.WriteAsync(value, cancellationToken);
    }

    public Task FlushAsync(CancellationToken cancellationToken) => _writer.FlushAsync(cancellationToken);

    public void Dispose() => _writer.Dispose();

    public ValueTask DisposeAsync() => _writer.DisposeAsync();

    private void ProtectFirstCharacter(char value)
    {
        if (!_protectFirstCharacter)
        {
            return;
        }

        _protectFirstCharacter = false;
        if (value == '\uFEFF')
        {
            // Write a real preamble ahead of the first data character for readers that consume a BOM.
            _writer.Write('\uFEFF');
            HasGeneratedPreamble = true;
        }
    }
}
