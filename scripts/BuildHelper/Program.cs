using System.Runtime.InteropServices;

try
{
    var options = Options.Parse(args);
    var store = new RunStore();
    if (options.Command is "list" or "clean")
        return store.Recover(options.Command == "clean");

    var (retention, source) = options.RetentionPreference();
    Console.WriteLine($"Retention: {retention} ({source})");
    using var cancellation = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) =>
    {
        e.Cancel = true;
        cancellation.Cancel();
    };
    using var term = OperatingSystem.IsWindows() ? null :
        PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
        {
            context.Cancel = true;
            cancellation.Cancel();
        });

    using var run = store.Start(retention, options.Task, options.Pr);
    return run.Execute(() => Build(run, options.Command, cancellation.Token));
}
catch (Exception error)
{
    Console.Error.WriteLine($"Build helper: {error.Message}");
    return 1;
}

static int Build(BuildRun run, string command, CancellationToken cancellation)
{
    bool verify = command == "verify";
    string target = verify ? "TauTick.slnx" : "src/TauTick.Desktop/TauTick.Desktop.csproj";
    int status = run.Sdk(cancellation, "restore", target, "--locked-mode");
    if (status != 0)
        return status;

    status = run.Sdk(cancellation, "build", target, "-c", "Debug", "--no-restore");
    if (status != 0)
        return status;

    if (!verify)
    {
        // Run the built DLL directly so the recorded process is Desktop itself.
        return run.Launch(cancellation, Path.Combine(run.Artifacts, "bin", "TauTick.Desktop", "debug", "TauTick.Desktop.dll"));
    }

    string reports = run.CreateReports();
    return run.Sdk(cancellation, "test", target, "-c", "Debug", "--no-build", "--no-restore",
        "--results-directory", reports, "-p:TauTickVerification=true");
}
