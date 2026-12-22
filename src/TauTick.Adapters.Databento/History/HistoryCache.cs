namespace TauTick.Adapters.Databento;

/// <summary>One coordinator per live library directory. No connection or stream is retained.</summary>
internal sealed class HistoryCache
{
    private static readonly Dictionary<string, WeakReference<HistoryCache>> Libraries =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    public static HistoryCache For(string root)
    {
        lock (Libraries)
        {
            if (!Libraries.TryGetValue(root, out var weak) || !weak.TryGetTarget(out var cache))
            {
                foreach (var dead in Libraries.Where(p => !p.Value.TryGetTarget(out _)).Select(p => p.Key).ToArray())
                    Libraries.Remove(dead);
                cache = new();
                Libraries[root] = new(cache);
            }
            return cache;
        }
    }

    private readonly Lock gate = new();
    private readonly Dictionary<object, Item> items = [];
    private readonly LinkedList<object> unusedBlocks = [];
    private readonly LinkedList<object> unusedMetadata = [];
    private readonly Dictionary<object, object> work = [];
    private long resident, active, indexes, blocks, catalog, joins;
    private static long Automatic => Math.Clamp(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 16,
        16L << 20, 256L << 20);
    private long budget = Automatic;
    private HistoryCacheOptions options = new();
    public HistoryCacheOptions Options { get { lock (gate) return options; } }
    public HistoryCacheUsage Usage
    {
        get { lock (gate) return new(budget, resident, active, indexes, blocks, catalog, joins); }
    }

    public void Configure(HistoryCacheOptions value)
    {
        if (value.MemoryBytes < 0 || value.DiskBytes < 0 || value.FreeSpaceReserveBytes < 0)
            throw new ArgumentOutOfRangeException(nameof(value));
        lock (gate)
        {
            options = value;
            budget = value.MemoryBytes ?? Automatic;
            Trim(budget);
        }
    }

    public void ReleaseUnused() { lock (gate) Trim(0); }

    private void Trim(long target)
    {
        while (resident > target && (unusedBlocks.First ?? unusedMetadata.First) is { } oldest)
        {
            resident -= items[oldest.Value].Size;
            items.Remove(oldest.Value);
            oldest.List!.RemoveFirst();
        }
    }

    private sealed class Item(object value, long size)
    {
        public object Value => value;
        public long Size => size;
        public int Users;
        public LinkedListNode<object>? Node;
    }

    // Only one bounded read or metadata decode per key. A lease holds immutable bytes
    // through the last consumer, even when the working set exceeds the reuse budget.
    public T Acquire<T>(object key, Func<T> read, Func<T, long> bytes, HistoryLease lease,
        string kind) where T : notnull
    {
        lock (gate)
        {
            if (!items.TryGetValue(key, out var item))
            {
                var value = read();
                item = new(value, bytes(value) + 128);
                items.Add(key, item);
                resident += item.Size;
                switch (kind)
                {
                    case "index": indexes++; break;
                    case "block" or "clock": blocks++; break;
                    default: catalog++; break;
                }
            }
            if (item.Users++ == 0)
            {
                active += item.Size;
                if (item.Node is { List: { } list }) list.Remove(item.Node);
            }
            lease.OnRelease(() =>
            {
                lock (gate)
                {
                    if (--item.Users == 0)
                    {
                        active -= item.Size;
                        // Keep small routing indexes and clock seeks ahead of a
                        // long sequential scan's least recently used payloads.
                        var unused = kind == "block" ? unusedBlocks : unusedMetadata;
                        item.Node = unused.AddLast(key);
                        Trim(budget);
                    }
                }
            });
            Trim(budget);
            return (T)item.Value;
        }
    }

    private sealed class Operation<T, TDemand>
    {
        public readonly CancellationTokenSource Stop = new();
        // Retain every verified source offered to this operation, independently
        // of how long its reader waits. The worker filters canceled series requests.
        public readonly List<TDemand> Demands = [];
        public Task<T> Task = null!;
        public int Users;
    }

    // Verification and preparation can outlive their first caller. The worker owns
    // its connection, staging files and cancellation independently of every reader.
    public T Share<T>(object key, Func<CancellationToken, T> run, CancellationToken token, out bool owner) =>
        Share<T, object>(key, null, (stop, _) => run(stop), token, out owner);

    public T Share<T, TDemand>(object key, TDemand? demand, Func<CancellationToken, Func<TDemand[]>, T> run,
        CancellationToken token, out bool owner) where TDemand : class
    {
        token.ThrowIfCancellationRequested();
        Operation<T, TDemand> operation;
        bool left = false, last = false;
        CancellationTokenRegistration registration;
        lock (gate)
        {
            owner = !work.TryGetValue(key, out var found);
            if (found is Operation<T, TDemand> existing)
            {
                operation = existing;
                joins++;
            }
            else
            {
                operation = new();
                work.Add(key, operation);
            }
            operation.Users++;
            if (demand != null) operation.Demands.Add(demand);
            registration = token.Register(Leave);
            if (owner)
                operation.Task = Task.Run(() => run(operation.Stop.Token, Inputs));
        }
        try
        {
            var result = operation.Task.WaitAsync(token).GetAwaiter().GetResult();
            token.ThrowIfCancellationRequested();
            return result;
        }
        finally
        {
            registration.Dispose();
            Leave();
            if (last)
            {
                // Wait for cleanup outside the cancellation callback, which may run
                // inside the worker itself when a progress listener cancels.
                ((Task)operation.Task).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing).GetAwaiter().GetResult();
                operation.Stop.Dispose();
            }
        }

        TDemand[] Inputs()
        {
            lock (gate) return operation.Demands.ToArray();
        }

        void Leave()
        {
            lock (gate)
            {
                if (left) return;
                left = true;
                last = --operation.Users == 0;
                if (last)
                {
                    work.Remove(key);
                    operation.Stop.Cancel();
                }
            }
        }
    }
}

internal sealed class HistoryLease : IDisposable
{
    private readonly List<Action> release = [];
    public void OnRelease(Action action) => release.Add(action);
    public void Dispose()
    {
        foreach (var action in release) action();
        release.Clear();
    }
}
