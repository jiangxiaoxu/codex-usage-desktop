using System.Collections.Immutable;
using CodexUsage.App.Services;
using CodexUsage.App.ViewModels;
using CodexUsage.Application;
using CodexUsage.Domain;
using CodexUsage.Infrastructure.Collection;
using Xunit;

namespace CodexUsage.App.Tests;

public sealed class DashboardViewModelTests
{
    private const string DirectMainThreadId = "019fe0d7-dd64-7412-8fa0-ea96334569dd";
    private const string FirstCollidingMainThreadId = "019fe0d7-dd65-7412-8fa0-ea96334569dd";
    private const string SecondCollidingMainThreadId = "019fe0d7-dd66-7412-8fa0-ea96334569dd";

    [Fact]
    public async Task SnapshotPresentsSeparateFastAndLongContextCostMultiplierMetrics()
    {
        var cost = new CostBreakdown(5m, 2m, 7.875m, 3.375m, 18.25m, 4.4m, 2.9m, FastModePremium: 10.95m, Priced: true);
        var service = new FakeUsageDashboardService(Snapshot("priced", [], cost));
        using var viewModel = CreateViewModel(service);

        await viewModel.InitializeAsync();

        Assert.Collection(
            viewModel.Metrics,
            metric => Assert.Equal(("基准费用", "$4.4"), (metric.Label, metric.Value)),
            metric => Assert.Equal(("实际费用", "$18.3"), (metric.Label, metric.Value)),
            metric => Assert.Equal(("长上下文费用倍率", "×1.66"), (metric.Label, metric.Value)),
            metric => Assert.Equal(("加速费用倍率", "×2.50"), (metric.Label, metric.Value)));
    }

    [Fact]
    public async Task SnapshotSuppressesMultiplierWhenThereIsNoPricedBaseline()
    {
        var service = new FakeUsageDashboardService(Snapshot("unpriced", [], CostBreakdown.UnpricedZero));
        using var viewModel = CreateViewModel(service);

        await viewModel.InitializeAsync();

        Assert.Equal("$0.0", viewModel.Metrics.Single(metric => metric.Label == "基准费用").Value);
        Assert.Equal("$0.0", viewModel.Metrics.Single(metric => metric.Label == "实际费用").Value);
        Assert.Equal("—", viewModel.Metrics.Single(metric => metric.Label == "长上下文费用倍率").Value);
        Assert.Equal("—", viewModel.Metrics.Single(metric => metric.Label == "加速费用倍率").Value);
    }

    [Fact]
    public async Task SnapshotPresentsWeightedFastAndLongContextMultipliersForModelAndRoleRows()
    {
        var modelCost = new CostBreakdown(2m, 2m, 2m, 0m, 6m, 4m, 0.4m, FastModePremium: 1.6m, Priced: true);
        var unpricedCost = CostBreakdown.UnpricedZero;
        var roleCost = new CostBreakdown(1m, 1m, 2m, 0m, 4m, 2m, 0.4m, FastModePremium: 1.6m, Priced: true);
        var service = new FakeUsageDashboardService(Snapshot(
            "rows",
            [],
            new CostBreakdown(3m, 3m, 4m, 0m, 10m, 6m, 0.8m, FastModePremium: 3.2m, Priced: true),
            [
                new GroupRow(["gpt-5.6-sol"], Summary(modelCost)),
                new GroupRow(["unknown"], Summary(unpricedCost, unpricedTokens: 2)),
            ],
            [
                new RoleUsageRow(ThreadType.Main, "root", 1, Summary(roleCost, unpricedTokens: 1)),
                new RoleUsageRow(ThreadType.Unknown, "unknown", 1, Summary(unpricedCost, unpricedTokens: 2)),
            ]));
        using var viewModel = CreateViewModel(service);

        await viewModel.InitializeAsync();

        Assert.Collection(
            viewModel.Models,
            row =>
            {
                Assert.Equal("×1.10", row.LongContextCostMultiplier);
                Assert.Equal("×1.36", row.FastModeCostMultiplier);
                Assert.Equal("60.0%", row.Share);
            },
            row =>
            {
                Assert.Equal("—", row.LongContextCostMultiplier);
                Assert.Equal("—", row.FastModeCostMultiplier);
                Assert.Equal("—", row.Share);
            });
        Assert.Collection(
            viewModel.Subjects,
            row =>
            {
                Assert.Equal("×1.20", row.LongContextCostMultiplier);
                Assert.Equal("×1.67", row.FastModeCostMultiplier);
                Assert.Equal("40.0%", row.Share);
            },
            row =>
            {
                Assert.Equal("—", row.LongContextCostMultiplier);
                Assert.Equal("—", row.FastModeCostMultiplier);
                Assert.Equal("—", row.Share);
            });
    }

