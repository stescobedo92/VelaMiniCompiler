using System.Text;
using Vela.Backend;

/// <summary>Writes the files of the commands that read a project without running it, such as <c>vela doc</c>.</summary>
internal static class OutputFiles
{
    /// <summary>The limit of Linux for the links of one path. It also ends the ones that name each other.</summary>
    private const int MaxLinks = 40;

    /// <summary>Writes a text file and replaces a previous one.</summary>
    /// <exception cref="VelaPackageException">The path goes through a link of the working folder.</exception>
    internal static void WriteText(string path, string text)
    {
        RequireNoLinks(path);
        File.WriteAllText(path, text, new UTF8Encoding(false));
    }

    /// <summary>Writes a text file and replaces a previous one, unless the user stops the command.</summary>
    /// <exception cref="VelaPackageException">The path goes through a link of the working folder.</exception>
    internal static Task WriteTextAsync(string path, string text, CancellationToken cancellation)
    {
        RequireNoLinks(path);
        return File.WriteAllTextAsync(path, text, cancellation);
    }

    /// <summary>
    /// Checks that a path does not go through a link that is inside the working folder. Those links come with the sources of a
    /// project, so they do not decide where a command writes. The ones of other folders belong to the user.
    /// </summary>
    /// <exception cref="VelaPackageException">The path goes through one of those links.</exception>
    internal static void RequireNoLinks(string path) => Resolve(path, Resolve(Directory.GetCurrentDirectory(), null));

    /// <summary>Returns a path without links. The last parts of it may not exist.</summary>
    /// <param name="path">The path to follow.</param>
    /// <param name="working">The folder, without links, whose links are refused, or null to follow all of them.</param>
    private static string Resolve(string path, string? working)
    {
        path = Path.GetFullPath(path);
        var current = Path.GetPathRoot(path)!;
        var pending = new Stack<string>();
        Add(path[current.Length..]);
        for (var links = 0; pending.TryPop(out var name);)
        {
            if (name is "." or "..")
            {
                current = name == "." ? current : Path.GetDirectoryName(current) ?? current;
                continue;
            }

            var next = Path.Combine(current, name);

            // Other reparse points, such as the files of OneDrive, have no target.
            if (new FileInfo(next).LinkTarget is not { } target)
            {
                current = next;
                continue;
            }

            if (working is not null && IsInside(working, next))
            {
                throw new VelaPackageException($"'{next}' is a link, and Vela does not write through the links of the working folder. Remove it, or choose another place with --output.");
            }

            if (++links > MaxLinks)
            {
                throw new VelaPackageException($"'{path}' has too many links.");
            }

            if (Path.IsPathRooted(target))
            {
                var root = Path.GetPathRoot(target)!;
                current = Path.GetFullPath(root, current);
                target = target[root.Length..];
            }

            Add(target);
        }

        return current;

        void Add(string parts)
        {
            foreach (var part in parts.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries).Reverse())
            {
                pending.Push(part);
            }
        }
    }

    private static bool IsInside(string folder, string path)
    {
        var relative = Path.GetRelativePath(folder, path);
        return !Path.IsPathRooted(relative) && relative.Split(Path.DirectorySeparatorChar)[0] != "..";
    }
}
