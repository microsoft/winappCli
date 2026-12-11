# Accessibility 诊断项目：完整 DevBox 交接

这份交接覆盖整个 accessibility 项目，不只是最近的滚动改动；它使新会话不依赖旧机器的聊天记录也能接手。当前仍是内部原型，不是已发布功能。分支为 `docs/accessibility-diagnostics-design`；首个源码检查点为 `8d7ea972`，后续交接更新继续在此分支维护。

## 先遵守桌面边界

用户已要求停止在原共享主机运行窗口验证。不再启动测试应用、切换前台、滚动、发送输入或恢复窗口；本机只做无界面检查和构建。下面的真实窗口脚本只能在用户确认的专用 DevBox 上继续运行。不要因为恢复了 Copilot 会话，就假定当前机器已经换成 DevBox。

滚动可能使自有测试窗口成为前台。保留现有保护：其他窗口成为前台即停止，不抢回焦点；只管理本轮自己启动、身份匹配的测试进程。不要通过放宽保护来让测试通过。

## 整个任务要解决什么

开发者有一个运行中的 Windows/WinUI 3 应用，希望通过 winapp 执行一次诊断，得到有用的初步 accessibility 报告。执行中不要求人逐个点击、作判断或运行另一个检查工具的 GUI；优先直接调用成熟库和 Windows API，最终使用者不应另装 Accessibility Insights、Inspect 或开发用 .NET SDK。

工具负责可信、可重复的采集和成熟规则，agent 负责结合报告、获准保存的截图及源码解释问题、影响和最小修复。自动运行不等于任意应用都能无人配置地探索所有状态，更不等于自动取得 WCAG 合规证明。实际读屏器、键盘流程、媒体等不能用静态属性冒充已验证。

用户后来明确要求先确定标准和应核验的内容，再决定证据和工具，不能反过来把工具能做到的事情当成全部要求。因此采用 WCAG 2.2 A/AA、WCAG2ICT 原生软件适用性解释，并单列 Windows 平台技术要求和建议。需求目录保留全部 55 条 WCAG 入口、12 条 Windows 补充和 8 张核验项草案；这些数量不是已实现规则数，也不是 Axe 规则白名单。

## 新会话按这个顺序读

| 文件 | 用途和注意事项 |
| --- | --- |
| `accessibility-handoff.md` | 当前任务、已确认决定、现状和接下来如何继续；以当前源码校验状态 |
| `accessibility-diagnostics-design.md` | 长期目标、第一阶段边界、M0–M4 阶段、范围/隐私/分发待决事项；候选公共命令不是已发布命令 |
| `accessibility-verification-catalog.md` | 标准、原生适用性和能力对照的唯一中文目录；工具能力标注在原表，不另造重复表 |
| `accessibility-verification-catalog.en.md` | 仅目录的英文版本；没有要求创建第二份英文设计文档 |
| `src\winapp-CLI\WinApp.Accessibility.Worker\AgentGuide.md` | 随报告写出的 agent 解读指引的唯一源文件；报告字段、推断和操作授权的边界 |

目录中的参考分支能力列针对下述固定参考版本，复用可行性列是基于设计起点的分析，不是当前原型的逐项验收结论。不要看到一格“未实现”就重新写已有代码，也不要把一格“可补”当成用户已批准实现。

## 已经确认的方向，不要重新倒退

- 第一阶段从运行中的一个窗口开始，普通扫描默认被动。状态探索与每状态采集分开：探索器决定去哪里，所有检查共用同一个采集器，不让每条规则各自滚动或切页。
- “能用 Axe 的尽量用”：保留实际返回的规则、出现次数、说明、修复指导和标准关联。不因为首批核验卡只有 8 张就限制引擎结果；不另造同类检查器来增加规则数量。
- 不再实现工具计算的标签 match/mismatch。早期自研比较条件过窄、丢弃原文且保留弱结论，已经移除；保留名称、独立文字和树关系，由 agent 判断语义。Axe 不只是检查非空，但其受支持扫描输出并不是完整的“名称与可见标签一一对应”数据集。
- Parent 列保留普通编号文本，不加跳转链接。报告不能只展示失败数，还要展示实际执行、已取得证据和缺口；没有元数据不写成零问题。
- 当前滚动不要求首尾标记，连可选项也不做。标签页切换已讨论但明确暂缓；折叠展开、内层滚动、任意真实应用探索都没有因此自动获准。
- 用户要的是小步验证和逐项理解，不是直接把目录全部做完。不要扩大为源码修复工作台、自动调用 Copilot、多轮业务流程执行或合规评分器。
- 不自动上传应用内容；本地文字和截图不是匿名数据。正式产品的默认证据策略、未知隐私处理、分发方式和公共接口仍需确认，不把测试授权当成产品决定。

