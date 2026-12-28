using System.Xml;

namespace AnalyticDashboard.Infrastructure.Services.Import;

internal sealed class XlsxMarkupScope
{
    private const string Compatibility = "http://schemas.openxmlformats.org/markup-compatibility/2006";

    public string PartPath { get; }

    public static XlsxMarkupScope ForWorksheet(string partPath)
    {
        return new XlsxMarkupScope(null, [], [], partPath);
    }

    private readonly XlsxMarkupScope? _parent;
    private readonly string[] _ignorableNamespaces;
    private readonly (string Namespace, string Name)[] _processContentElements;

    private XlsxMarkupScope(
        XlsxMarkupScope? parent,
        string[] ignorableNamespaces,
        (string Namespace, string Name)[] processContentElements,
        string partPath)
    {
        _parent = parent;
        _ignorableNamespaces = ignorableNamespaces;
        _processContentElements = processContentElements;
        PartPath = partPath;
    }

    public XlsxMarkupScope Enter(
        XmlReader reader,
        string worksheetNamespace)
    {
        var mustUnderstand = reader.GetAttribute(
            "MustUnderstand", Compatibility);

        foreach (var prefix in Split(mustUnderstand))
        {
            var ns = ResolveNamespace(reader, prefix);

            if (ns != worksheetNamespace)
            {
                throw new InvalidDataException(
                    $"Unsupported required namespace '{ns}' "
                    + $"on element '{reader.Name}' (mc:MustUnderstand)."
                );
            }
        }

        var ignorable = reader.GetAttribute("Ignorable", Compatibility);
        var processContent = reader.GetAttribute("ProcessContent", Compatibility);

        if (string.IsNullOrWhiteSpace(ignorable)
            && string.IsNullOrWhiteSpace(processContent))
        {
            return this;
        }

        return new XlsxMarkupScope(
            this,
            Split(ignorable)
                .Select(prefix => ResolveNamespace(reader, prefix))
                .ToArray(),
            Split(processContent)
                .Select(name => ResolveElementName(reader, name))
                .ToArray(),
            PartPath
        );
    }

    public bool IsIgnorable(string namespaceUri)
    {
        return _ignorableNamespaces.Contains(
                   namespaceUri, StringComparer.Ordinal)
               || _parent?.IsIgnorable(namespaceUri) == true;
    }

    public bool RequiresProcessing(string namespaceUri, string localName)
    {
        return _processContentElements.Any(element =>
                   element.Namespace == namespaceUri
                   && (element.Name == localName || element.Name == "*"))
               || _parent?.RequiresProcessing(namespaceUri, localName) == true;
    }

    private static string[] Split(string? value)
    {
        return value?.Split(
            (char[]?)null, StringSplitOptions.RemoveEmptyEntries
        ) ?? [];
    }

    private static string ResolveNamespace(XmlReader reader, string prefix)
    {
        return reader.LookupNamespace(prefix)
            ?? throw new InvalidDataException(
                $"Undefined markup compatibility namespace prefix '{prefix}'."
            );
    }

    private static (string Namespace, string Name) ResolveElementName(
        XmlReader reader,
        string qualifiedName)
    {
        var separator = qualifiedName.IndexOf(':');

        if (separator <= 0 || separator == qualifiedName.Length - 1)
        {
            throw new InvalidDataException(
                $"Invalid mc:ProcessContent element name '{qualifiedName}'."
            );
        }

        var prefix = qualifiedName[..separator];
        var localName = qualifiedName[(separator + 1)..];

        if (localName != "*")
        {
            XmlConvert.VerifyNCName(localName);
        }

        return (ResolveNamespace(reader, prefix), localName);
    }
}
