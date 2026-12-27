using System.Globalization;

namespace AnalyticDashboard.Infrastructure.Services.Import;

public sealed class XlsxCustomNumberFormat
{
    private readonly Section[] _sections;
    private readonly int _numericSectionCount;
    private readonly bool _conditional;
    private readonly XlsxNumberFormatIssue _parseIssue;

    private XlsxCustomNumberFormat(
        Section[] sections,
        int numericSectionCount,
        bool conditional,
        XlsxNumberFormatIssue parseIssue)
    {
        _sections = sections;
        _numericSectionCount = numericSectionCount;
        _conditional = conditional;
        _parseIssue = parseIssue;
    }

    public static XlsxCustomNumberFormat Parse(string formatCode)
    {
        ArgumentNullException.ThrowIfNull(formatCode);

        if (formatCode.Length == 0)
        {
            return Failed(XlsxNumberFormatIssue.InvalidFormat);
        }

        if (!TrySplitSections(formatCode, out var parts))
        {
            return Failed(XlsxNumberFormatIssue.InvalidFormat);
        }

        var sections = new Section[parts.Count];

        for (var i = 0; i < parts.Count; i++)
        {
            if (!TryParseSection(parts[i], out sections[i]))
            {
                return Failed(XlsxNumberFormatIssue.InvalidFormat);
            }
        }

        var numericCount = Math.Min(3, sections.Length);

        if (sections.Length is 2 or 3 && sections[^1].IsTextSection)
        {
            numericCount--;
        }

        var conditional = false;

        for (var i = 0; i < sections.Length; i++)
        {
            if (sections[i].Condition is null)
            {
                continue;
            }

            if (i >= 2 || i >= numericCount)
            {
                return Failed(XlsxNumberFormatIssue.InvalidFormat);
            }

            conditional = true;
        }

        if (conditional && (sections[0].Condition is null || numericCount == 3 && sections[1].Condition is null))
        {
            return Failed(XlsxNumberFormatIssue.AmbiguousFormat);
        }

        return new XlsxCustomNumberFormat(
            sections,
            numericCount,
            conditional,
            XlsxNumberFormatIssue.None);
    }

    public XlsxNumberFormatClassification Classify(string rawValue)
    {
        if (_parseIssue != XlsxNumberFormatIssue.None)
        {
            return Issue(_parseIssue);
        }

        if (!ExactNumber.TryParse(rawValue, out var number))
        {
            return Issue(XlsxNumberFormatIssue.InvalidNumericValue);
        }

        if (_conditional)
        {
            return ClassifyConditional(rawValue, number);
        }

        var index = _numericSectionCount switch
        {
            1 => 0,
            2 => number.Sign < 0 ? 1 : 0,
            3 => number.Sign switch
            {
                > 0 => 0,
                < 0 => 1,
                _ => 2
            },

            _ => throw new InvalidOperationException(
                "Invalid numeric section count.")
        };

        return _sections[index].Classification;
    }

    private XlsxNumberFormatClassification ClassifyConditional(
        string rawValue,
        ExactNumber number)
    {
        if (!double.TryParse(
                rawValue,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var approximate)
            || !double.IsFinite(approximate))
        {
            return Issue(XlsxNumberFormatIssue.InvalidNumericValue);
        }

        var exactResult = Issue(XlsxNumberFormatIssue.NoMatchingSection);

        var approximateResult = exactResult;

        var exactFound = false;
        var approximateFound = false;

        for (var i = 0; i < _numericSectionCount; i++)
        {
            var section = _sections[i];

            if (!exactFound && (section.Condition is null || section.Condition.Value.Matches(number)))
            {
                exactResult = section.Classification;
                exactFound = true;
            }

            if (!approximateFound && (section.Condition is null || section.Condition.Value.Matches(approximate)))
            {
                approximateResult = section.Classification;
                approximateFound = true;
            }

            if (exactFound && approximateFound)
            {
                break;
            }
        }

        return exactResult == approximateResult
            ? exactResult
            : Issue(XlsxNumberFormatIssue.AmbiguousFormat);
    }

