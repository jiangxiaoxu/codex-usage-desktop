using System.Collections.Immutable;
using CodexUsage.Domain;
using Xunit;

namespace CodexUsage.Domain.Tests;

public sealed class UsageAccountingTests
{
    private static readonly UsageEvent Event = new(
        new DateTimeOffset(2026, 7, 15, 1, 0, 0, TimeSpan.Zero),
        0, "conversation", "rollout", "", ThreadType.Main, "main", "/root", "",
        "gpt-5.6-sol", 1_000_000, 800_000, 100_000, 70_000, ServiceTier.Standard);

    private static readonly FilterSpec Filter = new(
        DateTimeOffset.Parse("2026-07-15T00:00:00.000Z"), DateTimeOffset.Parse("2026-07-16T00:00:00.000Z"), null, null);

    public static TheoryData<string, decimal, decimal, decimal, decimal, decimal?> ModelPrices => new()
    {
        { "gpt-6.3-astra", 8m, 0.4m, 40m, 2m, null },
        { "gpt-6.2-astra", 8m, 0.4m, 40m, 2m, 6m },
        { "gpt-6.2-sol", 2m, 0.1m, 10m, 2m, 6m },
        { "gpt-6.1-sol", 2m, 0.1m, 10m, 2.5m, 8m },
        { "gpt-6.1-terra", 1m, 0.05m, 5m, 2.5m, null },
        { "gpt-6-astra", 10m, 1m, 50m, 2.5m, 8m },
        { "gpt-6-sol", 2m, 0.2m, 10m, 2.5m, null },
        { "gpt-6-luna", 0.1m, 0.01m, 0.5m, 2.5m, null },
        { "gpt-5.6", 5m, 0.5m, 30m, 2.5m, null },
        { "gpt-5.6-sol", 5m, 0.5m, 30m, 2.5m, null },
        { "gpt-5.6-terra", 2m, 0.2m, 12m, 2.5m, null },
        { "gpt-5.6-luna", 0.2m, 0.02m, 1.2m, 2.5m, null },
        { "gpt-5.5", 5m, 0.5m, 30m, 2.5m, null },
        { "gpt-5.4", 2.5m, 0.25m, 15m, 2.5m, null },
        { "gpt-5.4-mini", 0.75m, 0.075m, 4.5m, 2.5m, null },
        { "gpt-5.4-nano", 0.2m, 0.02m, 1.25m, 2.5m, null },
    };

    [Theory]
    [MemberData(nameof(ModelPrices))]
    public void PricingUsesOnlyModelAndSpeedAcrossContextLengths(
        string model, decimal inputRate, decimal cachedRate, decimal outputRate, decimal fast, decimal? ultrafast)
    {
        foreach (var input in new[] { 100_000, 271_999, 272_000, 272_001, 1_000_000 })
        {
            var usage = Event with { Model = model, InputTokens = input, CachedInputTokens = 80_000 };
            var uncached = (input - 80_000) * inputRate / 1_000_000m;
            var cached = 0.08m * cachedRate;
            var baseline = uncached + cached + 0.1m * outputRate;
            foreach (var (tier, multiplier) in new (ServiceTier, decimal?)[]
            {
                (ServiceTier.Standard, 1m),
                (ServiceTier.Unknown, 1m),
                (ServiceTier.Fast, fast),
                (ServiceTier.Ultrafast, ultrafast),
            })
            {
                var entry = usage with { ServiceTier = tier };
                var cost = UsageAccounting.CostFor(entry);
                if (multiplier is not { } factor)
                {
                    Assert.Equal(CostBreakdown.UnpricedZero, cost);
                    Assert.Equal(input + usage.OutputTokens, UsageAccounting.Summarize([entry]).UnpricedTokens);
                    continue;
                }

                Assert.True(cost.Priced);
                Assert.Equal(uncached * factor, cost.UncachedInput);
                Assert.Equal(cached * factor, cost.CachedInput);
                Assert.Equal(0.07m * outputRate * factor, cost.ReasoningOutput);
                Assert.Equal(0.03m * outputRate * factor, cost.OtherOutput);
                Assert.Equal(baseline, cost.BaselineTotal);
                Assert.Equal(baseline * factor, cost.Total);
                Assert.Equal(baseline * (factor - 1m), cost.FastModePremium);
                Assert.Equal(factor, cost.FastModeCostMultiplier);
            }
        }
    }

