namespace TauTick.MarketData;

/// <summary>Local wall times. An open at or after the close belongs to the previous civil date.</summary>
public sealed record SessionHours(TimeOnly Open, TimeOnly Close);
public sealed record TradingSession(string Calendar, string Version, string TimeZone, DateOnly TradingDate,
    DateTimeOffset StartUtc, DateTimeOffset EndUtc);

/// <summary>Versioned, caller-supplied exchange schedule. A null exception closes the trading date.</summary>
public sealed class ExchangeCalendar
{
    private readonly string name, version;
    private readonly TimeZoneInfo zone;
    private readonly Dictionary<DayOfWeek, SessionHours> week;
    private readonly Dictionary<DateOnly, SessionHours?> exceptions;

    public ExchangeCalendar(string name, string version, TimeZoneInfo zone,
        IReadOnlyDictionary<DayOfWeek, SessionHours> week,
        IReadOnlyDictionary<DateOnly, SessionHours?>? exceptions = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        this.name = name;
        this.version = version;
        this.zone = zone;
        this.week = new(week);
        this.exceptions = exceptions == null ? [] : new(exceptions);
    }

    public TradingSession? Session(DateOnly tradingDate)
    {
        if (!exceptions.TryGetValue(tradingDate, out var hours)) hours = week.GetValueOrDefault(tradingDate.DayOfWeek);
        if (hours == null) return null;
        var openingDate = hours.Open >= hours.Close ? tradingDate.AddDays(-1) : tradingDate;
        var start = Utc(openingDate, hours.Open);
        var end = Utc(tradingDate, hours.Close);
        if (start >= end) throw new InvalidDataException($"Invalid session on {tradingDate}.");
        return new(name, version, zone.Id, tradingDate, start, end);
    }

    private DateTimeOffset Utc(DateOnly date, TimeOnly time)
    {
        var local = date.ToDateTime(time, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(local) || zone.IsAmbiguousTime(local))
            throw new InvalidDataException($"Session boundary {local:O} is skipped or ambiguous in {zone.Id}.");
        return TimeZoneInfo.ConvertTimeToUtc(local, zone);
    }

    public DateOnly? TradingDate(DateTimeOffset instant)
    {
        var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, zone).Date);
        return Sessions(date, date.AddDays(2))
            .SingleOrDefault(s => instant >= s.StartUtc && instant < s.EndUtc)?.TradingDate;
    }

    public IEnumerable<TradingSession> Sessions(DateOnly first, DateOnly endExclusive)
    {
        if (first >= endExclusive) throw new ArgumentException("Expected a nonempty trading date range.");
        DateTimeOffset? previous = Session(first.AddDays(-1))?.EndUtc;
        for (var date = first; date < endExclusive; date = date.AddDays(1))
        {
            if (Session(date) is not { } session) continue;
            if (session.StartUtc < previous) throw new InvalidDataException($"Overlapping sessions on {date}.");
            previous = session.EndUtc;
            yield return session;
        }
    }
}

/// <summary>Switch at the first included trading session on or after EffectiveDate. Prices are unadjusted.</summary>
public sealed record FuturesRoll(DateOnly EffectiveDate, string Symbol, int ContractYear);
public sealed record SessionBar(TradingSession Session, InstrumentIdentity Contract, TimeBarInterval Bar);
public sealed record SessionTrade(TradingSession Session, InstrumentIdentity Contract, PublishedTrade Trade);
