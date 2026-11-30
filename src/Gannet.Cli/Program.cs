using Gannet.Cli;

return await new CliApp(Console.Out, Console.Error, () => CliHost.Build()).RunAsync(args);
