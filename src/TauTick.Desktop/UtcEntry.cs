using System.Globalization;

namespace TauTick.Desktop;

internal static class UtcEntry
{
    public const string Precision = "Times must align to 100 ns. Digits after the seventh decimal place must be zero.";
    public const string Hint = "Enter UTC as yyyy-MM-dd HH:mm:ss. " + Precision;
    private static readonly string[] Formats =
        ["yyyy-MM-dd", "yyyy-MM-dd HH:mmK", "yyyy-MM-dd HH:mm:ssK", "yyyy-MM-dd HH:mm:ss.FFFFFFFK"];

    public static bool TryParse(string? text, out DateTimeOffset value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var input = text.Trim().Replace('T', ' ');
        // A rounded boundary can include a future event or drop an entire tie.
        // Accept a nanosecond spelling only when it represents an exact .NET tick.
        int dot = input.IndexOf('.');
        if (dot >= 0)
        {
            int end = dot + 1;
            while (end < input.Length && char.IsAsciiDigit(input[end])) end++;
            var fraction = input.AsSpan(dot + 1, end - dot - 1);
            if (fraction.Length is < 1 or > 9) return false;
            if (fraction.Length > 7)
            {
                if (fraction[7..].ContainsAnyExcept('0')) return false;
                input = input.Remove(dot + 8, fraction.Length - 7);
            }
        }
        return DateTimeOffset.TryParseExact(input, Formats, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out value)
            && value >= DateTimeOffset.UnixEpoch;
    }
}
