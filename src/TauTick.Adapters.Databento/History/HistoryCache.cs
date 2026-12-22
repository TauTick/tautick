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
    private readonly LinkedList<object> unusedScan = [];
    private long scanBytes;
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

    // Transfer an evicted payload directly to its next fill. Only zero-user
    // entries are linked here. No pool retains memory outside the cache budget.
    private byte[]? Trim(long target, int reuseLength = 0)
    {
        byte[]? buffer = null;
        // Long scans should not replace a day's hot blocks with a trailing
        // fraction of a month. Keep a rolling quarter of the target for them.
        while (resident > target || scanBytes > budget / 4)
        {
            var oldest = unusedScan.First ?? (resident > target ? unusedBlocks.First ?? unusedMetadata.First : null);
            if (oldest == null) break;
            items.Remove(oldest.Value, out var item);
            resident -= item!.Size;
            if (item.Unused == unusedScan) scanBytes -= item.Size;
            oldest.List!.RemoveFirst();
            if (reuseLength > 0 && buffer == null && item.Value is Lazy<byte[]> block && block.Value.Length == reuseLength)
                buffer = block.Value;
        }
        return buffer;
    }

    private sealed class Item(object value, long size, LinkedList<object> unused)
    {
        public object Value => value;
        public long Size => size;
        public LinkedList<object> Unused = unused;
        public int Users;
        public LinkedListNode<object>? Node;
    }

    public T Acquire<T>(object key, Func<T> read, Func<T, long> bytes, HistoryLease lease,
        string kind) where T : notnull
    {
        lock (gate)
        {
            if (!items.TryGetValue(key, out var item))
            {
                var value = read();
                item = new(value, bytes(value) + 128, unusedMetadata);
                items.Add(key, item);
                resident += item.Size;
                if (kind == "index") indexes++;
                else catalog++;
            }
            Hold(item);
            lease.OnRelease(() => Release(key, item));
            Trim(budget);
            return (T)item.Value;
        }
    }

    // Reserve the entire decoded size before starting I/O. Concurrent readers
    // of this key join one fill, while unrelated reads and releases can proceed.
    public byte[] AcquireBlock(object key, int length, Action<byte[]> decode, HistoryLease lease, bool clock, bool scan)
    {
        Item item;
        lock (gate)
        {
            if (!items.TryGetValue(key, out item!))
            {
                long size = length + 128L;
                var unused = clock ? unusedMetadata : scan ? unusedScan : unusedBlocks;
                if (unused == unusedScan) scanBytes += size;
                var buffer = Trim(budget - size, length);
                var fill = new Lazy<byte[]>(() =>
                {
                    var bytes = buffer ?? new byte[length];
                    decode(bytes);
                    lock (gate) blocks++;
                    return bytes;
                });
                item = new(fill, size, unused);
                items.Add(key, item);
                resident += size;
            }
            else if (!scan && item.Unused == unusedScan)
            {
                // A short query has independently reused this block.
                scanBytes -= item.Size;
                item.Unused = unusedBlocks;
            }
            Hold(item);
        }

        byte[] data;
        try { data = ((Lazy<byte[]>)item.Value).Value; }
        catch
        {
            // Every waiter observes the failed fill. Only the first removes its
            // charge, and a late waiter must never remove a successful retry.
            lock (gate)
            {
                if (items.GetValueOrDefault(key) == item)
                {
                    items.Remove(key);
                    active -= item.Size;
                    resident -= item.Size;
                    if (item.Unused == unusedScan) scanBytes -= item.Size;
                }
            }
            throw;
        }
        lease.OnRelease(() => Release(key, item));
        return data;
    }

    private void Hold(Item item)
    {
        if (item.Users++ != 0) return;
        active += item.Size;
        if (item.Node is { List: { } list }) list.Remove(item.Node);
    }

    private void Release(object key, Item item)
    {
        lock (gate)
        {
            if (--item.Users != 0) return;
            active -= item.Size;
            item.Node ??= new(key);
            item.Unused.AddLast(item.Node);
            Trim(budget);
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
