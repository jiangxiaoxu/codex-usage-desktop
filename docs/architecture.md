# Architecture

## Scope

Codex Usage Desktop 是本地 .NET 10 / WinUI 3 application.它只读观察 `%USERPROFILE%\.codex` 下的 rollout JSONL,将 normalized usage records 写入应用自己的 SQLite ledger,并显示 token 与标准 API 费用估算.应用不使用 WebView2,不加载 remote content,也不上传观测数据.

## Process and data flow

```text
Codex sessions / archived_sessions JSONL
                | read-only stat/open/read
                v
UsageCollector -> RolloutParser -> UsageStore -> usage.sqlite
      |               |              |
      |               v              v
      |          UsageEvent      query
      v                              |
DashboardApplicationService --------+
                |
                v
DashboardViewModel -> WinUI 3 XAML
```

这些 component 位于一个 native .NET process 中,但职责边界保持独立:

- `CodexUsage.App` 拥有 WinUI lifecycle、window、tray、HKCU Run startup、native dialogs 和 UI dispatcher.
- `CodexUsage.Application` 编排 collector、query 和 platform service,并向 UI 暴露类型化 contract.
- `CodexUsage.Infrastructure` 拥有 FileSystemWatcher、collector actor、SQLite access 和 protected-path policy.
- `CodexUsage.Domain` 验证不受信任 JSONL,执行 canonicalization、filtering 和 accounting.

UI 不直接打开 rollout 或 SQLite.耗时任务不占用 UI thread;Application layer 将不可变 snapshot dispatch 回 view model.

## Lifecycle and Windows integration

应用使用单实例协调.再次普通启动会激活现有窗口.HKCU Run 启动可直接进入托盘,此时启动采集,首次显示窗口时才查询仪表板.关闭窗口只隐藏到托盘,通过托盘的 `退出` 停止采集并完成 WAL checkpoint.

`DashboardWindowActivity` 根据可见性,激活和最小化状态选择进程调度模式.窗口可见且处于激活状态时,`WindowsProcessEfficiencyMode` 尝试关闭 EcoQoS 并恢复 `Normal`.失焦,最小化或隐藏时尝试启用 EcoQoS 和 `BelowNormal`.失焦但仍可见时继续刷新,最小化或隐藏时取消仪表板查询,恢复显示时按当前筛选补查.

应用以 unpackaged、self-contained 的 win-x64 payload 发布,由 NSIS 提供全用户 setup、Program Files ownership、快捷方式、自启动和卸载.安装器在替换当前 WinUI payload 前结束当前 process,而 WinUI 卸载 manifest 默认不删除应用数据.SHA-256-only GitHub Release metadata check 在启动后和每 6 小时运行;应用内 launch 需要用户确认并在 Process.Start 前复验下载文件和 metadata generation.NSIS 负责结束当前 process.

## Collection actor

`UsageCollector` 通过单消费者 channel 串行化状态变更.FileSystemWatcher 回调只规范化路径并入队.首条通知开启固定的 250 ms 收集窗口,后续通知按路径去重,不延后截止时间.每批最多处理 16 个路径.失败路径使用有界指数退避,新通知不重置退避.在 watcher 正常且没有冲突的情况下,只要所有待重试路径都在允许次数内且已调度或正在执行,就显示 `Retrying`.watcher 异常,源文件冲突或重试耗尽时状态为 `Degraded`.

启动时批量读取 canonical 路径,打开 watcher 后即可查询已有账本.首次盘点分批加载和验证 checkpoint,在分片间处理查询和状态请求.长批次处理中约每 250 ms 发布已提交的用量变化,批次结束后立即发布剩余变化.后续每 5 分钟兜底盘点一次,盘点不重入.目录按广度优先枚举,解析和哈希分片执行.

每次读取稳定的 `session_index.jsonl` 快照后,将其 SHA-256 与本次运行中上一次成功同步的哈希值比较.内容相同则跳过解析和标题同步,否则只更新实际变化的主线程标题.权威索引可以清空已移除的标题,含无效记录的索引保留无法确定的旧标题.无变化的盘点不会因标题同步推进 `UsageRevision`.

collector 记录 source size、mtime、committed byte offset 和 consumed prefix boundary hash.稳定读取使用 stat-before/read/stat-after.追加读取先验证既有 boundary;验证失败时执行完整 reparse.

`rollout_checkpoints` 只为当前 canonical source 保存 restart state.它包含 checkpoint/parser revision,Windows file ID,observed stat,最后完整换行 offset,64 KiB boundary hash,完整强类型 `RolloutParserState` JSON 及 SHA-256,partial tail,oversized opaque count 和 legacy all-NUL padding count.full replace 与 append 都在 event/source/checkpoint 同一 transaction 中提交,transaction 成功后才更新进程内 runtime.

恢复时核对 canonical 路径,rollout,revision,状态哈希,事件数和序号,文件身份,长度,mtime 及边界哈希.从上次完整换行的位置向前查找最近的有效 `token_count`,与累计快照和账本末行核对.反向查找复用 64 KiB 边界数据,按需向前分块读取,上限 64 MiB.验证成功后才恢复解析状态并继续读取追加内容.截断,改写或校验失败时转入完整对账.未完成的 JSONL 行留在尾部等候后续追加.

## Canonicalization and recovery

每个 rollout 在 ledger 中只有一个 canonical source.active 与 archived copy 因此不会重复计费.自动恢复只更新应用拥有的 SQLite ledger,永不修改 Codex JSONL.候选必须通过双重稳定快照,metadata 与 canonical identity exact match,并且 semantic relation 为 `Equal` 或 `Extension`.