    private static bool TrySplitSections(
        string formatCode,
        out List<string> sections)
    {
        sections = [];
        var start = 0;

        for (var i = 0; i < formatCode.Length; i++)
        {
            var character = formatCode[i];

            if (character is '\\' or '_' or '*')
            {
                if (++i >= formatCode.Length)
                {
                    return false;
                }

                continue;
            }

            if (character is '"' or '[')
            {
                var closing = character == '"' ? '"' : ']';

                i = formatCode.IndexOf(closing, i + 1);

                if (i < 0)
                {
                    return false;
                }

                continue;
            }

            if (character == ']')
            {
                return false;
            }

            if (character != ';')
            {
                continue;
            }

            sections.Add(formatCode[start..i]);

            if (sections.Count >= 4)
            {
                return false;
            }

            start = i + 1;
        }

        sections.Add(formatCode[start..]);

        return true;
    }

    private static bool TryParseSection(
        string text,
        out Section section)
    {
        section = default;

        FormatCondition? condition = null;

        List<TemporalToken> tokens = [];

        var hasNumber = false;
        var hasText = false;
        var unsupported = false;

        for (var i = 0; i < text.Length; i++)
        {
            var character = text[i];
            var symbol = char.ToLowerInvariant(character);

            if (character is '\\' or '_' or '*')
            {
                i++;
                continue;
            }

            if (character == '"')
            {
                i = text.IndexOf('"', i + 1);
                continue;
            }

            if (character == '[')
            {
                var end = text.IndexOf(']', i + 1);
                var tag = text[(i + 1)..end].ToLowerInvariant();

                i = end;

                if (tag.Length == 0)
                {
                    return false;
                }

                if (tag[0] is '<' or '>' or '=')
                {
                    if (condition is not null || !TryParseCondition(tag, out var parsed))
                    {
                        return false;
                    }

                    condition = parsed;
                }
                else if (tag is "h" or "hh" or "m" or "mm" or "s" or "ss")
                {
                    tokens.Add(new TemporalToken(
                        tag[0],
                        tag.Length,
                        true));
                }
                else if (!IsDisplayMetadata(tag))
                {
                    unsupported = true;
                }

                continue;
            }

            var remaining = text.AsSpan(i);

            if (remaining.StartsWith("AM/PM", StringComparison.OrdinalIgnoreCase))
            {
                tokens.Add(new TemporalToken('a', 1, false));
                i += 4;
                continue;
            }

            if (remaining.StartsWith("A/P", StringComparison.OrdinalIgnoreCase))
            {
                tokens.Add(new TemporalToken('a', 1, false));
                i += 2;
                continue;
            }

            if (remaining.StartsWith("General", StringComparison.OrdinalIgnoreCase))
            {
                hasNumber = true;
                i += 6;
                continue;
            }

            if (symbol == 'e'
                && hasNumber
                && i + 2 < text.Length
                && text[i + 1] is '+' or '-'
                && text[i + 2] is '0' or '#' or '?')
            {
                i++;
                continue;
            }

            if (symbol is 'y' or 'd' or 'm' or 'h' or 's')
            {
                var end = i + 1;

                while (end < text.Length && char.ToLowerInvariant(text[end]) == symbol)
                {
                    end++;
                }

                var length = end - i;

                var maxLength = symbol switch
                {
                    'm' => 5,
                    'y' or 'd' => 4,
                    _ => 2
                };

                if (length > maxLength)
                {
                    unsupported = true;
                }

                tokens.Add(new TemporalToken(symbol, length, false));

                i = end - 1;
                continue;
            }

            if (character == '.'
                && tokens.Count > 0
                && tokens[^1].Symbol == 's'
                && text[i - 1] is 's' or 'S' or ']'
                && i + 1 < text.Length
                && text[i + 1] == '0')
            {
                while (i + 1 < text.Length && text[i + 1] == '0')
                {
                    i++;
                }

                continue;
            }

            if (character is '0' or '#' or '?')
            {
                hasNumber = true;
            }
            else if (character == '@')
            {
                hasText = true;
            }
            else if (char.IsLetter(character))
            {
                unsupported = true;
            }
        }

        var classification = ClassifyTokens(
            tokens,
            hasNumber,
            hasText,
            unsupported);

        section = new Section(
            classification,
            condition,
            hasText && !hasNumber && tokens.Count == 0);

        return true;
    }

    private static XlsxNumberFormatClassification ClassifyTokens(
        List<TemporalToken> tokens,
        bool hasNumber,
        bool hasText,
        bool unsupported)
    {
        if (unsupported)
        {
            return Issue(XlsxNumberFormatIssue.UnsupportedFormat);
        }

        var hasDate = false;
        var hasTime = false;
        var hasDuration = false;
        var hasAmPm = false;

        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];

