# Testing and smoke matrix

## Automated verification

从 repository root 运行:

```powershell
dotnet restore CodexUsageDesktop.sln
dotnet build CodexUsageDesktop.sln -c Release --no-restore
dotnet test CodexUsageDesktop.sln -c Release --no-build
dotnet format CodexUsageDesktop.sln --verify-no-changes
pwsh -NoProfile -File .\scripts\build-installer.ps1 -Version 0.3.43 -AutoDetectDependencies
git diff --check
```

`-AutoDetectDependencies` 查找本机已有的 .NET 10 SDK、NSIS 3.x `makensis.exe` 和 7-Zip Extra 的 `7za.exe`、`7zr.exe`,不会下载或安装工具.若 7-Zip Extra 位于非标准目录,追加 `-DependencySearchDirectory 'D:\tools\7-Zip'`;多个目录使用逗号数组或分号分隔.

主要 test surface:

| Project | Focus |
| --- | --- |
| `CodexUsage.Domain.Tests` | runtime JSONL validation,oversized streaming classification,typed parser-state checkpoint codec,token relationship,cumulative deduplication,fork replay,GPT ID attribution,filters,tier pricing across input lengths |
| `CodexUsage.Infrastructure.Tests` | schema,atomic event/source/checkpoint transaction,restart reverse-token and boundary+tail byte counts,ledger/state tamper detection,file identity invalidation,partial tail,canonical state,protected path,watch batching/backoff,unchanged index reconciliation,usage buckets,thread picker caching,recovery and diagnostic throttling |
| `CodexUsage.Application.Tests` | lifecycle,query orchestration,collector status and platform-service behavior |
| `CodexUsage.App.Tests` | filter selection,slider debounce,hidden dashboard,refresh ordering and unpriced token labels |

会 append、move、delete 或 rewrite source 的 test 只能使用 temporary fixture directory 和 disposable database.不得将 test root 指向真实 `%USERPROFILE%\.codex` 或 production `usage.sqlite`.

## Native desktop smoke

使用 disposable data directory 或已备份的 ledger 运行开发 build/installed application.对真实 Codex source 的 smoke 必须 observation-only.

