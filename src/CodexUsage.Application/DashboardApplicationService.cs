using CodexUsage.Domain;
using CodexUsage.Infrastructure;
using CodexUsage.Infrastructure.Collection;

namespace CodexUsage.Application;

public sealed class DashboardApplicationService : IUsageDashboardService
{
    private static readonly ProcessEfficiencyModeResult EfficiencyNotAttempted = new(
        ProcessExecutionMode.Efficiency,
        false,
        false,
        "Efficiency Mode has not been attempted");

    private readonly IUsageCollector _collector;
    private readonly IProcessEfficiencyMode _efficiencyMode;
    private readonly SemaphoreSlim _operationGate = new(1, 1);
    private readonly SemaphoreSlim _efficiencyGate = new(1, 1);
    private readonly object _efficiencyStateLock = new();
    private CollectorStatus? _collectorStatus;
    private ProcessEfficiencyModeResult _efficiencyResult = EfficiencyNotAttempted;
    private ProcessExecutionMode _requestedExecutionMode = ProcessExecutionMode.Efficiency;
    private long _efficiencyRevision;
    private bool _started;
    private bool _efficiencyAttempted;
    private int _disposed;

    public DashboardApplicationService(
        IUsageCollector collector,
        IProcessEfficiencyMode efficiencyMode)
    {
        _collector = collector ?? throw new ArgumentNullException(nameof(collector));
        _efficiencyMode = efficiencyMode ?? throw new ArgumentNullException(nameof(efficiencyMode));
        _collector.StatusChanged += OnCollectorStatusChanged;
    }

    public event EventHandler<DashboardApplicationStatus>? StatusChanged;

    public event EventHandler? UsageChanged;

    public async Task<DashboardSnapshot> StartAsync(
        DashboardQueryRequest request,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ValidateRequest(request);
        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            if (!_started)
            {
                await ApplyRequestedExecutionModeAsync().ConfigureAwait(false);
                PublishStatus("Starting collector");
                var status = await _collector.StartAsync(cancellationToken).ConfigureAwait(false);
                Interlocked.CompareExchange(ref _collectorStatus, status, null);
                Volatile.Write(ref _started, true);
            }

            return await QueryCoreAsync(request, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _operationGate.Release();
        }
    }

    public async Task<DashboardSnapshot> QueryAsync(
        DashboardQueryRequest request,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ValidateRequest(request);
        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            EnsureStarted();
            return await QueryCoreAsync(request, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _operationGate.Release();
        }
    }

