namespace TauTick.Adapters.Databento.Tests;

public sealed class FuturesContractTests
{
    [Fact]
    public void MissingYearOnlyRequiresAShortOutrightAndReadableDefinitions()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string input = Path.Combine(dir.FullName, "invented.mbo.dbn.zst");
            bool MissingYear(string symbol)
            {
                FuturesContract.Resolve(new(symbol, 7), input, null, TestContext.Current.CancellationToken, null, out var missing);
                return missing;
            }
            Assert.True(MissingYear("ESZ6"));
            Assert.False(MissingYear("ESZ2026"));
            Assert.False(MissingYear("ESZ6-NQZ6"));
            File.WriteAllBytes(Path.Combine(dir.FullName, "truncated.definition.dbn.zst"), [0x28, 0xb5, 0x2f]);
            Assert.False(MissingYear("ESZ6"));
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData("match.definition.dbn.zst", "conflict.definition.dbn.zst")]
    [InlineData("match.definition.DBN.ZST", "conflict.definition.dbn.zst")]
    [InlineData("match.definition.dbn.zst", "conflict.Definition.DbN")]
    public void SiblingDefinitionMustAgreeOnPublisherSymbolIdAndMaturity(string match, string conflict)
    {
        var dir = Directory.CreateTempSubdirectory();
        var input = Path.Combine(dir.FullName, "invented.mbo.dbn.zst");
        try
        {
            var contract = new RecordedContract("ESH1", 7);
            File.WriteAllBytes(Path.Combine(dir.FullName, "truncated.definition.dbn.zst"), [0x28, 0xb5, 0x2f]);
            Write("other.definition.dbn.zst", 8, "ESH1", 2031);
            Write("venue.definition.dbn.zst", 7, "ESH1", 2031, publisher: 2);
            Write("symbol.definition.dbn.zst", 7, "NQH1", 2031);
            Assert.Null(FuturesContract.Resolve(contract, input, null, TestContext.Current.CancellationToken).ContractMonth);
            Write(match, 7, "ESH1", 2031);
            Assert.Equal(new DateOnly(2031, 3, 1), FuturesContract.Resolve(contract, input, null, TestContext.Current.CancellationToken).ContractMonth);
            Write(conflict, 7, "ESH1", 2021);
            Assert.Null(FuturesContract.Resolve(contract, input, null, TestContext.Current.CancellationToken).ContractMonth);
        }
        finally { dir.Delete(true); }

        void Write(string name, uint id, string raw, ushort year, ushort publisher = 1)
            => SyntheticDefinition.Write(Path.Combine(dir.FullName, name), raw, id, year, 3,
                SyntheticMboFile.Time, 500_000_000, publisher: publisher);
    }

    [Theory]
    [InlineData("ESZ6", null, true)]
    [InlineData("NQZ26", 2026, true)]
    [InlineData("ESZ2026", null, true)]
    [InlineData("MESZ6", null, false)]
    [InlineData("NQZ6-ESZ6", null, false)]
    [InlineData("NQ", null, false)]
    public void FallbackOnlyRecognizesExactOutrightRoots(string symbol, int? year, bool expected)
    {
        FuturesContract.TryResolve(symbol, year, out var identity);
        Assert.Equal(expected ? 0.25m : (decimal?)null, identity.TickSize);
    }

    [Theory]
    [InlineData(0L, 255, 'F', 'A')]
    [InlineData(-1L, 255, 'F', 'A')]
    [InlineData(long.MaxValue, 255, 'F', 'A')]
    [InlineData(500_000_000L, 2, 'F', 'A')]
    [InlineData(500_000_000L, 255, 'S', 'A')]
    [InlineData(500_000_000L, 255, 'F', 'D')]
    [InlineData(500_000_000L, 255, 'F', 'A', 2)]
    [InlineData(500_000_000L, 255, 'F', 'A', 0, "OOF")]
    public void UnsupportedMatchingDefinitionSuppressesProductFallback(long increment, byte rule, char kind, char action,
        ushort legCount = 0, string securityType = "FUT")
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "invented.definition.dbn");
            SyntheticDefinition.Write(path, "NQH3", 7, 2023, 3, 1000, increment, rule, instrumentClass: kind, action: action, legCount: legCount, securityType: securityType);
            var identity = FuturesContract.Resolve(new("NQH3", 7), path, 2023, TestContext.Current.CancellationToken,
                FuturesContract.RecordingWindow(1000, 2000, null));
            Assert.Equal(new DateOnly(2023, 3, 1), identity.ContractMonth);
            Assert.Null(identity.TickSize);
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData(0, ulong.MaxValue)]
    [InlineData(3, 1500UL)]
    public void InvalidMaturityOrPartialLifetimeKeepsSavedMonthWithoutCertifyingTick(byte month, ulong expiry)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "invented.definition.dbn");
            SyntheticDefinition.Write(path, "NQH3", 7, 2023, month, 1000, 500_000_000, expiration: expiry);
            var identity = FuturesContract.Resolve(new("NQH3", 7), path, 2023, TestContext.Current.CancellationToken,
                FuturesContract.RecordingWindow(1000, 2000, null));
            Assert.Equal(new DateOnly(2023, 3, 1), identity.ContractMonth);
            Assert.Null(identity.TickSize);
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData('D')]
    [InlineData('M')]
    public void LaterRevocationSupersedesOpeningTickEvenWhenItCorrectsExpiration(char action)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "invented.csv");
            SyntheticDefinition.Write(Path.Combine(dir.FullName, "opening.definition.dbn"), "NQH3", 7,
                2023, 3, 500, 500_000_000);
            SyntheticDefinition.Write(Path.Combine(dir.FullName, "updated.definition.dbn"), "NQH3", 7,
                2023, 3, 800, 500_000_000, expiration: 900, action: action);
            var identity = FuturesContract.Resolve(new("NQH3", 7), path, null, TestContext.Current.CancellationToken,
                FuturesContract.RecordingWindow(1000, 2000, null));
            Assert.Null(identity.TickSize);
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UpdatesAreResolvedWithinEachMaturityBeforeSelectingTheContract(bool expired)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "invented.csv");
            SyntheticDefinition.Write(Path.Combine(dir.FullName, "current.definition.dbn"), "ESZ3", 7,
                2023, 12, 800, 500_000_000);
            SyntheticDefinition.Write(Path.Combine(dir.FullName, "old.definition.dbn"), "ESZ3", 7,
                2013, 12, 100, 10_000_000);
            SyntheticDefinition.Write(Path.Combine(dir.FullName, "correction.definition.dbn"), "ESZ3", 7,
                2013, 12, 900, 10_000_000, expiration: expired ? 400UL : 3000UL, action: expired ? 'D' : 'M');
            var identity = FuturesContract.Resolve(new("ESZ3", 7), path, null, TestContext.Current.CancellationToken,
                FuturesContract.RecordingWindow(1000, 2000, null));
            Assert.Equal(expired ? new DateOnly(2023, 12, 1) : (DateOnly?)null, identity.ContractMonth);
            Assert.Equal(expired ? 0.50m : (decimal?)null, identity.TickSize);
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData(1200UL, 500_000_000, true)]
    [InlineData(1500UL, 500_000_000, true)]
    [InlineData(1501UL, 500_000_000, false)]
    [InlineData(1200UL, 10_000_000, false)]
    public void ExpirationExtensionMustCoverItsSegmentWithTheSameTick(ulong update, long rawTick, bool verified)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "invented.csv");
            SyntheticDefinition.Write(Path.Combine(dir.FullName, "opening.definition.dbn"), "ESZ3", 7,
                2023, 12, 900, 500_000_000, expiration: 1500);
            SyntheticDefinition.Write(Path.Combine(dir.FullName, "extension.definition.dbn"), "ESZ3", 7,
                2023, 12, update, rawTick, expiration: 3000, action: 'M');
            var identity = FuturesContract.Resolve(new("ESZ3", 7), path, null, TestContext.Current.CancellationToken,
                FuturesContract.RecordingWindow(1000, 2000, null));
            Assert.Equal(new DateOnly(2023, 12, 1), identity.ContractMonth);
            Assert.Equal(verified ? 0.50m : (decimal?)null, identity.TickSize);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void CorruptTrailerCannotEraseAnInRecordingVariableTickUpdate()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var input = Path.Combine(dir.FullName, "invented.csv");
            var update = Path.Combine(dir.FullName, "update.definition.dbn");
            SyntheticDefinition.Write(Path.Combine(dir.FullName, "opening.definition.dbn"), "ESZ3", 7,
                2023, 12, 1000, 500_000_000);
            Assert.Equal(0.50m, Resolve());
            SyntheticDefinition.Write(update, "ESZ3", 7, 2023, 12, 1500, 500_000_000, rule: 2, action: 'M');
            Assert.Null(Resolve());
            using (var stream = new FileStream(update, FileMode.Append)) stream.Write(new byte[64]);
            Assert.Null(Resolve());

            var compressed = update + ".zst";
            using var compressor = new ZstdSharp.Compressor(1);
            File.WriteAllBytes(compressed, compressor.Wrap(File.ReadAllBytes(update)).ToArray());
            File.Delete(update);
            Assert.Null(Resolve());

            decimal? Resolve() => FuturesContract.Resolve(new("ESZ3", 7), input, 2023, TestContext.Current.CancellationToken,
                FuturesContract.RecordingWindow(1000, 2000, null)).TickSize;
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void IncompleteSiblingAloneCannotEstablishMaturityOrConstantTick()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "partial.definition.dbn");
            var contract = new RecordedContract("ESZ3", 7);
            var stop = TestContext.Current.CancellationToken;
            SyntheticDefinition.Write(path, contract.Symbol, contract.Id, 2023, 12, 1000, 500_000_000);
            using (var stream = new FileStream(path, FileMode.Append)) stream.Write(new byte[64]);
            var window = FuturesContract.RecordingWindow(1000, 2000, null);
            var identity = FuturesContract.Resolve(contract, path, null, stop, window);
            Assert.Null(identity.ContractMonth);
            Assert.Null(identity.TickSize);
            Assert.Null(FuturesContract.Resolve(contract, path, null, stop).ContractMonth);

            // The damaged sibling identified only ID 7. A complete sibling can verify ID 8.
            SyntheticDefinition.Write(Path.Combine(dir.FullName, "complete.definition.dbn"), contract.Symbol, 8,
                2023, 12, 1000, 10_000_000);
            Assert.Equal(0.01m, FuturesContract.Resolve(new(contract.Symbol, 8), path, null, stop, window).TickSize);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void CarryingAnUnfamiliarProductPastItsContractMonthNeedsASourceExpiration()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "invented.definition.dbn");
            ulong boundary = (ulong)new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds() * 1_000_000_000;
            SyntheticDefinition.Write(path, "XYZ3", 7, 2023, 12, boundary - 100, 10_000_000);
            Assert.Equal(0.01m, Resolve(boundary - 20, boundary).TickSize);
            Assert.Null(Resolve(boundary - 20, boundary + 20).TickSize);
            Assert.Null(Resolve(boundary, boundary + 20).ContractMonth);

            SyntheticDefinition.Write(path, "XYZ3", 7, 2023, 12, boundary - 100, 10_000_000, expiration: boundary + 40);
            var explicitLifetime = Resolve(boundary, boundary + 20);
            Assert.Equal(new DateOnly(2023, 12, 1), explicitLifetime.ContractMonth);
            Assert.Equal(0.01m, explicitLifetime.TickSize);

            TauTick.MarketData.InstrumentIdentity Resolve(ulong start, ulong end) => FuturesContract.Resolve(
                new("XYZ3", 7), path, null, TestContext.Current.CancellationToken, FuturesContract.RecordingWindow(start, end, null));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void DefinitionTickRequiresRecordingBoundsEvenWhenTheMaturityMatches()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "future.definition.dbn");
            SyntheticDefinition.Write(path, "NQH3", 7, 2023, 3, 2000, 500_000_000);
            var contract = new RecordedContract("NQH3", 7);
            var stop = TestContext.Current.CancellationToken;
            var identity = FuturesContract.Resolve(contract, path, null, stop);
            Assert.Equal(new DateOnly(2023, 3, 1), identity.ContractMonth);
            Assert.Null(identity.TickSize);
            Assert.Equal(0.25m, FuturesContract.Resolve(contract, path, null, stop,
                FuturesContract.RecordingWindow(1000, 2000, null)).TickSize);
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData(null)]
    [InlineData(2023)]
    public void WholeRecordingMustShareTheOpeningTick(int? verifiedYear)
    {
        var dir = Directory.CreateTempSubdirectory();
        var path = Path.Combine(dir.FullName, "invented.csv");
        try
        {
            Write("expired", 980, 100_000_000, expiration: 1000);
            Write("after", 2000, 100_000_000);
            Write("other", 1000, 100_000_000, dataset: "OTHER");
            Assert.Equal(0.25m, Resolve());
            Write("during", 1200, 10_000_000);
            Assert.Null(Resolve()); // Cannot look ahead to establish the opening tick.
            Write("stale", 500, 300_000_000);
            Write("opening", 999, 10_000_000);
            Assert.Equal(0.01m, Resolve());
            Write("changed", 1999, 500_000_000);
            Assert.Null(Resolve());
        }
        finally { dir.Delete(true); }

        void Write(string name, ulong received, long increment, ulong expiration = ulong.MaxValue, string dataset = "GLBX.MDP3")
            => SyntheticDefinition.Write(Path.Combine(dir.FullName, name + ".definition.dbn"), "ESH3", 7, 2023, 3,
                received, increment, expiration: expiration, dataset: dataset);
        decimal? Resolve() => FuturesContract.Resolve(new("ESH3", 7), path, verifiedYear, TestContext.Current.CancellationToken,
            FuturesContract.RecordingWindow(1000, 2000, null)).TickSize;
    }
}
