using System.Collections.Immutable;
using System.Globalization;

namespace CodexUsage.Domain;

public sealed record RolloutMetadata(
    string ConversationId,
    string RolloutId,
    string ParentThreadId,
    ThreadType ThreadType,
    string AgentRole,
    string AgentPath,
    string AgentNickname,
    bool IsRealtimeVoice,
    string ProjectName,
    string ThreadTitle,
    long LastActivityEpochMs)
{
    public bool IsMaintenance { get; init; }
    internal bool CollectsUsage => !IsRealtimeVoice && !IsMaintenance;
    public bool IsPaginatedContinuation { get; init; }
    public string? ThreadId { get; init; }
}

public sealed record MainThreadOption(
    string ConversationId,
    string ProjectName,
    string Title,
    DateTimeOffset LastActivityUtc);

public sealed record ParsedRolloutUsageEvent(
    string ConversationId,
    string RolloutId,
    string ParentThreadId,
    ThreadType ThreadType,
    string AgentRole,
    string AgentPath,
    string AgentNickname,
    string TimestampUtc,
    long TokenEventOrdinal,
    string TurnId,
    string Model,
    long InputTokens,
    long CachedInputTokens,
    long OutputTokens,
    long ReasoningOutputTokens,
    string CumulativeSnapshot,
    string DeterministicSignature,
    ServiceTier ServiceTier)
{
    public UsageEvent ToUsageEvent() => new(
        DateTimeOffset.Parse(TimestampUtc, CultureInfo.InvariantCulture),
        TokenEventOrdinal, ConversationId, RolloutId, ParentThreadId, ThreadType,
        AgentRole, AgentPath, AgentNickname, Model, InputTokens, CachedInputTokens, OutputTokens, ReasoningOutputTokens, ServiceTier);
}

public sealed record RolloutParseDiagnostics(
    int BlankLines,
    int SafeNullPaddingRecordsSkipped,
    int MalformedLines,
    int NonObjectLines,
    ImmutableArray<OversizedRecordDiagnostic> OversizedRecords,
    int InvalidTokenUsageLines,
    int DuplicateSnapshotsSkipped,
    int ZeroBreakdownSnapshotsSkipped,
    int InvalidTokenRelationshipsSkipped,
    int InvalidTimestampsSkipped,
    int InvalidPaginatedHistoryMetadata)
{
    public int SafeOpaqueOversizedRecordsSkipped => OversizedRecords.Count(value =>
        value.Disposition == OversizedRecordDisposition.SafeOpaqueSkipped);

    public bool HasUnsafeOversizedRecords => OversizedRecords.Any(value =>
        value.Disposition != OversizedRecordDisposition.SafeOpaqueSkipped);

    public bool HasInvalidPaginatedHistoryMetadata => InvalidPaginatedHistoryMetadata > 0;
}

public enum OversizedRecordDisposition
{
    SafeOpaqueSkipped,
    UnsafeCritical,
    UnsafeUnclassified,
    Malformed,
}

public enum OversizedRecordKind
{
    Unknown,
    SessionMetadata,
    TurnContext,
    InterAgentCommunicationMetadata,
    TokenCount,
    EventMessageContext,
    ResponseItemAgentMessage,
    ResponseItemOpaque,
    Compacted,
    ImageGenerationEnd,
    McpToolCallEnd,
    ItemCompleted,
}

public sealed record OversizedRecordDiagnostic(
    int StableLineNumber,
    int ByteLength,
    OversizedRecordDisposition Disposition,
    OversizedRecordKind Kind);

public enum ForkReplayStatus
{
    Inactive,
    AwaitingMainLiveTurn,
    Unproven,
    AwaitingTaskStarted,
    AwaitingTurnContext,
    AwaitingTrigger,
    AwaitingRecipient,
}

public sealed record RolloutForkReplayState(
    ForkReplayStatus Status,
    long? ForkBoundaryEpochMilliseconds = null,
    string? TurnId = null,
    string? Model = null,
    ServiceTier? ServiceTier = null)
{
    public static RolloutForkReplayState Inactive { get; } = new(ForkReplayStatus.Inactive);
}

public sealed record RolloutParserState(
    bool HasMetadata,
    RolloutMetadata Metadata,
    ImmutableDictionary<string, string> TurnModels,
    string CurrentTurnId,
    bool CurrentTurnModelOverridden,
    string CurrentModel,
    RolloutForkReplayState ForkReplay,
    string? PreviousSnapshot,
    long NextTokenEventOrdinal,
    ImmutableSortedSet<string> UnresolvedTurnIds,
    ImmutableSortedSet<string> ProvisionalTurnIds,
    ServiceTier CurrentServiceTier,
    ImmutableDictionary<string, ServiceTier> TurnServiceTiers);

public sealed record RolloutChunkParseResult(
    RolloutMetadata Metadata,
    ImmutableArray<ParsedRolloutUsageEvent> Events,
    RolloutParseDiagnostics Diagnostics,
    RolloutParserState State,
    int StableLineCount,
    int StableByteLength,
    bool TrailingPartialLine);

public sealed record RolloutParseResult(
    RolloutMetadata Metadata,
    ImmutableArray<ParsedRolloutUsageEvent> Events,
    RolloutParseDiagnostics Diagnostics,
    int StableLineCount,
    bool TrailingPartialLine);

public sealed record CooperativeParseOptions(
    int MaxBytesPerSlice,
    int MaxRecordsPerSlice,
    TimeSpan MaxTimePerSlice,
    int MaximumRecordBytes,
    Func<CancellationToken, ValueTask> YieldControl);