## 参考分支怎样使用

参考为 `lei9444-accessloop-design-feasibility`，固定提交 `fdef8371cb7d6c9c0f5647686e568a8ebc5897df`。当前设计分支独立起于 `f578e0d1`，不是参考实现的整分支合入。

最初评估结论是从参考方案提取聚焦的诊断能力，而不是搬入整个 AccessLoop 工作台。可参考真实 Axe 接入、隔离的托管工作进程、有界探索与稳定检查；不要照搬默认主动导航、大量样例/修复/AI 编排耦合或仅供 demo 的分发方式。

参考的滚动实现位于该提交的 `samples\accessloop\AccessLoop\NativeExploreSession.Scroll.cs`：已有按视口保留 25% 重叠、稳定检查、动作/状态预算和原位置恢复。但它要求事先配置容器、顶部和底部标记，并拒绝嵌套容器及变化的内容范围，不能当作通用真实应用探索已验证。PowerToys 的例子是配置式 `survey`，不是任意页面自动滚动。

## 当前已经实现什么

| 能力 | 已有实现及在报告中的形式 | 不要扩大的结论 |
| --- | --- | --- |
| Axe 规则 | Axe.Windows 2.4.2；`groups[].findings` 保留规则、说明、修复指导、标准标签和原始出现次数 | 出现次数不是唯一问题数；无失败不是全部规则或整条准则通过 |
| 实际执行证据 | 通过受支持的本地回调收集访问次数和规则结果，展示为 `execution` 及 HTML 执行区；没有网络遥测上传 | Pass/Fail/Uncertain 是规则出现统计；Uncertain 没有可可靠分配的控件位置 |
| UIA 元数据 | `evidence.elements` 的本次编号、父编号、RuntimeId、边界、可空状态和完整性；只有完整身份唯一匹配时才关联引擎项 | 不是完整视觉树、跨状态稳定 ID、同一瞬间的数据或源码定位 |
| 名称与文字 | Button、ListItem、Hyperlink 的 `accessibleName` 与后代 Text 的 `textContent`；保留原始片段、来源、状态和省略原因 | 不合并成假定标签，不输出自研匹配结论；其他类型、控件外标签和缺失 TextPattern 仍有缺口 |
| 尺寸观察 | `targetSizeObservations` 记录部分启用、屏上、可调用按钮小于 24 DIPs 的情况，与引擎失败分开 | 未判断间距、等效目标等例外，不直接算 WCAG 违规 |
| 截图和编号 | 默认不截图；显式启用时只取目标窗口，编号只覆盖可靠关联的诊断元素，无法标注时写原因 | 不激活/还原、不抓桌面；不是全部标签的标框，也不保证业务像素已脱敏 |
| Agent 报告入口 | JSON、离线 HTML、嵌入后写出的 `agent-guide.md`；区分规则失败、事实、推断和未执行项 | 不自动调用 agent，不制造结论，不凭空把控件映射到 XAML 文件和行 |
| 单状态验证 | `scripts\test-accessibility-worker.ps1`：缺陷/修正、双窗口、文字、隐私、最小化及挂起 Provider 对照 | 已有受控对照不等于全部框架、环境或正式发行验收 |
| 多状态滚动 | `scripts\test-accessibility-scroll.ps1` 仅管理自有测试应用；保留初始状态、回顶部、重叠采样、独立状态报告及恢复结果 | 最终桌面矩阵未完成；不切标签、展开或进入内层容器，不改变公共 `winapp ui scroll` |
| 运行隔离 | 托管 worker 与 NativeAOT CLI 分离；超时/取消只终止自己的子进程，已有完整核心结果尽量保留 | 仍是内部实验，没有公共诊断命令、正式安装包或干净机器免额外运行时的完整验收 |

名称和文字每段最多 256 字符，超长则省略而非截断。敏感子树、编辑/文档内容、隐私或可见性未知、屏外内容等受限制；含敏感/编辑后代或不完整子树的聚合名称也省略，避免间接导出值。可用空字符串、主动省略和读取失败必须分开。

