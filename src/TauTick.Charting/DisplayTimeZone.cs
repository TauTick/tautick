using System.Globalization;

namespace TauTick.Charting;

/// <summary>Presentation only. Resolve the offset at each recorded instant, never at the machine's current time.</summary>
public sealed class DisplayTimeZone
{
    private const string NewYorkId = "America/New_York";
    private readonly TimeZoneInfo rules;

    private DisplayTimeZone(TimeZoneInfo rules, string label) => (this.rules, Label) = (rules, label);

    public static DisplayTimeZone Utc { get; } = new(TimeZoneInfo.Utc, "UTC");
    public static DisplayTimeZone? NewYork { get; } = FindNewYork();

    private static DisplayTimeZone? FindNewYork()
    {
        // Windows can have system rules but no ICU mapping for the IANA identifier.
        if (TimeZoneInfo.TryFindSystemTimeZoneById(NewYorkId, out var zone) ||
            OperatingSystem.IsWindows() && TimeZoneInfo.TryFindSystemTimeZoneById("Eastern Standard Time", out zone))
            return new(zone, "New York");
        return null;
    }

    public static DisplayTimeZone FixedOffset(int minutes)
    {
        if (minutes == 0) return Utc;
        var offset = TimeSpan.FromMinutes(minutes);
        var id = FormattableString.Invariant($"UTC{(minutes < 0 ? "-" : "+")}{offset.Duration():hh\\:mm}");
        return new(TimeZoneInfo.CreateCustomTimeZone(id, offset, id, id), id.Replace('-', '−'));
    }

    public string Id => this == NewYork ? NewYorkId : rules.Id;
    public string Label { get; }
    public string LabelAt(DateTimeOffset instant) =>
        this == NewYork ? (rules.IsDaylightSavingTime(instant) ? "EDT" : "EST") : Label;

    public string Time(DateTimeOffset instant, string format) =>
        TimeZoneInfo.ConvertTime(instant, rules).ToString(format, CultureInfo.InvariantCulture);

    public string Format(DateTimeOffset instant, string format = "yyyy-MM-dd HH:mm:ss.FFFFFFF") =>
        $"{Time(instant, format)} {LabelAt(instant)}";

    public string FormatNanoseconds(ulong nanoseconds)
    {
        if (nanoseconds == ulong.MaxValue) return "Exchange time unavailable";
        var instant = DateTimeOffset.FromUnixTimeSeconds((long)(nanoseconds / 1_000_000_000));
        return FormattableString.Invariant(
            $"{Time(instant, "yyyy-MM-dd HH:mm:ss")}.{nanoseconds % 1_000_000_000:D9} {LabelAt(instant)}");
    }
}
