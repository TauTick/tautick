using DatabentoDotNet.Dbn;
using TauTick.MarketData;

namespace TauTick.Adapters.Databento;

public sealed record RecordedContract(string Symbol, uint Id)
{
    public override string ToString() => $"{Symbol} · {Id}";
}

public static class FuturesContract
{
    public static bool TryResolve(string symbol, int? year, out InstrumentIdentity instrument)
    {
        instrument = new(symbol, "GLBX", InstrumentKind.GenericSymbol);
        int end = symbol.Length;
        while (end > 0 && char.IsAsciiDigit(symbol[end - 1])) end--;
        int digits = symbol.Length - end;
        int month = end > 0 ? "FGHJKMNQUVXZ".IndexOf(symbol[end - 1]) + 1 : 0;
        if (end < 2 || digits is not (1 or 2 or 4) || month == 0 ||
            symbol.AsSpan(0, end - 1).ContainsAnyExcept("ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789")) return false;
        int suffix = int.Parse(symbol.AsSpan(end), System.Globalization.CultureInfo.InvariantCulture);
        if (digits == 4) year ??= suffix;
        if (year is null) return true;
        if (year is < 1 or > 9999 || year % (digits switch { 1 => 10, 2 => 100, _ => 10000 }) != suffix) return false;
        instrument = new(symbol, "GLBX", InstrumentKind.DatedContract, new DateOnly(year.Value, month, 1));
        return true;
    }

    // A local definition must agree on publisher, raw symbol, ID and maturity month.
    public static InstrumentIdentity Resolve(RecordedContract contract, string? inputPath, int? verifiedYear, CancellationToken stop)
    {
        bool outright = TryResolve(contract.Symbol, verifiedYear, out var identity);
        if (!outright && verifiedYear.HasValue) throw new InvalidDataException("The saved maturity conflicts with the selected contract.");
        if (!outright || identity.ContractMonth.HasValue || inputPath is null) return identity;
        int? year = null;
        string[] paths;
        stop.ThrowIfCancellationRequested();
        try
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(inputPath))!;
            paths = Directory.EnumerateFiles(directory)
                .Where(path => path.EndsWith("definition.dbn.zst", StringComparison.OrdinalIgnoreCase)
                    || path.EndsWith("definition.dbn", StringComparison.OrdinalIgnoreCase))
                .ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return identity; }

        foreach (var path in paths)
        {
            stop.ThrowIfCancellationRequested();
            int? fileYear = null;
            try
            {
                using var input = File.OpenRead(path);
                using var decoder = new DbnDecoder(input);
                if (decoder.Metadata?.Dataset != "GLBX.MDP3" || decoder.Metadata.Schema != Schema.Definition) continue;
                while (decoder.TryNextRecord(out var record))
                {
                    stop.ThrowIfCancellationRequested();
                    if (!record.TryGet(out InstrumentDefMsg def) || def.Header.PublisherId != 1 ||
                        def.Header.InstrumentId != contract.Id || def.RawSymbol.ToString() != contract.Symbol ||
                        !TryResolve(contract.Symbol, def.MaturityYear, out var candidate) ||
                        candidate.ContractMonth?.Month != def.MaturityMonth) continue;
                    if (fileYear.HasValue && fileYear != def.MaturityYear) return identity;
                    fileYear = def.MaturityYear;
                }
            }
            catch (Exception ex) when (ex is DbnDecodeException or ZstdSharp.ZstdException or InvalidDataException
                or IOException or UnauthorizedAccessException)
            {
                // An optional sibling is usable only after it was successfully read.
                continue;
            }
            if (fileYear.HasValue && year.HasValue && year != fileYear) return identity;
            year ??= fileYear;
        }
        TryResolve(contract.Symbol, year, out identity);
        return identity;
    }
}
