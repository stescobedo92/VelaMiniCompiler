using System.Globalization;
using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;

namespace Vela.App;

/// <summary>Shows an application in a web page. <c>vela-app.js</c> has the other half.</summary>
[SupportedOSPlatform("browser")]
internal sealed partial class BrowserHost : AppHost
{
    private const string Module = "vela-app";
    private static readonly Queue<Action> Work = new();
    private static AppSession? _session;

    public override string Platform => "web";

    public override bool IsOnline => Online();

    public override string? Load(string name) => LoadText(name);

    public override bool Save(string name, string? text) => SaveText(name, text);

    public override async Task<AppResponse> SendAsync(AppRequest request)
    {
        var headers = new string[request.Headers.Count * 2];
        for (var index = 0; index < request.Headers.Count; index++)
        {
            headers[index * 2] = request.Headers[index].Key;
            headers[(index * 2) + 1] = request.Headers[index].Value;
        }

        // The status comes first, because a promise can only carry one simple value.
        var response = await Fetch(request.Method, request.Address, request.Body, headers, request.TimeoutMilliseconds).ConfigureAwait(false);
        var end = response.IndexOf(' ', StringComparison.Ordinal);
        return new AppResponse(int.Parse(response.AsSpan(0, end), CultureInfo.InvariantCulture), response[(end + 1)..]);
    }

    public override void Post(Action work)
    {
        Work.Enqueue(work);
        if (Work.Count == 1)
        {
            Schedule();
        }
    }

    public override int Run(AppSession session)
    {
        _session = session;
        session.Changed = Show;
        Show();
        return 0;
    }

    private static void Show()
    {
        var session = _session!;
        // JavaScript copies the bytes before it returns.
        Apply(session.Tree.Patch, session.BackTarget is not null);
    }

    [JSExport]
    internal static void Handle(int id, int kind, string text, int number)
    {
        if (_session?.Handle(id, (ViewEvent)kind, text, number) == true)
        {
            Show();
        }
    }

    [JSExport]
    internal static bool Back()
    {
        if (_session?.GoBack() != true)
        {
            return false;
        }

        Show();
        return true;
    }

    [JSExport]
    internal static void RunWork()
    {
        try
        {
            for (var count = Work.Count; count > 0; count--)
            {
                Work.Dequeue()();
            }
        }
        finally
        {
            // An error in one task must not hold the others.
            if (Work.Count > 0)
            {
                Schedule();
            }
        }
    }

    [JSImport("apply", Module)]
    private static partial void Apply([JSMarshalAs<JSType.MemoryView>] Span<byte> patch, bool canGoBack);

    [JSImport("schedule", Module)]
    private static partial void Schedule();

    [JSImport("online", Module)]
    private static partial bool Online();

    [JSImport("load", Module)]
    private static partial string? LoadText(string name);

    [JSImport("save", Module)]
    private static partial bool SaveText(string name, string? text);

    [JSImport("request", Module)]
    private static partial Task<string> Fetch(string method, string address, string body, string[] headers, int timeout);
}
