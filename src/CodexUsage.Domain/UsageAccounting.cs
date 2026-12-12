using System.Collections.Immutable;
using System.Text.RegularExpressions;

namespace CodexUsage.Domain;

public static partial class UsageAccounting
{
    public const decimal FastModeCostMultiplier = 2.5m;
    public const decimal UltrafastModeCostMultiplier = 8m;
    public const string OtherModelCategory = "Others";
    public const string UnknownAttributionCategory = "Unknown attribution";
    private const decimal Million = 1_000_000m;

    // Fixed USD per 1M tokens. Speed multipliers exclude promotions.
    private static readonly IReadOnlyDictionary<string, ModelRate> Rates = new Dictionary<string, ModelRate>(StringComparer.Ordinal)
    {
        ["gpt-6.3-astra"] = new(8m, 0.4m, 40m, Fast: 2m),
        ["gpt-6.2-astra"] = new(8m, 0.4m, 40m, Fast: 2m, Ultrafast: 6m),
        ["gpt-6.2-sol"] = new(2m, 0.1m, 10m, Fast: 2m, Ultrafast: 6m),
        ["gpt-6.1-sol"] = new(2m, 0.1m, 10m, Ultrafast: UltrafastModeCostMultiplier),
        ["gpt-6.1-terra"] = new(1m, 0.05m, 5m),
        ["gpt-6-astra"] = new(10m, 1m, 50m, Ultrafast: UltrafastModeCostMultiplier),
        ["gpt-6-sol"] = new(2m, 0.2m, 10m),
        ["gpt-6-luna"] = new(0.1m, 0.01m, 0.5m),
        // GPT-5.6 standard rates from the 2026-07-30 price-performance announcement.
        ["gpt-5.6"] = new(5m, 0.5m, 30m),
        ["gpt-5.6-sol"] = new(5m, 0.5m, 30m),
        ["gpt-5.6-terra"] = new(2m, 0.2m, 12m),
        ["gpt-5.6-luna"] = new(0.2m, 0.02m, 1.2m),
        ["gpt-5.5"] = new(5m, 0.5m, 30m),
        ["gpt-5.4"] = new(2.5m, 0.25m, 15m),
        ["gpt-5.4-mini"] = new(0.75m, 0.075m, 4.5m),
        ["gpt-5.4-nano"] = new(0.2m, 0.02m, 1.25m),
    };

    // A displayable model ID does not imply that a price is available.
    [GeneratedRegex(@"\Agpt-[a-z0-9]+(?:[.-][a-z0-9]+)*\z", RegexOptions.CultureInvariant)]
    private static partial Regex GptModelId();

    public static string ModelCategory(string sourceModel)
    {
        ArgumentNullException.ThrowIfNull(sourceModel);
        if (sourceModel == "unknown") return UnknownAttributionCategory;
        return GptModelId().IsMatch(sourceModel) ? sourceModel : OtherModelCategory;
    }

    // Older auto-review events may lack guardian attribution. A guardian can also use a priced GPT model.
    public static bool IsExcluded(in UsageBucket bucket) =>
        bucket.Model == "codex-auto-review" || bucket.ThreadType == ThreadType.GuardianReview || bucket.AgentRole == "guardian";

    public static string NormalizedAgentRole(ThreadType threadType, string observedRole) =>
        threadType == ThreadType.Main ? "root" : observedRole;

    public static CostBreakdown CostFor(UsageEvent usageEvent)
    {
        var bucket = UsageBucket.FromEvent(usageEvent);
        return IsExcluded(bucket) ? CostBreakdown.PricedZero : CostFor(bucket);
    }