    [Fact]
    public async Task SnapshotOrdersGpt6ModelsBeforeOlderPricedModels()
    {
        var modelCost = new CostBreakdown(1m, 1m, 1m, 0m, 3m, 3m, 0m, FastModePremium: 0, Priced: true);
        var service = new FakeUsageDashboardService(Snapshot(
            "model-order",
            [],
            modelCost,
            [
                new GroupRow(["gpt-5.6-luna"], Summary(modelCost)),
                new GroupRow(["Others"], Summary(CostBreakdown.UnpricedZero, unpricedTokens: 2)),
                new GroupRow(["gpt-5.6-sol"], Summary(modelCost)),
                new GroupRow(["gpt-6-luna"], Summary(modelCost)),
                new GroupRow(["gpt-6-astra"], Summary(modelCost)),
                new GroupRow(["gpt-5.6-terra"], Summary(modelCost)),
                new GroupRow(["gpt-6-sol"], Summary(modelCost)),
                new GroupRow(["gpt-6.1-sol"], Summary(modelCost)),
                new GroupRow(["gpt-6.2-sol"], Summary(modelCost)),
                new GroupRow(["gpt-6.1-terra"], Summary(modelCost)),
                new GroupRow(["gpt-6.2-astra"], Summary(modelCost)),
            ]));
        using var viewModel = CreateViewModel(service);

        await viewModel.InitializeAsync();

        Assert.Collection(
            viewModel.Models,
            row => Assert.Equal("gpt-6.2-astra", row.Model),
            row => Assert.Equal("gpt-6.2-sol", row.Model),
            row => Assert.Equal("gpt-6-astra", row.Model),
            row => Assert.Equal("gpt-6.1-sol", row.Model),
            row => Assert.Equal("gpt-6.1-terra", row.Model),
            row => Assert.Equal("gpt-6-sol", row.Model),
            row => Assert.Equal("gpt-6-luna", row.Model),
            row => Assert.Equal("gpt-5.6-sol", row.Model),
            row => Assert.Equal("gpt-5.6-terra", row.Model),
            row => Assert.Equal("gpt-5.6-luna", row.Model),
            row => Assert.Equal("Others", row.Model));
    }

    [Fact]
    public async Task SnapshotPresentsGuardianReviewAsItsOwnThreadType()
    {
        var service = new FakeUsageDashboardService(Snapshot(
            "guardian",
            [],
            CostBreakdown.UnpricedZero,
            byRole:
            [
                new RoleUsageRow(
                    ThreadType.GuardianReview,
                    "guardian",
                    1,
                    Summary(CostBreakdown.UnpricedZero, unpricedTokens: 2)),
            ]));
        using var viewModel = CreateViewModel(service);

        await viewModel.InitializeAsync();

        var row = Assert.Single(viewModel.Subjects);
        Assert.Equal("guardian_review", row.ThreadType);
        Assert.Equal("guardian", row.Role);
    }

    [Fact]
    public async Task SnapshotSurfacesCollectorConflictsInHealthAndHeaderDiagnostics()
    {
        var service = new FakeUsageDashboardService(Snapshot(
            "Watcher changes are current",
            [],
            phase: CollectorPhase.Degraded,
            conflicts: 3));
        using var viewModel = CreateViewModel(service);

        await viewModel.InitializeAsync();

        Assert.Contains("冲突 3", viewModel.HealthStatusText);
        Assert.Contains("冲突 3", viewModel.HeaderStatusText);
        Assert.Contains(viewModel.Diagnostics, row =>
            row.Label == "健康状态"
            && row.Value.Contains("冲突 3", StringComparison.Ordinal)
            && row.Detail.Contains("source conflict", StringComparison.Ordinal));
        Assert.Contains(viewModel.Diagnostics, row =>
            row.Label == "Watcher"
            && row.Detail.Contains("3 个 source conflict", StringComparison.Ordinal));
    }

