using System.Diagnostics;
using System.Text;
using Vela.Runtime;

namespace Vela.Runtime.Tests;

/// <summary>Names that strangers write, writes that end whole or not at all, and folders with links.</summary>
public sealed class FileSafetyTests : IDisposable
{
    private const string Line = "core.vela:3:5";
    private readonly string _folder = Directory.CreateTempSubdirectory("vela-files-").FullName;

    private readonly Stack<string> _links = [];

    public void Dispose()
    {
        while (_links.TryPop(out var link))
        {
            Directory.Delete(link);
        }

        Directory.Delete(_folder, recursive: true);
    }

    [Theory]
    [InlineData("photo.png")]
    [InlineData("2026/december/photo.png")]
    [InlineData("año 漢 😀.txt")]
    [InlineData(".hidden")]
    [InlineData("a..b")]
    [InlineData("..a")]
    [InlineData("console.log")]
    [InlineData("com.txt")]
    [InlineData("nullable")]
    public void AnOrdinaryNameStaysInTheFolder(string name)
    {
        var path = VelaIo.Child(_folder, name, Line).Value;

        Assert.Equal(Path.Join(_folder, name), path);
        Assert.StartsWith(_folder + Path.DirectorySeparatorChar, Path.GetFullPath(path), StringComparison.Ordinal);
        Assert.Equal(Path.Join("uploads", name), VelaIo.Child("uploads", name, Line).Value);
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("../secret")]
    [InlineData("..\\secret")]
    [InlineData("a/../../secret")]
    [InlineData("a/..")]
    [InlineData("a/./b")]
    [InlineData("a//b")]
    [InlineData("a/")]
    [InlineData("/etc/passwd")]
    [InlineData("\\Windows")]
    [InlineData("//server/share")]
    [InlineData("\\\\server\\share")]
    [InlineData("\\\\?\\C:\\Windows")]
    [InlineData("a\0.png")]
    public void ANameThatLeavesTheFolderIsRefused(string name) => Assert.True(VelaIo.Child(_folder, name, Line).IsNone);

    [Theory]
    [InlineData("C:\\Windows")]
    [InlineData("C:/Windows")]
    [InlineData("C:secret")]
    [InlineData("photo.png:hidden")]
    [InlineData("photo.png::$DATA")]
    [InlineData("NUL")]
    [InlineData("nul.txt")]
    [InlineData("a/Con")]
    [InlineData("aux .png")]
    [InlineData("com1")]
    [InlineData("COM¹.txt")]
    [InlineData("lpt9.tar.gz")]
    [InlineData("CONIN$")]
    [InlineData("photo.png.")]
    [InlineData("photo.png ")]
    [InlineData(".. ")]
    [InlineData("...")]
    [InlineData("a?.png")]
    [InlineData("a*")]
    [InlineData("a\nb")]
    public void WindowsRefusesTheNamesThatItChanges(string name) =>
        Assert.Equal(OperatingSystem.IsWindows(), VelaIo.Child(_folder, name, Line).IsNone);

    [Fact]
    public void ALinkCannotTakeANameOutside()
    {
        var uploads = Directory.CreateDirectory(Path.Combine(_folder, "uploads")).FullName;
        var outside = Directory.CreateDirectory(Path.Combine(_folder, "uploads-private")).FullName;
        Directory.CreateDirectory(Path.Combine(uploads, "real", "deep"));
        Link(Path.Combine(uploads, "out"), outside);
        Link(Path.Combine(uploads, "in"), Path.Combine(uploads, "real"));

        Assert.True(VelaIo.Child(uploads, "out", Line).IsNone);
        Assert.True(VelaIo.Child(uploads, "out/new.txt", Line).IsNone);
        Assert.Equal(Path.Join(uploads, "in/new.txt"), VelaIo.Child(uploads, "in/new.txt", Line).Value);

        // The folder itself can be a link, and the names inside it are still inside.
        var alias = Path.Combine(_folder, "alias");
        Link(alias, uploads);
        Assert.True(VelaIo.Child(alias, "in/new.txt", Line).HasValue);
        Assert.True(VelaIo.Child(alias, "out/new.txt", Line).IsNone);
    }

