using System.Net;
using System.Net.Sockets;
using System.Text;
using Vela.Runtime;

namespace Vela.Runtime.Tests;

public sealed class RuntimeFailureTests
{
    private const string Location = "test:4:2";

    [Fact]
    public void MissingMapKeys_RaiseCatchableVelaFailuresWithLocation()
    {
        var hash = new VelaHashMap<string, int>();
        hash.Set("ada", 1);
        var sorted = new VelaSortedMap<int, string>();
        sorted.Set(7, "seven");

        Assert.Equal(1, hash.Get("ada", Location));
        Assert.Equal("seven", sorted.Get(7, Location));
        var hashFailure = Assert.Throws<VelaKeyNotFoundException>(() => hash.Get("grace", Location));
        Assert.Equal("grace", hashFailure.Key);
        Assert.Contains(Location, hashFailure.Message, StringComparison.Ordinal);
        Assert.IsAssignableFrom<VelaRuntimeException>(Assert.Throws<VelaKeyNotFoundException>(() => sorted.Get(8, Location)));

        var longKey = new string('k', 500);
        Assert.True(Assert.Throws<VelaKeyNotFoundException>(() => hash.Get(longKey, Location)).Key.Length < 100);
    }

    [Fact]
    public void SortedMap_TracksOrderedKeysAcrossUpdatesAndRemovals()
    {
        var map = new VelaSortedMap<int, string>();
        Assert.True(map.FirstKey().IsNone);
        Assert.True(map.LastKey().IsNone);

        foreach (var key in new[] { 50, 10, 90, 30, 70 })
        {
            map.Set(key, key.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        map[30] = "thirty";
        Assert.Equal(5, map.Count);
        Assert.Equal("thirty", map.TryGet(30).Value);
        Assert.Equal(10, map.FirstKey().Value);
        Assert.Equal(90, map.LastKey().Value);

        Assert.True(map.Remove(90));
        Assert.False(map.Remove(90));
        Assert.True(map.Remove(10));
        Assert.Equal(30, map.FirstKey().Value);
        Assert.Equal(70, map.LastKey().Value);
        Assert.False(map.Contains(10));

        map.Clear();
        Assert.Equal(0, map.Count);
        Assert.True(map.LastKey().IsNone);
    }

    [Fact]
    public void SortedMap_UsesOrdinalTextOrdering()
    {
        var map = new VelaSortedMap<string, int>();
        map.Set("b", 2);
        map.Set("B", 1);
        map.Set("a", 3);

        Assert.Equal("B", map.FirstKey().Value);
        Assert.Equal("b", map.LastKey().Value);
    }

    [Fact]
    public void BitSet_SourceAwareOperationsRaiseVelaBoundsFailures()
    {
        var bits = new BitSet(70);
        bits.Set(69, Location);
        bits.Set(0, Location);
        bits.Clear(0, Location);

        Assert.True(bits.Contains(69, Location));
        Assert.False(bits.Contains(0, Location));
        var failure = Assert.Throws<VelaIndexOutOfRangeException>(() => bits.Set(70, Location));
        Assert.Contains(Location, failure.Message, StringComparison.Ordinal);
        Assert.Throws<VelaIndexOutOfRangeException>(() => bits.Contains(-1, Location));
    }

    [Fact]
    public async Task TcpReceive_CompletesCharactersSplitAcrossReads()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var accept = listener.AcceptTcpClientAsync();
        using var connection = TcpConnection.Connect("127.0.0.1", port, 5_000, Location);
        using var server = await accept.WaitAsync(TimeSpan.FromSeconds(5));
        var payload = Encoding.UTF8.GetBytes("é€😀");
        await server.GetStream().WriteAsync(payload);
        server.Client.Shutdown(SocketShutdown.Send);

        // One byte per read forces every multi-byte character to arrive split across reads.
        var received = new StringBuilder();
        while (true)
        {
            var chunk = connection.ReceiveText(1, Location);
            if (chunk.Length == 0)
            {
                break;
            }

            received.Append(chunk);
        }

        Assert.Equal("é€😀", received.ToString());
    }

    [Fact]
    public async Task TcpReceive_ReportsTruncatedCharacterAtEndOfStream()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var accept = listener.AcceptTcpClientAsync();
        using var connection = TcpConnection.Connect("127.0.0.1", port, 5_000, Location);
        using var server = await accept.WaitAsync(TimeSpan.FromSeconds(5));
        await server.GetStream().WriteAsync(new byte[] { (byte)'a', 0xC3 });
        server.Client.Shutdown(SocketShutdown.Send);

        Assert.Equal("a", connection.ReceiveText(1, Location));
        Assert.Throws<VelaNetworkException>(() => connection.ReceiveText(16, Location));
    }
}
