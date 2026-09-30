using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace Vela.LanguageServer;

/// <summary>
/// Latest-wins queue of documents awaiting diagnostics. Re-queuing a URI replaces its pending snapshot instead of
/// adding another compile, so a burst of edits costs one compile of the newest text. Single consumer.
/// </summary>
internal sealed class PendingDiagnostics
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, DocumentState> _latest = new(StringComparer.Ordinal);
    private readonly Queue<string> _order = new();
    private bool _consumerIdle = true;
    private bool _completed;

    public bool IsCompleted
    {
        get
        {
            lock (_gate)
            {
                return _completed;
            }
        }
    }

    /// <summary>Queues <paramref name="document"/>, replacing any older pending snapshot of the same URI.</summary>
    /// <returns><see langword="true"/> when the consumer is idle and has to be signalled.</returns>
    public bool Enqueue(DocumentState document)
    {
        ArgumentNullException.ThrowIfNull(document);
        lock (_gate)
        {
            ref var slot = ref CollectionsMarshal.GetValueRefOrAddDefault(_latest, document.Uri, out var exists);
            if (!exists)
            {
                _order.Enqueue(document.Uri);
            }

            slot = document;
            return WakeConsumer();
        }
    }

    /// <summary>Takes the oldest pending URI with its newest snapshot; marks the consumer idle when empty.</summary>
    public bool TryDequeue([NotNullWhen(true)] out DocumentState? document)
    {
        lock (_gate)
        {
            while (_order.TryDequeue(out var uri))
            {
                // URIs removed while queued stay in the order queue and are skipped here.
                if (_latest.Remove(uri, out document))
                {
                    return true;
                }
            }

            _consumerIdle = true;
            document = null;
            return false;
        }
    }

    public bool Contains(string uri)
    {
        lock (_gate)
        {
            return _latest.ContainsKey(uri);
        }
    }

    public void Remove(string uri)
    {
        lock (_gate)
        {
            _latest.Remove(uri);
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _latest.Clear();
            _order.Clear();
        }
    }

    /// <summary>Marks the queue complete: the consumer drains what is left, then stops.</summary>
    /// <returns><see langword="true"/> when the consumer is idle and has to be signalled.</returns>
    public bool Complete()
    {
        lock (_gate)
        {
            _completed = true;
            return WakeConsumer();
        }
    }

    private bool WakeConsumer()
    {
        if (!_consumerIdle)
        {
            return false;
        }

        _consumerIdle = false;
        return true;
    }
}
