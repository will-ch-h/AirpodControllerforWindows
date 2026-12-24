using AirpodController.Probe;

if (args is [] or ["--help" or "-h" or "/?"])
{
    Console.WriteLine(Options.Help);
    return 0;
}

if (Options.Parse(args) is not { } options)
{
    Console.Error.WriteLine("Not understood. Run with --help to see the actions.");
    return 2;
}

using CancellationTokenSource stop = new();
Console.CancelKeyPress += (_, e) =>
{
    // Leave through the normal path, so the channel is closed properly.
    e.Cancel = true;
    stop.Cancel();
};
if (options.Limit is { } limit)
{
    stop.CancelAfter(limit);
}

Output output = new();
try
{
    return await new Connection(output, options.Command).RunAsync(stop.Token) ? 0 : 1;
}
catch (OperationCanceledException)
{
    output.Line("Stopped");

    // For watch this is the normal end. A setting that was not confirmed in time is a failure.
    return options.Command is null ? 0 : 1;
}