    private static CostBreakdown CostFor(in UsageBucket bucket)
    {
        if (!Rates.TryGetValue(bucket.Model, out var rate))
            return CostBreakdown.UnpricedZero;

        decimal? speedMultiplier = bucket.ServiceTier switch
        {
            ServiceTier.Fast => rate.Fast,
            ServiceTier.Ultrafast => rate.Ultrafast,
            _ => 1m,
        };
        if (speedMultiplier is not { } fastMultiplier)
            return CostBreakdown.UnpricedZero;

        var baselineUncached = (bucket.InputTokens - bucket.CachedInputTokens) * rate.Input / Million;
        var baselineCached = bucket.CachedInputTokens * rate.CachedInput / Million;
        var baselineReasoning = bucket.ReasoningOutputTokens * rate.Output / Million;
        var baselineOther = (bucket.OutputTokens - bucket.ReasoningOutputTokens) * rate.Output / Million;
        var baselineTotal = baselineUncached + baselineCached + baselineReasoning + baselineOther;
        var uncached = baselineUncached * fastMultiplier;
        var cached = baselineCached * fastMultiplier;
        var reasoning = baselineReasoning * fastMultiplier;
        var other = baselineOther * fastMultiplier;
        var total = uncached + cached + reasoning + other;
        return new(uncached, cached, reasoning, other, total, baselineTotal, total - baselineTotal, true);
    }

    public static UsageSummary Summarize(IEnumerable<UsageEvent> events)
    {
        var summary = new SummaryAccumulator();
        foreach (var usageEvent in events)
        {
            var bucket = UsageBucket.FromEvent(usageEvent);
            if (IsExcluded(bucket)) continue;
            summary.Add(bucket, CostFor(bucket), checked(bucket.InputTokens + bucket.OutputTokens));
        }
        return summary.Build();
    }