            if (token.Elapsed)
            {
                hasDuration = true;
                hasTime = true;
                continue;
            }

            switch (token.Symbol)
            {
                case 'y':
                case 'd':
                    hasDate = true;
                    break;

                case 'h':
                case 's':
                    hasTime = true;
                    break;

                case 'a':
                    hasAmPm = true;
                    hasTime = true;
                    break;

                case 'm':
                    var isMinute = token.Length <= 2
                        && (i > 0 && tokens[i - 1].Symbol == 'h'
                            || i + 1 < tokens.Count
                                && tokens[i + 1].Symbol == 's');

                    if (isMinute)
                    {
                        hasTime = true;
                    }
                    else
                    {
                        hasDate = true;
                    }

                    break;
            }
        }

        if ((hasDate || hasTime) && (hasNumber || hasText)
            || hasDuration && (hasDate || hasAmPm)
            || hasNumber && hasText)
        {
            return Issue(XlsxNumberFormatIssue.AmbiguousFormat);
        }

        var kind = (hasDuration, hasDate, hasTime, hasText) switch
        {
            (true, _, _, _) => XlsxNumberFormatKind.Duration,
            (_, true, true, _) => XlsxNumberFormatKind.DateTime,
            (_, true, _, _) => XlsxNumberFormatKind.Date,
            (_, _, true, _) => XlsxNumberFormatKind.Time,
            (_, _, _, true) => XlsxNumberFormatKind.Text,
            _ => XlsxNumberFormatKind.Number
        };

        return new XlsxNumberFormatClassification(kind);
    }

    private static bool IsDisplayMetadata(string tag)
    {
        if (tag is "black" or "blue" or "cyan" or "green"
            or "magenta" or "red" or "white" or "yellow")
        {
            return true;
        }

        if (tag.StartsWith("color", StringComparison.Ordinal))
        {
            return int.TryParse(
                tag.AsSpan(5),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var color)
                && color is >= 1 and <= 56;
        }

        return tag.StartsWith('$')
            && tag.Length > 1
            && !tag.EndsWith("-f800", StringComparison.Ordinal)
            && !tag.EndsWith("-f400", StringComparison.Ordinal)
            && !tag.Contains("sysdate", StringComparison.Ordinal)
            && !tag.Contains("systime", StringComparison.Ordinal);
    }

    private static bool TryParseCondition(
        string tag,
        out FormatCondition condition)
    {
        condition = default;

        var operatorLength = tag.StartsWith(">=", StringComparison.Ordinal)
            || tag.StartsWith("<=", StringComparison.Ordinal)
            || tag.StartsWith("<>", StringComparison.Ordinal)
                ? 2
                : 1;

        var operand = tag[operatorLength..];

        if (!ExactNumber.TryParse(operand, out var number)
            || !double.TryParse(
                operand,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var approximate)
            || !double.IsFinite(approximate))
        {
            return false;
        }

        condition = new FormatCondition(
            tag[..operatorLength],
            number,
            approximate);

        return true;
    }

    private static XlsxCustomNumberFormat Failed(XlsxNumberFormatIssue issue)
    {
        return new XlsxCustomNumberFormat([], 0, false, issue);
    }

    private static XlsxNumberFormatClassification Issue(XlsxNumberFormatIssue issue)
    {
        return new XlsxNumberFormatClassification(
            XlsxNumberFormatKind.Unknown,
            issue);
    }

    private readonly record struct TemporalToken(
        char Symbol,
        int Length,
        bool Elapsed);

    private readonly record struct Section(
        XlsxNumberFormatClassification Classification,
        FormatCondition? Condition,
        bool IsTextSection);

    private readonly record struct FormatCondition(
        string Operator,
        ExactNumber Operand,
        double ApproximateOperand)
    {
        public bool Matches(ExactNumber value) =>
            MatchesComparison(value.CompareTo(Operand));

        public bool Matches(double value) =>
            MatchesComparison(value.CompareTo(ApproximateOperand));

        private bool MatchesComparison(int comparison)
        {
            return Operator switch
            {
                "<" => comparison < 0,
                "<=" => comparison <= 0,
                ">" => comparison > 0,
                ">=" => comparison >= 0,
                "=" => comparison == 0,
                "<>" => comparison != 0,
                _ => false
            };
        }
    }
}
