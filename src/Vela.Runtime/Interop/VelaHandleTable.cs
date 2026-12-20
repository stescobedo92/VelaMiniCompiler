namespace Vela.Runtime.Interop;

/// <summary>Generation-checked object handle table for ABI v2 ownership.</summary>
public sealed class VelaHandleTable : IDisposable
{
    private readonly ulong _ownerId;
    private readonly object _gate = new();
    private Slot[] _slots = [];
    private int _slotCount;
    private readonly Stack<uint> _freeList = new();
    private bool _disposed;

    /// <summary>Creates a handle table scoped to <paramref name="ownerId"/>.</summary>
    /// <param name="ownerId">The owner identifier stamped on issued handles.</param>
    public VelaHandleTable(ulong ownerId)
    {
        _ownerId = ownerId;
    }

    /// <summary>Stores <paramref name="value"/> and returns an owning handle.</summary>
    /// <param name="value">The managed value to store.</param>
    /// <param name="typeContract">The ABI type contract for the stored value.</param>
    /// <returns>A handle referencing the stored value.</returns>
    public VelaHandle Create(object value, ulong typeContract)
    {
        ArgumentNullException.ThrowIfNull(value);

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var slotIndex = RentSlotIndex();
            ref var slot = ref _slots[slotIndex];
            slot.Value = value;
            slot.TypeContract = typeContract;
            slot.RefCount = 1;
            slot.IsActive = true;

            return new VelaHandle(_ownerId, slotIndex, slot.Generation, typeContract);
        }
    }

    /// <summary>Resolves a handle to a typed value when ownership and generation are valid.</summary>
    /// <typeparam name="T">The expected managed type.</typeparam>
    /// <param name="handle">The handle to resolve.</param>
    /// <param name="expectedType">The expected ABI type contract.</param>
    /// <returns>The resolution status and value when successful.</returns>
    public (VelaAbiStatus Status, T? Value) Resolve<T>(VelaHandle handle, ulong expectedType)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!TryGetActiveSlot(handle, out var slot, out var status))
            {
                return (status, default);
            }

            if (slot.TypeContract != expectedType)
            {
                return (VelaAbiStatus.WrongType, default);
            }

            if (slot.Value is not T typedValue)
            {
                return (VelaAbiStatus.WrongType, default);
            }

            return (VelaAbiStatus.Success, typedValue);
        }
    }

    /// <summary>Increments the reference count for an active handle.</summary>
    /// <param name="handle">The handle to retain.</param>
    /// <returns>The retain status.</returns>
    public VelaAbiResult Retain(VelaHandle handle)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!TryGetActiveSlotIndex(handle, out var slotIndex, out var status))
            {
                return VelaAbiResult.Fail(status);
            }

            ref var slot = ref _slots[slotIndex];
            slot.RefCount = checked(slot.RefCount + 1);
            return VelaAbiResult.Ok();
        }
    }

    /// <summary>Releases one reference to a handle, recycling the slot when the count reaches zero.</summary>
    /// <param name="handle">The handle to release.</param>
    /// <returns>The release status, including <see cref="VelaAbiStatus.InternalError"/> if cleanup fails after the handle is invalidated.</returns>
    public VelaAbiResult Release(VelaHandle handle)
    {
        object? releasedValue;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!TryGetActiveSlotIndex(handle, out var slotIndex, out var status))
            {
                return VelaAbiResult.Fail(status);
            }

            ref var slot = ref _slots[slotIndex];
            slot.RefCount--;
            if (slot.RefCount > 0)
            {
                return VelaAbiResult.Ok();
            }

            releasedValue = slot.Value;
            slot.Value = null;
            slot.TypeContract = 0;
            slot.IsActive = false;

            // A slot whose generation would wrap is retired rather than reused, so no old handle can match it again.
            if (slot.Generation != uint.MaxValue)
            {
                slot.Generation++;
                _freeList.Push(handle.Slot);
            }
        }

        // User cleanup runs outside the lock and after the handle is invalidated. Cleanup failures are
        // reported as an ABI result rather than thrown across the native boundary.
        try
        {
            DisposeStoredValue(releasedValue);
            return VelaAbiResult.Ok();
        }
        catch (Exception)
        {
            return VelaAbiResult.Fail(VelaAbiStatus.InternalError);
        }
    }

    /// <inheritdoc />
    /// <exception cref="AggregateException">One or more stored values failed to dispose. All handles have still been invalidated.</exception>
    public void Dispose()
    {
        List<object> activeValues;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            activeValues = new List<object>(_slotCount);
            for (var index = 0; index < _slotCount; index++)
            {
                ref var slot = ref _slots[index];
                if (slot.IsActive && slot.Value is not null)
                {
                    activeValues.Add(slot.Value);
                }

                slot = default;
            }

            _slots = [];
            _slotCount = 0;
            _freeList.Clear();
        }

        // Every value is disposed even when an earlier one throws; failures are reported together.
        List<Exception>? failures = null;
        foreach (var value in activeValues)
        {
            try
            {
                DisposeStoredValue(value);
            }
            catch (Exception exception)
            {
                (failures ??= []).Add(exception);
            }
        }

        if (failures is not null)
        {
            throw new AggregateException("One or more handle values failed to dispose.", failures);
        }
    }

    private uint RentSlotIndex()
    {
        if (_freeList.TryPop(out var slotIndex))
        {
            return slotIndex;
        }

        // Grow geometrically: growing by one slot made issuing n handles O(n^2) in time and allocation.
        if (_slotCount == _slots.Length)
        {
            Array.Resize(ref _slots, Math.Max(4, _slots.Length * 2));
        }

        return (uint)_slotCount++;
    }

    private bool TryGetActiveSlot(VelaHandle handle, out Slot slot, out VelaAbiStatus status)
    {
        if (!TryGetActiveSlotIndex(handle, out var slotIndex, out status))
        {
            slot = default;
            return false;
        }

        slot = _slots[slotIndex];
        return true;
    }

    private bool TryGetActiveSlotIndex(VelaHandle handle, out uint slotIndex, out VelaAbiStatus status)
    {
        if (handle.Owner != _ownerId)
        {
            slotIndex = 0;
            status = VelaAbiStatus.WrongOwner;
            return false;
        }

        if (handle.Slot >= _slotCount)
        {
            slotIndex = 0;
            status = VelaAbiStatus.StaleHandle;
            return false;
        }

        ref var slot = ref _slots[handle.Slot];
        if (!slot.IsActive || slot.Generation != handle.Generation)
        {
            slotIndex = 0;
            status = VelaAbiStatus.StaleHandle;
            return false;
        }

        if (slot.TypeContract != handle.TypeContract)
        {
            slotIndex = 0;
            status = VelaAbiStatus.WrongType;
            return false;
        }

        slotIndex = handle.Slot;
        status = VelaAbiStatus.Success;
        return true;
    }

    private static void DisposeStoredValue(object? value)
    {
        switch (value)
        {
            case IAsyncDisposable asyncDisposable:
                asyncDisposable.DisposeAsync().AsTask().GetAwaiter().GetResult();
                break;
            case IDisposable disposable:
                disposable.Dispose();
                break;
        }
    }

    private struct Slot
    {
        public object? Value;
        public ulong TypeContract;
        public uint Generation;
        public uint RefCount;
        public bool IsActive;
    }
}
