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
pwsh -NoProfile -File .\scripts\build-installer.ps1 -Version 0.3.43 -AutoDetectDependencies
```

7-Zip Extra 位于非标准目录时,追加 `-DependencySearchDirectory 'D:\tools\7-Zip'`.多个目录使用逗号数组或分号分隔.setup 输出位于 `release\winui-installer\codex-usage-desktop-setup-0.3.43-x64.exe`.构建会先用 7-Zip 生成并校验 payload archive,再生成唯一 pending EXE.仅在 `makensis` 成功且 pending EXE 存在并非空时,再同卷原子发布正式 setup.失败不会覆盖已有 setup.同一 workspace 的 installer build 必须串行执行.它将 self-contained payload 安装到 `%ProgramFiles%\Codex Usage Desktop`,目标计算机不需要预装 .NET 或 Windows App SDK runtime.安装范围为全用户,安装,升级和卸载需要 UAC.

setup 会在替换当前 WinUI payload 前检测并强制终止正在运行的 Codex Usage Desktop process.卸载 WinUI 3 默认不删除 LocalAppData ledger.用户可显式检查 GitHub Release,实验通道在下载时校验 SHA-256;运行前需要在警示 dialog 中确认并再次校验文件,随后 NSIS 结束当前应用和 collector process.

## 数据边界

应用只读观察 `%USERPROFILE%\.codex\sessions` 和 `%USERPROFILE%\.codex\archived_sessions`.`%USERPROFILE%\.codex\agents` 不参与 collector inventory,但同样禁止写入、锁定、重命名、删除、截断、修复或移动.

```text
Default:  %LOCALAPPDATA%\Codex Usage Desktop\usage.sqlite
Override: %CODEX_USAGE_DATA_DIR%\usage.sqlite
```

override 必须是受保护 Codex tree 以外的绝对可写目录.更新下载和迁移路径经过同一类 resolved-path validation.

v0.3.43 沿用 v0.3.42 的 schema v13 账本.v11 或 v12 账本会自动升级到 v13.如需回退到仅支持 v11 或 v12 的版本,请在升级前退出应用并[备份账本](docs/operations.md#ledger-and-backup).

历史记录仅按账本已有的型号,线程类型或角色过滤.独立压缩和记忆整理从首次解析新来源时开始识别,无需重扫旧日志.

## 后台采集与 CPU 策略

- FileSystemWatcher callback 仅规范化路径并入队.
- 文件事件从首条通知起合并 250 ms 并按路径去重,每批最多处理 16 个路径.长批次会在处理期间分次发布已入库的用量.
- 启动后可以先查看已有账本,首次盘点时再分批验证 checkpoint.每 5 分钟兜底盘点一次,枚举,解析和哈希分片执行.本次运行中内容未变的 `session_index.jsonl` 不重复解析或写回标题.
- source conflict 恢复只写应用 ledger.稳定候选必须 metadata exact,且 semantic relation 为 `Equal` 或 `Extension`;多个安全候选按确定性规则选择.
- `Shorter`, `Diverged`,归因不一致或不稳定的候选保留最后有效账本,后台重试.页头和健康诊断显示冲突数,具体文件信息保留在本地账本.

这些策略降低峰值和长期后台消耗,但不承诺固定 CPU 百分比.首次建库、文件数量、单条 JSON 大小和磁盘 cache 仍会影响瞬时负载.

窗口失焦,最小化或隐藏时,应用尝试开启 Windows EcoQoS,将进程优先级设为 `BelowNormal`.重新激活后尝试关闭 EcoQoS 并恢复 `Normal`.窗口失焦但仍可见时继续刷新,最小化或隐藏到托盘时暂停仪表板查询,采集继续运行.重新显示时按当前筛选取回最新数据.

## 原生界面与 lifecycle

- Native title bar 和 CommandBar 提供更新和 startup control.
- Native title bar 显示当前软件版本,版本号来自程序集 metadata.
- Collector health 展示 watcher,观察中断,重试,源文件冲突数和最近对账时间.
- 最小窗口为 `900 x 720 DIP`.Wide 为 `>=1280`,Medium 为 `1000-1279`,Compact 为 `<1000`;两张明细表在 `>=1440` 时并排显示.
- 时间,模型,执行主体和主线程四个顶层筛选各占一行.主线程使用 `AutoSuggestBox`,最多显示最近活动时间倒序的 20 个选项,格式为 `项目名 - 短 ID - 标题`.项目名取自 main session `session_meta.cwd` 的目录名,标题取自 `session_index.jsonl` 的权威 `thread_name`.可手动输入完整 UUIDv7 session ID,使用清空按钮取消筛选.合法输入会规范化.非空非法输入显示红色验证状态并保留已应用的筛选.筛选以精确的主线程 `ConversationId` 为根,归集全部后代的有效用量.
- 模型筛选优先列出 GPT-6.3 Astra,GPT-6.2 Astra 和 GPT-6.2 Sol.后续符合 `gpt-` 命名格式的型号会按原始 ID 单列,包括 `gpt-reserve`.全选时自动包含新项,手动缩小筛选后保留原选择.未定价用量计入 token 总数,费用构成和模型明细显示未定价的 token 数.
- 自动审批,`guardian`,独立上下文压缩和记忆整理会话不出现在筛选或明细中,也不计入调用次数,token,速度统计,费用或未定价用量.普通 reviewer 和普通会话中 `compacted` 前后的有效用量照常统计.
- 概览依次显示基准费用,实际费用和加速费用倍率.加速费用倍率与明细表的速度费用倍率均为筛选范围内的实际费用之和除以基准费用之和.基准费用为零时不显示倍率.
- 页面只允许一个纵向滚动容器;每个 table 在宽度不足时拥有独立横向滚动,不得引入嵌套纵向滚动.
- 拖动时间滑块时立即更新范围标签,以 125 ms 合并连续变化.松手,点击或按键后立即提交最新范围.模型和执行主体选项以 50 ms 合并变化,主线程和自定义日期筛选立即生效.新选择会取消过期查询.
- 可见窗口将用量变化合并到约 350 ms 后刷新,不会取消用户的筛选查询.选择滚动时间范围时,成功盘点后也会更新范围,让过期记录移出统计.自定义日期保持不变.
- 所有模型暂不计长上下文附加费,历史费用也按当前[费率表](docs/cost-model.md)重算.速度加价已计入各项费用,原始 token 数不变.
- 对参与计费的用量,GPT-6.3 Astra 和 GPT-6.2 Astra/Sol 的 Fast 按 2x 估算,其他已定价型号按 2.5x 估算.Ultrafast 在 GPT-6.2 Astra/Sol 上按 6x 估算,在 GPT-6 Astra 和 GPT-6.1 Sol 上按 8x 估算.其他型号的 Ultrafast 用量未定价.速度模式未知时不加价.
- unpackaged 应用通过 HKCU Run entry 管理开机自启动;启动后可直接驻留 tray.
- 关闭窗口只隐藏到托盘.使用托盘菜单的 `显示 Codex Usage Desktop` 重新打开,使用 `退出` 停止采集并关闭应用.
- 更新在启动后立即检查一次固定 GitHub Release metadata,随后每 6 小时检查一次;手动检查会明确显示当前版本、可用更新或失败信息.自动检查不会弹窗、下载或安装;下载后用户必须在警示 dialog 中确认,应用再复验 SHA-256 后启动 setup.NSIS 会结束当前应用和 collector process.

## 交付验证

```powershell
dotnet restore CodexUsageDesktop.sln
dotnet build CodexUsageDesktop.sln -c Release --no-restore
dotnet test CodexUsageDesktop.sln -c Release --no-build
dotnet format CodexUsageDesktop.sln --verify-no-changes
pwsh -NoProfile -File .\scripts\build-installer.ps1 -Version 0.3.43 -AutoDetectDependencies
git diff --check
```

release 还应验证 UAC install,当前 WinUI payload replacement,HKCU Run startup,tray lifecycle,collector shutdown,uninstall 和 ledger continuity.
