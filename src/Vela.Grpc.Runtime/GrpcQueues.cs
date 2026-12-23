using System.Threading.Channels;

namespace Vela.Grpc;

/// <summary>A message of a stream and its size. Both directions reuse these objects, because a stream can have millions of messages.</summary>
internal sealed class GrpcMessage<T> where T : class
{
    [ThreadStatic]
    private static GrpcMessage<T>? _free;

    public T? Value { get; set; }
    public long Size { get; set; }

    /// <summary>Holds a message that has just been read until <see cref="Take"/>, which usually runs on the same thread.</summary>
    public static GrpcMessage<T> Hold(T value, long size)
    {
        var message = _free ?? new GrpcMessage<T>();
        _free = null;
        (message.Value, message.Size) = (value, size);
        return message;
    }

    /// <summary>Returns the message and gives this object back.</summary>
    public T Take(out long size)
    {
        var value = Value!;
        size = Size;
        Value = null;
        _free = this;
        return value;
    }
}

/// <summary>
/// The requests that the handler has not read. A client chooses their size, so their memory has a limit besides their number:
/// the server does not read another one while these take more than a small window.
/// </summary>
internal sealed class GrpcInbox<T> : Channel<T>
{
    // Small messages never reach it. A larger one waits alone.
    private const long Window = 256 * 1024;

    private readonly Channel<(T Message, long Size)> _messages;
    private TaskCompletionSource? _room;
    private long _held;

    public GrpcInbox(int count)
    {
        _messages = Channel.CreateBounded<(T, long)>(count);
        Reader = new Messages(this);
        Writer = new Additions(_messages.Writer);
    }

    /// <summary>Adds a message, and waits until there is room for another one. Only one message can be added at a time.</summary>
    public ValueTask WriteAsync(T message, long size, CancellationToken cancellation)
    {
        // Nobody else adds messages, so the memory only decreases from here.
        var isLarge = Interlocked.Add(ref _held, size) > Window;
        var write = _messages.Writer.WriteAsync((message, size), cancellation);
        return isLarge ? WaitAsync(write, cancellation) : write;
    }

    public void Complete(Exception? error = null) => _messages.Writer.TryComplete(error);

    private async ValueTask WaitAsync(ValueTask write, CancellationToken cancellation)
    {
        await write.ConfigureAwait(false);
        while (Interlocked.Read(ref _held) > Window)
        {
            // The reader changes the size and then looks for somebody who waits. This does the opposite, so one of them sees the other.
            var room = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Interlocked.Exchange(ref _room, room);
            if (Interlocked.Read(ref _held) > Window)
            {
                await room.Task.WaitAsync(cancellation).ConfigureAwait(false);
            }
        }
    }

    private T Release((T Message, long Size) entry)
    {
        Interlocked.Add(ref _held, -entry.Size);
        if (Volatile.Read(ref _room) is not null)
        {
            Interlocked.Exchange(ref _room, null)?.SetResult();
        }

        return entry.Message;
    }

    private sealed class Messages(GrpcInbox<T> inbox) : ChannelReader<T>
    {
        private readonly ChannelReader<(T Message, long Size)> _reader = inbox._messages.Reader;

        public override Task Completion => _reader.Completion;
        public override bool CanCount => true;
        public override int Count => _reader.Count;

        public override bool TryRead(out T item)
        {
            var isRead = _reader.TryRead(out var entry);
            item = isRead ? inbox.Release(entry) : default!;
            return isRead;
        }

        public override ValueTask<bool> WaitToReadAsync(CancellationToken cancellationToken = default) => _reader.WaitToReadAsync(cancellationToken);

        public override async ValueTask<T> ReadAsync(CancellationToken cancellationToken = default) =>
            inbox.Release(await _reader.ReadAsync(cancellationToken).ConfigureAwait(false));
    }

    /// <summary>What a handler can do with its requests as with any other channel: add one of its own, or refuse the next ones.</summary>
    private sealed class Additions(ChannelWriter<(T Message, long Size)> writer) : ChannelWriter<T>
    {
        public override bool TryWrite(T item) => writer.TryWrite((item, 0));

        public override ValueTask<bool> WaitToWriteAsync(CancellationToken cancellationToken = default) => writer.WaitToWriteAsync(cancellationToken);

        public override bool TryComplete(Exception? error = null) => writer.TryComplete(error);
    }
}

/// <summary>
/// The replies that a slow client has not received. Their size is known only after writing them, so the queue has room for one
/// until the previous ones show that more of them are small.
/// </summary>
internal sealed class GrpcOutbox<T> : Channel<T>
{
    private const long Window = 64 * 1024;

    private readonly Channel<T> _messages;
    private readonly Lock _changing = new();
    private readonly int _maximum;
    private volatile int _limit = 1;
    private volatile bool _isClosed;
    private TaskCompletionSource? _room;
    private long _size;

    public GrpcOutbox(int count)
    {
        _maximum = count;
        _messages = Channel.CreateBounded<T>(count);
        Reader = _messages.Reader;
        Writer = new Messages(this);
    }

    private bool HasRoom => _limit == _maximum || _messages.Reader.Count < _limit;

    /// <summary>Lets the handler add a message in the place of one that left the queue.</summary>
    public void Taken()
    {
        if (_limit != _maximum)
        {
            Signal();
        }
    }

    /// <summary>Changes the number of messages that can wait. After a large one, it grows again step by step.</summary>
    public void Sent(long size)
    {
        _size = Math.Max(size, _size / 2);
        var limit = (int)Math.Clamp(Window / Math.Max(_size, 1), 1, _maximum);
        if (limit != _limit)
        {
            _limit = limit;
            Signal();
        }
    }

    private void Signal()
    {
        lock (_changing)
        {
            _room?.SetResult();
            _room = null;
        }
    }

    private async ValueTask<bool> WaitAsync(CancellationToken cancellation)
    {
        while (true)
        {
            Task room;
            lock (_changing)
            {
                if (_isClosed || HasRoom)
                {
                    break;
                }

                room = (_room ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
            }

            await room.WaitAsync(cancellation).ConfigureAwait(false);
        }

        return await _messages.Writer.WaitToWriteAsync(cancellation).ConfigureAwait(false);
    }

    private sealed class Messages(GrpcOutbox<T> outbox) : ChannelWriter<T>
    {
        private readonly ChannelWriter<T> _writer = outbox._messages.Writer;

        public override bool TryWrite(T item) => outbox.HasRoom && _writer.TryWrite(item);

        public override ValueTask WriteAsync(T item, CancellationToken cancellationToken = default) =>
            outbox._limit == outbox._maximum ? _writer.WriteAsync(item, cancellationToken) : base.WriteAsync(item, cancellationToken);

        public override ValueTask<bool> WaitToWriteAsync(CancellationToken cancellationToken = default) =>
            outbox._limit == outbox._maximum ? _writer.WaitToWriteAsync(cancellationToken) : outbox.WaitAsync(cancellationToken);

        public override bool TryComplete(Exception? error = null)
        {
            var isFirst = _writer.TryComplete(error);
            outbox._isClosed = true;
            outbox.Signal();
            return isFirst;
        }
    }
}