| Area | Action | Expected result |
| --- | --- | --- |
| Single instance | 连续 launch 两次 | 只保留一个 process,第二次激活现有 window |
| Startup | enable 后退出并通过 HKCU Run launch | 状态与安装器选择一致,应用可先驻留 tray |
| Tray | 关闭后在托盘选择 `显示 Codex Usage Desktop`,再选择 `退出` | 隐藏时继续采集,暂停仪表板查询,重新显示时按当前筛选刷新,退出时完成 clean shutdown |
| Window activity | 切换到其他窗口,最小化仪表板,再恢复激活 | 失焦时尝试启用 EcoQoS 和 `BelowNormal`,可见时继续刷新.最小化时停止查询,重新激活后恢复正常调度并刷新 |
| Ledger upgrade | 分别用 schema v11,v12 和 v0.3.42 的 v13 测试账本启动 | v11 和 v12 自动升级到 v13,v13 无需迁移.旧账本中可识别的自动审批和 guardian 用量同样排除 |
| Historical usage | 使用缺少来源标记的 v0.3.42 测试账本,再新增独立压缩或记忆整理会话 | 不为缺失标记重扫旧来源或回填账本,新维护会话不计入用量 |
| Initial inventory | 使用 disposable ledger 启动 | 注册 watcher 后开始盘点,盘点期间可查询已入账数据,source metadata 不变 |
| Restart checkpoint | 对 200 KiB+ fixture 首次同步后重启,再 append token record | 首次盘点复用 64 KiB 边界数据反向核对最近的 token 记录,必要时按块向前读取.校验通过后增量读取边界和追加内容,ledger ordinal 和 usage 连续 |
| Reconciliation | 等待 5 分钟 | 兜底盘点不重入,标题未变时不重复写入.窗口可见且选择滚动时间范围时,成功盘点后更新统计范围 |
| Conflict recovery | 仅在 fixture source 中构造 Equal,Extension,ID change 和 unsafe candidate | 稳定且元数据完全匹配的 Equal/Extension 可自动恢复.不安全的候选保留最后有效账本并重试.页头和健康诊断显示冲突数 |
| Filters | 独立切换 model/role/main-thread/time;从下拉选择、手动输入完整 UUIDv7 session ID,再清空主线程筛选 | facet 不互相错误移除,range 使用 `[startUtc,endUtc)`;下拉仅有最近活动时间倒序的 20 项,按 `项目名 - 短 ID - 标题` 显示;项目名取自 main session `session_meta.cwd` 的目录名,标题取自 `session_index.jsonl` 的权威 `thread_name`,并以主线程 `ConversationId` 为根归集全部子代理 event |
| Cost | 检查带 reasoning output 的事件和未定价 GPT 型号 | reasoning 与其他输出费用各计一次,未定价型号可独立筛选,用量计入 token 总数并标出未定价数量 |
| Automatic approval | 在测试数据中混合 `codex-auto-review`,`guardian_review`,角色为 `guardian` 的子代理和普通 reviewer | 仅普通 reviewer 计入调用次数,token,速度统计和费用.其余记录不产生未定价用量,筛选项或明细 |
| Maintenance | 构造独立压缩,记忆整理会话和带 `compacted` 标记的普通会话 | 前两者不计用量,普通会话标记前后的有效事件照常统计 |
| Long input | 对比 GPT-6.3 Astra 和 GPT-5.6 Sol 的单次 400K 非缓存输入,无输出 | Standard 分别为 `$3.2` 和 `$2.0`,Fast 分别为 `$6.4` 和 `$5.0`.概览和明细表仅显示速度倍率 |
| Slider | 拖动时间滑块,松手后再用键盘更改范围 | 拖动期间标签即时更新并合并查询,松手和键盘操作立即提交,只显示最新选择的结果 |
| Responsive UI | 检查 900x720 minimum、Compact、Medium、Wide、short height 和 high DPI | 四个顶层筛选各一行,页面单一纵向滚动,table 独立横向滚动,无 clipping;1000/1280 切换 layout,1440 切换 table 并排 |
| Read-only boundary | 监视真实 source metadata | 无 lock、write、rename、delete、truncate 或 repair |

不要在真实 smoke 中 append、partially write、move、delete 或 rename rollout JSONL,也不要修改 `%USERPROFILE%\.codex\agents`.这些 mutation scenario 只属于 fixture test.

## NSIS installer acceptance

1. 在 clean Windows 11 x64 环境运行 setup,确认 UAC、默认的非现有 `%ProgramFiles%\Codex Usage Desktop` 目录可通过校验、Components 页面显示非零 Required Space、全用户 Program Files 安装、开始菜单/桌面选项和 launch.
2. 在已安装当前 WinUI 版本的环境运行更高版本 setup,确认 payload replacement 和正常 launch.
3. 使用 `/S /CURRENTADMIN=1` 执行 silent upgrade,确认安装器完成 payload replacement 且不修改 LocalAppData ledger.
4. 验证现有 HKCU Run entry 的保留或更新,并确认 `--startup` launch 进入预期 lifecycle.
5. 验证应用运行时 installer 强制终止同名 process 后完成 upgrade/repair;无法确认退出时拒绝替换,较新版本存在时 downgrade 被拒绝.
6. 卸载后确认 Program Files payload、快捷方式和 HKCU Run entry 已删除,但 `%LOCALAPPDATA%\Codex Usage Desktop\usage.sqlite` 保留.
7. 记录 setup SHA-256,保留上一个 installer 供 recovery.

SHA-256-only update check 会在启动后和每 6 小时访问固定 GitHub Release metadata,但只会在用户点击下载时传输 installer.验收应覆盖非 owner/repository、非 SemVer、多个 asset、缺少 digest、下载 digest mismatch、安装前本地文件 rehash mismatch、首次检查、6 小时边界、取消、generation invalidation 和不重入.还应验证用户取消 confirmation、generation 变化或 Process.Start 失败时均不启动 setup 且应用保持运行.
