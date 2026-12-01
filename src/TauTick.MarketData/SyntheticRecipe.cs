namespace TauTick.MarketData;

/// <summary>Versioned inputs for independently reproducible UTC days of invented market activity.</summary>
public sealed record SyntheticRecipe
{
    public const int CurrentVersion = 1;
    public const int DefaultSeed = 34;
    public const string Symbol = "SYN-GEN";
    public const uint InstrumentId = 1;
    public const long TickNanos = 250_000_000;
    internal const ulong NanosecondsPerDay = 86_400_000_000_000;
    internal static readonly DateOnly Epoch = new(1970, 1, 1);
    // Both midnights of an included day must fit in unsigned Unix nanoseconds.
    private static readonly DateOnly LastSupportedDay = Epoch.AddDays((int)(ulong.MaxValue / NanosecondsPerDay) - 1);

    public int GeneratorVersion { get; }
    public int Seed { get; }
    public string Instrument { get; }
    public DateOnly FirstDay { get; }
    public DateOnly LastDay { get; }

    public SyntheticRecipe(int generatorVersion, int seed, string instrument, DateOnly firstDay, DateOnly lastDay)
    {
        if (generatorVersion != CurrentVersion)
            throw new ArgumentException($"Unsupported synthetic generator version {generatorVersion}. Expected version {CurrentVersion}.");
        if (instrument != Symbol)
            throw new ArgumentException($"Expected synthetic instrument {Symbol}.");
        if (lastDay < firstDay)
            throw new ArgumentException("The last UTC day must be on or after the first UTC day.");
        if (firstDay < Epoch || lastDay > LastSupportedDay)
            throw new ArgumentException(FormattableString.Invariant($"Choose UTC dates from {Epoch:yyyy-MM-dd} through {LastSupportedDay:yyyy-MM-dd}."));
        (GeneratorVersion, Seed, Instrument, FirstDay, LastDay) = (generatorVersion, seed, instrument, firstDay, lastDay);
    }

    public static SyntheticRecipe Create(DateOnly firstDay, DateOnly lastDay, int seed = DefaultSeed) =>
        new(CurrentVersion, seed, Symbol, firstDay, lastDay);

    public string DayRevision(DateOnly date)
    {
        RequireIncluded(date);
        return FormattableString.Invariant($"synthetic-v{GeneratorVersion}/{Instrument}/{Seed}/{date:yyyy-MM-dd}");
    }

    public IOrderBookSource OpenDay(DateOnly date)
    {
        RequireIncluded(date);
        return new InMemoryOrderBookSource(Instrument, InstrumentId, SyntheticDayGenerator.Generate(Seed, date));
    }

    private void RequireIncluded(DateOnly date)
    {
        if (date < FirstDay || date > LastDay)
            throw new ArgumentOutOfRangeException(nameof(date), FormattableString.Invariant(
                $"Choose a day from {FirstDay:yyyy-MM-dd} through {LastDay:yyyy-MM-dd} UTC."));
    }
}
