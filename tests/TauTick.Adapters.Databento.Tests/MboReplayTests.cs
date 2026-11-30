using System.Text.Json;
using TauTick.MarketData;
using TauTick.Replay;
using static TauTick.Adapters.Databento.Tests.SyntheticMboFile;

namespace TauTick.Adapters.Databento.Tests;

public sealed class MboReplayTests
{
    [Fact]
    public void ReplayReportsOnlyCompleteEventsForTheSelectedInstrument()
    {
        using var file = new SyntheticMboFile();
        file.Row('R', flags: Snapshot);
        file.Row('A', 'B', 1, 99, 5, Snapshot);
        file.Row('R', instrument: 8);
        file.Row('A', 'A', 2, 101, 6, Snapshot);
        file.Row('A', 'A', 3, 101, 4, Last | Snapshot);
        file.Row('A', 'A', 4, 103, 7);
        file.Row('M', 'A', 4, 102, 5);
        file.Row('C', 'A', 2, 101, 2);
        file.Row('C', 'A', 3, 101, 4);
        file.Row('T', 'B', 20, 101, 3, 0);
        file.Row('F', 'A', 2, 101, 1, 0);
        file.Row('F', 'A', 4, 102, 2, 0);
        file.Row('C', 'A', 2, 101, 1, 0);
        file.Row('C', 'A', 4, 102, 2, 0);
        file.Row('N', instrument: 8);
        file.Row('N');
        file.Row('R');
        byte[] compressed = file.Compress();

        string[] options = ["--at", "5", "--at", "6", "--at", "7", "--at", "8", "--at", "9",
            "--at", "16", "--at", "17", "--price", "102", "--price", "103"];
        var (code, lines, error) = Run(compressed, options);
        Assert.Equal(0, code);
        Assert.Empty(error);
        Assert.Equal(lines.Select(row => row.GetRawText()), Run(compressed, options).Output.Select(row => row.GetRawText()));
        Assert.Equal([5, 6, 7, 8, 9, 16, 17, 17], lines.Select(x => x.GetProperty("recordsRead").GetInt32()));
        Assert.Equal("SYN", lines[0].GetProperty("symbol").GetString());
        Assert.Equal(7, lines[0].GetProperty("instrumentId").GetInt32());
        var initial = lines[0].GetProperty("lastComplete");
        Assert.True(initial.GetProperty("ReceiveTimeUnreliable").GetBoolean());
        Assert.True(initial.GetProperty("IsSnapshot").GetBoolean());
        foreach (var row in lines)
        {
            var position = row.GetProperty("lastComplete");
            Assert.Equal(Time, position.GetProperty("ReceiveNanoseconds").GetUInt64());
            Assert.Equal(Time - 200, position.GetProperty("EventNanoseconds").GetUInt64());
            Assert.Equal("Available", row.GetProperty("depth").GetString());
        }
        Assert.Equal([10, 10, 10, 8, 4, 3], lines.Take(6).Select(x => Quantity(x, "bestAsk")));
        Assert.All(lines.Take(6), x => Assert.Equal(101, x.GetProperty("bestAsk").GetProperty("price").GetDecimal()));
        Assert.All(lines.Take(6), x => Assert.Equal(5, Quantity(x, "bestBid")));
        Assert.Equal([0, 7, 0], lines.Take(3).Select(x => AskAt(x, 1)));
        Assert.Equal([0, 0, 5, 5, 5, 3, 0], lines.Take(7).Select(x => AskAt(x, 0)));
        Assert.Equal(JsonValueKind.Null, lines[6].GetProperty("bestBid").ValueKind);
        Assert.Equal(JsonValueKind.Null, lines[6].GetProperty("bestAsk").ValueKind);
        Assert.Equal(7, lines[^1].GetProperty("events").GetInt32());

        var interior = Run(compressed, "--at", "14", "--at", "15");
        Assert.Equal(1, interior.Code);
        Assert.Equal("end", Assert.Single(interior.Output).GetProperty("kind").GetString());
        Assert.Contains("14, 15", interior.Error);
    }

