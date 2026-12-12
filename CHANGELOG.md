# Changelog

All notable changes are documented in this file. Versions use Semantic Versioning.

## [0.3.43] - 2026-12-12

- 自动审批, `guardian`, 独立上下文压缩和记忆整理会话不再计入用量或费用, 也不出现在筛选和明细中. 普通会话中 `compacted` 前后的有效用量照常统计.
- 沿用 v0.3.42 的 schema v13 账本. 历史用量仅按已有标识过滤. 独立压缩和记忆整理从首次解析新来源时开始识别, 不回补或重扫旧日志.

## [0.3.42] - 2026-12-12

- 所有模型暂不计长上下文附加费, 历史费用同步按新规则重算. 概览和明细表移除长上下文倍率, 保留速度倍率.
- 新增 GPT-6.3 Astra 费用估算. 每 1M 非缓存输入, 缓存输入和输出 token 的 Standard 费率分别为 $8, $0.40 和 $40. Fast 为 2x, 不支持 Ultrafast.
- 新 GPT 型号可按原始 ID 独立筛选. 未定价的用量计入 token 总数, 在费用构成和模型表中单独标明.
- 启动时先显示已有账本, 后台分批校验历史记录. 拖动时间滑块时即时更新范围并合并查询, 松手后立即提交.
- 窗口失焦时尝试启用 Windows EcoQoS 并降低进程优先级. 最小化或隐藏到托盘时暂停仪表板查询, 后台采集继续运行.
- 账本从 schema v11 或 v12 升级到 v13 时只调整查询索引, 保留用量明细和 checkpoint. 旧版无法打开 v13, 如需回退请在升级前备份账本.

## [0.3.41] - 2026-11-18

- GPT-6.2 Astra 和 Sol 免长上下文加价, Ultrafast 统一按 6x 估算. Fast 按型号估算, 两款 GPT-6.2 模型为 2x, 较早的计费型号为 2.5x. 历史费用在查询时按新规则重算.

## [0.3.40] - 2026-11-18

- 支持 GPT-6.2 Astra 和 Sol 的用量归类、筛选和费用估算. Standard 每 1M input/cached input/output token 的费率分别为 Astra $8/$0.40/$40 和 Sol $2/$0.10/$10.
- 两款模型单次 input 超过 272K 时适用长上下文加价. Fast 为 2x, Ultrafast 按事件时间在太平洋时间 2027-03-01 前为 3x, 自当日起为 6x.

## [0.3.39] - 2026-10-27

- 支持 GPT-6.1 Terra 费用估算, Standard 每 1M input/cached input/output token 分别为 $1/$0.05/$5; 超过 272K input 时适用长上下文加价.

## [0.3.38] - 2026-10-23

- 将 GPT-6 Astra 和 GPT-6.1 Sol 的 Ultrafast 估算倍率从 6x 调整为 8x, 历史费用在查询时按新倍率重算.

## [0.3.37] - 2026-10-18

- 删除概览中的 token 指标行, 仅保留基准费用, 实际费用, 长上下文费用倍率和加速费用倍率.
- 保留 22 号概览数值字体; token 明细仍可在模型和执行主体表中查看.

## [0.3.36] - 2026-10-18

- 概览固定为两行, 第一行显示总 TOKEN, 无缓存输入, 缓存输入, 输出和思考输出.
- 第二行显示基准费用, 实际费用, 长上下文费用倍率和加速费用倍率.
- 概览数值字体从 26 调整为 22, 为每行指标保留更多空间.

## [0.3.35] - 2026-10-14

- 支持 GPT-6 Astra 和 GPT-6.1 Sol 的 Ultrafast, 以 Standard API 基准费率的 6x 估算.
- GPT-6.1 Sol 继续不叠加长上下文加价, Fast 继续使用现有 2.5x 估算.
- 速度费用倍率统一展示 Fast 和 Ultrafast 加价, 升级后重解析可读历史以识别 Ultrafast.

