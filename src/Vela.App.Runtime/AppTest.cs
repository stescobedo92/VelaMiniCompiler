using System.Collections.Concurrent;
using Vela.Runtime;

namespace Vela.App;

/// <summary>Runs applications without a screen. Stored texts live as long as the host.</summary>
internal sealed class MemoryHost : AppHost
{
    private readonly ConcurrentDictionary<string, string> _texts = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<Action> _work = new();

    public override string Platform => "test";

    /// <summary>The answers that a test prepared, by method and address.</summary>
    public ConcurrentDictionary<string, AppResponse> Responses { get; } = new(StringComparer.Ordinal);

    public override string? Load(string name) => _texts.GetValueOrDefault(name);

    public override bool Save(string name, string? text)
    {
        if (text is null)
        {
            _texts.TryRemove(name, out _);
        }
        else
        {
            _texts[name] = text;
        }

        return true;
    }

    public override Task<AppResponse> SendAsync(AppRequest request) =>
        Responses.TryGetValue($"{request.Method} {request.Address}", out var response)
            ? Task.FromResult(response)
            : Task.FromException<AppResponse>(new HttpRequestException($"The test has no answer for '{request.Method} {request.Address}'."));

    public override void Post(Action work) => _work.Enqueue(work);

    public override int Run(AppSession session) =>
        throw new InvalidOperationException("An application needs a platform. Build it with --target web, android or desktop, or use app.test in a test.");

    /// <summary>Runs the work that is waiting. It returns false when there was none.</summary>
    public bool RunPending()
    {
        var hasWork = false;
        while (_work.TryDequeue(out var work))
        {
            hasWork = true;
            work();
        }

        return hasWork;
    }
}

/// <summary>An application in memory. A test uses it as a person would: it finds a view by its text.</summary>
public sealed class AppTest<TState, TAction>
{
    private readonly AppSession<TState, TAction> _session;
    private readonly MemoryHost _host;

    internal AppTest(TState state, Func<TState, TAction, AppScope<TAction>, TState> update, Func<TState, View> view, Option<TAction> start)
    {
        _host = AppHost.Current as MemoryHost ?? throw new InvalidOperationException("app.test runs only in tests.");
        _session = new AppSession<TState, TAction>(state, update, view, start);
    }

    /// <summary>The current state.</summary>
    public TState State => _session.State;

    /// <summary>Sends an action directly.</summary>
    public void Send(TAction action) => _session.Dispatch(action);

    /// <summary>Clicks the button with this text.</summary>
    public void Click(string text) => Handle(Find(ViewKind.Button, text), ViewEvent.Action, "", 0);

    /// <summary>Replaces the text of the input with this label.</summary>
    public void Write(string label, string text) => Handle(Find(ViewKind.Input, label), ViewEvent.Text, text, 0);

    /// <summary>Presses Enter in the input with this label.</summary>
    public void Submit(string label) => Handle(Find(ViewKind.Input, label), ViewEvent.Action, "", 0);

    /// <summary>Checks or clears the box with this label.</summary>
    public void Check(string label, bool isChecked) => Handle(Find(ViewKind.Check, label), ViewEvent.Number, "", isChecked ? 1 : 0);

    /// <summary>Chooses an option of the list with this label.</summary>
    public void Choose(string label, string option)
    {
        var select = Find(ViewKind.Select, label);
        var index = Array.IndexOf(select.Options, option);
        if (index < 0)
        {
            throw new InvalidOperationException($"'{label}' has no option '{option}'. Its options are: {string.Join(", ", select.Options)}.");
        }

        Handle(select, ViewEvent.Number, "", index);
    }

    /// <summary>Goes back. It returns false when the screen has nothing to go back to.</summary>
    public bool Back() => _session.GoBack();

    /// <summary>Prepares the answer to a request.</summary>
    public void Respond(string method, string address, int status, string body) => _host.Responses[$"{method} {address}"] = new AppResponse(status, body);

    /// <summary>Waits until the tasks and the delayed actions of the application have finished.</summary>
    public async Task SettleAsync(int timeoutMilliseconds = 5000)
    {
        var limit = Environment.TickCount64 + timeoutMilliseconds;
        while (_host.RunPending() || _session.Scope.Pending > 0)
        {
            if (Environment.TickCount64 > limit)
            {
                throw new TimeoutException($"{_session.Scope.Pending} task(s) of the application did not finish in {timeoutMilliseconds} ms.");
            }

            await Task.Delay(1).ConfigureAwait(false);
        }
    }

    /// <summary>Describes what is on the screen, one view in each line.</summary>
    public string Screen() => _session.Describe();

    private void Handle(MountedView view, ViewEvent kind, string text, int number)
    {
        if (!_session.Handle(view.Id, kind, text, number))
        {
            throw new InvalidOperationException($"'{view.View.Text}' does not accept this now. The screen shows:\n{Screen()}");
        }
    }

    private MountedView Find(ViewKind kind, string text)
    {
        var found = new List<MountedView>();
        Search(_session.Tree.Root!);
        return found.Count switch
        {
            1 => found[0],
            0 => throw new InvalidOperationException($"There is no {Name(kind)} '{text}'. The screen shows:\n{Screen()}"),
            _ => throw new InvalidOperationException($"There are {found.Count} views of the type {Name(kind)} with the text '{text}'. Give each one its own text.")
        };

        void Search(MountedView view)
        {
            if (view.View.Kind == kind && view.View.Text == text)
            {
                found.Add(view);
            }

            view.Children?.ForEach(Search);
        }
    }

    private static string Name(ViewKind kind) => kind.ToString().ToLowerInvariant();
}
