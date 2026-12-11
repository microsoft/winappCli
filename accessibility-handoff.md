# Accessibility 诊断：DevBox 交接

这是内部原型交接，不是已发布功能的使用说明。分支为 `docs/accessibility-diagnostics-design`，设计入口是 `accessibility-diagnostics-design.md`，标准与核验目录是 `accessibility-verification-catalog.md`。

## 先遵守桌面边界

用户已要求停止在原共享主机运行窗口验证。不再启动测试应用、切换前台、滚动、发送输入或恢复窗口；本机只做无界面检查和构建。下面的真实窗口脚本只能在用户确认的专用 DevBox 上继续运行。不要因为恢复了 Copilot 会话，就假定当前机器已经换成 DevBox。

滚动可能使自有测试窗口成为前台。保留现有保护：其他窗口成为前台即停止，不抢回焦点；只管理本轮自己启动、身份匹配的测试进程。不要通过放宽保护来让测试通过。

## 当前已经实现什么

- 内部托管工作进程调用 Axe.Windows 2.4.2，输出本地 JSON、HTML 和嵌入的 agent 指引；不注册公共 CLI 命令，不进入正式分发。
- 复用 Axe 的规则、失败项和修复指导，不另写标签匹配规则。UIA 补充固定身份、父子关系、状态、边界，以及 Button、ListItem、Hyperlink 的名称和后代 TextPattern 文字，由 agent 解读。
- 文字有长度、隐私和完整性限制；省略不等于空名称。默认没有截图；显式启用时只取目标窗口，不激活或还原窗口，不抓整块桌面，不自动上传。HTML 的父编号保持普通文本。
- `scripts\test-accessibility-worker.ps1` 可复现缺陷与修正、双窗口、文字证据、隐私、最小化和挂起 Provider 对照。
- `scripts\test-accessibility-scroll.ps1` 只接受自有测试应用。保留初始状态，必要时回顶部，再按视口保留约 25% 重叠采样。每个状态独立保存，最后有界尝试恢复原百分比。
- 滚动不要求首尾标记，也没有首尾标记可选参数；不增加公共参数，不改变现有 `winapp ui scroll` 的固定步进行为。不切标签页，不展开折叠区，不自动进入内层滚动容器。

关键代码：`src\winapp-CLI\WinApp.Accessibility.Worker\FixtureScrollProbe.cs`、`src\winapp-CLI\WinApp.UIAutomation\Services\UiAutomationService.Diagnostics.Scroll.cs` 和 `tests\accessibility\WinUiFixture\App.xaml.cs`。

## 不能误报的结论

Axe 受支持 API 不返回实际扫描根，且可能回退到进程范围。因此引擎完成后仍为 `partial/unverified`，退出码为 `2`；零失败不能写成通过或符合 WCAG。

从顶部连续采样后观察到滚动位置 100%，不是整个页面或应用已覆盖。动态加载、虚拟化、其他容器、折叠区、标签页和键盘/读屏器行为仍有缺口。原位置恢复只核对百分比，不保证原像素内容、焦点或业务状态恢复。

步长使用 ScrollPattern 的视口占内容比例，不能把滚动百分比直接当成一屏。UIA 控件边界曾在滚动时从宽 360 变成 363，而视口比例没变，不能当作精确视口尺寸。最终实现使用视口比例、原生窗口尺寸和 DPI 检查变化；内容比例变化会停止，不重新猜测完整覆盖。

## 已有验证与剩余事项

无界面检查已通过：87 个 Release 定向测试，以及 12 个 Pester 检查，覆盖步长、边界、保存中断状态、前台保护和安全恢复。相关命令：

```powershell
dotnet run --project .\src\winapp-CLI\WinApp.UIAutomation.Tests\WinApp.UIAutomation.Tests.csproj -c Release --no-restore -- --filter 'FullyQualifiedName~AccessibilityWorkerTests|FullyQualifiedName~AccessibilityScreenshotTests|FullyQualifiedName~AccessibilityScrollTests'
pwsh -NoProfile -Command "Invoke-Pester -Path '.\scripts\tests\test-accessibility-scroll.Tests.ps1' -Output Detailed -CI"
```