## [0.3.34] - 2026-10-12

- 取消本应用 GPT-6.1 Sol 的长上下文加价, 所有上下文长度统一使用每 1M input/cached input/output token 的 `$2/$0.10/$10` 基准费率.
- 历史 GPT-6.1 Sol 费用在查询时自动按新策略重算, 无需数据库迁移或重新采集. 该模型的长上下文费用倍率为 1x, Fast 仍按现有约定估算为 2.5x.

## [0.3.33] - 2026-10-03

- 完整撤销 v0.3.32 新增的 Fast 时间收益估算, 包括推理活动解析, 存储, 估算和 dashboard 展示, 恢复 v0.3.31 行为.
- 保留 v0.3.31 的 Fast 模式用量记录, 2.5x 费用估算和长上下文费用倍率, 原始 token 数和去重计费规则保持不变.
- 将应用和安装包版本提升至 v0.3.33, 使已安装 v0.3.32 的用户可通过自动更新升级.

## [0.3.32] - 2026-10-03

- 新增离线 Fast 推理时间减少估算,按相同 raw model,已知 reasoning effort 和体积估算方法的普通模式样本对照,保留负值与可对照 Fast 活动样本覆盖.可包含子代理推理,不代表整轮任务的墙钟时间减少.
- 新增推理与正文活动的普通/Fast 速度明细,显示加权速度,中位数和样本数.推理使用密文长度代理,正文使用 UTF-8 bytes,速度不代表 API tokens/s,估算不代表因果收益.
- 升级后自动回填可读的历史 source.活动 ledger 仅保存数值计时,体积和归因,不存储正文或推理密文,原始 token 数和费用统计保持不变.

## [0.3.31] - 2026-10-03

- 新增 Fast 模式用量记录和费用估算. 按本应用约定使用 Standard 基准费率的 2.5x, 与长上下文加价叠加, 原始 token 数保持不变.
- 汇总, 模型和执行主体明细分别显示长上下文费用倍率与 Fast 费用倍率, 混合模式按费用加权显示.
- 升级后自动重解析可读的历史 rollout, 保留正确的子线程设置归属并避免重复计费. 缺失或无法识别的模式不推断, 不统计 credits.

## [0.3.30] - 2026-09-30

- Added GPT-6.1 Sol to API-equivalent token cost estimates, model filters and dashboard model views with fixed Standard API rates of `$2/$0.1/$10` per 1M uncached input, cached input and output tokens.
- Applied the existing full-request long-context multipliers above 272K input tokens. Existing ledger entries are automatically reclassified and priced when queried, without a database migration or source rescan.

## [0.3.29] - 2026-09-23

- Added GPT-6 Sol and GPT-6 Luna to API-equivalent token cost estimates and dashboard model views with fixed Standard API rates of `$2/$0.2/$10` and `$0.1/$0.01/$0.5` per 1M uncached input, cached input and output tokens.

## [0.3.28] - 2026-09-05

- Added `gpt-6-astra` accounting with fixed Standard API rates of `$10/$1/$50` per 1M uncached input, cached input and output tokens.
- Applied the existing full-request long-context multipliers to GPT-6 Astra and surfaced it before GPT-5.6 Sol in dashboard model views.
- Migrated the application and supported build environment from .NET 8 to .NET 10.
- Upgraded `Microsoft.Data.Sqlite` to `10.0.11` and resolved the SQLite native dependency audit blocker.

## [0.3.27] - 2026-09-02

- Fixed forked main task identity so paginated forks retain their own `ConversationId` and appear in the main-thread filter while remaining linked to the source task.
- Bumped the rollout parser revision so existing rev19 ledgers automatically reparse fork metadata without duplicating usage accounting.

## [0.3.26] - 2026-09-01

