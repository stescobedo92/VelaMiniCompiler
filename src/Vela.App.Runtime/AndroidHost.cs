using System.Collections.Concurrent;
using System.Text;

namespace Vela.App;

/// <summary>
/// Shows an application with the widgets of Android. The program is a native library, and <c>VelaActivity.java</c> has the
/// other half. Java always starts the calls: a thread of Java waits in <see cref="Next"/> for the commands of the program,
/// so the library never has to attach its own threads to the virtual machine.
/// </summary>
public sealed unsafe class AndroidHost : AppHost
{
    private const byte RunWorkCommand = 1;
    private const byte RequestCommand = 2;
    private const byte ReportCommand = 3;

    private static AndroidHost? _host;
    private readonly FileStorage _storage;
    private readonly Queue<byte[]> _commands = new();
    private readonly ConcurrentQueue<Action> _work = new();
    private readonly ConcurrentDictionary<int, TaskCompletionSource<AppResponse>> _requests = new();
    private AppSession? _session;
    private int _lastRequest;
    private volatile bool _isOnline = true;
    private bool _hasChanged;

    private AndroidHost(string directory) => _storage = new FileStorage(directory);

    /// <inheritdoc/>
    public override string Platform => "android";

    /// <inheritdoc/>
    public override bool IsOnline => _isOnline;

    /// <inheritdoc/>
    public override string? Load(string name) => _storage.Load(name);

    /// <inheritdoc/>
    public override bool Save(string name, string? text) => _storage.Save(name, text);

    /// <inheritdoc/>
    public override void Report(string message) => Send([ReportCommand, .. Encoding.UTF8.GetBytes(message)]);

    /// <inheritdoc/>
    public override void Post(Action work)
    {
        _work.Enqueue(work);
        Send([RunWorkCommand]);
    }

    /// <inheritdoc/>
    public override Task<AppResponse> SendAsync(AppRequest request)
    {
        var id = Interlocked.Increment(ref _lastRequest);
        var completion = new TaskCompletionSource<AppResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        _requests[id] = completion;
        var command = new PatchWriter();
        command.Write((PatchOperation)RequestCommand, id, request.TimeoutMilliseconds);
        command.Write(request.Method);
        command.Write(request.Address);
        command.Write(request.Body);
        command.Write(request.Headers.Count);
        foreach (var (name, value) in request.Headers)
        {
            command.Write(name);
            command.Write(value);
        }

        Send(command.Written.ToArray());
        return completion.Task;
    }

    /// <inheritdoc/>
    public override int Run(AppSession session)
    {
        _session = session;
        session.Changed = () => _hasChanged = true;
        return 0;
    }

    private void Send(byte[] command)
    {
        lock (_commands)
        {
            _commands.Enqueue(command);
            Monitor.Pulse(_commands);
        }
    }

    /// <summary>Starts the program the first time, and returns the whole screen.</summary>
    public static nint Start(nint env, nint directory, Func<int> main)
    {
        ArgumentNullException.ThrowIfNull(main);
        return Protect(env, () =>
        {
            if (_host is null)
            {
                _host = new AndroidHost(Encoding.UTF8.GetString(Read(env, directory)));
                Current = _host;
                main();
                if (_host._session is null)
                {
                    throw new InvalidOperationException("The main function ended without calling app.run.");
                }

                return Screen(env, _host._session);
            }

            // Android created the activity again in the same process.
            _host._session!.Tree.Mount();
            return Screen(env, _host._session);
        });
    }

    /// <summary>Handles what the user did, and returns the changes of the screen.</summary>
    public static nint Handle(nint env, int id, int kind, nint text, int number) =>
        Protect(env, () => _host?._session is { } session && session.Handle(id, (ViewEvent)kind, text == 0 ? "" : Encoding.UTF8.GetString(Read(env, text)), number)
            ? Screen(env, session) : 0);

