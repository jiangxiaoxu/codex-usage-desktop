using System.Collections.Immutable;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using CodexUsage.Domain;
using Microsoft.Data.Sqlite;
using Xunit;

namespace CodexUsage.Infrastructure.Tests;

public sealed class UsageStoreTests
{
    private static readonly RolloutMetadata Metadata = new(
        "conversation-1", "rollout-1", string.Empty, ThreadType.Main,
        "main", "/root", string.Empty, false, "Codex", string.Empty, 0);

    [Theory]
    [InlineData(9)]
    [InlineData(10)]
    public void PreviousSchemaMigrationPreservesUsageAndAcceptsUltrafast(int schemaVersion)
    {
        using var temporary = new TemporaryDirectory();
        var databasePath = Path.Combine(temporary.Path, "usage.sqlite");
        using (var store = new UsageStore(databasePath))
            store.AppendEvents(Metadata, [Event(0, 1_000) with { ServiceTier = ServiceTier.Fast }], 1_000);
        using (var connection = Open(databasePath))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                CREATE TABLE usage_events_v9 (
                    rollout_id TEXT NOT NULL REFERENCES rollouts(rollout_id) ON DELETE CASCADE,
                    token_event_ordinal INTEGER NOT NULL,
                    timestamp_epoch_ms INTEGER NOT NULL, model TEXT NOT NULL,
                    input_tokens INTEGER NOT NULL, cached_input_tokens INTEGER NOT NULL,
                    output_tokens INTEGER NOT NULL, reasoning_output_tokens INTEGER NOT NULL,
                    event_signature TEXT NOT NULL,
                    service_tier TEXT NOT NULL CHECK(service_tier IN ('unknown', 'standard', 'fast')),
                    PRIMARY KEY (rollout_id, token_event_ordinal), UNIQUE (rollout_id, event_signature)
                ) WITHOUT ROWID, STRICT;
                INSERT INTO usage_events_v9 SELECT * FROM usage_events;
                DROP TABLE usage_events;
                ALTER TABLE usage_events_v9 RENAME TO usage_events;
                PRAGMA user_version = 9;
                """;
            command.ExecuteNonQuery();
            if (schemaVersion == 10)
            {
                command.CommandText = "CREATE TABLE model_activity_samples (id INTEGER); PRAGMA user_version = 10;";
                command.ExecuteNonQuery();
            }
        }
        using var migrated = new UsageStore(databasePath);
        Assert.Equal(ServiceTier.Fast, Assert.Single(migrated.QueryEvents(new(0, 2_000))).ServiceTier);
        migrated.AppendEvents(Metadata, [Event(1, 1_001) with { ServiceTier = ServiceTier.Ultrafast }], 1_001);
        Assert.Equal([ServiceTier.Fast, ServiceTier.Ultrafast], migrated.QueryEvents(new(0, 2_000)).Select(value => value.ServiceTier));
        using var reopened = new UsageStore(databasePath);
        Assert.Equal([ServiceTier.Fast, ServiceTier.Ultrafast], reopened.QueryEvents(new(0, 2_000)).Select(value => value.ServiceTier));
    }

    [Fact]
    public void SchemaV11MigrationAddsIndexesWithoutRebuildingUsageEvents()
    {
        using var temporary = new TemporaryDirectory();
        var databasePath = Path.Combine(temporary.Path, "usage.sqlite");
        using (var store = new UsageStore(databasePath))
            store.AppendEvents(Metadata, [Event(0, 1_000)], 1_000);
        using (var connection = Open(databasePath))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                DROP INDEX rollouts_main_conversation_activity_idx;
                DROP INDEX rollouts_realtime_voice_idx;
                DROP INDEX source_files_present_status_idx;
                DROP INDEX usage_events_dashboard_idx;
                DROP INDEX rollouts_activity_idx;
                CREATE INDEX usage_events_timestamp_idx ON usage_events(timestamp_epoch_ms);
                CREATE TRIGGER preserve_usage_trigger AFTER UPDATE ON usage_events BEGIN SELECT 1; END;
                PRAGMA user_version = 11;
                """;
            command.ExecuteNonQuery();
        }

