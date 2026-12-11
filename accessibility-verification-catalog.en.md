# Windows App Accessibility Verification Catalog

**Status: Draft requirements catalog awaiting confirmation; capability columns do not establish full criterion coverage or app conformance.**

English version of [the Chinese catalog](accessibility-verification-catalog.md).

First establish what an app should be checked for, then determine the evidence needed to evaluate it, and only then investigate tools and implement checks. This catalog covers the entire app and its relevant states; it is not limited to what a single scan of the current window can observe. See `accessibility-diagnostics-design.md` for the delivery sequence.

For example, "the Save button should have an accessible name" is something to verify. Whether the name is missing, whether it is accurate, and whether the role and state are correct are separate checks. A tool's ability to detect a nonempty name must not reduce the entire requirement to name presence.

## 1. Baseline and How to Use It

Use the following three layers of guidance, keeping their authority and purpose distinct:

| Layer | Source | Role in this catalog |
| --- | --- | --- |
| Standards reference baseline | Level A and AA success criteria in [WCAG 2.2, 2024-12-12 Recommendation][wcag] | Retain all 55 entries, including those that are currently difficult to automate |
| Interpretation for native software | [WCAG2ICT, 2025-12-11 Group Note][ict] | Explain how Web terminology applies to non-Web software, including scope and limitations; it does not independently create mandatory requirements |
| Windows platform supplements | UI Automation (UIA) control contracts and Microsoft app design guidance | Record platform technical requirements separately from best practices, without presenting them as additional WCAG criteria |

The entries are discussion-oriented summaries, not the normative text or an official interpretation. Any conformance determination must consult the linked originals, definitions, exceptions, and applicability guidance. Selecting this baseline does not establish legal compliance for a procurement process, jurisdiction, or industry.

A "static catalog" means that the requirements are version-controlled, not that every check only reads UI properties. Keyboard operation, theme changes, consistency across states, media content, and complete workflows remain in scope even when general-purpose tools cannot yet evaluate them reliably.

### 1.1 Keep Three Levels Separate

| Level | Question it answers | Example |
| --- | --- | --- |
| Standards requirement | What outcome should be achieved? | 4.1.2: A control's name, role, value, and related information are available to assistive technology |
| Concrete check | For which objects, under which conditions, and how is one aspect evaluated? | Does a button that requires a name expose a nonempty accessible name? |
| Tool implementation | Which API, engine, or interaction sequence obtains the evidence? | Investigate later; this catalog does not predetermine the implementation |

One standards requirement can produce multiple checks, and one check can relate to multiple requirements. Passing a check does not establish that the entire requirement is satisfied. Having no tool implementation does not make a requirement inapplicable.

### 1.2 Reading the Capability Columns

The columns describe **Axe.Windows 2.4.2** and reference branch `lei9444-accessloop-design-feasibility` (`fdef8371`), investigated on 2026-12-03, not the Web-oriented axe-core.

**SDK:** Partial checks only a technical subcondition; Hint cannot determine whether the requirement is satisfied; Not found means no matching decision criteria were found in this version, not that implementation is impossible.

**Reference branch:** Integrated means source-confirmed; Experimental means execution evidence in Section 8; Observation only collects related information; Configured requires developer-supplied actions and expectations rather than inferring business intent. audit and Scenario/Loop are distinguished.

**winappcli reuse feasibility:** Based on code baseline `f578e0d1` on the current design branch, not features already delivered by the reference branch. Extendable means existing evidence/action entry points can support new bounded checks; Configured additionally needs declared actions, expectations, or scope, but no human clicking during execution; Specialist work means essential data, environment control, or decision methods are missing and existing commands alone are insufficient. Each cell states reusable parts and remaining gaps, not full-criterion automation. This is source-confirmed feasibility analysis; the proposed checks have not been implemented or verified end to end.

Reuse entry points: [UIA queries/actions](src/winapp-CLI/WinApp.UIAutomation/Services/IUiAutomation.cs), [supported properties](src/winapp-CLI/WinApp.UIAutomation/Models/UiPropertyNames.cs), [text attributes](src/winapp-CLI/WinApp.UIAutomation/Services/UiAutomationService.TextAttributes.cs), [WinUI DevTools](docs/guides/devtools-advanced.md), and [recording](src/winapp-CLI/WinApp.UIAutomation.Recording/IUiRecordingService.cs). DevTools loads components into supported WinUI 3 processes; it is not passive UIA access to arbitrary apps, and property writes change runtime state. Keyboard/pointer input and theme/text-size changes are active tests requiring separate authorization; system-setting tests belong in isolated environments, not the shared desktop by default. Current UIA properties/recording are not audit event collection. Unreadable/unknown data, truncated trees, or missing frames must not become passes.

## 2. Establish the Scope of a Specific App

Before verification, record the app version, platform and framework, language, and the following scope information. This section identifies what must be known, not whether configuration, app declarations, or another mechanism supplies it.

| Scope | What to establish |
| --- | --- |
| Windows and states | Main windows, dialogs, menus, tooltips, collapsed content, scrolling and virtualized content, loading states, and error states |
| Complete workflows | For example, filling in and submitting a form, signing in, saving, or making a payment; checking only the entry screen is insufficient |
| Content types | Text, images, charts, tables, audio, video, and live content; absent content must not be counted as a pass |
| Input methods | Keyboard, pointer, touch, dragging, device motion, and alternative ways to perform the same actions |
| Environment | Supported window sizes, display scaling, text sizes, contrast themes, and assistive technology configurations |
| Program boundaries | A single native program, embedded Web content, or a set of software programs as defined by WCAG2ICT |

For each catalog entry, record whether it applies, whether its applicability conditions have been confirmed absent, or whether applicability is unknown. Unvisited screens, unopened menus, and unavailable data must not be marked "not applicable." The absence of media in one state does not establish that the entire app contains no media.

A not-applicable determination must refer to the actual feature scope or the standard's conditions. For example, "this version contains no audio or video content" can support an applicability decision for media criteria; "the scanner found no video control" alone cannot.

### 2.1 Key Interpretations for Native Software

The labels below are referenced in Section 3. They are navigation aids, not substitutes for the full linked guidance.

| Label | How to apply it |
| --- | --- |
| N1: Sets of software programs | [2.4.1][ict-bypass], [2.4.5][ict-ways], [3.2.3][ict-navigation], [3.2.4][ict-identification], and [3.2.6][ict-help] concern multiple software programs meeting a specific definition. Multiple screens within one app do not automatically constitute such a set; internal consistency and efficient navigation are listed separately as platform recommendations |
| N2: Input purpose | [1.3.5][ict-purpose] depends on whether the technology supports semantic attributes for input purposes; it does not require browser autocomplete on every field, and a nonempty name does not satisfy it |
| N3: Text spacing | [1.4.12][ict-spacing] concerns markup-based content that allows users to modify the relevant text-spacing properties. XAML can be in scope; native apps are not universally exempt, nor must an app introduce its own spacing settings |
| N4: Language | Under [3.1.2][ict-language], a lack of a language-marking mechanism supported by assistive technology can mean the requirement cannot be satisfied; a scanner's inability to read it is not an exemption |
| N5: Dimensions and reflow | [1.4.10][ict-reflow] and [2.5.8][ict-target] require equivalent units and applicability guidance for non-Web environments. Do not compare UIA physical screen pixels directly against CSS pixel thresholds; account for platform limitations and two-dimensional layout exceptions |
| N6: Status messages | Interpret [4.1.3][ict-status] using platform accessibility services; non-markup interfaces still need to communicate status without moving focus, but native controls are not mechanically required to expose ARIA attributes |

