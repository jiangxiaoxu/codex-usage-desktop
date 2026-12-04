# Codex Usage Desktop Native GUI

GUI 是纯 WinUI 3 desktop application.XAML、WinUI controls 和类型化 C# view model 运行在同一 .NET 10 process 中.项目不使用 WebView2,不加载 remote content,collector 和 SQLite access 不进入 UI thread.

## 开发运行

前置环境:

- Windows 11.
- .NET 10 SDK.
- Visual Studio 2022 或更新版本,包含 .NET desktop、C++ desktop 和 Windows SDK build tools.
- 可由 NuGet restore 的 Microsoft Windows App SDK.

打开 `CodexUsageDesktop.sln`,选择 x64 并将 `CodexUsage.App` 设为 startup project.命令行验证:

```powershell
dotnet restore CodexUsageDesktop.sln
dotnet build CodexUsageDesktop.sln -c Debug --no-restore
dotnet test CodexUsageDesktop.sln -c Debug --no-build
dotnet format CodexUsageDesktop.sln --verify-no-changes
```

## Native installer

使用 `-AutoDetectDependencies` 可查找本机已有的 .NET 10 SDK、NSIS 3.x `makensis.exe` 和 7-Zip Extra 的 `7za.exe`、`7zr.exe`;脚本不会下载或安装构建工具.生成 unpackaged、self-contained 的 x64 WinUI 3 应用和全用户 installer:

```powershell
pwsh -NoProfile -File .\scripts\build-installer.ps1 -Version 0.3.41 -AutoDetectDependencies
```

7-Zip Extra 位于非标准目录时,追加 `-DependencySearchDirectory 'D:\tools\7-Zip'`;多个目录使用逗号数组或分号分隔.setup 输出位于 `release\winui-installer\codex-usage-desktop-setup-0.3.41-x64.exe`.构建会先用 7-Zip 生成并校验 payload archive,再生成唯一 pending EXE;仅在 `makensis` 成功且 pending EXE 存在并非空时,再同卷原子发布正式 setup;失败不会覆盖已有 setup.同一 workspace 的 installer build 必须串行执行.它将 self-contained payload 安装到 `%ProgramFiles%\Codex Usage Desktop`,目标计算机不需要预装 .NET 或 Windows App SDK runtime.安装范围为全用户,安装、升级和卸载需要 UAC.

setup 会在替换当前 WinUI payload 前检测并强制终止正在运行的 Codex Usage Desktop process.卸载 WinUI 3 默认不删除 LocalAppData ledger.用户可显式检查 GitHub Release,实验通道在下载时校验 SHA-256;运行前需要在警示 dialog 中确认并再次校验文件,随后 NSIS 结束当前应用和 collector process.

## 数据边界

应用只读观察 `%USERPROFILE%\.codex\sessions` 和 `%USERPROFILE%\.codex\archived_sessions`.`%USERPROFILE%\.codex\agents` 不参与 collector inventory,但同样禁止写入、锁定、重命名、删除、截断、修复或移动.

```text
Default:  %LOCALAPPDATA%\Codex Usage Desktop\usage.sqlite
Override: %CODEX_USAGE_DATA_DIR%\usage.sqlite
```

override 必须是受保护 Codex tree 以外的绝对可写目录.更新下载和迁移路径经过同一类 resolved-path validation.

## 后台采集与 CPU 策略

- FileSystemWatcher callback 仅规范化路径并入队.
- 文件事件从首个通知起合并 250 ms 并按路径去重.长批次在分片让出执行权时限频发布已入库的变更.
- 兜底 inventory reconciliation 每 5 分钟运行一次,采用分片 enumeration、分片 parsing、cooperative cancellation 和主动 yield.
- source conflict 恢复只写应用 ledger.稳定候选必须 metadata exact,且 semantic relation 为 `Equal` 或 `Extension`;多个安全候选按确定性规则选择.
- unsafe、`Shorter`、`Diverged`、attribution 不一致或不稳定候选保留最后有效 ledger,记录内部 degraded/diagnostic 并后台重试.GUI 不显示 source conflict.

这些策略降低峰值和长期后台消耗,但不承诺固定 CPU 百分比.首次建库、文件数量、单条 JSON 大小和磁盘 cache 仍会影响瞬时负载.

