using AirpodController.Probe;

if (args is [] or ["--help" or "-h" or "/?"])
{
    Console.WriteLine(Options.Help);
    return 0;
}

if (Options.Parse(args) is null)
{
    Console.Error.WriteLine("Not understood. Run with --help to see the actions.");
    return 2;
}

Console.Error.WriteLine("Connecting is not implemented yet.");
return 1;
