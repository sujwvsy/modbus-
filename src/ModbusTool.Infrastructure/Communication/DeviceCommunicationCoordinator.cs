using System.Collections.Concurrent;

namespace ModbusTool.Infrastructure.Communication;

public sealed class DeviceCommunicationCoordinator
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _controlPending = new(StringComparer.OrdinalIgnoreCase);

    public async ValueTask<IAsyncDisposable> AcquireControlAsync(string ipAddress, CancellationToken cancellationToken)
    {
        var gate = GetGate(ipAddress);
        _controlPending[ipAddress] = 0;
        try
        {
            await gate.WaitAsync(cancellationToken);
            return new ControlLease(gate, _controlPending, ipAddress);
        }
        catch
        {
            _controlPending.TryRemove(ipAddress, out _);
            throw;
        }
    }

    public bool TryAcquirePolling(string ipAddress, out IAsyncDisposable? lease)
    {
        var gate = GetGate(ipAddress);
        if (!gate.Wait(0))
        {
            lease = null;
            return false;
        }

        lease = new Lease(gate);
        return true;
    }

    public bool TryAcquireRecovery(string ipAddress, out IAsyncDisposable? lease)
    {
        if (_controlPending.ContainsKey(ipAddress))
        {
            lease = null;
            return false;
        }

        return TryAcquirePolling(ipAddress, out lease);
    }

    private SemaphoreSlim GetGate(string ipAddress)
    {
        return _gates.GetOrAdd(ipAddress, static _ => new SemaphoreSlim(1, 1));
    }

    private sealed class Lease : IAsyncDisposable
    {
        private SemaphoreSlim? _gate;

        public Lease(SemaphoreSlim gate)
        {
            _gate = gate;
        }

        public ValueTask DisposeAsync()
        {
            Interlocked.Exchange(ref _gate, null)?.Release();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ControlLease : IAsyncDisposable
    {
        private readonly ConcurrentDictionary<string, byte> _pending;
        private readonly string _ipAddress;
        private Lease? _lease;

        public ControlLease(SemaphoreSlim gate, ConcurrentDictionary<string, byte> pending, string ipAddress)
        {
            _lease = new Lease(gate);
            _pending = pending;
            _ipAddress = ipAddress;
        }

        public async ValueTask DisposeAsync()
        {
            _pending.TryRemove(_ipAddress, out _);
            if (_lease is { } lease)
            {
                _lease = null;
                await lease.DisposeAsync();
            }
        }
    }
}
