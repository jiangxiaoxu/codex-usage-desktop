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
    public async Task SnapshotPresentsBaselineActualCostAndSpeedMultiplier()
    {
        var cost = new CostBreakdown(5m, 2m, 7.875m, 3.375m, 18.25m, 7.3m, FastModePremium: 10.95m, Priced: true);
        var service = new FakeUsageDashboardService(Snapshot("priced", [], cost));
        using var viewModel = CreateViewModel(service);

        await viewModel.InitializeAsync();

        Assert.Collection(
            viewModel.Metrics,
            metric => Assert.Equal(("基准费用", "$7.3"), (metric.Label, metric.Value)),
            metric => Assert.Equal(("实际费用", "$18.3"), (metric.Label, metric.Value)),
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
        Assert.Equal("—", viewModel.Metrics.Single(metric => metric.Label == "加速费用倍率").Value);
    }

    [Fact]
    public async Task SnapshotPresentsWeightedSpeedMultipliersForModelAndRoleRows()
    {
        var modelCost = new CostBreakdown(2m, 2m, 2m, 0m, 6m, 4m, FastModePremium: 2m, Priced: true);
        var unpricedCost = CostBreakdown.UnpricedZero;
        var roleCost = new CostBreakdown(1m, 1m, 2m, 0m, 4m, 2m, FastModePremium: 2m, Priced: true);
        var service = new FakeUsageDashboardService(Snapshot(
            "rows",
            [],
            new CostBreakdown(3m, 3m, 4m, 0m, 10m, 6m, FastModePremium: 4m, Priced: true),
            [
                new ModelUsageSummary("gpt-5.6-sol", Summary(modelCost)),
                new ModelUsageSummary("unknown", Summary(unpricedCost, unpricedTokens: 2)),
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
                Assert.Equal("×1.50", row.FastModeCostMultiplier);
                Assert.Equal("60.0%", row.Share);
            },
            row =>
            {
                Assert.Equal("—", row.FastModeCostMultiplier);
                Assert.Equal("—", row.Share);
            });
        Assert.Collection(
            viewModel.Subjects,
            row =>
            {
                Assert.Equal("×2.00", row.FastModeCostMultiplier);
                Assert.Equal("40.0%", row.Share);
            },
            row =>
            {
                Assert.Equal("—", row.FastModeCostMultiplier);
                Assert.Equal("—", row.Share);
            });
    }

    [Fact]
    public async Task SnapshotOrdersGpt6ModelsBeforeOlderPricedModels()
    {
        var modelCost = new CostBreakdown(1m, 1m, 1m, 0m, 3m, 3m, FastModePremium: 0, Priced: true);
        var service = new FakeUsageDashboardService(Snapshot(
            "model-order",
            [],
            modelCost,
            [
                new ModelUsageSummary("gpt-5.6-luna", Summary(modelCost)),
                new ModelUsageSummary("Others", Summary(CostBreakdown.UnpricedZero, unpricedTokens: 2)),
                new ModelUsageSummary("gpt-5.6-sol", Summary(modelCost)),
                new ModelUsageSummary("gpt-6-luna", Summary(modelCost)),
                new ModelUsageSummary("gpt-6-astra", Summary(modelCost)),
                new ModelUsageSummary("gpt-5.6-terra", Summary(modelCost)),
                new ModelUsageSummary("gpt-6-sol", Summary(modelCost)),
                new ModelUsageSummary("gpt-6.1-sol", Summary(modelCost)),
                new ModelUsageSummary("gpt-6.1-terra", Summary(modelCost)),
                new ModelUsageSummary("gpt-6.2-sol", Summary(modelCost)),
                new ModelUsageSummary("gpt-6.3-astra", Summary(modelCost)),
                new ModelUsageSummary("gpt-6.2-astra", Summary(modelCost)),
                new ModelUsageSummary("gpt-reserve", Summary(CostBreakdown.UnpricedZero, unpricedTokens: 2)),
                new ModelUsageSummary("gpt-7-next", Summary(CostBreakdown.UnpricedZero, unpricedTokens: 2)),
                new ModelUsageSummary(UsageAccounting.UnknownAttributionCategory, Summary(CostBreakdown.UnpricedZero, unpricedTokens: 2)),
            ]));
        using var viewModel = CreateViewModel(service);

        await viewModel.InitializeAsync();

        Assert.Collection(
            viewModel.Models,
            row => Assert.Equal("gpt-6.3-astra", row.Model),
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
            row => Assert.Equal("gpt-7-next", row.Model),
            row => Assert.Equal("gpt-reserve", row.Model),
            row => Assert.Equal("Others", row.Model),
            row => Assert.Equal(UsageAccounting.UnknownAttributionCategory, row.Model));
        Assert.Equal(viewModel.Models.Select(row => row.Model), viewModel.ModelOptions.Select(option => option.Model));
    }

    [Fact]
    public async Task UnpricedUsageShowsTokenCountAndKeepsTheOriginalModelFilter()
    {
        var service = new FakeUsageDashboardService(Snapshot(
            "unpriced", [],
            byModel: [new ModelUsageSummary("gpt-7-next", Summary(CostBreakdown.UnpricedZero, unpricedTokens: 2))],
            unpricedTokens: 2));
        service.EnqueueQuerySnapshot(Snapshot("cleared", []));
        using var viewModel = CreateViewModel(service);

        await viewModel.InitializeAsync();

        Assert.True(viewModel.HasUnpricedUsage);
        Assert.Contains("2 个 token 未定价", viewModel.UnpricedUsageText);
        Assert.Equal("gpt-7-next", Assert.Single(viewModel.ModelOptions).Label);
        var row = Assert.Single(viewModel.Models);
        Assert.Equal("gpt-7-next (2 token 未定价)", row.DisplayLabel);
        Assert.Equal("2", row.TotalTokens);
        Assert.Equal("—", row.Share);

        viewModel.ResetFilters();
        Assert.False(viewModel.HasUnpricedUsage);
        Assert.Empty(viewModel.UnpricedUsageText);
    }

    [Fact]
    public async Task AutoReviewAndGuardianDoNotContributeToDashboardUsageWarningsOrFilters()
    {
        UsageBucket[] autoReview =
        [
            new("codex-auto-review", ServiceTier.Standard, 10, 800_000, 740_000, 25_000, 5_000, ThreadType.GuardianReview, "guardian", "a"),
            new("codex-auto-review", ServiceTier.Unknown, 2, 57_000, 2_000, 577, 100, ThreadType.Subagent, "worker", "b"),
        ];
        Assert.Equal(882_577, autoReview.Sum(bucket => bucket.InputTokens + bucket.OutputTokens));
        UsageBucket[] buckets =
        [
            .. autoReview,
            new("gpt-6.2-sol", ServiceTier.Fast, 1, 125_000, 0, 0, 0, ThreadType.Subagent, "guardian", "c"),
            new("gpt-reserve", ServiceTier.Ultrafast, 1, 800, 0, 0, 0, ThreadType.GuardianReview, "reviewer", "d"),
            new("gpt-6.3-astra", ServiceTier.Standard, 1, 125_000, 0, 0, 0, ThreadType.Subagent, "reviewer", "e"),
        ];
        var result = UsageAccounting.QueryBuckets(buckets, ScanDiagnostics.Empty, null, null);
        var service = new FakeUsageDashboardService(Snapshot("reviewer", []) with { Result = result });
        var unpriced = new UsageBucket("gpt-7-next", ServiceTier.Standard, 1, 5, 0, 2, 0, ThreadType.Subagent, "reviewer", "f");
        service.EnqueueQuerySnapshot(Snapshot("mixed", []) with
        {
            Result = UsageAccounting.QueryBuckets(buckets.Append(unpriced), ScanDiagnostics.Empty, null, null),
        });
        using var viewModel = CreateViewModel(service);

        await viewModel.InitializeAsync();

        Assert.Equal(1, result.Summary.Calls);
        Assert.Equal(125_000, result.Summary.CanonicalTotalTokens);
        Assert.Equal(0, result.Summary.FastTokens);
        Assert.Equal(0, result.Summary.UnknownServiceTierTokens);
        Assert.False(viewModel.HasUnpricedUsage);
        Assert.Empty(viewModel.UnpricedUsageText);
        Assert.Equal(new[] { "$1.0", "$1.0", "×1.00" }, viewModel.Metrics.Select(metric => metric.Value));
        var model = Assert.Single(viewModel.Models);
        Assert.Equal("gpt-6.3-astra", model.DisplayLabel);
        Assert.Equal(model.Model, Assert.Single(viewModel.ModelOptions).Model);
        Assert.Equal("125.0K", model.TotalTokens);
        var reviewer = Assert.Single(viewModel.Subjects);
        Assert.Equal("子代理", reviewer.ThreadType);
        Assert.Equal("reviewer", reviewer.Role);
        Assert.Equal(new SubjectFilter(ThreadType.Subagent, "reviewer"), Assert.Single(viewModel.AgentOptions).Subject);
        Assert.Equal("1", reviewer.ThreadCount);
        Assert.Equal(model.TotalTokens, reviewer.TotalTokens);
        Assert.Equal("100.0%", reviewer.Share);

        await ApplySnapshotAsync(viewModel, "mixed", viewModel.ResetFilters);
        Assert.True(viewModel.HasUnpricedUsage);
        Assert.Equal("当前筛选中有 7 个 token 未定价, 已计入用量, 未计入费用.", viewModel.UnpricedUsageText);
        Assert.Equal(new[] { "gpt-6.3-astra", "gpt-7-next" }, viewModel.ModelOptions.Select(option => option.Model));
        Assert.Equal("gpt-7-next (7 token 未定价)", viewModel.Models.Single(row => row.Model == "gpt-7-next").DisplayLabel);
        Assert.Same(reviewer, Assert.Single(viewModel.Subjects));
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
        Assert.Equal(3, service.QueryRequests.Count);

        viewModel.MainThreadInputText = secondOption.DisplayLabel;

        Assert.False(viewModel.HasMainThreadInputError);
        Assert.Equal(secondOption.DisplayLabel, viewModel.MainThreadInputText);
        Assert.Equal(3, service.QueryRequests.Count);

        viewModel.MainThreadInputText = "not-a-thread-id";
        viewModel.SelectMainThreadOption(secondOption);

        Assert.False(viewModel.HasMainThreadInputError);
        Assert.Equal(string.Empty, viewModel.MainThreadInputValidationMessage);
        Assert.Equal(secondOption.DisplayLabel, viewModel.MainThreadInputText);
        Assert.Equal(3, service.QueryRequests.Count);

        var replacementOption = viewModel.MainThreadOptions[0];
        await ApplySnapshotAsync(viewModel, "selected-replacement", () => viewModel.SelectMainThreadOption(replacementOption));

        await ApplySnapshotAsync(viewModel, "cleared", () => viewModel.MainThreadInputText = string.Empty);

        Assert.Null(viewModel.SelectedMainThreadId);
        Assert.Same(replacementOption, viewModel.MainThreadOptions[0]);
        await ApplySnapshotAsync(viewModel, "reselected", () => viewModel.SelectMainThreadOption(replacementOption));

        Assert.Equal(replacementOption.ConversationId, viewModel.SelectedMainThreadId);

        Assert.Collection(
            service.QueryRequests,
            value => Assert.Null(value.MainThreadConversationId),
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
        Assert.Single(service.QueryRequests);

        viewModel.MainThreadInputText = "  \t  ";

        Assert.Equal(string.Empty, viewModel.MainThreadInputText);
        Assert.False(viewModel.HasMainThreadInputError);
        Assert.Single(service.QueryRequests);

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
        Assert.Equal(2, service.QueryRequests.Count);

        await ApplySnapshotAsync(viewModel, "cleared", () => viewModel.MainThreadInputText = "  \t  ");

        Assert.Equal(string.Empty, viewModel.MainThreadInputText);
        Assert.Null(viewModel.SelectedMainThreadId);
        Assert.Null(viewModel.SelectedMainThreadOption);
        Assert.False(viewModel.HasMainThreadInputError);
        Assert.Equal(string.Empty, viewModel.MainThreadInputValidationMessage);
        Assert.Collection(
            service.QueryRequests,
            value => Assert.Null(value.MainThreadConversationId),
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
        await service.FirstRefreshStarted.Task.WaitAsync(TimeSpan.FromSeconds(1));

        service.RaiseUsageChanged();
        service.RaiseUsageChanged();
        Assert.False(service.QueryCancellationTokens[1].IsCancellationRequested);

        viewModel.MainThreadInputText = SecondCollidingMainThreadId;
        Assert.True(service.QueryCancellationTokens[1].IsCancellationRequested);
        firstQuery.SetResult(Snapshot("stale-first", []));
        await service.SecondRefreshStarted.Task.WaitAsync(TimeSpan.FromSeconds(1));

        service.RaiseUsageChanged();
        service.RaiseUsageChanged();
        Assert.False(service.QueryCancellationTokens[2].IsCancellationRequested);
        latestQuery.SetResult(Snapshot("selected-b", []));
        await service.ThirdRefreshStarted.Task.WaitAsync(TimeSpan.FromSeconds(1));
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
            value => Assert.Null(value.MainThreadConversationId),
            value => Assert.Equal(FirstCollidingMainThreadId, value.MainThreadConversationId),
            value => Assert.Equal(SecondCollidingMainThreadId, value.MainThreadConversationId),
            value => Assert.Equal(SecondCollidingMainThreadId, value.MainThreadConversationId));
    }

    [Fact]
    public async Task SliderReleaseQueriesLatestDragPositionAndAbsorbsEarlierUsageChanges()
    {
        var service = new FakeUsageDashboardService(Snapshot("initial", []));
        service.EnqueueQuerySnapshot(Snapshot("released", []));
        using var viewModel = CreateViewModel(service, rangeDebounce: TimeSpan.FromMinutes(1));
        await viewModel.InitializeAsync();
        var snapshotApplied = ObserveSnapshotApplication(viewModel, "released");
        var finalPosition = DashboardTimeRangeScale.HoursToPosition(36);

        viewModel.SetSliderPosition(DashboardTimeRangeScale.HoursToPosition(24), isIntermediate: true);
        service.RaiseUsageChanged();
        viewModel.SetSliderPosition(finalPosition, isIntermediate: true);
        service.RaiseUsageChanged();

        Assert.Single(service.QueryRequests);
        Assert.Equal(36, viewModel.RangeHours);
        Assert.True(viewModel.IsFilterRefreshing);

        viewModel.SetSliderPosition(finalPosition, isIntermediate: false);
        var query = await service.FirstRefreshStarted.Task.WaitAsync(TimeSpan.FromSeconds(1));
        await snapshotApplied.WaitAsync(TimeSpan.FromSeconds(1));

        Assert.Equal(TimeSpan.FromHours(36), query.EndUtc - query.StartUtc);
        await Assert.ThrowsAsync<TimeoutException>(() =>
            service.SecondRefreshStarted.Task.WaitAsync(TimeSpan.FromMilliseconds(150)));
    }

    [Fact]
    public async Task DiscreteSliderInputQueriesImmediately()
    {
        var service = new FakeUsageDashboardService(Snapshot("initial", []));
        service.EnqueueQuerySnapshot(Snapshot("committed", []));
        using var viewModel = CreateViewModel(service, rangeDebounce: TimeSpan.FromMinutes(1));
        await viewModel.InitializeAsync();
        var snapshotApplied = ObserveSnapshotApplication(viewModel, "committed");

        viewModel.SetSliderPosition(DashboardTimeRangeScale.HoursToPosition(24), isIntermediate: false);
        var query = await service.FirstRefreshStarted.Task.WaitAsync(TimeSpan.FromSeconds(1));
        await snapshotApplied.WaitAsync(TimeSpan.FromSeconds(1));

        Assert.Equal(TimeSpan.FromHours(24), query.EndUtc - query.StartUtc);
    }

    [Fact]
    public async Task IdleUsageChangeRefreshesWithoutWaitingForSliderDebounce()
    {
        var service = new FakeUsageDashboardService(Snapshot("initial", []));
        service.EnqueueQuerySnapshot(Snapshot("refreshed", []));
        using var viewModel = CreateViewModel(service, rangeDebounce: TimeSpan.FromMinutes(1));
        await viewModel.InitializeAsync();
        var snapshotApplied = ObserveSnapshotApplication(viewModel, "refreshed");

        service.RaiseUsageChanged();
        await snapshotApplied.WaitAsync(TimeSpan.FromSeconds(1));

        Assert.Equal(2, service.QueryRequests.Count);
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
            service.FirstRefreshStarted.Task.WaitAsync(TimeSpan.FromMilliseconds(100)));

        viewModel.SetDashboardVisible(true);
        await snapshotApplied.WaitAsync(TimeSpan.FromSeconds(1));

        Assert.Equal(2, service.QueryRequests.Count);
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
            byModel: [new ModelUsageSummary("gpt-6.2-sol", Summary(CostBreakdown.PricedZero))],
            phase: CollectorPhase.Syncing);
        var staleStatus = snapshot.Collector with { UsageRevision = 1, PendingFiles = 2 };

        service.RaiseUsageChanged();
        await service.FirstRefreshStarted.Task.WaitAsync(TimeSpan.FromSeconds(1));
        service.RaiseStatusChanged(snapshot with { Collector = staleStatus with { Phase = CollectorPhase.Watching, Message = "watching", PendingFiles = 0 } });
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
        using var viewModel = CreateViewModel(service, dispatcher: dispatcher, rangeDebounce: TimeSpan.FromMinutes(1));
        await viewModel.InitializeAsync();
        var snapshotApplied = ObserveSnapshotApplication(viewModel, "refreshed");
        var position = DashboardTimeRangeScale.HoursToPosition(24);

        viewModel.SetSliderPosition(position, isIntermediate: true);
        service.RaiseUsageChanged();
        viewModel.SetSliderPosition(position, isIntermediate: false);
        await service.FirstRefreshStarted.Task.WaitAsync(TimeSpan.FromSeconds(1));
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
            await service.SecondRefreshStarted.Task.WaitAsync(TimeSpan.FromSeconds(1));
        }
        failedQuery.SetException(new InvalidOperationException("test failure"));

        var refreshQuery = await (superseded ? service.ThirdRefreshStarted.Task : service.SecondRefreshStarted.Task)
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
        using var viewModel = CreateViewModel(service, rangeDebounce: TimeSpan.FromMinutes(1));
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
        Assert.Single(service.QueryRequests);

        viewModel.MainThreadInputText = DirectMainThreadId;
        var request = await service.FirstRefreshStarted.Task.WaitAsync(TimeSpan.FromSeconds(1));

        Assert.True(viewModel.IsFilterRefreshing);
        Assert.Equal(DirectMainThreadId, request.MainThreadConversationId);
        Assert.Equal(TimeSpan.FromHours(24), request.EndUtc - request.StartUtc);

        query.SetException(new InvalidOperationException("test failure"));
        var failure = await filterCompleted.Task.WaitAsync(TimeSpan.FromSeconds(1));

        Assert.Equal(2, service.QueryRequests.Count);
        Assert.False(viewModel.IsFilterRefreshing);
        Assert.Contains("test failure", failure);
    }

    [Fact]
    public async Task DataRefreshLetsUserQueryFinishAndIsSupersededByTheNextSelection()
    {
        var firstQuery = new TaskCompletionSource<DashboardSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshQuery = new TaskCompletionSource<DashboardSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new FakeUsageDashboardService(Snapshot("initial", []));
        service.EnqueueQueryTask(firstQuery.Task);
        service.EnqueueQueryTask(refreshQuery.Task);
        service.EnqueueQuerySnapshot(Snapshot("selected-b", []));
        using var viewModel = CreateViewModel(service);
        await viewModel.InitializeAsync();
        var applied = new List<string>();
        viewModel.SnapshotApplied += (_, _) => applied.Add(viewModel.CollectorStatusText);

        viewModel.MainThreadInputText = FirstCollidingMainThreadId;
        Assert.Equal(2, service.QueryRequests.Count);
        for (var index = 0; index < 20; index++) service.RaiseUsageChanged();
        Assert.False(service.QueryCancellationTokens[1].IsCancellationRequested);

        firstQuery.SetResult(Snapshot("selected-a", []));
        await service.SecondRefreshStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(["selected-a"], applied);
        for (var index = 0; index < 20; index++) service.RaiseUsageChanged();
        Assert.False(service.QueryCancellationTokens[2].IsCancellationRequested);

        viewModel.MainThreadInputText = SecondCollidingMainThreadId;
        Assert.True(service.QueryCancellationTokens[2].IsCancellationRequested);
        var selectedB = ObserveSnapshotApplication(viewModel, "selected-b");
        refreshQuery.SetResult(Snapshot("stale-refresh", []));
        await selectedB.WaitAsync(TimeSpan.FromSeconds(1));

        Assert.Equal(["selected-a", "selected-b"], applied);
        Assert.Equal(SecondCollidingMainThreadId, viewModel.SelectedMainThreadId);
        Assert.Collection(
            service.QueryRequests,
            request => Assert.Null(request.MainThreadConversationId),
            request => Assert.Equal(FirstCollidingMainThreadId, request.MainThreadConversationId),
            request => Assert.Equal(FirstCollidingMainThreadId, request.MainThreadConversationId),
            request => Assert.Equal(SecondCollidingMainThreadId, request.MainThreadConversationId));
    }

    [Fact]
    public async Task CancelledSnapshotCannotApplyAfterANewerRequest()
    {
        var firstQuery = new TaskCompletionSource<DashboardSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new FakeUsageDashboardService(Snapshot("initial", []));
        service.EnqueueQueryTask(firstQuery.Task);
        service.EnqueueQuerySnapshot(Snapshot("fresh", []));
        using var viewModel = CreateViewModel(service);
        var applied = 0;
        viewModel.SnapshotApplied += (_, _) => applied++;

        await viewModel.InitializeAsync();
        viewModel.ClearMainThreadFilter();
        viewModel.ClearMainThreadFilter();

        Assert.Equal(2, service.QueryCancellationTokens.Count);
        Assert.True(service.QueryCancellationTokens[1].IsCancellationRequested);

        var fresh = ObserveSnapshotApplication(viewModel, "fresh");
        firstQuery.SetResult(Snapshot("stale", []));
        await fresh.WaitAsync(TimeSpan.FromSeconds(1));

        Assert.Equal(2, applied);
        Assert.Equal("fresh", viewModel.CollectorStatusText);
        Assert.Equal(3, service.QueryRequests.Count);
    }

    [Fact]
    public async Task FilterChangedDuringStartupIsUsedByTheFirstQuery()
    {
        var pendingStart = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new FakeUsageDashboardService(Snapshot("fresh", [])) { StartupTask = pendingStart.Task };
        using var viewModel = CreateViewModel(service);

        var initialize = viewModel.InitializeAsync();
        Assert.True(service.StartRequested);
        viewModel.MainThreadInputText = DirectMainThreadId;
        service.RaiseUsageChanged();
        Assert.Empty(service.QueryRequests);
        pendingStart.SetResult();
        await initialize;

        Assert.Equal("fresh", viewModel.CollectorStatusText);
        Assert.Equal(DirectMainThreadId, Assert.Single(service.QueryRequests).MainThreadConversationId);
    }

    [Fact]
    public async Task HiddenStartupKeepsCollectorRunningWithoutPostingUpdatesOrQueryingUntilShown()
    {
        var service = new FakeUsageDashboardService(Snapshot("first", []));
        service.EnqueueQuerySnapshot(Snapshot("restored", []));
        var dispatcher = new BufferedUiDispatcher();
        using var viewModel = CreateViewModel(service, visible: false, dispatcher);
        var applied = new List<DashboardSnapshotApplyPurpose>();
        viewModel.SnapshotApplied += (_, args) => applied.Add(args.Purpose);

        await viewModel.InitializeAsync();
        Assert.True(service.StartRequested);
        dispatcher.IsBuffering = true;
        var hiddenStatus = Snapshot("hidden", [], lastSuccessfulInventoryUtc: DateTimeOffset.UnixEpoch);
        for (var index = 0; index < 100; index++)
        {
            service.RaiseUsageChanged();
            service.RaiseStatusChanged(hiddenStatus);
        }
        Assert.Empty(service.QueryRequests);
        Assert.Equal(0, dispatcher.Count);

        dispatcher.Drain();
        viewModel.SetDashboardVisible(true);
        viewModel.SetDashboardVisible(true);
        Assert.Single(service.QueryRequests);
        Assert.Equal("first", viewModel.CollectorStatusText);

        dispatcher.IsBuffering = true;
        service.RaiseStatusChanged(Snapshot("queued-before-hide", []));
        service.RaiseUsageChanged();
        viewModel.SetDashboardVisible(false);
        service.RaiseStatusChanged(hiddenStatus);
        for (var index = 0; index < 100; index++) service.RaiseUsageChanged();
        Assert.Single(service.QueryRequests);
        Assert.Equal(2, dispatcher.Count);

        viewModel.SetDashboardVisible(true);
        dispatcher.Drain();
        Assert.Equal(2, service.QueryRequests.Count);
        Assert.Equal("restored", viewModel.CollectorStatusText);
        Assert.Equal([DashboardSnapshotApplyPurpose.InitialLoad, DashboardSnapshotApplyPurpose.DataRefresh], applied);
    }

    [Fact]
    public async Task HidingCancelsTheInFlightQueryAndOnlyTheRestoredSnapshotApplies()
    {
        var service = new FakeUsageDashboardService(Snapshot("initial", []));
        var active = new TaskCompletionSource<DashboardSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.EnqueueQueryTask(active.Task);
        service.EnqueueQuerySnapshot(Snapshot("restored", []));
        using var viewModel = CreateViewModel(service);
        await viewModel.InitializeAsync();
        var applied = new List<string>();
        viewModel.SnapshotApplied += (_, _) => applied.Add(viewModel.CollectorStatusText);

        viewModel.MainThreadInputText = DirectMainThreadId;
        viewModel.SetDashboardVisible(false);
        Assert.True(service.QueryCancellationTokens[1].IsCancellationRequested);
        service.RaiseUsageChanged();
        viewModel.SetDashboardVisible(true);
        Assert.Equal(2, service.QueryRequests.Count);

        var restored = ObserveSnapshotApplication(viewModel, "restored");
        active.SetResult(Snapshot("stale", []));
        await restored.WaitAsync(TimeSpan.FromSeconds(1));
        Assert.Equal(["restored"], applied);
        Assert.Equal(3, service.QueryRequests.Count);
        Assert.Equal(DirectMainThreadId, service.QueryRequests[^1].MainThreadConversationId);
    }

    [Fact]
    public async Task CollectorBurstsPostOnlyTheLatestStatusAndOneRefresh()
    {
        var service = new FakeUsageDashboardService(Snapshot("initial", []));
        service.EnqueueQuerySnapshot(Snapshot("latest", []));
        var dispatcher = new BufferedUiDispatcher();
        using var viewModel = CreateViewModel(service, dispatcher: dispatcher);
        await viewModel.InitializeAsync();
        dispatcher.IsBuffering = true;
        var first = Snapshot("syncing", [], phase: CollectorPhase.Syncing);
        for (var index = 0; index < 100; index++)
        {
            service.RaiseUsageChanged();
            service.RaiseStatusChanged(first);
        }
        service.RaiseStatusChanged(Snapshot("watching", []));

        Assert.Equal(2, dispatcher.Count);
        var refreshed = ObserveSnapshotApplication(viewModel, "latest");
        dispatcher.Drain();
        Assert.Equal("watching", viewModel.CollectorStatusText);
        Assert.Single(service.QueryRequests);
        await refreshed.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(2, service.QueryRequests.Count);
    }

    [Fact]
    public async Task CompletionOfASlowQueryRetainsNewerCollectorStatusAndDiagnostics()
    {
        var service = new FakeUsageDashboardService(Snapshot("initial", []));
        var active = new TaskCompletionSource<DashboardSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.EnqueueQueryTask(active.Task);
        using var viewModel = CreateViewModel(service);
        await viewModel.InitializeAsync();
        viewModel.MainThreadInputText = DirectMainThreadId;
        Assert.Equal(2, service.QueryRequests.Count);

        var watching = Snapshot("watching", []);
        service.RaiseStatusChanged(watching with
        {
            Collector = watching.Collector with
            {
                FilesKnown = 30,
                PendingFiles = 2,
                Diagnostics = watching.Collector.Diagnostics with { MalformedLines = 7 },
            },
        });
        Assert.Equal("watching", viewModel.CollectorStatusText);
        Assert.Equal("2", viewModel.Diagnostics.Single(row => row.Label == "Pending files").Value);

        var applied = ObserveSnapshotApplication(viewModel, "watching");
        active.SetResult(Snapshot("older", [],
            byModel: [new ModelUsageSummary("gpt-6.3-astra", Summary(CostBreakdown.PricedZero))],
            phase: CollectorPhase.Syncing));
        await applied.WaitAsync(TimeSpan.FromSeconds(1));

        Assert.Equal("gpt-6.3-astra", Assert.Single(viewModel.Models).Model);
        Assert.Equal("正常", viewModel.HealthStatusText);
        Assert.Equal("watching", viewModel.CollectorStatusText);
        Assert.Equal("30", viewModel.SourceFilesText);
        Assert.Equal("Watching", viewModel.Diagnostics.Single(row => row.Label == "Collector phase").Value);
        Assert.Equal("2", viewModel.Diagnostics.Single(row => row.Label == "Pending files").Value);
        Assert.Equal("7", viewModel.Diagnostics.Single(row => row.Label == "Malformed lines").Value);
        Assert.Equal(2, service.QueryRequests.Count);
    }

    [Fact]
    public async Task RollingWindowAdvancesOncePerSuccessfulInventoryWithoutIdlePolling()
    {
        var start = new DateTimeOffset(2026, 12, 12, 8, 0, 0, TimeSpan.Zero);
        var clock = new DashboardClock(start);
        var initial = Snapshot("initial", []);
        var completed = Snapshot("completed", [], lastSuccessfulInventoryUtc: start.AddMinutes(5));
        var later = Snapshot("later", [], lastSuccessfulInventoryUtc: start.AddMinutes(10));
        var service = new FakeUsageDashboardService(initial);
        service.EnqueueQuerySnapshot(completed);
        service.EnqueueQuerySnapshot(later);
        service.EnqueueQuerySnapshot(Snapshot("custom", [], lastSuccessfulInventoryUtc: start.AddMinutes(10)));
        using var viewModel = CreateViewModel(service, timeProvider: clock);
        await viewModel.InitializeAsync();
        Assert.Equal(start, Assert.Single(service.QueryRequests).EndUtc);
        service.RaiseStatusChanged(initial);
        Assert.Equal(0, clock.TimersCreated);

        clock.UtcNow = start.AddMinutes(5);
        await ApplySnapshotAsync(viewModel, "completed", () => service.RaiseStatusChanged(completed));
        Assert.Equal(2, service.QueryRequests.Count);
        Assert.Equal(clock.UtcNow, service.QueryRequests[^1].EndUtc);
        Assert.Equal(clock.UtcNow.AddHours(-12), service.QueryRequests[^1].StartUtc);
        service.RaiseStatusChanged(completed);
        Assert.Equal(1, clock.TimersCreated);

        clock.UtcNow = start.AddMinutes(10);
        await ApplySnapshotAsync(viewModel, "later", () =>
        {
            service.RaiseUsageChanged();
            service.RaiseStatusChanged(later);
        });
        Assert.Equal(3, service.QueryRequests.Count);
        Assert.Equal(1, clock.TimersCreated);

        await ApplySnapshotAsync(viewModel, "custom", () =>
            Assert.True(viewModel.TryApplyCustomDateRange(start.AddDays(-1), start, out _)));
        service.RaiseStatusChanged(Snapshot("later-still", [], lastSuccessfulInventoryUtc: start.AddMinutes(15)));
        Assert.Equal(4, service.QueryRequests.Count);
        Assert.Equal(1, clock.TimersCreated);
    }

    [Fact]
    public async Task SliderUpdatesLabelImmediatelyAndQueriesOnlyTheLastPosition()
    {
        var service = new FakeUsageDashboardService(Snapshot("initial", []));
        service.EnqueueQuerySnapshot(Snapshot("latest", []));
        using var viewModel = CreateViewModel(service);
        await viewModel.InitializeAsync();

        var refreshed = ObserveSnapshotApplication(viewModel, "latest");
        viewModel.SetSliderPosition(2, isIntermediate: true);
        viewModel.SetSliderPosition(3, isIntermediate: true);
        service.RaiseUsageChanged();
        viewModel.SetSliderPosition(4, isIntermediate: true);
        Assert.Equal(336, viewModel.RangeHours);
        Assert.Equal("14天", viewModel.RangeLabel);
        Assert.Single(service.QueryRequests);

        await refreshed.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(2, service.QueryRequests.Count);
        var latest = service.QueryRequests[^1];
        Assert.Equal(TimeSpan.FromDays(14), latest.EndUtc - latest.StartUtc);
    }

    [Fact]
    public async Task ActiveFiltersExcludeNewFacetsEvenAfterTheSelectedOptionsTemporarilyDisappear()
    {
        var root = new SubjectFilter(ThreadType.Main, "root");
        var worker = new SubjectFilter(ThreadType.Subagent, "worker");
        var explorer = new SubjectFilter(ThreadType.Subagent, "explorer");
        var initial = Snapshot("initial", [], modelOptions: ["gpt-6.3-astra", "gpt-6.2-sol"], subjectOptions: [root, worker]);
        var expanded = Snapshot("expanded", [],
            modelOptions: ["gpt-6.3-astra", "gpt-6.2-sol", "gpt-7-next"], subjectOptions: [root, worker, explorer]);
        var service = new FakeUsageDashboardService(initial);
        service.EnqueueQuerySnapshot(initial);
        service.EnqueueQuerySnapshot(initial);
        service.EnqueueQuerySnapshot(Snapshot("empty", []));
        service.EnqueueQuerySnapshot(expanded);
        service.EnqueueQuerySnapshot(expanded);
        using var viewModel = CreateViewModel(service);
        await viewModel.InitializeAsync();

        await ApplySnapshotAsync(viewModel, "initial", () => viewModel.ModelOptions[1].IsSelected = false);
        await ApplySnapshotAsync(viewModel, "initial", () => viewModel.AgentOptions[1].IsSelected = false);
        Assert.Equal(3, service.QueryRequests.Count);
        viewModel.MainThreadInputText = DirectMainThreadId;
        Assert.Empty(viewModel.ModelOptions);
        Assert.Empty(viewModel.AgentOptions);
        viewModel.ClearMainThreadFilter();

        var request = service.QueryRequests[^1];
        Assert.Equal("gpt-6.3-astra", Assert.Single(request.Models!.Value));
        Assert.Equal(root, Assert.Single(request.Subjects!.Value));
        Assert.Equal(new[] { true, false, false }, viewModel.ModelOptions.Select(option => option.IsSelected));
        Assert.Equal(new[] { true, false, false }, viewModel.AgentOptions.Select(option => option.IsSelected));

        viewModel.ResetFilters();
        Assert.Equal(6, service.QueryRequests.Count);
        Assert.Null(service.QueryRequests[^1].Models);
        Assert.Null(service.QueryRequests[^1].Subjects);
        Assert.All(viewModel.ModelOptions, option => Assert.True(option.IsSelected));
        Assert.All(viewModel.AgentOptions, option => Assert.True(option.IsSelected));
    }

    [Fact]
    public async Task SelectingAllModelsSendsOneImmediateQueryAndIncludesNewModels()
    {
        var initial = Snapshot("initial", [], modelOptions: ["gpt-6.3-astra", "gpt-6.2-sol"]);
        var service = new FakeUsageDashboardService(initial);
        service.EnqueueQuerySnapshot(initial);
        service.EnqueueQuerySnapshot(initial);
        service.EnqueueQuerySnapshot(Snapshot("expanded", [], modelOptions: ["gpt-6.3-astra", "gpt-6.2-sol", "gpt-reserve"]));
        using var viewModel = CreateViewModel(service);
        await viewModel.InitializeAsync();

        await ApplySnapshotAsync(viewModel, "initial", () => viewModel.ModelOptions[0].IsSelected = false);
        await ApplySnapshotAsync(viewModel, "initial", () => viewModel.ModelOptions[1].IsSelected = false);
        Assert.Empty(service.QueryRequests[^1].Models!.Value);
        viewModel.SelectAllModels();

        Assert.Equal(4, service.QueryRequests.Count);
        Assert.Null(service.QueryRequests[^1].Models);
        Assert.Equal(3, viewModel.ModelOptions.Count);
        Assert.All(viewModel.ModelOptions, option => Assert.True(option.IsSelected));
    }

    private static DashboardViewModel CreateViewModel(
        FakeUsageDashboardService service,
        bool visible = true,
        IUiDispatcher? dispatcher = null,
        TimeProvider? timeProvider = null,
        TimeSpan? rangeDebounce = null)
    {
        var viewModel = new DashboardViewModel(
            service,
            dispatcher ?? new InlineUiDispatcher(),
            new UnavailableStartupRegistrationService("Startup is unavailable in tests."),
            new UnconfiguredReleaseUpdateService(),
            timeProvider,
            rangeDebounce ?? TimeSpan.FromMilliseconds(125));
        viewModel.SetDashboardVisible(visible);
        return viewModel;
    }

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
            if (viewModel.CollectorStatusText != expectedCollectorStatus) return;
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
        ModelUsageSummary[]? byModel = null,
        RoleUsageRow[]? byRole = null,
        CollectorPhase phase = CollectorPhase.Watching,
        long conflicts = 0,
        long unpricedTokens = 0,
        string[]? modelOptions = null,
        SubjectFilter[]? subjectOptions = null,
        DateTimeOffset? lastSuccessfulInventoryUtc = null) => new(
        new CollectorStatus(
            phase,
            "usage.sqlite",
            null,
            lastSuccessfulInventoryUtc,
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
            new UsageSummary(0, unpricedTokens, 0, unpricedTokens, 0, 0, 0, unpricedTokens, unpricedTokens, cost ?? CostBreakdown.PricedZero, 0, 0, 0, 0),
            byModel?.ToImmutableArray() ?? ImmutableArray<ModelUsageSummary>.Empty,
            byRole?.ToImmutableArray() ?? ImmutableArray<RoleUsageRow>.Empty,
            new QueryFacets(
                (modelOptions ?? byModel?.Select(row => row.Model).ToArray() ?? [])
                    .Select(model => new ModelFacetOption(model, 0, 0)).ToImmutableArray(),
                (subjectOptions ?? []).Select(subject => new SubjectFacetOption(subject, 0, 0)).ToImmutableArray()),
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

    private sealed class DashboardClock(DateTimeOffset initial) : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = initial;
        public int TimersCreated { get; private set; }

        public override DateTimeOffset GetUtcNow() => UtcNow;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            TimersCreated++;
            return base.CreateTimer(callback, state, dueTime, period);
        }
    }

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

    private sealed class BufferedUiDispatcher : IUiDispatcher
    {
        private readonly Queue<Action> _pending = [];

        public int Count => _pending.Count;
        public bool IsBuffering { get; set; }

        public bool TryEnqueue(Action action)
        {
            if (IsBuffering) _pending.Enqueue(action);
            else action();
            return true;
        }

        public void Drain()
        {
            IsBuffering = false;
            while (_pending.TryDequeue(out var action)) action();
        }
    }

    private sealed class FakeUsageDashboardService : IUsageDashboardService
    {
        private readonly Queue<Task<DashboardSnapshot>> _queryTasks = [];

        public FakeUsageDashboardService(DashboardSnapshot initialSnapshot)
        {
            EnqueueQuerySnapshot(initialSnapshot);
        }

        public event EventHandler<DashboardApplicationStatus>? StatusChanged;
        public event EventHandler? UsageChanged;

        public List<DashboardQueryRequest> QueryRequests { get; } = [];
        public List<CancellationToken> QueryCancellationTokens { get; } = [];
        public Task StartupTask { get; init; } = Task.CompletedTask;
        public bool StartRequested { get; private set; }

        public TaskCompletionSource<DashboardQueryRequest> FirstRefreshStarted { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<DashboardQueryRequest> SecondRefreshStarted { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<DashboardQueryRequest> ThirdRefreshStarted { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public void EnqueueQuerySnapshot(DashboardSnapshot snapshot) =>
            EnqueueQueryTask(Task.FromResult(snapshot));

        public void EnqueueQueryTask(Task<DashboardSnapshot> snapshot) =>
            _queryTasks.Enqueue(snapshot);

        public void RaiseUsageChanged() => UsageChanged?.Invoke(this, EventArgs.Empty);

        public void RaiseStatusChanged(DashboardSnapshot snapshot) =>
            StatusChanged?.Invoke(this, new(snapshot.Collector, snapshot.EfficiencyMode, snapshot.Collector.Message));

        public Task StartAsync(CancellationToken cancellationToken = default)
        {
            StartRequested = true;
            return StartupTask;
        }

        public Task<DashboardSnapshot> QueryAsync(
            DashboardQueryRequest request,
            CancellationToken cancellationToken = default)
        {
            QueryRequests.Add(request);
            QueryCancellationTokens.Add(cancellationToken);
            switch (QueryRequests.Count - 1)
            {
                case 1:
                    FirstRefreshStarted.TrySetResult(request);
                    break;
                case 2:
                    SecondRefreshStarted.TrySetResult(request);
                    break;
                case 3:
                    ThirdRefreshStarted.TrySetResult(request);
                    break;
            }
            return _queryTasks.Dequeue();
        }

        public Task<ProcessEfficiencyModeResult> SetProcessExecutionModeAsync(ProcessExecutionMode mode) =>
            Task.FromResult(new ProcessEfficiencyModeResult(mode, false, false, "Not attempted"));

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
