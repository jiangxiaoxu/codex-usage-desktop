using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using CodexUsage.App.Services;
using CodexUsage.Application;
using CodexUsage.Domain;
using CodexUsage.Infrastructure.Collection;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace CodexUsage.App.ViewModels;

public sealed class DashboardViewModel : INotifyPropertyChanged, IDisposable
{
    private static readonly TimeSpan RangeDebounce = TimeSpan.FromMilliseconds(125);
    private static readonly TimeSpan OptionDebounce = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan DataRefreshDelay = TimeSpan.FromMilliseconds(350);
    private readonly IUsageDashboardService _service;
    private readonly IUiDispatcher _dispatcher;
    private readonly StartupRegistrationCoordinator _startupTask;
    private readonly IReleaseUpdateService _packageUpdate;
    private readonly TimeProvider _timeProvider;
    private readonly ReleaseUpdateCheckCoordinator _updateCheckCoordinator = new();
    private readonly ReleaseUpdateCheckSchedule _automaticUpdateSchedule = new(TimeSpan.FromHours(6));
    private readonly ReleaseUpdateDownloadCoordinator _updateDownloadCoordinator = new();
    private readonly ReleaseUpdateInstallerLaunchCoordinator _installerLaunchCoordinator = new();
    private readonly DashboardPresentationCollections _presentation = new();
    private readonly DashboardSnapshotApplicationLifecycle _snapshotApplicationLifecycle = new();
    private readonly TimeSpan _rangeDebounceDelay;
    private ITimer? _queryTimer;
    private readonly object _queryPumpLock = new();
    private CancellationTokenSource? _automaticUpdateCancellation;
    private Task? _automaticUpdateLoop;
    private bool _isStartupEnabled;
    private bool _isStartupAvailable;
    private bool _suppressStartupUpdate;
    private bool _initialized;
    private bool _initialLoadPending = true;
    private bool _selectingAll;
    private ImmutableArray<string>? _selectedModels;
    private ImmutableArray<SubjectFilter>? _selectedSubjects;
    private double _rangeHours = 12;
    private double _rangeScalePosition = DashboardTimeRangeScale.HoursToPosition(12);
    private DashboardCustomRange? _customRange;
    private string? _selectedMainThreadId;
    private MainThreadFilterOption? _selectedMainThreadOption;
    private string _mainThreadInputText = string.Empty;
    private bool _hasMainThreadInputError;
    private readonly ObservableCollection<MainThreadFilterOption> _mainThreadOptions = [];
    private string _healthStatusText = "正在启动";
    private string _lastReconciliationText = "—";
    private string _sourceFilesText = "0";
    private string _retryQueueText = "0";
    private string _watcherStatusText = "启动中";
    private long _collectorConflicts;
    private string _headerStatusText = "正在启动";
    private string _headerStatusGlyph = "\uE895";
    private DashboardHeaderStatusTone _headerStatusTone = DashboardHeaderStatusTone.Muted;
    private Brush? _headerStatusBrush;
    private bool _isFilterRefreshing;
    private string? _filterRefreshError;
    private string _coverageText = "等待首次对账";
    private string _unpricedUsageText = string.Empty;
    private string _collectorStatusText = "正在启动采集器";
    private CollectorStatus? _pendingStatus;
    private CollectorStatus? _displayedStatus;
    private string _platformStatusText;
    private ReleaseUpdatePackage? _availableUpdate;
    private string? _downloadedUpdateInstallerPath;
    private ReleaseUpdateDownloadTicket? _downloadedUpdateTicket;
    private ReleaseUpdateDownloadTicket? _activeUpdateDownloadTicket;
    private bool _isDownloading;
    private double _updateDownloadProgressPercent;
    private bool _isUpdateDownloadIndeterminate = true;
    private string _updateDownloadProgressText = "下载中";
    private long _updateStateGeneration;
    private long _snapshotRequestGeneration;
    private int _busyCount;
    private SnapshotQueryRequest? _activeSnapshotQuery;
    private PendingFilterQuery? _pendingFilterQuery;
    private bool _dataRefreshPending;
    private long? _dataRefreshQueuedAt;
    private bool _dashboardVisible;
    private int _updateCheckInFlight;
    private int _disposed;

    public DashboardViewModel(
        IUsageDashboardService service,
        IUiDispatcher dispatcher,
        IStartupRegistrationService startupTask,
        IReleaseUpdateService packageUpdate,
        TimeProvider? timeProvider = null)
        : this(service, dispatcher, startupTask, packageUpdate, timeProvider, RangeDebounce)
    {
    }

