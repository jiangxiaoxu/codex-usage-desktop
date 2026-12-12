# Codex Usage Desktop

`Codex Usage Desktop` 是一个纯 .NET 10 / WinUI 3 的本地 Windows 审计应用,用于统计 Codex token 用量并估算 API token 费用.界面使用 XAML 和 Windows App SDK,不嵌入 WebView2,也不加载 remote content.应用在本地处理 rollout 数据,不会上传用量.

**本版本对所有模型暂不计长上下文附加费.** 历史记录和新增用量都按同一套规则估算,保留 Fast 和 Ultrafast 的速度倍率.估算费用不代表 Plus/Pro 订阅账单.

每 1M 非缓存输入,缓存输入和输出 token 的 Standard 基准费率依次为 GPT-6.3 Astra 和 GPT-6.2 Astra `$8/$0.40/$40`,GPT-6.2 Sol `$2/$0.10/$10`.其他型号和速度倍率见[费用模型](docs/cost-model.md).费率参考 [OpenAI API Pricing](https://developers.openai.com/api/docs/pricing),不随促销或调价自动变化.

![顶部操作与筛选界面](assets/dashboard-preview.jpg)

![汇总指标与费用构成](assets/dashboard-details.jpg)

## 架构

```text
src/CodexUsage.App/             WinUI 3 shell,XAML,view model,Windows integration
src/CodexUsage.Application/     lifecycle,query orchestration
src/CodexUsage.Infrastructure/  collector,watcher,SQLite ledger,path policy
src/CodexUsage.Domain/          validated rollout parsing,accounting,filtering
tests/                          Domain,Infrastructure,Application,App tests
CodexUsageDesktop.sln           solution entry
```

一个 .NET process 承载原生 UI、application service 和后台 collector.耗时采集不在 UI thread 中运行,界面只绑定类型化 view model.

## 主要能力

- 只读观察 `%USERPROFILE%\.codex\sessions` 和 `%USERPROFILE%\.codex\archived_sessions`.`agents` 不参与采集,但属于同一禁止写入边界.
- watcher 从首条通知起合并 250 ms 内的重复路径,持续写入不会推迟本轮处理.每批最多处理 16 个路径.
- 启动时可先查看已有账本,后台分批验证 checkpoint 并盘点源文件.每 5 分钟兜底盘点一次,标题未变时不重复写入.使用最近几小时等滚动时间范围时,可见窗口会在成功盘点后更新统计范围.
- canonical active/archive promotion 不重复计费.稳定候选只有在 metadata exact 且 semantic relation 为 `Equal` 或 `Extension` 时才可自动恢复;恢复只更新应用 ledger,不会修改 Codex source.
- 按模型,实际角色,主线程和时间范围筛选并汇总 token 与费用.主线程 `AutoSuggestBox` 最多显示最近活动时间倒序的 20 项,格式为 `项目名 - 短 ID - 标题`.项目名取自 main session `session_meta.cwd` 的目录名,标题取自 `session_index.jsonl` 的权威 `thread_name`.也可手动输入完整 UUIDv7 session ID 或使用清空按钮取消筛选.合法输入会规范化.非空非法输入显示红色验证状态并保留已应用的筛选.筛选以精确的主线程 `ConversationId` 为根,归集其全部后代 event.
- 自动审批 (`codex-auto-review`),`guardian`,独立上下文压缩和记忆整理会话不计入调用次数,token,速度统计,费用或未定价用量,也不出现在筛选和明细中.普通会话中的 `compacted` 标记不影响前后有效用量.
- 纳入统计的 GPT 型号按完整 ID 展示,包括 `gpt-reserve`.`source_model=unknown` 单列为 `Unknown attribution`,其余非 GPT 型号归入 `Others`.费用构成和模型表标明未定价的 token 数.
- `reasoning_output_tokens` 已包含在输出中,cache write 不单独计费.速度设置取自所属线程的 rollout,模式未知时只计基准费用.原始 token 数不变.
- GPT-6.3 Astra 和 GPT-6.2 Astra/Sol 的 Fast 按 2x 估算,其他已定价型号按 2.5x 估算.Ultrafast 仅为 GPT-6.2 Astra/Sol (6x),GPT-6 Astra 和 GPT-6.1 Sol (8x) 计价.GPT-6.3 Astra 不支持 Ultrafast.

## 数据目录与安全边界

以下目录是严格只读 source:

```text
%USERPROFILE%\.codex\sessions
%USERPROFILE%\.codex\archived_sessions
%USERPROFILE%\.codex\agents
```

应用不会在这些目录内创建、修改、加锁、重命名、删除、截断、修复或移动文件.SQLite lock 只作用于应用自己的 ledger.

```text
Default:  %LOCALAPPDATA%\Codex Usage Desktop\usage.sqlite
Override: %CODEX_USAGE_DATA_DIR%\usage.sqlite
```

`CODEX_USAGE_DATA_DIR` 必须是应用可写且不位于受保护目录内的绝对目录.ledger、更新下载 cache 和 migration staging 均受 resolved-path boundary 检查.

v0.3.43 沿用 v0.3.42 的 schema v13 账本.历史自动审批和 `guardian` 用量仅按账本已有的型号,线程类型或角色过滤.首次解析新来源时才识别独立压缩和记忆整理会话.缺失的历史来源不推断,不回补,也不为此重扫旧日志.

首次打开 schema v11 或 v12 账本时自动升级到 v13.建索引需要一些时间和磁盘空间.如需回退到仅支持 v11 或 v12 的版本,请在升级前退出应用并[备份账本](docs/operations.md#ledger-and-backup).

从旧 release 目录复制 ledger 时,先退出应用,然后运行 `scripts/migrate-usage-ledger.ps1 -WhatIf` 预览.该工具要求确认、创建校验过的备份且不删除 source.

## 构建与测试

需要 Windows 11、.NET 10 SDK、Windows 10/11 SDK 和可 restore 的 Microsoft Windows App SDK.从仓库根目录运行:

```powershell
dotnet restore CodexUsageDesktop.sln
dotnet build CodexUsageDesktop.sln -c Release --no-restore
dotnet test CodexUsageDesktop.sln -c Release --no-build
dotnet format CodexUsageDesktop.sln --verify-no-changes
git diff --check
```

生成 x64 全用户安装包:

```powershell
pwsh -NoProfile -File .\scripts\build-installer.ps1 -Version 0.3.43 -AutoDetectDependencies
```

`-AutoDetectDependencies` 查找本机已有的 .NET 10 SDK,NSIS 3.x `makensis.exe` 和 7-Zip Extra 的 `7za.exe`,`7zr.exe`.脚本不会下载或安装构建工具.若 7-Zip Extra 位于非标准目录,追加 `-DependencySearchDirectory 'D:\tools\7-Zip'`.多个目录使用逗号数组或分号分隔.脚本先生成 unpackaged,self-contained 的 WinUI 3 publish,再用 7-Zip LZMA2 生成 payload archive,最后使用 NSIS 3.x 生成 `release\winui-installer\codex-usage-desktop-setup-0.3.43-x64.exe`.目标计算机无需预装 .NET 或 Windows App SDK runtime.安装范围为全用户,默认写入 `%ProgramFiles%\Codex Usage Desktop`,因此安装,升级和卸载会触发 UAC.

安装器会在替换 payload 前终止正在运行的 Codex Usage Desktop process,并只删除当前 WinUI payload 的已知文件.卸载器默认只移除程序、快捷方式、自启动 entry 和 uninstall registration,不会删除 LocalAppData ledger.

更新检查是 SHA-256 实验功能,仅访问固定的 GitHub Releases endpoint.启动后和每 6 小时的自动检查只读取 metadata;它只接受 `jiangxiaoxu/codex-usage-desktop` 的严格 SemVer release、唯一 x64 installer asset 和 GitHub 提供的 SHA-256 digest.下载完成后,用户必须在“运行安装器”警示 dialog 中明确确认;应用会重新校验 LocalAppData 安装包 SHA-256 和当前 metadata generation,成功后才启动 setup.NSIS 安装器随后会结束当前应用和 collector process 以完成升级.

## Windows lifecycle

应用通过当前用户的 HKCU Run entry 管理开机自启动,安装器会保留或迁移旧版选择.窗口失焦时尝试启用 Windows EcoQoS 并降低进程优先级,重新激活时恢复正常调度.最小化或关闭到托盘后继续采集,暂停仪表板查询,重新显示时按当前筛选刷新.通过托盘的 `退出` 停止采集并完成 ledger checkpoint.

## 文档

- [Native GUI quick guide](README_GUI.md)
- [Architecture](docs/architecture.md)
- [Cost model](docs/cost-model.md)
- [Data safety](docs/data-safety.md)
- [Operations](docs/operations.md)
- [Testing](docs/testing.md)

## License

This project is licensed under the [MIT License](LICENSE).