    [Fact]
    public void CursorReportsMatchTheEngineAcrossPublicationAndLatePrints()
    {
        const ulong second = 1_000_000_000;
        const ulong start = Time - Time % (15 * second);
        using var file = new SyntheticMboFile(start);
        file.Row('R', flags: Last | Snapshot, eventTime: ulong.MaxValue);
        file.Row('T', 'B', price: 101, size: 2, eventTime: start + second + 1);
        file.Row('T', 'A', price: 103.000000019m, size: 3, flags: 0, eventTime: start + 5 * second + 17);
        file.Row('N', instrument: 8);
        file.Row('N', eventTime: start + 6 * second + 5);
        file.Row('N', eventTime: start + 30 * second);
        file.Row('N', eventTime: start + 17 * second);
        file.Row('T', 'N', price: 99, size: 4, eventTime: start + 499);
        var compressed = file.Compress();
        string[] options = ["--at", "1", "--at", "2", "--inspect-cursor", "--at", "5", "--at", "6",
            "--at", "7", "--at", "8"];
        var (code, rows, error) = Run(compressed, options);
        Assert.Equal(0, code);
        Assert.Empty(error);
        Assert.Equal(rows.Select(row => row.GetRawText()), Run(compressed, options).Output.Select(row => row.GetRawText()));

        using var input = new MemoryStream(compressed);
        using var engine = MarketDataSession.ForCursorInspection(new DatabentoMboReader(input, "SYN"));
        foreach (var row in rows[..^1])
        {
            Assert.True(engine.Step());
            AssertCursor(row, engine);
        }
        Assert.False(engine.Step());
        AssertCursor(rows[^1], engine);

        Assert.Equal(JsonValueKind.Null, rows[0].GetProperty("candle").ValueKind);
        Assert.Equal(JsonValueKind.Null, rows[0].GetProperty("latestTrade").ValueKind);
        Assert.Equal(2, rows[1].GetProperty("candle").GetProperty("volume").GetInt64());
        var published = rows[2].GetProperty("latestTrade");
        Assert.Equal(3, published.GetProperty("position").GetProperty("Record").GetInt64());
        Assert.Equal(5, published.GetProperty("visibleAt").GetProperty("Record").GetInt64());
        Assert.Equal(5, rows[2].GetProperty("candle").GetProperty("volume").GetInt64());
        Assert.Equal(JsonValueKind.Null, rows[3].GetProperty("candle").GetProperty("volume").ValueKind);
        Assert.Equal(0, rows[4].GetProperty("candle").GetProperty("volume").GetInt64());
        var corrected = rows[5].GetProperty("candle");
        Assert.True(corrected.GetProperty("isClosed").GetBoolean());
        Assert.Equal(99, corrected.GetProperty("open").GetDecimal());
        Assert.Equal(103.000000019m, corrected.GetProperty("close").GetDecimal());
        Assert.Equal(9, corrected.GetProperty("volume").GetInt64());
    }

    [Theory]
    [InlineData(true, "Gap")]
    [InlineData(false, "IncompleteEvent")]
    public void TerminalReportKeepsTheLastPublishedCursorAndBookDiagnostics(bool trailingGap, string status)
    {
        using var file = new SyntheticMboFile();
        file.Row('R');
        file.Row('T', 'B', price: 100, size: 2, flags: 0);
        file.Row('N', instrument: 8);
        file.Row('N');
        if (trailingGap)
            file.Row('N', flags: Gap | Last, instrument: 8);
        else
            file.Row('T', 'A', price: 110, size: 5, flags: 0);
        var compressed = file.Compress();
        string[] options = ["--at", "2", "--at", "3", "--at", "4", "--at", "99", "--price", "100"];
        var book = Run(compressed, options);
        var inspected = Run(compressed, [.. options, "--inspect-cursor"]);
        Assert.Equal(1, inspected.Code);
        Assert.Equal(book.Code, inspected.Code);
        Assert.Equal(book.Error, inspected.Error);
        Assert.Contains("No complete event for this contract at record(s) 2, 3, 99.", inspected.Error);
        Assert.Equal(status, inspected.Output[1].GetProperty("depth").GetString());
        Assert.Equal(5, inspected.Output[1].GetProperty("recordsRead").GetInt64());
        Assert.Equal(4, inspected.Output[1].GetProperty("lastComplete").GetProperty("Record").GetInt64());
        Assert.Equal(2, book.Output.Length);
        Assert.Equal(2, inspected.Output.Length);
        string[] bookFields = ["kind", "symbol", "instrumentId", "recordsRead", "events", "unavailableEvents",
            "lastComplete", "depth", "bestBid", "bestAsk", "levels"];
        for (int i = 0; i < book.Output.Length; i++)
        {
            var original = book.Output[i].EnumerateObject();
            Assert.Equal(bookFields, original.Select(property => property.Name));
            Assert.Equal(original.Select(property => property.ToString()),
                inspected.Output[i].EnumerateObject().Take(bookFields.Length).Select(property => property.ToString()));
        }
        foreach (var field in new[] { "candle", "latestTrade" })
            Assert.Equal(inspected.Output[0].GetProperty(field).GetRawText(), inspected.Output[1].GetProperty(field).GetRawText());

        using var input = new MemoryStream(compressed);
        using var engine = MarketDataSession.ForCursorInspection(new DatabentoMboReader(input, "SYN"));
        engine.RunToEnd();
        AssertCursor(inspected.Output[1], engine);
    }

