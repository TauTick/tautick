using System.Diagnostics;

internal sealed record Options(string Command, string? Retention, string? Task, string? Pr)
{
    public static Options Parse(string[] args)
    {
        const string usage = "Usage: [launch|verify] [--retention discard|on-failure|keep] [--task ID] [--pr ID], or list|clean";
        int i = 0;
        string command = args.Length > 0 && !args[0].StartsWith('-') ? args[i++] : "launch";
        if (command is "list" or "clean" && i == args.Length)
            return new(command, null, null, null);
        if (command is not ("launch" or "verify"))
            throw new ArgumentException(usage);

        var values = new Dictionary<string, string>();
        for (; i < args.Length; i += 2)
        {
            if (i + 1 == args.Length || args[i] is not ("--retention" or "--task" or "--pr")
                || args[i + 1] is not { Length: > 0 and <= 80 } value
                || value.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.'))
                || value.StartsWith('-') || !values.TryAdd(args[i], value))
                throw new ArgumentException(usage);
        }
        return new(command, values.GetValueOrDefault("--retention"), values.GetValueOrDefault("--task"), values.GetValueOrDefault("--pr"));
    }

    public (string Value, string Source) RetentionPreference()
    {
        if (Retention is not null)
            return Validate(Retention, "invocation");
        if (ReadGit("--local") is { } local)
            return Validate(local, "clone");
        if (ReadGit("--global") is { } global)
            return Validate(global, "user");
        return ("discard", "default");
    }

    private static (string, string) Validate(string value, string source) =>
        value is "discard" or "on-failure" or "keep" ? (value, source)
            : throw new ArgumentException($"Invalid {source} retention. Choose discard, on-failure or keep.");

    private static string? ReadGit(string scope)
    {
        using var git = Process.Start(new ProcessStartInfo("git")
        {
            ArgumentList = { "config", scope, "--includes", "--get", "buildhelper.retention" },
            RedirectStandardOutput = true
        })!;
        string value = git.StandardOutput.ReadToEnd();
        git.WaitForExit();
        return git.ExitCode switch
        {
            0 => value.EndsWith('\n') ? value[..^1] : value,
            1 => null,
            _ => throw new IOException($"Could not read Git {scope} buildhelper.retention.")
        };
    }
}