- Restored complete collection after validated oversized `item_completed` records without weakening fail-closed handling for unknown or accounting-critical records.
- Added paginated rollout segment identity and parent-chain attribution so every continuation is counted once under its root conversation.
- Recovered watcher health through bounded source retries and backoff-controlled reconciliation instead of remaining permanently degraded.
- Surfaced active source conflicts in dashboard health diagnostics.

## [0.3.25] - 2026-09-01

- Fixed GPT-5.6 API-equivalent estimates to use the standard prices in OpenAI's 2026-07-30 price-performance announcement.
- Documented that displayed USD values do not represent Plus/Pro subscription charges and do not add a separate Codex cache-write fee.

## [0.3.24] - 2026-09-01

- Fixed upgrades and repairs into an existing dedicated directory being rejected by the installer path validator.
- Hardened installer regression execution to wait for child completion and fail on non-zero exit codes.

## [0.3.23] - 2026-08-31

- Fixed clean installs rejecting the default non-existent `%ProgramFiles%\Codex Usage Desktop` directory while retaining dedicated-directory validation.
- Report the published WinUI payload size on the installer Components page instead of `0 KB`.

## [0.3.22] - 2026-08-31

- Classified Codex Guardian review rollouts as a dedicated `guardian_review` thread type with the `guardian` role, including automatic historical ledger re-attribution.
- Grouped `codex-auto-review` and other non-GPT-5.4, GPT-5.5, or GPT-5.6 models into the unpriced `Others` category.

## [0.3.21] - 2026-08-27

- Classified `agent_created_thread` sessions as main threads so they appear in main-thread filtering and aggregate descendant usage.

## [0.3.20] - 2026-08-19

- Fixed filter refresh stalls caused by a recursive SQLite query performance regression.
- Preserved nested subagent traversal and historical main-thread parent attribution while restoring responsive query execution.

## [0.3.19] - 2026-08-19

- Fixed main-thread filtering and recent-activity ordering to include nested subagents at any depth.

## [0.3.18] - 2026-08-18

- Removed the top-level unpriced summary card while retaining underlying unpriced accounting.
- Fixed system-tray mouse and keyboard selection to restore and activate the window while preserving the context menu and tooltip.

## [0.3.17] - 2026-08-18

- Applied full-request long-context pricing when GPT-5.4, GPT-5.5, or GPT-5.6 input exceeds 272K tokens: input and cached input use 2x rates, while output uses 1.5x.
- Added baseline cost, actual cost, and long-context multiplier reporting, including model and thread-role table multipliers and actual-cost shares.
- Kept Codex cache-write input tokens free of an independent surcharge and streamlined the dashboard cost summary.

## [0.3.16] - 2026-08-14

- Removed the realtime voice-session summary from the dashboard while retaining collector accounting and deduplication behavior.

## [0.3.15] - 2026-08-11

- Stabilized main-thread filtering across refreshes and rapid query changes; recent choices retain full `ConversationId` identity.
- Added visible invalid UUIDv7 validation and normalization to the main-thread input without silently clearing the applied filter.
- Expanded visible main-thread ID prefixes to 12 characters so recent threads remain distinguishable.
- Made pointer presses outside the main-thread input immediately close suggestions and move focus away, including custom title-bar input.

## [0.3.14] - 2026-08-08

- Added a dedicated thread-count column to the "By thread type and role" table. Main threads are counted by unique `ConversationId`; subagents and unknown threads are counted by unique `RolloutId`, all within the active filters.

## [0.3.13] - 2026-08-08

- Replaced path search with an exact main-thread filter that accepts a complete UUIDv7 session ID,includes all descendant-agent usage,and has a dedicated clear action.
- Added a recent-main-thread dropdown with up to 20 choices ordered by activity.The labels use `project name - ID prefix - title`,where the project name comes from the main session `session_meta.cwd` directory name and the title comes from the authoritative `thread_name` in `session_index.jsonl`.

## [0.3.9] - 2026-08-06

