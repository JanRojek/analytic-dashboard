using System.Xml;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal struct XlsxMarkupReader
{
    private const string Compatibility = "http://schemas.openxmlformats.org/markup-compatibility/2006";

    private readonly record struct Alternative(
        int Depth,
        bool Selected,
        XlsxMarkupScope Scope
    );

    private readonly XmlReader _reader;
    private readonly CancellationToken _cancellationToken;
    private readonly int _depth;
    private readonly string _namespace;
    private readonly XlsxMarkupScope _parentScope;

    private Stack<Alternative>? _alternatives;
    private XlsxMarkupScope _currentScope;

    public static XlsxMarkupReader Children(
        XmlReader reader,
        CancellationToken cancellationToken,
        XlsxMarkupScope scope)
    {
        return new XlsxMarkupReader(reader, cancellationToken, scope);
    }

    private XlsxMarkupReader(
        XmlReader reader,
        CancellationToken cancellationToken,
        XlsxMarkupScope scope)
    {
        _reader = reader;
        _cancellationToken = cancellationToken;
        _depth = reader.Depth;
        _namespace = reader.NamespaceURI;
        _parentScope = scope;
        _currentScope = scope;

        reader.Read();
    }

    public readonly XlsxMarkupReader GetEnumerator() => this;

    public readonly (string Name, XlsxMarkupScope Scope) Current =>
        (_reader.LocalName, _currentScope);

    public bool MoveNext()
    {
        while (_reader.Depth > _depth)
        {
            _cancellationToken.ThrowIfCancellationRequested();

            if (_reader.NodeType != XmlNodeType.Element)
            {
                if (_alternatives is { Count: > 0 }
                    && _reader.Depth == _alternatives.Peek().Depth)
                {
                    _alternatives.Pop();
                }

                _reader.Read();
                continue;
            }

            if (_alternatives is { Count: > 0 }
                && _reader.Depth == _alternatives.Peek().Depth + 1)
            {
                ReadBranch();
                continue;
            }

            var parentScope = _alternatives is { Count: > 0 }
                ? _alternatives.Peek().Scope
                : _parentScope;

            var scope = parentScope.Enter(_reader, _namespace);

            if (_reader.NamespaceURI == _namespace)
            {
                _currentScope = scope;
                return true;
            }

            if (_reader.NamespaceURI == Compatibility
                && _reader.LocalName == "AlternateContent")
            {
                if (_reader.IsEmptyElement)
                {
                    _reader.Skip();
                    continue;
                }

                _alternatives ??= new();
                _alternatives.Push(new Alternative(
                    _reader.Depth, false, scope
                ));

                _reader.Read();
                continue;
            }

            if (!scope.IsIgnorable(_reader.NamespaceURI))
            {
                throw new InvalidDataException(
                    $"Unsupported element '{_reader.Name}' "
                    + $"in namespace '{_reader.NamespaceURI}' "
                    + $"in worksheet '{scope.PartPath}'."
                );
            }

            if (scope.RequiresProcessing(
                    _reader.NamespaceURI, _reader.LocalName))
            {
                throw new InvalidDataException(
                    $"Element '{_reader.Name}' in worksheet '{scope.PartPath}' "
                    + "requires unsupported mc:ProcessContent processing."
                );
            }

            _reader.Skip();
        }

        return false;
    }

    private void ReadBranch()
    {
        var alternative = _alternatives!.Peek();

        if (alternative.Selected
            || _reader.NamespaceURI != Compatibility
            || !(_reader.LocalName == "Fallback"
                 || _reader.LocalName == "Choice" && SupportsChoice()))
        {
            _reader.Skip();
            return;
        }

        var scope = alternative.Scope.Enter(_reader, _namespace);

        _alternatives.Pop();
        _alternatives.Push(alternative with
        {
            Selected = true,
            Scope = scope
        });

        _reader.Read();
    }

    private readonly bool SupportsChoice()
    {
        var requires = _reader.GetAttribute("Requires")
            ?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

        if (requires is not { Length: > 0 })
        {
            return false;
        }

        foreach (var prefix in requires)
        {
            if (_reader.LookupNamespace(prefix) != _namespace)
            {
                return false;
            }
        }

        return true;
    }
}
