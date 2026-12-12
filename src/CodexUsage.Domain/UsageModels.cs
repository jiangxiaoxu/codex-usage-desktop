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

// Every event in a bucket shares the raw model, service tier and thread attribution.
// ThreadId is the conversation ID for main sessions and the rollout ID for other threads.
public readonly record struct UsageBucket(
    string Model,
    ServiceTier ServiceTier,
    int Calls,
    long InputTokens,
    long CachedInputTokens,
    long OutputTokens,
    long ReasoningOutputTokens,
    ThreadType ThreadType,
    string AgentRole,
    string ThreadId)
{
    public static UsageBucket FromEvent(UsageEvent value) => new(
        value.Model, value.ServiceTier, 1, value.InputTokens, value.CachedInputTokens,
        value.OutputTokens, value.ReasoningOutputTokens, value.ThreadType, value.AgentRole,
        value.ThreadType == ThreadType.Main ? value.ConversationId : value.RolloutId);
}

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
    decimal FastModePremium,
    bool Priced)
{
    public decimal? FastModeCostMultiplier => BaselineTotal > 0 ? Total / BaselineTotal : null;

    public static CostBreakdown PricedZero { get; } = new(0, 0, 0, 0, 0, 0, 0, true);
    public static CostBreakdown UnpricedZero { get; } = new(0, 0, 0, 0, 0, 0, 0, false);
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

public sealed record ModelUsageSummary(string Model, UsageSummary Summary);
public sealed record RoleUsageRow(ThreadType ThreadType, string AgentRole, int ThreadCount, UsageSummary Summary);
public sealed record ModelFacetOption(string Model, long CanonicalTotalTokens, decimal TotalCost);
public sealed record SubjectFacetOption(SubjectFilter Subject, long CanonicalTotalTokens, decimal TotalCost);
public sealed record QueryFacets(ImmutableArray<ModelFacetOption> Models, ImmutableArray<SubjectFacetOption> Subjects);
public sealed record QueryResult(
    UsageSummary Summary,
    ImmutableArray<ModelUsageSummary> ByModel,
    ImmutableArray<RoleUsageRow> ByRole,
    QueryFacets Facets,
    ScanDiagnostics Diagnostics);
