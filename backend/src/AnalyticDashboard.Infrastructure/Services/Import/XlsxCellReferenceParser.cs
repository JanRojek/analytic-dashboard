using System.Globalization;
using AnalyticDashboard.Domain.ValueObjects;

namespace AnalyticDashboard.Infrastructure.Services.Import;

public static class XlsxCellReferenceParser
{
    public static (int Row, int Column) Parse(string? reference)
    {
        if (string.IsNullOrEmpty(reference))
        {
            throw new InvalidDataException("Reference is null or empty.");
        }

        var span = reference.AsSpan();
        var firstDigitIndex = span.IndexOfAnyInRange('0', '9');

        if (firstDigitIndex <= 0)
        {
            throw new InvalidDataException("Invalid cell reference.");
        }

        var columnLetters = span[..firstDigitIndex];
        var rowDigits = span[firstDigitIndex..];

        if (columnLetters.Length > 3
            || rowDigits.IndexOfAnyExceptInRange('0', '9') >= 0)
        {
            throw new InvalidDataException("Invalid cell reference.");
        }

        var columnNumber = 0;

        foreach (var letter in columnLetters)
        {
            if (!char.IsAsciiLetter(letter))
            {
                throw new InvalidDataException("Invalid cell reference.");
            }

            columnNumber = columnNumber * 26 + char.ToUpperInvariant(letter) - 'A' + 1;
        }

        if (!int.TryParse(rowDigits, NumberStyles.None, CultureInfo.InvariantCulture, out var row)
            || row < 1)
        {
            throw new InvalidDataException("Invalid cell reference.");
        }

        if (row > XlsxCellRange.MaxRows)
        {
            throw new InvalidDataException("Row index out of range.");
        }

        if (columnNumber > XlsxCellRange.MaxColumns)
        {
            throw new InvalidDataException("Column index out of range.");
        }

        return (row, columnNumber);
    }
}
