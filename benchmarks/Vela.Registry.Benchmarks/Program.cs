using Vela.Registry.Benchmarks;

if (args is ["seed", var count] && int.TryParse(count, out var packages) && packages is > 0 and <= 100_000)
{
    return await SeedData.RunAsync(packages);
}

if (args is ["bench", var address] && Uri.TryCreate(address, UriKind.Absolute, out var server))
{
    return await LoadTest.RunAsync(server);
}

Console.Error.WriteLine(
    """
    Development tool for vela-registry; never point it at a real registry.
      seed COUNT   fill the registry configured by Registry__* with COUNT invented packages (stop the server first)
      bench URL    measure search, details and downloads of a running server, e.g. http://localhost:5080/
    """);
return 2;
