using Vela.Runtime;
using Xunit;

namespace Vela.App.Runtime.Tests;

public sealed class ViewTreeTests
{
    [Fact]
    public void TheScreenAlwaysEqualsTheLastDescription()
    {
        for (var seed = 0; seed < 300; seed++)
        {
            var random = new Random(seed);
            var tree = new ViewTree();
            var screen = new FakeScreen();
            for (var step = 0; step < 40; step++)
            {
                var view = Description(random, 0);
                tree.Update(view);
                screen.Apply(tree.Patch);
                AssertSame(view, screen.Root);
                Assert.Equal(Count(view), screen.Count);
                if (step % 10 == 0)
                {
                    var restored = new FakeScreen();
                    tree.Mount();
                    restored.Apply(tree.Patch);
                    AssertSame(view, restored.Root);
                }
            }
        }
    }

    [Fact]
    public void AnEqualDescriptionWritesNothing()
    {
        var (tree, screen) = Show(Items(["a", "b", "c"]));
        tree.Update(Items(["a", "b", "c"]));
        Assert.Equal(0, tree.Patch.Length);
        Assert.Equal(4, screen.Count);
    }

    [Theory]
    [InlineData("a b c d", "b c d", 0, 0, 1)]
    [InlineData("a b c d", "a b x c d", 1, 1, 0)]
    [InlineData("a b c d", "b c d a", 0, 1, 0)]
    [InlineData("a b c d", "d a b c", 0, 1, 0)]
    [InlineData("a b c d", "a c b d", 0, 1, 0)]
    [InlineData("a b c d", "d c b a", 0, 3, 0)]
    [InlineData("a b c d", "", 0, 0, 4)]
    [InlineData("a b", "a a b", 1, 1, 0)]
    public void NamedViewsMoveInsteadOfBeingCreatedAgain(string before, string after, int created, int inserted, int removed)
    {
        var (tree, screen) = Show(Items(before.Split(' ')));
        var next = Items(after.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        tree.Update(next);
        screen.Apply(tree.Patch);
        AssertSame(next, screen.Root);
        Assert.Equal((created, inserted, removed), screen.Last);
    }

    [Fact]
    public void AMessageThatAppearsDoesNotReplaceTheViewsAfterIt()
    {
        static View Form(string? problem)
        {
            var views = new VelaVector<View>();
            views.Append(VelaView.Heading("Name"));
            if (problem is not null)
            {
                views.Append(VelaView.Text(problem));
            }

            views.Append(VelaView.Input("Name", "Ada", static text => text));
            views.Append(VelaView.Button("Save", ""));
            return VelaView.Column(views);
        }

        var (tree, screen) = Show(Form(null));
        var input = screen.Root.Children[1];
        tree.Update(Form("Too short"));
        screen.Apply(tree.Patch);
        Assert.Equal((1, 1, 0), screen.Last);
        Assert.Same(input, screen.Root.Children[2]);
        tree.Update(Form(null));
        screen.Apply(tree.Patch);
        Assert.Equal((0, 0, 1), screen.Last);
        Assert.Same(input, screen.Root.Children[1]);
    }

    [Fact]
    public void AChangedListOfOptionsIsNoticedEvenInTheSameObject()
    {
        var options = new VelaVector<string>(["One", "Two"]);
        View View() => VelaView.Select("Size", options, 1, static index => index);
        var (tree, screen) = Show(View());
        options.Append("Three");
        tree.Update(View());
        screen.Apply(tree.Patch);
        Assert.Equal(["One", "Two", "Three"], screen.Root.Options);
        Assert.Equal(1, screen.Root.Number);
    }

    [Theory]
    [InlineData("https://vela.dev/a?b=c:d", true, true)]
    [InlineData("pictures/cat.png", true, true)]
    [InlineData("/a:b", true, true)]
    [InlineData("mailto:ada@example.com", true, false)]
    [InlineData("data:image/png;base64,AAAA", false, true)]
    [InlineData("data:text/html,<script>", false, false)]
    [InlineData("javascript:alert(1)", false, false)]
    [InlineData(" JavaScript:alert(1)", false, false)]
    [InlineData("java\nscript:alert(1)", false, false)]
    [InlineData("\u0001javascript:alert(1)", false, false)]
    [InlineData("file:///etc/passwd", false, false)]
    [InlineData(@"\\server\share\program.exe", false, false)]
    [InlineData(@"\\?\C:\program.exe", false, false)]
    public void OnlySafeAddressesReachTheScreen(string address, bool isLink, bool isImage)
    {
        Assert.Equal(isLink ? address : "", VelaView.Link("", address).Value);
        Assert.Equal(isImage ? address : "", VelaView.Image(address, "").Value);
    }

    [Fact]
    public void AnUpdateOfALargeListIsFast()
    {
        var names = Enumerable.Range(0, 2000).Select(static index => $"item {index}").ToArray();
        var (tree, screen) = Show(Items(names));
        for (var round = 0; round < 50; round++)
        {
            tree.Update(Items(names));
        }

        var views = Items(names[1..]);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var before = GC.GetAllocatedBytesForCurrentThread();
        tree.Update(views);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(watch.ElapsedMilliseconds < 50, $"{watch.Elapsed.TotalMilliseconds} ms");
        Assert.True(allocated < 200_000, $"{allocated} bytes");
        screen.Apply(tree.Patch);
        Assert.Equal((0, 0, 1), screen.Last);
    }

    private static (ViewTree Tree, FakeScreen Screen) Show(View view)
    {
        var tree = new ViewTree();
        var screen = new FakeScreen();
        tree.Update(view);
        screen.Apply(tree.Patch);
        return (tree, screen);
    }

    private static View Items(string[] names) =>
        VelaView.Column(new VelaVector<View>(names.Select(static name => VelaView.Text(name).Key(name))));

    private static int Count(View view) => 1 + (view.Children?.Sum(Count) ?? 0);

    private static View Description(Random random, int depth)
    {
        var view = random.Next(depth < 3 ? 15 : 9) switch
        {
            0 => VelaView.Heading(Word(random)),
            1 => VelaView.Text(Word(random)),
            2 => VelaView.Button(Word(random), Word(random)),
            3 => VelaView.Input(Word(random), Word(random), static text => text),
            4 => VelaView.Check(Word(random), random.Next(2) == 0, static value => value),
            5 => VelaView.Select(Word(random), new VelaVector<string>(Enumerable.Range(0, random.Next(4)).Select(_ => Word(random))), random.Next(4), static value => value),
            6 => VelaView.Progress(random.Next(-1, 101)),
            7 => VelaView.Link(Word(random), "https://example.com/" + Word(random)),
            8 => VelaView.Empty(),
            9 => VelaView.Row(Views(random, depth)),
            10 => VelaView.Card(Views(random, depth)),
            11 => random.Next(2) == 0 ? VelaView.Screen(Word(random), Views(random, depth), "back") : VelaView.Screen(Word(random), Views(random, depth)),
            _ => VelaView.Column(Views(random, depth))
        };
        view = random.Next(3) switch { 0 => view.Primary(), 1 => view.Enabled(random.Next(2) == 0), _ => view };
        return random.Next(2) == 0 ? view.Key(random.Next(6).ToString(System.Globalization.CultureInfo.InvariantCulture)) : view;
    }

    private static VelaVector<View> Views(Random random, int depth) =>
        new(Enumerable.Range(0, random.Next(8)).Select(_ => Description(random, depth + 1)));

    private static string Word(Random random) => random.Next(4) switch { 0 => "", 1 => "Ñandú 🎉", 2 => "text", _ => new string('x', random.Next(600)) };

    private static void AssertSame(View view, FakeScreen.Widget widget)
    {
        Assert.Equal(view.Kind, widget.Kind);
        Assert.Equal(view.Text, widget.Text);
        Assert.Equal(view.Value, widget.Value);
        Assert.Equal(view.Number, widget.Number);
        Assert.Equal(view.Style, widget.Style);
        Assert.Equal(view.Options ?? [], widget.Options);
        Assert.Equal(view.Children?.Count ?? 0, widget.Children.Count);
        for (var index = 0; index < widget.Children.Count; index++)
        {
            AssertSame(view.Children![index], widget.Children[index]);
        }
    }
}