    [Fact]
    public async Task MainThreadFilterKeepsSelectionWhenAnOptionDisappearsAndReselectsRemainingOptionAfterClear()
    {
        var firstThread = MainThread(FirstCollidingMainThreadId, 100);
        var secondThread = MainThread(SecondCollidingMainThreadId, 99);
        var service = new FakeUsageDashboardService(Snapshot("initial", [firstThread, secondThread]));
        service.EnqueueQuerySnapshot(Snapshot("entered", [firstThread, secondThread]));
        var replacementThreads = Enumerable.Range(0, 21)
            .Select(index => MainThread($"019fe0d7-{index:D4}-7412-8fa0-ea9633456{index:D3}", index))
            .ToArray();
        service.EnqueueQuerySnapshot(Snapshot("selected", replacementThreads));
        service.EnqueueQuerySnapshot(Snapshot("selected-replacement", replacementThreads));
        service.EnqueueQuerySnapshot(Snapshot("cleared", replacementThreads));
        service.EnqueueQuerySnapshot(Snapshot("reselected", replacementThreads));
        using var viewModel = CreateViewModel(service);

        await viewModel.InitializeAsync();
        await ApplySnapshotAsync(viewModel, "entered", () => viewModel.MainThreadInputText = DirectMainThreadId);

        Assert.Equal(DirectMainThreadId, viewModel.MainThreadInputText);
        Assert.Equal(DirectMainThreadId, viewModel.SelectedMainThreadId);

        var firstOption = viewModel.MainThreadOptions[0];
        var secondOption = viewModel.MainThreadOptions[1];
        Assert.Equal(firstOption.DisplayLabel, secondOption.DisplayLabel);
        await ApplySnapshotAsync(viewModel, "selected", () => viewModel.SelectMainThreadOption(secondOption));

        Assert.Equal(secondOption.DisplayLabel, viewModel.MainThreadInputText);
        Assert.Equal(SecondCollidingMainThreadId, viewModel.SelectedMainThreadId);
        Assert.Equal(20, viewModel.MainThreadOptions.Count);
        Assert.DoesNotContain(viewModel.MainThreadOptions, value => value.ConversationId == SecondCollidingMainThreadId);
        Assert.Same(secondOption, viewModel.SelectedMainThreadOption);
        Assert.Equal(SecondCollidingMainThreadId, viewModel.SelectedMainThreadId);

        viewModel.MainThreadInputText = "not-a-thread-id";

        Assert.Equal("not-a-thread-id", viewModel.MainThreadInputText);
        Assert.True(viewModel.HasMainThreadInputError);
        Assert.NotEmpty(viewModel.MainThreadInputValidationMessage);
        Assert.Same(secondOption, viewModel.SelectedMainThreadOption);
        Assert.Equal(SecondCollidingMainThreadId, viewModel.SelectedMainThreadId);
        Assert.Equal(2, service.QueryRequests.Count);

        viewModel.MainThreadInputText = secondOption.DisplayLabel;

        Assert.False(viewModel.HasMainThreadInputError);
        Assert.Equal(secondOption.DisplayLabel, viewModel.MainThreadInputText);
        Assert.Equal(2, service.QueryRequests.Count);

        viewModel.MainThreadInputText = "not-a-thread-id";
        viewModel.SelectMainThreadOption(secondOption);

        Assert.False(viewModel.HasMainThreadInputError);
        Assert.Equal(string.Empty, viewModel.MainThreadInputValidationMessage);
        Assert.Equal(secondOption.DisplayLabel, viewModel.MainThreadInputText);
        Assert.Equal(2, service.QueryRequests.Count);

        var replacementOption = viewModel.MainThreadOptions[0];
        await ApplySnapshotAsync(viewModel, "selected-replacement", () => viewModel.SelectMainThreadOption(replacementOption));

        await ApplySnapshotAsync(viewModel, "cleared", () => viewModel.MainThreadInputText = string.Empty);

        Assert.Null(viewModel.SelectedMainThreadId);
        Assert.Same(replacementOption, viewModel.MainThreadOptions[0]);
        await ApplySnapshotAsync(viewModel, "reselected", () => viewModel.SelectMainThreadOption(replacementOption));

        Assert.Equal(replacementOption.ConversationId, viewModel.SelectedMainThreadId);

        Assert.Collection(
            service.QueryRequests,
            value => Assert.Equal(DirectMainThreadId, value.MainThreadConversationId),
            value => Assert.Equal(SecondCollidingMainThreadId, value.MainThreadConversationId),
            value => Assert.Equal(replacementOption.ConversationId, value.MainThreadConversationId),
            value => Assert.Null(value.MainThreadConversationId),
            value => Assert.Equal(replacementOption.ConversationId, value.MainThreadConversationId));
    }