    [Fact]
    public void ALinkOfTheSystemIsFollowedLikeTheSystemDoes()
    {
        var uploads = Directory.CreateDirectory(Path.Combine(_folder, "uploads")).FullName;
        Directory.CreateDirectory(Path.Combine(uploads, "real", "deep"));
        Directory.CreateSymbolicLink(Path.Combine(uploads, "up"), "..");
        Directory.CreateSymbolicLink(Path.Combine(uploads, "short"), Path.Combine("real", "deep"));
        Directory.CreateSymbolicLink(Path.Combine(uploads, "above"), Path.Combine("short", "..", "..", ".."));
        Directory.CreateSymbolicLink(Path.Combine(uploads, "loop"), "loop");
        File.CreateSymbolicLink(Path.Combine(uploads, "dangling"), Path.Combine("..", "missing"));

        Assert.True(VelaIo.Child(uploads, "up/a", Line).IsNone);
        Assert.True(VelaIo.Child(uploads, "above/a", Line).IsNone);
        Assert.True(VelaIo.Child(uploads, "loop/a", Line).IsNone);
        Assert.True(VelaIo.Child(uploads, "dangling", Line).IsNone);
        Assert.True(VelaIo.Child(uploads, "short/a", Line).HasValue);
        Assert.True(VelaIo.Child(uploads, "real/deep/a", Line).HasValue);
    }

    [Fact]
    public void BytesAndTextAreReplacedAtOnce()
    {
        var path = Path.Combine(_folder, "data.bin");

        VelaIo.WriteBytesAtomic(path, new byte[] { 0, 255, 13, 10 }, Line);
        Assert.Equal([0, 255, 13, 10], VelaIo.ReadBytes(path, Line).ToArray());
        VelaIo.WriteBytes(path, new byte[] { 1 }, Line);
        Assert.Equal([1], VelaIo.ReadBytes(path, Line).ToArray());
        VelaIo.WriteTextAtomic(path, "ñ" + new string('x', 100_000), Line);
        Assert.Equal(Encoding.UTF8.GetBytes("ñ" + new string('x', 100_000)), VelaIo.ReadBytes(path, Line).ToArray());
        VelaIo.WriteTextAtomic(path, "", Line);
        Assert.Equal(0, VelaIo.FileSize(path, Line));
        Assert.Equal([path], Directory.GetFileSystemEntries(_folder));
    }

    [Fact]
    public void AFailedWriteLeavesTheOldFileAndNothingElse()
    {
        var path = Path.Combine(_folder, "settings.json");
        File.WriteAllText(path, "old");
        var taken = Directory.CreateDirectory(Path.Combine(_folder, "taken")).FullName;

        Assert.EndsWith($"({Line})", Assert.Throws<VelaIoException>(() => VelaIo.WriteTextAtomic(taken, "new", Line)).Message, StringComparison.Ordinal);
        Assert.Throws<VelaIoException>(() => VelaIo.WriteTextAtomic(Path.Combine(_folder, "missing", "a.txt"), "new", Line));
        Assert.Throws<VelaIoException>(() => VelaIo.WriteBytesAtomic("", new byte[1], Line));
        if (OperatingSystem.IsWindows())
        {
            using var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            Assert.Throws<VelaIoException>(() => VelaIo.WriteTextAtomic(path, "new", Line));
        }

        Assert.Equal("old", File.ReadAllText(path));
        Assert.Equal([path, taken], Directory.GetFileSystemEntries(_folder).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task AReaderNeverSeesPartOfAWrite()
    {
        var path = Path.Combine(_folder, "state.txt");
        VelaIo.WriteTextAtomic(path, new string('0', 50_000), Line);
        using var stop = new CancellationTokenSource();
        var reads = 0;
        var reader = Task.Factory.StartNew(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    var text = File.ReadAllText(path);
                    Assert.Equal(new string(text[0], 50_000), text);
                    Interlocked.Increment(ref reads);
                }
                catch (Exception error) when (OperatingSystem.IsWindows() && error is IOException or UnauthorizedAccessException)
                {
                    // For an instant of the rename, Windows does not open the file.
                }

                if (OperatingSystem.IsWindows())
                {
                    // Windows cannot replace a file that somebody always has open.
                    Thread.Sleep(1);
                }
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        try
        {
            // In a busy computer the reader starts late, and a test without a reader checks nothing.
            for (var write = 0; (write < 100 || Volatile.Read(ref reads) < 20) && !reader.IsCompleted; write++)
            {
                VelaIo.WriteTextAtomic(path, new string((char)('0' + (write % 10)), 50_000), Line);
            }
        }
        finally
        {
            await stop.CancelAsync();
        }

        await reader;
        Assert.True(reads >= 20);
        Assert.Equal([path], Directory.GetFileSystemEntries(_folder));
    }

    [Fact]
    public void AWriteWaitsForAReaderThatHasTheFileOpen()
    {
        var path = Path.Combine(_folder, "state.txt");
        File.WriteAllText(path, "old");
        var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);

        // A thread of its own. In a busy computer, a task can start after the second that a write waits.
        var release = new Thread(() =>
        {
            Thread.Sleep(200);
            reader.Dispose();
        });
        release.Start();

        VelaIo.WriteTextAtomic(path, "new", Line);

        release.Join();
        Assert.Equal("new", File.ReadAllText(path));
    }

    [Fact]
    public void AWriteGoesThroughALinkToItsFile()
    {
        var path = Path.Combine(_folder, "real.txt");
        var link = Path.Combine(_folder, "link.txt");
        File.WriteAllText(path, "old");
        File.CreateSymbolicLink(link, "real.txt");

        VelaIo.WriteTextAtomic(link, "new", Line);

        Assert.Equal("new", File.ReadAllText(path));
        Assert.Equal("real.txt", new FileInfo(link).LinkTarget);
    }

    [Fact]
    public void PrivateFilesStayPrivateOnUnix()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var path = Path.Combine(_folder, "private.txt");
        File.WriteAllText(path, "old");
        File.SetUnixFileMode(path, Private);
        VelaIo.WriteTextAtomic(path, "new", Line);
        Assert.Equal(Private, File.GetUnixFileMode(path));
        File.SetUnixFileMode(path, Private | UnixFileMode.GroupRead | UnixFileMode.GroupWrite);
        VelaIo.WriteTextAtomic(path, "new", Line);
        Assert.Equal(Private | UnixFileMode.GroupRead | UnixFileMode.GroupWrite, File.GetUnixFileMode(path));

        var file = VelaIo.TemporaryFile(Line);
        var folder = VelaIo.TemporaryDirectory(Line);
        try
        {
            Assert.Equal(Private, File.GetUnixFileMode(file));
            Assert.Equal(Private | UnixFileMode.UserExecute, File.GetUnixFileMode(folder));
        }
        finally
        {
            File.Delete(file);
            Directory.Delete(folder);
        }
    }