WCAG 2.2 removed 4.1.1 Parsing; it is not an active criterion in this baseline. Closed functionality, specialized devices, and scenarios beyond ordinary desktop apps require separate consideration of the relevant WCAG2ICT guidance; this catalog does not infer exemptions for them.

## 3. WCAG 2.2 A/AA: Complete Requirements Index

The index retains **31 Level A and 24 Level AA criteria, for a total of 55**. Levels are cumulative: an AA baseline includes applicable Level A criteria. This is a requirements index, not 55 fully specified, implemented, and accepted detection rules.

### 3.1 Perceivable: 20 Criteria

| Criterion | Level | What to verify | Conditions and native-software boundaries | Axe SDK | Reference branch | winappcli reuse feasibility |
| --- | --- | --- | --- | --- | --- | --- |
| [1.1.1 Non-text Content](https://www.w3.org/TR/WCAG22/#non-text-content) | A | Meaningful images, icons, charts, and similar content have equivalent text; graphical controls have names that express their purpose | Distinguish exceptions for decoration, sensory experiences, tests, and media; do not require a Name on every node | Partial: graphical button name presence | Experimental: missing names in WinUI 3/WinForms; not equivalence | Configured: reuse UIA Name and DevTools content reads; add expected-text assertions. Image/chart equivalence still needs content-specific evidence. |
| [1.2.1 Audio-only and Video-only (Prerecorded)](https://www.w3.org/TR/WCAG22/#audio-only-and-video-only-prerecorded) | A | Prerecorded audio-only or video-only content has an appropriate equivalent alternative | Check the required alternative for the media type; distinguish media that is itself a clearly labeled alternative for text | Not found | Automated media-equivalence judgment is not implemented | Specialist work: ui can operate a player, not establish complete media alternatives; add media-resource access and content evaluation. |
| [1.2.2 Captions (Prerecorded)](https://www.w3.org/TR/WCAG22/#captions-prerecorded) | A | Prerecorded audio in synchronized media has captions covering the necessary sound information | A caption track's existence does not establish accuracy, completeness, or synchronization; retain the original exceptions | Not found | Not implemented | Specialist work: reuse playback actions and recording; add caption-track, audio, and synchronization analysis, not a caption-button presence check. |
| [1.2.3 Audio Description or Media Alternative (Prerecorded)](https://www.w3.org/TR/WCAG22/#audio-description-or-media-alternative-prerecorded) | A | Necessary visual information in prerecorded video within synchronized media has audio description or a media alternative | An arbitrary brief video description is not a complete alternative; also consider the AA requirement in 1.2.5 | Not found | Not implemented | Specialist work: reuse player actions; video, description-track, and alternative-text comparison is missing. |
| [1.2.4 Captions (Live)](https://www.w3.org/TR/WCAG22/#captions-live) | AA | Live audio in synchronized media has captions | Requires live content and its timeline; a static screen cannot establish this | Not found | Not implemented | Specialist work: record visual evidence; add live audio/caption access, latency, and completeness analysis. Current recording does not judge these. |
| [1.2.5 Audio Description (Prerecorded)](https://www.w3.org/TR/WCAG22/#audio-description-prerecorded) | AA | Necessary visual information in prerecorded video within synchronized media is available through audio description | Determine whether the existing audio already conveys the necessary information; do not judge by the number of additional tracks | Not found | Not implemented | Specialist work: operate track selection; coverage of necessary visual information needs content evidence, not UIA or recording alone. |
| [1.3.1 Info and Relationships](https://www.w3.org/TR/WCAG22/#info-and-relationships) | A | Structure and relationships conveyed visually are programmatically determinable or available in text | Examples include fields and labels, groups, and table headers and cells; the existence of a UIA tree alone is insufficient | Partial: heading levels, landmarks, control-tree structure | Error subset integrated; not individually exercised | Extendable: cross-check UIA and WinUI visual trees; add label/header relationship reads and contract criteria. Tree presence does not prove correct relationships. |
| [1.3.2 Meaningful Sequence](https://www.w3.org/TR/WCAG22/#meaningful-sequence) | A | When sequence affects meaning, the correct reading sequence is programmatically determinable | Sorting controls by coordinates does not necessarily produce the correct reading order | Not found | Observation only: UIA tree, not reading-order semantics | Configured: reuse inspect traversal order and add expected reading-order assertions; coordinates cannot establish the intended meaning. |
| [1.3.3 Sensory Characteristics](https://www.w3.org/TR/WCAG22/#sensory-characteristics) | A | Instructions do not rely solely on shape, color, size, location, orientation, or sound | "Click the green button on the right" needs additional instructions that nonvisual users can understand | Not found | Not implemented | Specialist work: collect UI text for candidate warnings; exclusive reliance on sensory cues needs content/task evidence, not keyword-based failures. |
| [1.3.4 Orientation](https://www.w3.org/TR/WCAG22/#orientation) | AA | Content is not unnecessarily restricted to a single display orientation | Retain the essential-orientation exception; assess desktop apps against their supported display environments | Not found | Not implemented | Configured: reuse UI actions, layout reads, and screenshots across specified environments; add display-orientation control, not an aspect-ratio substitute. |
| [1.3.5 Identify Input Purpose](https://www.w3.org/TR/WCAG22/#identify-input-purpose) | AA | Applicable fields collecting user information can express their input purpose | N2; account for the original input-purpose categories and technology-support conditions | Not found | Not implemented | Specialist work: current property reads lack input-purpose semantics; establish the platform representation and extend collection, not inference from Name or input type. |
| [1.4.1 Use of Color](https://www.w3.org/TR/WCAG22/#use-of-color) | A | Color is not the only visual means of conveying information, indicating actions, or distinguishing elements | Another color is not enough; the alternative cue must convey the same information | Not found | Not implemented | Configured: reuse state actions, text, and screenshots to check non-color cues for known states; add state semantics and visual analysis, not color differences alone. |
| [1.4.2 Audio Control](https://www.w3.org/TR/WCAG22/#audio-control) | A | Audio that plays automatically for more than 3 seconds can be paused or stopped, or its volume can be controlled independently of the overall system volume | Requires evidence of actual playback behavior and available controls | Not found | Not implemented | Configured: reuse player-control actions and timing; add app audio/volume observation and autoplay criteria. Current recording does not measure sound. |
| [1.4.3 Contrast (Minimum)](https://www.w3.org/TR/WCAG22/#contrast-minimum) | AA | Applicable text and images of text meet minimum contrast ratios against their backgrounds: 4.5:1 for ordinary text and 3:1 for large-scale text | Correctly establish colors, font size, weight, and exceptions; checking a contrast theme does not replace checking the default experience | Not found | Custom partial: numeric WinForms results; all ten WinUI 3 results inconclusive | Extendable: UIA reads foreground/font size/weight; DevTools can supply WinUI brushes. Add background/text-range collection, compositing, and exceptions; brush values are not final pixels. |
| [1.4.4 Resize Text](https://www.w3.org/TR/WCAG22/#resize-text) | AA | Applicable text can be resized to 200% without loss of content or functionality | Platform capabilities may be used; retain the original exceptions for captions, images of text, and similar cases; changing DPI alone is not equivalent | Not found | Not implemented; environment.matrix unsupported | Configured: reuse DevTools property edits, layout, and screenshots for specified text-enlargement regressions; add content/function assertions. This does not test the system text-scaling path. |
| [1.4.5 Images of Text](https://www.w3.org/TR/WCAG22/#images-of-text) | AA | Use actual text rather than images of text when the technology can achieve the presentation | Retain exceptions for customizable or essential presentation; handle logos and similar content according to the definitions | Not found | Not implemented | Specialist work: DevTools/UIA distinguish some image/text nodes; add image-text recognition, purpose, and exception evidence. No general decision capability exists. |
| [1.4.10 Reflow](https://www.w3.org/TR/WCAG22/#reflow) | AA | Applicable content reflows at the specified equivalent dimensions without loss of information or functionality and without requiring two-dimensional scrolling | N5; the reference width is 320 CSS pixels for vertically scrolling content, and the reference height is 256 CSS pixels for horizontally scrolling content; retain two-dimensional layout exceptions and platform guidance | Not found | Not implemented; environment.matrix unsupported | Configured: reuse layout, scrolling, and screenshots; add real window-size control, equivalent units, and content-loss assertions. Container Width edits are not real viewport tests. |
| [1.4.11 Non-text Contrast](https://www.w3.org/TR/WCAG22/#non-text-contrast) | AA | Visual information necessary to identify controls, states, and required graphics has at least 3:1 contrast against adjacent colors | Distinguish exceptions for inactive controls, unmodified platform appearance, and essential presentation; not every border or decoration needs measurement | Not found | Not implemented; text contrast is not a substitute | Specialist work: reuse DevTools brushes and screenshots; identify necessary graphics, adjacent backgrounds, states, and composited pixels. Text-contrast checks are not a substitute. |
| [1.4.12 Text Spacing](https://www.w3.org/TR/WCAG22/#text-spacing) | AA | Applying the specified line, paragraph, letter, and word spacing does not cause loss of content or functionality | N3; use the original values and language exceptions when specifying checks; do not exclude an interface solely because it is native | Not found | Not implemented | Configured: use DevTools property edits as an entry point; verify spacing reads/writes, units, and restoration per applicable control, then assert content/function preservation. |
| [1.4.13 Content on Hover or Focus](https://www.w3.org/TR/WCAG22/#content-on-hover-or-focus) | AA | Additional content appearing on hover or focus is dismissible, hoverable, and persistent where applicable | Requires triggering and interacting with the content; retain the original conditions and exceptions, including those involving error messages and platform-controlled content | Not found | Not implemented | Configured: reuse hover, keyboard, focus, and UI queries; add trigger, pointer-entry, persistence, and Escape-dismissal assertions, including separate popups and exceptions. |

### 3.2 Operable: 20 Criteria

| Criterion | Level | What to verify | Conditions and native-software boundaries | Axe SDK | Reference branch | winappcli reuse feasibility |
| --- | --- | --- | --- | --- | --- | --- |
| [2.1.1 Keyboard](https://www.w3.org/TR/WCAG22/#keyboard) | A | Functionality can be completed through a keyboard interface without requiring specific keystroke timing | Retain the exception for functionality that inherently depends on the input path; a focusability declaration or successful UIA Invoke is insufficient | Hint: focus properties, absent from automation output | audit observes only; Scenario/Journey can configure Tab/Enter and result checks | Configured: reuse send-keys, get-focused, wait-for, and state reads; add task assertions. Do not substitute Invoke/direct focus for keyboard steps. |
| [2.1.2 No Keyboard Trap](https://www.w3.org/TR/WCAG22/#no-keyboard-trap) | A | After focus enters a component, the user can leave it using a keyboard; nonstandard exit methods are explained | Cycling within a modal dialog is not inherently a trap, and a finite number of repeated Tab presses does not establish one | Not found | audit records repetitions; Loop can configure exit keys and focus checks, not discover traps | Configured: reuse keys and focus queries; add entry/exit assertions for known components. Tab cycles are hints only; distinguish valid modal scopes. |
| [2.1.4 Character Key Shortcuts](https://www.w3.org/TR/WCAG22/#character-key-shortcuts) | A | Character-only shortcuts can be turned off, remapped, or limited to when the relevant component has focus | Identify the actual shortcuts and their scope; do not apply this requirement indiscriminately to all shortcuts | Not found | Not implemented | Configured: reuse character input and focus/state reads; assert declared shortcut scope and off/remap behavior. Hidden shortcuts cannot be exhaustively discovered. |
| [2.2.1 Timing Adjustable](https://www.w3.org/TR/WCAG22/#timing-adjustable) | A | Time limits set by content can be turned off, adjusted, or extended as required | Check exceptions for real-time events, essential limits, long limits, and other cases; requires the full behavior before and after a timeout | Not found | Not implemented | Configured: reuse input, waiting, and state queries; assert known timeout warnings, extensions, and expiry. Add long-running support or app test hooks and exception data. |
| [2.2.2 Pause, Stop, Hide](https://www.w3.org/TR/WCAG22/#pause-stop-hide) | A | Applicable moving, blinking, scrolling, and auto-updating content can be controlled | The conditions for motion and auto-updating differ; do not apply a blanket 5-second exemption; retain the essential-activity exception | Not found | Not implemented | Configured: reuse recording and pause/control actions; add motion/update detection, duration, and post-stop assertions. Pixel changes alone do not establish failure. |
| [2.3.1 Three Flashes or Below Threshold](https://www.w3.org/TR/WCAG22/#three-flashes-or-below-threshold) | A | Flashing stays within the per-second limit or the general and red flash thresholds | Requires sufficient temporal, luminance, and area information; a few screenshots without visible flashes do not establish safety | Not found | Not implemented | Specialist work: recording supplies timestamped frames; validate sampling, dropped frames, and scaling, then add luminance/red-flash/area analysis. Default 15 fps is not conformance evidence. |
| [2.4.1 Bypass Blocks](https://www.w3.org/TR/WCAG22/#bypass-blocks) | A | Repeated content in an applicable set has a bypass mechanism | N1; efficient navigation within an app is listed separately under Windows recommendations; internal screens do not automatically form a set of software programs | Not found | Not implemented; Tab traces do not establish bypass | Configured: establish N1 applicability, then reuse keys/focus queries to test declared bypass routes; specify repeated blocks and targets, not just Tab counts. |
| [2.4.2 Page Titled](https://www.w3.org/TR/WCAG22/#page-titled) | A | Windows or screens have titles describing their topic or purpose | Use the native-software interpretation, not a requirement for an HTML title; a nonempty but meaningless title is insufficient | Not found | Observation only: window title, not purpose | Configured: reuse window titles/UIA names and add expected-topic assertions per window/screen; nonempty text is only a subcheck. |
| [2.4.3 Focus Order](https://www.w3.org/TR/WCAG22/#focus-order) | A | When sequential navigation affects meaning or operation, focus order preserves meaning and operability | This does not mandate pixel-by-pixel left-to-right order; consider the task and dynamic states | Not found | Focus traces; Loop can assert configured focus, not judge appropriate order | Configured: reuse keys, focus, and state reads; add task-specific ordering constraints, not a fixed whole-tree or coordinate sort. |
| [2.4.4 Link Purpose (In Context)](https://www.w3.org/TR/WCAG22/#link-purpose-in-context) | A | A link's purpose can be determined from its text or programmatically determined context | Retain the exception for content ambiguous to users generally; do not judge "More" without its context | Hint: hyperlink name uniqueness (Warning) | Purpose evaluation not implemented; Warning not exported | Configured: collect link Name, ancestors, and nearby text against known purposes; add programmatic context relationships and semantic evidence, not automatic failures for 'More'. |
| [2.4.5 Multiple Ways](https://www.w3.org/TR/WCAG22/#multiple-ways) | AA | There is more than one way to locate content in an applicable set | N1; interpret process-step exceptions and platform-provided location mechanisms through WCAG2ICT | Not found | Not implemented | Configured: establish N1 applicability, then reuse input/queries to verify declared alternative routes to the same content, including process exceptions. |
| [2.4.6 Headings and Labels](https://www.w3.org/TR/WCAG22/#headings-and-labels) | AA | Provided headings and labels describe their topic or purpose | This is not equivalent to a nonempty name and does not require adding a heading to every container | Hint: rejects framework-class-name and similar forms | Integrated; configured ExpectedName comparison, not purpose inference | Configured: reuse Name, text, and WinUI content reads; add expected heading/label assertions. Intended purpose still needs task/content evidence. |
| [2.4.7 Focus Visible](https://www.w3.org/TR/WCAG22/#focus-visible) | AA | Keyboard-operable interfaces have a visible keyboard focus indicator | Requires actual focus states; do not introduce AAA focus-appearance thresholds | Not found | Not implemented; focus events do not prove visibility | Specialist work: reuse real keyboard focus and before/after screenshots; separate focus indicators from animation/hover changes. Properties or arbitrary pixel differences do not prove visibility. |
| [2.4.11 Focus Not Obscured (Minimum)](https://www.w3.org/TR/WCAG22/#focus-not-obscured-minimum) | AA | A component receiving keyboard focus is not entirely hidden by author-created content | Partial obscuring does not directly fail this minimum requirement; retain the original notes about user-moved and dismissible content | Not found | Not implemented; rectangles do not prove absence of obscuring | Specialist work: reuse focused bounds, DevTools layout, and screen capture; determine author-content occlusion/clipping and visible regions. Window capture or IsOffscreen is insufficient. |
| [2.5.1 Pointer Gestures](https://www.w3.org/TR/WCAG22/#pointer-gestures) | A | Multipoint or path-based gestures have a single-pointer alternative that does not require that gesture | Retain the essential-gesture exception; verify that the alternative completes the same function | Not found | Not implemented | Configured: reuse touch, click, and state reads to compare declared gestures with single-pointer alternatives; supply function mappings, not keyboard substitutes. |
| [2.5.2 Pointer Cancellation](https://www.w3.org/TR/WCAG22/#pointer-cancellation) | A | Single-pointer operations complete on release, support cancellation or reversal, or meet another permitted condition | This does not universally prohibit activation on press; assess reversal and essential-action exceptions | Not found | Not implemented | Configured: reuse mouse/touch injection and state queries; add split down/move/up control with intermediate observations. Whole Click/Drag calls do not establish activation timing. |
| [2.5.3 Label in Name](https://www.w3.org/TR/WCAG22/#label-in-name) | A | A control with a visible text label has an accessible name containing that text | The visible label and accessible name are separate evidence sources and cannot substitute for each other | Not found | Not implemented; label.visible-match unsupported | Extendable: compare WinUI DevTools visible Text/Content with UIA Name; add cross-tree mapping, visibility, and text normalization. Image/custom-drawn labels need separate evidence. |
| [2.5.4 Motion Actuation](https://www.w3.org/TR/WCAG22/#motion-actuation) | A | Functions triggered by device or user motion have a UI alternative, and motion responses can be disabled | Retain exceptions for supported accessibility interfaces and essential motion | Not found | Not implemented | Specialist work: ui can operate declared alternative buttons; motion/sensor simulation and disablement checks need app test hooks or a device environment. |
| [2.5.7 Dragging Movements](https://www.w3.org/TR/WCAG22/#dragging-movements) | AA | Dragging functionality can also be completed using a single pointer without dragging | Retain exceptions for essential actions and unmodified platform functionality; a keyboard alternative alone does not satisfy the entire requirement | Not found | Not implemented | Configured: reuse drag, click, and state reads to compare declared drag and non-drag single-pointer routes; specify equivalent outcomes and exceptions. |
| [2.5.8 Target Size (Minimum)](https://www.w3.org/TR/WCAG22/#target-size-minimum) | AA | Pointer targets are at least 24 by 24 CSS pixels or meet an allowed alternative condition | N5; account for spacing, equivalent controls, inline targets, platform control, and essential-presentation exceptions; a bounding rectangle is not necessarily the hit area | Not found | Not implemented; pointer.targets unsupported | Extendable: reuse UIA bounds and DevTools layout for size candidates; add DPI/equivalent units, actual hit regions, spacing, and exceptions. Do not compare physical pixels directly with 24. |

### 3.3 Understandable: 13 Criteria

| Criterion | Level | What to verify | Conditions and native-software boundaries | Axe SDK | Reference branch | winappcli reuse feasibility |
| --- | --- | --- | --- | --- | --- | --- |
| [3.1.1 Language of Page](https://www.w3.org/TR/WCAG22/#language-of-page) | A | The default human language of the software's content is programmatically determinable | This is not the source-code language; the operating system language alone does not establish the content language | Not found | Not implemented | Extendable: investigate WinUI Language through DevTools property reads; add UIA Culture reads with support/error states. OS language is not content language. |
| [3.1.2 Language of Parts](https://www.w3.org/TR/WCAG22/#language-of-parts) | AA | Passages or phrases in different languages can be programmatically identified | N4; retain exceptions for proper names, technical terms, indeterminate language, and other specified cases | Not found | Not implemented | Specialist work: reuse TextPattern/WinUI access, but add range-level language collection and assistive-technology support checks. Control-level language does not prove language of parts. |
| [3.2.1 On Focus](https://www.w3.org/TR/WCAG22/#on-focus) | A | Merely receiving focus does not unexpectedly change context | Assess the actual change of context; this does not prohibit all UI updates | Not found | Focus/event observations; no context-change criteria | Configured: reuse real keyboard navigation, window lists, and focus snapshots; add unexpected-navigation/dialog assertions. Define context changes and add events for transient changes. |
| [3.2.2 On Input](https://www.w3.org/TR/WCAG22/#on-input) | A | Changing a control's setting does not automatically change context without prior notice | Distinguish value changes, ordinary feedback, and changes of context | Not found | Event observations; no input-semantics or prior-notice criteria | Configured: reuse input and state queries; assert context after setting changes. Supply prior-notice evidence and events for transient changes; set-value is not every real input path. |
| [3.2.3 Consistent Navigation](https://www.w3.org/TR/WCAG22/#consistent-navigation) | AA | Repeated navigation in an applicable set retains its relative order unless the user initiates a change | N1; internal consistency within a single app can be assessed as a platform recommendation | Not found | Not implemented | Configured: establish N1 applicability; compare mapped navigation items across inspect snapshots. Add stable matching; report single-app consistency separately as platform guidance. |
| [3.2.4 Consistent Identification](https://www.w3.org/TR/WCAG22/#consistent-identification) | AA | Components with the same functionality in an applicable set are identified consistently | N1; consistency does not establish that the identification itself is correct | Not found | Not implemented | Configured: reuse Name/content snapshots for declared same-function components; identical icons or AutomationIds do not establish functional equivalence. |
| [3.2.6 Consistent Help](https://www.w3.org/TR/WCAG22/#consistent-help) | A | Repeated help mechanisms of the specified kinds retain their relative order in an applicable set | N1; first establish that the relevant help mechanisms exist; this does not require every app to introduce a help service | Not found | Not implemented | Configured: establish N1 and help-mechanism scope; compare specified help items across tree snapshots, accounting for user-initiated changes. |
| [3.3.1 Error Identification](https://www.w3.org/TR/WCAG22/#error-identification) | A | Automatically detected input errors identify the affected item and describe the error in text | Requires actual error states, not merely the presence of an error icon | Not found | Automated semantic evaluation not implemented | Configured: reuse form input/submission, text, and state reads; assert expected error text and field association for known invalid inputs. Extend relationship collection, not icon detection alone. |
| [3.3.2 Labels or Instructions](https://www.w3.org/TR/WCAG22/#labels-or-instructions) | A | Necessary labels or instructions are provided when user input is required | This does not require HelpText on every control; accessible names and visible instructions are not fully equivalent | Not found | Not implemented | Configured: reuse UIA/DevTools text reads; add required field-label/instruction expectations and visibility assertions. Missing HelpText alone is not a failure. |
| [3.3.3 Error Suggestion](https://www.w3.org/TR/WCAG22/#error-suggestion) | AA | Suggestions are provided for input errors when a correction is known | Retain exceptions concerning security or the purpose of the content; suggestions should address the actual problem | Not found | Not implemented | Configured: reuse error triggering and text reads against known corrections; supply business rules and security exceptions. Arbitrary message text is not an effective suggestion. |
| [3.3.4 Error Prevention (Legal, Financial, Data)](https://www.w3.org/TR/WCAG22/#error-prevention-legal-financial-data) | AA | Applicable legal or financial actions, data changes or deletions, and test submissions can be reversed, checked, or confirmed | This does not require confirmation dialogs for every button; identify the high-risk action and permitted safeguards | Not found | Not implemented | Configured: reuse input, confirmation/undo actions, and result queries; add app-result checks or a test backend and resettable data. Never probe real transactions. |
| [3.3.7 Redundant Entry](https://www.w3.org/TR/WCAG22/#redundant-entry) | A | Information already supplied and required again in the same process is automatically populated or available for selection | Retain exceptions for essential re-entry, security, and information that is no longer valid; requires complete-workflow evidence | Not found | Not implemented | Configured: reuse multi-step input, value reads, and selection; map repeated information and assert reuse within a process. Handle stale/security exceptions without reporting sensitive values. |
| [3.3.8 Accessible Authentication (Minimum)](https://www.w3.org/TR/WCAG22/#accessible-authentication-minimum) | AA | Authentication steps do not require a cognitive function test without an alternative or assistance | Assess alternatives, assistance mechanisms, and permitted conditions such as object recognition or personal content; checking only for CAPTCHA is insufficient | Not found | Not implemented | Configured: reuse keyboard input and declared alternative sign-in routes; add test accounts, paste/assistance checks, and cognitive-task classification. Successful sign-in does not prove the criterion. |

### 3.4 Robust: 2 Criteria

| Criterion | Level | What to verify | Conditions and native-software boundaries | Axe SDK | Reference branch | winappcli reuse feasibility |
| --- | --- | --- | --- | --- | --- | --- |
| [4.1.2 Name, Role, Value](https://www.w3.org/TR/WCAG22/#name-role-value) | A | Component names and roles are programmatically determinable; user-settable states, properties, and values are also programmatically settable, and relevant changes can be communicated to assistive technology | Break this into multiple checks; a nonempty name, a declared pattern, or a single emitted event does not establish that the entire criterion is satisfied | Partial: name, role, and pattern-contract subconditions | Name findings experimental; Loop can configure state assertions, not all behavior | Extendable: reuse property reads and explicit Invoke/Toggle/SetValue actions for state-transition assertions; add pattern inventory, unknown states, and events. This does not replace keyboard testing. |
| [4.1.3 Status Messages](https://www.w3.org/TR/WCAG22/#status-messages) | AA | Status messages can be programmatically identified so assistive technology can present them without moving focus | N6; distinguish platform exposure, events, actual screen reader output, and whether users can understand the message | Not found | Observation only: event timeline, not message correctness or speech | Configured: reuse task actions and focus/message snapshots; add LiveRegion/Notification event/property collection linked to actions and expected messages. This does not prove speech output. |

## 4. Windows Platform Technical Requirements and Best Practices

The identifiers in this section are project indexes, not another standard. **Platform technical requirements** refer to requirements in the applicable UIA control contracts and must still be checked by control type and condition. **Platform recommendations** refer to Microsoft design guidance; violating a recommendation is not automatically a WCAG failure.

When the same defect relates to both WCAG and a platform entry, share the evidence and explain each basis without counting it as two independent defects.

| Entry | Classification | What to verify and when it applies | Official source | Axe SDK | Reference branch | winappcli reuse feasibility |
| --- | --- | --- | --- | --- | --- | --- |
| WIN-01: Control exposure and tree structure | Platform technical requirement | When using a UIA control type, expose the control/content elements and structure required by its contract; do not invent a requirement that every layout container be announced | [UIA control type contracts][win-types] | Partial: tree exposure and structure rules | Error subset integrated; tree capture, not exhaustive experiments | Extendable: compare UIA inspect with DevTools trees; add raw/control/content views and truncation/unknown markers. Not every visual-tree node must be exposed. |
| WIN-02: Properties and control patterns | Platform technical requirement | A declared control type supports its required properties and control patterns, including conditional requirements; not every control must support every pattern | [UIA control type contracts][win-types] | Partial: required patterns and some state contracts | Integrated; missing button patterns verified synthetically; Loop has configured state assertions | Extendable: reuse properties and explicit pattern actions; add complete pattern-availability reads, type-specific contracts, and before/after assertions, not merely successful calls. |
| WIN-03: Change events | Platform technical requirement | Relevant changes in focus, value, selection, and state produce the events required by the control's contract | [UIA control type contracts][win-types] | Not found | Observation only: events, not detection of required-event omissions | Configured: reuse UI actions and state reads; current UIA layer has no audit event subscriptions. Add event collection, causal windows, and omission criteria; consult the prototype. |
| WIN-04: Password content protection | Platform technical requirement | Password edit controls correctly declare their password state and do not expose protected content through prohibited value or text interfaces | [Edit control contract][win-edit]; this is not equivalent to all security or privacy requirements | Not found | Not implemented; withholding capture does not verify the app avoids leaks | Extendable: reuse IsPassword reads; add an isolated fixture, in-memory probes, and redacted results. Record only whether leakage occurred; do not persist secrets through ordinary get-value/report paths. |
| WIN-05: Composite control keyboard behavior | Platform recommendation | Lists, menus, and similar controls use the expected Tab, arrow-key, and activation behavior; not every child item must be a Tab stop | [Keyboard accessibility][win-keyboard] | Hint: focus properties | audit observes only; Loop can configure keys and expected states | Configured: reuse keys, focus, and selection/expansion reads; add per-control behavior templates and assertions. Do not require every child to be a Tab stop. |
| WIN-06: System contrast themes | Platform recommendation | Necessary text, states, and controls remain distinguishable and usable under actual contrast themes and runtime theme changes | [Contrast themes][win-contrast]; this is not a check for dark-mode support | Not found | Theme-change verification not implemented | Configured: reuse WinUI brushes/resources, screenshots, and task actions; add actual contrast-theme changes in an isolated environment and readability criteria, not light/dark toggles. |
| WIN-07: System text size | Platform recommendation | The app responds to supported text-size settings without losing necessary content or operations; assess this separately from display scaling | [Windows accessibility checklist][win-checklist] | Not found | Text-size-change verification not implemented | Configured: reuse layout, screenshots, and task assertions; add system text-size control in an isolated environment and runtime-response observation. Direct FontSize edits are not equivalent. |
| WIN-08: Magnifier experience | Platform recommendation | Layout and tasks remain understandable and operable with Magnifier, without making necessary context difficult to follow | [Windows accessibility checklist][win-checklist] | Not found | Not implemented | Specialist work: reuse keyboard tasks and desktop evidence; add Magnifier configuration, viewport/tracking observation, and contextual-usability criteria. Window capture is not the magnified user view. |
| WIN-09: Actual assistive technology experience | Platform recommendation | Under a specified screen reader and configuration, names, states, and feedback for core tasks can be correctly perceived | [Windows accessibility testing][win-testing]; actual output is not equivalent to the occurrence of an event | Not found | Not implemented; reader.output unsupported | Specialist work: reuse task driving; add actual output capture, configuration, and assertions for a specified screen reader. UIA events or synthesized speech are not substitutes. |
| WIN-10: Efficient navigation between major regions | Platform recommendation | For multi-region interfaces, assess whether F6/Shift+F6, access keys, or similar mechanisms reduce traversal effort | [Keyboard accessibility][win-keyboard]; the absence of F6 alone does not establish a WCAG failure | Not found | Not implemented; Tab traces are not a substitute | Configured: reuse send-keys, AccessKey, and focus reads; add declared region/access-key routes and traversal-cost comparisons. Absence of F6 is not an automatic failure. |
| WIN-11: Name and supplementary description quality | Platform recommendation | Names are concise and do not repeat information supplied by the role; supplementary descriptions are provided where needed, rather than required on every control | [Basic accessibility information][win-basics] | Partial: name-format heuristics | Control-type-in-name finding experimental; also configured ExpectedName | Configured: reuse Name, HelpText, and content reads against approved wording/descriptions. Role repetition is a heuristic; string rules alone do not establish concise, accurate names. |
| WIN-12: Custom suggestion lists | Platform recommendation | When autocomplete suggestions exist, the input and suggestion list have a usable relationship, and assistive technology can understand list appearance, selection, and updates | [Text and suggestion-list guidance][win-text] | Not found | Not implemented; ordinary ComboBox structure rules are not a substitute | Configured: reuse input, arrows, focus, and selection reads; add input/list relationships and events, then assert appearance, selection, and commit. Test actual speech separately. |

Do not introduce universal requirements that "every control must have an AutomationId," "names must be globally unique," "static text must be in the Tab order," or "a particular XAML control must be used." When a specific UIA type has a contractual requirement for a property, refine the check according to that contract rather than generalizing it to every control.

CI processes and Microsoft Store declarations in Microsoft's checklist are development or distribution practices, not criteria for identifying accessibility defects in the current UI. They are not currently cataloged as app verification checks.

## 5. Refine Requirements into Discussable, Reproducible Checks

Sections 3 and 4 identify which requirements matter. This section begins to establish what constitutes evidence for one aspect of a requirement. Do not define requirements through API names, engine error codes, or screenshot algorithms.

Borrow the organization of applicability, expectations, assumptions, and examples from [ACT Rules Format 1.1][act]. ACT primarily addresses Web technologies. This catalog borrows its structure without claiming that these native checks are W3C ACT rules or directly transplanting Web rules into XAML.

### 5.1 What Every Check Needs

| Field | Question it must answer |
| --- | --- |
| Stable ID and name | What exactly is being checked? Do not present the ID as a standards identifier |
| Basis and classification | Which aspect of which criterion, or which platform guidance, supports the check? |
| Applicable objects, states, and exceptions | Which controls or content does it apply to, and which circumstances are excluded from this determination? |
| Expectation | What should hold for an applicable object? |
| Required evidence | Which facts and context are needed before deciding? Do not specify the collection tool yet |
| Outcomes and boundaries | When is the check satisfied, not satisfied, or undetermined? Which aspect does it establish? |
| Contrastive examples | At least one satisfying and one failing example, plus exception or insufficient-data cases where needed |
| Specification status | Draft, awaiting confirmation, or confirmed; keep this separate from implementation status |

Record applicability separately from the outcome. When evidence is insufficient, use "undetermined/not verified," not "not applicable" or "passed." Discuss the concrete automation implementation only after confirming applicability and the decision criteria.

### 5.2 Initial Example Checks

All eight checks below are **drafts** intended to establish the right granularity and style of decision criteria. They do not mean Sections 3 and 4 have been fully decomposed. A bounded group of checks can be confirmed first and then implemented; other requirements remain pending refinement rather than being removed.

#### CHK-001: Applicable Buttons Expose a Name

- **Axe SDK:** Partial: null/empty/whitespace rules, with individual applicability
- **Reference branch:** Integrated; synthetic cases and missing-name WinUI 3/WinForms experiments
- **Basis:** The name aspect of 4.1.2; graphical buttons also relate to 1.1.1.
- **Applicability:** User-operable buttons that require a name; do not extend this to decoration, pure layout containers, or unknown nodes that cannot be evaluated.
- **Expectation and evidence:** Obtain the button's accessible name and evidence that the read succeeded; the name is neither empty nor whitespace-only.
- **Outcome boundaries:** Determine failure only after confirming applicability and successfully reading an empty name. Unsupported or failed reads are undetermined. Satisfying this check does not establish name accuracy.
- **Examples:** A Save icon button named "Save" satisfies name presence; the same button with an empty name does not. A Name read exception alone does not establish a missing name.

#### CHK-002: Names Express the Actual Purpose

- **Axe SDK:** Name-form hints only, not business purpose
- **Reference branch:** Configured ExpectedName, not automatic purpose inference
- **Basis:** Descriptive labels under 2.4.6 and the related meaning of names under 4.1.2.
- **Applicability:** Actionable controls with an existing name.
- **Expectation and evidence:** The name, together with available context, expresses the actual function; evidence includes control purpose, visible content, and task context.
- **Outcome boundaries:** Nonempty does not mean satisfactory. Do not decide solely from an icon or a guessed business purpose. Without evidence of the purpose, the outcome is undetermined.
- **Examples:** A button that saves and is named "Save" can satisfy the check; the same function named "Delete" does not. "Button 1" cannot pass merely because it is nonempty.

#### CHK-003: Controls Meet Their Declared Type's Operation Contract

- **Axe SDK:** Partial: pattern presence and some state contracts
- **Reference branch:** Integrated; missing patterns verified synthetically; Loop has configured state assertions
- **Basis:** WIN-02, with links to the role, state, and value aspects of 4.1.2.
- **Applicability:** Controls declaring a known UIA control type whose contract requires a particular control pattern.
- **Expectation and evidence:** Required patterns and properties are present, and states correspond to the actual control; evidence includes the official contract for that type and the control's actual semantics.
- **Outcome boundaries:** A declaration establishes only a structural subcondition; complete interaction behavior requires another check. When actual semantics cannot be confirmed, do not guess which role the control should use.
- **Examples:** A checkbox required to expose its toggle state correctly provides the corresponding capability; omitting a capability required by its type fails. An ordinary button need not additionally provide a text-editing pattern.

#### CHK-004: Complete a Specified Function Using the Keyboard

- **Axe SDK:** Focus-property hints only
- **Reference branch:** Scenario/Journey configure Tab/Enter and ExpectedResult; setup includes non-keyboard operations
- **Basis:** One specified function instance under 2.1.1.
- **Applicability:** Functions outside the exception for inherently path-dependent input; first declare the intended outcome and permitted keyboard operations.
- **Expectation and evidence:** Reach and complete the function using only the keyboard, without special timing; evidence includes actual focus, input, and completion conditions.
- **Outcome boundaries:** IsKeyboardFocusable being true, the presence of shortcut instructions, or a successful programmatic invocation is insufficient. Failure to discover a path does not directly prove that no path exists.
- **Examples:** Reach the Save button by keyboard and complete the defined save task; if the task can only be completed by mouse click, the check fails. A single traversal that does not reach the function is insufficient evidence.

#### CHK-005: Focus Has a Usable Keyboard Exit

- **Axe SDK:** Not found
- **Reference branch:** audit records repetitions; Loop can configure exit keys and focus checks
- **Basis:** 2.1.2.
- **Applicability:** Components or modal regions that keyboard focus can enter; establish the normal close/exit conventions.
- **Expectation and evidence:** A usable keyboard exit exists; nonstandard methods are explained to users. Evidence includes the entry state, actual keystrokes, and exit result.
- **Outcome boundaries:** A finite Tab cycle does not establish a trap. Do not require Tab in a modal dialog to move into the background window.
- **Examples:** Tab cycling within a dialog that can be closed by keyboard is not sufficient to report a trap. Failure requires confirmation that no usable exit exists; without an established exit specification, the outcome remains undetermined.

#### CHK-006: Applicable Text Meets Minimum Contrast

- **Axe SDK:** Not found
- **Reference branch:** Custom partial: numeric WinForms results; this WinUI 3 comparison inconclusive
- **Basis:** 1.4.3.
- **Applicability:** Visible text or images of text conveying information; first account for applicable exceptions such as inactive content, decoration, and logos.
- **Expectation and evidence:** Ordinary text has at least 4.5:1 contrast; large-scale text of at least 18 pt regular or 14 pt bold has at least 3:1. Evidence requires reliable actual foreground/background colors, font size, weight, display state, and applicability.
- **Outcome boundaries:** Use the unrounded ratio. Do not assume black and white for complex backgrounds, transparency compositing, or unknown color sources. Agreement between UIA provider declarations and actual rendering must be established.
- **Examples:** Ordinary text at 4.6:1 satisfies the numeric subcondition; 4.49:1 does not. An unknown background makes the outcome undetermined, not passed.

#### CHK-007: A Focused Control Is Not Entirely Obscured

- **Axe SDK:** Not found
- **Reference branch:** Not implemented
- **Basis:** The minimum requirement in 2.4.11.
- **Applicability:** Components receiving keyboard focus, applying the original notes about user-moved content and related cases.
- **Expectation and evidence:** The control is not entirely hidden by author-created content; evidence includes actual focus, the source of the obstruction, and visibility at that time.
- **Outcome boundaries:** Another desktop app covering the window does not automatically violate this criterion. Partial obscuring is insufficient to fail this minimum requirement. Verify focus-indicator visibility separately under 2.4.7.
- **Examples:** A fixed bottom bar completely covering the focused control may fail; covering only part of it is insufficient to report a failure under this check alone. An unknown source of obstruction leaves the outcome undetermined.

#### CHK-008: The Accessible Name Contains the Visible Label

- **Axe SDK:** Not found
- **Reference branch:** Not implemented
- **Basis:** 2.5.3.
- **Applicability:** UI components with visible text or images of text as labels.
- **Expectation and evidence:** The accessible name contains the visible label text. The visible label must have an independent evidence source, and comparison must account for textual variations permitted by the standard.
- **Outcome boundaries:** Do not treat Name itself as the visible label and compare it with itself. An icon without visible text does not fail this check merely for lacking text. Without independent label evidence, the outcome is undetermined.
- **Examples:** Visible "Save" with the accessible name "Save document" can satisfy the check; visible "Save" with the name "Submit" does not. Failure to identify a label does not establish that no label exists.

## 6. What Happens After the Catalog Is Confirmed

The first-release engine integration scope is confirmed in [design Section 3.1](accessibility-diagnostics-design.md) (Chinese). The eight examples refine decision criteria and acceptance cases; they neither cap the first-release rule count nor all become first-release commitments merely by appearing here.

Existing capabilities in the tables do not mean checks are confirmed or a new tool has shipped. After confirming the catalog, select the initial checks and address gaps in decision criteria and evidence without calculating automated coverage percentages:

```text
Standards basis
  -> Native-software applicability conditions
    -> Check with decision criteria and contrastive examples
      -> Required evidence
        -> Whether existing tools/APIs can obtain it and evaluate it reliably
          -> Implementation and regression acceptance
```

The capability mapping will distinguish checks that can establish a technical subcondition, those that can only supply observations or candidates, those that require known interactions or a business contract, and those that cannot yet be reliably evaluated. Classify them using actual verification; do not remove hard-to-automate requirements to satisfy a promise of a "fully automated report."

For example, a tool can automatically report CHK-001 name-presence results while explicitly stating that CHK-002 purpose accuracy has not been verified. This is still a useful automated report. It neither needs to fabricate a pass for the latter nor pause every run for a person to complete the assessment.

## 7. Confirmation and Maintenance

Section 3 provides coverage of the standards entries; Section 4 is an initial platform supplement with official sources; Section 5 contains only examples of check refinement. None establishes that tool implementation is complete.

Next, check for missing scope, misapplied native-software interpretations, platform recommendations presented as mandatory standards, and insufficiently explicit applicability conditions or contrastive examples. Select representative acceptance cases within the confirmed first-release engine integration scope; assess additional checks separately without prematurely fixing the process architecture or report fields.

Adding, removing, or changing a requirement must identify its standards basis. Missing tool data changes the implementation mapping, not the requirement. Future standards upgrades must explicitly revise the baseline rather than silently mixing entries from different versions.

## 8. Evidence for the Capability Columns

Sources are the fixed-version [SDK rule inventory][cap-sdk], [output filtering][cap-filter], [severity conversion][cap-convert], and the reference commit's [Axe adapter][cap-scanner], [feature catalog][cap-models], and [audit decision logic][cap-rules]. SDK `v2.4.2` corresponds to commit `1c8709bd152629bd3ef47a8ed65d508d09de53cf`; source links below pin the full prototype commit.

| Experiment | Actual result |
| --- | --- |
| Actual SDK inventory, this update | `Rules.All` returned 155 rules, not 155 complete standards checks |
| Synthetic buttons, this update | Null, empty, and whitespace names triggered their respective rules; changing Save to Delete still passed the tested name rules; missing button patterns triggered an error |
| Output filtering, this update | A nonfocusable button triggered Warning but did not enter `WindowScanOutput.Errors`; the prototype does not export it either |
| Earlier real WinForms scan | Four deduplicated findings covering missing names, duplicate sibling names, and a name containing its control type; [custom text contrast][cap-contrast] produced five numeric observations |
| Earlier real WinUI 3 scan | Two deduplicated missing-name findings; all ten custom contrast results were inconclusive |

The synthetic experiment used `Rules.RunRuleByID`, SDK status conversion, and the same version's internal assembler to verify output, not a desktop end-to-end scan. Earlier real-scan artifacts were reexamined without relaunching the apps. The [privacy inheritance policy][cap-privacy] affected ordinary child-control evidence in WinUI 3; this does not establish that all WinUI 3 providers lack colors.

[Scenario][cap-scenario] ExpectedName/ExpectedResult comparisons, [Loop keys][cap-actions], and [state assertions][cap-expectations] were source-checked, not retested end to end. Setup or navigation may use non-keyboard operations, so these do not establish keyboard access to a complete workflow.

## References

[wcag]: https://www.w3.org/TR/2024/REC-WCAG22-20241212/
[ict]: https://www.w3.org/TR/2025/NOTE-wcag2ict-22-20251211/
[ict-bypass]: https://www.w3.org/TR/2025/NOTE-wcag2ict-22-20251211/#applying-sc-2-4-1-bypass-blocks-to-non-web-documents-and-software
[ict-ways]: https://www.w3.org/TR/2025/NOTE-wcag2ict-22-20251211/#applying-sc-2-4-5-multiple-ways-to-non-web-documents-and-software
[ict-navigation]: https://www.w3.org/TR/2025/NOTE-wcag2ict-22-20251211/#applying-sc-3-2-3-consistent-navigation-to-non-web-documents-and-software
[ict-identification]: https://www.w3.org/TR/2025/NOTE-wcag2ict-22-20251211/#applying-sc-3-2-4-consistent-identification-to-non-web-documents-and-software
[ict-help]: https://www.w3.org/TR/2025/NOTE-wcag2ict-22-20251211/#applying-sc-3-2-6-consistent-help-to-non-web-documents-and-software
[ict-purpose]: https://www.w3.org/TR/2025/NOTE-wcag2ict-22-20251211/#applying-sc-1-3-5-identify-input-purpose-to-non-web-documents-and-software
[ict-spacing]: https://www.w3.org/TR/2025/NOTE-wcag2ict-22-20251211/#applying-sc-1-4-12-text-spacing-to-non-web-documents-and-software
[ict-language]: https://www.w3.org/TR/2025/NOTE-wcag2ict-22-20251211/#applying-sc-3-1-2-language-of-parts-to-non-web-documents-and-software
[ict-reflow]: https://www.w3.org/TR/2025/NOTE-wcag2ict-22-20251211/#applying-sc-1-4-10-reflow-to-non-web-documents-and-software
[ict-target]: https://www.w3.org/TR/2025/NOTE-wcag2ict-22-20251211/#applying-sc-2-5-8-target-size-minimum-to-non-web-documents-and-software
[ict-status]: https://www.w3.org/TR/2025/NOTE-wcag2ict-22-20251211/#applying-sc-4-1-3-status-messages-to-non-web-documents-and-software
[act]: https://www.w3.org/TR/act-rules-format-1.1/
[win-types]: https://learn.microsoft.com/en-us/windows/win32/winauto/uiauto-supportinguiautocontroltypes
[win-edit]: https://learn.microsoft.com/en-us/windows/win32/winauto/uiauto-supporteditcontroltype
[win-keyboard]: https://learn.microsoft.com/en-us/windows/apps/design/accessibility/keyboard-accessibility
[win-contrast]: https://learn.microsoft.com/en-us/windows/apps/design/accessibility/high-contrast-themes
[win-checklist]: https://learn.microsoft.com/en-us/windows/apps/design/accessibility/accessibility-checklist
[win-testing]: https://learn.microsoft.com/en-us/windows/apps/design/accessibility/accessibility-testing
[win-basics]: https://learn.microsoft.com/en-us/windows/apps/design/accessibility/basic-accessibility-information
[win-text]: https://learn.microsoft.com/en-us/windows/apps/design/accessibility/accessible-text-requirements
[cap-sdk]: https://github.com/microsoft/axe-windows/blob/v2.4.2/src/Rules/Rules.cs
[cap-filter]: https://github.com/microsoft/axe-windows/blob/v2.4.2/src/Automation/ScanResultsAssembler.cs
[cap-convert]: https://github.com/microsoft/axe-windows/blob/v2.4.2/src/RuleSelection/RuleRunner.cs
[cap-scanner]: https://github.com/microsoft/winappCli/blob/fdef8371cb7d6c9c0f5647686e568a8ebc5897df/samples/accessloop/AccessLoop/AxeWindowsScanner.cs#L25-L40
[cap-models]: https://github.com/microsoft/winappCli/blob/fdef8371cb7d6c9c0f5647686e568a8ebc5897df/samples/accessloop/AccessLoop/AuditModels.cs#L54-L75
[cap-rules]: https://github.com/microsoft/winappCli/blob/fdef8371cb7d6c9c0f5647686e568a8ebc5897df/samples/accessloop/AccessLoop/AuditRules.cs#L81-L194
[cap-contrast]: https://github.com/microsoft/winappCli/blob/fdef8371cb7d6c9c0f5647686e568a8ebc5897df/samples/accessloop/AccessLoop/TextContrast.cs#L25
[cap-privacy]: https://github.com/microsoft/winappCli/blob/fdef8371cb7d6c9c0f5647686e568a8ebc5897df/src/winapp-CLI/WinApp.UIAutomation/Audit/UiAuditSnapshotTraversal.cs#L144-L145
[cap-scenario]: https://github.com/microsoft/winappCli/blob/fdef8371cb7d6c9c0f5647686e568a8ebc5897df/samples/accessloop/AccessLoop/ScenarioRunner.cs#L44-L97
[cap-actions]: https://github.com/microsoft/winappCli/blob/fdef8371cb7d6c9c0f5647686e568a8ebc5897df/samples/accessloop/AccessLoop/NativeLoopRoundRunner.Actions.cs
[cap-expectations]: https://github.com/microsoft/winappCli/blob/fdef8371cb7d6c9c0f5647686e568a8ebc5897df/samples/accessloop/AccessLoop/NativeLoopRoundRunner.Controls.cs
