using System.Diagnostics;
using System.IO.Enumeration;
using System.Text.Json;

internal sealed class BuildRun(RunStore store, Owner initial, FileStream record) : IDisposable
{
    private Owner owner = initial;

    public string Artifacts => Path.Combine(owner.Directory, "artifacts");
    public string CreateReports() => store.CreateReports(owner.Directory);

    public int Execute(Func<int> action)
    {
        int status = 1;
        try
        {
            Save(owner);
            using var lease = WorkerLease.Start(owner.Directory);
            Console.WriteLine($"Run: {owner.Directory}");
            status = action();
            return status;
        }
        finally
        {
            try
            {
                Save(owner with { ExitCode = status });
                record.Dispose();
                store.Inspect(owner.Directory, clean: true, owner);
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"Cleanup failed at {owner.Directory}: {error.Message}");
            }
        }
    }

    public int Sdk(CancellationToken cancellation, params string[] arguments)
    {
        // Share the bootstrap's environment policy. Unrelated environment
        // variables can become MSBuild properties before project evaluation.
        var allowed = File.ReadAllLines("scripts/BuildHelper/sdk-environment.txt");
        var start = new ProcessStartInfo("dotnet", arguments);
        foreach (string key in start.Environment.Keys.ToArray())
            if (!allowed.Any(pattern => FileSystemName.MatchesSimpleExpression(pattern, key, ignoreCase: true)))
                start.Environment.Remove(key);

        start.ArgumentList.Add("-noAutoResponse");
        // Keep workers in this process tree so they inherit the worker lease.
        start.ArgumentList.Add("--disable-build-servers");
        start.ArgumentList.Add("--artifacts-path");
        start.ArgumentList.Add(Artifacts);
        return ExecuteCommand(cancellation, start);
    }

    public int Launch(CancellationToken cancellation, string assembly) =>
        ExecuteCommand(cancellation, new ProcessStartInfo("dotnet", [assembly]));

    private int ExecuteCommand(CancellationToken cancellation, ProcessStartInfo start)
    {
        if (cancellation.IsCancellationRequested)
            return 130;

        // A crash between spawn and recording the PID must never authorize cleanup.
        Save(owner with { Child = null });
        using var child = new Process { StartInfo = start };
        try
        {
            child.Start();
        }
        catch
        {
            Save(owner with { Child = 0 });
            throw;
        }

        try
        {
            Save(owner with { Child = child.Id });
            child.WaitForExitAsync(cancellation).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            return 130;
        }
        finally
        {
            if (!child.HasExited)
            {
                try { child.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (child.HasExited) { }
                child.WaitForExit();
            }
            owner = owner with { Child = 0 };
        }
        return child.ExitCode;
    }

    private void Save(Owner state)
    {
        owner = state;
        record.Position = 0;
        JsonSerializer.Serialize(record, owner);
        record.SetLength(record.Position);
        record.Flush();
    }

    public void Dispose() => record.Dispose();
}
