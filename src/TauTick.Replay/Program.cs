using TauTick.Replay;

if (args is ["history", .. var history])
    return await HistoryCommand.RunAsync(history, Console.Out, Console.Error);
return ReplayCommand.Run(args, Console.Out, Console.Error);