    [Fact]
    public async Task MainThreadInputCanonicalizesValidUuidAndRejectsInvalidTextWithoutChangingAppliedFilter()
    {
        var service = new FakeUsageDashboardService(Snapshot("initial", []));
        service.EnqueueQuerySnapshot(Snapshot("canonical", []));
        service.EnqueueQuerySnapshot(Snapshot("cleared", []));
        using var viewModel = CreateViewModel(service);

        await viewModel.InitializeAsync();
        viewModel.MainThreadInputText = "not-a-thread-id";

        Assert.True(viewModel.HasMainThreadInputError);
        Assert.NotEmpty(viewModel.MainThreadInputValidationMessage);
        Assert.Null(viewModel.SelectedMainThreadId);
        Assert.Null(viewModel.SelectedMainThreadOption);
        Assert.Empty(service.QueryRequests);

        viewModel.MainThreadInputText = "  \t  ";

        Assert.Equal(string.Empty, viewModel.MainThreadInputText);
        Assert.False(viewModel.HasMainThreadInputError);
        Assert.Empty(service.QueryRequests);

        await ApplySnapshotAsync(
            viewModel,
            "canonical",
            () => viewModel.MainThreadInputText = $"  {DirectMainThreadId.ToUpperInvariant()}  ");

        Assert.Equal(DirectMainThreadId, viewModel.MainThreadInputText);
        Assert.Equal(DirectMainThreadId, viewModel.SelectedMainThreadId);
        Assert.False(viewModel.HasMainThreadInputError);
        Assert.Equal(string.Empty, viewModel.MainThreadInputValidationMessage);

        viewModel.MainThreadInputText = "still-not-a-thread-id";

        Assert.True(viewModel.HasMainThreadInputError);
        Assert.Equal(DirectMainThreadId, viewModel.SelectedMainThreadId);
        Assert.Single(service.QueryRequests);

        await ApplySnapshotAsync(viewModel, "cleared", () => viewModel.MainThreadInputText = "  \t  ");

        Assert.Equal(string.Empty, viewModel.MainThreadInputText);
        Assert.Null(viewModel.SelectedMainThreadId);
        Assert.Null(viewModel.SelectedMainThreadOption);
        Assert.False(viewModel.HasMainThreadInputError);
        Assert.Equal(string.Empty, viewModel.MainThreadInputValidationMessage);
        Assert.Collection(
            service.QueryRequests,
            value => Assert.Equal(DirectMainThreadId, value.MainThreadConversationId),
            value => Assert.Null(value.MainThreadConversationId));
    }

    [Fact]
    public async Task UsageChangesCoalesceBehindLatestThreadSelection()
    {
        var firstQuery = new TaskCompletionSource<DashboardSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var latestQuery = new TaskCompletionSource<DashboardSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshQuery = new TaskCompletionSource<DashboardSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new FakeUsageDashboardService(Snapshot("initial", []));
        service.EnqueueQueryTask(firstQuery.Task);
        service.EnqueueQueryTask(latestQuery.Task);
        service.EnqueueQueryTask(refreshQuery.Task);
        using var viewModel = CreateViewModel(service);

        await viewModel.InitializeAsync();
        var applied = new List<(DashboardSnapshotApplyPurpose Purpose, string Status, bool FilterRefreshing)>();
        viewModel.SnapshotApplied += (_, args) => applied.Add(
            (args.Purpose, viewModel.CollectorStatusText, viewModel.IsFilterRefreshing));
        var refreshed = ObserveSnapshotApplication(viewModel, "refreshed-b");
        viewModel.MainThreadInputText = FirstCollidingMainThreadId;
        await service.FirstQueryStarted.Task.WaitAsync(TimeSpan.FromSeconds(1));

        service.RaiseUsageChanged();
        service.RaiseUsageChanged();
        Assert.False(service.QueryCancellationTokens[0].IsCancellationRequested);

        viewModel.MainThreadInputText = SecondCollidingMainThreadId;
        Assert.True(service.QueryCancellationTokens[0].IsCancellationRequested);
        firstQuery.SetResult(Snapshot("stale-first", []));
        await service.SecondQueryStarted.Task.WaitAsync(TimeSpan.FromSeconds(1));

        service.RaiseUsageChanged();
        service.RaiseUsageChanged();
        Assert.False(service.QueryCancellationTokens[1].IsCancellationRequested);
        latestQuery.SetResult(Snapshot("selected-b", []));
        await service.ThirdQueryStarted.Task.WaitAsync(TimeSpan.FromSeconds(1));
        Assert.False(viewModel.IsFilterRefreshing);
        Assert.Equal("selected-b", viewModel.CollectorStatusText);

        refreshQuery.SetResult(Snapshot("refreshed-b", []));
        await refreshed.WaitAsync(TimeSpan.FromSeconds(1));

        Assert.Collection(
            applied,
            value => Assert.Equal((DashboardSnapshotApplyPurpose.UserFilter, "selected-b", true), value),
            value => Assert.Equal((DashboardSnapshotApplyPurpose.DataRefresh, "refreshed-b", false), value));
        Assert.Equal(SecondCollidingMainThreadId, viewModel.SelectedMainThreadId);
        Assert.Collection(
            service.QueryRequests,
            value => Assert.Equal(FirstCollidingMainThreadId, value.MainThreadConversationId),
            value => Assert.Equal(SecondCollidingMainThreadId, value.MainThreadConversationId),
            value => Assert.Equal(SecondCollidingMainThreadId, value.MainThreadConversationId));
    }