- 安全候选按 `Extension` 优先于 `Equal`,稳定 byte length 较长优先,再按 mtime 和 path 确定性排序.
- 选定候选与 canonical rollout 在单一 SQLite transaction 中完成 event、source metadata 和精确 conflict-source demotion.
- 如果 changed path 的 rollout ID 已变化,旧 rollout 只可从安全 fallback 恢复,changed path 作为新 rollout 独立解析.
- `Shorter`、`Diverged`、attribution 不一致、malformed、unstable 或无法建立信任的候选不进入 ledger replacement.

无法安全恢复时保留最后有效的账本并后台重试.页头和健康诊断显示冲突数,具体文件信息保留在本地账本.

source 消失时仅标记 absent,已经记账的历史 event 保留.parser revision 变化时,当前可发现 rollout 逐个 transaction rebuild.所有候选成功后才推进 revision marker.

## Parser and accounting

parser 只接受 newline-terminated JSONL record,尾部 partial line 延后处理.普通 `JsonDocument` 解析保持 1 MiB 单 record 上限.完整但超限的 record 由 `Utf8JsonReader` 遍历并验证整行 JSON 语法,只对明确白名单中的非计费,非归因 opaque record 安全跳过.`token_count`,session/context/role/model/identity,未知,歧义或 malformed 超限 record 使整个 source 保持 unsafe.安全跳过的记录写入诊断计数,不妨碍其余用量导入和成功对账.

legacy filesystem padding recovery 只接受长度大于 0 且每个 byte 都是 `0x00` 的完整物理 JSONL record.该 record 不参与 type,accounting 或 context,跳过次数保存在本地诊断和 checkpoint 中.混合 NUL,whitespace+NUL 及其他 malformed record 仍 fail closed.

invalid token relationship、zero-breakdown snapshot、相邻 complete cumulative duplicate 和 fork replay 被排除.`reasoning_output_tokens` 必须不大于 `output_tokens`,`cached_input_tokens` 必须不大于 `input_tokens`.

首次解析新来源时,解析器依据 `session_meta.payload` 识别独立的上下文压缩和记忆整理会话.`source.subagent=compact` 表示上下文压缩.`source.subagent`,`source.internal` 或 `thread_source` 取值为 `memory_consolidation` 表示记忆整理.解析器跳过这些会话的 `token_count`.普通会话的 `compacted` 标记和子代理角色名不用于识别独立维护会话.本次规则变更不触发旧来源重解析或历史回填.

`thread_source=guardian_review`,`source.internal=guardian` 或 `source.subagent.other=guardian` 标识审批线程.型号为 `codex-auto-review`,线程类型为 `guardian_review` 或角色为 `guardian` 的用量均排除,包括旧账本中已有这些标识的记录.排除范围覆盖调用次数,token,速度统计,费用,未定价用量,筛选项和明细.普通 reviewer 照常统计.

## SQLite ledger

`UsageStore` 管理 `usage.sqlite` 和 schema version.ledger 存储 rollouts、usage events、source state、restart checkpoints、collector runs、diagnostics 和 collector state.写操作使用 transaction,SQLite 启用 foreign keys、WAL 和 5 second busy timeout.clean shutdown 执行 SQLite WAL checkpoint.

```text
Default:  %LOCALAPPDATA%\Codex Usage Desktop\usage.sqlite
Override: %CODEX_USAGE_DATA_DIR%\usage.sqlite
```

data directory 与 Program Files install location 解耦,并且不得 resolve 到受保护 Codex source tree.

## Dashboard queries

一次 collector 请求返回用量分组,最近主线程和采集状态.SQLite 先按 `[startUtc,endUtc)` 和主线程范围筛选,再按 rollout,原始型号和速度模式分组.Domain 一次遍历计算汇总和明细,模型和执行主体候选均保留整个时段和主线程范围.未配置费率的 GPT ID 可以单独筛选.所有模型暂不计长上下文附加费.历史记录在查询时按当前费率重算,无需提升 parser revision.

schema v13 的覆盖索引包含分组所需的 token 字段,查询无需读取事件签名.主线程相同,时间边界没有跨过事件且相关数据未变化时,可以复用最近一次分组结果.未指定主线程的多日查询按 UTC 日分段,范围移动时复用重叠的完整日期段.已有 rollout 在查询范围内补写用量时,只重算涉及的日期段.归属信息变化时重新查询整个范围.这不改变 SGT 筛选的起止时刻.最近主线程列表单独缓存,rollout 或标题发生变化时重新计算.查询取消可中断 SQLite 读取.

## Presentation contract

窗口最小值为 `900 x 720 DIP`.Wide 为 `>=1280`,Medium 为 `1000-1279`,Compact 为 `<1000`.两张明细表在 `>=1440` 时并排显示.时间,模型,执行主体和主线程四个顶层筛选各占一行.主线程使用可编辑下拉,最多显示最近活动时间倒序的 20 项,格式为 `项目名 - 短 ID - 标题`.项目名取自 main session `session_meta.cwd` 的目录名,标题取自 `session_index.jsonl` 的权威 `thread_name`.可手动输入完整 UUIDv7 session ID,并可清空以取消筛选.匹配以精确的主线程 `ConversationId` 为根,归集全部子代理 event.模型优先显示 GPT-6.3 Astra,GPT-6.2 Astra 和 GPT-6.2 Sol,`Others` 和 `Unknown attribution` 排在最后.页面只有一个纵向 scroll owner,各 table 仅在宽度不足时拥有独立横向 scroll owner.

滑块即时更新标签,拖动期间以 125 ms 合并查询,松手,点击或按键时立即提交.模型和执行主体选项以 50 ms 合并变化,主线程或日期筛选立即调度查询.后台用量变化从首条通知起合并约 350 ms 后刷新,不取消用户查询.成功盘点后,滚动时间范围会随当前时间推进,自定义日期不触发该补查.
