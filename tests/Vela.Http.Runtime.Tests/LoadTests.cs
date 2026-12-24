using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Vela.Runtime;
using Xunit;

namespace Vela.Http.Runtime.Tests;

/// <summary>Checks a server that many clients use, including the ones that leave before their answer.</summary>
/// <remarks>It runs alone, because it measures the memory of the process and the other tests use a lot of it.</remarks>
[CollectionDefinition(nameof(LoadTests), DisableParallelization = true)]
[Collection(nameof(LoadTests))]
public sealed class LoadTests
{
    /// <summary>Gets how long the load lasts. Set <c>VELA_LOAD_SECONDS</c> to test a server for longer.</summary>
    private static TimeSpan Duration =>
        TimeSpan.FromSeconds(double.TryParse(Environment.GetEnvironmentVariable("VELA_LOAD_SECONDS"), CultureInfo.InvariantCulture, out var seconds) ? seconds : 4);

    private static string Key(string id) => $"{id}:{Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))}";

    [Fact]
    public async Task TheServerAnswersWhileKeysChangeAndClientsLeave()
    {
        const int Clients = 24;
        var clock = new FastClock();
        var keys = Key("k0");
        var (active, left) = (0, 0);
        await using var server = HttpServer.Create("127.0.0.1", 0, clock);
        server.UseJwtKeys("issuer", "api", () => Volatile.Read(ref keys));
        server.Route("GET", "/files/{owner}", static request => VelaHttpResults.Response(200, request.Param("owner")),
            VelaRouteAccess.For(null, VelaRouteAccess.Policy(static request => request.Param("owner") == request.Subject)));
        server.RouteAsync("POST", "/echo", static async request =>
        {
            await Task.Yield();
            return VelaHttpResults.Response(200, request.Body);
        });
        server.RouteAsync("GET", "/slow", async request =>
        {
            Interlocked.Increment(ref active);
            try
            {
                await Task.Delay(Timeout.Infinite, request.Cancellation.Token);
            }
            catch (OperationCanceledException)
            {
                Interlocked.Increment(ref left);
                throw;
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }

            return VelaHttpResults.Response(200, "{}");
        });
        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.Start()}") };

        async Task<long> Use(int number, TimeSpan time)
        {
            var (count, subject, body) = (0L, $"user{number}", new string((char)('a' + (number % 26)), 100 + (number * 500)));
            for (var watch = Stopwatch.StartNew(); watch.Elapsed < time; count++)
            {
                var token = new AuthenticationHeaderValue("Bearer", server.IssueToken(subject, new VelaVector<string>(), 5));
                var isWrite = count % 2 == 1;
                using var request = new HttpRequestMessage(isWrite ? HttpMethod.Post : HttpMethod.Get, isWrite ? "/echo" : $"/files/{subject}");
                request.Headers.Authorization = token;
                request.Content = isWrite ? new StringContent(body) : null;
                using var response = await client.SendAsync(request);
                Assert.Equal((HttpStatusCode.OK, isWrite ? body : subject), (response.StatusCode, await response.Content.ReadAsStringAsync()));
                if (count % 50 == 0)
                {
                    using var other = new HttpRequestMessage(HttpMethod.Get, "/files/another");
                    other.Headers.Authorization = token;
                    using var refused = await client.SendAsync(other);
                    Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
                }
            }

            return count;
        }

        async Task Leave(TimeSpan time)
        {
            for (var watch = Stopwatch.StartNew(); watch.Elapsed < time;)
            {
                using var stop = new CancellationTokenSource(20);
                using var request = new HttpRequestMessage(HttpMethod.Get, "/slow");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", server.IssueToken("guest", new VelaVector<string>(), 5));
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.SendAsync(request, stop.Token));
            }
        }

        async Task Rotate(TimeSpan time)
        {
            // Every key signs, checks for a while and leaves, as in a rotation of a real server. With this clock the server
            // reads the keys each 0.3 seconds, so a key signs for 0.3 seconds and has to check for longer than a request takes.
            const int Kept = 15;
            var number = 0;
            for (var watch = Stopwatch.StartNew(); watch.Elapsed < time; await Task.Delay(100))
            {
                Volatile.Write(ref keys, string.Join('\n', keys.Split('\n').Prepend(Key($"k{++number}")).Take(Kept)));
            }
        }

        Task<long>[] Start(TimeSpan time) => [.. Enumerable.Range(0, Clients).Select(number => Task.Run(() => Use(number, time)))];

        await Task.WhenAll(Start(TimeSpan.FromSeconds(1)));
        var before = GC.GetTotalMemory(forceFullCollection: true);
        var counts = Start(Duration);
        await Task.WhenAll([.. counts, Leave(Duration), Leave(Duration), Rotate(Duration)]);
        for (var watch = Stopwatch.StartNew(); Volatile.Read(ref active) > 0 && watch.Elapsed < TimeSpan.FromSeconds(10);)
        {
            await Task.Delay(10);
        }

        var growth = GC.GetTotalMemory(forceFullCollection: true) - before;
        Assert.Equal(0, active);
        Assert.True(left > 0, "No client left.");
        Assert.True(counts.All(static task => task.Result > 0));
        Assert.True(growth < 16 * 1024 * 1024, $"The memory grew {growth:N0} bytes after {counts.Sum(static task => task.Result):N0} requests.");
    }

    [Fact]
    public async Task StoppingTheServerLetsTheRequestsFinish()
    {
        var (started, finish) = (new TaskCompletionSource(), new TaskCompletionSource());
        var server = HttpServer.Create("127.0.0.1", 0);
        server.RouteAsync("GET", "/work", async request =>
        {
            started.SetResult();
            await finish.Task;
            return VelaHttpResults.Response(200, request.Cancellation.IsCancellationRequested ? "stopped" : "finished");
        });
        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.Start()}") };
        var response = client.GetStringAsync("/work");
        await started.Task;
        var stop = Task.Run(server.Stop);
        await Task.Delay(100);
        Assert.False(stop.IsCompleted);
        finish.SetResult();
        Assert.Equal("finished", await response);
        await stop.WaitAsync(TimeSpan.FromSeconds(20));
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetStringAsync("/work"));
    }

    /// <summary>A clock where the ten seconds between two reads of the keys last 50 ms.</summary>
    private sealed class FastClock : TimeProvider
    {
        public override long TimestampFrequency => Stopwatch.Frequency / 200;

        public override long GetTimestamp() => Stopwatch.GetTimestamp();
    }
}