    [Fact]
    public async Task SliderReleaseQueriesLatestDragPositionAndAbsorbsEarlierUsageChanges()
    {
        var service = new FakeUsageDashboardService(Snapshot("initial", []));
        service.EnqueueQuerySnapshot(Snapshot("released", []));
        using var viewModel = CreateViewModel(service, TimeSpan.FromMinutes(1));
        await viewModel.InitializeAsync();
        var snapshotApplied = ObserveSnapshotApplication(viewModel, "released");
        var finalPosition = DashboardTimeRangeScale.HoursToPosition(36);

        viewModel.SetSliderPosition(DashboardTimeRangeScale.HoursToPosition(24), isIntermediate: true);
        service.RaiseUsageChanged();
        viewModel.SetSliderPosition(finalPosition, isIntermediate: true);
        service.RaiseUsageChanged();

        Assert.Empty(service.QueryRequests);
        Assert.Equal(36, viewModel.RangeHours);
        Assert.True(viewModel.IsFilterRefreshing);

        viewModel.SetSliderPosition(finalPosition, isIntermediate: false);
        var query = await service.FirstQueryStarted.Task.WaitAsync(TimeSpan.FromSeconds(1));
        await snapshotApplied.WaitAsync(TimeSpan.FromSeconds(1));

        Assert.Equal(TimeSpan.FromHours(36), query.EndUtc - query.StartUtc);
        await Assert.ThrowsAsync<TimeoutException>(() =>
            service.SecondQueryStarted.Task.WaitAsync(TimeSpan.FromMilliseconds(150)));
    }

    [Fact]
    public async Task DiscreteSliderInputQueriesImmediately()
    {
        var service = new FakeUsageDashboardService(Snapshot("initial", []));
        service.EnqueueQuerySnapshot(Snapshot("committed", []));
        using var viewModel = CreateViewModel(service, TimeSpan.FromMinutes(1));
        await viewModel.InitializeAsync();
        var snapshotApplied = ObserveSnapshotApplication(viewModel, "committed");

        viewModel.SetSliderPosition(DashboardTimeRangeScale.HoursToPosition(24), isIntermediate: false);
        var query = await service.FirstQueryStarted.Task.WaitAsync(TimeSpan.FromSeconds(1));
        await snapshotApplied.WaitAsync(TimeSpan.FromSeconds(1));

        Assert.Equal(TimeSpan.FromHours(24), query.EndUtc - query.StartUtc);
    }

    [Fact]
    public async Task IdleUsageChangeRefreshesWithoutWaitingForSliderDebounce()
    {
        var service = new FakeUsageDashboardService(Snapshot("initial", []));
        service.EnqueueQuerySnapshot(Snapshot("refreshed", []));
        using var viewModel = CreateViewModel(service, TimeSpan.FromMinutes(1));
        await viewModel.InitializeAsync();
        var snapshotApplied = ObserveSnapshotApplication(viewModel, "refreshed");

        service.RaiseUsageChanged();
        await snapshotApplied.WaitAsync(TimeSpan.FromSeconds(1));

        Assert.Single(service.QueryRequests);
        Assert.False(viewModel.IsFilterRefreshing);
    }

    [Fact]
    public async Task UsageChangesWhileHiddenRefreshOnceWhenDashboardIsShown()
    {
        var service = new FakeUsageDashboardService(Snapshot("initial", []));
        service.EnqueueQuerySnapshot(Snapshot("shown", []));
        using var viewModel = CreateViewModel(service);
        await viewModel.InitializeAsync();
        var snapshotApplied = ObserveSnapshotApplication(viewModel, "shown");

        viewModel.SetDashboardVisible(false);
        service.RaiseUsageChanged();
        service.RaiseUsageChanged();
        await Assert.ThrowsAsync<TimeoutException>(() =>
            service.FirstQueryStarted.Task.WaitAsync(TimeSpan.FromMilliseconds(100)));

        viewModel.SetDashboardVisible(true);
        await snapshotApplied.WaitAsync(TimeSpan.FromSeconds(1));

        Assert.Single(service.QueryRequests);
    }