    [Fact]
    public void SummaryTracksConfiguredFastAndUnknownUsageIncludingUnpricedModels()
    {
        var summary = UsageAccounting.Summarize(
        [
            Event,
            Event with { InputTokens = 272_000, CachedInputTokens = 0, ServiceTier = ServiceTier.Fast },
            Event with { ServiceTier = ServiceTier.Unknown },
            Event with { Model = "o3", ServiceTier = ServiceTier.Fast },
            Event with { Model = "unknown", ServiceTier = ServiceTier.Unknown },
        ]);

        Assert.Equal(5, summary.Calls);
        Assert.Equal(4_772_000, summary.CanonicalTotalTokens);
        Assert.Equal(2, summary.FastCalls);
        Assert.Equal(1_472_000, summary.FastTokens);
        Assert.Equal(2, summary.UnknownServiceTierCalls);
        Assert.Equal(2_200_000, summary.UnknownServiceTierTokens);
        Assert.Equal(2_200_000, summary.UnpricedTokens);
        Assert.Equal(13.16m, summary.Cost.BaselineTotal);
        Assert.Equal(6.54m, summary.Cost.FastModePremium);
        Assert.Equal(19.7m, summary.Cost.Total);
        Assert.Equal(19.7m / 13.16m, summary.Cost.FastModeCostMultiplier);
        Assert.Equal(CostBreakdown.UnpricedZero, UsageAccounting.CostFor(Event with { Model = "o3", ServiceTier = ServiceTier.Fast }));
        Assert.Equal(UsageAccounting.CostFor(Event), UsageAccounting.CostFor(Event with { ServiceTier = ServiceTier.Unknown }));
    }

    [Fact]
    public void MixedTiersChargeSpeedPremiumsOnlyForSupportedModels()
    {
        var astra = Event with { Model = "gpt-6-astra", ServiceTier = ServiceTier.Ultrafast };
        var summary = UsageAccounting.Summarize([astra, Event with { ServiceTier = ServiceTier.Fast }, Event,
            Event with { ServiceTier = ServiceTier.Ultrafast }]);

        Assert.Equal(77.8m, summary.Cost.Total);
        Assert.Equal(1_100_000, summary.UnpricedTokens);
        Assert.Equal(3, summary.FastCalls);
        Assert.Equal(3_300_000, summary.FastTokens);
        Assert.Equal(16.6m, summary.Cost.BaselineTotal);
        Assert.Equal(61.2m, summary.Cost.FastModePremium);
        Assert.Equal(77.8m / 16.6m, summary.Cost.FastModeCostMultiplier);
    }

    [Fact]
    public void SummaryAggregatesMixedRequestsWithoutPricingOthersOrUnknownAttribution()
    {
        var shortRequest = Event with { InputTokens = 272_000, CachedInputTokens = 0 };
        var mixed = UsageAccounting.Summarize(
        [
            Event,
            shortRequest,
            Event with { Model = "o3" },
            Event with { Model = "unknown" },
        ]);
        var zeroBaseline = UsageAccounting.Summarize(
        [
            Event with { Model = "o3" },
            Event with { Model = "unknown" },
        ]);

        Assert.Equal(8.76m, mixed.Cost.BaselineTotal);
        Assert.Equal(8.76m, mixed.Cost.Total);
        Assert.Equal(1m, mixed.Cost.FastModeCostMultiplier);
        Assert.Equal(2_200_000, mixed.UnpricedTokens);
        Assert.Equal(0m, zeroBaseline.Cost.BaselineTotal);
        Assert.Equal(0m, zeroBaseline.Cost.Total);
        Assert.Null(zeroBaseline.Cost.FastModeCostMultiplier);
        Assert.Equal(2_200_000, zeroBaseline.UnpricedTokens);
    }

