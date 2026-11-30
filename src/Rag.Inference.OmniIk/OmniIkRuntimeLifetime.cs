namespace Rag.Inference.OmniIk;

public sealed class OmniIkRuntimeAttemptRetiredException : InvalidOperationException
{
    internal OmniIkRuntimeAttemptRetiredException(Exception cause)
        : base("The failed operation's owned OmniIk runtime was verified stopped with no remaining leases.", cause) { }
}

/// <summary>Keeps ownership of instances created for one application host.</summary>
public sealed class OmniIkRuntimeLifetime
{
    private readonly Func<OmniIkRuntimeRequest, CancellationToken, ValueTask<OmniIkRuntimeLease>> _acquire;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<(int Pid, long Start), OwnedRuntime> _owned = [];
    private int _operations;
    private bool _closing;
    private TaskCompletionSource? _drained;

    public OmniIkRuntimeLifetime() : this(new OmniIkRuntimeSupervisor(), TimeProvider.System) { }

    internal OmniIkRuntimeLifetime(OmniIkRuntimeSupervisor supervisor, TimeProvider clock)
        : this(supervisor.AcquireAsync, clock) { }

    internal OmniIkRuntimeLifetime(
        Func<OmniIkRuntimeRequest, CancellationToken, ValueTask<OmniIkRuntimeLease>> acquire, TimeProvider clock)
    {
        _acquire = acquire;
        _clock = clock;
    }

    public Task<T> RunAsync<T>(OmniIkRuntimeRequest request,
        Func<OmniIkRuntimeLease, CancellationToken, Task<T>> operation, CancellationToken cancellationToken = default) =>
        RunCoreAsync(request, operation, null, cancellationToken);

    /// <summary>
    /// Retires an owned failed attempt only when this operation is its last reader and the supervisor verifies its stop.
    /// On verified retirement a typed exception distinguishes safe replay from ordinary request failure.
    /// </summary>
    public Task<T> RunWithRetirementAsync<T>(OmniIkRuntimeRequest request,
        Func<OmniIkRuntimeLease, CancellationToken, Task<T>> operation, Func<Exception, bool> retireOnFailure,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(retireOnFailure);
        return RunCoreAsync(request, operation, retireOnFailure, cancellationToken);
    }

    private async Task<T> RunCoreAsync<T>(OmniIkRuntimeRequest request,
        Func<OmniIkRuntimeLease, CancellationToken, Task<T>> operation, Func<Exception, bool>? retireOnFailure,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        OmniIkRuntimeLease lease;
        OwnedRuntime? owner;
        (int Pid, long Start) key;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_closing) throw new InvalidOperationException("The local OmniIk host is shutting down.");
            lease = await _acquire(request, cancellationToken).ConfigureAwait(false);
            key = (lease.ProcessId, lease.Identity.ProcessStartTimeUtcTicks);
            if (lease is { InstanceMode: OmniIkRuntimeInstanceMode.CreatedByRun, Ownership: OmniIkRuntimeProcessOwnership.OwnedByRun })
                _owned.Add(key, new OwnedRuntime(lease));
            _owned.TryGetValue(key, out owner);
            if (owner is not null) owner.Operations++;
            _operations++;
        }
        finally { _gate.Release(); }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return await operation(lease, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (owner is not null && retireOnFailure is not null
            && ex is not OperationCanceledException && !cancellationToken.IsCancellationRequested && retireOnFailure(ex))
        {
            if (await RetireFailedAttemptAsync(key, owner, lease, cancellationToken).ConfigureAwait(false))
                throw new OmniIkRuntimeAttemptRetiredException(ex);
            throw;
        }
        finally
        {
            try
            {
                if (!ReferenceEquals(owner?.Creator, lease))
                    await lease.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
                try
                {
                    if (owner is not null && --owner.Operations == 0) owner.IdleSince = _clock.GetTimestamp();
                    if (--_operations == 0) _drained?.TrySetResult();
                }
                finally { _gate.Release(); }
            }
        }
    }

    private async Task<bool> RetireFailedAttemptAsync((int Pid, long Start) key, OwnedRuntime owner,
        OmniIkRuntimeLease failed, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_owned.TryGetValue(key, out var tracked) || !ReferenceEquals(tracked, owner)
                || owner.Operations != 1 || owner.Creator.IsDisposed || failed.IsDisposed)
                return false;

            // A local reused lease may fail while the creator is idle. Release only that reader first.
            if (!ReferenceEquals(owner.Creator, failed))
                await failed.DisposeAsync().ConfigureAwait(false);

            var stopped = await owner.Creator.StopOwnedAsync(CancellationToken.None).ConfigureAwait(false);
            if (!stopped.Stopped || stopped.RemainingLeaseCount != 0) return false;
            _owned.Remove(key);
            await owner.Creator.DisposeAsync().ConfigureAwait(false);
            // An absent ownership ledger alone does not prove the process was stopped by this attempt.
            return stopped.Status == OmniIkShutdownStatus.Stopped;
        }
        finally { _gate.Release(); }
    }

    public Task<IReadOnlyList<OmniIkShutdownResult>> StopIdleAsync(TimeSpan idleFor,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(idleFor, TimeSpan.Zero);
        return StopOwnedAsync(idleFor, closing: false, cancellationToken);
    }

    public async Task<IReadOnlyList<OmniIkShutdownResult>> ShutdownAsync(CancellationToken cancellationToken = default)
    {
        Task drained;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _closing = true;
            drained = _operations == 0 ? Task.CompletedTask
                : (_drained ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
        }
        finally { _gate.Release(); }
        await drained.WaitAsync(cancellationToken).ConfigureAwait(false);
        return await StopOwnedAsync(TimeSpan.Zero, closing: true, cancellationToken).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<OmniIkShutdownResult>> StopOwnedAsync(TimeSpan idleFor, bool closing,
        CancellationToken cancellationToken)
    {
        List<OmniIkShutdownResult> results = [];
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_closing != closing) return results;
            foreach (var (key, owner) in _owned.ToArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (owner.Operations != 0 || (!closing && _clock.GetElapsedTime(owner.IdleSince) < idleFor))
                    continue;
                var result = await owner.Creator.StopOwnedAsync(cancellationToken).ConfigureAwait(false);
                results.Add(result);
                if (!closing && result.Status == OmniIkShutdownStatus.RejectedOtherLeases) continue;

                // StopOwnedAsync is the only path that can terminate a process.
                // On refusal, relinquish ownership and leave the process alone.
                _owned.Remove(key);
                await owner.Creator.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally { _gate.Release(); }
        return results;
    }

    private sealed class OwnedRuntime(OmniIkRuntimeLease creator)
    {
        public OmniIkRuntimeLease Creator { get; } = creator;
        public int Operations { get; set; }
        public long IdleSince { get; set; }
    }
}
