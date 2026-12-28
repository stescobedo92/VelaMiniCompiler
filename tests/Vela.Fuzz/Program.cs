using SharpFuzz;

namespace Vela.Fuzz;

/// <summary>
/// Fuzz targets for every entry point that reads data Vela does not control. <c>eng/tests/fuzz.sh</c> drives it.
/// </summary>
internal static class Program
{

    private static readonly SortedDictionary<string, Func<FuzzTarget>> Targets = new(StringComparer.Ordinal)
    {
        ["archive"] = static () => new ArchiveTarget(),
        ["dap"] = static () => new DebugAdapterTarget(),
        ["lock"] = static () => new LockTarget(),
        ["lsp"] = static () => new LanguageServerTarget(),
        ["manifest"] = static () => new ManifestTarget(),
        ["source"] = static () => new SourceTarget(),
        ["tuf"] = static () => new TufTarget(),
        ["planted-crash"] = static () => PlantedTarget.Crash,
        ["planted-hang"] = static () => PlantedTarget.Hang,
        ["planted-memory"] = static () => PlantedTarget.Memory,
        ["planted-stack"] = static () => PlantedTarget.Stack
    };

    private static int Main(string[] args)
    {
        if (args is ["list"])
        {
            Console.WriteLine(string.Join('\n', Targets.Keys));
            return 0;
        }

        if (args is [var name, .. var rest] && Targets.TryGetValue(name, out var create))
        {
            try
            {
                switch (rest)
                {
                    case []:
                        Fuzz(create);
                        return 0;
                    case ["seeds", var repository, var destination]:
                        WriteSeeds(create(), repository, destination);
                        return 0;
                    case ["replay", .. var files]:
                        Replay(create(), files);
                        return 0;
                }
            }
            finally
            {
                ScratchFolder.DeleteRoot();
            }
        }

        Console.Error.WriteLine("Usage: Vela.Fuzz list | TARGET | TARGET seeds REPOSITORY DESTINATION | TARGET replay FILE...");
        return 2;
    }

    private static void Fuzz(Func<FuzzTarget> create)
    {
        FuzzTarget? target = null;

        // The debug adapter reports each rejected message on standard error, once for almost every input.
        var error = Console.Error;
        Console.SetError(TextWriter.Null);
        Fuzzer.LibFuzzer.Run(data =>
        {
            try
            {
                // Instrumented code, which a constructor can call too, needs the coverage map that exists only in here.
                target ??= create();
                target.Run(data);
            }
            catch
            {
                Console.SetError(error);
                throw;
            }
        });
    }

    private static void WriteSeeds(FuzzTarget target, string repository, string destination)
    {
        Directory.CreateDirectory(destination);
        var index = 0;
        foreach (var seed in target.Seeds(repository))
        {
            File.WriteAllBytes(Path.Combine(destination, $"seed-{index++:d3}"), seed);
        }

        Console.WriteLine($"{index} seeds");
    }

    private static void Replay(FuzzTarget target, string[] files)
    {
        foreach (var file in files)
        {
            target.Run(File.ReadAllBytes(file));
            Console.WriteLine($"ok {file}");
        }
    }
}