        using var migrated = new UsageStore(databasePath);
        Assert.Equal(13, migrated.CurrentSchemaVersion);
        Assert.Single(migrated.QueryUsageBuckets(new(0, 2_000, null)));
        using var verified = Open(databasePath);
        Assert.Equal(1, ScalarLong(verified,
            "SELECT count(*) FROM sqlite_schema WHERE type = 'trigger' AND name = 'preserve_usage_trigger'"));
        Assert.Equal(3, ScalarLong(verified, """
            SELECT count(*) FROM sqlite_schema WHERE type = 'index' AND name IN (
                'rollouts_main_conversation_activity_idx', 'rollouts_realtime_voice_idx', 'source_files_present_status_idx')
            """));
    }

    [Fact]
    public void SchemaV10RollbackRemovesActivityAndPreservesPricedUsageAcrossReopen()
    {
        using var temporary = new TemporaryDirectory();
        var databasePath = Path.Combine(temporary.Path, "usage.sqlite");
        StoredUsageEvent baseline;
        using (var store = new UsageStore(databasePath))
        {
            store.AppendEvents(Metadata, [Event(0, 1_000) with { ServiceTier = ServiceTier.Fast }], 1_000);
            baseline = Assert.Single(store.QueryEvents(new(0, 2_000)));
        }
        using (var connection = Open(databasePath))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                CREATE TABLE model_activity_samples (
                    rollout_id TEXT NOT NULL REFERENCES rollouts(rollout_id) ON DELETE CASCADE,
                    activity_ordinal INTEGER NOT NULL CHECK (activity_ordinal >= 0),
                    timestamp_epoch_ms INTEGER NOT NULL CHECK (timestamp_epoch_ms >= 0),
                    thread_id TEXT NOT NULL, turn_id TEXT NOT NULL, item_id TEXT NOT NULL,
                    kind INTEGER NOT NULL CHECK (kind IN (0, 1)), model TEXT NOT NULL,
                    effort INTEGER NOT NULL CHECK (effort BETWEEN 0 AND 7),
                    service_tier TEXT NOT NULL CHECK (service_tier IN ('unknown', 'standard', 'fast')),
                    started_at_epoch_ms INTEGER NOT NULL CHECK (started_at_epoch_ms >= 0),
                    completed_at_epoch_ms INTEGER NOT NULL CHECK (completed_at_epoch_ms > started_at_epoch_ms),
                    raw_payload_bytes INTEGER NOT NULL CHECK (raw_payload_bytes > 0),
                    estimated_content_bytes INTEGER NOT NULL CHECK (estimated_content_bytes > 0),
                    estimator_revision INTEGER NOT NULL CHECK (estimator_revision > 0),
                    deterministic_signature TEXT NOT NULL,
                    PRIMARY KEY (rollout_id, activity_ordinal),
                    UNIQUE (rollout_id, thread_id, turn_id, kind, item_id)
                ) STRICT;
                CREATE INDEX model_activity_samples_time_idx ON model_activity_samples(timestamp_epoch_ms);
                INSERT INTO model_activity_samples VALUES (
                    'rollout-1', 0, 1000, 'thread-1', 'turn-1', 'item-1', 0, 'gpt-5.6-sol',
                    5, 'fast', 500, 1000, 2000, 850, 1, 'activity-signature');
                PRAGMA user_version = 10;
                """;
            command.ExecuteNonQuery();
        }
        using (var rolledBack = new UsageStore(databasePath))
        {
            Assert.Equal(13, rolledBack.CurrentSchemaVersion);
            var usage = Assert.Single(rolledBack.QueryEvents(new(0, 2_000)));
            Assert.Equal(baseline, usage);
            var cost = UsageAccounting.CostFor(new UsageEvent(
                usage.TimestampUtc, usage.TokenEventOrdinal, usage.ConversationId, usage.RolloutId,
                usage.ParentThreadId, usage.ThreadType, usage.AgentRole, usage.AgentPath, usage.AgentNickname,
                usage.Model, usage.InputTokens, usage.CachedInputTokens, usage.OutputTokens,
                usage.ReasoningOutputTokens, usage.ServiceTier));
            Assert.Equal(0.003275m, cost.Total);
        }
        using (var connection = Open(databasePath))
        {
            Assert.Equal(0, ScalarLong(connection,
                "SELECT count(*) FROM sqlite_schema WHERE name IN ('model_activity_samples', 'model_activity_samples_time_idx')"));
            Assert.Equal(0, ScalarLong(connection, "SELECT count(*) FROM pragma_foreign_key_check"));
        }
        using var reopened = new UsageStore(databasePath);
        Assert.Equal(13, reopened.CurrentSchemaVersion);
        Assert.Equal(baseline, Assert.Single(reopened.QueryEvents(new(0, 2_000))));
    }

    [Fact]
    public void SchemaV12AddsDashboardIndexesWithoutRewritingEventsOrInvalidatingCheckpoints()
    {
        using var temporary = new TemporaryDirectory();
        var databasePath = Path.Combine(temporary.Path, "usage.sqlite");
        var source = CanonicalSource("rollout-existing.jsonl");
        StoredUsageEvent original;
        RolloutCheckpointRecord checkpoint;
        using (var store = new UsageStore(databasePath))
        {
            store.ReplaceCanonicalRollout(new(Metadata,
                [Event(0, 1_000) with { Model = "gpt-6.2-sol", ServiceTier = ServiceTier.Ultrafast }],
                source, 2_000, null, Checkpoint(source, 1)));
            original = Assert.Single(store.QueryEvents(new(0, 2_000)));
            checkpoint = Assert.Single(store.ListRolloutCheckpoints());
        }
        using (var connection = Open(databasePath))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                DROP INDEX usage_events_dashboard_idx;
                DROP INDEX rollouts_activity_idx;
                CREATE INDEX usage_events_timestamp_idx ON usage_events(timestamp_epoch_ms);
                CREATE TRIGGER preserve_event_trigger AFTER INSERT ON usage_events BEGIN SELECT 1; END;
                PRAGMA user_version = 12;
                """;
            command.ExecuteNonQuery();
        }

        using var upgraded = new UsageStore(databasePath);
        Assert.Equal(13, upgraded.CurrentSchemaVersion);
        Assert.Equal(original, Assert.Single(upgraded.QueryEvents(new(0, 2_000))));
        Assert.Equal(checkpoint, Assert.Single(upgraded.ListRolloutCheckpoints()));
        var result = UsageAccounting.QueryBuckets(upgraded.QueryUsageBuckets(new(0, 2_000)), ScanDiagnostics.Empty, null, null);
        Assert.Equal(0.002772m, result.Summary.Cost.Total);
        using var verified = Open(databasePath);
        Assert.Equal(1, ScalarLong(verified, "SELECT COUNT(*) FROM sqlite_schema WHERE name = 'preserve_event_trigger'"));
        Assert.Equal(0, ScalarLong(verified, "SELECT COUNT(*) FROM sqlite_schema WHERE name = 'usage_events_timestamp_idx'"));
        Assert.Equal(3, ScalarLong(verified, """
            SELECT COUNT(*) FROM sqlite_schema WHERE type = 'index'
              AND name IN ('usage_events_dashboard_idx','rollouts_main_conversation_activity_idx','rollouts_activity_idx')
            """));
        Assert.Equal(0, ScalarLong(verified, "SELECT COUNT(*) FROM pragma_foreign_key_check"));
    }

    [Fact]
    public void EmptyDatabaseMigratesToExactSchemaV13AndRequiredPragmas()
    {
        using var temporary = new TemporaryDirectory();
        var databasePath = Path.Combine(temporary.Path, "usage.sqlite");
        using (var store = new UsageStore(databasePath))
        {
            Assert.Equal(13, store.CurrentSchemaVersion);
        }

        using var connection = Open(databasePath);
        Assert.Equal(13L, ScalarLong(connection, "PRAGMA user_version"));
        Assert.Equal(1L, ScalarLong(connection, "PRAGMA foreign_keys"));
        Assert.Equal("wal", ScalarString(connection, "PRAGMA journal_mode"));
        Assert.Equal(
            [
                "collector_diagnostics",
                "collector_runs",
                "collector_state",
                "rollout_checkpoints",
                "rollouts",
                "source_files",
                "usage_events",
            ],
            ReadStrings(connection, """
                SELECT name FROM sqlite_schema
                WHERE type = 'table' AND name NOT LIKE 'sqlite_%'
                ORDER BY name
                """));
        Assert.Contains("is_realtime_voice", ReadStrings(connection, "SELECT name FROM pragma_table_info('rollouts')"));
        Assert.Contains("thread_title", ReadStrings(connection, "SELECT name FROM pragma_table_info('rollouts')"));
        Assert.Contains("last_activity_epoch_ms", ReadStrings(connection, "SELECT name FROM pragma_table_info('rollouts')"));
        Assert.Contains("project_name", ReadStrings(connection, "SELECT name FROM pragma_table_info('rollouts')"));
        Assert.Equal(
            [
                "collector_diagnostics_run_idx",
                "rollout_checkpoints_rollout_idx",
                "rollouts_activity_idx",
                "rollouts_main_conversation_activity_idx",
                "rollouts_parent_thread_idx",
                "rollouts_realtime_voice_idx",
                "source_files_present_status_idx",
                "source_files_rollout_idx",
                "usage_events_dashboard_idx",
                "usage_events_model_timestamp_idx",
            ],
            ReadStrings(connection, """
                SELECT name FROM sqlite_schema
                WHERE type = 'index' AND name NOT LIKE 'sqlite_%'
                ORDER BY name
                """));
    }

    [Fact]
    public void SchemaV1MigrationAddsNeutralRealtimeVoiceAttribution()
    {
        using var temporary = new TemporaryDirectory();
        var databasePath = Path.Combine(temporary.Path, "usage.sqlite");
        using (var connection = Open(databasePath))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                CREATE TABLE rollouts (
                    rollout_id TEXT PRIMARY KEY,
                    conversation_id TEXT NOT NULL,
                    parent_thread_id TEXT NOT NULL,
                    thread_type TEXT NOT NULL,
                    agent_role TEXT NOT NULL,
                    agent_path TEXT NOT NULL,
                    agent_nickname TEXT NOT NULL,
                    canonical_source_path TEXT,
                    created_at_epoch_ms INTEGER NOT NULL,
                    updated_at_epoch_ms INTEGER NOT NULL
                ) STRICT;
                INSERT INTO rollouts VALUES (
                    'rollout-1', 'conversation-1', '', 'main', 'main', '/root', '', NULL, 1, 1
                );
                CREATE TABLE usage_events (
                    rollout_id TEXT NOT NULL, token_event_ordinal INTEGER NOT NULL,
                    timestamp_epoch_ms INTEGER NOT NULL, model TEXT NOT NULL,
                    input_tokens INTEGER NOT NULL, cached_input_tokens INTEGER NOT NULL,
                    output_tokens INTEGER NOT NULL, reasoning_output_tokens INTEGER NOT NULL,
                    event_signature TEXT NOT NULL,
                    PRIMARY KEY (rollout_id, token_event_ordinal)
                ) STRICT;
                CREATE TABLE source_files (
                    file_path TEXT PRIMARY KEY,
                    rollout_id TEXT REFERENCES rollouts(rollout_id) ON DELETE SET NULL,
                    size_bytes INTEGER NOT NULL CHECK (size_bytes >= 0),
                    modified_at_epoch_ms INTEGER NOT NULL CHECK (modified_at_epoch_ms >= 0),
                    byte_offset INTEGER NOT NULL CHECK (byte_offset >= 0 AND byte_offset <= size_bytes),
                    prefix_hash TEXT NOT NULL,
                    prefix_status TEXT NOT NULL CHECK (prefix_status IN ('unknown', 'matches', 'diverged')),
                    canonical_status TEXT NOT NULL CHECK (canonical_status IN ('candidate', 'canonical', 'conflict')),
                    is_present INTEGER NOT NULL CHECK (is_present IN (0, 1)),
                    last_scanned_at_epoch_ms INTEGER NOT NULL CHECK (last_scanned_at_epoch_ms >= 0),
                    last_error TEXT
                ) STRICT;
                PRAGMA user_version = 1;
                """;
            command.ExecuteNonQuery();
        }

        using var store = new UsageStore(databasePath);

        Assert.Equal(13, store.CurrentSchemaVersion);
        Assert.False(store.GetRolloutMetadata("rollout-1")!.IsRealtimeVoice);
    }

    [Fact]
    public void SchemaV3MigrationAddsPersistentNullPaddingCount()
    {
        using var temporary = new TemporaryDirectory();
        var databasePath = Path.Combine(temporary.Path, "usage.sqlite");
        using (var store = new UsageStore(databasePath))
        {
            Assert.Equal(13, store.CurrentSchemaVersion);
        }
        using (var connection = Open(databasePath))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                ALTER TABLE rollout_checkpoints DROP COLUMN safe_null_padding_records;
                PRAGMA user_version = 3;
                """;
            command.ExecuteNonQuery();
        }

        using var migrated = new UsageStore(databasePath);

        Assert.Equal(13, migrated.CurrentSchemaVersion);
        using var verified = Open(databasePath);
        Assert.Contains("safe_null_padding_records",
            ReadStrings(verified, "SELECT name FROM pragma_table_info('rollout_checkpoints')"));
    }

    [Fact]
    public void SchemaV5MigrationAddsProjectNameWithCodexFallback()
    {
        using var temporary = new TemporaryDirectory();
        var databasePath = Path.Combine(temporary.Path, "usage.sqlite");
        using (var store = new UsageStore(databasePath))
        {
            store.AppendEvents(Metadata, [], 1);
        }
        using (var connection = Open(databasePath))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                ALTER TABLE rollouts DROP COLUMN project_name;
                PRAGMA user_version = 5;
                """;
            command.ExecuteNonQuery();
        }

        using var migrated = new UsageStore(databasePath);

        Assert.Equal(13, migrated.CurrentSchemaVersion);
        Assert.Equal("Codex", migrated.GetRolloutMetadata("rollout-1")!.ProjectName);
    }

    [Fact]
    public void SchemaV6MigrationAddsRolloutParentThreadIndex()
    {
        using var temporary = new TemporaryDirectory();
        var databasePath = Path.Combine(temporary.Path, "usage.sqlite");
        using (var store = new UsageStore(databasePath))
        {
            store.AppendEvents(Metadata, [], 1);
        }
        using (var connection = Open(databasePath))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                DROP INDEX rollouts_parent_thread_idx;
                PRAGMA user_version = 6;
                """;
            command.ExecuteNonQuery();
        }

        using var migrated = new UsageStore(databasePath);

        Assert.Equal(13, migrated.CurrentSchemaVersion);
        using var verified = Open(databasePath);
        Assert.Contains("rollouts_parent_thread_idx", ReadStrings(verified, """
            SELECT name FROM sqlite_schema
            WHERE type = 'index' AND tbl_name = 'rollouts'
            """));
    }

    [Fact]
    public void SchemaV7MigrationRebuildsThreadTypeConstraintWithoutLosingUsage()
    {
        using var temporary = new TemporaryDirectory();
        var databasePath = Path.Combine(temporary.Path, "usage.sqlite");
        using (var store = new UsageStore(databasePath))
        {
            store.AppendEvents(Metadata, [Event(0, 1_000)], 1_000);
        }
        using (var connection = Open(databasePath))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                PRAGMA foreign_keys = OFF;
                CREATE TABLE rollouts_v7 (
                    rollout_id TEXT PRIMARY KEY,
                    conversation_id TEXT NOT NULL,
                    parent_thread_id TEXT NOT NULL,
                    thread_type TEXT NOT NULL CHECK (thread_type IN ('main', 'subagent', 'unknown')),
                    agent_role TEXT NOT NULL,
                    agent_path TEXT NOT NULL,
                    agent_nickname TEXT NOT NULL,
                    is_realtime_voice INTEGER NOT NULL CHECK (is_realtime_voice IN (0, 1)),
                    project_name TEXT NOT NULL,
                    thread_title TEXT NOT NULL,
                    last_activity_epoch_ms INTEGER NOT NULL CHECK (last_activity_epoch_ms >= 0),
                    canonical_source_path TEXT,
                    created_at_epoch_ms INTEGER NOT NULL CHECK (created_at_epoch_ms >= 0),
                    updated_at_epoch_ms INTEGER NOT NULL CHECK (updated_at_epoch_ms >= 0)
                ) STRICT;
                INSERT INTO rollouts_v7 SELECT * FROM rollouts;
                DROP TABLE rollouts;
                ALTER TABLE rollouts_v7 RENAME TO rollouts;
                CREATE INDEX rollouts_parent_thread_idx ON rollouts(parent_thread_id);
                PRAGMA user_version = 7;
                PRAGMA foreign_keys = ON;
                """;
            command.ExecuteNonQuery();
        }

        using var migrated = new UsageStore(databasePath);

        Assert.Equal(13, migrated.CurrentSchemaVersion);
        Assert.Single(migrated.QueryEvents(new UsageEventQuery(0, 2_000)));
        migrated.AppendEvents(Metadata with
        {
            RolloutId = "guardian-rollout",
            ThreadType = ThreadType.GuardianReview,
            AgentRole = "guardian",
        }, [], 1_000);
        Assert.Equal(ThreadType.GuardianReview, migrated.GetRolloutMetadata("guardian-rollout")!.ThreadType);
    }

    [Theory]
    [InlineData(ServiceTier.Unknown)]
    [InlineData(ServiceTier.Standard)]
    [InlineData(ServiceTier.Fast)]
    [InlineData(ServiceTier.Ultrafast)]
    public void ServiceTierPersistsWithoutChangingTokenIdentity(ServiceTier tier)
    {
        using var temporary = new TemporaryDirectory();
        var databasePath = Path.Combine(temporary.Path, "usage.sqlite");
        var usage = Event(0, 1_000) with { ServiceTier = tier };
        using (var store = new UsageStore(databasePath))
        {
            store.AppendEvents(Metadata, [usage], 1_000);
            var identity = Assert.Single(store.GetRolloutEventIdentities(Metadata.RolloutId));
            var semantic = Assert.Single(store.GetRolloutSemanticSignatures(Metadata.RolloutId));
            store.ReplaceCanonicalRollout(new ReplaceCanonicalRolloutInput(
                Metadata, [usage with { ServiceTier = ServiceTier.Fast }],
                CanonicalSource("canonical.jsonl"), 1_000, null));
            Assert.Equal(identity, Assert.Single(store.GetRolloutEventIdentities(Metadata.RolloutId)));
            if (tier != ServiceTier.Fast)
                Assert.NotEqual(semantic, Assert.Single(store.GetRolloutSemanticSignatures(Metadata.RolloutId)));
            store.ReplaceCanonicalRollout(new ReplaceCanonicalRolloutInput(
                Metadata, [usage], CanonicalSource("canonical.jsonl"), 1_000, null));
        }

        using var reopened = new UsageStore(databasePath);
        Assert.Equal(tier, Assert.Single(reopened.QueryEvents(new UsageEventQuery(0, 2_000))).ServiceTier);
        Assert.Throws<ArgumentOutOfRangeException>(() => reopened.AppendEvents(
            Metadata, [usage with { ServiceTier = (ServiceTier)99 }], 1_000));
    }

    [Fact]
    public void SchemaV8MigrationPreservesUsageWithUnknownTierAndRolloutTriggers()
    {
        using var temporary = new TemporaryDirectory();
        var databasePath = Path.Combine(temporary.Path, "usage.sqlite");
        using (var store = new UsageStore(databasePath))
            store.AppendEvents(Metadata, [Event(0, 1_000)], 1_000);
        using (var connection = Open(databasePath))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                DROP INDEX usage_events_dashboard_idx;
                ALTER TABLE usage_events DROP COLUMN service_tier;
                CREATE TRIGGER preserve_rollout_trigger AFTER UPDATE ON rollouts BEGIN SELECT 1; END;
                PRAGMA user_version = 8;
                """;
            command.ExecuteNonQuery();
        }

        using var migrated = new UsageStore(databasePath);
        Assert.Equal(13, migrated.CurrentSchemaVersion);
        var usage = Assert.Single(migrated.QueryEvents(new UsageEventQuery(0, 2_000)));
        Assert.Equal(ServiceTier.Unknown, usage.ServiceTier);
        Assert.Equal(100, usage.InputTokens);
        using var verified = Open(databasePath);
        Assert.Equal(1, ScalarLong(verified,
            "SELECT COUNT(*) FROM sqlite_schema WHERE type = 'trigger' AND name = 'preserve_rollout_trigger'"));
        Assert.Equal(0, ScalarLong(verified, "SELECT COUNT(*) FROM pragma_foreign_key_check"));
    }

    [Fact]
    public void DatabaseCannotBeCreatedInsideProtectedObservationDirectory()
    {
        using var temporary = new TemporaryDirectory();
        var codexHome = Path.Combine(temporary.Path, ".codex");
        var sessions = Path.Combine(codexHome, "sessions");
        Directory.CreateDirectory(sessions);
        var policy = ProtectedPathPolicy.ForCodexHome(codexHome);
        var databasePath = Path.Combine(sessions, "usage.sqlite");

        Assert.Throws<InvalidOperationException>(() =>
            new UsageStore(databasePath, protectedPathPolicy: policy));
        Assert.False(File.Exists(databasePath));
    }

    [Fact]
    public void AppendIsIdempotentAndOrdinalConflictRollsBackAtomically()
    {
        using var temporary = new TemporaryDirectory();
        using var store = new UsageStore(Path.Combine(temporary.Path, "usage.sqlite"));
        var events = new[] { Event(1, 2_000), Event(0, 1_000) };

        Assert.Equal(new AppendEventsResult(2, 0), store.AppendEvents(Metadata, events, 3_000));
        Assert.Equal(new AppendEventsResult(0, 2), store.AppendEvents(Metadata, events, 4_000));
        Assert.Throws<InvalidOperationException>(() => store.AppendEvents(
            Metadata,
            [Event(2, 3_000), Event(0, 1_000, "different")],
            5_000));

        Assert.Equal(["signature-0", "signature-1"], store.GetRolloutEventSignatures(Metadata.RolloutId));
        Assert.Equal(["[1000,100,20,30,10]", "[2000,101,20,30,10]"],
            store.GetRolloutEventIdentities(Metadata.RolloutId));
        Assert.Equal([0L, 1L], store.QueryEvents(new UsageEventQuery(0, 10_000))
            .Select(item => item.TokenEventOrdinal));
    }

    [Fact]
    public void AppendRolloutSourceRollsBackEventsMetadataAndSourceTogether()
    {
        using var temporary = new TemporaryDirectory();
        using var store = new UsageStore(Path.Combine(temporary.Path, "usage.sqlite"));
        var sourcePath = Path.Combine(temporary.Path, "rollout.jsonl");
        var initial = new AppendRolloutSourceInput(
            Metadata, [Event(0, 1_000, "original")], Source(sourcePath), 3_000);
        Assert.Equal(new AppendEventsResult(1, 0), store.AppendRolloutSource(initial));

        Assert.Throws<InvalidOperationException>(() => store.AppendRolloutSource(new AppendRolloutSourceInput(
            Metadata with { AgentRole = "must-roll-back" },
            [Event(1, 2_000), Event(0, 1_000, "conflict")],
            Source(sourcePath) with { ByteOffset = 900, LastScannedAtEpochMs = 5_000 },
            5_000)));

        Assert.Equal(["original"], store.GetRolloutEventSignatures(Metadata.RolloutId));
        Assert.Equal(3_000, store.ListSourceFiles().Single().LastScannedAtEpochMs);
        Assert.Equal("main", store.GetRolloutMetadata(Metadata.RolloutId)!.AgentRole);
    }

    [Fact]
    public void CanonicalReplacementRollsBackEveryChangeWhenPromotionFails()
    {
        using var temporary = new TemporaryDirectory();
        var databasePath = Path.Combine(temporary.Path, "usage.sqlite");
        var oldCanonicalPath = Path.Combine(temporary.Path, "old-canonical.jsonl");
        var replacementPath = Path.Combine(temporary.Path, "replacement.jsonl");
        using var store = new UsageStore(databasePath);
        var oldCanonicalSource = CanonicalSource(oldCanonicalPath);
        store.ReplaceCanonicalRollout(new ReplaceCanonicalRolloutInput(
            Metadata,
            [Event(0, 1_000, "old")],
            oldCanonicalSource,
            2_000,
            null,
            Checkpoint(oldCanonicalSource, 1)));
        var oldSource = store.ListSourceFiles().Single();

        using (var connection = Open(databasePath))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                CREATE TRIGGER reject_canonical_promotion
                BEFORE UPDATE OF canonical_source_path ON rollouts
                BEGIN
                    SELECT RAISE(ABORT, 'promotion blocked');
                END;
                """;
            command.ExecuteNonQuery();
        }

        var replacementSource = CanonicalSource(replacementPath) with
        {
            SizeBytes = 2_000,
            ByteOffset = 2_000,
            LastScannedAtEpochMs = 5_000,
        };
        Assert.Throws<SqliteException>(() => store.ReplaceCanonicalRollout(
            new ReplaceCanonicalRolloutInput(
                Metadata with { AgentRole = "must-roll-back" },
                [Event(0, 2_000, "replacement")],
                replacementSource,
                5_000,
                null,
                Checkpoint(replacementSource, 1))));

        Assert.Equal(oldCanonicalPath, store.GetCanonicalSourcePath(Metadata.RolloutId));
        Assert.Equal(["old"], store.GetRolloutEventSignatures(Metadata.RolloutId));
        Assert.Equal("main", store.GetRolloutMetadata(Metadata.RolloutId)!.AgentRole);
        Assert.Equal([oldSource], store.ListSourceFiles());
        Assert.Equal(oldCanonicalPath, Assert.Single(store.ListRolloutCheckpoints()).FilePath);
    }

    [Fact]
    public void CanonicalReplacementCommitsEventsSourceAndPromotionTogether()
    {
        using var temporary = new TemporaryDirectory();
        var databasePath = Path.Combine(temporary.Path, "usage.sqlite");
        var oldCanonicalPath = Path.Combine(temporary.Path, "old-canonical.jsonl");
        var replacementPath = Path.Combine(temporary.Path, "replacement.jsonl");
        using var store = new UsageStore(databasePath);
        store.ReplaceCanonicalRollout(new ReplaceCanonicalRolloutInput(
            Metadata,
            [Event(0, 1_000, "old")],
            CanonicalSource(oldCanonicalPath),
            2_000,
            null));

        store.ReplaceCanonicalRollout(new ReplaceCanonicalRolloutInput(
            Metadata with { AgentRole = "replacement" },
            [Event(0, 2_000, "replacement")],
            CanonicalSource(replacementPath) with
            {
                SizeBytes = 2_000,
                ByteOffset = 2_000,
                LastScannedAtEpochMs = 5_000,
            },
            5_000,
            null));

        Assert.Equal(replacementPath, store.GetCanonicalSourcePath(Metadata.RolloutId));
        Assert.Equal(["replacement"], store.GetRolloutEventSignatures(Metadata.RolloutId));
        Assert.Equal("replacement", store.GetRolloutMetadata(Metadata.RolloutId)!.AgentRole);
        var sources = store.ListSourceFiles();
        Assert.Equal(CanonicalStatus.Candidate,
            sources.Single(item => item.FilePath == oldCanonicalPath).CanonicalStatus);
        Assert.Equal(CanonicalStatus.Canonical,
            sources.Single(item => item.FilePath == replacementPath).CanonicalStatus);
    }

    [Fact]
    public void ConflictRecoveryDemotesOnlyExactConflictInSameTransaction()
    {
        using var temporary = new TemporaryDirectory();
        using var store = new UsageStore(Path.Combine(temporary.Path, "usage.sqlite"));
        var conflictPath = Path.Combine(temporary.Path, "conflict.jsonl");
        var candidatePath = Path.Combine(temporary.Path, "candidate.jsonl");
        var siblingConflictPath = Path.Combine(temporary.Path, "sibling-conflict.jsonl");
        store.ReplaceCanonicalRollout(new ReplaceCanonicalRolloutInput(
            Metadata, [Event(0, 1_000, "old")], CanonicalSource(conflictPath), 2_000, null));
        store.UpsertSourceFile(ToSourceFile(Source(candidatePath), Metadata.RolloutId));
        store.UpsertSourceFile(ToSourceFile(
            Source(siblingConflictPath) with { CanonicalStatus = CanonicalStatus.Conflict },
            Metadata.RolloutId));
        store.RecordSourceConflict(new SourceConflictInput(
            null, conflictPath, "canonical-source-malformed", "malformed", null, 3_000));

        store.ReplaceCanonicalRollout(new ReplaceCanonicalRolloutInput(
            Metadata,
            [Event(0, 1_000, "recovered")],
            CanonicalSource(candidatePath),
            4_000,
            conflictPath));

        var sources = store.ListSourceFiles();
        Assert.Equal(CanonicalStatus.Canonical,
            sources.Single(value => value.FilePath == candidatePath).CanonicalStatus);
        var resolved = sources.Single(value => value.FilePath == conflictPath);
        Assert.Equal(CanonicalStatus.Candidate, resolved.CanonicalStatus);
        Assert.Null(resolved.LastError);
        Assert.Equal(CanonicalStatus.Conflict,
            sources.Single(value => value.FilePath == siblingConflictPath).CanonicalStatus);
        Assert.Equal(1, store.GetSourceCounts().Conflicts);
    }

    [Fact]
    public void FailedConflictRecoveryRollsBackEventsPromotionAndConflictDemotion()
    {
        using var temporary = new TemporaryDirectory();
        var databasePath = Path.Combine(temporary.Path, "usage.sqlite");
        var conflictPath = Path.Combine(temporary.Path, "conflict.jsonl");
        var candidatePath = Path.Combine(temporary.Path, "candidate.jsonl");
        using var store = new UsageStore(databasePath);
        store.ReplaceCanonicalRollout(new ReplaceCanonicalRolloutInput(
            Metadata, [Event(0, 1_000, "old")], CanonicalSource(conflictPath), 2_000, null));
        store.UpsertSourceFile(ToSourceFile(Source(candidatePath), Metadata.RolloutId));
        store.RecordSourceConflict(new SourceConflictInput(
            null, conflictPath, "canonical-source-malformed", "malformed", null, 3_000));
        var before = store.ListSourceFiles();
        using (var connection = Open(databasePath))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                CREATE TRIGGER reject_recovery_promotion
                BEFORE UPDATE OF canonical_source_path ON rollouts
                BEGIN
                    SELECT RAISE(ABORT, 'promotion blocked');
                END;
                """;
            command.ExecuteNonQuery();
        }

        Assert.Throws<SqliteException>(() => store.ReplaceCanonicalRollout(new ReplaceCanonicalRolloutInput(
            Metadata with { AgentRole = "must-roll-back" },
            [Event(0, 2_000, "replacement")],
            CanonicalSource(candidatePath),
            4_000,
            conflictPath)));

        Assert.Equal(conflictPath, store.GetCanonicalSourcePath(Metadata.RolloutId));
        Assert.Equal(["old"], store.GetRolloutEventSignatures(Metadata.RolloutId));
        Assert.Equal("main", store.GetRolloutMetadata(Metadata.RolloutId)!.AgentRole);
        Assert.Equal(before, store.ListSourceFiles());
    }

    [Fact]
    public void RecoverDivergedCanonicalReplacesOneRolloutAtomicallyAndPreservesDiagnosticsAndSiblings()
    {
        using var temporary = new TemporaryDirectory();
        var databasePath = Path.Combine(temporary.Path, "usage.sqlite");
        var canonicalPath = Path.Combine(temporary.Path, "canonical.jsonl");
        var siblingPath = Path.Combine(temporary.Path, "archived.jsonl");
        long diagnosticId;
        using (var store = new UsageStore(databasePath))
        {
            store.ReplaceCanonicalRollout(new ReplaceCanonicalRolloutInput(
                Metadata, [Event(0, 1_000, "old")],
                CanonicalSource(canonicalPath) with
                {
                    PrefixStatus = PrefixStatus.Diverged,
                    LastError = "diverged",
                },
                2_000,
                null));
            store.UpsertSourceFile(ToSourceFile(
                Source(siblingPath) with
                {
                    PrefixStatus = PrefixStatus.Diverged,
                    CanonicalStatus = CanonicalStatus.Conflict,
                    LastError = "sibling conflict",
                }, Metadata.RolloutId));
            var siblingBefore = store.ListSourceFiles().Single(item => item.FilePath == siblingPath);
            diagnosticId = store.RecordSourceConflict(new SourceConflictInput(
                null, canonicalPath, "source-diverged", "Canonical source diverged", "{}", 3_000));

            store.RecoverDivergedCanonicalSource(new RecoverDivergedCanonicalSourceInput(
                Metadata with { AgentRole = "recovered" },
                [Event(0, 1_500, "new-0"), Event(1, 2_500, "new-1")],
                RecoverableSource(canonicalPath),
                5_000));

            Assert.Equal(canonicalPath, store.GetCanonicalSourcePath(Metadata.RolloutId));
            Assert.Equal(["new-0", "new-1"], store.GetRolloutEventSignatures(Metadata.RolloutId));
            Assert.Equal("recovered", store.GetRolloutMetadata(Metadata.RolloutId)!.AgentRole);
            Assert.Equal(siblingBefore, store.ListSourceFiles().Single(item => item.FilePath == siblingPath));
            Assert.Equal(1, store.GetSourceCounts().Conflicts);
        }

        Assert.True(diagnosticId > 0);
        using var connection = Open(databasePath);
        Assert.Equal(1, ScalarLong(connection, "SELECT count(*) FROM collector_diagnostics"));
    }

    [Fact]
    public void FailedCanonicalReplacementRestoresMetadataEventsAndSource()
    {
        using var temporary = new TemporaryDirectory();
        using var store = new UsageStore(Path.Combine(temporary.Path, "usage.sqlite"));
        var canonicalPath = Path.Combine(temporary.Path, "canonical.jsonl");
        store.ReplaceCanonicalRollout(new ReplaceCanonicalRolloutInput(
            Metadata, [Event(0, 1_000, "old")], CanonicalSource(canonicalPath), 2_000, null));
        var before = store.ListSourceFiles().Single();

        Assert.Throws<SqliteException>(() => store.RecoverDivergedCanonicalSource(
            new RecoverDivergedCanonicalSourceInput(
                Metadata with { AgentRole = "must-roll-back" },
                [Event(0, 2_000, "duplicate"), Event(1, 3_000, "duplicate")],
                RecoverableSource(canonicalPath),
                5_000)));

        Assert.Equal("main", store.GetRolloutMetadata(Metadata.RolloutId)!.AgentRole);
        Assert.Equal(["old"], store.GetRolloutEventSignatures(Metadata.RolloutId));
        Assert.Equal(before, store.ListSourceFiles().Single());
    }

    [Fact]
    public void MissingCanonicalSourceCanReappearWithoutDeletingPermanentUsage()
    {
        using var temporary = new TemporaryDirectory();
        using var store = new UsageStore(Path.Combine(temporary.Path, "usage.sqlite"));
        var canonicalPath = Path.Combine(temporary.Path, "canonical.jsonl");
        store.ReplaceCanonicalRollout(new ReplaceCanonicalRolloutInput(
            Metadata, [Event(0, 1_000, "old")], CanonicalSource(canonicalPath), 2_000, null));

        Assert.True(store.MarkSourceMissing(canonicalPath, 3_000));
        Assert.Equal(0, store.GetSourceCounts().Present);
        Assert.Single(store.QueryEvents(new UsageEventQuery(0, 10_000)));

        store.RecoverDivergedCanonicalSource(new RecoverDivergedCanonicalSourceInput(
            Metadata, [Event(0, 2_000, "recovered")], RecoverableSource(canonicalPath), 5_000));
        Assert.Equal(["recovered"], store.GetRolloutEventSignatures(Metadata.RolloutId));
        Assert.True(store.ListSourceFiles().Single().IsPresent);
    }

    [Fact]
    public void RealtimeVoiceCountUsesRolloutIdentityAndOnlyPresentSources()
    {
        using var temporary = new TemporaryDirectory();
        using var store = new UsageStore(Path.Combine(temporary.Path, "usage.sqlite"));
        var activePath = Path.Combine(temporary.Path, "active.jsonl");
        var archivePath = Path.Combine(temporary.Path, "archive.jsonl");
        var voice = Metadata with { IsRealtimeVoice = true };
        store.ReplaceCanonicalRollout(new ReplaceCanonicalRolloutInput(
            voice, [], CanonicalSource(activePath), 2_000, null));
        store.UpsertSourceFile(ToSourceFile(Source(archivePath), voice.RolloutId));

        Assert.Equal(1, store.GetSourceCounts().Voice);

        Assert.True(store.MarkSourceMissing(activePath, 4_000));
        Assert.Equal(1, store.GetSourceCounts().Voice);
        Assert.True(store.MarkSourceMissing(archivePath, 5_000));
        Assert.Equal(0, store.GetSourceCounts().Voice);
    }

    [Theory]
    [InlineData("target-exists")]
    [InlineData("multiple-candidate")]
    [InlineData("non-strict-legacy")]
    [InlineData("candidate-status")]
    [InlineData("unrelated-conflict-status")]
    [InlineData("metadata-mismatch-tail")]
    [InlineData("uppercase-metadata")]
    public void LegacyCanonicalRekeyRejectsAmbiguousLedgerState(string scenario)
    {
        using var temporary = new TemporaryDirectory();
        using var store = new UsageStore(Path.Combine(temporary.Path, "usage.sqlite"));
        const string actualId = "019fb70e-1234-7abc-8def-0123456789ab";
        var path = Path.Combine(temporary.Path, $"rollout-2026-07-31T15-23-09-{actualId}.jsonl");
        var legacyId = RolloutFileIdentity.LegacyFallbackRolloutId(path);
        var legacyMetadata = Metadata with { ConversationId = legacyId, RolloutId = legacyId };
        var source = CanonicalSource(path);
        store.ReplaceCanonicalRollout(new ReplaceCanonicalRolloutInput(
            legacyMetadata, [Event(0, 1_000, "legacy")], source, 2_000, null));

        if (scenario == "target-exists")
            store.AppendEvents(Metadata with { ConversationId = actualId, RolloutId = actualId }, [], 2_500);
        else if (scenario == "uppercase-metadata")
            store.AppendEvents(Metadata with { ConversationId = actualId, RolloutId = actualId }, [], 2_500);
        else if (scenario == "multiple-candidate")
            store.UpsertSourceFile(ToSourceFile(Source(path + ".candidate"), legacyId));
        else if (scenario == "candidate-status")
            store.UpsertSourceFile(ToSourceFile(Source(path), legacyId));
        else if (scenario == "unrelated-conflict-status")
            store.UpsertSourceFile(ToSourceFile(Source(path), legacyId) with
            {
                CanonicalStatus = CanonicalStatus.Conflict,
                LastError = "Unrelated source conflict",
            });

        var input = LegacyRekeyInput(
            scenario == "non-strict-legacy" ? "not-the-filename-fallback" : legacyId,
            scenario == "metadata-mismatch-tail"
                ? "019fb70e-9999-7abc-8def-0123456789ab"
                : scenario == "uppercase-metadata"
                    ? actualId.ToUpperInvariant()
                : actualId,
            source);

        Assert.Throws<InvalidOperationException>(() => store.RekeyLegacyCanonicalRollout(input));
        Assert.NotNull(store.GetRolloutMetadata(legacyId));
        Assert.Equal(["legacy"], store.GetRolloutEventSignatures(legacyId));
        Assert.Contains(store.ListSourceFiles(), value => value.FilePath == path && value.RolloutId == legacyId);
    }

    [Fact]
    public void LegacyCanonicalRekeyRollsBackEveryDeleteWhenReplacementInsertFails()
    {
        using var temporary = new TemporaryDirectory();
        var databasePath = Path.Combine(temporary.Path, "usage.sqlite");
        using var store = new UsageStore(databasePath);
        const string actualId = "019fb70e-1234-7abc-8def-0123456789ab";
        var path = Path.Combine(temporary.Path, $"rollout-2026-07-31T15-23-09-{actualId}.jsonl");
        var legacyId = RolloutFileIdentity.LegacyFallbackRolloutId(path);
        var legacyMetadata = Metadata with { ConversationId = legacyId, RolloutId = legacyId };
        var source = CanonicalSource(path);
        var legacyCheckpoint = CheckpointFor(source, legacyMetadata, 5);
        store.ReplaceCanonicalRollout(new ReplaceCanonicalRolloutInput(
            legacyMetadata, [Event(0, 1_000, "legacy")], source, 2_000, null, legacyCheckpoint));
        using (var connection = Open(databasePath))
        {
            using var trigger = connection.CreateCommand();
            trigger.CommandText = $"""
                CREATE TRIGGER fail_rekey BEFORE INSERT ON rollouts
                WHEN NEW.rollout_id = '{actualId}'
                BEGIN SELECT RAISE(ABORT, 'synthetic rekey failure'); END
                """;
            trigger.ExecuteNonQuery();
        }

        Assert.Throws<SqliteException>(() =>
            store.RekeyLegacyCanonicalRollout(LegacyRekeyInput(legacyId, actualId, source)));

        Assert.NotNull(store.GetRolloutMetadata(legacyId));
        Assert.Null(store.GetRolloutMetadata(actualId));
        Assert.Equal(["legacy"], store.GetRolloutEventSignatures(legacyId));
        Assert.Equal(legacyId, Assert.Single(store.ListSourceFiles()).RolloutId);
        Assert.Equal(legacyId, Assert.Single(store.ListRolloutCheckpoints()).RolloutId);
    }

    [Fact]
    public void LegacyCanonicalRekeyAcceptsOnlyItsExactPriorIdentityConflict()
    {
        using var temporary = new TemporaryDirectory();
        using var store = new UsageStore(Path.Combine(temporary.Path, "usage.sqlite"));
        const string actualId = "019fb70e-1234-7abc-8def-0123456789ab";
        var path = Path.Combine(temporary.Path, $"rollout-2026-07-31T15-23-09-{actualId}.jsonl");
        var legacyId = RolloutFileIdentity.LegacyFallbackRolloutId(path);
        var source = CanonicalSource(path);
        store.ReplaceCanonicalRollout(new ReplaceCanonicalRolloutInput(
            Metadata with { ConversationId = legacyId, RolloutId = legacyId },
            [Event(0, 1_000, "legacy")],
            source,
            2_000,
            null));
        store.RecordSourceConflict(new SourceConflictInput(
            null,
            path,
            "canonical-source-rollout-changed",
            $"Canonical source rollout changed from {legacyId} to {actualId}.",
            null,
            3_000));

        store.RekeyLegacyCanonicalRollout(LegacyRekeyInput(legacyId, actualId, source));

        Assert.Null(store.GetRolloutMetadata(legacyId));
        Assert.NotNull(store.GetRolloutMetadata(actualId));
        var migrated = Assert.Single(store.ListSourceFiles());
        Assert.Equal(CanonicalStatus.Canonical, migrated.CanonicalStatus);
        Assert.Equal(actualId, migrated.RolloutId);
    }

    [Fact]
    public void CollectorRunDiagnosticsAndStatePersistAcrossRestart()
    {
        using var temporary = new TemporaryDirectory();
        var databasePath = Path.Combine(temporary.Path, "usage.sqlite");
        using (var store = new UsageStore(databasePath))
        {
            store.BeginCollectorRun(new CollectorRunStartInput("run-1", "startup", 2_000));
            store.HeartbeatCollector(new CollectorRunHeartbeatInput(
                "run-1", 3_000, new Dictionary<string, string> { ["phase"] = "reconcile" }));
            store.AddDiagnostic(new CollectorDiagnosticInput(
                "run-1", null, DiagnosticSeverity.Warning, "sample", "sample warning", null, 3_500));
            store.FinishCollectorRun(new CollectorRunFinishInput(
                "run-1", CollectorRunStatus.Succeeded, 4_000, 1, 2, 1, null));
            store.BeginCollectorRun(new CollectorRunStartInput("run-2", "watcher", 5_000));
        }

        using var reopened = new UsageStore(databasePath);
        Assert.Equal("reconcile", reopened.GetCollectorState("phase"));
        Assert.Equal(new CollectorRunRecord(
            "run-1", "startup", CollectorRunStatus.Succeeded, 2_000, 4_000,
            4_000, 1, 2, 1, null), reopened.GetCollectorRun("run-1"));
        Assert.Equal("run-2", reopened.GetLatestCollectorRun()!.RunId);
        Assert.Equal(CollectorRunStatus.Running, reopened.GetLatestCollectorRun()!.Status);
    }

    [Fact]
    public void QueryUsesHalfOpenEpochIntervalAndExactMainThreadFilter()
    {
        using var temporary = new TemporaryDirectory();
        using var store = new UsageStore(Path.Combine(temporary.Path, "usage.sqlite"));
        const string mainConversationId = "019fe0d7-dd64-7412-8fa0-ea96334569dd";
        var main = Metadata with { ConversationId = mainConversationId, RolloutId = mainConversationId };
        store.AppendEvents(main, [Event(0, 1_000), Event(1, 2_000), Event(2, 3_000)], 3_000);

        var childMetadata = new RolloutMetadata(
            main.ConversationId, "child-rollout", main.RolloutId, ThreadType.Subagent,
            "worker", "/root/worker", "worker-a", false, "Codex", string.Empty, 2_500);
        store.AppendEvents(childMetadata, [Event(0, 2_500)], 3_000);
        var nestedChildMetadata = new RolloutMetadata(
            main.ConversationId, "nested-child-rollout", childMetadata.RolloutId, ThreadType.Subagent,
            "worker", "/root/worker/nested", "worker-b", false, "Codex", string.Empty, 2_600);
        store.AppendEvents(nestedChildMetadata, [Event(0, 2_600)], 3_000);
        store.AppendEvents(Metadata with
        {
            ConversationId = "other-conversation",
            RolloutId = "other-rollout",
        }, [Event(3, 2_500)], 3_000);

        var events = store.QueryEvents(new UsageEventQuery(
            1_000, 3_000, ["gpt-5.6-sol"], ["main", "worker"],
            [ThreadType.Main, ThreadType.Subagent], main.ConversationId));

        Assert.Equal([1_000L, 2_000L, 2_500L, 2_600L], events.Select(item => item.TimestampEpochMs));
        Assert.Equal(DateTimeOffset.Parse("1970-01-01T00:00:01Z"), events[0].TimestampUtc);
        Assert.Empty(store.QueryEvents(new UsageEventQuery(
            0, 4_000, MainThreadConversationId: "019fe0d7-dd65-7412-8fa0-ea96334569dd")));
        Assert.Throws<ArgumentException>(() => store.QueryEvents(new UsageEventQuery(
            0, 4_000, MainThreadConversationId: "unknown-main-thread")));

        var buckets = store.QueryUsageBuckets(new(1_000, 3_000, mainConversationId));
        Assert.Equal(3, buckets.Length);
        var mainBucket = Assert.Single(buckets, bucket => bucket.ThreadType == ThreadType.Main);
        Assert.Equal(mainConversationId, mainBucket.ThreadId);
        Assert.Equal(2, mainBucket.Calls);
        Assert.Equal(201, mainBucket.InputTokens);
        Assert.Equal(["child-rollout", "nested-child-rollout"], buckets
            .Where(bucket => bucket.ThreadType == ThreadType.Subagent).Select(bucket => bucket.ThreadId).Order());
    }

    [Fact]
    public void DashboardBucketsMatchPerEventPricingAcrossInputSizesTiersAndDescendants()
    {
        using var store = new UsageStore(":memory:");
        const string rootId = "019fe0d7-dd64-7412-8fa0-ea96334569dd";
        var root = Metadata with { ConversationId = rootId };
        var worker = Metadata with
        {
            ParentThreadId = rootId,
            RolloutId = "worker",
            AgentRole = "worker",
            ThreadType = ThreadType.Subagent,
        };
        var astra = Event(0, 1_000) with { Model = "gpt-6.3-astra", InputTokens = 272_000, ServiceTier = ServiceTier.Fast };
        store.AppendEvents(root,
        [
            astra,
            astra with { TokenEventOrdinal = 1, EventSignature = "second", TimestampEpochMs = 1_001 },
            astra with { TokenEventOrdinal = 2, EventSignature = "long", InputTokens = 272_001 },
            astra with { TokenEventOrdinal = 3, EventSignature = "standard", ServiceTier = ServiceTier.Standard },
            Event(4, 2_000) with { Model = "gpt-6.2-sol" },
        ], 2_000);
        store.AppendEvents(worker,
        [
            Event(0, 1_001) with { Model = "gpt-6.2-astra", ServiceTier = ServiceTier.Ultrafast },
            Event(1, 1_002) with { Model = "gpt-6.2-sol", ServiceTier = ServiceTier.Fast },
        ], 2_000);
        store.AppendEvents(worker with { RolloutId = "nested", ParentThreadId = worker.RolloutId },
            [Event(0, 1_003) with { Model = "gpt-7-next" }], 2_000);
        store.AppendEvents(Metadata with { RolloutId = "unrelated" }, [Event(0, 1_004)], 2_000);

        var window = new UsageWindow(1_000, 2_000, rootId);
        var buckets = store.QueryUsageBuckets(window);
        Assert.Equal(5, buckets.Length);
        var fast = Assert.Single(buckets, item => item is
        { ServiceTier: ServiceTier.Fast, Model: "gpt-6.3-astra" });
        Assert.Equal(3, fast.Calls);
        Assert.Equal(816_001, fast.InputTokens);
        var result = UsageAccounting.QueryBuckets(buckets, ScanDiagnostics.Empty, null, null);
        var events = store.QueryEvents(new UsageEventQuery(1_000, 2_000, MainThreadConversationId: rootId));
        var ungrouped = events.Select(value => new UsageEvent(
            value.TimestampUtc, value.TokenEventOrdinal, value.ConversationId, value.RolloutId,
            value.ParentThreadId, value.ThreadType, value.AgentRole, value.AgentPath, value.AgentNickname,
            value.Model, value.InputTokens, value.CachedInputTokens, value.OutputTokens, value.ReasoningOutputTokens, value.ServiceTier));
        Assert.Equal(UsageAccounting.Summarize(ungrouped), result.Summary);
        Assert.Equal(7, result.Summary.Calls);
        Assert.Equal(130, result.Summary.UnpricedTokens);
        Assert.Equal(2, Assert.Single(result.ByRole, row => row.AgentRole == "worker").ThreadCount);
        Assert.Equal(1, Assert.Single(result.ByRole, row => row.AgentRole == "root").ThreadCount);

        var filtered = UsageAccounting.QueryBuckets(buckets, ScanDiagnostics.Empty,
            ["gpt-6.2-sol"], [new SubjectFilter(ThreadType.Subagent, "worker")]);
        Assert.Equal(1, filtered.Summary.Calls);
        Assert.Equal(1, Assert.Single(filtered.ByRole).ThreadCount);
        Assert.Equal(result.Facets.Models.AsEnumerable(), filtered.Facets.Models);
        Assert.Equal(result.Facets.Subjects.AsEnumerable(), filtered.Facets.Subjects);
    }

    [Fact]
    public void DashboardWindowOnlyReusesTheSameEventsAndInvalidatesOnLedgerChanges()
    {
        using var store = new UsageStore(":memory:");
        const string rootId = "019fe0d7-dd64-7412-8fa0-ea96334569dd";
        var root = Metadata with { ConversationId = rootId };
        store.AppendEvents(root, [Event(0, 100), Event(1, 200)], 300);

        var first = store.QueryUsageBuckets(new(90, 200));
        Assert.Equal(1, Assert.Single(first).Calls);
        Assert.True(first == store.QueryUsageBuckets(new(100, 199)));
        Assert.Equal(2, Assert.Single(store.QueryUsageBuckets(new(100, 201))).Calls);
        Assert.Equal(1, Assert.Single(store.QueryUsageBuckets(new(101, 201))).Calls);
        Assert.Empty(store.QueryUsageBuckets(new(101, 200)));
        Assert.Equal(2, Assert.Single(store.QueryUsageBuckets(new(90, 300))).Calls);
        Assert.Empty(store.QueryUsageBuckets(new(90, 300, "019fe0d7-dd65-7412-8fa0-ea96334569dd")));
        Assert.Throws<ArgumentException>(() => store.QueryUsageBuckets(new(90, 300, "not-a-main-uuid")));

        var window = new UsageWindow(90, 300, rootId);
        Assert.Equal(2, Assert.Single(store.QueryUsageBuckets(window)).Calls);
        store.AppendEvents(root, [Event(2, 250)], 300);
        Assert.Equal(3, Assert.Single(store.QueryUsageBuckets(window)).Calls);
        store.ReplaceCanonicalRollout(new(root, [Event(0, 100) with { Model = "gpt-6.2-sol" }],
            CanonicalSource("canonical"), 400, null));
        Assert.Equal("gpt-6.2-sol", Assert.Single(store.QueryUsageBuckets(window)).Model);
        Assert.Throws<OperationCanceledException>(() => store.QueryUsageBuckets(window, new CancellationToken(true)));
    }

    [Fact]
    public void DashboardCachesObserveUsageAndSourceUpdatesCommittedByAnotherConnection()
    {
        using var temporary = new TemporaryDirectory();
        var path = Path.Combine(temporary.Path, "usage.sqlite");
        using var reader = new UsageStore(path);
        using var writer = new UsageStore(path);
        var window = new UsageWindow(0, 2_000);
        Assert.Empty(reader.QueryUsageBuckets(window));
        Assert.Equal((0L, 0L, 0L), reader.GetSourceCounts());

        writer.ReplaceCanonicalRollout(new(Metadata, [Event(0, 1_000)], CanonicalSource("active"), 2_000, null));
        Assert.Equal(1, Assert.Single(reader.QueryUsageBuckets(window)).Calls);
        Assert.Equal((1L, 0L, 0L), reader.GetSourceCounts());

        writer.AppendEvents(Metadata, [Event(1, 1_100)], 2_100);
        writer.MarkSourceMissing("active", 2_200);
        Assert.Equal((0L, 0L, 0L), reader.GetSourceCounts());
        Assert.Equal(2, Assert.Single(reader.QueryUsageBuckets(window)).Calls);
    }

    [Fact]
    public void MultiDayWindowsKeepDistinctThreadsAndRefreshBothEdgesAfterAnAppend()
    {
        using var store = new UsageStore(":memory:");
        const long day = TimeSpan.MillisecondsPerDay;
        var root = Metadata with { ConversationId = "019fe0d7-dd64-7412-8fa0-ea96334569dd" };
        var events = new[]
        {
            Event(0, day - 1),
            Event(1, day),
            Event(2, day + 1),
            Event(3, 2 * day + 1),
            Event(4, 4 * day - 1),
            Event(5, 4 * day),
        };
        store.AppendEvents(root, events, 4 * day);
        var initial = store.QueryUsageBuckets(new(0, 4 * day));
        Assert.Equal(5, initial.Sum(value => value.Calls));
        store.AppendEvents(root, [Event(6, 4 * day + 1)], 5 * day);

        var moved = store.QueryUsageBuckets(new(day, 5 * day));
        var summary = UsageAccounting.QueryBuckets(moved, ScanDiagnostics.Empty, null, null);
        Assert.Equal(6, summary.Summary.Calls);
        Assert.Equal(621, summary.Summary.InputTokens);
        Assert.Equal(1, Assert.Single(summary.ByRole).ThreadCount);
        var threaded = store.QueryUsageBuckets(new(day, 5 * day, root.ConversationId));
        Assert.Equal(summary.Summary, UsageAccounting.QueryBuckets(threaded, ScanDiagnostics.Empty, null, null).Summary);

        var narrow = store.QueryUsageBuckets(new(day + 1, 4 * day));
        Assert.Equal(3, narrow.Sum(item => item.Calls));
        store.AppendEvents(root, [Event(7, 2 * day)], 5 * day);
        Assert.Equal(4, store.QueryUsageBuckets(new(day + 1, 4 * day)).Sum(item => item.Calls));
        Assert.Equal(8, store.QueryUsageBuckets(new(0, long.MaxValue)).Sum(item => item.Calls));
    }

    [Fact]
    public void LateEventsRefreshPartialAndPreviouslyEmptyDaysWithoutStaleAttribution()
    {
        using var store = new UsageStore(":memory:");
        const long day = TimeSpan.MillisecondsPerDay;
        var window = new UsageWindow(day / 2, 4 * day + 100);
        store.AppendEvents(Metadata, [Event(0, day / 2), Event(1, day), Event(2, 4 * day)], 5 * day);
        var first = store.QueryUsageBuckets(window);
        Assert.Equal(3, first.Sum(bucket => bucket.Calls));

        store.AppendEvents(Metadata, [Event(3, day / 2 - 1), Event(4, window.EndEpochMs)], 5 * day);
        Assert.True(first == store.QueryUsageBuckets(window));
        store.AppendEvents(Metadata, [Event(5, day / 2), Event(6, 2 * day), Event(7, 4 * day + 99)], 5 * day);
        var updated = store.QueryUsageBuckets(window);
        Assert.Equal([2, 1, 1, 2], updated.Select(bucket => bucket.Calls));
        Assert.Equal(621, updated.Sum(bucket => bucket.InputTokens));
        Assert.True(updated == store.QueryUsageBuckets(window));

        store.AppendEvents(Metadata with { AgentRole = "worker", ThreadType = ThreadType.Subagent }, [], 5 * day);
        var reattributed = store.QueryUsageBuckets(window);
        Assert.Equal(6, reattributed.Sum(bucket => bucket.Calls));
        Assert.All(reattributed, bucket => Assert.Equal((ThreadType.Subagent, "worker"), (bucket.ThreadType, bucket.AgentRole)));
    }

    [Fact]
    public void UsageBucketsSplitServiceTiersButCombineShortAndLongInputs()
    {
        using var store = new UsageStore(":memory:");
        const long threshold = 272_000;
        store.AppendEvents(Metadata, [
            Event(0, 1_000) with { InputTokens = threshold, ServiceTier = ServiceTier.Fast },
            Event(1, 1_000) with { InputTokens = threshold, ServiceTier = ServiceTier.Fast },
            Event(2, 1_000) with { InputTokens = threshold + 1, ServiceTier = ServiceTier.Fast },
            Event(3, 1_000) with { InputTokens = threshold, ServiceTier = ServiceTier.Unknown },
        ], 1_000);

        var buckets = store.QueryUsageBuckets(new(1_000, 1_001, null));

        Assert.Equal(2, buckets.Length);
        var fast = Assert.Single(buckets, bucket => bucket.ServiceTier == ServiceTier.Fast);
        Assert.Equal((3, threshold * 3 + 1), (fast.Calls, fast.InputTokens));
        Assert.Equal(1, Assert.Single(buckets, bucket => bucket.ServiceTier == ServiceTier.Unknown).Calls);
    }

    [Fact]
    public void QueryRecentMainThreadsUsesChildActivityOrdersDescendingAndLimitsResults()
    {
        using var temporary = new TemporaryDirectory();
        using var store = new UsageStore(Path.Combine(temporary.Path, "usage.sqlite"));
        const string mainA = "019fe0d7-dd64-7412-8fa0-ea96334569dd";
        const string mainB = "019fe0d7-dd65-7412-8fa0-ea96334569dd";
        const string mainC = "019fe0d7-dd66-7412-8fa0-ea96334569dd";
        var parsedMain = RolloutParser.Parse("""
            {"timestamp":"1970-01-01T00:00:00.100Z","type":"session_meta","payload":{"session_id":"019fe0d7-dd64-7412-8fa0-ea96334569dd","id":"019fe0d7-dd64-7412-8fa0-ea96334569dd","thread_source":"user"}}
            {"timestamp":"1970-01-01T00:00:00.200Z","type":"event_msg","payload":{"type":"user_message","message":"Alpha"}}
            {"timestamp":"1970-01-01T00:00:00.600Z","type":"response_item","payload":{"type":"message","content":"latest response"}}
            """ + "\n", "fallback");
        store.AppendEvents(parsedMain.Metadata, [], 600);
        store.AppendEvents(new RolloutMetadata(
            mainA, "rollout-child-a", mainA, ThreadType.Subagent,
            "worker", "/root/worker", "worker-a", false, "Codex", string.Empty, 500), [], 500);
        store.AppendEvents(new RolloutMetadata(
            mainA, "rollout-nested-child-a", "rollout-child-a", ThreadType.Subagent,
            "worker", "/root/worker/nested", "worker-b", false, "Codex", string.Empty, 700), [], 700);
        store.AppendEvents(Metadata with
        {
            ConversationId = mainB,
            RolloutId = "rollout-b",
            ThreadTitle = "Beta",
            LastActivityEpochMs = 400,
        }, [], 400);
        store.AppendEvents(Metadata with
        {
            ConversationId = mainC,
            RolloutId = "rollout-c",
            ThreadTitle = "Gamma",
            LastActivityEpochMs = 450,
        }, [], 450);
        store.AppendEvents(Metadata with
        {
            ConversationId = "voice",
            RolloutId = "voice-rollout",
            IsRealtimeVoice = true,
            ThreadTitle = "Voice",
            LastActivityEpochMs = 999,
        }, [], 999);
        store.AppendEvents(Metadata with
        {
            ConversationId = "07-24T13",
            RolloutId = "legacy-rollout",
            ThreadTitle = "Legacy",
            LastActivityEpochMs = 1_000,
        }, [], 1_000);
        store.SynchronizeMainThreadTitles(new Dictionary<string, string>
        {
            [mainA] = "Alpha",
            [mainB] = "Beta",
            [mainC] = "Gamma",
        }, clearMissingTitles: true, 1_000);

        var threads = store.QueryRecentMainThreads(2);

        Assert.Equal([mainA, mainC], threads.Select(value => value.ConversationId));
        Assert.Equal("Alpha", threads[0].Title);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(700), threads[0].LastActivityUtc);
    }

    [Fact]
    public void QueryRecentMainThreadsKeepsTiedDescendantsAtTheDistinctRootCutoff()
    {
        using var store = new UsageStore(":memory:");
        const string first = "019fe0d7-dd64-7412-8fa0-ea96334569dd";
        const string second = "019fe0d7-dd65-7412-8fa0-ea96334569dd";
        const string older = "019fe0d7-dd66-7412-8fa0-ea96334569dd";
        const string voice = "019fe0d7-dd67-7412-8fa0-ea96334569dd";
        store.AppendEvents(Metadata with { ConversationId = "legacy", LastActivityEpochMs = 900 }, [], 900);
        store.AppendEvents(Metadata with
        {
            ConversationId = voice,
            RolloutId = voice,
            IsRealtimeVoice = true,
            LastActivityEpochMs = 800,
        }, [], 800);
        store.AppendEvents(Metadata with
        {
            ConversationId = first,
            RolloutId = "root-a",
            ProjectName = "A",
            LastActivityEpochMs = 600,
        }, [], 600);
        store.AppendEvents(Metadata with
        {
            ConversationId = first,
            RolloutId = "root-z",
            ProjectName = "Z",
            LastActivityEpochMs = 600,
        }, [], 600);
        store.AppendEvents(Metadata with
        {
            ConversationId = second,
            RolloutId = second,
            LastActivityEpochMs = 500,
        }, [], 500);
        store.AppendEvents(Metadata with
        {
            ConversationId = older,
            RolloutId = "older-root",
            ProjectName = "Older",
            LastActivityEpochMs = 100,
        }, [], 100);
        store.AppendEvents(Metadata with
        {
            ConversationId = older,
            RolloutId = "continuation",
            ParentThreadId = older,
            LastActivityEpochMs = 200,
        }, [], 200);
        store.AppendEvents(Metadata with
        {
            ConversationId = "child",
            RolloutId = "child",
            ParentThreadId = "continuation",
            ThreadType = ThreadType.Subagent,
            LastActivityEpochMs = 500,
        }, [], 500);

        var threads = store.QueryRecentMainThreads(2);

        Assert.Equal([first, older], threads.Select(thread => thread.ConversationId));
        Assert.Equal(["Z", "Older"], threads.Select(thread => thread.ProjectName));
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(500), threads[1].LastActivityUtc);
    }

    [Fact]
    public void QueryRecentMainThreadsReusesResultsUntilRolloutsOrTitlesChangeAndHonorsCancellation()
    {
        using var store = new UsageStore(":memory:");
        const string first = "019fe0d7-dd64-7412-8fa0-ea96334569dd";
        const string second = "019fe0d7-dd65-7412-8fa0-ea96334569dd";
        store.AppendEvents(Metadata with
        {
            ConversationId = first,
            RolloutId = first,
            ThreadTitle = "First",
            LastActivityEpochMs = 100,
        }, [], 100);
        store.AppendEvents(Metadata with
        {
            ConversationId = second,
            RolloutId = second,
            LastActivityEpochMs = 200,
        }, [], 200);

        var initial = store.QueryRecentMainThreads(20);
        var titles = new Dictionary<string, string> { [first] = "First" };
        Assert.False(store.SynchronizeMainThreadTitles(titles, clearMissingTitles: false, 300));
        Assert.Same(initial, store.QueryRecentMainThreads(20));
        Assert.Throws<OperationCanceledException>(() => store.QueryRecentMainThreads(20, new CancellationToken(true)));
        Assert.Equal(second, Assert.Single(store.QueryRecentMainThreads(1)).ConversationId);
        Assert.Equal(2, store.QueryRecentMainThreads(20).Count);

        store.AppendEvents(Metadata with
        {
            ConversationId = "child",
            RolloutId = "child",
            ParentThreadId = first,
            ThreadType = ThreadType.Subagent,
            LastActivityEpochMs = 400,
        }, [], 400);
        Assert.Equal(first, store.QueryRecentMainThreads(20)[0].ConversationId);

        titles[first] = "Official title";
        Assert.True(store.SynchronizeMainThreadTitles(titles, clearMissingTitles: false, 500));
        Assert.Equal("Official title", store.QueryRecentMainThreads(20)[0].Title);
    }

    [Fact]
    public void QueryRecentMainThreadsIncludesForkMainConversationButExcludesPaginatedContinuation()
    {
        using var temporary = new TemporaryDirectory();
        using var store = new UsageStore(Path.Combine(temporary.Path, "usage.sqlite"));
        const string parentId = "019fe0d7-dd64-7412-8fa0-ea96334569dd";
        const string forkId = "019fe0e0-dd64-7412-8fa0-ea96334569dd";
        const string continuationId = "019fe0f0-dd64-7412-8fa0-ea96334569dd";

        store.AppendEvents(Metadata with
        {
            ConversationId = parentId,
            RolloutId = parentId,
            ThreadTitle = "Parent",
            LastActivityEpochMs = 100,
        }, [Event(0, 100, "parent-event")], 100);
        store.AppendEvents(Metadata with
        {
            ConversationId = forkId,
            RolloutId = forkId,
            ParentThreadId = parentId,
            ThreadTitle = "Fork",
            LastActivityEpochMs = 300,
        }, [Event(0, 300, "fork-event")], 300);
        store.AppendEvents(Metadata with
        {
            ConversationId = parentId,
            RolloutId = continuationId,
            ParentThreadId = parentId,
            ThreadTitle = "Continuation",
            LastActivityEpochMs = 200,
        }, [], 200);

        var threads = store.QueryRecentMainThreads(20);

        Assert.Equal([forkId, parentId], threads.Select(value => value.ConversationId));
        Assert.Equal("Fork", threads[0].Title);

        var parentEvents = store.QueryEvents(new UsageEventQuery(0, 1_000, MainThreadConversationId: parentId));
        Assert.Equal([parentId, forkId], parentEvents.Select(value => value.ConversationId));
    }

    [Fact]
    public void SynchronizeMainThreadTitlesOnlyChangesDifferentTitlesAndClearsMissingTitlesWhenAuthoritative()
    {
        using var temporary = new TemporaryDirectory();
        using var store = new UsageStore(Path.Combine(temporary.Path, "usage.sqlite"));
        const string firstId = "019fe0d7-dd64-7412-8fa0-ea96334569dd";
        const string secondId = "019fe0d7-dd65-7412-8fa0-ea96334569dd";
        store.AppendEvents(Metadata with
        {
            ConversationId = firstId,
            RolloutId = "first-rollout",
            ThreadTitle = "Stale title",
        }, [], 1_000);
        store.AppendEvents(Metadata with
        {
            ConversationId = firstId,
            RolloutId = "first-continuation",
            ThreadTitle = "Another stale title",
        }, [], 1_000);
        store.AppendEvents(Metadata with
        {
            ConversationId = secondId,
            RolloutId = "second-rollout",
            ThreadTitle = "Missing title",
        }, [], 1_000);
        var titles = new Dictionary<string, string> { [firstId] = "Official title" };

        Assert.True(store.SynchronizeMainThreadTitles(titles, clearMissingTitles: false, 2_000));
        Assert.Equal("Official title", store.GetRolloutMetadata("first-rollout")!.ThreadTitle);
        Assert.Equal("Official title", store.GetRolloutMetadata("first-continuation")!.ThreadTitle);
        Assert.Equal("Missing title", store.GetRolloutMetadata("second-rollout")!.ThreadTitle);
        Assert.False(store.SynchronizeMainThreadTitles(titles, clearMissingTitles: false, 3_000));

        Assert.True(store.SynchronizeMainThreadTitles(titles, clearMissingTitles: true, 4_000));
        Assert.Empty(store.GetRolloutMetadata("second-rollout")!.ThreadTitle);
        Assert.False(store.SynchronizeMainThreadTitles(titles, clearMissingTitles: true, 5_000));
    }

    [Fact]
    public void SynchronizeMainThreadTitlesOnlyWritesChangedMainRollouts()
    {
        using var temporary = new TemporaryDirectory();
        var databasePath = Path.Combine(temporary.Path, "usage.sqlite");
        using var store = new UsageStore(databasePath);
        const string firstId = "019fe0d7-dd64-7412-8fa0-ea96334569dd";
        const string secondId = "019fe0d7-dd65-7412-8fa0-ea96334569dd";
        var first = Metadata with { ConversationId = firstId, RolloutId = "first", ThreadTitle = "Official" };
        store.AppendEvents(first, [], 1_000);
        store.AppendEvents(first with { RolloutId = "continuation", ThreadTitle = "Stale" }, [], 1_000);
        store.AppendEvents(first with { RolloutId = "other", ConversationId = secondId, ThreadTitle = "Other" }, [], 1_000);
        store.AppendEvents(first with { RolloutId = "voice", IsRealtimeVoice = true, ThreadTitle = "Voice" }, [], 1_000);
        store.AppendEvents(first with { RolloutId = "child", ThreadType = ThreadType.Subagent, ThreadTitle = "Child" }, [], 1_000);
        var titles = new Dictionary<string, string> { [firstId] = "Official" };
        using var connection = Open(databasePath);

        Assert.True(store.SynchronizeMainThreadTitles(titles, clearMissingTitles: false, 2_000));
        Assert.Equal("Official", store.GetRolloutMetadata("continuation")!.ThreadTitle);
        Assert.Equal("Other", store.GetRolloutMetadata("other")!.ThreadTitle);
        Assert.Equal(["continuation"], ReadStrings(connection, "SELECT rollout_id FROM rollouts WHERE updated_at_epoch_ms = 2000"));
        Assert.False(store.SynchronizeMainThreadTitles(titles, clearMissingTitles: false, 3_000));

        Assert.True(store.SynchronizeMainThreadTitles(titles, clearMissingTitles: true, 4_000));
        Assert.Empty(store.GetRolloutMetadata("other")!.ThreadTitle);
        Assert.Equal(["other"], ReadStrings(connection, "SELECT rollout_id FROM rollouts WHERE updated_at_epoch_ms = 4000"));
        Assert.False(store.SynchronizeMainThreadTitles(titles, clearMissingTitles: true, 5_000));
        Assert.Equal(3, ScalarLong(connection, "SELECT COUNT(*) FROM rollouts WHERE updated_at_epoch_ms = 1000"));
        Assert.Equal("Voice", store.GetRolloutMetadata("voice")!.ThreadTitle);
        Assert.Equal("Child", store.GetRolloutMetadata("child")!.ThreadTitle);
    }

    [Fact]
    public void RecentMainThreadUsesLatestRootProjectAndIgnoresChildProject()
    {
        using var temporary = new TemporaryDirectory();
        using var store = new UsageStore(Path.Combine(temporary.Path, "usage.sqlite"));
        const string conversationId = "019fe0d7-dd64-7412-8fa0-ea96334569dd";
        store.AppendEvents(Metadata with
        {
            ConversationId = conversationId,
            RolloutId = "older-root",
            ProjectName = "fallback-project",
            LastActivityEpochMs = 100,
        }, [], 100);
        store.AppendEvents(Metadata with
        {
            ConversationId = conversationId,
            RolloutId = "newer-root",
            ProjectName = "latest-root-project",
            LastActivityEpochMs = 200,
        }, [], 200);
        store.AppendEvents(new RolloutMetadata(
            "019fe0d7-dd65-7412-8fa0-ea96334569dd", "child-rollout", conversationId, ThreadType.Subagent,
            "worker", "/root/worker", "worker-a", false, "child-project", string.Empty, 300), [], 300);

        var thread = Assert.Single(store.QueryRecentMainThreads(20));

        Assert.Equal("latest-root-project", thread.ProjectName);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(300), thread.LastActivityUtc);
    }

    [Fact]
    public void QueryRecentMainThreadsReturnsTwentyMostRecentlyActiveThreads()
    {
        using var temporary = new TemporaryDirectory();
        using var store = new UsageStore(Path.Combine(temporary.Path, "usage.sqlite"));
        var expected = new List<string>();
        for (var index = 0; index < 21; index++)
        {
            var conversationId = $"019fe0d7-{0xdd00 + index:x4}-7412-8fa0-ea96334569dd";
            store.AppendEvents(Metadata with
            {
                ConversationId = conversationId,
                RolloutId = $"rollout-{index}",
                LastActivityEpochMs = index,
            }, [], index);
            if (index > 0) expected.Add(conversationId);
        }

        var threads = store.QueryRecentMainThreads(20);

        Assert.Equal(expected.AsEnumerable().Reverse(), threads.Select(value => value.ConversationId));
    }

    [Fact]
    public void QueryRecentMainThreadsReflectsMetadataUpdatesWithoutNewEvents()
    {
        using var temporary = new TemporaryDirectory();
        var databasePath = Path.Combine(temporary.Path, "usage.sqlite");
        using var store = new UsageStore(databasePath);
        const string mainId = "019fe0d7-dd64-7412-8fa0-ea96334569dd";
        var main = Metadata with { ConversationId = mainId, LastActivityEpochMs = 100 };
        store.AppendEvents(main, [], 100);
        Assert.Equal(100, Assert.Single(store.QueryRecentMainThreads(20)).LastActivityUtc.ToUnixTimeMilliseconds());

        var child = Metadata with
        {
            RolloutId = "child-rollout",
            ParentThreadId = mainId,
            ThreadType = ThreadType.Subagent,
            LastActivityEpochMs = 200,
        };
        store.AppendEvents(child, [], 200);
        Assert.Equal(200, Assert.Single(store.QueryRecentMainThreads(20)).LastActivityUtc.ToUnixTimeMilliseconds());

        store.SynchronizeMainThreadTitles(new Dictionary<string, string> { [mainId] = "Updated title" }, false, 300);
        Assert.Equal("Updated title", Assert.Single(store.QueryRecentMainThreads(20)).Title);

        using var anotherStore = new UsageStore(databasePath);
        anotherStore.AppendEvents(child with { LastActivityEpochMs = 400 }, [], 400);
        Assert.Equal(400, Assert.Single(store.QueryRecentMainThreads(20)).LastActivityUtc.ToUnixTimeMilliseconds());
    }

    [Fact]
    public void QueryRecentMainThreadsRemainsResponsiveForLargeIndependentMainThreadSet()
    {
        using var temporary = new TemporaryDirectory();
        var databasePath = Path.Combine(temporary.Path, "usage.sqlite");
        using (var store = new UsageStore(databasePath))
        {
            Assert.Equal(13, store.CurrentSchemaVersion);
        }
        using (var connection = Open(databasePath))
        using (var transaction = connection.BeginTransaction())
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO rollouts (
                    rollout_id, conversation_id, parent_thread_id, thread_type, agent_role, agent_path,
                    agent_nickname, is_realtime_voice, project_name, thread_title, last_activity_epoch_ms,
                    canonical_source_path, created_at_epoch_ms, updated_at_epoch_ms)
                VALUES (
                    $rolloutId, $conversationId, '', 'main', 'main', '/root', '', 0, 'Codex', '',
                    $lastActivityEpochMs, NULL, $lastActivityEpochMs, $lastActivityEpochMs);
                """;
            var rolloutId = command.Parameters.Add("$rolloutId", SqliteType.Text);
            var conversationId = command.Parameters.Add("$conversationId", SqliteType.Text);
            var lastActivityEpochMs = command.Parameters.Add("$lastActivityEpochMs", SqliteType.Integer);
            for (var index = 0; index < 8_192; index++)
            {
                rolloutId.Value = $"rollout-{index}";
                conversationId.Value = $"019fe0d7-{index:x4}-7412-8fa0-ea96334569dd";
                lastActivityEpochMs.Value = index;
                command.ExecuteNonQuery();
            }
            transaction.Commit();
        }

        using var queried = new UsageStore(databasePath);
        var stopwatch = Stopwatch.StartNew();
        var threads = queried.QueryRecentMainThreads(20);

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(3));
        Assert.Equal(20, threads.Count);
        Assert.Equal("019fe0d7-1fff-7412-8fa0-ea96334569dd", threads[0].ConversationId);
        Assert.Equal("019fe0d7-1fec-7412-8fa0-ea96334569dd", threads[^1].ConversationId);
    }

    private static UsageEventInput Event(long ordinal, long timestamp, string? signature = null) => new(
        ordinal, timestamp, "gpt-5.6-sol", 100 + ordinal, 20, 30, 10,
        signature ?? $"signature-{ordinal}", ServiceTier.Unknown);

    private static CandidateSourceInput Source(string path) => new(
        path, 1_000, 2_000, 1_000, "prefix", PrefixStatus.Matches,
        CanonicalStatus.Candidate, true, 3_000, null);

    private static CanonicalSourceInput CanonicalSource(string path) => new(
        path, 1_000, 2_000, 1_000, "prefix", PrefixStatus.Matches, 3_000, null);

    private static RolloutCheckpointInput Checkpoint(CanonicalSourceInput source, long nextOrdinal)
        => CheckpointFor(source, Metadata, 11, nextOrdinal);

    private static RolloutCheckpointInput CheckpointFor(
        CanonicalSourceInput source,
        RolloutMetadata metadata,
        int parserRevision,
        long nextOrdinal = 1)
    {
        var state = new RolloutParserState(
            true,
            metadata,
            ImmutableDictionary<string, string>.Empty,
            string.Empty,
            false,
            "unknown",
            RolloutForkReplayState.Inactive,
            "[1,0,0,0,1]",
            nextOrdinal,
            ImmutableSortedSet<string>.Empty,
            ImmutableSortedSet<string>.Empty,
            ServiceTier.Unknown,
            ImmutableDictionary<string, ServiceTier>.Empty);
        var json = RolloutParserStateCodec.Serialize(state);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
        return new RolloutCheckpointInput(
            source.FilePath,
            metadata.RolloutId,
            RolloutParserStateCodec.FormatRevision,
            parserRevision,
            new SourceIdentity(SourceIdentityKind.ConservativeStat, "test-identity"),
            source.SizeBytes,
            source.ModifiedAtEpochMs,
            source.ByteOffset,
            source.PrefixHash,
            json,
            hash,
            source.SizeBytes - source.ByteOffset,
            0,
            0,
            source.LastScannedAtEpochMs);
    }

    private static RekeyLegacyCanonicalRolloutInput LegacyRekeyInput(
        string legacyId,
        string actualId,
        CanonicalSourceInput source)
    {
        var metadata = Metadata with { ConversationId = actualId, RolloutId = actualId };
        return new RekeyLegacyCanonicalRolloutInput(
            legacyId,
            metadata,
            [Event(0, 2_000, "replacement")],
            source,
            4_000,
            CheckpointFor(source, metadata, 11));
    }

    private static RecoverableCanonicalSourceInput RecoverableSource(string path) => new(
        path, 1_200, 4_000, 1_200, "recovered-prefix", 5_000);

    private static SourceFileInput ToSourceFile(CandidateSourceInput source, string rolloutId) => new(
        source.FilePath, rolloutId, source.SizeBytes, source.ModifiedAtEpochMs,
        source.ByteOffset, source.PrefixHash, source.PrefixStatus,
        source.CanonicalStatus, source.IsPresent, source.LastScannedAtEpochMs,
        source.LastError);

    private static SqliteConnection Open(string databasePath)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            ForeignKeys = true,
            Pooling = false,
        }.ToString());
        connection.Open();
        return connection;
    }

    private static long ScalarLong(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static string ScalarString(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Assert.IsType<string>(command.ExecuteScalar());
    }

    private static IReadOnlyList<string> ReadStrings(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        var result = new List<string>();
        while (reader.Read())
        {
            result.Add(reader.GetString(0));
        }

        return result;
    }
}

internal sealed class TemporaryDirectory : IDisposable
{
    public TemporaryDirectory()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"codex-usage-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public void Dispose()
    {
        if (Directory.Exists(Path))
        {
            Directory.Delete(Path, recursive: true);
        }
    }
}