长列表的重叠步长曾在 24 行测试内容中采到全部预设文字，共 16 个状态、15 次向下滚动。从 50% 开始的对照也曾保留初始状态、回顶部、采到底部并恢复到 50%。最后调整窗口尺寸检查后，限步对照已验证为 2 个状态、1 次动作并恢复原位置；最终完整矩阵仍未完成，长运行被前台变化保护中止，随后用户要求停止本机桌面操作。不要把先前版本的成功当作最终矩阵全部通过。

最终 x64 CLI 构建已通过：`.\scripts\build-cli.ps1 -Stage Cli -Architecture x64 -SkipTests -SkipDocs`，退出码 `0`。构建前保护并在结束后恢复了原有报告；没有重新运行桌面验证。

在 DevBox 上优先完成下面这组真实窗口检查。先构建内部工作进程；依赖或源配置问题按仓库贡献者说明处理，不在共享机器上改全局包源。所有输出目录必须尚不存在。

```powershell
dotnet build .\src\winapp-CLI\WinApp.Accessibility.Worker\WinApp.Accessibility.Worker.csproj -c Release
$worker = '.\src\winapp-CLI\WinApp.Accessibility.Worker\bin\Release\net10.0-windows\WinApp.Accessibility.Worker.exe'
.\scripts\test-accessibility-scroll.ps1 -WorkerPath $worker -OutputPath .\artifacts\a11y-devbox-basic
.\scripts\test-accessibility-scroll.ps1 -WorkerPath $worker -FixtureMode scroll-long -MaxScrollActions 24 -TimeoutSeconds 120 -OutputPath .\artifacts\a11y-devbox-long
.\scripts\test-accessibility-scroll.ps1 -WorkerPath $worker -FixtureMode scroll-started -OutputPath .\artifacts\a11y-devbox-started
.\scripts\test-accessibility-scroll.ps1 -WorkerPath $worker -FixtureMode scroll-changing -OutputPath .\artifacts\a11y-devbox-changing
.\scripts\test-accessibility-scroll.ps1 -WorkerPath $worker -FixtureMode scroll-stalled -OutputPath .\artifacts\a11y-devbox-stalled
.\scripts\test-accessibility-scroll.ps1 -WorkerPath $worker -FixtureMode scroll-hang -OutputPath .\artifacts\a11y-devbox-hang
.\scripts\test-accessibility-scroll.ps1 -WorkerPath $worker -MaxScrollActions 1 -OutputPath .\artifacts\a11y-devbox-limit
.\scripts\test-accessibility-scroll.ps1 -WorkerPath $worker -TimeoutSeconds 5 -OutputPath .\artifacts\a11y-devbox-deadline
```

预期停止原因依次为 `reached_bottom`、`reached_bottom`、`reached_bottom`、`scroll_extent_changed`、`no_progress`、`phase_timeout`、`action_limit` 和 `session_deadline`。前三项应核对全部预设行文字及原百分比恢复；变化或结果未知的场景不能擅自恢复。并发运行会互相影响前台，必须串行执行。

真实 Gallery 曾验证名称/文字证据扩展有效：在同一 20% 位置，可用名称从 2 条增至 53 条，文字片段从 1 条增至 105 条，包含图标字符而非 105 个标签。那次使用的会话临时探测脚本和本地应用安装不在仓库中；当前提交可独立复现受控应用，不依赖那些脚本。最终重叠滚动尚未在 Gallery 重新验收。

## 哪些东西不会随代码迁移

本地 `artifacts\` 中的报告、截图、构建输出，以及 Copilot 会话目录中的临时 helper 没有提交。不要为了搬迁而上传应用截图、业务文字、凭据或整个用户配置目录。在 DevBox 重新生成受控报告即可。

`scripts\build-cli.ps1 -Stage Cli` 会删除 `artifacts\` 及根目录和 CLI 目录下的 `TestResults`。需要保留报告时，先移到同盘安全目录，在 `finally` 中恢复，再运行构建；不要直接销毁已有证据。
