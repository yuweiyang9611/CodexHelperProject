# codexU Windows

[![CI](https://github.com/yuweiyang9611/CodexHelperProject/actions/workflows/ci.yml/badge.svg)](https://github.com/yuweiyang9611/CodexHelperProject/actions/workflows/ci.yml)
[![Release](https://github.com/yuweiyang9611/CodexHelperProject/actions/workflows/release.yml/badge.svg)](https://github.com/yuweiyang9611/CodexHelperProject/actions/workflows/release.yml)

codexU Windows 参考 [shanggqm/codexU](https://github.com/shanggqm/codexU) 的产品设计，并吸收 [liu1198767931-bit/codexU-windows](https://github.com/liu1198767931-bit/codexU-windows) 的 Windows 功能边界。v0.5.0 是 WPF/WebView2 版本；从 v0.6.0-beta.1 起，公开发布切换为内置 Chromium 的 Electron 宿主，继续使用 Vue 3，并将 .NET 保留为独立 Sidecar 后端（当前为 .NET 11）。已有 v0.5.0 不会被新链路覆盖。

当前版本 **0.6.15** 将可识别归属的 T3 Code worktree 用量计入所属项目，减少「三运行时」项目排行中的重复条目。参见 [0.6.15 发布说明](docs/release-0.6.15.md)、[0.6.14 发布说明](docs/release-0.6.14.md)、[0.6.13 发布说明](docs/release-0.6.13.md)、[0.6.12 发布说明](docs/release-0.6.12.md)、[0.6.11 发布说明](docs/release-0.6.11.md)、[Antigravity 额度](#antigravity-额度)和 [Claude CLI 使用说明](docs/claude-cli-usage.md)。模型费率更新依据保留在 [2026-11-01 更新说明](docs/update-2026-11-01.md)。

## 仓库迁移与隐私说明

本仓库于 2026-08-15 从原私有开发仓库迁移而来。原仓库的提交元数据、Pull Request 及相关记录包含个人隐私信息，因此原私有仓库及全部历史记录已删除；当前公开仓库从经过检查的文件快照重新初始化，没有导入旧提交、分支、标签、PR 或 Release 历史。

本仓库要求所有提交使用 GitHub noreply 邮箱，并通过本地 pre-push hook 与 GitHub Actions 检查提交作者、提交者、提交信息、文件内容及 PR/Issue 文本。新设备克隆后请先按 [GIT-HOOKS.md](GIT-HOOKS.md) 启用仓库 hooks；贡献前请阅读 [CONTRIBUTING.md](CONTRIBUTING.md)，不要在公开提交、PR、Issue、评论或日志中填写私人邮箱。

## 当前能力

- Electron 主进程负责窗口、生命周期和原生权限；沙箱 preload 只暴露固定 IPC 白名单，Vue 不获得 Node.js 权限。
- .NET 自包含 Sidecar 复用 Application/Core/Infrastructure，通过私有 stdin/stdout 长度前缀 JSON 协议与 Electron 通信，不监听网络端口。
- 旧 WPF/WebView2 宿主已从仓库移除（最后一次发布为 v0.5.0）；安装包仍能识别并原位升级已安装的 v0.5.0。
- Vue 3 + TypeScript 仪表盘：v0.6.3 恢复 v0.6.0 的界面与功能，包括顶部额度、Token 和金额概览，以及用量趋势、项目排行、Skill 使用、双运行时（v0.6.11 起为三运行时）、设置与诊断五个页面；保留 v0.6.2 的模型补充与修复。
- 界面随窗口整体缩放，支持 90%–140% 可配置缩放（默认 110%），窗口最小尺寸会按当前显示器工作区和 DPI 自动约束。
- 额度双路径：自动发现独立 Codex CLI 或 ChatGPT 桌面应用的可运行 `codex.exe`，优先调用 `codex app-server`；无法启动时，从最新 rollout `rate_limits` 恢复 5 小时/7 天额度、重置时间和套餐。
- `%USERPROFILE%\.codex\state_5.sqlite`：只读线程、任务和项目统计。
- session JSONL：精细 token delta、每日桶、工具和 Skill 计数。
- session 增量索引：复用未变化文件，并从已记录字节偏移续读增长中的 rollout。
- 用量趋势恢复近 7 日走势、Token 构成、模型与功能分布、活跃日历和任务生命周期统计；不提供生命周期的运行时明确显示不可用。
- 保留后端全部历史查询、日期／模型／项目组合筛选、会话去重分组和分页缓存能力；主界面使用 v0.6.0 原有页面与统计范围。
- 项目排行和 Skill 使用恢复独立页面，三运行时页面并列展示 Codex、Claude Code 与 Antigravity；诊断保留数据来源、索引和日志健康信息。
- 设置管理本机数据源、刷新、通知、价格／历史费率、可选订阅月费对比、托盘与额度悬浮条、更新、备份恢复、索引重建和历史清理。
- Claude Code 本地适配器：聚合 `%USERPROFILE%\.claude\projects` transcript 的 token、模型、工具和 Skill，读取本地任务。transcript 中的 HTTP 429 记录会作为近 7 天的限流次数单独提示，它只表明当时已用满，不能据此推算余量。
- 用量历史留存：Codex 与 Claude 的规范化贡献保存到 `%LOCALAPPDATA%\codexU\history\usage-ledger-v2.sqlite`，保留全部已读取日期、会话身份、工作区、每日模型及 Token 分项。源日志删除、读失败或截断时保留上次有效贡献；无法确认的改写保留旧版本并标记冲突。账本不保存对话正文、工具参数或凭据。
- Claude 额度采集：自动读取 Windows Claude Desktop 的本地用量历史，显示五小时／七天采样百分比及采样时间；历史文件不提供重置时间或套餐，不能据此推算。终端 Claude Code 仍可通过 `tools/claude-statusline-snapshot.mjs` 接入带重置时间的 statusLine 快照。两来源按真实采样时间整份选择，历史采样不参与额度提醒或耗尽预测；没有有效来源时显示 `--`。详见下文「Claude 额度接入」。
- 金额概览恢复 v0.6.0 的本月 API 等效金额、订阅费用对比和月末预测。保留按用量发生日期和适用费率核算、缺失费率与未知分项的处理修复。金额不是 API 账单或订阅实际扣费；所有金额使用美元，默认 1,000 点 = US$40。
- 缓存写入按来源可观测字段计价：Claude transcript 的 5 分钟档为基础输入价的 1.25 倍、1 小时档为 2 倍；新版 Codex 日志已有缓存写入总量，但未可靠提供 OpenAI 30 分钟／12 小时拆分，因此这部分仍随普通输入估算，不伪造分档写入明细。
- 版本化费率目录：设置页可按模型和生效日期维护历史费率版本，记录来源／目录版本，导入、导出或恢复内置目录。当前目录 `2026.11.2` 共 46 行，新增 GPT-6.2 Astra、GPT-6.2 Sol（11 月 17 日起）以及 Claude Fable 5.2、Mythos 5.2（11 月 9 日起），Codex 自动审查 `codex-auto-review` 按 0 计价。保留历史价格、Daybreak 定义、自定义价格和固定目录。金额继续按 API Standard／短上下文基础价估算；GPT-6.2 的 272K 以上长上下文、Haiku 5.5 的 100K 单次输入分档、Fast／Ultrafast、区域附加费等不能用每日汇总推断。新价格与来源见 [2026-11-27 费率更新](docs/update-2026-11-27.md)，此前的核算限制见 [2026-11-01 更新说明](docs/update-2026-11-01.md)。
- 订阅月费可识别明确的 ChatGPT Pro 100／200／500 档；本机仅给出 `pro` 时改用设置中的手动备用金额，并说明无法可靠推断档位。
- Claude Token 统计范围限于本机可读取的 Code 日志，不包含 Desktop 的全部聊天或云端 Cowork；额度百分比则来自单独的本地额度来源。数据范围与限制见 [Claude Desktop 接入说明](docs/claude-desktop-usage.md)。
- 恢复 v0.6.0 的新配置默认值：开启额度不足、额度刷新和耗尽预测通知，金额阈值为 0，费率覆盖阈值为 80%。已有配置中明确关闭的通知或设为 0 的阈值继续保留；未知模型或未归属历史差额不会误报为需要补充费率。
- 深色/浅色玻璃/跟随系统主题，以及紧凑/展开双模式。
- Electron 已支持托盘驻留、关闭隐藏、可配置全局快捷键、可校验回滚的开机启动、单实例、自动刷新、紧凑布局、原生主题、Windows 原生额度通知，以及按显示器工作区/DPI 恢复的窗口位置。
- Electron 顶部悬浮条恢复完整信息：额度可切换已用／剩余，今日 Token 可选显示，近 7 天、累计 Token 和金额继续可见；支持折叠、刷新、拖动、锁定、预览与找回。恢复可选桌面副本及其主题、透明度与位置设置，桌面副本默认关闭。
- 每日 GitHub Release 更新检查。Windows 安装版默认在后台下载、校验 SHA-256，并在正常退出时静默安装；可点击“重启并更新”立即安装并重新打开。设置中可关闭自动下载与安装、选择是否接收预发布版本。关闭到托盘不会安装；ZIP 便携版仍通过发布页手动更新。
- 聚合 JSON/CSV 导出、带 SHA-256 清单的本地备份恢复、脱敏诊断包和非破坏式索引重建。主动清理历史需原生确认：只删除留存账本，不删除原始日志或设置；仍存在的原始日志将在刷新时重新计入。
- 设置页导出当前工具全部历史，原有 CSV 列与 JSON schema 2 保持兼容；保留省略完整项目路径等隐私修复。后端筛选导出接口及 JSON schema 3 继续可用。
- 每用户 Inno Setup 安装包：开始菜单、卸载项和可选桌面快捷方式；开机启动由应用内设置统一管理，Release 可按仓库密钥配置进行 Authenticode 签名。
- 浏览器开发模式内置可重复的演示数据，不会影响桌面应用中的真实本地数据。
- Playwright 视觉回归、axe 无障碍扫描与键盘导航测试覆盖深浅主题、主要视图和紧凑布局；失败截图、差异图和 trace 可由 CI 留存。

## 设计方案

当前界面以 v0.6.0 为基线，恢复范围、保留的修复及验证记录见 [v0.6.3 界面恢复说明](docs/ui-restoration-0.6.3.md)。

2026-09-22 的 [产品需求确认稿](docs/product-requirements.md) 与 [用量分析改造与验收记录](docs/usage-analysis-validation.md) 保留为历史记录，其中界面、导航及桌面副本方向由本次恢复请求取代。

查询复用、筛选导出与退出协调的后续改进见 [2026-09-27 完善记录](docs/improvements-2026-09-27.md)；原生多屏与 Explorer 场景的待验状态见 [Windows 验收矩阵](docs/windows-acceptance.md)。

Electron 职责边界为：`Electron main → sandbox preload → Vue renderer → .NET Sidecar → Application/Core/Infrastructure`。Electron 自带 Chromium，不依赖系统 WebView2。

### Electron 迁移状态

当前 Windows-first 路径已经打通真实 Vue 页面、.NET 数据与设置服务、私有双向 RPC、原生打开/保存/确认对话框、托盘与关闭驻留、全局快捷键、紧凑窗口、原生主题、单实例恢复、Windows 原生额度通知，以及由 Sidecar 驱动的后台自动刷新。开机启动通过相关反向 RPC 写入并回读真实系统状态，失败时设置不会提交；窗口位置按显示器工作区恢复并适配显示器移除与 DPI 变化。Electron 启动时先校验后端能力并读取宿主所需设置，应用原生状态后再创建 renderer；用量快照由 Application 层统一投影，手动刷新、自动刷新和数据变更不会各自重复发送同类事件。Sidecar 或 renderer 异常退出时会有限指数退避恢复，失败信息写入有界、会遮蔽常见凭据和用户目录的滚动日志，并可随诊断包二次脱敏导出。打包态 smoke 会验证 sandbox preload、`app.initialize` 和反向对话框 RPC，并发送宿主状态；整个过程不会打开窗口、对话框、外链或修改系统设置。

Windows 正式发布链已经改为 Electron：直接使用已修复的 Electron Packager 20，生成带限制性 fuses 的 ASAR，携带 Electron/Chromium、项目、Web 与自包含 .NET 运行时许可文件，按密钥配置签名应用与 Sidecar、执行打包态 smoke、构建并安装/运行/卸载测试 Inno Setup，最后生成 ZIP、Setup 和校验和。开机启动失败回滚、窗口工作区/DPI 恢复和 Windows 通知现已迁移；完整状态条及可选桌面副本已恢复；Windows 10/11 多屏、混合 DPI 与 Explorer 场景仍需在专用环境验收。Linux 适配尚未开始，当前只验证 Windows。

用量历史、工作区口径、旧数据限制和验收记录见 [docs/usage-history-and-desktop.md](docs/usage-history-and-desktop.md)。

本机历史 Token 的归一化、active/archive 合并、fork 去重与保守区间说明见 [docs/local-token-ledger.md](docs/local-token-ledger.md)。

原 WPF/WebView2 版本的完整设计与功能对等基线见 [docs/design-plan.md](docs/design-plan.md)；当前 Electron 进程布局、协议和打包约束见 [src/CodexU.Electron/README.md](src/CodexU.Electron/README.md)。

## 环境要求

- Windows 10 22H2 或 Windows 11，推荐 Windows 11。
- .NET SDK 11 或更高版本（不锁定版本，使用本机已安装的最新 SDK）。
- Node.js 22.23.2（Electron 构建与 CI/Release 使用同一精确版本）。
- Electron 安装包不需要 WebView2 Evergreen Runtime。
- 已安装并登录的 ChatGPT 桌面应用（含 Codex）或 Codex CLI；没有 Codex 数据时应用仍可显示空状态。

## 构建

安装锁定的前端与 Electron 依赖：

```powershell
cd src\CodexU.Web
npm.cmd ci
cd ..\..
cd src\CodexU.Electron
npm.cmd ci
cd ..\..
```

构建整个解决方案：

```powershell
dotnet build CodexU.sln
```

### Electron + .NET Sidecar（发布目标）

先构建 Vue、发布 Windows x64 自包含 Sidecar，再测试并打包 Electron：

```powershell
cd src\CodexU.Web
npm.cmd ci
npm.cmd run build
cd ..\..
dotnet publish src\CodexU.Sidecar\CodexU.Sidecar.csproj `
  --configuration Release `
  --runtime win-x64 `
  --self-contained true `
  -p:PublishReadyToRun=false `
  -p:DebugSymbols=false `
  -p:DebugType=None `
  --output src\CodexU.Electron\backend
.\tools\Generate-ThirdPartyInventory.ps1
cd src\CodexU.Electron
npm.cmd ci
npm.cmd audit --audit-level=high
npm.cmd test
npm.cmd run package
cd ..\..
.\tools\Test-PackagedElectron.ps1 `
  -ApplicationDirectory src\CodexU.Electron\out\CodexU-win32-x64
```

`out\CodexU-win32-x64` 是完整便携目录，不能只复制其中的 `CodexU.exe`。正常开发启动使用 `npm.cmd start`。Release 会从同一目录制作 `CodexU-X.Y.Z-win-x64.zip` 和每用户 Inno Setup 安装包；安装包默认写入 `%LOCALAPPDATA%\Programs\codexU`，不要求管理员权限，也不检查 WebView2。更完整的进程布局、协议和打包约束见 [Electron host README](src/CodexU.Electron/README.md)。

### 前端

前端独立开发使用 `cd src\CodexU.Web; npm.cmd run dev`，浏览器模式使用可重复的演示数据。应用图标位于仓库根目录 `assets\`，可用 `tools\Generate-AppIcon.ps1` 重新生成。

## 测试

```powershell
dotnet test CodexU.sln
cd src\CodexU.Web
npm.cmd run test:unit
npm.cmd run build
npx.cmd playwright install chromium
npm.cmd run test:e2e
cd ..\CodexU.Electron
npm.cmd test
```

前端单元测试用 Vitest，位于 `src\CodexU.Web\tests\unit`，不需要浏览器或构建产物，可用 `npm.cmd run test:unit:watch` 监听、`npm.cmd run test:unit:coverage` 查看覆盖率。时区固定为 `Asia/Tokyo`，与 Playwright 一致，保证本地重置时刻与倒计时断言可复现。

仅更新经过确认的视觉基线时使用 `npm.cmd run test:e2e:update`。无障碍和键盘测试可单独运行 `npm.cmd run test:a11y`。

C# 测试覆盖 token delta、内置与自定义点数费率、按日期选择历史费率、费率目录导入导出、Claude transcript 容错、增量续读、设置与待办持久化、备份恢复、导出隐私、诊断脱敏、更新版本比较、Goals、automation 元数据、本机数据库只读烟雾验证，以及 IPC 方法白名单与宿主 dispatch 分支的一致性。C# 也负责验证双运行时汇总、月费与回本判断、费率草稿校验及 Claude 额度来源分类。前端单元测试覆盖这些结果的展示、金额与 Token 格式化、过期响应丢弃、运行时切换竞态及设置草稿合并。端到端测试覆盖深浅主题截图、axe 扫描和 Tab 键盘模式。

## GitHub 自动化

- `CI` 在 pull request、`main` 推送和手动触发时运行，执行版本与 Electron 许可清单校验、完整 Electron 构建依赖审计、Vue/Electron/C# 测试、格式检查、Playwright 视觉与无障碍测试、Sidecar 自包含发布、Electron 打包态 smoke，以及 Inno Setup 的静默安装、真实 v0.5.0 WPF 同 AppId 原位升级、已安装应用 smoke 和静默卸载。旧安装器下载后会核对固定大小与 SHA-256；pull request 不保存体积较大的 Chromium 产物，`main` 推送和手动触发保留便携 ZIP 与安装包 3 天。产物上传本身不计入成败，避免共享 Actions 存储状态污染代码信号，但失败仍会显示在运行记录中。
- Dependabot 每周一检查 NuGet、Vue npm、Electron npm 和 GitHub Actions 依赖。`THIRD-PARTY-INVENTORY.md` 和 `THIRD-PARTY-LICENSES.txt` 覆盖自包含 .NET 运行时、Sidecar 的 NuGet 依赖、Web 生产 npm 图和实际分发的 Electron 运行时；Electron 包根另保留完整 `LICENSES.chromium.html`。升级这些依赖时，需要先安装两套 npm 依赖并发布 win-x64 自包含 Sidecar，再执行 `./tools/Generate-ThirdPartyInventory.ps1`，把两个生成文件以及同步后的 `LICENSES/dotnet-runtime-*.txt` 一并提交到 PR。
- `Release` 在 `main` 推送和从 `main` 手动触发时读取 `Directory.Build.props` 中的版本。只有对应版本尚未完整发布时，才重新完成同等级验证并创建 `vX.Y.Z` 标签；从其他分支手动触发不会发布。若同名标签已存在，工作流只接受当前 `main` 本身或其祖先提交，并在 checkout 后再次核对提交与版本，防止从旁支或错版本标签发布。
- Release 包含 Electron + Vue + 自包含 .NET Sidecar 的完整 ZIP、每用户 Setup EXE，以及两者各自的 `.sha256` 文件。ZIP 不能只提取其中的 EXE。
- 发布使用 GitHub Actions 自带的 `GITHUB_TOKEN`，不需要个人访问令牌或本机 GitHub CLI。新版本先创建草稿，只有四个资源均上传并验证非空后才公开；中断后可以安全复用草稿。已公开但不完整的 Release 会失败并要求人工审查，不会静默替换公开二进制。
- 若仓库同时配置 `WINDOWS_SIGNING_CERTIFICATE_BASE64` 与 `WINDOWS_SIGNING_CERTIFICATE_PASSWORD`，发布流程会先签名并验证 `CodexU.exe` 与 `CodexU.Sidecar.exe`，再签名并测试 Setup EXE；两者都未配置时会明确产出未签名包，只配置一个则立即失败。
- 若该项目用于符合 Inno Setup 定义的商业场景，请购买许可证并将密钥配置为仓库 Secret `INNO_SETUP_LICENSE_KEY`；仅 Release 会在临时 Runner 的当前用户注册表中激活它，CI 不会使用该许可密钥。

发布新版本时，先修改 `Directory.Build.props` 的 `Version`、`AssemblyVersion` 和 `FileVersion`，并同步 Web/Electron package 与 lockfile，通过 PR 合并到 `main`；自动化会跳过已完整发布的同版本，防止覆盖历史 Release。v0.5.0 保持原 WPF 资产不变；v0.6.0-beta.1 是首个 Electron 预发布版，验证功能对等后再提升为稳定版。

## Claude 额度接入

从 0.6.6 起支持绑定 Desktop Code 会话中的原生 `get_usage` 工具结果，显示真实百分比、重置时间及读取时间。该方式只读取已有查询结果，新查询由绑定的 Desktop 会话触发；不在后台发送模型消息。配置与边界见 [原生查询结果接入](docs/claude-desktop-usage.md)。

从 0.6.8 起，「设置与诊断 → 数据源」显示 Claude CLI 登录状态。打开页面或点击「重新检查登录状态」可后台检测是否登录，并显示检测的 CLI 来源。

同一位置的「通过 Claude CLI 在后台读取额度」从 0.6.9 起默认开启：刷新时由官方 CLI 用它自己的登录读取五小时／七天额度和重置时间，至多每 5 分钟一次；CLI 未登录订阅账号时每小时重试一次，失败时退避重试。查询只发送一条 `get_usage` 控制帧，不发送提示词，也不调用模型。可随时在设置中关闭。登录、查询方式和来源优先级见 [CLI 使用说明](docs/claude-cli-usage.md)。

Claude Code transcript 只有 Token 计数，没有订阅配额；HTTP 429 只能说明当时被限流。

**Claude Desktop 的 Code 页：**应用会只读发现 `%LOCALAPPDATA%/Claude-Data/claude_*/plan-usage-history.json`。已验证的 version 2 格式提供五小时／七天已用百分比和采样时间，不提供重置时间、当前登录证明或订阅月费。界面标注“采样”及时间，超过 30 分钟、多组织、未知格式或异常数据时停止使用。这里使用的是已观察到的本地缓存格式，不是 Anthropic 承诺稳定的公共接口。没有重置时间时不会用采样时间加五小时／七天推算，也不会从旧记录补齐缺失窗口。详细边界见 [接入说明](docs/claude-desktop-usage.md)。

**终端 Claude Code：**statusLine 命令收到的 JSON 中，`rate_limits.five_hour` 与 `rate_limits.seven_day` 可提供已用百分比和重置时间。Desktop 不保证执行终端 statusLine 命令，单纯复制脚本不能替代 Desktop 接入。

`tools/claude-statusline-snapshot.mjs` 承担这个角色：照常输出状态行，同时把两个窗口写成 `%LOCALAPPDATA%\codexU\claude-code\statusline-snapshot.json`。把脚本放到 `~/.claude/`，然后在 `%USERPROFILE%\.claude\settings.json` 中配置：

```json
{
  "statusLine": {
    "type": "command",
    "command": "node ~/.claude/claude-statusline-snapshot.mjs",
    "refreshInterval": 30
  }
}
```

**路径必须用正斜杠。** Claude Code 在装有 Git Bash 的 Windows 上通过 Git Bash 执行该命令，而 Git Bash 会静默吞掉未加引号的反斜杠。

`rate_limits` 仅在符合条件的 Claude.ai 订阅会话中返回，API key、Bedrock、Vertex 与 Foundry 认证下没有；且要等会话内第一次 API 响应之后才出现，各窗口可独立缺失。已验证的 Ultra 账户没有五小时限制，因此缺失窗口不能补成零或推测套餐。脚本在没有任何可用窗口时**不写文件**，应用侧另有过期窗口丢弃逻辑。

statusLine 和 Desktop 用量历史都**没有订阅账单金额**。在「设置与诊断 → 价格与费率」填写实际 Claude 月费，并关闭「自动推算 Claude 月费」，主概览和三运行时的 Claude Code 栏会一致使用该值并标为手动。只有来源明确给出可识别套餐时，自动模式才提供参考价格；旧的裸 `max` 标签无法区分旧 5x／20x 档位，不再猜成 100 美元。明确的 Ultra／旧 Max 20x 参考价为 200 美元/月，不能代替实际账单。

## Antigravity 额度

在顶部选择「Antigravity」，可以用额度环查看各模型组的剩余额度和重置时间。顶部刷新按钮立即查询，页面可见时按「设置与诊断」的自动刷新间隔更新。也可以在「三运行时」页同时查看 Codex、Claude Code 和 Antigravity 的额度。

安装 Google 官方 Antigravity CLI（`agy`，1.1.11 或以上），并在 CLI 中登录有额度的 Google 账号。Windows 上应用会查找官方默认安装目录和 PATH 中的 `agy.exe`。应用在后台执行官方的 `agy -p "/usage" --output-format json`，只使用额度分组、剩余量与重置时间。该命令不会执行模型推理。CLI 版本不受支持、没有可用的额度数据或查询失败时，页面会显示对应状态。

额度由 `agy` 用它自己的登录向 Google 查询，与在终端里手动输入 `/usage` 相同；codexU 不直接访问 Google 的任何接口，也不读取或转发 Antigravity 的登录凭据。查询只在 Antigravity 额度显示在屏幕上时进行。如果某个 CLI 版本把 `/usage` 当作提问调用了模型，应用会停止查询该版本；结果无法确认时，该版本依次暂停 30 分钟到 24 小时。不希望应用启动 `agy` 时，可在「设置与诊断 → 数据源」关闭「通过 Antigravity CLI 读取额度」（默认开启）；关闭后手动刷新也不会查询。

Google 按模型组提供独立额度窗口。页面以 CLI 返回的分组和窗口为准，Antigravity 额度不计入 Codex 与 Claude 的用量和费用汇总。[官方用量说明](https://antigravity.google/docs/cli/commands/usage) · [官方 CLI 安装说明](https://antigravity.google/docs/getting-started?tab=cli)

Antigravity 的用量单独统计：「三运行时」页的 Token 合计和项目合并排行包含 Antigravity 保存在本机的对话记录（含通过 T3 Code 运行时的记录）。应用只读取这些文件，不启动 `agy`、不访问网络。Gemini 模型暂无内置费率，其 Token 不计入费用，可在费率编辑器中自行添加；一段对话的用量按它最后修改的日期计入。

## 隐私

- 不上传本机 usage、线程、路径或账户数据。
- 为生成统计，应用会在本机解析必要字段；不保存、不展示、不上传 prompt、回复正文、工具参数、工具输出、附件正文或 auth token。
- 前端没有任意文件、SQL、Shell 或进程权限。
- Electron preload IPC 采用明确方法白名单；Electron 到 .NET Sidecar 的消息使用有大小上限的长度前缀协议。

## 许可

CodexU 采用 [MIT License](LICENSE)，Copyright (c) 2026 yuweiyang9611 and contributors。

本项目保留两个参考项目的 MIT 版权与许可声明。发布的 ZIP 和安装包同时包含依赖清单、完整依赖许可正文以及运行时第三方声明，详见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)、[THIRD-PARTY-INVENTORY.md](THIRD-PARTY-INVENTORY.md) 和 `THIRD-PARTY-LICENSES.txt`。
