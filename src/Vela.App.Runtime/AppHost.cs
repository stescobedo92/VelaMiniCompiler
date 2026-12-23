using Vela.Runtime;

namespace Vela.App;

/// <summary>What the user did with a view. The numbers are part of the format that every host sends.</summary>
internal enum ViewEvent
{
    /// <summary>A click, the Enter key in an input, or going back.</summary>
    Action = 1,

    /// <summary>The input has a new text.</summary>
    Text = 2,

    /// <summary>The box or the option has a new value.</summary>
    Number = 3
}

/// <summary>The answer of a server.</summary>
/// <param name="Status">The HTTP status, such as 200.</param>
/// <param name="Body">The body as text.</param>
public sealed record AppResponse(int Status, string Body);

/// <summary>A request to a server.</summary>
public sealed record AppRequest(string Method, string Address, string Body, IReadOnlyList<KeyValuePair<string, string>> Headers, int TimeoutMilliseconds);

/// <summary>What an application needs from the system on which it runs.</summary>
public abstract class AppHost
{
    /// <summary>The host of this process. Without a platform, applications run in memory, as their tests do.</summary>
    public static AppHost Current { get; set; } = OperatingSystem.IsBrowser() ? new BrowserHost() : new MemoryHost();

    /// <summary>The name of the platform, such as <c>web</c>.</summary>
    public abstract string Platform { get; }

    /// <summary>Whether the system has a network connection. It does not say whether a server answers.</summary>
    public virtual bool IsOnline => true;

    /// <summary>Reads a text that <see cref="Save"/> stored on this device.</summary>
    public abstract string? Load(string name);

    /// <summary>Stores a text on this device, or removes it. It returns false when the system refuses.</summary>
    public abstract bool Save(string name, string? text);

    /// <summary>Sends a request. A failure to reach the server is an exception.</summary>
    public abstract Task<AppResponse> SendAsync(AppRequest request);

    /// <summary>Runs work later on the thread that draws the screen.</summary>
    public abstract void Post(Action work);

    /// <summary>Runs work on the thread that draws the screen after some time.</summary>
    public virtual void PostAfter(int milliseconds, Action work) => _ = PostAfterAsync(milliseconds, work);

    /// <summary>Records a problem that the user does not see.</summary>
    public virtual void Report(string message) => Console.Error.WriteLine(message);

    /// <summary>Shows an application. It returns at once where the system owns the main loop.</summary>
    public abstract int Run(AppSession session);

    private async Task PostAfterAsync(int milliseconds, Action work)
    {
        await Task.Delay(milliseconds).ConfigureAwait(false);
        Post(work);
    }

    /// <summary>Turns the name of a stored text into a file name that is valid and unique on every system.</summary>
    internal static string FileName(string name) => Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(name)) + ".txt";
}

/// <summary>Stores texts as files. A write replaces the whole file, so a crash cannot leave half of it.</summary>
internal sealed class FileStorage(string directory)
{
    public string? Load(string name)
    {
        var path = Path.Combine(directory, AppHost.FileName(name));
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    public bool Save(string name, string? text)
    {
        var path = Path.Combine(directory, AppHost.FileName(name));
        try
        {
            if (text is null)
            {
                File.Delete(path);
                return true;
            }

            // On Linux and macOS the other accounts of the computer can read a new file unless its mode says otherwise.
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(directory);
            }
            else
            {
                Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            var temporary = path + ".tmp";
            // A file that a crash left keeps its old mode.
            File.Delete(temporary);
            using (var writer = new StreamWriter(temporary, options))
            {
                writer.Write(text);
            }

            File.Move(temporary, path, overwrite: true);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AppHost.Current.Report($"The text '{name}' was not saved: {exception.Message}");
            return false;
        }
    }
}