- Unified the command bar's font, font size, and vertical alignment.
- Removed the manual sync and CSV export commands from the command bar.
- Added clear user feedback after a manual update check, including confirmation when the installed version is current.
- Distinguished routine data updates from actionable retry and degraded collector states.

## [0.3.8] - 2026-08-06

- Improved diagnostics layout with a wider value column, 32 px column spacing, and wrapping for long values.

## [0.3.7] - 2026-08-04

- Widened the diagnostics panel's first column to keep its labels readable.

## [0.3.6] - 2026-08-01

- Made the collector status header use concise user-facing descriptions instead of technical phase and reconciliation text.
- Expanded the diagnostics panel to use the available window width while preserving responsive horizontal scrolling.

## [0.3.5] - 2026-08-01

- Installer process shutdown no longer recursively kills its own in-app update launcher.

## [0.3.4] - 2026-08-01

- Installer upgrades now directly replace the legacy payload without creating or restoring a ledger backup.
- Self-contained publish now removes unused Windows AI/ML native runtime assets, including ONNX Runtime and DirectML.
- Installer builds now create and validate a 7-Zip LZMA2 payload, embed it with the standalone `7zr.exe` extractor, and avoid NSIS double compression.
- The installer finish-page run option is now checked by default for new installs.

## [0.3.3] - 2026-08-01

- Default the installer start-at-sign-in option to checked for new installations while preserving the existing choice during upgrades.
- Simplified the cost composition legend to show percentages without repeating prices.
- Added update download progress feedback to the desktop command bar.

## [0.3.2] - 2026-08-01

- Enlarged the cost composition price total, legend labels, and color swatches while preserving the compact responsive layout and safe wrapping at the minimum window width.
- Added the current software version to the native title bar and ignored Python cache artifacts in the repository.

## [0.3.1] - 2026-08-01

- Added SHA-256-only GitHub Release checks and downloads for the unsigned experimental update channel. Metadata is checked at startup and every six hours; installer launch requires explicit confirmation plus a final local SHA-256 and generation check.

- Added safe automatic ledger recovery for stable same-source canonical rollout rewrites, while preserving conflicts for ambiguous changes and keeping Codex JSONL read-only.
- Reduced collector CPU spikes with deduplicated watcher-path batches, bounded retries, non-reentrant sliced inventories and a guaranteed fresh trailing inventory for manual sync.
- Added cooperative 256 KiB or 256-record parser yields and chunked full-content hashing. Full snapshots still retain complete source buffers, and synchronous parsing of one oversized JSON record remains non-preemptible.

## [0.2.6] - 2026-07-27

- Fixed dashboard scroll jumps caused by restoring dynamic filter focus during background refreshes.
- Fixed GPT realtime voice rollouts being classified as unknown threads, including automatic ledger reattribution for existing records.

## [0.2.5] - 2026-07-21

- Changed NSIS-installed Windows updates to download, verify, silently install, and restart from the dashboard instead of opening a GitHub Release page.

## [0.2.4] - 2026-07-20

- Changed the shortest continuous time-range anchor from one hour to 30 minutes.

## [0.2.3] - 2026-07-20

- Changed Windows Startup launches to open directly in the notification area instead of showing the dashboard.

## [0.2.2] - 2026-07-18

- Fixed manual main-thread fork accounting so replayed ancestor usage is excluded while post-fork usage is collected.
- Added conservative replay-boundary validation, incremental collector coverage and automatic parser revision rebuilding for existing rollouts.

## [0.2.1] - 2026-07-17

- Corrected Codex subscription API cost estimates to always use base token rates without a long-context premium.

## [0.2.0] - 2026-07-16

- Added automatic GitHub Release checks at startup and every four hours, with a user-initiated download-page link.

## [0.1.0] - 2026-07-16

- Added Windows portable and NSIS packaging workflows.
- Added LocalAppData ledger migration and Windows Startup shortcut controls.