    [Fact]
    public void ATemporaryFolderIsNewAndEmpty()
    {
        var folder = VelaIo.TemporaryDirectory(Line);
        try
        {
            Assert.StartsWith("vela-", Path.GetFileName(folder), StringComparison.Ordinal);
            Assert.Empty(Directory.GetFileSystemEntries(folder));
        }
        finally
        {
            Directory.Delete(folder);
        }
    }

    [Fact]
    public void AChangeHasAMoment()
    {
        var path = Path.Combine(_folder, "a.txt");
        File.WriteAllText(path, "a");
        File.SetLastWriteTimeUtc(path, new DateTime(2026, 12, 23, 10, 0, 0, DateTimeKind.Utc));

        Assert.Equal("2026-12-23T10:00:00Z", VelaIo.ModifiedAt(path, Line).ToString());
        Assert.True(VelaIo.ModifiedAt(_folder, Line) > VelaIo.ModifiedAt(path, Line));
        Assert.EndsWith($"({Line})", Assert.Throws<VelaIoException>(() => VelaIo.ModifiedAt(Path.Combine(_folder, "missing"), Line)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EveryFileOfAFolderIsListedOnce()
    {
        var deep = Directory.CreateDirectory(Path.Combine(_folder, "b", "c")).FullName;
        string[] expected = [Path.Combine(_folder, "a.txt"), Path.Combine(_folder, "b", "z.txt"), Path.Combine(deep, ".hidden")];
        foreach (var path in expected)
        {
            File.WriteAllText(path, "");
        }

        // A folder that contains itself.
        Link(Path.Combine(deep, "again"), _folder);

        Assert.Equal(expected.Order(StringComparer.Ordinal), VelaIo.ListAllFiles(_folder, Line));
        Assert.Throws<VelaIoException>(() => VelaIo.ListAllFiles(Path.Combine(_folder, "missing"), Line));
        Assert.Throws<VelaIoException>(() => VelaIo.ReadBytes(Path.Combine(_folder, "missing"), Line));
        Assert.Throws<VelaIoException>(() => VelaIo.WriteBytes(_folder, default, Line));
    }

    /// <summary>Links a folder. On Windows this is a junction, which everybody can create.</summary>
    private void Link(string link, string target)
    {
        _links.Push(link);
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(link, target);
            return;
        }

        using var process = Process.Start(new ProcessStartInfo("cmd.exe", ["/d", "/c", "mklink", "/J", link, target]) { RedirectStandardOutput = true })!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }
}
