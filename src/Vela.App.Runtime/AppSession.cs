using System.Globalization;
using System.Text;
using Vela.Runtime;

namespace Vela.App;

/// <summary>A running application, as its host sees it. Every member runs on the thread that draws the screen.</summary>
public abstract class AppSession
{
    internal ViewTree Tree { get; } = new();

    /// <summary>Runs after each action that did not come from the host.</summary>
    internal Action? Changed { get; set; }

    /// <summary>Describes the screen again and leaves the changes in <see cref="ViewTree.Patch"/>.</summary>
    internal abstract void Render();

    /// <summary>Handles what the user did. It returns false when the view is not on the screen anymore.</summary>
    internal abstract bool Handle(int id, ViewEvent kind, string text, int number);

    /// <summary>Goes back from the current screen. It returns false when there is nothing to go back to.</summary>
    internal bool GoBack() => BackTarget is { } screen && Handle(screen.Id, ViewEvent.Action, "", 0);

    /// <summary>The innermost screen that has an action to go back.</summary>
    internal MountedView? BackTarget => Tree.Root is { } root ? FindBack(root) : null;

    /// <summary>Describes what is on the screen, one view in each line.</summary>
    internal string Describe()
    {
        var text = new StringBuilder();
        Describe(Tree.Root!, 0, text);
        return text.ToString().TrimEnd('\n');
    }

    private static void Describe(MountedView mounted, int depth, StringBuilder text)
    {
        var view = mounted.View;
        var line = view.Kind switch
        {
            ViewKind.Screen => view.Action is null ? $"== {view.Text} ==" : $"< {view.Text} ==",
            ViewKind.Heading => "# " + view.Text,
            ViewKind.Text => view.Text,
            ViewKind.Button => $"({view.Text})",
            ViewKind.Input => $"{view.Text}: [{(view.Style.HasFlag(ViewStyle.Password) ? new string('*', mounted.Value.Length) : mounted.Value)}]",
            ViewKind.Check => $"[{(mounted.Number == 1 ? 'x' : ' ')}] {view.Text}",
            ViewKind.Select => $"{view.Text}: <{(mounted.Number >= 0 && mounted.Number < mounted.Options.Length ? mounted.Options[mounted.Number] : "")}>",
            ViewKind.Image => $"image {view.Text}",
            ViewKind.Link => $"{view.Text} -> {view.Value}",
            ViewKind.Divider => "---",
            ViewKind.Progress => view.Number < 0 ? "..." : view.Number.ToString(CultureInfo.InvariantCulture) + "%",
            _ => null
        };
        if (line is not null)
        {
            text.Append(' ', depth * 2).Append(line).Append(view.Style.HasFlag(ViewStyle.Disabled) ? " (disabled)" : "").Append('\n');
            depth++;
        }

        mounted.Children?.ForEach(child => Describe(child, view.Kind == ViewKind.Screen ? depth - 1 : depth, text));
    }

    private static MountedView? FindBack(MountedView mounted)
    {
        for (var index = (mounted.Children?.Count ?? 0) - 1; index >= 0; index--)
        {
            if (FindBack(mounted.Children![index]) is { } inner)
            {
                return inner;
            }
        }

        return mounted.View is { Kind: ViewKind.Screen, Action: not null } ? mounted : null;
    }
}

/// <summary>Starts work that ends later with an action.</summary>
public sealed class AppScope<TAction>
{
    private readonly Action<TAction> _dispatch;
    private int _pending;
    private Queue<TAction>? _batch;
    private int _enqueued;

    /// <summary>Queues actions for this update. The session renders once after all updates finish.</summary>
    public void Batch(VelaVector<TAction> actions)
    {
        ArgumentNullException.ThrowIfNull(actions);
        if (actions.Count > 4096 - _enqueued)
        {
            throw new VelaFormatException("An update may enqueue at most 4096 actions.");
        }

        _enqueued += actions.Count;
        foreach (var action in actions.Items)
        {
            (_batch ??= new()).Enqueue(action);
        }
    }

    internal bool TryNext([System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out TAction action)
    {
        action = default;
        return _batch is not null && _batch.TryDequeue(out action);
    }

    internal void EndUpdate()
    {
        _enqueued = 0;
        _batch?.Clear();
    }

    internal AppScope(Action<TAction> dispatch) => _dispatch = dispatch;

    /// <summary>How many tasks have not finished.</summary>
    internal int Pending => _pending;

    /// <summary>Waits for <paramref name="work"/> without blocking the screen, and then sends an action with its result.</summary>
    public void Perform<T>(Task<T> work, Func<T, TAction> next)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(next);
        _pending++;
        _ = PerformAsync(work, next);
    }

    /// <summary>Waits for work that has no result, and then sends an action.</summary>
    public void Perform(Task work, Func<TAction> next)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(next);
        Perform(Finish(work), _ => next());

        static async Task<bool> Finish(Task work)
        {
            await work.ConfigureAwait(false);
            return true;
        }
    }

    /// <summary>Sends an action after some time.</summary>
    public void After(int milliseconds, TAction action)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(milliseconds);
        _pending++;
        AppHost.Current.PostAfter(milliseconds, () =>
        {
            _pending--;
            _dispatch(action);
        });
    }

    private async Task PerformAsync<T>(Task<T> work, Func<T, TAction> next)
    {
        var host = AppHost.Current;
        try
        {
            var result = await work.ConfigureAwait(false);
            host.Post(() =>
            {
                _pending--;
                _dispatch(next(result));
            });
        }
        catch (Exception exception)
        {
            host.Post(() => _pending--);
            host.Report($"A task of the application failed: {exception}");
        }
    }
}