源码入口：`src\winapp-CLI\WinApp.Accessibility.Worker\` 包含引擎接入、报告及进程协调；`src\winapp-CLI\WinApp.UIAutomation\Services\UiAutomationService.Diagnostics.cs` 与 `.Diagnostics.Capture.cs` 包含证据和截图采集。`src\winapp-CLI\WinApp.UIAutomation.Tests\` 中的 `AccessibilityWorkerTests.cs`、`AccessibilityScreenshotTests.cs` 和 `AccessibilityScrollTests.cs` 是定向回归入口。

滚动入口：worker 的 `FixtureScrollProbe.cs`、UIA 的 `Services\UiAutomationService.Diagnostics.Scroll.cs`、`scripts\test-accessibility-scroll.ps1` 和 `tests\accessibility\WinUiFixture\App.xaml.cs`。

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

最初 VanArsdel 和 Gallery 主页在本原型及参考方案中都未返回 Axe 失败，这促使我们补充实际规则执行和原始证据，而不是另造一套规则来制造问题。Gallery 另一次复查的 8 次尺寸规则出现对应 4 个重复分组中的 RuntimeId；被视口裁剪的文字还可能报告 `offscreen: false` 但高度为零。不能据此认定 8 个独立缺陷或直接建议增大按钮。

## 完成滚动验证后，继续整个项目而不是宣布结束

用户正在逐项评审现有功能，目的是理解“想做什么、已做到哪、报告怎样体现、瓶颈是什么、是否值得继续补”。标签比较这一项已经讨论并改为原始证据，滚动是正在收尾的下一项。后续应回到这种评审方式，不是只修完滚动就结束，也不是跳过讨论直接实现全部目录。

每次选一个具体能力，结合当前源码和一份新生成的报告回答：目标是什么；采到了什么；哪些判断来自 Axe、哪些只是工具观察、哪些需要 agent；HTML/JSON/agent 指引具体在哪里展示；缺少的是数据、API、探索范围还是语义判断；是否值得补，以及最小下一步是什么。先给结论和一个具体例子，不重复抄整张标准目录。

优先收尾当前滚动矩阵，再按用户选择评审引擎范围与结果表达、其他证据缺口或后续状态探索。标签页切换需要重新确认具体目标和操作范围；颜色对比度、键盘/焦点、读屏器、媒体、环境变化等没有因列在目录里就获得实现或桌面操作授权。开发者可查看获准的源码帮助诊断，但不要默认附加 DevTools、改源码、改系统主题或运行修复循环。

正式接入前仍需解决或确认：Axe 实际扫描根不可核实的范围约定；正式隐私/截图默认值；公共命令、JSON 和退出码；组件随包还是自动获取；许可、架构及常规分发渠道。自包含 x64 开发原型能运行，不等于这些产品决定已完成。阶段状态和待决项回到设计文档维护，不在多处追加另一套路线图。

## 给 DevBox 新会话的启动提示词

```text
请接手 microsoft/winappCli 的整个 accessibility 诊断项目，不是仅修滚动，也不是重新从零设计。
先确认当前分支为 docs/accessibility-diagnostics-design，并完整阅读 accessibility-handoff.md，再按其中顺序阅读设计、核验目录和 AgentGuide.md。
保留已确认的方向：成熟标准优先、尽量复用 Axe、工具采集事实而 agent 做语义诊断、普通扫描被动、每状态独立报告、无合规总分。
先确认这是用户指定的专用 DevBox，再完成最新重叠滚动实现的受控验证；保留前台和目标身份保护，不恢复未知动作。
不要添加首尾标记参数，不要自动切标签、展开折叠区或修改系统设置。
滚动验证结束后，继续和用户逐项评审已有功能：目标、采集数据、算法来源、报告呈现、瓶颈和最小值得补的下一步。
原共享主机上的桌面操作已停止；本地 artifacts 和会话临时文件没有随 Git 上传，应在此处重新生成受控报告。
```

## 哪些东西不会随代码迁移

本地 `artifacts\` 中的报告、截图、构建输出，以及 Copilot 会话目录中的临时 helper 没有提交。不要为了搬迁而上传应用截图、业务文字、凭据或整个用户配置目录。在 DevBox 重新生成受控报告即可。

`scripts\build-cli.ps1 -Stage Cli` 会删除 `artifacts\` 及根目录和 CLI 目录下的 `TestResults`。需要保留报告时，先移到同盘安全目录，在 `finally` 中恢复，再运行构建；不要直接销毁已有证据。