    [Fact]
    public async Task SnapshotAppliesUsageWithoutOverwritingLatestCollectorNotification()
    {
        var pendingQuery = new TaskCompletionSource<DashboardSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new FakeUsageDashboardService(Snapshot("initial", []));
        service.EnqueueQueryTask(pendingQuery.Task);
        using var viewModel = CreateViewModel(service);
        await viewModel.InitializeAsync();
        var snapshotApplied = ObserveSnapshotApplication(viewModel, "watching");
        var snapshot = Snapshot(
            "syncing",
            [],
            byModel: [new GroupRow(["gpt-6.2-sol"], Summary(CostBreakdown.PricedZero))],
            phase: CollectorPhase.Syncing);
        var staleStatus = snapshot.Collector with { UsageRevision = 1, PendingFiles = 2 };

        service.RaiseUsageChanged();
        await service.FirstQueryStarted.Task.WaitAsync(TimeSpan.FromSeconds(1));
        service.RaiseStatusChanged(staleStatus with { Phase = CollectorPhase.Watching, Message = "watching", PendingFiles = 0 });
        Assert.Equal("Watching", viewModel.Diagnostics.Single(row => row.Label == "Collector phase").Value);

        pendingQuery.SetResult(snapshot with { Collector = staleStatus });
        await snapshotApplied.WaitAsync(TimeSpan.FromSeconds(1));

        Assert.Equal("gpt-6.2-sol", Assert.Single(viewModel.Models).Model);
        Assert.Equal("运行中", viewModel.WatcherStatusText);
        Assert.Equal("Watching", viewModel.Diagnostics.Single(row => row.Label == "Collector phase").Value);
        Assert.Equal("0", viewModel.Diagnostics.Single(row => row.Label == "Pending files").Value);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task FailedFilterQueryLeavesAbsorbedUsageChangePendingForRefresh(bool superseded, bool queuedApplication)
    {
        var failedQuery = new TaskCompletionSource<DashboardSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var earlierQuery = new TaskCompletionSource<DashboardSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new FakeUsageDashboardService(Snapshot("initial", []));
        var dispatcher = new InlineUiDispatcher();
        if (superseded) service.EnqueueQueryTask(earlierQuery.Task);
        service.EnqueueQueryTask(failedQuery.Task);
        service.EnqueueQuerySnapshot(Snapshot("refreshed", []));
        using var viewModel = CreateViewModel(service, TimeSpan.FromMinutes(1), dispatcher);
        await viewModel.InitializeAsync();
        var snapshotApplied = ObserveSnapshotApplication(viewModel, "refreshed");
        var position = DashboardTimeRangeScale.HoursToPosition(24);

        viewModel.SetSliderPosition(position, isIntermediate: true);
        service.RaiseUsageChanged();
        viewModel.SetSliderPosition(position, isIntermediate: false);
        await service.FirstQueryStarted.Task.WaitAsync(TimeSpan.FromSeconds(1));
        if (superseded)
        {
            Action? applyEarlierSnapshot = null;
            if (queuedApplication)
            {
                var queued = dispatcher.CaptureNextAction();
                earlierQuery.SetResult(Snapshot("superseded", []));
                applyEarlierSnapshot = await queued.WaitAsync(TimeSpan.FromSeconds(1));
            }
            viewModel.SetSliderPosition(DashboardTimeRangeScale.HoursToPosition(36), isIntermediate: false);
            if (applyEarlierSnapshot is null) earlierQuery.SetResult(Snapshot("superseded", []));
            else applyEarlierSnapshot();
            await service.SecondQueryStarted.Task.WaitAsync(TimeSpan.FromSeconds(1));
        }
        failedQuery.SetException(new InvalidOperationException("test failure"));

        var refreshQuery = await (superseded ? service.ThirdQueryStarted.Task : service.SecondQueryStarted.Task)
            .WaitAsync(TimeSpan.FromSeconds(1));
        await snapshotApplied.WaitAsync(TimeSpan.FromSeconds(1));

        Assert.Equal(TimeSpan.FromHours(superseded ? 36 : 24), refreshQuery.EndUtc - refreshQuery.StartUtc);
    }

    [Fact]
    public async Task FilterFeedbackStartsBeforeDebounceAndReportsFailureOfLatestRequest()
    {
        var query = new TaskCompletionSource<DashboardSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new FakeUsageDashboardService(Snapshot("initial", []));
        service.EnqueueQueryTask(query.Task);
        using var viewModel = CreateViewModel(service, TimeSpan.FromMinutes(1));
        await viewModel.InitializeAsync();
        var filterCompleted = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(DashboardViewModel.IsFilterRefreshing) && !viewModel.IsFilterRefreshing)
                filterCompleted.TrySetResult(viewModel.HeaderStatusText);
        };

        viewModel.SetSliderPosition(DashboardTimeRangeScale.HoursToPosition(24), isIntermediate: true);

        Assert.True(viewModel.IsFilterRefreshing);
        Assert.Equal("正在刷新筛选结果", viewModel.HeaderStatusText);
        Assert.Empty(service.QueryRequests);

        viewModel.MainThreadInputText = DirectMainThreadId;
        var request = await service.FirstQueryStarted.Task.WaitAsync(TimeSpan.FromSeconds(1));

        Assert.True(viewModel.IsFilterRefreshing);
        Assert.Equal(DirectMainThreadId, request.MainThreadConversationId);
        Assert.Equal(TimeSpan.FromHours(24), request.EndUtc - request.StartUtc);

        query.SetException(new InvalidOperationException("test failure"));
        var failure = await filterCompleted.Task.WaitAsync(TimeSpan.FromSeconds(1));

