using System.Text.Json;
using TauTick.MarketData;
using TauTick.Replay;

namespace TauTick.ReplayInspector.Tests;

public sealed class InspectorTests
{
    private const long Price = 99_000_000_000;

    private static List<InspectorFrame> Read(InspectorSource source, int batch = 2)
    {
        using var recording = new InspectorRecording(source, default, batch, TimeSpan.Zero);
        List<InspectorFrame> frames = [];
        while (true)
        {
            recording.Step();
            if (recording.Ended) return frames;
            frames.Add(recording.Capture(Price));
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(16)]
    public void PushedBatchesMatchRecordingAtEveryCompleteCursor(int batch)
    {
        var recording = Read(InspectorSource.Fixture);
        var live = Read(InspectorSource.Feed, batch);
        Assert.Equal(recording, live.Select(frame => frame with { Source = InspectorSource.Fixture }));
        Assert.Equal([4L, 5, 6, 9, 10], recording.Select(f => f.Cursor!.Value.Record));
        Assert.Equal(12, recording[1].BidQuantity);
        Assert.Equal(7, recording[2].BidQuantity);
        Assert.Equal(0, recording[2].AskQuantity);
        Assert.Equal(recording[1].Bid, recording[2].Bid);
        Assert.Equal(recording[1].Ask, recording[2].Ask);
        Assert.Equal(recording[1].Candle, recording[2].Candle);
        Assert.Equal(3, recording[3].Candle!.Volume);
        Assert.Equal(101m, recording[3].Candle!.Values!.Low);
        Assert.Equal(7, recording[3].Trade!.Print.Position.Record);
        Assert.Equal(4, recording[4].Candle!.Volume);
        Assert.Equal(99m, recording[4].Candle!.Values!.Low);
    }

    [Fact]
    public void TradesOnlyCannotSupplyRestingDepth()
    {
        var frame = Read(InspectorSource.Trades)[^1];
        Assert.Null(frame.BidQuantity);
        Assert.Null(frame.AskQuantity);
        Assert.Null(frame.Bid);
        Assert.Equal(4, frame.Candle!.Volume);
    }

    [Fact]
    public void LocalFileAndCliReportIdenticalQuotesAndRestingDepth()
    {
        string path = Path.GetTempFileName();
        try
        {
            using (var fixture = InspectorSource.Fixture.OpenStream())
            using (var output = File.Create(path)) fixture.CopyTo(output);
            var frames = Read(new DbnInspectorSource("Local file", path, "SYN"));
            using var report = new StringWriter();
            var args = new List<string> { path, "--symbol", "SYN", "--price", "99" };
            foreach (var frame in frames) args.AddRange(["--at", frame.Cursor!.Value.Record.ToString()]);
            Assert.Equal(0, ReplayCommand.Run(args.ToArray(), report, TextWriter.Null));
            using var lines = new StringReader(report.ToString());
            foreach (var frame in frames)
            {
                using var json = JsonDocument.Parse(lines.ReadLine()!);
                var item = json.RootElement;
                Assert.Equal(frame.Cursor!.Value.Record, item.GetProperty("lastComplete").GetProperty("Record").GetInt64());
                AssertQuote(frame.Bid!.Value, item.GetProperty("bestBid"));
                AssertQuote(frame.Ask!.Value, item.GetProperty("bestAsk"));
                Assert.Equal(frame.BidQuantity, item.GetProperty("levels")[0].GetProperty("bid").GetInt64());
                Assert.Equal(frame.AskQuantity, item.GetProperty("levels")[0].GetProperty("ask").GetInt64());
            }
        }
        finally { File.Delete(path); }

        static void AssertQuote(BookLevel quote, JsonElement reported)
        {
            Assert.Equal(quote.PriceNanos / 1_000_000_000m, reported.GetProperty("price").GetDecimal());
            Assert.Equal(quote.Quantity, reported.GetProperty("quantity").GetInt64());
        }
    }
}
