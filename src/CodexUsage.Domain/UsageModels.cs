using System.Collections.Immutable;

namespace CodexUsage.Domain;

public enum ThreadType
{
    Main,
    Subagent,
    GuardianReview,
    Unknown,
}

public enum ServiceTier
{
    Unknown,
    Standard,
    Fast,
    Ultrafast,
}

public sealed record SubjectFilter(ThreadType ThreadType, string AgentRole);

public sealed record UsageEvent(
    DateTimeOffset TimestampUtc,
    long TokenEventOrdinal,
    string ConversationId,
    string RolloutId,
    string ParentThreadId,
    ThreadType ThreadType,
    string AgentRole,
    string AgentPath,
    string AgentNickname,
    string Model,
    long InputTokens,
    long CachedInputTokens,
    long OutputTokens,
    long ReasoningOutputTokens,
    ServiceTier ServiceTier);

// A bucket shares the raw model, tier, and per-call long-context threshold outcome.
// ThreadId is the conversation ID for main sessions and the rollout ID for other threads.
public readonly record struct UsageBucket(
    string ThreadId,
    ThreadType ThreadType,
    string AgentRole,
    string Model,
    ServiceTier ServiceTier,
    bool IsLongContext,
    int Calls,
    long InputTokens,
    long CachedInputTokens,
    long OutputTokens,
    long ReasoningOutputTokens);

public sealed record ScanDiagnostics(
    int FilesScanned,
    int MalformedLines,
    int DuplicateSnapshotsSkipped,
    int ZeroBreakdownSnapshotsSkipped,
    int InvalidTokenRelationshipsSkipped)
{
    public static ScanDiagnostics Empty { get; } = new(0, 0, 0, 0, 0);
}

public sealed record FilterSpec(
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc,
    ImmutableArray<string>? Models,
    ImmutableArray<SubjectFilter>? Subjects);

public sealed record CostBreakdown(
    decimal UncachedInput,
    decimal CachedInput,
    decimal ReasoningOutput,
    decimal OtherOutput,
    decimal Total,
    decimal BaselineTotal,
    decimal LongContextPremium,
    decimal FastModePremium,
    bool Priced)
{
    public decimal? ActualToBaselineMultiplier => BaselineTotal > 0 ? Total / BaselineTotal : null;
    public decimal? LongContextCostMultiplier => BaselineTotal > 0 ? (BaselineTotal + LongContextPremium) / BaselineTotal : null;
    public decimal? FastModeCostMultiplier => BaselineTotal + LongContextPremium > 0 ? Total / (BaselineTotal + LongContextPremium) : null;

    public static CostBreakdown PricedZero { get; } = new(0, 0, 0, 0, 0, 0, 0, 0, true);
    public static CostBreakdown UnpricedZero { get; } = new(0, 0, 0, 0, 0, 0, 0, 0, false);
}

public sealed record UsageSummary(
    int Calls,
    long InputTokens,
    long CachedInputTokens,
    long UncachedInputTokens,
    long OutputTokens,
    long ReasoningOutputTokens,
    long OtherOutputTokens,
    long CanonicalTotalTokens,
    long UnpricedTokens,
    CostBreakdown Cost,
    int FastCalls,
    long FastTokens,
    int UnknownServiceTierCalls,
    long UnknownServiceTierTokens);

public sealed record GroupRow(ImmutableArray<string> Key, UsageSummary Summary);
public sealed record RoleUsageRow(ThreadType ThreadType, string AgentRole, int ThreadCount, UsageSummary Summary);
public sealed record ModelFacetOption(string Model, long CanonicalTotalTokens, decimal TotalCost);
public sealed record SubjectFacetOption(SubjectFilter Subject, long CanonicalTotalTokens, decimal TotalCost);
public sealed record QueryFacets(ImmutableArray<ModelFacetOption> Models, ImmutableArray<SubjectFacetOption> Subjects);
public sealed record QueryResult(
    UsageSummary Summary,
    ImmutableArray<GroupRow> ByModel,
    ImmutableArray<RoleUsageRow> ByRole,
    QueryFacets Facets,
    ScanDiagnostics Diagnostics);