    internal DashboardViewModel(
        IUsageDashboardService service,
        IUiDispatcher dispatcher,
        IStartupRegistrationService startupTask,
        IReleaseUpdateService packageUpdate,
        TimeProvider? timeProvider,
        TimeSpan rangeDebounce)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _startupTask = new StartupRegistrationCoordinator(startupTask ?? throw new ArgumentNullException(nameof(startupTask)));
        _packageUpdate = packageUpdate ?? throw new ArgumentNullException(nameof(packageUpdate));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _rangeDebounceDelay = rangeDebounce;
        if (_rangeDebounceDelay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(rangeDebounce));
        }
        _platformStatusText = packageUpdate.IsAvailable
            ? "Release feed 可用"
            : UnconfiguredReleaseUpdateService.DiagnosticMessage;
        _service.StatusChanged += OnStatusChanged;
        _service.UsageChanged += OnUsageChanged;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler<DashboardSnapshotApplicationEventArgs>? SnapshotApplying;
    public event EventHandler<DashboardSnapshotApplicationEventArgs>? SnapshotApplied;

    public ObservableCollection<MetricCard> Metrics => _presentation.Metrics;
    public ObservableCollection<CostSlice> CostSlices => _presentation.CostSlices;
    public ObservableCollection<ModelUsageRow> Models => _presentation.Models;
    public ObservableCollection<SubjectUsageRow> Subjects => _presentation.Subjects;
    public ObservableCollection<DiagnosticRow> Diagnostics => _presentation.Diagnostics;
    public ObservableCollection<ModelFilterOption> ModelOptions => _presentation.ModelOptions;
    public ObservableCollection<SubjectFilterOption> AgentOptions => _presentation.AgentOptions;
    public ObservableCollection<MainThreadFilterOption> MainThreadOptions => _mainThreadOptions;

    public bool IsStartupEnabled
    {
        get => _isStartupEnabled;
        set
        {
            if (!SetProperty(ref _isStartupEnabled, value) || _suppressStartupUpdate) return;
            _ = SetStartupEnabledAsync(value);
        }
    }

    public bool IsStartupAvailable
    {
        get => _isStartupAvailable;
        private set => SetProperty(ref _isStartupAvailable, value);
    }

    public bool CanCheckUpdates => _packageUpdate.IsAvailable && Volatile.Read(ref _updateCheckInFlight) == 0;
    public bool CanDownloadUpdate => _availableUpdate is not null
        && _downloadedUpdateInstallerPath is null
        && !_updateDownloadCoordinator.IsInFlight;
    public bool CanRunDownloadedUpdate => _downloadedUpdateInstallerPath is not null
        && _downloadedUpdateTicket is { } ticket
        && _updateDownloadCoordinator.IsCurrent(ticket);
    public bool IsDownloading { get => _isDownloading; private set => SetProperty(ref _isDownloading, value); }
    public double UpdateDownloadProgressPercent
    {
        get => _updateDownloadProgressPercent;
        private set => SetProperty(ref _updateDownloadProgressPercent, value);
    }
    public bool IsUpdateDownloadIndeterminate
    {
        get => _isUpdateDownloadIndeterminate;
        private set => SetProperty(ref _isUpdateDownloadIndeterminate, value);
    }
    public string UpdateDownloadProgressText
    {
        get => _updateDownloadProgressText;
        private set => SetProperty(ref _updateDownloadProgressText, value);
    }
    public string DownloadUpdateLabel => _availableUpdate is { } update
        ? $"下载并校验 {update.Version}"
        : "下载更新";
    public string RunUpdateLabel => _availableUpdate is { } update
        ? $"运行安装器 {update.Version}"
        : "运行安装器";

    public double RangeHours => _rangeHours;
    public double RangeScalePosition => _rangeScalePosition;

    internal void SetSliderPosition(double position, bool isIntermediate)
    {
        var transition = DashboardTimeRangeTransition.FromUserPosition(_rangeHours, position, _customRange is not null);
        ApplyRangeTransition(transition);
        if (transition.ClearCustomRange) ClearCustomRange();
        if (transition.QueryRequired) ScheduleFilterQuery(isIntermediate ? _rangeDebounceDelay : TimeSpan.Zero);
        else if (!isIntermediate) FlushPendingFilterQuery();
    }

    public string RangeLabel => _customRange?.Label ?? DashboardTimeRangeScale.FormatHours(RangeHours);

    public DateTimeOffset? CustomStartDateSgt => _customRange?.StartDateSgt;

    public DateTimeOffset? CustomEndDateSgt => _customRange?.EndDateSgt;

    public string? SelectedMainThreadId
    {
        get => _selectedMainThreadId;
        private set
        {
            var normalized = ConversationId.IsUuidV7(value?.Trim()) ? value!.Trim().ToLowerInvariant() : null;
            if (SetProperty(ref _selectedMainThreadId, normalized))
                ScheduleFilterQuery();
        }
    }

    public MainThreadFilterOption? SelectedMainThreadOption => _selectedMainThreadOption;
    public bool HasMainThreadInputError => _hasMainThreadInputError;
    public string MainThreadInputValidationMessage => HasMainThreadInputError
        ? "请输入完整的 UUIDv7 主线程 ID."
        : string.Empty;

    public void SelectMainThreadOption(MainThreadFilterOption option)
    {
        ArgumentNullException.ThrowIfNull(option);
        SetProperty(ref _mainThreadInputText, option.DisplayLabel, nameof(MainThreadInputText));
        SetMainThreadInputError(false);
        SetProperty(ref _selectedMainThreadOption, option, nameof(SelectedMainThreadOption));
        SelectedMainThreadId = option.ConversationId;
    }

    public string MainThreadInputText
    {
        get => _mainThreadInputText;
        set
        {
            var input = value ?? string.Empty;
            var trimmed = input.Trim();
            if (trimmed.Length == 0)
            {
                if (ClearMainThreadFilterCore())
                {
                    ScheduleFilterQuery();
                }
                return;
            }

            if (ConversationId.IsUuidV7(trimmed))
            {
                var canonicalId = trimmed.ToLowerInvariant();
                SetProperty(ref _mainThreadInputText, canonicalId, nameof(MainThreadInputText));
                SetMainThreadInputError(false);
                SetProperty(ref _selectedMainThreadOption, null, nameof(SelectedMainThreadOption));
                SelectedMainThreadId = canonicalId;
                return;
            }

            if (_selectedMainThreadOption is { } selectedOption
                && string.Equals(selectedOption.DisplayLabel, input, StringComparison.Ordinal))
            {
                SetProperty(ref _mainThreadInputText, input, nameof(MainThreadInputText));
                SetMainThreadInputError(false);
                return;
            }

            SetProperty(ref _mainThreadInputText, input, nameof(MainThreadInputText));
            SetMainThreadInputError(true);
        }
    }

    public string HealthStatusText { get => _healthStatusText; private set => SetProperty(ref _healthStatusText, value); }
    public string LastReconciliationText { get => _lastReconciliationText; private set => SetProperty(ref _lastReconciliationText, value); }
    public string SourceFilesText { get => _sourceFilesText; private set => SetProperty(ref _sourceFilesText, value); }
    public string RetryQueueText { get => _retryQueueText; private set => SetProperty(ref _retryQueueText, value); }
    public string WatcherStatusText { get => _watcherStatusText; private set => SetProperty(ref _watcherStatusText, value); }
    public bool IsFilterRefreshing => _isFilterRefreshing;
    public bool ShowHeaderStatusGlyph => !IsFilterRefreshing;
    public string HeaderStatusText => IsFilterRefreshing
        ? "正在刷新筛选结果"
        : _filterRefreshError ?? _headerStatusText;
    public string HeaderStatusGlyph => _filterRefreshError is null ? _headerStatusGlyph : "\uE7BA";
    public Brush HeaderStatusBrush => _headerStatusBrush ??= HeaderStatusBrushFor(IsFilterRefreshing
        ? DashboardHeaderStatusTone.Accent
        : _filterRefreshError is not null ? DashboardHeaderStatusTone.Danger : _headerStatusTone);
    public string CoverageText { get => _coverageText; private set => SetProperty(ref _coverageText, value); }
    public string UnpricedUsageText
    {
        get => _unpricedUsageText;
        private set
        {
            if (SetProperty(ref _unpricedUsageText, value))
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasUnpricedUsage)));
        }
    }
    public bool HasUnpricedUsage => UnpricedUsageText.Length != 0;
    public string CollectorStatusText { get => _collectorStatusText; private set => SetProperty(ref _collectorStatusText, value); }
    public string PlatformStatusText { get => _platformStatusText; private set => SetProperty(ref _platformStatusText, value); }
    public bool IsBusy => Volatile.Read(ref _busyCount) > 0;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        var startup = LoadStartupStateAsync(cancellationToken);
        try
        {
            await _service.StartAsync(cancellationToken);
            lock (_queryPumpLock)
            {
                _initialized = true;
            }
            await StartQueryPumpAsync();
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            CollectorStatusText = $"采集失败: {error.Message}";
            if (IsFilterRefreshing) SetFilterRefreshStatus(refreshing: false, CollectorStatusText);
            throw;
        }
        finally
        {
            await startup;
        }
    }

    public Task<ReleaseUpdateCheckResult?> CheckForUpdatesAsync(CancellationToken cancellationToken = default) =>
        CheckForUpdatesCoreAsync(cancellationToken);

    public void StartAutomaticUpdateChecks(CancellationToken applicationLifetime)
    {
        if (!_packageUpdate.IsAvailable || Volatile.Read(ref _disposed) != 0) return;
        if (_automaticUpdateLoop is not null) return;

        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(applicationLifetime);
        _automaticUpdateCancellation = cancellation;
        _automaticUpdateLoop = RunAutomaticUpdateChecksAsync(cancellation.Token);
    }

    private async Task<ReleaseUpdateCheckResult?> CheckForUpdatesCoreAsync(CancellationToken cancellationToken)
    {
        if (!_updateCheckCoordinator.TryBegin()) return null;
        Interlocked.Exchange(ref _updateCheckInFlight, 1);
        QueuePropertyChanged(nameof(CanCheckUpdates));
        BeginBusy();
        try
        {
            ReleaseUpdateCheckResult result;
            try
            {
                result = await _packageUpdate.CheckAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                result = new ReleaseUpdateCheckResult(
                    _packageUpdate.IsAvailable,
                    false,
                    $"检查更新失败: {error.Message}");
            }

            if (!_installerLaunchCoordinator.IsInFlight)
            {
                var generation = Interlocked.Increment(ref _updateStateGeneration);
                _updateDownloadCoordinator.Invalidate();
                QueuePropertyChanged(nameof(CanDownloadUpdate));
                QueuePropertyChanged(nameof(CanRunDownloadedUpdate));
                QueueUi(() => ApplyUpdateCheck(result, generation));
            }

            return result;
        }
        finally
        {
            EndBusy();
            _updateCheckCoordinator.Complete();
            Interlocked.Exchange(ref _updateCheckInFlight, 0);
            QueuePropertyChanged(nameof(CanCheckUpdates));
        }
    }

    public async Task DownloadUpdateAsync(CancellationToken cancellationToken = default)
    {
        var update = _availableUpdate;
        if (update is null
            || _downloadedUpdateInstallerPath is not null
            || !_updateDownloadCoordinator.TryBegin(out var ticket))
        {
            return;
        }

        BeginBusy();
        QueuePropertyChanged(nameof(CanDownloadUpdate));
        QueueUi(() => StartUpdateDownload(ticket));
        try
        {
            var progress = new Progress<ReleaseUpdateDownloadProgress>(
                value => QueueUi(() => ApplyUpdateDownloadProgress(value, ticket)));
            var result = await _packageUpdate.DownloadAsync(update, progress, cancellationToken).ConfigureAwait(false);
            QueueUi(() => ApplyUpdateDownload(result, ticket));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            QueueUi(() => ApplyUpdateDownload(
                new ReleaseUpdateDownloadResult(
                    ReleaseUpdateDownloadStatus.Cancelled,
                    "更新下载已取消; 未启动安装器"),
                ticket));
        }
        catch (Exception error)
        {
            QueueUi(() => ApplyUpdateDownload(
                new ReleaseUpdateDownloadResult(
                    ReleaseUpdateDownloadStatus.Failed,
                    $"更新下载失败: {error.Message}"),
                ticket));
        }
        finally
        {
            _updateDownloadCoordinator.Complete(ticket);
            QueuePropertyChanged(nameof(CanDownloadUpdate));
            EndBusy();
        }
    }

    public bool TryGetDownloadedUpdateInstaller(
        out string installerPath,
        out ReleaseUpdatePackage package,
        out long updateStateGeneration)
    {
        if (_downloadedUpdateInstallerPath is { } path
            && _downloadedUpdateTicket is { } ticket
            && _availableUpdate is { } availableUpdate
            && _updateDownloadCoordinator.IsCurrent(ticket)
            && File.Exists(path))
        {
            installerPath = path;
            package = availableUpdate;
            updateStateGeneration = Volatile.Read(ref _updateStateGeneration);
            return true;
        }

        installerPath = string.Empty;
        package = null!;
        updateStateGeneration = 0;
        return false;
    }

    public bool TryBeginInstallerLaunch(
        out string installerPath,
        out ReleaseUpdatePackage package,
        out long updateStateGeneration)
    {
        installerPath = string.Empty;
        package = null!;
        updateStateGeneration = 0;
        if (!_installerLaunchCoordinator.TryBegin()) return false;
        if (TryGetDownloadedUpdateInstaller(out installerPath, out package, out updateStateGeneration)) return true;

        _installerLaunchCoordinator.Complete();
        return false;
    }

    public void CompleteInstallerLaunch() => _installerLaunchCoordinator.Complete();

    public bool IsDownloadedUpdateCurrent(
        string installerPath,
        ReleaseUpdatePackage package,
        long updateStateGeneration) =>
        updateStateGeneration == Volatile.Read(ref _updateStateGeneration)
        && ReferenceEquals(_availableUpdate, package)
        && string.Equals(_downloadedUpdateInstallerPath, installerPath, StringComparison.Ordinal);

    public void ReportUpdateInstallerLaunchFailure(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        SetPlatformStatus($"无法启动更新安装器: {error.Message}");
    }

    public void ReportUpdateInstallerLaunchBlocked(string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        SetPlatformStatus(message);
    }

    public void ResetFilters()
    {
        ClearCustomRange();
        ApplyRangeTransition(DashboardTimeRangeTransition.FromProgrammaticHours(_rangeHours, 12));
        ClearMainThreadFilterCore();
        SelectAllOptions(models: true, subjects: true);
    }

    public void ClearMainThreadFilter()
    {
        ClearMainThreadFilterCore();
        ScheduleFilterQuery();
    }

    public void SelectAllModels()
    {
        if (_selectedModels is not null) SelectAllOptions(models: true, subjects: false);
    }

    public void SelectAllAgents()
    {
        if (_selectedSubjects is not null) SelectAllOptions(models: false, subjects: true);
    }

    private void SelectAllOptions(bool models, bool subjects)
    {
        _selectingAll = true;
        try
        {
            if (models)
            {
                _selectedModels = null;
                foreach (var option in ModelOptions) option.IsSelected = true;
            }
            if (subjects)
            {
                _selectedSubjects = null;
                foreach (var option in AgentOptions) option.IsSelected = true;
            }
        }
        finally
        {
            _selectingAll = false;
        }
        ScheduleFilterQuery();
    }

    public bool TryApplyCustomDateRange(
        DateTimeOffset? startDate,
        DateTimeOffset? endDate,
        out string validationMessage)
    {
        if (!DashboardCustomRange.TryCreateFromSgtDates(
                startDate,
                endDate,
                out var range,
                out validationMessage))
        {
            return false;
        }

        _customRange = range;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RangeLabel)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CustomStartDateSgt)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CustomEndDateSgt)));
        ScheduleFilterQuery();
        return true;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        CancelAutomaticUpdateChecks();
        _updateDownloadCoordinator.Cancel();
        SnapshotQueryRequest? activeSnapshotQuery;
        lock (_queryPumpLock)
        {
            activeSnapshotQuery = _activeSnapshotQuery;
            _pendingFilterQuery = null;
            _dataRefreshPending = false;
        }
        _queryTimer?.Dispose();
        activeSnapshotQuery?.Cancel();
        SetFilterRefreshStatus(refreshing: false);
        _service.StatusChanged -= OnStatusChanged;
        _service.UsageChanged -= OnUsageChanged;
        UnsubscribeOptions();
    }

    public async Task StopAutomaticUpdateChecksAsync()
    {
        CancelAutomaticUpdateChecks();
        var loop = _automaticUpdateLoop;
        if (loop is not null)
        {
            try
            {
                await loop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        _automaticUpdateCancellation?.Dispose();
        _automaticUpdateCancellation = null;
    }

    private async Task RunAutomaticUpdateChecksAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (_automaticUpdateSchedule.Start(_timeProvider.GetUtcNow()))
            {
                _ = await CheckForUpdatesCoreAsync(cancellationToken).ConfigureAwait(false);
            }

            using var timer = new PeriodicTimer(TimeSpan.FromHours(6), _timeProvider);
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                if (_automaticUpdateSchedule.IsDue(_timeProvider.GetUtcNow()))
                {
                    _ = await CheckForUpdatesCoreAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private void CancelAutomaticUpdateChecks()
    {
        _automaticUpdateSchedule.Cancel();
        _updateCheckCoordinator.Cancel();
        _automaticUpdateCancellation?.Cancel();
    }

    private async Task RunSnapshotQueryAsync(SnapshotQueryRequest query, bool unservedUsageChange)
    {
        var purpose = query.Purpose;
        var requestGeneration = query.Generation;
        var cancellationToken = query.Cancellation.Token;
        var statusAtStart = _displayedStatus;
        BeginBusy();
        try
        {
            var snapshot = await _service.QueryAsync(CreateRequest(), cancellationToken).ConfigureAwait(false);
            if (!IsCurrentSnapshotRequest(requestGeneration, cancellationToken)) return;
            var applied = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!QueueUi(() =>
            {
                if (!IsCurrentSnapshotRequest(requestGeneration, cancellationToken))
                {
                    applied.SetResult(false);
                    return;
                }

                try
                {
                    // Collector progress can advance while the service aggregates the query.
                    if (_displayedStatus is { } latest && !ReferenceEquals(statusAtStart, latest))
                        snapshot = snapshot with { Collector = latest };
                    ApplySnapshot(snapshot, purpose);
                    if ((purpose == DashboardSnapshotApplyPurpose.UserFilter || _filterRefreshError is not null)
                        && IsCurrentSnapshotRequest(requestGeneration, cancellationToken))
                    {
                        SetFilterRefreshStatus(refreshing: false);
                    }
                    applied.SetResult(true);
                }
                catch (Exception error)
                {
                    applied.SetException(error);
                }
            })) return;
            if (await applied.Task.WaitAsync(cancellationToken).ConfigureAwait(false)) unservedUsageChange = false;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            if (!IsCurrentSnapshotRequest(requestGeneration, cancellationToken)) return;
            // A failed automatic refresh waits for the next usage signal instead of retrying in a loop.
            if (purpose != DashboardSnapshotApplyPurpose.UserFilter) unservedUsageChange = false;

            QueueUi(() =>
            {
                if (IsCurrentSnapshotRequest(requestGeneration, cancellationToken))
                {
                    if (purpose == DashboardSnapshotApplyPurpose.UserFilter)
                    {
                        SetFilterRefreshStatus(refreshing: false, $"筛选刷新失败: {error.Message}");
                    }
                    else
                    {
                        CollectorStatusText = $"采集失败: {error.Message}";
                    }
                }
            });
        }
        finally
        {
            bool hasPendingQuery;
            lock (_queryPumpLock)
            {
                _activeSnapshotQuery = null;
                if (unservedUsageChange && Volatile.Read(ref _disposed) == 0) _dataRefreshPending = true;
                hasPendingQuery = _dashboardVisible && (_pendingFilterQuery is not null || _dataRefreshPending);
            }
            query.Dispose();
            EndBusy();
            if (hasPendingQuery) QueueUi(() => _ = StartQueryPumpAsync());
        }
    }

    private void ScheduleFilterQuery(TimeSpan delay = default)
    {
        SnapshotQueryRequest? activeSnapshotQuery;
        lock (_queryPumpLock)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            Interlocked.Increment(ref _snapshotRequestGeneration);
            _pendingFilterQuery = new PendingFilterQuery(delay, _timeProvider.GetTimestamp());
            activeSnapshotQuery = _activeSnapshotQuery;
        }

        SetFilterRefreshStatus(refreshing: true);
        activeSnapshotQuery?.Cancel();
        _ = StartQueryPumpAsync();
    }

    private void FlushPendingFilterQuery()
    {
        lock (_queryPumpLock)
        {
            if (_pendingFilterQuery is not { } query || query.Delay == TimeSpan.Zero) return;
            _pendingFilterQuery = query with { Delay = TimeSpan.Zero };
        }

        _ = StartQueryPumpAsync();
    }

    internal void SetDashboardVisible(bool visible)
    {
        SnapshotQueryRequest? active;
        lock (_queryPumpLock)
        {
            if (_dashboardVisible == visible || Volatile.Read(ref _disposed) != 0) return;
            _dashboardVisible = visible;
            active = _activeSnapshotQuery;
            _pendingStatus = null;
            _dataRefreshQueuedAt = null;
            _dataRefreshPending = visible && _initialized && !_initialLoadPending;
            if (!visible)
            {
                _queryTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                if (IsFilterRefreshing)
                    _pendingFilterQuery = new PendingFilterQuery(TimeSpan.Zero, _timeProvider.GetTimestamp());
            }
        }

        if (visible) _ = StartQueryPumpAsync();
        else active?.Cancel();
    }

    // Run on the UI thread so a background refresh captures the latest selections.
    private Task StartQueryPumpAsync()
    {
        SnapshotQueryRequest query;
        bool unservedUsageChange;
        lock (_queryPumpLock)
        {
            if (!_initialized || !_dashboardVisible || _activeSnapshotQuery is not null
                || Volatile.Read(ref _disposed) != 0) return Task.CompletedTask;

            if (_pendingFilterQuery is null && !_dataRefreshPending && !_initialLoadPending)
                return Task.CompletedTask;

            var delay = _pendingFilterQuery is { } filterQuery
                ? filterQuery.Delay - _timeProvider.GetElapsedTime(filterQuery.ScheduledAt)
                : _dataRefreshQueuedAt is { } queuedAt
                    ? DataRefreshDelay - _timeProvider.GetElapsedTime(queuedAt)
                    : TimeSpan.Zero;
            if (delay > TimeSpan.Zero)
            {
                _queryTimer ??= _timeProvider.CreateTimer(
                    state => QueueUi(() => _ = StartQueryPumpAsync()),
                    state: null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                _queryTimer.Change(delay, Timeout.InfiniteTimeSpan);
                return Task.CompletedTask;
            }

            _queryTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            var purpose = _pendingFilterQuery is not null
                ? DashboardSnapshotApplyPurpose.UserFilter
                : _initialLoadPending ? DashboardSnapshotApplyPurpose.InitialLoad : DashboardSnapshotApplyPurpose.DataRefresh;
            query = new SnapshotQueryRequest(purpose, _snapshotRequestGeneration);
            // This query reads the data already announced. Later signals can schedule another query.
            unservedUsageChange = _dataRefreshPending;
            _pendingFilterQuery = null;
            _initialLoadPending = false;
            _dataRefreshPending = false;
            _dataRefreshQueuedAt = null;
            _activeSnapshotQuery = query;
        }

        return RunSnapshotQueryAsync(query, unservedUsageChange);
    }

    private DashboardQueryRequest CreateRequest()
    {
        var end = _customRange?.EndUtc ?? _timeProvider.GetUtcNow();
        var start = _customRange?.StartUtc ?? end.AddHours(-RangeHours);
        return new(start, end, _selectedModels, _selectedSubjects, SelectedMainThreadId);
    }

    private void ApplySnapshot(
        DashboardSnapshot snapshot,
        DashboardSnapshotApplyPurpose purpose)
    {
        ApplyStatus(snapshot.Collector, synchronizeDiagnostics: false);
        DashboardCollectionReconciler.Synchronize(
            MainThreadOptions,
            snapshot.RecentMainThreads
                .OrderByDescending(value => value.LastActivityUtc)
                .ThenByDescending(value => value.ConversationId, StringComparer.Ordinal)
                .Take(20)
                .Select(value => new MainThreadFilterOption(value))
                .ToArray(),
            static value => value.ConversationId,
            static (current, incoming) => current.UpdateFrom(incoming));
        var summary = snapshot.Result.Summary;
        var totalCost = summary.Cost.Total;
        UnpricedUsageText = summary.UnpricedTokens > 0
            ? $"当前筛选中有 {summary.UnpricedTokens:N0} 个 token 未定价, 已计入用量, 未计入费用."
            : string.Empty;
        var input = new DashboardPresentationInput(
            (MetricCard[])[
                new("基准费用", FormatCost(summary.Cost.BaselineTotal)),
                new("实际费用", FormatCost(summary.Cost.Total)),
                new("加速费用倍率", FormatMultiplier(summary.Cost.FastModeCostMultiplier)),
            ],
            DashboardCostComposition.From(summary.Cost),
            snapshot.Result.ByModel
                .OrderBy(row => ModelDisplayOrder(row.Model))
                .ThenBy(row => row.Model, StringComparer.Ordinal)
                .Select(row =>
                {
                    var presentation = DashboardCostMultiplierPresentation.From(
                        row.Summary.Cost.Total,
                        totalCost,
                        row.Summary.Cost.FastModeCostMultiplier,
                        row.Summary.UnpricedTokens < row.Summary.CanonicalTotalTokens);
                    return new ModelUsageRow(
                        row.Model, row.Summary.UnpricedTokens, FormatTokens(row.Summary.CanonicalTotalTokens), FormatTokens(row.Summary.UncachedInputTokens),
                        FormatTokens(row.Summary.CachedInputTokens), FormatTokens(row.Summary.OutputTokens),
                        FormatTokens(row.Summary.ReasoningOutputTokens), presentation.FastModeCostMultiplier, presentation.Share);
                })
                .ToArray(),
            DashboardSubjectOrdering.SortByDescendingCost(snapshot.Result.ByRole)
                .Select(row =>
                {
                    var presentation = DashboardCostMultiplierPresentation.From(
                        row.Summary.Cost.Total,
                        totalCost,
                        row.Summary.Cost.FastModeCostMultiplier,
                        row.Summary.UnpricedTokens < row.Summary.CanonicalTotalTokens);
                    return new SubjectUsageRow(
                        SubjectTypeLabel(UsageAccounting.ThreadTypeText(row.ThreadType)), row.AgentRole,
                        row.ThreadCount.ToString("N0", CultureInfo.CurrentCulture), FormatTokens(row.Summary.CanonicalTotalTokens),
                        FormatTokens(row.Summary.UncachedInputTokens), FormatTokens(row.Summary.CachedInputTokens),
                        FormatTokens(row.Summary.OutputTokens), FormatTokens(row.Summary.ReasoningOutputTokens),
                        presentation.FastModeCostMultiplier, presentation.Share);
                })
                .ToArray(),
            CreateStatusDiagnostics(snapshot.Collector),
            snapshot.Result.Facets.Models
                .OrderBy(value => ModelDisplayOrder(value.Model))
                .ThenBy(value => value.Model, StringComparer.Ordinal)
                .Select(value => new ModelFilterOption(
                    value.Model,
                    _selectedModels is not { } models || models.Contains(value.Model, StringComparer.Ordinal)))
                .ToArray(),
            snapshot.Result.Facets.Subjects
                .OrderBy(value => DashboardSubjectOrdering.SemanticOrder(
                    UsageAccounting.ThreadTypeText(value.Subject.ThreadType),
                    value.Subject.AgentRole))
                .ThenBy(value => value.Subject.AgentRole, StringComparer.Ordinal)
                .Select(value => new SubjectFilterOption(
                    value.Subject,
                    _selectedSubjects is not { } subjects || subjects.Contains(value.Subject)))
                .ToArray());
        var application = _snapshotApplicationLifecycle.Begin(
            purpose,
            _presentation.WouldApplyHaveStructuralChanges(input));
        SnapshotApplying?.Invoke(this, application);
        if (application.HasStructuralChanges) UnsubscribeOptions();
        var result = _presentation.Apply(input);
        if (application.HasStructuralChanges) SubscribeOptions();
        SnapshotApplied?.Invoke(this, DashboardSnapshotApplicationLifecycle.Complete(application, result));
    }

    private void SubscribeOptions()
    {
        foreach (var option in ModelOptions) option.PropertyChanged += OnFilterOptionChanged;
        foreach (var option in AgentOptions) option.PropertyChanged += OnFilterOptionChanged;
    }

    private void UnsubscribeOptions()
    {
        foreach (var option in ModelOptions) option.PropertyChanged -= OnFilterOptionChanged;
        foreach (var option in AgentOptions) option.PropertyChanged -= OnFilterOptionChanged;
    }

    private void OnFilterOptionChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_selectingAll || args.PropertyName != nameof(ModelFilterOption.IsSelected)) return;
        // The visible facets can shrink when the time range or main thread changes.
        // Only an explicit selection change may replace the user's filter.
        if (sender is ModelFilterOption)
        {
            _selectedModels = ModelOptions.All(option => option.IsSelected)
                ? null
                : ModelOptions.Where(option => option.IsSelected).Select(option => option.Model).ToImmutableArray();
        }
        else if (sender is SubjectFilterOption)
        {
            _selectedSubjects = AgentOptions.All(option => option.IsSelected)
                ? null
                : AgentOptions.Where(option => option.IsSelected).Select(option => option.Subject).ToImmutableArray();
        }
        ScheduleFilterQuery(OptionDebounce);
    }

    private async Task LoadStartupStateAsync(CancellationToken cancellationToken)
    {
        var state = await _startupTask.GetLatestStateAsync(cancellationToken).ConfigureAwait(false);
        if (state is not null) QueueUi(() => ApplyStartupState(state));
    }

    private async Task SetStartupEnabledAsync(bool enabled)
    {
        try
        {
            var state = await _startupTask.SetLatestStateAsync(enabled).ConfigureAwait(false);
            if (state is not null) QueueUi(() => ApplyStartupState(state));
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void ApplyStartupState(PlatformFeatureResult state)
    {
        _suppressStartupUpdate = true;
        IsStartupAvailable = state.IsAvailable;
        IsStartupEnabled = state.IsEnabled;
        SetPlatformStatus(DashboardPlatformStatusText.ForStartup(
            state,
            _packageUpdate.IsAvailable));
        _suppressStartupUpdate = false;
    }

    private void OnStatusChanged(object? sender, DashboardApplicationStatus status)
    {
        if (status.Collector is not { } collector) return;
        lock (_queryPumpLock)
        {
            if (!_dashboardVisible || Volatile.Read(ref _disposed) != 0) return;
            var queued = _pendingStatus is not null;
            _pendingStatus = collector;
            if (queued) return;
        }

        QueueUi(() =>
        {
            CollectorStatus latest;
            lock (_queryPumpLock)
            {
                if (!_dashboardVisible || _pendingStatus is null || Volatile.Read(ref _disposed) != 0) return;
                latest = _pendingStatus;
                _pendingStatus = null;
            }
            if (latest == _displayedStatus) return;
            // A rolling window can lose events even when the ledger did not change.
            var inventoryAdvanced = _customRange is null
                && _displayedStatus is { } previous
                && latest.LastSuccessfulInventoryUtc is { } completed
                && (previous.LastSuccessfulInventoryUtc is not { } last || completed > last);
            ApplyStatus(latest);
            if (inventoryAdvanced) ScheduleDataRefresh();
        });
    }

    private void OnUsageChanged(object? sender, EventArgs args) => ScheduleDataRefresh();

    private void ScheduleDataRefresh()
    {
        bool startPump;
        lock (_queryPumpLock)
        {
            if (!_initialized || !_dashboardVisible || _dataRefreshPending || Volatile.Read(ref _disposed) != 0) return;
            _dataRefreshPending = true;
            _dataRefreshQueuedAt = _timeProvider.GetTimestamp();
            startPump = _activeSnapshotQuery is null && _pendingFilterQuery is null;
        }

        if (startPump) QueueUi(() => _ = StartQueryPumpAsync());
    }

    private void ApplyStatus(CollectorStatus status, bool synchronizeDiagnostics = true)
    {
        _displayedStatus = status;
        _collectorConflicts = status.Conflicts;
        var healthStatus = status.Phase switch
        {
            CollectorPhase.Watching => "正常",
            CollectorPhase.Partial => "部分解析",
            CollectorPhase.Syncing => "同步中",
            CollectorPhase.Retrying => "后台处理中",
            CollectorPhase.Degraded => "需要关注",
            CollectorPhase.Stopped => "已停止",
            _ => "初始化",
        };
        HealthStatusText = _collectorConflicts > 0
            ? $"{healthStatus} · 冲突 {_collectorConflicts.ToString("N0", CultureInfo.CurrentCulture)}"
            : healthStatus;
        LastReconciliationText = status.LastSuccessfulInventoryUtc is { } reconciled
            ? reconciled.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture)
            : "—";
        SourceFilesText = status.FilesKnown.ToString("N0", CultureInfo.CurrentCulture);
        RetryQueueText = status.PendingFiles.ToString("N0", CultureInfo.CurrentCulture);
        WatcherStatusText = status.Phase switch
        {
            CollectorPhase.Watching => "运行中",
            CollectorPhase.Partial => "运行中 · 部分解析",
            CollectorPhase.Syncing => "同步中",
            CollectorPhase.Retrying => "正在处理最新变更",
            CollectorPhase.Degraded => "需要检查",
            CollectorPhase.Stopped => "已停止",
            _ => "启动中",
        };
        var coverage = CoveragePresentation.From(status.ObservationCoverage, status.ObservationGap);
        CoverageText = coverage.Text;
        CollectorStatusText = status.Message;
        var headerPresentation = DashboardHeaderStatusPresentation.From(status.Phase);
        var headerText = _collectorConflicts > 0
            ? $"{headerPresentation.Text} · 冲突 {_collectorConflicts.ToString("N0", CultureInfo.CurrentCulture)}"
            : headerPresentation.Text;
        SetProperty(ref _headerStatusText, headerText, nameof(HeaderStatusText));
        SetProperty(ref _headerStatusGlyph, headerPresentation.Glyph, nameof(HeaderStatusGlyph));
        if (_headerStatusTone != headerPresentation.Tone)
        {
            _headerStatusTone = headerPresentation.Tone;
            _headerStatusBrush = null;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HeaderStatusBrush)));
        }
        if (synchronizeDiagnostics) _presentation.UpdateDiagnosticsSubset(CreateStatusDiagnostics(status));
    }

    private void SetFilterRefreshStatus(bool refreshing, string? error = null)
    {
        if (_isFilterRefreshing == refreshing && _filterRefreshError == error) return;
        _isFilterRefreshing = refreshing;
        _filterRefreshError = error;
        _headerStatusBrush = null;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsFilterRefreshing)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowHeaderStatusGlyph)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HeaderStatusText)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HeaderStatusGlyph)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HeaderStatusBrush)));
    }

    private DiagnosticRow[] CreateStatusDiagnostics(CollectorStatus collector) =>
    [
        new("健康状态", HealthStatusText, _collectorConflicts > 0
            ? $"Watcher: {WatcherStatusText} · 检测到 {_collectorConflicts.ToString("N0", CultureInfo.CurrentCulture)} 个 source conflict"
            : $"Watcher: {WatcherStatusText}"),
        new("Watcher", WatcherStatusText, _collectorConflicts > 0
            ? $"{CollectorStatusText} · 需处理 {_collectorConflicts.ToString("N0", CultureInfo.CurrentCulture)} 个 source conflict"
            : CollectorStatusText),
        new("上次对账", LastReconciliationText, "最近完成的全量对账"),
        new("源文件", SourceFilesText, "已发现的 rollout JSONL"),
        new("待处理文件", RetryQueueText, "等待处理的源文件"),
        new("观察覆盖", CoverageText, "本次运行的数据观察范围"),
        CreatePlatformStatusDiagnostic(),
        new("Collector phase", collector.Phase.ToString(), collector.Message),
        new("Pending files", RetryQueueText, $"已知 {SourceFilesText} 个源文件"),
        new("Cooperative yields", collector.Diagnostics.CooperativeYieldCount.ToString("N0", CultureInfo.CurrentCulture), "分片主动让出执行权"),
        new("Malformed lines", collector.Diagnostics.MalformedLines.ToString("N0", CultureInfo.CurrentCulture), "不可信 JSONL 已跳过"),
        new("扫描文件", collector.Diagnostics.FilesScanned.ToString("N0", CultureInfo.CurrentCulture), "扫描阶段累计处理的源文件"),
        new("重复累计快照", collector.Diagnostics.DuplicateSnapshotsSkipped.ToString("N0", CultureInfo.CurrentCulture), "已跳过的相邻累计快照"),
        new("无拆分快照", collector.Diagnostics.ZeroBreakdownSnapshotsSkipped.ToString("N0", CultureInfo.CurrentCulture), "已跳过的无拆分累计快照"),
        new("关系无效", collector.Diagnostics.InvalidTokenRelationshipsSkipped.ToString("N0", CultureInfo.CurrentCulture), "已跳过的无效 token 关系"),
        new("部分解析源 / 安全跳过",
            $"{collector.Diagnostics.PartialSources:N0} / {collector.Diagnostics.SafeOpaqueOversizedRecordsSkipped:N0}",
            "部分解析源 / 超大安全 opaque record"),
    ];

    private DiagnosticRow CreatePlatformStatusDiagnostic() => new(
        "操作状态",
        PlatformStatusText,
        "更新检查和安装结果");

    private void SetPlatformStatus(string value)
    {
        PlatformStatusText = value;
        _presentation.UpdateDiagnosticsSubset(new[] { CreatePlatformStatusDiagnostic() });
    }

    private void ApplyUpdateCheck(ReleaseUpdateCheckResult result, long generation)
    {
        if (generation != Volatile.Read(ref _updateStateGeneration)) return;
        _availableUpdate = result.IsUpdateAvailable ? result.Package : null;
        _downloadedUpdateInstallerPath = null;
        _downloadedUpdateTicket = null;
        ResetUpdateDownloadPresentation();

        QueuePropertyChanged(nameof(CanDownloadUpdate));
        QueuePropertyChanged(nameof(CanRunDownloadedUpdate));
        QueuePropertyChanged(nameof(DownloadUpdateLabel));
        QueuePropertyChanged(nameof(RunUpdateLabel));
        SetPlatformStatus(result.Message);
    }

    private void ApplyUpdateDownload(
        ReleaseUpdateDownloadResult result,
        ReleaseUpdateDownloadTicket ticket)
    {
        if (!_updateDownloadCoordinator.IsCurrent(ticket)
            || _activeUpdateDownloadTicket != ticket)
        {
            return;
        }

        _activeUpdateDownloadTicket = null;
        IsDownloading = false;

        if (result.Status == ReleaseUpdateDownloadStatus.Completed
            && !string.IsNullOrWhiteSpace(result.InstallerPath))
        {
            _downloadedUpdateInstallerPath = result.InstallerPath;
            _downloadedUpdateTicket = ticket;
            QueuePropertyChanged(nameof(CanDownloadUpdate));
            QueuePropertyChanged(nameof(CanRunDownloadedUpdate));
        }

        SetPlatformStatus(result.Message);
    }

    private void StartUpdateDownload(ReleaseUpdateDownloadTicket ticket)
    {
        if (!_updateDownloadCoordinator.IsCurrent(ticket)) return;

        _activeUpdateDownloadTicket = ticket;
        IsDownloading = true;
        UpdateDownloadProgressPercent = 0;
        IsUpdateDownloadIndeterminate = true;
        UpdateDownloadProgressText = "下载中";
    }

    private void ApplyUpdateDownloadProgress(
        ReleaseUpdateDownloadProgress progress,
        ReleaseUpdateDownloadTicket ticket)
    {
        if (_activeUpdateDownloadTicket != ticket
            || !_updateDownloadCoordinator.IsCurrent(ticket))
        {
            return;
        }

        if (progress.TotalBytes is not > 0)
        {
            IsUpdateDownloadIndeterminate = true;
            UpdateDownloadProgressText = "下载中";
            return;
        }

        var received = Math.Clamp(progress.BytesReceived, 0, progress.TotalBytes.Value);
        var percent = received * 100d / progress.TotalBytes.Value;
        UpdateDownloadProgressPercent = percent;
        IsUpdateDownloadIndeterminate = false;
        UpdateDownloadProgressText = $"下载中 {percent:F0}%";
    }

    private void ResetUpdateDownloadPresentation()
    {
        _activeUpdateDownloadTicket = null;
        IsDownloading = false;
        UpdateDownloadProgressPercent = 0;
        IsUpdateDownloadIndeterminate = true;
        UpdateDownloadProgressText = "下载中";
    }


    private static Brush HeaderStatusBrushFor(DashboardHeaderStatusTone tone) => new SolidColorBrush(tone switch
    {
        DashboardHeaderStatusTone.Accent => Color.FromArgb(0xFF, 0x5B, 0x91, 0xE8),
        DashboardHeaderStatusTone.Success => Color.FromArgb(0xFF, 0x63, 0xC5, 0xA6),
        DashboardHeaderStatusTone.Warning => Color.FromArgb(0xFF, 0xE2, 0xA4, 0x4F),
        DashboardHeaderStatusTone.Danger => Color.FromArgb(0xFF, 0xCF, 0x69, 0x7C),
        _ => Color.FromArgb(0xFF, 0x82, 0x90, 0xA3),
    });

    private readonly record struct PendingFilterQuery(TimeSpan Delay, long ScheduledAt);

    private sealed class SnapshotQueryRequest(
        DashboardSnapshotApplyPurpose purpose,
        long generation) : IDisposable
    {
        public DashboardSnapshotApplyPurpose Purpose { get; } = purpose;
        public long Generation { get; } = generation;
        public CancellationTokenSource Cancellation { get; } = new();
        private int _disposed;

        public void Cancel()
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            try
            {
                Cancellation.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            Cancellation.Dispose();
        }
    }

    private void BeginBusy()
    {
        Interlocked.Increment(ref _busyCount);
        QueuePropertyChanged(nameof(IsBusy));
    }

    private bool ClearCustomRange()
    {
        if (_customRange is null) return false;
        _customRange = null;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RangeLabel)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CustomStartDateSgt)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CustomEndDateSgt)));
        return true;
    }

    private bool ClearMainThreadFilterCore()
    {
        SetProperty(ref _mainThreadInputText, string.Empty, nameof(MainThreadInputText));
        SetMainThreadInputError(false);
        return ClearMainThreadSelection();
    }

    private bool SetMainThreadInputError(bool value)
    {
        if (!SetProperty(ref _hasMainThreadInputError, value, nameof(HasMainThreadInputError))) return false;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MainThreadInputValidationMessage)));
        return true;
    }

    private bool ClearMainThreadSelection()
    {
        var selectedOptionChanged = SetProperty(
            ref _selectedMainThreadOption,
            null,
            nameof(SelectedMainThreadOption));
        var selectedIdChanged = SetProperty(ref _selectedMainThreadId, null, nameof(SelectedMainThreadId));
        return selectedOptionChanged || selectedIdChanged;
    }

    private void ApplyRangeTransition(DashboardTimeRangeTransition transition)
    {
        var positionChanged = !NearlyEquals(_rangeScalePosition, transition.Selection.Position);

        _rangeHours = transition.Selection.Hours;
        _rangeScalePosition = transition.Selection.Position;

        if (transition.HoursChanged)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RangeHours)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RangeLabel)));
        }

        if (positionChanged)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RangeScalePosition)));
        }
    }

    private static bool NearlyEquals(double left, double right) => Math.Abs(left - right) < 0.0000001;

    private void EndBusy()
    {
        Interlocked.Decrement(ref _busyCount);
        QueuePropertyChanged(nameof(IsBusy));
    }

    private bool QueueUi(Action action) => Volatile.Read(ref _disposed) == 0 && _dispatcher.TryEnqueue(action);

    private bool IsCurrentSnapshotRequest(long requestGeneration, CancellationToken cancellationToken) =>
        !cancellationToken.IsCancellationRequested
        && Volatile.Read(ref _disposed) == 0
        && requestGeneration == Volatile.Read(ref _snapshotRequestGeneration);

    private void QueuePropertyChanged(string propertyName) => QueueUi(() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName)));

    private bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        if (propertyName == nameof(RangeHours)) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RangeLabel)));
        return true;
    }

    private static string FormatCost(decimal value) => $"${value:N1}";
    private static string FormatMultiplier(decimal? value) => value is { } multiplier ? $"×{multiplier:N2}" : "—";
    private static int ModelDisplayOrder(string model) => model switch
    {
        "gpt-6.3-astra" => 0,
        "gpt-6.2-astra" => 1,
        "gpt-6.2-sol" => 2,
        "gpt-6-astra" => 3,
        "gpt-6.1-sol" => 4,
        "gpt-6.1-terra" => 5,
        "gpt-6-sol" => 6,
        "gpt-6-luna" => 7,
        "gpt-5.6-sol" => 8,
        "gpt-5.6-terra" => 9,
        "gpt-5.6-luna" => 10,
        UsageAccounting.OtherModelCategory => 12,
        UsageAccounting.UnknownAttributionCategory => 13,
        _ => 11,
    };

    private static string SubjectTypeLabel(string threadType) => threadType switch
    {
        "main" => "主线程",
        "subagent" => "子代理",
        _ => threadType,
    };

    private static string FormatTokens(long value) => value switch
    {
        >= 1_000_000_000 => $"{value / 1_000_000_000d:F1}B",
        >= 1_000_000 => $"{value / 1_000_000d:F1}M",
        >= 1_000 => $"{value / 1_000d:F1}K",
        _ => value.ToString("N0", CultureInfo.CurrentCulture),
    };

}