    /// <summary>Goes back, or returns null when Android has to leave the application.</summary>
    public static nint Back(nint env) => Protect(env, () => _host?._session is { } session && session.GoBack() ? Screen(env, session) : 0);

    /// <summary>Runs one piece of the work that waits for the thread of the screen.</summary>
    public static nint RunWork(nint env) => Protect(env, () =>
    {
        if (_host is not { _session: { } session } host || !host._work.TryDequeue(out var work))
        {
            return 0;
        }

        host._hasChanged = false;
        work();
        return host._hasChanged ? Screen(env, session) : 0;
    });

    /// <summary>Waits for the next command of the program.</summary>
    public static nint Next(nint env) => Protect(env, () =>
    {
        var commands = _host!._commands;
        lock (commands)
        {
            while (commands.Count == 0)
            {
                Monitor.Wait(commands);
            }

            return Write(env, commands.Dequeue());
        }
    });

    /// <summary>Receives the answer to a request. Status 0 means that the body describes a failure.</summary>
    public static void Respond(nint env, int id, int status, nint body) => Protect(env, () =>
    {
        if (_host!._requests.TryRemove(id, out var completion))
        {
            var text = Encoding.UTF8.GetString(Read(env, body));
            if (status == 0)
            {
                completion.SetException(new HttpRequestException(text));
            }
            else
            {
                completion.SetResult(new AppResponse(status, text));
            }
        }

        return 0;
    });

    /// <summary>Receives whether the device has a network connection.</summary>
    public static void SetOnline(int isOnline)
    {
        if (_host is { } host)
        {
            host._isOnline = isOnline != 0;
        }
    }

    /// <summary>An exception cannot cross to Java, so Java receives one of its own with the same text.</summary>
    private static nint Protect(nint env, Func<nint> work)
    {
        try
        {
            return work();
        }
        catch (Exception exception)
        {
            var functions = *(nint**)env;
            fixed (byte* name = "java/lang/IllegalStateException"u8)
            fixed (byte* message = Encoding.UTF8.GetBytes(Printable(exception.ToString()) + '\0'))
            {
                var type = ((delegate* unmanaged<nint, byte*, nint>)functions[6])(env, name);
                _ = ((delegate* unmanaged<nint, nint, byte*, int>)functions[14])(env, type, message);
            }

            return 0;
        }

        // ThrowNew reads a variant of UTF-8 in which some characters are invalid.
        static string Printable(string text) => string.Create(text.Length, text, static (target, source) =>
        {
            for (var index = 0; index < source.Length; index++)
            {
                target[index] = source[index] is '\n' or (>= ' ' and <= '~') ? source[index] : '?';
            }
        });
    }

    /// <summary>The first byte says whether the button to go back has something to do.</summary>
    private static nint Screen(nint env, AppSession session)
    {
        var patch = session.Tree.Patch;
        var bytes = new byte[patch.Length + 1];
        bytes[0] = session.BackTarget is null ? (byte)0 : (byte)1;
        patch.CopyTo(bytes.AsSpan(1));
        return Write(env, bytes);
    }

    private static byte[] Read(nint env, nint array)
    {
        var functions = *(nint**)env;
        var length = ((delegate* unmanaged<nint, nint, int>)functions[171])(env, array);
        var bytes = new byte[length];
        fixed (byte* target = bytes)
        {
            ((delegate* unmanaged<nint, nint, int, int, byte*, void>)functions[200])(env, array, 0, length, target);
        }

        return bytes;
    }

    private static nint Write(nint env, byte[] bytes)
    {
        var functions = *(nint**)env;
        var array = ((delegate* unmanaged<nint, int, nint>)functions[176])(env, bytes.Length);
        if (array != 0)
        {
            fixed (byte* source = bytes)
            {
                ((delegate* unmanaged<nint, nint, int, int, byte*, void>)functions[208])(env, array, 0, bytes.Length, source);
            }
        }

        return array;
    }
}