窗口失焦后的 Efficiency Mode / process priority 调整仍 deferred,不属于当前交付能力.

## 原生界面与 lifecycle

- Native title bar 和 CommandBar 提供更新和 startup control.
- Native title bar 显示当前软件版本,版本号来自程序集 metadata.
- Collector health 展示 watcher、offline gap、retry、reconciliation 和 ledger 状态,不展示 source conflict.
- 最小窗口为 `900 x 720 DIP`.Wide 为 `>=1280`,Medium 为 `1000-1279`,Compact 为 `<1000`;两张明细表在 `>=1440` 时并排显示.
- 时间、model、执行主体和主线程四个顶层筛选各占一行.主线程使用 `AutoSuggestBox`,最多显示最近活动时间倒序的 20 个选项.选项格式为 `项目名 - 短 ID - 标题`,项目名取自 main session `session_meta.cwd` 的目录名,标题取自 `session_index.jsonl` 的权威 `thread_name`.可手动输入完整 UUIDv7 session ID,使用清空按钮取消筛选.合法输入会规范化.非空非法输入显示红色验证状态并保留已应用的筛选.筛选以精确的主线程 `ConversationId` 为根,归集全部后代 event.GPT-6.2 Astra 和 Sol 依次排在模型列表和筛选选项的最前面.`guardian_review` 在执行主体 table 中独立显示,角色为 `guardian`.
- 概览仅保留一行费用指标,依次显示基准费用,实际费用,长上下文费用倍率和加速费用倍率.概览中的加速费用倍率与明细表的速度费用倍率含义相同.
- 页面只允许一个纵向滚动容器;每个 table 在宽度不足时拥有独立横向滚动,不得引入嵌套纵向滚动.
- 时间滑块在拖动期间合并查询,松手、点击或按键后立即提交.统计在 SQLite 按相同计费条件分组后交给 Application layer 汇总,结果通过 UI dispatcher 更新.
- 汇总,模型和执行主体 table 分别显示长上下文和加速两项费用倍率.长上下文倍率为长上下文调整后费用 / Standard 基准费用,加速倍率为估算费用 / 长上下文调整后费用.两项倍率相乘为整体费用倍率.混合模式按费用加权显示.费用构成包含这些加价,token 数显示原始值.
- 本应用对 GPT-6.1 Sol 和 GPT-6.2 Astra/Sol 免除长上下文加价,基准费用大于零时显示长上下文倍率 x1.00.Fast 费用估算中,GPT-6.2 Sol/Astra 为 2x,GPT-6.1 Sol/Terra 和 GPT-6 Astra/Sol/Luna 等较早计费模型为 2.5x.GPT-6.2 的 Ultrafast 为 6x,GPT-6 Astra 和 GPT-6.1 Sol 的 Ultrafast 为 8x.日志记录所选设置.模式未知时仅计基准费用和适用的长上下文加价.
- 模型与执行主体 table 是有界聚合结果,使用无内部纵向滚动的 `ItemsControl`;页面根容器负责唯一纵向滚动.
- unpackaged 应用通过 HKCU Run entry 管理开机自启动;启动后可直接驻留 tray.
- 关闭 dashboard 可保持后台采集.窗口隐藏到 tray 时合并统计刷新请求,重新显示时刷新.通过 tray `Exit` 执行 clean shutdown.
- 更新在启动后立即检查一次固定 GitHub Release metadata,随后每 6 小时检查一次;手动检查会明确显示当前版本、可用更新或失败信息.自动检查不会弹窗、下载或安装;下载后用户必须在警示 dialog 中确认,应用再复验 SHA-256 后启动 setup.NSIS 会结束当前应用和 collector process.

## 交付验证

```powershell
dotnet restore CodexUsageDesktop.sln
dotnet build CodexUsageDesktop.sln -c Release --no-restore
dotnet test CodexUsageDesktop.sln -c Release --no-build
dotnet format CodexUsageDesktop.sln --verify-no-changes
pwsh -NoProfile -File .\scripts\build-installer.ps1 -Version 0.3.41 -AutoDetectDependencies
git diff --check
```

release 还应验证 UAC install、当前 WinUI payload replacement、HKCU Run startup、tray lifecycle、collector shutdown、uninstall 和 ledger continuity.Efficiency Mode / process priority 验收 deferred.
