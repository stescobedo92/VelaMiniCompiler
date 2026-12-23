using Vela.Runtime;
using Xunit;

namespace Vela.App.Runtime.Tests;

public sealed class AppSessionTests
{
    [Fact]
    public async Task WorkEndsWithAnActionAndAFailureDoesNotStopTheOthers()
    {
        var gate = new TaskCompletionSource<int>();
        var test = VelaApp.Test<string, string>("", (state, action, scope) =>
        {
            if (action == "start")
            {
                scope.Perform(gate.Task, static number => $"number {number}");
                scope.Perform(Task.FromException<int>(new IOException("broken")), static number => $"never {number}");
                scope.Perform(Task.CompletedTask, static () => "nothing");
                scope.After(1, "later");
                return "started";
            }

            return state + "," + action;
        }, static state => VelaView.Text(state), "start".ToOption());

        Assert.Equal("started", test.Screen());
        gate.SetResult(7);
        await test.SettleAsync();
        Assert.Equal(["later", "nothing", "number 7", "started"], test.State.Split(',').Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task WorkThatNeverEndsFailsTheTestInsteadOfHangingIt()
    {
        var test = VelaApp.Test<int, int>(0, static (state, _, scope) =>
        {
            scope.Perform(new TaskCompletionSource<int>().Task, static number => number);
            return state;
        }, static _ => VelaView.Empty(), 1.ToOption());
        var error = await Assert.ThrowsAsync<TimeoutException>(() => test.SettleAsync(30));
        Assert.Contains("1 task(s)", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ADisabledViewAndAViewThatIsGoneIgnoreTheUser()
    {
        var test = Counter(static count => VelaView.Column(Views(VelaView.Button("+", 1).Enabled(count < 2), VelaView.Text($"{count}"))));
        test.Click("+");
        test.Click("+");
        var error = Assert.Throws<InvalidOperationException>(() => test.Click("+"));
        Assert.Contains("(+) (disabled)", error.Message, StringComparison.Ordinal);
        Assert.Equal(2, test.State);
        error = Assert.Throws<InvalidOperationException>(() => test.Click("-"));
        Assert.Contains("There is no button '-'", error.Message, StringComparison.Ordinal);
        error = Assert.Throws<InvalidOperationException>(() => Counter(static _ => VelaView.Row(Views(VelaView.Button("+", 1), VelaView.Button("+", 2)))).Click("+"));
        Assert.Contains("There are 2 views", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void GoingBackUsesTheInnermostScreen()
    {
        var test = Counter(static _ => VelaView.Screen("Outer", Views(VelaView.Screen("Inner", Views(), 10)), 1));
        Assert.True(test.Back());
        Assert.Equal(10, test.State);
        Assert.False(Counter(static _ => VelaView.Screen("Only", Views())).Back());
    }

    [Fact]
    public async Task ARequestWithALineBreakInAHeaderIsNotSent()
    {
        var headers = new VelaHashMap<string, string>();
        headers.Set("X-Name", "a\r\nAuthorization: b");
        var result = await VelaApp.RequestAsync("GET", "https://example.com", "", headers, 1000);
        Assert.False(result.IsSuccess);
        result = await VelaApp.RequestAsync("GET", "https://example.com/unknown", "", null, 1000);
        Assert.False(result.IsSuccess);
    }

    [Fact]
    public void StoredTextsKeepAnyNameAndText()
    {
        var directory = Path.Combine(Path.GetTempPath(), "vela-app-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var storage = new FileStorage(directory);
            Assert.Null(storage.Load("a"));
            Assert.True(storage.Save("a", "one"));
            Assert.True(storage.Save("A", "two"));
            Assert.True(storage.Save("../a/ñ:*?", "three\n🎉"));
            Assert.Equal(("one", "two", "three\n🎉"), (storage.Load("a"), storage.Load("A"), storage.Load("../a/ñ:*?")));
            Assert.Equal(3, Directory.GetFiles(directory).Length);
            if (!OperatingSystem.IsWindows())
            {
                // The other accounts of the computer cannot read what an application stores.
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(directory));
                foreach (var file in Directory.GetFiles(directory))
                {
                    Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
                }
            }

            Assert.True(storage.Save("a", null));
            Assert.Null(storage.Load("a"));
            Assert.Throws<ArgumentOutOfRangeException>(() => VelaApp.Save(new string('a', 61), ""));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static AppTest<int, int> Counter(Func<int, View> view) =>
        VelaApp.Test(0, VelaApp.Update<int, int>(static (state, step) => state + step), view, default);

    private static VelaVector<View> Views(params View[] views) => new(views);
}

file static class Options
{
    public static Option<T> ToOption<T>(this T value) => Option.Some(value);
}