/// <summary>The state of an application, and the functions that change and show it.</summary>
public sealed class AppSession<TState, TAction> : AppSession
{
    private readonly Func<TState, TAction, AppScope<TAction>, TState> _update;
    private readonly Func<TState, View> _view;
    private readonly ViewCache _cache = new();

    internal AppSession(TState state, Func<TState, TAction, AppScope<TAction>, TState> update, Func<TState, View> view, Option<TAction> start)
    {
        State = state;
        _update = update;
        _view = view;
        Scope = new AppScope<TAction>(action =>
        {
            Dispatch(action);
            Changed?.Invoke();
        });
        if (start.TryGetValue(out var first))
        {
            Update(first);
        }

        Render();
    }

    internal TState State { get; private set; }

    internal AppScope<TAction> Scope { get; }

    internal void Dispatch(TAction action)
    {
        Update(action);
        Render();
    }

    private void Update(TAction action)
    {
        try
        {
            State = _update(State, action, Scope);
            while (Scope.TryNext(out var next))
            {
                State = _update(State, next, Scope);
            }
        }
        finally
        {
            Scope.EndUpdate();
        }
    }

    internal override void Render()
    {
        var previous = VelaView.CurrentCache;
        VelaView.CurrentCache = _cache;
        try
        {
            Tree.Update(_view(State) ?? throw new InvalidOperationException("The view function returned nothing."));
        }
        finally
        {
            VelaView.CurrentCache = previous;
            _cache.EndRender();
        }
    }

    internal override bool Handle(int id, ViewEvent kind, string text, int number)
    {
        if (Tree.Find(id) is not { } mounted || mounted.View.Style.HasFlag(ViewStyle.Disabled))
        {
            return false;
        }

        var view = mounted.View;
        switch (kind)
        {
            case ViewEvent.Action when view.Action is TAction action:
                Dispatch(action);
                return true;
            case ViewEvent.Text when view.Change is Func<string, TAction> change:
                Tree.InputChanged = true;
                mounted.Value = text;
                Dispatch(change(text));
                return true;
            case ViewEvent.Number when view.Change is Func<bool, TAction> change:
                Tree.InputChanged = true;
                mounted.Number = number == 0 ? 0 : 1;
                Dispatch(change(number != 0));
                return true;
            case ViewEvent.Number when view.Change is Func<int, TAction> change && (uint)number < (uint)mounted.Options.Length:
                Tree.InputChanged = true;
                mounted.Number = number;
                Dispatch(change(number));
                return true;
            default:
                return false;
        }
    }
}

/// <summary>The functions of <c>vela.core.app</c> that run an application and use the device.</summary>
public static class VelaApp
{
    /// <summary>Shows an application and handles its actions until it is closed.</summary>
    public static int Run<TState, TAction>(TState state, Func<TState, TAction, AppScope<TAction>, TState> update, Func<TState, View> view, Option<TAction> start) =>
        AppHost.Current.Run(new AppSession<TState, TAction>(state, update, view, start));

    /// <summary>Adapts an update function that starts no work.</summary>
    public static Func<TState, TAction, AppScope<TAction>, TState> Update<TState, TAction>(Func<TState, TAction, TState> update) =>
        (state, action, _) => update(state, action);

    /// <summary>Gives each test its own device, without stored texts or work of the test before it.</summary>
    public static void BeginTest() => AppHost.Current = new MemoryHost();

    /// <summary>Runs an application in memory for a test.</summary>
    public static AppTest<TState, TAction> Test<TState, TAction>(TState state, Func<TState, TAction, AppScope<TAction>, TState> update, Func<TState, View> view, Option<TAction> start) =>
        new(state, update, view, start);

    /// <summary>The name of the platform: <c>web</c>, <c>android</c>, <c>desktop</c>, or <c>test</c>.</summary>
    public static string Platform() => AppHost.Current.Platform;

    /// <summary>Whether the device has a network connection.</summary>
    public static bool IsOnline() => AppHost.Current.IsOnline;

    /// <summary>Reads a text stored on this device.</summary>
    public static Option<string> Load(string name) => AppHost.Current.Load(Name(name)) is { } text ? Option.Some(text) : default;

    /// <summary>Stores a text on this device. It returns false when the system refuses, for example because the disk is full.</summary>
    public static bool Save(string name, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return AppHost.Current.Save(Name(name), text);
    }

    /// <summary>Removes a stored text.</summary>
    public static bool Remove(string name) => AppHost.Current.Save(Name(name), null);

    /// <summary>Sends a request to a server. The error describes why there was no answer.</summary>
    public static async Task<Result<AppResponse, string>> RequestAsync(string method, string address, string body, VelaHashMap<string, string>? headers, int timeoutMilliseconds)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        ArgumentNullException.ThrowIfNull(address);
        ArgumentNullException.ThrowIfNull(body);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeoutMilliseconds);
        var list = new List<KeyValuePair<string, string>>();
        if (headers is not null)
        {
            foreach (var (name, value) in headers)
            {
                // A line break would let a value add headers of its own.
                if (name.AsSpan().ContainsAny('\r', '\n', ':') || value.AsSpan().ContainsAny('\r', '\n'))
                {
                    return Result.Fail<AppResponse, string>($"The header '{name}' contains characters that are not valid.");
                }

                list.Add(new(name, value));
            }
        }

        try
        {
            return Result.Ok<AppResponse, string>(await AppHost.Current.SendAsync(new AppRequest(method, address, body, list, timeoutMilliseconds)).ConfigureAwait(false));
        }
        catch (Exception exception)
        {
            return Result.Fail<AppResponse, string>(exception.Message);
        }
    }

    private static string Name(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(name.Length, 60, nameof(name));
        return name;
    }
}
