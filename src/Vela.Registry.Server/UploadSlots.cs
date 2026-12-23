namespace Vela.Registry.Server;

/// <summary>
/// Limits the uploads in progress: in total, and per account and per client network, so that one of them cannot hold every
/// slot with uploads that never finish.
/// </summary>
internal sealed class UploadSlots(RegistrySettings settings)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<(bool Account, ulong Id), int> _used = [];
    private int _total;

    /// <summary>Takes a slot until the result is disposed.</summary>
    /// <exception cref="RegistryProblem">There is no free slot for this account or network.</exception>
    public IDisposable Take(long account, ulong network)
    {
        var (byAccount, byNetwork) = ((true, (ulong)account), (false, network));
        lock (_gate)
        {
            if (_used.GetValueOrDefault(byAccount) >= settings.MaxUploadsPerClient || _used.GetValueOrDefault(byNetwork) >= settings.MaxUploadsPerClient)
            {
                throw Busy($"This account or network already has {settings.MaxUploadsPerClient} uploads in progress. Wait until one of them ends.");
            }

            if (_total >= settings.MaxConcurrentUploads)
            {
                throw Busy("The registry is receiving as many uploads as it accepts at once. Try again in a moment.");
            }

            _total++;
            _used[byAccount] = _used.GetValueOrDefault(byAccount) + 1;
            _used[byNetwork] = _used.GetValueOrDefault(byNetwork) + 1;
        }

        return new Slot(this, byAccount, byNetwork);
    }

    private void Release((bool Account, ulong Id) byAccount, (bool Account, ulong Id) byNetwork)
    {
        lock (_gate)
        {
            _total--;
            foreach (var key in (ReadOnlySpan<(bool, ulong)>)[byAccount, byNetwork])
            {
                if (--_used[key] == 0)
                {
                    _used.Remove(key);
                }
            }
        }
    }

    private static RegistryProblem Busy(string detail) =>
        new(StatusCodes.Status429TooManyRequests, "rate_limited", detail) { RetryAfter = TimeSpan.FromSeconds(5) };

    private sealed class Slot(UploadSlots owner, (bool Account, ulong Id) byAccount, (bool Account, ulong Id) byNetwork) : IDisposable
    {
        private bool _released;

        public void Dispose()
        {
            if (!_released)
            {
                _released = true;
                owner.Release(byAccount, byNetwork);
            }
        }
    }
}