    public Task<ProcessEfficiencyModeResult> SetProcessExecutionModeAsync(ProcessExecutionMode mode)
    {
        ThrowIfDisposed();
        if (mode is not ProcessExecutionMode.Interactive and not ProcessExecutionMode.Efficiency)
        {
            throw new ArgumentOutOfRangeException(nameof(mode), mode, null);
        }

        lock (_efficiencyStateLock)
        {
            _requestedExecutionMode = mode;
        }

        return ApplyRequestedExecutionModeAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _operationGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await _efficiencyGate.WaitAsync().ConfigureAwait(false);
            _efficiencyGate.Release();
            _collector.StatusChanged -= OnCollectorStatusChanged;
            await _collector.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            _operationGate.Release();
        }
    }

    private async Task<DashboardSnapshot> QueryCoreAsync(
        DashboardQueryRequest request,
        CancellationToken cancellationToken)
    {
        var scope = new UsageScopeQuery(
            RoundUpToEpochMilliseconds(request.StartUtc),
            RoundUpToEpochMilliseconds(request.EndUtc),
            request.MainThreadConversationId);
        var bucketsTask = _collector.QueryUsageBucketsAsync(scope, cancellationToken).AsTask();
        var recentMainThreadsTask = _collector.QueryRecentMainThreadsAsync(20, cancellationToken).AsTask();
        await Task.WhenAll(bucketsTask, recentMainThreadsTask).ConfigureAwait(false);
        var buckets = await bucketsTask.ConfigureAwait(false);
        var recentMainThreads = await recentMainThreadsTask.ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        var status = Volatile.Read(ref _collectorStatus)!;
        var result = await Task.Run(
            () => UsageAccounting.QueryBuckets(
                buckets,
                ToScanDiagnostics(status.Diagnostics),
                request.Models,
                request.Subjects,
                cancellationToken),
            cancellationToken).ConfigureAwait(false);
        return new DashboardSnapshot(status, result, recentMainThreads, GetEfficiencyResult());
    }

    // Stored timestamps are whole milliseconds. Rounding both boundaries up preserves [start, end).
    private static long RoundUpToEpochMilliseconds(DateTimeOffset value) =>
        value.ToUnixTimeMilliseconds() + (value.UtcTicks % TimeSpan.TicksPerMillisecond == 0 ? 0 : 1);

    private async Task<ProcessEfficiencyModeResult> ApplyRequestedExecutionModeAsync()
    {
        await _efficiencyGate.WaitAsync().ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            while (true)
            {
                ProcessExecutionMode requestedMode;
                lock (_efficiencyStateLock)
                {
                    requestedMode = _requestedExecutionMode;
                    if (_efficiencyAttempted && _efficiencyResult.Mode == requestedMode)
                    {
                        return _efficiencyResult;
                    }
                }

                var applied = await Task.Run(() => TryApplyEfficiencyMode(requestedMode)).ConfigureAwait(false);
                ProcessEfficiencyModeResult result;
                bool converged;
                lock (_efficiencyStateLock)
                {
                    result = applied with { Revision = checked(++_efficiencyRevision) };
                    _efficiencyResult = result;
                    _efficiencyAttempted = true;
                    converged = _requestedExecutionMode == requestedMode;
                }
                PublishStatus(result.Message);
                if (converged)
                {
                    return result;
                }
            }
        }
        finally
        {
            _efficiencyGate.Release();
        }
    }

    private ProcessEfficiencyModeResult TryApplyEfficiencyMode(ProcessExecutionMode mode)
    {
        try
        {
            return _efficiencyMode.TryApply(mode);
        }
        catch (Exception error)
        {
            return new(mode, false, false, $"{mode} transition failed: {error.Message}");
        }
    }

    private ProcessEfficiencyModeResult GetEfficiencyResult()
    {
        lock (_efficiencyStateLock)
        {
            return _efficiencyResult;
        }
    }

    private void OnCollectorStatusChanged(object? sender, CollectorStatus status)
    {
        var previous = Interlocked.Exchange(ref _collectorStatus, status);
        PublishStatus(status.Message);
        var usageChanged = Volatile.Read(ref _started)
            && status.Phase is not (CollectorPhase.Initializing or CollectorPhase.Stopped)
            && previous is not null
            && previous.UsageRevision != status.UsageRevision;
        if (usageChanged) PublishUsageChanged();
    }

    private void PublishUsageChanged()
    {
        var handlers = UsageChanged;
        if (handlers is null) return;
        foreach (EventHandler handler in handlers.GetInvocationList())
        {
            try
            {
                handler(this, EventArgs.Empty);
            }
            catch
            {
                // Consumers must not break the collector actor.
            }
        }
    }

    private void PublishStatus(string message)
    {
        var status = new DashboardApplicationStatus(Volatile.Read(ref _collectorStatus), GetEfficiencyResult(), message);
        var handlers = StatusChanged;
        if (handlers is null)
        {
            return;
        }

        foreach (EventHandler<DashboardApplicationStatus> handler in handlers.GetInvocationList())
        {
            try
            {
                handler(this, status);
            }
            catch
            {
                // UI subscribers must not break the collector actor.
            }
        }
    }

    private static ScanDiagnostics ToScanDiagnostics(CollectorDiagnostics value) => new(
        checked((int)Math.Min(value.FilesScanned, int.MaxValue)),
        checked((int)Math.Min(value.MalformedLines, int.MaxValue)),
        checked((int)Math.Min(value.DuplicateSnapshotsSkipped, int.MaxValue)),
        checked((int)Math.Min(value.ZeroBreakdownSnapshotsSkipped, int.MaxValue)),
        checked((int)Math.Min(value.InvalidTokenRelationshipsSkipped, int.MaxValue)));

    private static void ValidateRequest(DashboardQueryRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.EndUtc <= request.StartUtc)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "EndUtc must be later than StartUtc.");
        }

        if (request.MainThreadConversationId is { } mainThreadConversationId
            && !ConversationId.IsUuidV7(mainThreadConversationId))
        {
            throw new ArgumentException("Main thread conversation ID must be UUIDv7.", nameof(request));
        }
    }

    private void EnsureStarted()
    {
        if (!_started)
        {
            throw new InvalidOperationException("The dashboard service has not started.");
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

}
