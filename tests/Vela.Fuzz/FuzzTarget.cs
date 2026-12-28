using System.Text;

namespace Vela.Fuzz;

/// <summary>One entry point that reads data Vela does not control.</summary>
/// <remarks>
/// <see cref="Run"/> returns when the input was handled, with a result or with an error the entry point documents.
/// Anything else (another exception, a stack overflow, a broken invariant) must escape: that is the finding.
/// </remarks>
internal abstract class FuzzTarget
{
    public abstract void Run(ReadOnlySpan<byte> data);

    /// <summary>Valid inputs taken from the repository, so that fuzzing starts past the first checks.</summary>
    public virtual IEnumerable<byte[]> Seeds(string repository) => [];

    protected static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    protected static IEnumerable<byte[]> Files(string repository, string pattern, int maximumBytes) =>
        Directory.EnumerateFiles(Path.Combine(repository, "examples"), pattern, SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal)
            .Select(File.ReadAllBytes)
            .Where(content => content.Length <= maximumBytes);

    protected static void Require(bool condition, string invariant)
    {
        if (!condition)
        {
            throw new BrokenInvariantException(invariant);
        }
    }
}

/// <summary>An entry point accepted an input but broke a promise it documents.</summary>
internal sealed class BrokenInvariantException(string message) : Exception(message);

/// <summary>A folder for one input, removed afterwards.</summary>
internal sealed class ScratchFolder : IDisposable
{
    private static readonly string Root = Directory.CreateTempSubdirectory("vela-fuzz-").FullName;
    private static long _next;

    public string Path { get; } = System.IO.Path.Combine(Root, Interlocked.Increment(ref _next).ToString("x", null));

    public ScratchFolder() => Directory.CreateDirectory(Path);

    public string Write(string name, ReadOnlySpan<byte> content)
    {
        var path = System.IO.Path.Combine(Path, name);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        return path;
    }

    public void Dispose() => Directory.Delete(Path, recursive: true);

    /// <summary>Removes the parent of every scratch folder when the process ends.</summary>
    public static void DeleteRoot() => Directory.Delete(Root, recursive: true);
}