    [Theory]
    [InlineData("gpt-5.4-mini", "gpt-5.4-mini")]
    [InlineData("gpt-5.5", "gpt-5.5")]
    [InlineData("gpt-5.6-preview", "gpt-5.6-preview")]
    [InlineData("gpt-6-astra", "gpt-6-astra")]
    [InlineData("gpt-6-astra-preview", "gpt-6-astra-preview")]
    [InlineData("gpt-6-sol", "gpt-6-sol")]
    [InlineData("gpt-6-luna", "gpt-6-luna")]
    [InlineData("gpt-6-sol-preview", "gpt-6-sol-preview")]
    [InlineData("gpt-6.1-sol", "gpt-6.1-sol")]
    [InlineData("gpt-6.1-sol-preview", "gpt-6.1-sol-preview")]
    [InlineData("gpt-6.1-terra", "gpt-6.1-terra")]
    [InlineData("gpt-6.1-terra-preview", "gpt-6.1-terra-preview")]
    [InlineData("gpt-6.2-astra", "gpt-6.2-astra")]
    [InlineData("gpt-6.2-sol", "gpt-6.2-sol")]
    [InlineData("gpt-6.2-astra-preview", "gpt-6.2-astra-preview")]
    [InlineData("gpt-6.3-astra", "gpt-6.3-astra")]
    [InlineData("gpt-reserve", "gpt-reserve")]
    [InlineData("gpt-7.1-new", "gpt-7.1-new")]
    [InlineData("gpt-", "Others")]
    [InlineData("gpt-6.3-astra\n", "Others")]
    [InlineData("gpt-6/sol", "Others")]
    [InlineData("GPT-6.1-sol", "Others")]
    [InlineData("codex-auto-review-preview", "Others")]
    [InlineData("unknown", "Unknown attribution")]
    [InlineData("Unknown", "Others")]
    [InlineData("GPT-5.6-sol", "Others")]
    public void ModelCategorySeparatesGptIdsAndPreservesUnknownAttribution(string model, string expected) =>
        Assert.Equal(expected, UsageAccounting.ModelCategory(model));

    [Theory]
    [InlineData("gpt-6.1-terracotta")]
    [InlineData("gpt-6.1-solstice")]
    [InlineData("gpt-6.1-astra")]
    [InlineData("gpt-5.60-preview")]
    [InlineData("gpt-6.3-astra-2026-12-12")]
    [InlineData("gpt-6.2-sol-preview")]
    [InlineData("gpt-6.2-luna")]
    [InlineData("gpt-reserve")]
    [InlineData("gpt-7.1-new")]
    public void UnlistedGptIdsCanBeFilteredWithoutGuessingTheirPrice(string model)
    {
        var unlisted = Event with { Model = model, ServiceTier = ServiceTier.Fast };
        var result = UsageAccounting.Query(
            [Event, unlisted, Event with { Model = "unknown" }, Event with { Model = "o3" }],
            ScanDiagnostics.Empty, Filter with { Models = [model] });

        Assert.Equal(CostBreakdown.UnpricedZero, UsageAccounting.CostFor(unlisted));
        Assert.Equal(model, Assert.Single(result.ByModel).Model);
        Assert.Equal(1, result.Summary.Calls);
        Assert.Equal(1_100_000, result.Summary.UnpricedTokens);
        Assert.Equal(0, result.Summary.Cost.Total);
        Assert.Equal(4, result.Facets.Models.Length);
    }

    [Fact]
    public void OthersUnknownAndUnsupportedVariantsAreUnpriced()
    {
        var other = Event with { Model = "o3" };
        var unknown = Event with { Model = "unknown" };
        var variant = Event with { Model = "gpt-5.6-preview" };
        Assert.False(UsageAccounting.CostFor(other).Priced);
        Assert.Equal(CostBreakdown.UnpricedZero, UsageAccounting.CostFor(Event with { Model = "codex-auto-review-preview" }));
        Assert.False(UsageAccounting.CostFor(unknown).Priced);
        Assert.False(UsageAccounting.CostFor(variant).Priced);
        Assert.Equal(3_300_000, UsageAccounting.Summarize([other, unknown, variant]).UnpricedTokens);

        Assert.False(UsageAccounting.CostFor(Event with { Model = "gpt-6-astra-preview" }).Priced);
        Assert.False(UsageAccounting.CostFor(Event with { Model = "gpt-6-sol-preview" }).Priced);
        Assert.False(UsageAccounting.CostFor(Event with { Model = "gpt-6.1-sol-preview" }).Priced);
        Assert.False(UsageAccounting.CostFor(Event with { Model = "gpt-6.1-terra-preview" }).Priced);
        Assert.False(UsageAccounting.CostFor(Event with { Model = "gpt-6.2-astra-preview" }).Priced);
    }

