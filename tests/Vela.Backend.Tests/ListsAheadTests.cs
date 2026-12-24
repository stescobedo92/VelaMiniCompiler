using Xunit;

namespace Vela.Backend.Tests;

/// <summary>A loop that asks the memory for the lists that it is going to use.</summary>
public sealed class ListsAheadTests
{
    private static string Visit(string edges, string body, string start = "var head = 0;") => $$"""
        fn visit(edges: {{edges}}, n: Int) -> Void {
            let distance = Array<Int>(n);
            for i in 0..n { distance[i] = -1; }
            let queue = List<Int>();
            queue.append(0);
            distance[0] = 0;
            {{start}}
            {{body}}
            var total = 0L;
            for d in distance { total += Long(d); }
            print(total);
            print(queue.count);
        }
        fn attempt(work: Fn<(), Void>) -> Void {
            try { work(); } catch VelaRuntimeException error { print(error.message); }
        }

        """;

    private const string While = """
        while head < queue.count {
                let node = queue[head];
                head += 1;
                for next in edges[node] {
                    if distance[next] < 0 { distance[next] = distance[node] + 1; queue.append(next); }
                }
            }
        """;

    private const string Lists = """
        fn main() -> Void {
            for n in 1..80 step 13 {
                let edges = List<List<Int>>();
                for _i in 0..n { edges.append(List<Int>()); }
                for i in 0..n * 3 { edges[i % n].append(i * 7 % n); }
                visit(edges, n);
            }
        }
        """;

    [Theory]
    [InlineData(While, true)]
    [InlineData("while head < queue.count { let node = queue[head]; for next in edges[node] { if distance[next] < 0 { distance[next] = 1; queue.append(next); } } head += 1; }", true)]
    [InlineData("for i in 0..queue.count { let node = queue[i]; for next in edges[node] { distance[next] = i; } }", true)]
    [InlineData("while head < queue.count { let node = queue[head]; head += 2; for next in edges[node] { queue.append(next); if queue.count > 50 { print(node); return; } } }", false)]
    [InlineData("while head < queue.count { let node = queue[head]; head += 1; if node == 3 { head += 1; } print(edges[node].count); }", false)]
    [InlineData("while head < queue.count { let node = queue[0]; head += 1; print(edges[node].count); }", false)]
    [InlineData("while head < queue.count { let node = queue[head]; head += 1; print(distance[node]); }", false)]
    [InlineData("while head < queue.count { let node = queue[head]; if node >= 0 { head += 1; } print(edges[node].count); }", false)]
    public void OnlyALoopThatFollowsAListAsksAhead(string body, bool asks)
    {
        var source = Visit("List<List<Int>>", body) + Lists;
        Assert.Equal(asks, GeneratedProgram.Generate(source, optimize: true).Contains("VelaAhead.Lists(edges, queue, ", StringComparison.Ordinal));
        Assert.DoesNotContain("VelaAhead", GeneratedProgram.Generate(source, optimize: false), StringComparison.Ordinal);
        _ = GeneratedProgram.RunBothWays(source);
    }

    [Fact]
    public void AnArrayOfListsCanHaveEmptyPlaces()
    {
        var output = GeneratedProgram.RunBothWays(Visit("Array<List<Int>>", While) + """
            fn main() -> Void {
                for missing in 0..40 step 3 {
                    let edges = Array<List<Int>>(40);
                    for i in 0..40 { if i != missing { edges[i] = List<Int>(); } }
                    attempt(fn() -> Void {
                        for i in 0..40 { if i != missing { edges[i].append((i + 1) % 40); edges[i].append((i * 5 + 2) % 40); } }
                        visit(edges, 40);
                    });
                }
            }
            """);
        Assert.NotEmpty(output);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("-7")]
    [InlineData("-13")]
    [InlineData("2147483647")]
    [InlineData("2147483636")]
    [InlineData("-2147483648")]
    public void AWrongPositionFailsInItsPlace(string start)
    {
        var body = $$"""
            for i in 0..60 { queue.append(i % 9); }
            while head != 5 + n {
                let node = queue[head];
                head += 1;
                print(edges[node].count);
            }
            """;
        var source = Visit("List<List<Int>>", body, $"var head = {start};") + """
            fn main() -> Void {
                let edges = List<List<Int>>();
                for i in 0..5 { edges.append(List<Int>()); edges[i].append(i); }
                attempt(fn() -> Void { visit(edges, 9); });
            }
            """;
        Assert.Contains("VelaAhead.Lists(edges, queue, ", GeneratedProgram.Generate(source, optimize: true), StringComparison.Ordinal);
        Assert.StartsWith($"Index {start} is outside", GeneratedProgram.RunBothWays(source), StringComparison.Ordinal);
    }
}