    public static QueryResult Query(
        IEnumerable<UsageEvent> events,
        ScanDiagnostics diagnostics,
        FilterSpec filter,
        CancellationToken cancellationToken = default)
    {
        return QueryBuckets(DateScopedBuckets(), diagnostics, filter.Models, filter.Subjects, cancellationToken);

        IEnumerable<UsageBucket> DateScopedBuckets()
        {
            foreach (var usageEvent in events)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (usageEvent.TimestampUtc >= filter.StartUtc && usageEvent.TimestampUtc < filter.EndUtc)
                    yield return UsageBucket.FromEvent(usageEvent);
            }
        }
    }

    public static QueryResult QueryBuckets(
        IEnumerable<UsageBucket> buckets,
        ScanDiagnostics diagnostics,
        ImmutableArray<string>? models,
        ImmutableArray<SubjectFilter>? subjects,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var modelFilter = models?.ToHashSet(StringComparer.Ordinal);
        var subjectFilter = subjects?.Select(subject => (subject.ThreadType, subject.AgentRole)).ToHashSet();
        var summary = new SummaryAccumulator();
        var modelSummaries = new OrderedDictionary<string, SummaryAccumulator>(StringComparer.Ordinal);
        var roleSummaries = new OrderedDictionary<(ThreadType ThreadType, string AgentRole), (SummaryAccumulator Summary, HashSet<string> Threads)>();
        var modelFacets = new Dictionary<string, FacetAccumulator>(StringComparer.Ordinal);
        var subjectFacets = new Dictionary<(ThreadType ThreadType, string AgentRole), FacetAccumulator>();

        foreach (var bucket in buckets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsExcluded(bucket)) continue;

            var model = ModelCategory(bucket.Model);
            var subject = (bucket.ThreadType, AgentRole: NormalizedAgentRole(bucket.ThreadType, bucket.AgentRole));
            var cost = CostFor(bucket);
            var canonical = checked(bucket.InputTokens + bucket.OutputTokens);

            // Facet totals describe the date scope before model and subject filtering.
            if (!modelFacets.TryGetValue(model, out var modelFacet))
                modelFacets[model] = modelFacet = new();
            if (!subjectFacets.TryGetValue(subject, out var subjectFacet))
                subjectFacets[subject] = subjectFacet = new();
            modelFacet.Add(canonical, cost.Total);
            subjectFacet.Add(canonical, cost.Total);

            if (modelFilter is not null && !modelFilter.Contains(model)) continue;
            if (subjectFilter is not null && !subjectFilter.Contains(subject)) continue;

            if (!modelSummaries.TryGetValue(model, out var modelSummary))
                modelSummaries[model] = modelSummary = new();
            if (!roleSummaries.TryGetValue(subject, out var role))
                roleSummaries[subject] = role = (new(), new(StringComparer.Ordinal));
            summary.Add(bucket, cost, canonical);
            modelSummary.Add(bucket, cost, canonical);
            role.Summary.Add(bucket, cost, canonical);
            role.Threads.Add(bucket.ThreadId);
        }

        var result = new QueryResult(
            summary.Build(),
            modelSummaries.Select(value => new ModelUsageSummary(value.Key, value.Value.Build()))
                .OrderByDescending(value => value.Summary.Cost.Total).ToImmutableArray(),
            roleSummaries.Select(value => new RoleUsageRow(value.Key.ThreadType, value.Key.AgentRole,
                    value.Value.Threads.Count, value.Value.Summary.Build()))
                .OrderByDescending(value => value.Summary.Cost.Total).ToImmutableArray(),
            new(
                modelFacets.OrderBy(value => value.Key, StringComparer.Ordinal)
                    .Select(value => new ModelFacetOption(value.Key, value.Value.Tokens, value.Value.Cost)).ToImmutableArray(),
                subjectFacets.OrderBy(value => ThreadTypeText(value.Key.ThreadType), StringComparer.Ordinal)
                    .ThenBy(value => value.Key.AgentRole, StringComparer.Ordinal)
                    .Select(value => new SubjectFacetOption(new(value.Key.ThreadType, value.Key.AgentRole),
                        value.Value.Tokens, value.Value.Cost)).ToImmutableArray()),
            diagnostics);
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    public static string ThreadTypeText(ThreadType threadType) => threadType switch
    {
        ThreadType.Main => "main",
        ThreadType.Subagent => "subagent",
        ThreadType.GuardianReview => "guardian_review",
        _ => "unknown",
    };

    private sealed record ModelRate(
        decimal Input, decimal CachedInput, decimal Output, decimal Fast = FastModeCostMultiplier, decimal? Ultrafast = null);

    private sealed class FacetAccumulator
    {
        public long Tokens { get; private set; }
        public decimal Cost { get; private set; }

        public void Add(long tokens, decimal cost)
        {
            Tokens = checked(Tokens + tokens);
            Cost += cost;
        }
    }

    private sealed class SummaryAccumulator
    {
        private int _calls, _fastCalls, _unknownServiceTierCalls;
        private long _input, _cached, _output, _reasoning, _unpriced, _fastTokens, _unknownServiceTierTokens;
        private decimal _uncachedCost, _cachedCost, _reasoningCost, _otherCost, _totalCost, _baselineCost, _fastModePremium;

        public void Add(in UsageBucket bucket, CostBreakdown cost, long canonical)
        {
            checked
            {
                _calls += bucket.Calls;
                _input += bucket.InputTokens;
                _cached += bucket.CachedInputTokens;
                _output += bucket.OutputTokens;
                _reasoning += bucket.ReasoningOutputTokens;
                if (!cost.Priced) _unpriced += canonical;
                if (bucket.ServiceTier is ServiceTier.Fast or ServiceTier.Ultrafast)
                {
                    _fastCalls += bucket.Calls;
                    _fastTokens += canonical;
                }
                else if (bucket.ServiceTier == ServiceTier.Unknown)
                {
                    _unknownServiceTierCalls += bucket.Calls;
                    _unknownServiceTierTokens += canonical;
                }
            }
            _uncachedCost += cost.UncachedInput;
            _cachedCost += cost.CachedInput;
            _reasoningCost += cost.ReasoningOutput;
            _otherCost += cost.OtherOutput;
            _totalCost += cost.Total;
            _baselineCost += cost.BaselineTotal;
            _fastModePremium += cost.FastModePremium;
        }

        public UsageSummary Build() => new(
            _calls, _input, _cached, checked(_input - _cached), _output, _reasoning, checked(_output - _reasoning),
            checked(_input + _output), _unpriced,
            new(_uncachedCost, _cachedCost, _reasoningCost, _otherCost, _totalCost, _baselineCost, _fastModePremium, true),
            _fastCalls, _fastTokens, _unknownServiceTierCalls, _unknownServiceTierTokens);
    }
}