    [Theory]
    [InlineData("codex-auto-review", ThreadType.Subagent, "unknown")]
    [InlineData("codex-auto-review", ThreadType.Main, "main")]
    [InlineData("gpt-6.2-astra", ThreadType.GuardianReview, "guardian")]
    [InlineData("gpt-6.3-astra", ThreadType.Subagent, "guardian")]
    [InlineData("unknown", ThreadType.GuardianReview, "unknown")]
    public void ApprovalAndGuardianAreExcludedBeforeAccountingAndFacetsAtEverySpeed(string model, ThreadType threadType, string role)
    {
        var events = Enum.GetValues<ServiceTier>()
            .Select(tier => Event with { Model = model, ThreadType = threadType, AgentRole = role, ServiceTier = tier })
            .ToArray();
        Assert.All(events, item => Assert.Equal(CostBreakdown.PricedZero, UsageAccounting.CostFor(item)));
        var empty = UsageAccounting.Summarize([]);
        Assert.Equal(empty, UsageAccounting.Summarize(events));
        var query = UsageAccounting.Query(events, ScanDiagnostics.Empty, Filter);
        Assert.Equal(empty, query.Summary);
        Assert.Empty(query.ByModel);
        Assert.Empty(query.ByRole);
        Assert.Empty(query.Facets.Models);
        Assert.Empty(query.Facets.Subjects);
    }

    [Fact]
    public void GuardianUsageDoesNotChangeThePriceOfRegularReviewsOnTheSameModel()
    {
        var reviewer = Event with { Model = "gpt-6.2-sol", ThreadType = ThreadType.Subagent, AgentRole = "reviewer" };
        var guardian = reviewer with { RolloutId = "guardian", AgentRole = "guardian", ServiceTier = ServiceTier.Ultrafast };
        var result = UsageAccounting.Query([reviewer, guardian], ScanDiagnostics.Empty, Filter);
        var expected = UsageAccounting.CostFor(reviewer);
        Assert.True(expected.Total > 0);
        Assert.Equal(expected, result.Summary.Cost);
        Assert.Equal(1_100_000, result.Summary.CanonicalTotalTokens);
        Assert.Equal(0, result.Summary.UnpricedTokens);
        Assert.Equal(expected, Assert.Single(result.ByModel).Summary.Cost);
        Assert.Equal(expected.Total, Assert.Single(result.Facets.Models).TotalCost);
        Assert.Equal("reviewer", Assert.Single(result.Facets.Subjects).Subject.AgentRole);
        Assert.Equal("reviewer", Assert.Single(result.ByRole).AgentRole);
    }

    [Fact]
    public void FiltersDistinguishNullFromEmptyAndNormalizeOnlyMainRoles()
    {
        var events = new[]
        {
            Event,
            Event with { RolloutId = "worker", ThreadType = ThreadType.Subagent, AgentRole = "worker", Model = "gpt-5.6-terra" },
            Event with { RolloutId = "main-worker", ThreadType = ThreadType.Main, AgentRole = "worker", Model = "gpt-5.6-terra" },
            Event with { RolloutId = "sub-main", ThreadType = ThreadType.Subagent, AgentRole = "main", Model = "gpt-5.6-luna" },
        };
        Assert.Equal(4, UsageAccounting.Query(events, ScanDiagnostics.Empty, Filter).Summary.Calls);
        Assert.Equal(0, UsageAccounting.Query(events, ScanDiagnostics.Empty, Filter with { Models = ImmutableArray<string>.Empty }).Summary.Calls);
        Assert.Equal(0, UsageAccounting.Query(events, ScanDiagnostics.Empty, Filter with { Subjects = ImmutableArray<SubjectFilter>.Empty }).Summary.Calls);
        var selected = Filter with
        {
            Subjects = [new(ThreadType.Main, "root"), new(ThreadType.Subagent, "worker")],
        };
        Assert.Equal(3, UsageAccounting.Query(events, ScanDiagnostics.Empty, selected).Summary.Calls);
        Assert.Equal("root", UsageAccounting.NormalizedAgentRole(ThreadType.Main, "worker"));
        Assert.Equal("main", UsageAccounting.NormalizedAgentRole(ThreadType.Subagent, "main"));
    }

