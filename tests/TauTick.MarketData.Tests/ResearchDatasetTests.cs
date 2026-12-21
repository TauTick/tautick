using System.Globalization;
using TauTick.MarketData;

namespace TauTick.MarketData.Tests;

public sealed class ResearchDatasetTests
{
    private static ResearchDataset Fixture()
    {
        var from = DateTimeOffset.UnixEpoch;
        var coverage = new TradeCoverageRange[] { new(0, 10_000_000_000) };
        return new(1, "Databento", "GLBX.MDP3", "mbo/dbn", ResearchDataset.Clocks, 2, 1, "ESZ2023", 7, null,
            from, from.AddMinutes(1), [],
            [new(0, new string('A', 64), 0, 60_000_000_000,
                new("ESZ2023", "GLBX", InstrumentKind.DatedContract, new(2023, 12, 1), 0.25m), coverage)],
            coverage, [new(10_000_000_000, 60_000_000_000)]);
    }

    [Fact]
    public void CanonicalFixtureHasPinnedIdentityAcrossCultureAndUtcOffsets()
    {
        var fixture = Fixture();
        Assert.Equal("DECEBAF28B44DA644EE29D865690A8E2A991916264369C33ED20818C73E5A37D", fixture.ComputeId());
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("sl-SI");
            Assert.Equal(fixture.ComputeId(), (fixture with
            { StartUtc = fixture.StartUtc.ToOffset(TimeSpan.FromHours(2)), EndUtc = fixture.EndUtc.ToOffset(TimeSpan.FromHours(2)) }).ComputeId());
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void IdentityChangesWithRevisionSelectionAndEvidence()
    {
        var fixture = Fixture();
        var id = fixture.ComputeId();
        Assert.NotEqual(id, (fixture with { DeclaredContractYear = 2023 }).ComputeId());
        Assert.NotEqual(id, (fixture with { Segments = [fixture.Segments[0] with { Revision = new string('B', 64) }] }).ComputeId());
        Assert.NotEqual(id, (fixture with { Definitions = [new(null, new(2023, 12, 1), null, null, false, false, 0.25m, false)] }).ComputeId());
        Assert.Throws<InvalidDataException>(() => (fixture with { Gaps = [] }).ComputeId());
        Assert.Throws<NotSupportedException>(() => (fixture with { NormalizationVersion = 3 }).ComputeId());
    }
}