    private static void AssertCursor(JsonElement row, MarketDataSession engine)
    {
        Assert.Equal(engine.LastComplete, row.GetProperty("lastComplete").Deserialize<ReplayPosition?>());
        var candle = row.GetProperty("candle");
        if (engine.CursorCandle is { } bar)
        {
            Assert.Equal(bar.StartUtc, candle.GetProperty("startUtc").GetDateTimeOffset());
            Assert.Equal(bar.StartUtc + bar.Interval, candle.GetProperty("endUtc").GetDateTimeOffset());
            Assert.Equal(bar.Values?.Open, candle.GetProperty("open").Deserialize<decimal?>());
            Assert.Equal(bar.Values?.High, candle.GetProperty("high").Deserialize<decimal?>());
            Assert.Equal(bar.Values?.Low, candle.GetProperty("low").Deserialize<decimal?>());
            Assert.Equal(bar.Values?.Close, candle.GetProperty("close").Deserialize<decimal?>());
            Assert.Equal(bar.Volume, candle.GetProperty("volume").Deserialize<long?>());
            Assert.Equal(bar.Coverage.ToString(), candle.GetProperty("coverage").GetString());
            Assert.Equal(bar.IsClosed, candle.GetProperty("isClosed").GetBoolean());
        }
        else
            Assert.Equal(JsonValueKind.Null, candle.ValueKind);

        var trade = row.GetProperty("latestTrade");
        if (engine.LatestTrade is { } latest)
        {
            Assert.Equal(latest.Print.PriceNanos / 1_000_000_000m, trade.GetProperty("price").GetDecimal());
            Assert.Equal(latest.Print.Quantity, trade.GetProperty("size").GetUInt32());
            Assert.Equal(latest.Print.AggressorSide.ToString(), trade.GetProperty("aggressorSide").GetString());
            Assert.Equal(latest.Print.Position, trade.GetProperty("position").Deserialize<ReplayPosition>());
            Assert.Equal(latest.VisibleAt, trade.GetProperty("visibleAt").Deserialize<ReplayPosition>());
        }
        else
            Assert.Equal(JsonValueKind.Null, trade.ValueKind);
    }

    [Fact]
    public void GapAndUninitializedDepthStayUnknownUntilResetAndAnUnfinishedEventNeverPublishes()
    {
        using var file = new SyntheticMboFile();
        file.Row('A', 'B', 1, 50, 2);
        file.Row('R');
        file.Row('N', flags: Gap | Last);
        file.Row('A', 'B', 2, 50, 3);
        file.Row('R');
        file.Row('A', 'B', 3, 50, 2, 0);
        var (code, lines, error) = Run(file.Compress(), "--at", "1", "--at", "2", "--at", "3", "--at", "4",
            "--at", "5", "--at", "6", "--price", "50");
        Assert.Equal(1, code);
        Assert.Contains("No complete event", error);
        Assert.Equal(["MissingInitialization", "Available", "Gap", "Gap", "Available", "IncompleteEvent"],
            lines.Select(x => x.GetProperty("depth").GetString()));
        Assert.Equal([null, 0, null, null, 0, null], lines.Select(x =>
            x.GetProperty("levels")[0].GetProperty("bid").Deserialize<int?>()));
        Assert.Equal(5, lines[^1].GetProperty("lastComplete").GetProperty("Record").GetInt32());
        Assert.Equal(6, lines[^1].GetProperty("recordsRead").GetInt32());
    }

    [Fact]
    public void AdapterPreservesTheSelectedRecordsInFileOrder()
    {
        using var file = new SyntheticMboFile();
        file.Row('R', flags: Snapshot);
        file.Row('R', instrument: 8);
        file.Row('N', flags: Last | Snapshot);
        using var input = new MemoryStream(file.Compress());
        using var reader = new DatabentoMboReader(input, "SYN");
        Assert.True(reader.TryRead(out var first));
        Assert.Equal(OrderAction.Clear, first.Action);
        Assert.False(first.EndsEvent);
        Assert.True(reader.TryRead(out var end));
        Assert.True(end.EndsEvent);
        Assert.Equal(OrderAction.None, end.Action);
        Assert.Equal(new ReplayPosition(3, Time - 200, Time, 69, true, true), end.Position);
        Assert.False(reader.TryRead(out _));
        Assert.Equal(3, reader.RecordsRead);
    }