    [Fact]
    public void RoleRowsCountDistinctSelectedThreadIdentifiers()
    {
        var events = new[]
        {
            Event with { ConversationId = "main-conversation", RolloutId = "main-rollout-1" },
            Event with { ConversationId = "main-conversation", RolloutId = "main-rollout-2" },
            Event with { ConversationId = "filtered-main", RolloutId = "main-rollout-3", Model = "gpt-5.6-terra" },
            Event with { ConversationId = "parent", RolloutId = "child-a", ThreadType = ThreadType.Subagent, AgentRole = "worker" },
            Event with { ConversationId = "parent", RolloutId = "child-a", ThreadType = ThreadType.Subagent, AgentRole = "worker" },
            Event with { ConversationId = "parent", RolloutId = "child-b", ThreadType = ThreadType.Subagent, AgentRole = "worker" },
            Event with { ConversationId = "parent", RolloutId = "unknown-child", ThreadType = ThreadType.Unknown, AgentRole = "unknown" },
            Event with { ConversationId = "parent", RolloutId = "unknown-child", ThreadType = ThreadType.Unknown, AgentRole = "unknown" },
        };

        var result = UsageAccounting.Query(events, ScanDiagnostics.Empty, Filter with { Models = ["gpt-5.6-sol"] });
        var main = Assert.Single(result.ByRole.Where(row => row.ThreadType == ThreadType.Main));
        var worker = Assert.Single(result.ByRole.Where(row => row.ThreadType == ThreadType.Subagent && row.AgentRole == "worker"));
        var unknown = Assert.Single(result.ByRole.Where(row => row.ThreadType == ThreadType.Unknown));

        Assert.Equal(1, main.ThreadCount);
        Assert.Equal(2, main.Summary.Calls);
        Assert.Equal(2, worker.ThreadCount);
        Assert.Equal(3, worker.Summary.Calls);
        Assert.Equal(1, unknown.ThreadCount);
        Assert.Equal(2, unknown.Summary.Calls);
    }

    [Theory]
    [InlineData("gpt-5.6-sol")]
    [InlineData("gpt-6.1-sol")]
    public void FacetsUseOnlyDateRangeAndIgnoreActiveSelections(string selectedModel)
    {
        var events = new[]
        {
            Event with { Model = selectedModel },
            Event with { RolloutId = "other", Model = "o3" },
            Event with { RolloutId = "auto-review", Model = "codex-auto-review" },
            Event with { RolloutId = "unknown", Model = "unknown" },
            Event with { RolloutId = "outside", TimestampUtc = Filter.EndUtc, Model = "gpt-5.4" },
        };
        var result = UsageAccounting.Query(events, ScanDiagnostics.Empty, Filter with { Models = [selectedModel] });
        Assert.Equal(selectedModel, Assert.Single(result.ByModel).Model);
        Assert.Equal(3, result.Facets.Models.Length);
        Assert.DoesNotContain(result.Facets.Models, value => value.Model == "gpt-5.4");
        Assert.Contains(result.Facets.Models, value =>
            value.Model == "Others" && value.CanonicalTotalTokens == 1_100_000 && value.TotalCost == 0);
        Assert.DoesNotContain(result.Facets.Models, value => value.Model == "codex-auto-review");
        Assert.Contains(result.Facets.Models, value => value.Model == "Unknown attribution");

        var othersOnly = UsageAccounting.Query(
            events,
            ScanDiagnostics.Empty,
            Filter with { Models = ["Others"] });
        Assert.Single(othersOnly.ByModel);
        Assert.Equal("Others", othersOnly.ByModel[0].Model);
        Assert.Equal(1_100_000, othersOnly.Summary.CanonicalTotalTokens);
        Assert.Equal(0, othersOnly.Summary.Cost.Total);
        Assert.Equal(1_100_000, othersOnly.Summary.UnpricedTokens);
        var approvals = UsageAccounting.Query(events, ScanDiagnostics.Empty, Filter with { Models = ["codex-auto-review"] });
        Assert.Empty(approvals.ByModel);
        Assert.Equal(UsageAccounting.Summarize([]), approvals.Summary);
    }

