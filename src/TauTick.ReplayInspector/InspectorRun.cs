using TauTick.MarketData;

namespace TauTick.ReplayInspector;

/// <summary>One worker owns all session reads. The UI samples one immutable frame.
/// Commands and the latest selected price are bounded even while a source read blocks.</summary>
internal sealed class InspectorRun
{
    private readonly object gate = new();
    private readonly CancellationTokenSource stop = new();
    private readonly Task worker;
    private readonly InspectorSource source;
    public RecordedInterval? Interval { get; }
    private long price;
    private bool playing;
    private bool stepping;
    private InspectorFrame? frame;
    private string? error;

    public InspectorRun(InspectorSource source, long price, RecordedInterval? interval = null)
    {
        this.source = source;
        this.price = price;
        Interval = interval;
        worker = Task.Run(Consume);
    }

    public (InspectorFrame? Frame, string? Error, bool Playing, bool Stepping) Read()
    {
        lock (gate) return (frame, error, playing, stepping);
    }

    public void Select(long value)
    {
        lock (gate) { price = value; Monitor.Pulse(gate); }
    }

    public void Play(bool value)
    {
        lock (gate) { playing = value; Monitor.Pulse(gate); }
    }

    public void Step()
    {
        lock (gate) { stepping = true; Monitor.Pulse(gate); }
    }

    public async Task StopAsync()
    {
        stop.Cancel();
        lock (gate) Monitor.Pulse(gate);
        await worker.ConfigureAwait(false);
        stop.Dispose();
    }

    private void Consume()
    {
        try
        {
            using var recording = new InspectorRecording(source, stop.Token, 2, TimeSpan.FromMilliseconds(380), Interval);
            long nextTick = 0;
            while (true)
            {
                bool advance;
                long selected;
                lock (gate)
                {
                    while (true)
                    {
                        stop.Token.ThrowIfCancellationRequested();
                        long wait = Math.Max(0, nextTick - Environment.TickCount64);
                        bool automatic = !recording.Ended && (source.Live || playing);
                        advance = (frame is null && Interval is null) || (!recording.Ended && stepping) || (automatic && wait == 0);
                        selected = price;
                        if (advance || frame is null || frame.Price != selected) break;
                        Monitor.Wait(gate, automatic ? (int)wait : Timeout.Infinite);
                    }
                    // Keep Step disabled from acceptance through publication, including
                    // when the user pauses an automatic step mid-read.
                    if (advance) stepping = true;
                }
                if (advance)
                {
                    recording.Step();
                    nextTick = Environment.TickCount64 + (source.Live || Interval is not null ? 0 : 400);
                }
                var snapshot = recording.Capture(selected);
                lock (gate)
                {
                    frame = snapshot;
                    if (advance) stepping = false;
                    if (recording.Ended) playing = false;
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception failure) { lock (gate) error = failure.Message; }
    }
}