    [Fact]
    public void CompressedAndInMemorySessionsAgreeAcrossAReadBufferBoundary()
    {
        using var file = new SyntheticMboFile();
        file.Row('R', flags: Snapshot);
        file.Row('A', 'B', 1, 99, 5, Snapshot);
        for (int record = 3; record <= 1024; record++)
            file.Row('N', instrument: 8); // F_LAST on another instrument cannot close this snapshot.
        file.Row('A', 'A', 2, 101, 6, Snapshot);
        file.Row('N', flags: Last | Snapshot);
        file.Row('A', 'A', 3, 102, 7);
        file.Row('N', flags: Gap | Last, instrument: 8);
        file.Row('N');
        file.Row('R');
        file.Row('N', instrument: 8);

        OrderBookUpdate[] updates =
        [
            Update(1, OrderAction.Clear, snapshot: true, endsEvent: false),
            Update(2, OrderAction.Add, OrderSide.Bid, 1, 99, 5, snapshot: true, endsEvent: false),
            Update(1025, OrderAction.Add, OrderSide.Ask, 2, 101, 6, snapshot: true, endsEvent: false),
            Update(1026, OrderAction.None, snapshot: true),
            Update(1027, OrderAction.Add, OrderSide.Ask, 3, 102, 7),
            Update(1028, OrderAction.GapNotice, endsEvent: false) with { HasGap = true },
            Update(1029, OrderAction.None),
            Update(1030, OrderAction.Clear)
        ];
        using var input = new MemoryStream(file.Compress());
        using var recording = new MarketDataSession(new DatabentoMboReader(input, "SYN"));
        using var memory = new MarketDataSession(new InMemoryOrderBookSource("SYN", 7, updates));
        Assert.Equal(memory.Symbol, recording.Symbol);
        Assert.Equal(memory.InstrumentId, recording.InstrumentId);
        foreach (int record in new[] { 1026, 1027, 1029, 1030 })
        {
            Assert.True(recording.Step());
            Assert.True(memory.Step());
            Assert.Equal(record, recording.RecordsRead);
            Assert.Equal(memory.RecordsRead, recording.RecordsRead);
            Assert.Equal(memory.LastComplete, recording.LastComplete);
            Assert.Equal(memory.Status, recording.Status);
            Assert.Equal(memory.BestBid, recording.BestBid);
            Assert.Equal(memory.BestAsk, recording.BestAsk);
            Assert.Equal(memory.QuantityAt(OrderSide.Ask, 102_000_000_000), recording.QuantityAt(OrderSide.Ask, 102_000_000_000));
        }
        Assert.False(recording.Step());
        Assert.False(memory.Step());
        Assert.Equal(1031, recording.RecordsRead); // The physical file also contains a trailing filtered record.
        Assert.Equal(updates.Length, recording.AppliedUpdates);
        Assert.Equal(memory.AppliedUpdates, recording.AppliedUpdates);

        static OrderBookUpdate Update(uint record, OrderAction action, OrderSide side = OrderSide.None,
            ulong order = 0, int price = 0, uint quantity = 0, bool snapshot = false, bool endsEvent = true) =>
            new(7, new ReplayPosition(record, Time - 200, Time, record * 23, snapshot, snapshot),
                action, side, order, price * 1_000_000_000L, quantity, endsEvent, HasGap: false);
    }

    [Fact]
    public void OtherInstrumentsCanSignalChannelLossButCannotCloseTheSelectedEvent()
    {
        using var file = new SyntheticMboFile();
        file.Row('R');
        file.Row('N', flags: Gap | Last, instrument: 8, channel: 1);
        file.Row('N');
        file.Row('N', flags: Gap | Last, instrument: 8);
        var (code, lines, _) = Run(file.Compress(), "--at", "3", "--price", "50");
        Assert.Equal(1, code);
        Assert.Equal("Available", lines[0].GetProperty("depth").GetString());
        Assert.Equal("Gap", lines[1].GetProperty("depth").GetString());
        Assert.Equal(3, lines[1].GetProperty("lastComplete").GetProperty("Record").GetInt32());
        Assert.Equal(JsonValueKind.Null, lines[1].GetProperty("levels")[0].GetProperty("bid").ValueKind);
    }

    [Fact]
    public void PartialWireRecordAndTruncatedCompressedFrameFailTheCommand()
    {
        using var file = new SyntheticMboFile();
        file.Row('R');
        byte[] complete = file.Compress();
        Assert.Equal(1, Run(complete[..^1]).Code);
        var truncated = Run(file.Compress(partialRecord: true));
        Assert.Equal(1, truncated.Code);
        Assert.Empty(truncated.Output);
        Assert.Contains("Truncated MBO record 2", truncated.Error);
    }

    private static int Quantity(JsonElement row, string side) => row.GetProperty(side).GetProperty("quantity").GetInt32();
    private static int AskAt(JsonElement row, int index) => row.GetProperty("levels")[index].GetProperty("ask").GetInt32();

    private static (int Code, JsonElement[] Output, string Error) Run(byte[] data, params string[] options)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, data);
            using var output = new StringWriter();
            using var error = new StringWriter();
            int code = ReplayCommand.Run([path, "--symbol", "SYN", .. options], output, error);
            var rows = output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
                .Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
            return (code, rows, error.ToString());
        }
        finally
        {
            File.Delete(path);
        }
    }
}