    [Fact]
    public void GroupedQueryCombinesContextLengthsAndPreservesPricingFacetsAndFilteredThreadCounts()
    {
        var shortFast = Event with
        {
            InputTokens = 272_000,
            CachedInputTokens = 80_000,
            ServiceTier = ServiceTier.Fast,
        };
        var longFast = shortFast with { InputTokens = 272_001 };
        var longStandard = longFast with { RolloutId = "main-copy", AgentRole = "main-copy", ServiceTier = ServiceTier.Standard };
        var unknownTier = Event with
        {
            ThreadType = ThreadType.Subagent,
            RolloutId = "child",
            AgentRole = "worker",
            ServiceTier = ServiceTier.Unknown,
        };
        var unsupportedTier = unknownTier with { ServiceTier = ServiceTier.Ultrafast };
        var otherModel = unknownTier with { RolloutId = "other-child", Model = "o3", ServiceTier = ServiceTier.Standard };
        var otherModelVariant = otherModel with { Model = "codex-auto-review" };
        var unknownModel = otherModel with { RolloutId = "explorer", AgentRole = "explorer", Model = "unknown" };
        var outsideScope = Event with { TimestampUtc = Filter.EndUtc, Model = "gpt-5.5" };
        var events = new[]
        {
            shortFast, shortFast, longFast, longStandard, unknownTier, unknownTier, unsupportedTier,
            otherModel, otherModelVariant, unknownModel, outsideScope,
        };
        UsageBucket[] buckets =
        [
            new("gpt-5.6-sol", ServiceTier.Fast, 3, 816_001, 240_000, 300_000, 210_000, ThreadType.Main, "main", "conversation"),
            new("gpt-5.6-sol", ServiceTier.Standard, 1, 272_001, 80_000, 100_000, 70_000, ThreadType.Main, "main-copy", "conversation"),
            new("gpt-5.6-sol", ServiceTier.Unknown, 2, 2_000_000, 1_600_000, 200_000, 140_000, ThreadType.Subagent, "worker", "child"),
            UsageBucket.FromEvent(unsupportedTier),
            UsageBucket.FromEvent(otherModel),
            UsageBucket.FromEvent(otherModelVariant),
            UsageBucket.FromEvent(unknownModel),
        ];
        var diagnostics = new ScanDiagnostics(4, 3, 2, 1, 0);
        var selectedModel = Filter with { Models = ["gpt-5.6-sol"] };
        var selectedRoot = selectedModel with { Subjects = [new(ThreadType.Main, "root")] };

        foreach (var filter in new[] { Filter, selectedModel, selectedRoot, selectedRoot with { Subjects = [] } })
        {
            var raw = UsageAccounting.Query(events, diagnostics, filter);
            var grouped = UsageAccounting.QueryBuckets(buckets, diagnostics, filter.Models, filter.Subjects);

            Assert.Equal(raw.Summary, grouped.Summary);
            Assert.Equal(raw.ByModel.AsEnumerable(), grouped.ByModel.AsEnumerable());
            Assert.Equal(raw.ByRole.AsEnumerable(), grouped.ByRole.AsEnumerable());
            Assert.Equal(raw.Facets.Models.AsEnumerable(), grouped.Facets.Models.AsEnumerable());
            Assert.Equal(raw.Facets.Subjects.AsEnumerable(), grouped.Facets.Subjects.AsEnumerable());
            Assert.Equal(diagnostics, grouped.Diagnostics);
        }

        var selected = UsageAccounting.QueryBuckets(buckets, diagnostics, selectedModel.Models, selectedModel.Subjects);
        var root = Assert.Single(selected.ByRole, row => row.ThreadType == ThreadType.Main);
        Assert.Equal(1, root.ThreadCount);
        Assert.Equal(4, root.Summary.Calls);
        Assert.Equal(34.0000175m, root.Summary.Cost.Total);
        var worker = Assert.Single(selected.ByRole, row => row.AgentRole == "worker");
        Assert.Equal(1, worker.ThreadCount);
        Assert.Equal(4, selected.Summary.FastCalls);
        Assert.Equal(2, selected.Summary.UnknownServiceTierCalls);
        Assert.Equal(1_100_000, selected.Summary.UnpricedTokens);
        Assert.Contains(selected.Facets.Models, facet => facet.Model == "Others" && facet.CanonicalTotalTokens == 1_100_000);
        Assert.DoesNotContain(selected.Facets.Models, facet => facet.Model == "codex-auto-review");
        Assert.Contains(selected.Facets.Models, facet => facet.Model == "Unknown attribution");
        Assert.Contains(selected.Facets.Subjects, facet => facet.Subject.AgentRole == "explorer");
    }

    [Fact]
    public void GroupedQueryChecksCallCountsAndTokenTotalsForOverflow()
    {
        var bucket = new UsageBucket("unknown", ServiceTier.Unknown, int.MaxValue, 0, 0, 0, 0, ThreadType.Main, "root", "thread");

        Assert.Throws<OverflowException>(() => UsageAccounting.QueryBuckets(
            [bucket, bucket with { Calls = 1 }], ScanDiagnostics.Empty, null, null));
        Assert.Throws<OverflowException>(() => UsageAccounting.QueryBuckets(
            [bucket with { Calls = 1, InputTokens = long.MaxValue, OutputTokens = 1 }], ScanDiagnostics.Empty, null, null));
    }
}