        Assert.Single(service.QueryRequests);
        Assert.False(viewModel.IsFilterRefreshing);
        Assert.Contains("test failure", failure);
    }

    [Fact]
    public async Task CancelledSnapshotCannotApplyAfterANewerRequest()
    {
        var firstQuery = new TaskCompletionSource<DashboardSnapshot>();
        var service = new FakeUsageDashboardService(Snapshot("initial", []));
        service.EnqueueQueryTask(firstQuery.Task);
        service.EnqueueQuerySnapshot(Snapshot("fresh", []));
        using var viewModel = CreateViewModel(service);
        var applied = 0;
        viewModel.SnapshotApplied += (_, _) => applied++;
        var freshSnapshotApplied = ObserveSnapshotApplication(viewModel, "fresh");

        await viewModel.InitializeAsync();
        viewModel.ClearMainThreadFilter();
        await service.FirstQueryStarted.Task.WaitAsync(TimeSpan.FromSeconds(1));
        viewModel.ClearMainThreadFilter();

        Assert.Single(service.QueryCancellationTokens);
        Assert.True(service.QueryCancellationTokens[0].IsCancellationRequested);

        firstQuery.SetResult(Snapshot("stale", []));
        await freshSnapshotApplied.WaitAsync(TimeSpan.FromSeconds(1));

        Assert.Equal(2, applied);
        Assert.Equal("fresh", viewModel.CollectorStatusText);
        Assert.Equal(2, service.QueryRequests.Count);
    }

    [Fact]
    public async Task FilterChangedDuringStartupSupersedesStartSnapshotAndQueriesCurrentState()
    {
        var pendingStart = new TaskCompletionSource<DashboardSnapshot>();
        var service = new FakeUsageDashboardService(pendingStart.Task);
        service.EnqueueQuerySnapshot(Snapshot("fresh", []));
        using var viewModel = CreateViewModel(service);
        var applied = 0;
        viewModel.SnapshotApplied += (_, _) => applied++;

        var initialize = viewModel.InitializeAsync();
        await service.StartRequested.Task.WaitAsync(TimeSpan.FromSeconds(1));
        viewModel.MainThreadInputText = DirectMainThreadId;
        var freshSnapshotApplied = ObserveSnapshotApplication(viewModel, "fresh");
        pendingStart.SetResult(Snapshot("stale", []));

        await initialize;
        await freshSnapshotApplied.WaitAsync(TimeSpan.FromSeconds(1));

        Assert.Equal(1, applied);
        Assert.Equal("fresh", viewModel.CollectorStatusText);
        Assert.Collection(
            service.QueryRequests,
            value => Assert.Equal(DirectMainThreadId, value.MainThreadConversationId));
    }

    private static DashboardViewModel CreateViewModel(
        FakeUsageDashboardService service,
        TimeSpan rangeDebounce = default,
        IUiDispatcher? dispatcher = null) => new(
        service,
        dispatcher ?? new InlineUiDispatcher(),
        new UnavailableStartupRegistrationService("Startup is unavailable in tests."),
        new UnconfiguredReleaseUpdateService(),
        TimeProvider.System,
        rangeDebounce);

    private static MainThreadOption MainThread(
        string conversationId,
        int activityOffset,
        string projectName = "project",
        string title = "thread") => new(
        conversationId,
        projectName,
        title,
        new DateTimeOffset(2026, 8, 11, 0, 0, 0, TimeSpan.Zero).AddMinutes(activityOffset));

    private static async Task ApplySnapshotAsync(
        DashboardViewModel viewModel,
        string expectedCollectorStatus,
        Action apply)
    {
        var snapshotApplied = ObserveSnapshotApplication(viewModel, expectedCollectorStatus);
        apply();
        await snapshotApplied.WaitAsync(TimeSpan.FromSeconds(1));
    }

    private static Task ObserveSnapshotApplication(
        DashboardViewModel viewModel,
        string expectedCollectorStatus)
    {
        var applied = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler<DashboardSnapshotApplicationEventArgs>? handler = null;
        handler = (_, _) =>
        {
            if (viewModel.CollectorStatusText != expectedCollectorStatus)
            {
                return;
            }

            viewModel.SnapshotApplied -= handler;
            applied.TrySetResult(true);
        };
        viewModel.SnapshotApplied += handler;
        return applied.Task;
    }

    private static DashboardSnapshot Snapshot(
        string message,
        MainThreadOption[] mainThreads,
        CostBreakdown? cost = null,
        GroupRow[]? byModel = null,
        RoleUsageRow[]? byRole = null,
        CollectorPhase phase = CollectorPhase.Watching,
        long conflicts = 0) => new(
        new CollectorStatus(
            phase,
            "usage.sqlite",
            null,
            null,
            null,
            0,
            0,
            0,
            0,
            conflicts,
            ObservationCoverage.Baseline,
            null,
            message,
            new CollectorDiagnostics(0, 0, 0, 0, 0, 0, 0, 0, 0),
            0),
        new QueryResult(
            new UsageSummary(0, 0, 0, 0, 0, 0, 0, 0, 0, cost ?? CostBreakdown.PricedZero, 0, 0, 0, 0),
            byModel?.ToImmutableArray() ?? ImmutableArray<GroupRow>.Empty,
            byRole?.ToImmutableArray() ?? ImmutableArray<RoleUsageRow>.Empty,
            new QueryFacets(ImmutableArray<ModelFacetOption>.Empty, ImmutableArray<SubjectFacetOption>.Empty),
            ScanDiagnostics.Empty),
        mainThreads,
        new ProcessEfficiencyModeResult(ProcessExecutionMode.Efficiency, false, false, "Not attempted"));

    private static UsageSummary Summary(CostBreakdown cost, long unpricedTokens = 0) => new(
        Calls: 1,
        InputTokens: 1,
        CachedInputTokens: 0,
        UncachedInputTokens: 1,
        OutputTokens: 1,
        ReasoningOutputTokens: 0,
        OtherOutputTokens: 1,
        CanonicalTotalTokens: 2,
        UnpricedTokens: unpricedTokens,
        Cost: cost,
        FastCalls: 0,
        FastTokens: 0,
        UnknownServiceTierCalls: 0,
        UnknownServiceTierTokens: 0);

    private sealed class InlineUiDispatcher : IUiDispatcher
    {
        private TaskCompletionSource<Action>? _capture;

        public Task<Action> CaptureNextAction()
        {
            var capture = new TaskCompletionSource<Action>(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref _capture, capture);
            return capture.Task;
        }

        public bool TryEnqueue(Action action)
        {
            ArgumentNullException.ThrowIfNull(action);
            var capture = Interlocked.Exchange(ref _capture, null);
            if (capture is null) action();
            else capture.SetResult(action);
            return true;
        }
    }

    private sealed class FakeUsageDashboardService : IUsageDashboardService
    {
        private readonly Queue<Task<DashboardSnapshot>> _queryTasks = [];

        public FakeUsageDashboardService(DashboardSnapshot startupSnapshot)
            : this(Task.FromResult(startupSnapshot))
        {
        }

        public FakeUsageDashboardService(Task<DashboardSnapshot> startupTask)
        {
            StartupTask = startupTask ?? throw new ArgumentNullException(nameof(startupTask));
        }

        public event EventHandler<DashboardApplicationStatus>? StatusChanged;
        public event EventHandler? UsageChanged;

        public List<DashboardQueryRequest> QueryRequests { get; } = [];
        public List<CancellationToken> QueryCancellationTokens { get; } = [];
        public Task<DashboardSnapshot> StartupTask { get; }
        public TaskCompletionSource<DashboardQueryRequest> StartRequested { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<DashboardQueryRequest> FirstQueryStarted { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<DashboardQueryRequest> SecondQueryStarted { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<DashboardQueryRequest> ThirdQueryStarted { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public void EnqueueQuerySnapshot(DashboardSnapshot snapshot) =>
            _queryTasks.Enqueue(Task.FromResult(snapshot));

        public void EnqueueQueryTask(Task<DashboardSnapshot> snapshot) =>
            _queryTasks.Enqueue(snapshot ?? throw new ArgumentNullException(nameof(snapshot)));

        public void RaiseUsageChanged() => UsageChanged?.Invoke(this, EventArgs.Empty);

        public void RaiseStatusChanged(CollectorStatus status) => StatusChanged?.Invoke(
            this,
            new DashboardApplicationStatus(status, new(ProcessExecutionMode.Efficiency, false, false, "Not attempted"), status.Message));

        public Task<DashboardSnapshot> StartAsync(
            DashboardQueryRequest request,
            CancellationToken cancellationToken = default)
        {
            StartRequested.TrySetResult(request);
            return StartupTask;
        }

        public Task<DashboardSnapshot> QueryAsync(
            DashboardQueryRequest request,
            CancellationToken cancellationToken = default)
        {
            QueryRequests.Add(request);
            QueryCancellationTokens.Add(cancellationToken);
            switch (QueryRequests.Count)
            {
                case 1:
                    FirstQueryStarted.TrySetResult(request);
                    break;
                case 2:
                    SecondQueryStarted.TrySetResult(request);
                    break;
                case 3:
                    ThirdQueryStarted.TrySetResult(request);
                    break;
            }
            return _queryTasks.Dequeue();
        }

        public Task<ProcessEfficiencyModeResult> SetProcessExecutionModeAsync(ProcessExecutionMode mode) =>
            Task.FromResult(new ProcessEfficiencyModeResult(mode, false, false, "Not attempted"));

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
