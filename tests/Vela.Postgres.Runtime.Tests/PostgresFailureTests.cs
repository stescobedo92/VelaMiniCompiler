using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Vela.Postgres;
using Vela.Runtime;
using Xunit;

namespace Vela.Postgres.Runtime.Tests;

/// <summary>Reads the errors of a server that speaks only the part of the protocol that these tests need.</summary>
public sealed class PostgresFailureTests
{
    private const string Here = "app.vela:4:9";

    [Theory]
    [InlineData("23505", "unique")]
    [InlineData("23503", "foreign_key")]
    [InlineData("23001", "foreign_key")]
    [InlineData("23502", "not_null")]
    [InlineData("23514", "check")]
    [InlineData("40001", "busy")]
    [InlineData("40P01", "busy")]
    [InlineData("55P03", "busy")]
    [InlineData("42601", "syntax")]
    [InlineData("42P01", "syntax")]
    [InlineData("42501", "other")]
    [InlineData("22003", "other")]
    [InlineData("57P01", "unavailable")]
    public void EachOperationTellsWhatTheServerRejected(string state, string kind)
    {
        using var server = new FailingServer(state, isOpen: true);
        Action<VelaPostgresDatabase>[] operations =
        [
            static database => database.Execute("SELECT 1", Here),
            static database => database.Query("SELECT 1", Here),
            static database => database.QueryParams("SELECT $1", ["a"], Here),
            static database => database.ExecuteTypedAsync("SELECT 1", [], default, Here).GetAwaiter().GetResult(),
            static database => database.Matches(new VelaTable("entry", [new("id", "INTEGER")]), Here)
        ];
        foreach (var operation in operations)
        {
            using var database = VelaPostgres.Open(server.ConnectionString);
            var failure = Assert.Throws<VelaDatabaseException>(() => operation(database));
            Assert.Equal((kind, state, Here), (failure.Kind, failure.Code, failure.SourceLocation));
            Assert.Contains("the reason", failure.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("28P01")]
    [InlineData("3D000")]
    [InlineData("53300")]
    public void AServerThatRejectsTheConnectionIsUnavailable(string state)
    {
        using var server = new FailingServer(state, isOpen: false);
        var failure = Assert.Throws<VelaDatabaseException>(() => VelaPostgres.Open(server.ConnectionString, Here));
        Assert.Equal(("unavailable", state, Here), (failure.Kind, failure.Code, failure.SourceLocation));
    }

    [Theory]
    [InlineData("Host=127.0.0.1;Port=18190;Timeout=2")]
    [InlineData("Unknown=value")]
    [InlineData("Host=127.0.0.1;Port=text")]
    public void AServerThatDoesNotAnswerIsUnavailable(string connection)
    {
        var failure = Assert.Throws<VelaDatabaseException>(() => VelaPostgres.Open(connection, Here));
        Assert.Equal(("unavailable", "", Here), (failure.Kind, failure.Code, failure.SourceLocation));
    }

    [Fact]
    public void RecoveryTriesAgainAndThenReportsTheFailure()
    {
        using var server = new FailingServer("57P03", isOpen: false);
        var folder = Directory.CreateTempSubdirectory();
        var failure = Assert.Throws<VelaDatabaseException>(() => VelaPostgres.Recover(server.ConnectionString, folder.FullName, "one", revert: false, Here));
        Assert.Equal(("unavailable", "57P03", Here), (failure.Kind, failure.Code, failure.SourceLocation));
        Assert.Equal(3, server.Connections);
        Assert.Throws<VelaIoException>(() => VelaPostgres.Recover(server.ConnectionString, Path.Combine(folder.FullName, "missing"), "one", revert: false, Here));
        folder.Delete();
    }

    /// <summary>Accepts a connection when it is open, and answers everything else with one error.</summary>
    private sealed class FailingServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly string _state;
        private readonly bool _isOpen;
        private int _connections;

        public FailingServer(string state, bool isOpen)
        {
            (_state, _isOpen) = (state, isOpen);
            _listener.Start();
            _ = AcceptAsync();
        }

        public int Connections => Volatile.Read(ref _connections);

        public string ConnectionString =>
            $"Host=127.0.0.1;Port={((IPEndPoint)_listener.LocalEndpoint).Port};Username=a;Password=a;Database=a;SSL Mode=Disable;GSS Encryption Mode=Disable;Pooling=False;Timeout=5;Server Compatibility Mode=NoTypeLoading";

        public void Dispose() => _listener.Dispose();

        private async Task AcceptAsync()
        {
            try
            {
                while (true)
                {
                    _ = ServeAsync(await _listener.AcceptTcpClientAsync());
                }
            }
            catch (Exception exception) when (exception is ObjectDisposedException or SocketException)
            {
                // The test ended.
            }
        }

        private async Task ServeAsync(TcpClient client)
        {
            using var connection = client;
            Interlocked.Increment(ref _connections);
            try
            {
                var stream = client.GetStream();
                await ReadAsync(stream, hasType: false);
                if (!_isOpen)
                {
                    await stream.WriteAsync(Error());
                    return;
                }

                await stream.WriteAsync((byte[])[(byte)'R', 0, 0, 0, 8, 0, 0, 0, 0, (byte)'S', 0, 0, 0, 24, .. "server_version\017.0\0"u8, .. Ready()]);
                while (true)
                {
                    // A simple query is one message. An extended one ends with Sync.
                    if (await ReadAsync(stream, hasType: true) is 'Q' or 'S')
                    {
                        await stream.WriteAsync((byte[])[.. Error(), .. Ready()]);
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException)
            {
                // The client left.
            }
        }

        private static byte[] Ready() => [(byte)'Z', 0, 0, 0, 5, (byte)'I'];

        private byte[] Error()
        {
            var fields = Encoding.ASCII.GetBytes($"SERROR\0VERROR\0C{_state}\0Mthe reason\0\0");
            var message = new byte[5 + fields.Length];
            message[0] = (byte)'E';
            BinaryPrimitives.WriteInt32BigEndian(message.AsSpan(1), 4 + fields.Length);
            fields.CopyTo(message, 5);
            return message;
        }

        private static async Task<char> ReadAsync(NetworkStream stream, bool hasType)
        {
            var header = new byte[hasType ? 5 : 4];
            await stream.ReadExactlyAsync(header);
            await stream.ReadExactlyAsync(new byte[BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(hasType ? 1 : 0)) - 4]);
            return (char)header[0];
        }
    }
}
