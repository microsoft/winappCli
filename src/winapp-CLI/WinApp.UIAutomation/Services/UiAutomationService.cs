// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Microsoft.Extensions.Logging;
using Windows.Win32.UI.Accessibility;

namespace Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation;

/// <summary>
/// UIA backend using Windows UI Automation COM APIs via CsWin32.
/// Provides cross-process element tree inspection and pattern-based interaction.
/// </summary>
/// <remarks>
/// Coverage ceiling (issue #630): the deterministic real-UIA suite drives a live in-process WinForms
/// target to cover the ordinary success and error paths across this partial class. The lines that
/// remain uncovered are defensive UI Automation COM provider fault arms (catch/break/continue/log)
/// and native HWND-enumeration branches that cannot be triggered safely without unsafe native
/// provider fault injection on the shared desktop.
/// </remarks>
internal sealed partial class UiAutomationService : IUiAutomation
{
    private const int UiaElementNotAvailable = unchecked((int)0x80040201);

    private readonly ILogger<UiAutomationService> _logger;
    private readonly IUIAutomation _automation;
    private readonly IUiSelectorParser _selectorParser;
    private int _serializedElementResolutionCount;

    internal int SerializedElementResolutionCount => Volatile.Read(ref _serializedElementResolutionCount);

    internal static Func<UiAutomationService, UiTarget, bool, IUIAutomationElement?> s_getRootElement = (service, uiTarget, strict) => service.GetRootElementCore(uiTarget, strict);
    internal static Func<UiAutomationService, nint, bool, IUIAutomationElement?> s_getRootElementForHwnd = (service, hwnd, strict) => service.GetRootElementForHwndCore(hwnd, strict);
    internal static Func<UiAutomationService, UiTarget, List<(nint Hwnd, int Pid, string Title)>> s_getAllAppWindows = (service, uiTarget) => service.GetAllAppWindowsCore(uiTarget);
    internal static Func<UiAutomationService, UiTarget, UiSelector, CancellationToken, UiElement?> s_findElementOnOtherWindows =
        (service, uiTarget, selector, ct) => service.FindElementOnOtherWindowsCore(uiTarget, selector, ct);
    internal static Func<IUIAutomationElement, IUIAutomationCondition, IUIAutomationElementArray?> s_findAllDescendants =
        (root, condition) => root.FindAll(TreeScope.TreeScope_Descendants, condition);
    internal static Func<UiAutomationService, IUIAutomationTreeWalker> s_getControlViewWalker =
        service => service._automation.get_ControlViewWalker();
    internal static Func<UiAutomationService, IUIAutomationElement, IUIAutomationElement, bool> s_compareElements =
        (service, first, second) => service._automation.CompareElements(first, second);
    internal static Func<UiAutomationService, IUIAutomationElement, string, int, CancellationToken, List<IUIAutomationElement>> s_manualTreeSearch =
        (service, root, query, maxResults, ct) => service.ManualTreeSearchCore(root, query, maxResults, ct);
    internal static Func<UiAutomationService, IUIAutomationElement, IUIAutomationElement, IUIAutomationElement?> s_findInvokableAncestor = (service, element, root) => service.FindInvokableAncestorCore(element, root);
    internal static Func<UiAutomationService, IUIAutomationElement?> s_getFocusedElement = service => service._automation.GetFocusedElement();
    internal static Func<UiAutomationService, IUIAutomationTreeWalker> s_getRawViewWalker = service => service._automation.get_RawViewWalker();
    internal static Func<IUIAutomationElement, int> s_getElementProcessId = element => element.get_CurrentProcessId();
    internal static Func<UiAutomationService, IUIAutomationElement?> s_getDesktopRootElement = service => service._automation.GetRootElement();
    internal static Func<UiAutomationService, nint, IUIAutomationElement?> s_elementFromHandle = (service, hwnd) => service._automation.ElementFromHandle(new global::Windows.Win32.Foundation.HWND(hwnd));
    internal static Func<int, nint> s_getMainWindowHandleForProcessId = pid => System.Diagnostics.Process.GetProcessById(pid).MainWindowHandle;
    internal static Func<UiAutomationService, IUIAutomationTreeWalker> s_getExplicitIdentityWalker = service => service._automation.get_ControlViewWalker();
    internal static Func<IUIAutomationElement, UIA_PROPERTY_ID, global::Windows.Win32.Foundation.BSTR> s_getCurrentBstr = GetCurrentBstr;

    internal static void ResetNativeSeams()
    {
        s_getRootElement = (service, uiTarget, strict) => service.GetRootElementCore(uiTarget, strict);
        s_getRootElementForHwnd = (service, hwnd, strict) => service.GetRootElementForHwndCore(hwnd, strict);
        s_getAllAppWindows = (service, uiTarget) => service.GetAllAppWindowsCore(uiTarget);
        s_findElementOnOtherWindows =
            (service, uiTarget, selector, ct) => service.FindElementOnOtherWindowsCore(uiTarget, selector, ct);
        s_findAllDescendants = (root, condition) => root.FindAll(TreeScope.TreeScope_Descendants, condition);
        s_getControlViewWalker = service => service._automation.get_ControlViewWalker();
        s_compareElements = (service, first, second) => service._automation.CompareElements(first, second);
        s_manualTreeSearch =
            (service, root, query, maxResults, ct) => service.ManualTreeSearchCore(root, query, maxResults, ct);
        s_findInvokableAncestor = (service, element, root) => service.FindInvokableAncestorCore(element, root);
        s_getFocusedElement = service => service._automation.GetFocusedElement();
        s_getRawViewWalker = service => service._automation.get_RawViewWalker();
        s_getElementProcessId = element => element.get_CurrentProcessId();
        s_getDesktopRootElement = service => service._automation.GetRootElement();
        s_elementFromHandle = (service, hwnd) => service._automation.ElementFromHandle(new global::Windows.Win32.Foundation.HWND(hwnd));
        s_getMainWindowHandleForProcessId = pid => System.Diagnostics.Process.GetProcessById(pid).MainWindowHandle;
        s_getExplicitIdentityWalker = service => service._automation.get_ControlViewWalker();
        s_getCurrentBstr = GetCurrentBstr;
        s_captureFromWindow = PrintWindowCaptureHelper.CapturePixels;
        s_captureFromScreenScaled = CaptureFromScreenScaled;
        s_foregroundWindowForBlankRetry = ForegroundWindowForBlankRetry;
        s_sleepForBlankRetry = Thread.Sleep;
    }

    public UiAutomationService(ILogger<UiAutomationService> logger, IUiSelectorParser selectorParser)
    {
        _logger = logger;
        _selectorParser = selectorParser;
        _automation = CUIAutomation8.CreateInstance<IUIAutomation>();
    }

    public List<(nint Hwnd, int Pid, string Title)> FindWindowsByTitle(string titleQuery)
    {
        return EnumerateWindows((pid, title) =>
            string.IsNullOrEmpty(titleQuery) || (title.Length > 0 && title.Contains(titleQuery, StringComparison.OrdinalIgnoreCase)));
    }

    public List<(nint Hwnd, int Pid, string Title)> FindWindowsByPid(int targetPid)
    {
        return EnumerateWindows((pid, title) => pid == targetPid);
    }

    /// <remarks>
    /// Coverage ceiling (issue #630): tests cover zero-HWND and successful live HWND bounds. Remaining
    /// lines are Win32 GetWindowRect failure/catch arms that require native handle invalidation races.
    /// </remarks>
    public bool TryGetWindowRect(long hwnd, out PointerRect rect)
    {
        rect = default;
        if (hwnd == 0)
        {
            return false;
        }

        try
        {
            var target = new global::Windows.Win32.Foundation.HWND((nint)hwnd);
            // Touch/pen bounds checks may pass a child/control HWND from UIA; use its top-level
            // root so the safety gate matches the foreground guard and the documented contract.
            var root = global::Windows.Win32.PInvoke.GetAncestor(
                target, global::Windows.Win32.UI.WindowsAndMessaging.GET_ANCESTOR_FLAGS.GA_ROOT);
            var rectHwnd = root.IsNull ? target : root;

            global::Windows.Win32.Foundation.RECT r;
            bool ok;
            unsafe
            {
                ok = global::Windows.Win32.PInvoke.GetWindowRect(rectHwnd, &r);
            }

            if (!ok)
            {
                return false;
            }

            rect = new PointerRect(r.left, r.top, r.right, r.bottom);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static List<(nint Hwnd, int Pid, string Title)> EnumerateWindows(Func<int, string, bool> filter)
    {
        var results = new List<(nint, int, string)>();
        var hwnd = global::Windows.Win32.Foundation.HWND.Null;
        while (true)
        {
            hwnd = global::Windows.Win32.PInvoke.FindWindowEx(
                global::Windows.Win32.Foundation.HWND.Null, hwnd, null, (string?)null);
            if (hwnd.IsNull)
            {
                break;
            }

            if (!global::Windows.Win32.PInvoke.IsWindowVisible(hwnd))
            {
                continue;
            }

            unsafe
            {
                uint pid = 0;
                global::Windows.Win32.PInvoke.GetWindowThreadProcessId(hwnd, &pid);

                // Allocate buffer outside the hot path (CA2014: no stackalloc in loop)
                var titleChars = new char[512];
                fixed (char* buffer = titleChars)
                {
                    var len = global::Windows.Win32.PInvoke.GetWindowText(hwnd, buffer, 512);
                    var title = len > 0 ? new string(buffer, 0, len) : "";

                    if (filter((int)pid, title))
                    {
                        results.Add(((nint)hwnd.Value, (int)pid, title));
                    }
                }
            }
        }
        return results;
    }

    /// <summary>The root of WinUI DevTools' in-app toolbar and markers, which inspect and search leave out unless a search names one of its AutomationIds exactly.</summary>
    internal const string DevToolsChromeAutomationId = "DevToolsOverlay";

    private static bool IsDevToolsChrome(IUIAutomationElement element) =>
        string.Equals(SafeGetBstr(() => element.get_CurrentAutomationId()), DevToolsChromeAutomationId, StringComparison.Ordinal);

    // Every element under the DevTools pane in this window, found downward from the pane: its children are reported by
    // the pane, so walking up from one would not reach it.
    private HashSet<string> DevToolsChromeIdentities(IUIAutomationElement windowRoot)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            var pane = windowRoot.FindFirst(TreeScope.TreeScope_Descendants, _automation.CreatePropertyCondition(
                UIA_PROPERTY_ID.UIA_AutomationIdPropertyId, ComVariant.Create(DevToolsChromeAutomationId)));
            var all = pane?.FindAll(TreeScope.TreeScope_Subtree, _automation.CreateTrueCondition());
            for (var i = 0; all is not null && i < all.get_Length(); i++)
            {
                if (TryGetElementIdentity(all.GetElement(i)) is { } id) { ids.Add(id); }
            }
        }
        catch (COMException)
        {
            // No pane, or it went away: nothing to leave out.
        }
        return ids;
    }

    // An element whose AutomationId is exactly the query is the one the caller named, so it is kept even in the chrome.
    private List<IUIAutomationElement> WithoutDevToolsChrome(IUIAutomationElement windowRoot, List<IUIAutomationElement> found, string? query)
    {
        if (found.Count == 0) { return found; }
        var chrome = DevToolsChromeIdentities(windowRoot);
        return chrome.Count == 0 ? found : found.Where(e => HasAutomationId(e, query) || TryGetElementIdentity(e) is not { } id || !chrome.Contains(id)).ToList();
    }

    private static bool HasAutomationId(IUIAutomationElement element, string? automationId) =>
        automationId is not null && string.Equals(SafeGetBstr(() => element.get_CurrentAutomationId()), automationId, StringComparison.Ordinal);

    public Task<UiElement[]> InspectAsync(UiTarget uiTarget, string? elementId, int depth, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        _logger.LogDebug("Inspecting process {Pid} at depth {Depth}", uiTarget.ProcessId, depth);
        var nextElementId = 0;

        var root = GetRootElement(uiTarget);
        if (root is null)
        {
            return Task.FromResult<UiElement[]>([]);
        }

        var resolvedRootHwnd = GetTopLevelWindowHandle(root);
        var mainHwnd = resolvedRootHwnd != 0
            ? resolvedRootHwnd
            : (nint)uiTarget.WindowHandle;

        // If a selector is provided, scope the tree walk to that element
        IUIAutomationElement startElement = root;
        if (!string.IsNullOrEmpty(elementId))
        {
            IUIAutomationElement? target = null;

            // Try as a slug first
            var slugParsed = SlugGenerator.ParseSlug(elementId);
            if (slugParsed is not null)
            {
                var slugResult = FindElementBySlug(elementId, root);
                if (slugResult is not null)
                {
                    target = GetAutomationElement(uiTarget, slugResult, ct: CancellationToken.None);
                }
            }
            else
            {
                // Try as a legacy selector
                var selectorParser = _selectorParser;
                var selector = selectorParser.Parse(elementId);
                var condition = BuildCondition(selector);
                if (condition is not null)
                {
                    target = root.FindFirst(TreeScope.TreeScope_Descendants, condition);
                }
            }

            if (target is not null)
            {
                startElement = target;
                var scopedHwnd = ResolveTopLevelWindowHandle(startElement, uiTarget.ProcessId);
                if (scopedHwnd != 0)
                {
                    mainHwnd = scopedHwnd;
                }
            }
        }

        // A process-target inspect must keep each top-level HWND in its own output group. UIA can
        // expose an owned window as a descendant of the selected root; prune those roots from the
        // main walk and add them through the existing per-window path below.
        var independentWindows = new List<(nint Hwnd, int Pid, string Title, IUIAutomationElement Root, bool IsInSelectedTree)>();
        if (string.IsNullOrEmpty(elementId) && !uiTarget.IsExplicitWindow)
        {
            foreach (var (hwnd, pid, title) in GetAllAppWindows(uiTarget))
            {
                if (hwnd == mainHwnd) { continue; }

                var className = UiTargetResolver.GetWindowClassName(hwnd);
                if (IsInternalWindow(className)) { continue; }

                var windowRoot = GetRootElementForHwnd(hwnd);
                if (windowRoot is not null)
                {
                    var isInSelectedTree = false;
                    try
                    {
                        var hwndCondition = _automation.CreatePropertyCondition(
                            UIA_PROPERTY_ID.UIA_NativeWindowHandlePropertyId,
                            ComVariant.Create((int)hwnd));
                        isInSelectedTree =
                            root.FindFirst(TreeScope.TreeScope_Descendants, hwndCondition) is not null;
                    }
                    catch (COMException)
                    {
                        // If reachability cannot be proven, keep the precise slug selector.
                    }
                    independentWindows.Add((hwnd, pid, title, windowRoot, isInSelectedTree));
                }
            }
        }

        var topLevelWindowHandles = independentWindows.Count > 0
            ? independentWindows.Select(window => window.Hwnd).ToHashSet()
            : null;
        topLevelWindowHandles?.Add(mainHwnd);
        var promotableWindowHandles = new HashSet<nint> { mainHwnd };
        foreach (var window in independentWindows.Where(window => window.IsInSelectedTree))
        {
            promotableWindowHandles.Add(window.Hwnd);
        }
        var elements = new List<UiElement>();
        var inspectedIdentities = new Dictionary<UiElement, string>();
        WalkTree(
            startElement,
            depth,
            0,
            "",
            elements,
            ref nextElementId,
            inspectedIdentities,
            topLevelWindowHandles: topLevelWindowHandles,
            currentWindowHandle: mainHwnd);

        // Set WindowHandle on all elements from main window
        foreach (var el in elements)
        {
            el.WindowHandle = mainHwnd;
        }

        // Also walk popup/owned windows (when inspecting full tree, not scoped to element,
        // and the user did not explicitly target a single HWND — see issue #472).
        if (independentWindows.Count > 0)
        {
            // Add header for main window when there are other independent windows
            var mainInfo = UiTargetResolver.GetWindowInfo(mainHwnd);
            var mainTitle = uiTarget.WindowTitle ?? "";
            elements.Insert(0, new UiElement
            {
                Id = $"--- HWND {mainHwnd}",
                Type = "---",
                Name = $"HWND {mainHwnd}: \"{mainTitle}\" ({mainInfo.Label}, {mainInfo.ClassName})",
                Depth = 0,
                WindowHandle = mainHwnd
            });

            foreach (var (hwnd, pid, title, initialRoot, _) in independentWindows)
            {
                // Re-resolve immediately before walking so a transient window is not held through
                // the potentially long selected-window walk. The initial root preserves the
                // already-pruned subtree if the refresh transiently fails.
                var windowRoot = GetRootElementForHwnd(hwnd) ?? initialRoot;

                var popupElements = new List<UiElement>();
                try
                {
                    WalkTree(
                        windowRoot,
                        depth,
                        0,
                        "",
                        popupElements,
                        ref nextElementId,
                        inspectedIdentities,
                        topLevelWindowHandles: topLevelWindowHandles,
                        currentWindowHandle: hwnd);
                }
                catch (COMException ex)
                {
                    _logger.LogDebug(ex, "Skipping unavailable popup/owned window HWND {Hwnd}", hwnd);
                    continue;
                }

                if (popupElements.Count == 0) { continue; }

                // Add a separator element to visually distinguish windows
                var info = UiTargetResolver.GetWindowInfo(hwnd);
                var ownerSuffix = info.OwnerHwnd != 0 ? $", owner: HWND {info.OwnerHwnd}" : "";
                elements.Add(new UiElement
                {
                    Id = $"--- HWND {hwnd}",
                    Type = "---",
                    Name = $"HWND {hwnd}: \"{title}\" ({info.Label}, {info.ClassName}{ownerSuffix})",
                    Depth = 0,
                    WindowHandle = hwnd
                });

                foreach (var el in popupElements)
                {
                    el.WindowHandle = hwnd;
                }
                elements.AddRange(popupElements);
            }
        }

        DeduplicateInspectedElements(elements, inspectedIdentities);

        // Promote unique AutomationIds to selectors (more stable than slugs)
        PromoteUniqueAutomationIds(root, elements, mainHwnd, promotableWindowHandles);

        var result = elements.ToArray();
        return Task.FromResult(result);
    }

    public Task<UiElement[]> InspectAncestorsAsync(UiTarget uiTarget, string elementId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        _logger.LogDebug("Inspecting ancestors of {ElementId}", elementId);
        var nextElementId = 0;

        var root = GetRootElement(uiTarget);
        if (root is null)
        {
            return Task.FromResult<UiElement[]>([]);
        }

        // Try as slug first, then legacy selector
        IUIAutomationElement? target = null;

        var slugParsed = SlugGenerator.ParseSlug(elementId);
        if (slugParsed is not null)
        {
            var slugResult = FindElementBySlug(elementId, root);
            if (slugResult is not null)
            {
                target = GetAutomationElement(uiTarget, slugResult, ct: CancellationToken.None);
            }
        }
        else
        {
            var selector = _selectorParser.Parse(elementId);
            var condition = BuildCondition(selector);
            if (condition is not null)
            {
                target = root.FindFirst(TreeScope.TreeScope_Descendants, condition);
            }
        }

        if (target is null)
        {
            throw new InvalidOperationException($"No element found matching '{elementId}'.");
        }

        // Walk up via TreeWalker
        var ancestors = new List<UiElement>();
        var walker = _automation.get_ControlViewWalker();
        var current = target;

        // Add the target element itself first
        var windowHandle = ResolveTopLevelWindowHandle(current, uiTarget.ProcessId);
        ancestors.Add(ToUiElement(current, "", ref nextElementId));

        while (true)
        {
            IUIAutomationElement? parent;
            try
            {
                parent = walker.GetParentElement(current);
            }
            catch
            {
                break;
            }

            if (parent is null)
            {
                break;
            }

            // Stop at desktop root (PID 0 or no process)
            try
            {
                var rect = parent.get_CurrentBoundingRectangle();
                // Check if this is the desktop root (has no meaningful parent)
                var parentParent = walker.GetParentElement(parent);
                if (parentParent is null)
                {
                    break;
                }
            }
            catch
            {
                break;
            }

            ancestors.Add(ToUiElement(parent, "", ref nextElementId));
            current = parent;
        }

        // Reverse so root is first, target is last
        ancestors.Reverse();
        windowHandle = windowHandle != 0 ? windowHandle : GetTopLevelWindowHandle(root);
        windowHandle = windowHandle != 0 ? windowHandle : (nint)uiTarget.WindowHandle;
        foreach (var ancestor in ancestors)
        {
            ancestor.WindowHandle = windowHandle;
        }

        // Promote unique AutomationIds to selectors (more stable than slugs)
        PromoteUniqueAutomationIds(root, ancestors);

        var result = ancestors.ToArray();
        return Task.FromResult(result);
    }

    public Task<UiElement[]> SearchAsync(UiTarget uiTarget, UiSelector selector, int maxResults, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (selector.HasConstraints)
        {
            return Task.FromResult(SearchConstrained(uiTarget, selector, maxResults, ct: ct, excludeDevToolsChrome: true));
        }

        _logger.LogDebug("Searching in process {Pid}", uiTarget.ProcessId);
        var nextElementId = 0;

        var root = GetRootElement(uiTarget);
        if (root is null)
        {
            return Task.FromResult<UiElement[]>([]);
        }

        var mainResults = new List<UiElement>();

        // A slug names exactly one element, and every branch below matches on Query only - so
        // without this a valid slug silently returns nothing. Resolve it the same way
        // FindSingleElementAsync does and return zero or one result.
        if (selector.IsSlug)
        {
            var slugMatch = FindElementBySlug(selector.Slug!, root);
            if (slugMatch is null)
            {
                return Task.FromResult<UiElement[]>([]);
            }

            slugMatch.WindowHandle = uiTarget.WindowHandle;
            return Task.FromResult<UiElement[]>(maxResults > 0 ? [slugMatch] : []);
        }

        if (selector.Query is not null)
        {
            var exactMatches = FindExactAutomationIdMatches(root, selector.Query, maxResults, ct);
            var found = WithoutDevToolsChrome(root, exactMatches.Count > 0
                ? exactMatches
                : FindPreferredQueryMatches(root, selector, maxResults, ct), selector.Query);
            foreach (var el in found)
            {
                var uiEl = ToUiElement(el, "", ref nextElementId);
                uiEl.WindowHandle = uiTarget.WindowHandle;

                if (!IsInvokable(el))
                {
                    var ancestor = FindInvokableAncestor(el, root);
                    if (ancestor is not null)
                    {
                        uiEl.InvokableAncestor = ToUiElement(ancestor, "", ref nextElementId);
                    }
                }
                mainResults.Add(uiEl);
            }
        }

        // If no results on main window, search popup/owned windows — unless the user
        // explicitly scoped the session to a single HWND via --window (issue #472).
        if (mainResults.Count == 0 && !uiTarget.IsExplicitWindow)
        {
            var allWindows = GetAllAppWindows(uiTarget);
            var mainHwnd = (nint)uiTarget.WindowHandle;
            foreach (var (hwnd, pid, title) in allWindows)
            {
                ct.ThrowIfCancellationRequested();
                if (hwnd == mainHwnd) { continue; }
                try
                {
                    var windowRoot = GetRootElementForHwnd(hwnd);
                    if (windowRoot is null) { continue; }

                    if (selector.Query is not null)
                    {
                        var remaining = maxResults - mainResults.Count;
                        var exactMatches = FindExactAutomationIdMatches(windowRoot, selector.Query, remaining, ct);
                        var windowFound = WithoutDevToolsChrome(windowRoot, exactMatches.Count > 0
                            ? exactMatches
                            : FindPreferredQueryMatches(windowRoot, selector, remaining, ct), selector.Query);
                        foreach (var el in windowFound)
                        {
                            var uiEl = ToUiElement(el, "", ref nextElementId);
                            uiEl.WindowHandle = hwnd;
                            mainResults.Add(uiEl);
                        }
                    }
                }
                catch (System.Runtime.InteropServices.COMException ex)
                {
                    _logger.LogDebug("COM error searching HWND {Hwnd}: {Message}", hwnd, ex.Message);
                }
                if (mainResults.Count >= maxResults) { break; }
            }
        }

        var results = mainResults.ToArray();

        // Promote unique AutomationIds to selectors (more stable than slugs)
        PromoteUniqueAutomationIds(root, results, uiTarget.WindowHandle);

        return Task.FromResult(results);
    }

    public Task<UiElement?> FindSingleElementAsync(UiTarget uiTarget, UiSelector selector, bool requireUnique, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (requireUnique && (selector.HasConstraints || selector.IsSlug))
        {
            var constrainedMatches = SearchConstrained(uiTarget, selector, 2, requireUnique: true, preferExactName: true, ct: ct);
            return Task.FromResult(constrainedMatches.FirstOrDefault());
        }
        if (!requireUnique)
        {
            return FindSingleElementAsync(uiTarget, selector, ct);
        }

        ct.ThrowIfCancellationRequested();
        if (selector.Query is null) { return Task.FromResult<UiElement?>(null); }

        // An explicit HWND must not fall back to a different root after a provider failure.
        var root = uiTarget.WindowHandle != 0
            ? s_elementFromHandle(this, (nint)uiTarget.WindowHandle)
            : GetRootElement(uiTarget);
        if (root is null) { return Task.FromResult<UiElement?>(null); }

        var matches = CollectExplicitMatches(root, uiTarget, selector.Query, allowSubstring: true, ct);
        if (matches.Count == 0) { return Task.FromResult<UiElement?>(null); }
        if (matches.Count > 1)
        {
            throw new UiAmbiguousSelectorException(FormatAmbiguousMatches(
                matches.Select(m => m.Element).ToList(), "Use a slug from 'inspect' to target a specific element."));
        }

        var id = 0;
        var result = ToUiElement(matches[0].Element, "", ref id);
        SetResolvedWindowHandle(result, matches[0].Element, uiTarget.ProcessId, matches[0].Hwnd);
        return Task.FromResult<UiElement?>(result);
    }

    public bool IsSameElement(UiElement selected, UiElement current, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (selected.Context is not { } original || current.Context is not { } fresh)
        {
            throw new InvalidOperationException("Explicit query identity comparison requires retained UIA elements.");
        }

        // These reads fail if either provider went stale while the command waited its turn.
        _ = s_getElementProcessId(original.AutomationElement);
        _ = s_getElementProcessId(fresh.AutomationElement);
        ct.ThrowIfCancellationRequested();
        return s_compareElements(this, original.AutomationElement, fresh.AutomationElement);
    }

    private List<(IUIAutomationElement Element, long Hwnd)> CollectExplicitMatches(
        IUIAutomationElement root, UiTarget? uiTarget, string query, bool allowSubstring, CancellationToken ct)
    {
        var exactMatches = new List<(IUIAutomationElement Element, long Hwnd)>();
        var exactNameMatches = new List<(IUIAutomationElement Element, long Hwnd)>();
        var substringMatches = new List<(IUIAutomationElement Element, long Hwnd)>();
        CollectQueryMatches(root, uiTarget?.WindowHandle ?? 0);
        if (uiTarget is { IsExplicitWindow: false })
        {
            foreach (var (hwnd, _, _) in GetAllAppWindows(uiTarget))
            {
                ct.ThrowIfCancellationRequested();
                if (hwnd == uiTarget.WindowHandle) { continue; }
                var windowRoot = s_elementFromHandle(this, hwnd)
                    ?? throw new InvalidOperationException(
                        $"Cannot verify selector uniqueness because HWND {hwnd} could not be read. Re-run 'inspect' or 'search'.");
                CollectQueryMatches(windowRoot, hwnd);
            }
        }
        ct.ThrowIfCancellationRequested();
        return exactMatches.Count > 0 ? exactMatches
            : exactNameMatches.Count == 1 ? exactNameMatches : [.. exactNameMatches, .. substringMatches];

        void CollectQueryMatches(IUIAutomationElement windowRoot, long hwnd)
        {
            foreach (var candidate in EnumerateExplicitControlView(windowRoot, ct))
            {
                // Failed identity reads must not turn a partial traversal into a unique match.
                var automationId = GetBstr(() => candidate.get_CurrentAutomationId());
                var name = allowSubstring ? GetBstr(() => candidate.get_CurrentName()) : string.Empty;
                var destination = automationId == query ? exactMatches
                    : allowSubstring && IsExactNameMatch(name, query) ? exactNameMatches
                    : allowSubstring && (automationId.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                      name.Contains(query, StringComparison.OrdinalIgnoreCase)) ? substringMatches : null;
                if (destination is null) { continue; }

                // An owned provider can appear in both the main ControlView and its own HWND.
                if (destination.Any(match => match.Hwnd != hwnd && s_compareElements(this, match.Element, candidate)))
                {
                    continue;
                }
                destination.Add((candidate, hwnd));
            }
        }
    }

    public Task<UiElement?> FindSingleElementAsync(UiTarget uiTarget, UiSelector selector, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (selector.HasConstraints)
        {
            var constrainedMatches = SearchConstrained(uiTarget, selector, 2, preferExactName: true, ct: ct);
            if (constrainedMatches.Length > 1)
            {
                throw new UiAmbiguousSelectorException(FormatAmbiguousMatches(
                    ListAmbiguousMatches(uiTarget, selector, constrainedMatches, ct),
                    "Use a unique slug from 'inspect' or narrow --root, --type, or --class-name."));
            }
            var constrained = constrainedMatches.FirstOrDefault();
            if (constrained?.Context is { } context)
            {
                SetResolvedWindowHandle(constrained, context.AutomationElement, uiTarget.ProcessId, constrained.WindowHandle ?? 0);
            }
            return Task.FromResult(constrained);
        }

        _logger.LogDebug("Finding single element in process {Pid}", uiTarget.ProcessId);

        var root = GetRootElement(uiTarget);
        if (root is null)
        {
            return Task.FromResult<UiElement?>(null);
        }

        // Slug resolution: walk tree, regenerate slugs, match and validate hash
        if (selector.IsSlug)
        {
            var (slugResult, slugElement) = FindElementBySlugWithCom(selector.Slug!, root, ct: ct);
            if (slugResult is not null && slugElement is not null)
            {
                SetResolvedWindowHandle(slugResult, slugElement, uiTarget.ProcessId, uiTarget.WindowHandle);
                return Task.FromResult<UiElement?>(slugResult);
            }
            // Not found on main window — search other windows (unless --window scoped us to one)
            if (!uiTarget.IsExplicitWindow)
            {
                var otherResult = FindElementOnOtherWindows(uiTarget, selector, ct);
                if (otherResult is not null)
                {
                    return Task.FromResult<UiElement?>(otherResult);
                }
            }
            return Task.FromResult<UiElement?>(null);
        }

        // Try exact AutomationId match first (fast, unambiguous — used when inspect promoted a unique AutomationId)
        if (selector.Query is not null)
        {
            var exactAidCondition = _automation.CreatePropertyCondition(
                UIA_PROPERTY_ID.UIA_AutomationIdPropertyId,
                ComVariant.Create(selector.Query));
            var exactMatch = root.FindFirst(TreeScope.TreeScope_Descendants, exactAidCondition);
            if (exactMatch is not null)
            {
                var nextId = 0;
                var exactResult = ToUiElement(exactMatch, "", ref nextId);
                SetResolvedWindowHandle(exactResult, exactMatch, uiTarget.ProcessId, uiTarget.WindowHandle);
                return Task.FromResult<UiElement?>(exactResult);
            }
        }

        var condition = BuildCondition(selector);
        if (condition is null)
        {
            return Task.FromResult<UiElement?>(null);
        }

        var matches = FindAllDescendantMatches(
            root,
            condition,
            int.MaxValue,
            () => ManualTreeSearch(root, selector.Query!, int.MaxValue, ct), ct: ct);
        if (matches.Count == 0)
        {
            // Element not found on main window — search popup/owned windows
            // (unless --window scoped us to a single HWND).
            if (!uiTarget.IsExplicitWindow)
            {
                var otherResult = FindElementOnOtherWindows(uiTarget, selector, ct);
                if (otherResult is not null)
                {
                    return Task.FromResult<UiElement?>(otherResult);
                }
            }
            return Task.FromResult<UiElement?>(null);
        }

        var recoveredExactMatch = FindExactAutomationIdMatch(matches, selector.Query!);
        if (recoveredExactMatch is not null)
        {
            var nextId = 0;
            var exactResult = ToUiElement(recoveredExactMatch, "", ref nextId);
            SetResolvedWindowHandle(exactResult, recoveredExactMatch, uiTarget.ProcessId, uiTarget.WindowHandle);
            return Task.FromResult<UiElement?>(exactResult);
        }

        matches = PreferExactNameMatches(matches, selector.Query!);
        if (matches.Count > 1)
        {
            // When multiple elements match, prefer the invokable one (e.g., Button over Group/Text
            // in SettingsExpander where all children share the same Name)
            IUIAutomationElement? invokableMatch = null;
            int invokableCount = 0;
            foreach (var m in matches)
            {
                if (IsInvokable(m))
                {
                    invokableMatch = m;
                    invokableCount++;
                }
            }

            if (invokableCount == 1 && invokableMatch is not null)
            {
                _logger.LogDebug("Disambiguated {Count} matches by picking the only invokable element", matches.Count);
                var nextId = 0;
                var invokableResult = ToUiElement(invokableMatch, "", ref nextId);
                SetResolvedWindowHandle(invokableResult, invokableMatch, uiTarget.ProcessId, uiTarget.WindowHandle);
                return Task.FromResult<UiElement?>(invokableResult);
            }

            var matchCount = matches.Count;
            var listing = new System.Text.StringBuilder();
            listing.AppendLine($"Selector matched {matchCount} elements:");
            for (int i = 0; i < Math.Min(matchCount, 5); i++)
            {
                var m = matches[i];
                var mName = SafeGetBstr(() => m.get_CurrentName());
                var mType = GetControlTypeName(m.get_CurrentControlType());
                var mAutoId = SafeGetBstr(() => m.get_CurrentAutomationId());
                var mRect = m.get_CurrentBoundingRectangle();
                var nameStr = mName is not null ? $" \"{mName}\"" : "";
                var boundsStr = $" ({mRect.left},{mRect.top} {mRect.right - mRect.left}x{mRect.bottom - mRect.top})";
                // Generate slug for suggestion
                string slugSuggestion;
                try
                {
                    unsafe
                    {
                        var runtimeId = m.GetRuntimeId();
                        slugSuggestion = SlugGenerator.GenerateSlugFromSafeArray(mType, mAutoId, mName, runtimeId);
                    }
                }
                catch { slugSuggestion = $"{SlugGenerator.GetPrefix(mType)}[{i}]"; }
                listing.AppendLine($"  [{i}] {mType}{nameStr}{boundsStr}  -> {slugSuggestion}");
            }
            if (matchCount > 5)
            {
                listing.AppendLine($"  ... and {matchCount - 5} more");
            }
            listing.Append("Use a slug from 'inspect' to target a specific element.");
            throw new UiAmbiguousSelectorException(listing.ToString());
        }

        var element = matches[0];
        var nextElementId = 0;
        var result = ToUiElement(element, "", ref nextElementId);
        SetResolvedWindowHandle(result, element, uiTarget.ProcessId, uiTarget.WindowHandle);

        // Surface invokable ancestor for non-invokable elements
        if (!IsInvokable(element))
        {
            var ancestor = FindInvokableAncestor(element, root);
            if (ancestor is not null)
            {
                result.InvokableAncestor = ToUiElement(ancestor, "", ref nextElementId);
            }
        }

        return Task.FromResult<UiElement?>(result);
    }

    public Task<Dictionary<string, object?>> GetPropertiesAsync(UiTarget uiTarget, UiElement element, string? propertyName, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (propertyName is not null && !UiPropertyNames.IsSupported(propertyName))
        {
            throw new ArgumentException($"Unknown property '{propertyName}'. Property names are case-sensitive.", nameof(propertyName));
        }

        // Basic properties from the UiElement model
        var props = new Dictionary<string, object?>
        {
            ["Name"] = element.Name,
            ["AutomationId"] = element.AutomationId,
            ["ControlType"] = element.Type,
            ["ClassName"] = element.ClassName,
            ["IsEnabled"] = element.IsEnabled,
            ["IsOffscreen"] = element.IsOffscreen,
            ["BoundingRectangle"] = $"{element.X},{element.Y},{element.Width},{element.Height}"
        };

        // Include Value from the element model (captured at inspect/search time)
        if (element.Value is not null)
        {
            props["Value"] = element.Value;
        }

        // Query the live COM element for additional properties
        var comElement = GetAutomationElement(uiTarget, element, requireCurrentIdentity: true, ct: ct);
        if (comElement is not null)
        {
            // General UIA properties (convert COM BOOL to C# bool)
            try { props["HasKeyboardFocus"] = (bool)comElement.get_CurrentHasKeyboardFocus(); } catch when (!element.RequiresCurrentIdentity) { }
            try { props["IsKeyboardFocusable"] = (bool)comElement.get_CurrentIsKeyboardFocusable(); } catch when (!element.RequiresCurrentIdentity) { }
            try { var v = SafeGetBstr(() => s_getCurrentBstr(comElement, UIA_PROPERTY_ID.UIA_AcceleratorKeyPropertyId), element.RequiresCurrentIdentity); if (v is not null) { props["AcceleratorKey"] = v; } } catch when (!element.RequiresCurrentIdentity) { }
            try { var v = SafeGetBstr(() => s_getCurrentBstr(comElement, UIA_PROPERTY_ID.UIA_AccessKeyPropertyId), element.RequiresCurrentIdentity); if (v is not null) { props["AccessKey"] = v; } } catch when (!element.RequiresCurrentIdentity) { }
            try { var v = SafeGetBstr(() => s_getCurrentBstr(comElement, UIA_PROPERTY_ID.UIA_HelpTextPropertyId), element.RequiresCurrentIdentity); if (v is not null) { props["HelpText"] = v; } } catch when (!element.RequiresCurrentIdentity) { }
            try { props["IsPassword"] = (bool)comElement.get_CurrentIsPassword(); } catch when (!element.RequiresCurrentIdentity) { }

            // Pattern-specific properties
            var patternAcquired = false;
            try
            {
                var pattern = (IUIAutomationTogglePattern)comElement.GetCurrentPattern(UIA_PATTERN_ID.UIA_TogglePatternId);
                ArgumentNullException.ThrowIfNull(pattern);
                patternAcquired = true;
                props["ToggleState"] = pattern.get_CurrentToggleState() switch
                {
                    global::Windows.Win32.UI.Accessibility.ToggleState.ToggleState_Off => "Off",
                    global::Windows.Win32.UI.Accessibility.ToggleState.ToggleState_On => "On",
                    global::Windows.Win32.UI.Accessibility.ToggleState.ToggleState_Indeterminate => "Indeterminate",
                    _ => pattern.get_CurrentToggleState().ToString()
                };
            }
            catch (Exception ex) when (!IsScopedReadFailure(element, ex, patternAcquired)) { }

            patternAcquired = false;
            try
            {
                var pattern = (IUIAutomationValuePattern)comElement.GetCurrentPattern(UIA_PATTERN_ID.UIA_ValuePatternId);
                ArgumentNullException.ThrowIfNull(pattern);
                patternAcquired = true;
                var v = pattern.get_CurrentValue();
                props["Value"] = v.ToString();
                props["IsReadOnly"] = (bool)pattern.get_CurrentIsReadOnly();
            }
            catch (Exception ex) when (!IsScopedReadFailure(element, ex, patternAcquired)) { }

            patternAcquired = false;
            try
            {
                if (comElement is IUIAutomationSelectionItemPattern selPattern)
                {
                    patternAcquired = true;
                    props["IsSelected"] = (bool)selPattern.get_CurrentIsSelected();
                }
                else
                {
                    var pattern = (IUIAutomationSelectionItemPattern)comElement.GetCurrentPattern(UIA_PATTERN_ID.UIA_SelectionItemPatternId);
                    ArgumentNullException.ThrowIfNull(pattern);
                    patternAcquired = true;
                    props["IsSelected"] = (bool)pattern.get_CurrentIsSelected();
                }
            }
            catch (Exception ex) when (!IsScopedReadFailure(element, ex, patternAcquired)) { }

            patternAcquired = false;
            try
            {
                var pattern = (IUIAutomationExpandCollapsePattern)comElement.GetCurrentPattern(UIA_PATTERN_ID.UIA_ExpandCollapsePatternId);
                ArgumentNullException.ThrowIfNull(pattern);
                patternAcquired = true;
                props["ExpandCollapseState"] = pattern.get_CurrentExpandCollapseState() switch
                {
                    global::Windows.Win32.UI.Accessibility.ExpandCollapseState.ExpandCollapseState_Collapsed => "Collapsed",
                    global::Windows.Win32.UI.Accessibility.ExpandCollapseState.ExpandCollapseState_Expanded => "Expanded",
                    global::Windows.Win32.UI.Accessibility.ExpandCollapseState.ExpandCollapseState_PartiallyExpanded => "PartiallyExpanded",
                    global::Windows.Win32.UI.Accessibility.ExpandCollapseState.ExpandCollapseState_LeafNode => "LeafNode",
                    _ => pattern.get_CurrentExpandCollapseState().ToString()
                };
            }
            catch (Exception ex) when (!IsScopedReadFailure(element, ex, patternAcquired)) { }

            patternAcquired = false;
            try
            {
                var pattern = (IUIAutomationScrollPattern)comElement.GetCurrentPattern(UIA_PATTERN_ID.UIA_ScrollPatternId);
                ArgumentNullException.ThrowIfNull(pattern);
                patternAcquired = true;
                props["ScrollHorizontalPercent"] = pattern.get_CurrentHorizontalScrollPercent();
                props["ScrollVerticalPercent"] = pattern.get_CurrentVerticalScrollPercent();
                props["HorizontallyScrollable"] = pattern.get_CurrentHorizontallyScrollable();
                props["VerticallyScrollable"] = pattern.get_CurrentVerticallyScrollable();
            }
            catch (Exception ex) when (!IsScopedReadFailure(element, ex, patternAcquired)) { }
        }

        if (propertyName is null || TextAttributes.Any(attribute => attribute.Name == propertyName))
        {
            AddTextAttributes(comElement, propertyName, props);
        }

        if (propertyName is not null)
        {
            if (props.TryGetValue(propertyName, out var val))
            {
                return Task.FromResult(new Dictionary<string, object?> { [propertyName] = val });
            }
            return Task.FromResult(new Dictionary<string, object?> { [propertyName] = null });
        }

        return Task.FromResult(props);
    }

    public Task<string> InvokeAsync(UiTarget uiTarget, UiElement element, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        _logger.LogDebug("Invoking element {ElementId}", element.Id);

        var comElement = GetAutomationElement(uiTarget, element, ct: CancellationToken.None);
        if (comElement is null)
        {
            throw new InvalidOperationException($"Element {element.Id} is stale. Re-run 'inspect' or 'search'.");
        }

        // Only a missing pattern moves on to the next one. Once a pattern is called, the call has
        // reached the app, so a failure is reported instead of trying another pattern or an ancestor.
        if (TryGetPattern<IUIAutomationInvokePattern>(comElement, UIA_PATTERN_ID.UIA_InvokePatternId) is { } invoke)
        {
            CallPattern(element, "InvokePattern", invoke.Invoke);
            return Task.FromResult("InvokePattern");
        }

        if (TryGetPattern<IUIAutomationTogglePattern>(comElement, UIA_PATTERN_ID.UIA_TogglePatternId) is { } toggle)
        {
            CallPattern(element, "TogglePattern", toggle.Toggle);
            return Task.FromResult("TogglePattern");
        }

        if (TryGetPattern<IUIAutomationSelectionItemPattern>(comElement, UIA_PATTERN_ID.UIA_SelectionItemPatternId) is { } selectionItem)
        {
            CallPattern(element, "SelectionItemPattern", selectionItem.Select);
            return Task.FromResult("SelectionItemPattern");
        }

        if (TryGetPattern<IUIAutomationExpandCollapsePattern>(comElement, UIA_PATTERN_ID.UIA_ExpandCollapsePatternId) is { } expandCollapse)
        {
            CallPattern(element, "ExpandCollapsePattern", expandCollapse.Expand);
            return Task.FromResult("ExpandCollapsePattern");
        }

        var hint = element.InvokableAncestor is null
            ? "No invokable ancestor was found either — this element is display-only and cannot be activated."
            : $"Try the invokable ancestor: {element.InvokableAncestor.Selector ?? element.InvokableAncestor.Id}";

        throw new InvalidOperationException(
            $"Element {element.Selector ?? element.Id} ({element.Type}) does not support any invoke pattern. {hint}");
    }

    private static T? TryGetPattern<T>(IUIAutomationElement comElement, UIA_PATTERN_ID patternId) where T : class
    {
        try
        {
            return comElement.GetCurrentPattern(patternId) as T;
        }
        catch (COMException ex) when (ex.HResult == UiaElementNotAvailable)
        {
            throw;
        }
        catch (Exception)
        {
            // Interop turns a provider's HRESULT into a typed exception (E_NOTIMPL becomes
            // NotImplementedException), so any other failure means this pattern isn't usable.
            return null;
        }
    }

    private static void CallPattern(UiElement element, string patternName, Action call)
    {
        try
        {
            call();
        }
        catch (COMException ex) when (ex.HResult == UiaElementNotAvailable)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new UiInvokeFailedException(element, patternName, ex);
        }
    }

    public Task<UiInvokeActionResult> InvokeAsync(UiTarget uiTarget, UiElement element, UiInvokeAction action, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _ = ExplicitUiInvoker.Describe(action); // Reject invalid values before resolving/touching UIA.

        var comElement = GetAutomationElement(uiTarget, element, strictIdentity: true, ct: ct);
        if (comElement is null)
        {
            throw new InvalidOperationException($"Element {element.Id} is stale. Re-run 'inspect' or 'search'.");
        }

        return Task.FromResult(ExplicitUiInvoker.Apply(new ComExplicitUiInvokePatterns(comElement, element), element, action, ct));
    }

    public Task SetValueAsync(UiTarget uiTarget, UiElement element, string text, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        _logger.LogDebug("Setting value on element {ElementId}", element.Id);

        var comElement = GetAutomationElement(uiTarget, element, ct: CancellationToken.None);
        if (comElement is null)
        {
            throw new InvalidOperationException($"Element {element.Id} is stale. Re-run 'inspect' or 'search'.");
        }

        // The fallback ordering (ValuePattern → RangeValuePattern → LegacyIAccessible/put_accValue,
        // then a send-keys hint) lives in the pure, unit-tested ValueSetter; ComValueSetStrategy
        // supplies the live UIA COM mechanics.
        ValueSetter.Apply(new ComValueSetStrategy(comElement, _logger), element, text);
        return Task.CompletedTask;
    }

    public Task FocusAsync(UiTarget uiTarget, UiElement element, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        _logger.LogDebug("Focusing element {ElementId}", element.Id);

        var comElement = GetAutomationElement(uiTarget, element, strictIdentity: true, requireCurrentIdentity: true, ct: ct);
        if (comElement is null)
        {
            throw new InvalidOperationException($"Element {element.Id} is stale. Re-run 'inspect' or 'search'.");
        }

        ct.ThrowIfCancellationRequested();
        comElement.SetFocus();

        if (element.KeyboardWindowHandle is not null)
        {
            // SetFocus on web content also moves window focus to the browser, which can leave the page
            // itself without focus, so it drops typed keys. Asking the page to take focus gives it back.
            const int SelFlagTakeFocus = 1;
            try
            {
                (comElement.GetCurrentPattern(UIA_PATTERN_ID.UIA_LegacyIAccessiblePatternId)
                    as IUIAutomationLegacyIAccessiblePattern)?.Select(SelFlagTakeFocus);
            }
            catch (Exception ex)
            {
                // Interop reports provider failures as many exception types. SetFocus already worked.
                _logger.LogDebug("Element {ElementId} refused the page focus request: {Error}", element.Id, ex.Message);
            }
        }

        return Task.CompletedTask;
    }

    public Task<string?> GetTextAsync(UiTarget uiTarget, UiElement element, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        _logger.LogDebug("Getting text from element {ElementId}", element.Id);

        var comElement = GetAutomationElement(uiTarget, element, requireCurrentIdentity: true, ct: ct);
        if (comElement is null)
        {
            throw new InvalidOperationException($"Element {element.Id} is stale. Re-run 'inspect' or 'search'.");
        }

        // 1. Try TextPattern (RichEditBox, Document controls — full text with formatting support)
        var patternAcquired = false;
        try
        {
            var pattern = (IUIAutomationTextPattern)comElement.GetCurrentPattern(UIA_PATTERN_ID.UIA_TextPatternId);
            ArgumentNullException.ThrowIfNull(pattern);
            patternAcquired = true;
            var range = pattern.get_DocumentRange();
            return Task.FromResult<string?>(GetBstr(() => range.GetText(-1)));
        }
        catch (Exception ex) when (!IsScopedReadFailure(element, ex, patternAcquired)) { }

        // 2. Try ValuePattern (TextBox, ComboBox — simple text)
        patternAcquired = false;
        try
        {
            var pattern = (IUIAutomationValuePattern)comElement.GetCurrentPattern(UIA_PATTERN_ID.UIA_ValuePatternId);
            ArgumentNullException.ThrowIfNull(pattern);
            patternAcquired = true;
            return Task.FromResult<string?>(GetBstr(() => pattern.get_CurrentValue()));
        }
        catch (Exception ex) when (!IsScopedReadFailure(element, ex, patternAcquired)) { }

        // 3. Try TogglePattern (ToggleSwitch, CheckBox — on/off/indeterminate)
        patternAcquired = false;
        try
        {
            var pattern = (IUIAutomationTogglePattern)comElement.GetCurrentPattern(UIA_PATTERN_ID.UIA_TogglePatternId);
            ArgumentNullException.ThrowIfNull(pattern);
            patternAcquired = true;
            var state = pattern.get_CurrentToggleState();
            return Task.FromResult<string?>(state switch
            {
                global::Windows.Win32.UI.Accessibility.ToggleState.ToggleState_On => "On",
                global::Windows.Win32.UI.Accessibility.ToggleState.ToggleState_Off => "Off",
                _ => "Indeterminate"
            });
        }
        catch (Exception ex) when (!IsScopedReadFailure(element, ex, patternAcquired)) { }

        // 4. Try SelectionPattern (ComboBox, RadioButton, TabView, ListView — selected item name)
        patternAcquired = false;
        try
        {
            var pattern = (IUIAutomationSelectionPattern)comElement.GetCurrentPattern(UIA_PATTERN_ID.UIA_SelectionPatternId);
            ArgumentNullException.ThrowIfNull(pattern);
            patternAcquired = true;
            var selection = pattern.GetCurrentSelection();
            if (selection.get_Length() > 0)
            {
                var selected = selection.GetElement(0);
                var name = selected.get_CurrentName();
                if (!string.IsNullOrEmpty(name.ToString()))
                {
                    return Task.FromResult<string?>(name.ToString());
                }
            }
        }
        catch (Exception ex) when (!IsScopedReadFailure(element, ex, patternAcquired)) { }

        // 5. Fall back to element Name (static text, labels)
        if (!string.IsNullOrEmpty(element.Name))
        {
            return Task.FromResult<string?>(element.Name);
        }

        return Task.FromResult<string?>(null);
    }

    public Task ScrollIntoViewAsync(UiTarget uiTarget, UiElement element, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        _logger.LogDebug("Scrolling element {ElementId} into view", element.Id);

        var comElement = GetAutomationElement(uiTarget, element, ct: CancellationToken.None);
        if (comElement is null)
        {
            throw new InvalidOperationException($"Element {element.Id} is stale. Re-run 'inspect' or 'search'.");
        }

        // Record position before scroll for verification
        var rectBefore = comElement.get_CurrentBoundingRectangle();

        try
        {
            var pattern = (IUIAutomationScrollItemPattern)comElement.GetCurrentPattern(UIA_PATTERN_ID.UIA_ScrollItemPatternId);
            pattern.ScrollIntoView();

            // Brief wait for scroll animation
            Thread.Sleep(100);

            // Verify position changed
            var rectAfter = comElement.get_CurrentBoundingRectangle();
            if (rectBefore.top == rectAfter.top && rectBefore.left == rectAfter.left)
            {
                _logger.LogWarning("Element position unchanged after ScrollIntoView — the element may already be visible or the container didn't respond.");
            }

            return Task.CompletedTask;
        }
        catch
        {
            // ScrollItemPattern not supported — try ScrollPattern on parent as fallback
            try
            {
                var walker = _automation.get_ControlViewWalker();
                var parent = walker.GetParentElement(comElement);
                var maxWalk = 5;
                while (parent is not null && maxWalk-- > 0)
                {
                    try
                    {
                        var scrollPattern = (IUIAutomationScrollPattern)parent.GetCurrentPattern(UIA_PATTERN_ID.UIA_ScrollPatternId);
                        // Calculate how much to scroll — try to bring element into view
                        var elRect = comElement.get_CurrentBoundingRectangle();
                        var parentRect = parent.get_CurrentBoundingRectangle();

                        if (elRect.top < parentRect.top || elRect.bottom > parentRect.bottom)
                        {
                            scrollPattern.SetScrollPercent(-1, // horizontal: no change
                                Math.Max(0, Math.Min(100,
                                    scrollPattern.get_CurrentVerticalScrollPercent() +
                                    ((double)(elRect.top - parentRect.top) / (parentRect.bottom - parentRect.top) * 100))));
                        }

                        return Task.CompletedTask;
                    }
                    catch
                    {
                        parent = walker.GetParentElement(parent);
                    }
                }
            }
            catch { }

            throw new InvalidOperationException(
                $"Element {element.Id} ({element.Type}) does not support ScrollItemPattern and no scrollable ancestor found.");
        }
    }

    public Task ScrollContainerAsync(UiTarget uiTarget, UiElement element, string? direction, string? destination, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        _logger.LogDebug("Scrolling container {ElementId}", element.Id);

        var comElement = GetAutomationElement(uiTarget, element, ct: CancellationToken.None);
        if (comElement is null)
        {
            throw new InvalidOperationException($"Element {element.Id} is stale. Re-run 'inspect' or 'search'.");
        }

        IUIAutomationScrollPattern? scrollPattern = null;
        try
        {
            scrollPattern = (IUIAutomationScrollPattern)comElement.GetCurrentPattern(UIA_PATTERN_ID.UIA_ScrollPatternId);
        }
        catch { }

        // If target doesn't support ScrollPattern, walk up to find a scrollable parent
        if (scrollPattern is null)
        {
            var walker = _automation.get_ControlViewWalker();
            var parent = walker.GetParentElement(comElement);
            var maxWalk = 10;
            while (parent is not null && maxWalk-- > 0)
            {
                try
                {
                    scrollPattern = (IUIAutomationScrollPattern)parent.GetCurrentPattern(UIA_PATTERN_ID.UIA_ScrollPatternId);
                    break;
                }
                catch
                {
                    parent = walker.GetParentElement(parent);
                }
            }

            if (scrollPattern is null)
            {
                throw new InvalidOperationException(
                    $"Element {element.Selector ?? element.Id} ({element.Type}) and its ancestors do not support ScrollPattern.");
            }
        }

        if (destination is not null)
        {
            var canScrollV = (bool)scrollPattern.get_CurrentVerticallyScrollable();
            if (!canScrollV)
            {
                throw new InvalidOperationException(
                    $"Element {element.Selector ?? element.Id} cannot scroll vertically (required for --to top/bottom).");
            }

            switch (destination.ToLowerInvariant())
            {
                case "top":
                    scrollPattern.SetScrollPercent(-1, 0);
                    break;
                case "bottom":
                    scrollPattern.SetScrollPercent(-1, 100);
                    break;
                default:
                    throw new ArgumentException($"Invalid --to value '{destination}'. Use 'top' or 'bottom'.");
            }
        }
        else if (direction is not null)
        {
            var currentV = scrollPattern.get_CurrentVerticalScrollPercent();
            var currentH = scrollPattern.get_CurrentHorizontalScrollPercent();
            var canScrollV = (bool)scrollPattern.get_CurrentVerticallyScrollable();
            var canScrollH = (bool)scrollPattern.get_CurrentHorizontallyScrollable();
            const double pageStep = 20.0;

            switch (direction.ToLowerInvariant())
            {
                case "down":
                    if (!canScrollV)
                    {
                        throw new InvalidOperationException(
                            $"Element {element.Selector ?? element.Id} cannot scroll vertically. " +
                            (canScrollH ? "It can scroll horizontally — try --direction right." : ""));
                    }
                    scrollPattern.SetScrollPercent(-1, Math.Min(100, currentV + pageStep));
                    break;
                case "up":
                    if (!canScrollV)
                    {
                        throw new InvalidOperationException(
                            $"Element {element.Selector ?? element.Id} cannot scroll vertically. " +
                            (canScrollH ? "It can scroll horizontally — try --direction left." : ""));
                    }
                    scrollPattern.SetScrollPercent(-1, Math.Max(0, currentV - pageStep));
                    break;
                case "right":
                    if (!canScrollH)
                    {
                        throw new InvalidOperationException(
                            $"Element {element.Selector ?? element.Id} cannot scroll horizontally. " +
                            (canScrollV ? "It can scroll vertically — try --direction down." : ""));
                    }
                    scrollPattern.SetScrollPercent(Math.Min(100, currentH + pageStep), -1);
                    break;
                case "left":
                    if (!canScrollH)
                    {
                        throw new InvalidOperationException(
                            $"Element {element.Selector ?? element.Id} cannot scroll horizontally. " +
                            (canScrollV ? "It can scroll vertically — try --direction up." : ""));
                    }
                    scrollPattern.SetScrollPercent(Math.Max(0, currentH - pageStep), -1);
                    break;
                default:
                    throw new ArgumentException($"Invalid --direction '{direction}'. Use up, down, left, or right.");
            }
        }

        return Task.CompletedTask;
    }

    public Task<UiElement?> GetFocusedElementAsync(UiTarget uiTarget, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        _logger.LogDebug("Getting focused element for process {Pid}", uiTarget.ProcessId);

        var focused = s_getFocusedElement(this);
        if (focused is null || !FocusedElementBelongsToTarget(focused, uiTarget, ct))
        {
            return Task.FromResult<UiElement?>(null);
        }

        var nextElementId = 0;
        var result = ToUiElement(focused, "", ref nextElementId);
        return Task.FromResult<UiElement?>(result);
    }

    private bool FocusedElementBelongsToTarget(IUIAutomationElement focused, UiTarget target, CancellationToken ct)
    {
        if (target.ProcessId <= 0 || (target.IsExplicitWindow && target.WindowHandle == 0))
        {
            return false;
        }

        // An explicit window is verified through its window ancestry instead of PIDs: a hosted
        // packaged app's content belongs to CalculatorApp while its frame belongs to ApplicationFrameHost.
        var verifyByWindow = target.IsExplicitWindow;

        var pid = s_getElementProcessId(focused);
        if (pid != 0 && !verifyByWindow)
        {
            return pid == target.ProcessId;
        }

        // Some providers (including WinUI in Sandbox) omit PID on the entire UIA branch.
        // The first native window provides independently verifiable ownership; never walk
        // past a foreign window to find a more convenient ancestor.
        var walker = s_getRawViewWalker(this);
        IUIAutomationElement? current = focused;
        for (var depth = 0; current is not null && depth < 40; depth++)
        {
            ct.ThrowIfCancellationRequested();
            if (depth > 0 && !verifyByWindow)
            {
                pid = s_getElementProcessId(current);
                if (pid != 0 && pid != target.ProcessId) { return false; }
            }

            var hwnd = (long)(nint)current.get_CurrentNativeWindowHandle();
            if (hwnd != 0)
            {
                var nativePid = SystemUiQuery.s_getProcessIdForWindow(hwnd);
                var root = SystemUiQuery.s_getRootWindow(hwnd);
                if (nativePid == 0 || root == 0)
                {
                    throw new InvalidOperationException("The focused element's window is no longer available. Retry 'get-focused'.");
                }
                if (!verifyByWindow && nativePid != target.ProcessId) { return false; }
                if (verifyByWindow && root != target.WindowHandle) { return false; }

                // Check the root as well: a stale/reused handle cannot authorize another process.
                var rootPid = SystemUiQuery.s_getProcessIdForWindow(root);
                if (rootPid == 0)
                {
                    throw new InvalidOperationException("The focused element's root window is no longer available. Retry 'get-focused'.");
                }
                return rootPid == target.ProcessId;
            }
            current = walker.GetParentElement(current);
        }

        if (current is not null)
        {
            throw new InvalidOperationException("Could not verify focused element ownership within 40 ancestors. Retry 'get-focused'.");
        }
        return false;
    }

    /// <summary>
    /// Resolves a slug selector by walking the tree, regenerating slugs for each element,
    /// and matching + validating the RuntimeId hash.
    /// Returns both the UiElement model and the live COM element, or only the COM element for strict uniqueness checks.
    /// </summary>
    private (UiElement? Model, IUIAutomationElement? ComElement) FindElementBySlugWithCom(
        string targetSlug, IUIAutomationElement root, bool includeRoot = true,
        bool throwOnHashMismatch = true, bool requireCurrentIdentity = false,
        bool requireUnique = false, Func<IUIAutomationElement, bool>? matches = null, CancellationToken ct = default)
    {
        requireCurrentIdentity |= requireUnique;
        var parsed = SlugGenerator.ParseSlug(targetSlug);
        if (parsed is null)
        {
            return (null, null);
        }

        var (targetPrefix, targetNameSlug, targetHash) = parsed.Value;
        var nextElementId = 0;
        // An identity lookup must not inherit an inspection depth limit.
        IUIAutomationElement? matchedCom = null;
        UiElement? matchedUi = null;
        bool hashMismatchFound = false;

        var candidates = EnumerateSearchDescendants(root, ct, throwOnTraversalFailure: requireCurrentIdentity);
        if (includeRoot) { candidates = candidates.Prepend(root); }
        foreach (var element in candidates)
        {
            ct.ThrowIfCancellationRequested();
            if (requireUnique && matches is not null && !matches(element)) { continue; }
            string type;
            try { type = GetControlTypeName(element.get_CurrentControlType()); }
            catch (Exception ex) when (!requireCurrentIdentity && ex is COMException or InvalidCastException)
            {
                _logger.LogDebug("UIA slug traversal could not read candidate control type: {Message}", ex.Message);
                continue;
            }
            var name = SafeGetBstr(() => s_getCurrentBstr(element, UIA_PROPERTY_ID.UIA_NamePropertyId), requireCurrentIdentity);
            var automationId = SafeGetBstr(() => s_getCurrentBstr(element, UIA_PROPERTY_ID.UIA_AutomationIdPropertyId), requireCurrentIdentity);

            var prefix = SlugGenerator.GetPrefix(type);
            var nameSlug = SlugGenerator.Normalize(automationId) ?? SlugGenerator.Normalize(name);

            // Check prefix and name match
            if (prefix == targetPrefix && nameSlug == targetNameSlug)
            {
                // Validate RuntimeId hash
                try
                {
                    unsafe
                    {
                        var runtimeId = element.GetRuntimeId();
                        var hash = SlugGenerator.ComputeHashFromSafeArray(runtimeId);
                        if (hash == targetHash)
                        {
                            if (requireUnique)
                            {
                                if (matchedCom is not null && !s_compareElements(this, matchedCom, element))
                                {
                                    throw new UiAmbiguousSelectorException(
                                        $"Slug '{targetSlug}' matched multiple elements. Narrow the selector with a root, class, or window and re-run 'inspect'.");
                                }
                                matchedCom ??= element;
                                continue;
                            }
                            matchedCom = element;
                            matchedUi = ToUiElement(element, "", ref nextElementId, requireCurrentIdentity);
                            break;
                        }
                        else
                        {
                            hashMismatchFound = true;
                        }
                    }
                }
                catch (System.Runtime.InteropServices.COMException) when (requireCurrentIdentity) { throw; }
                catch when (!requireCurrentIdentity) { }
            }

            // Also handle nameless elements: prefix-hash (no name slug)
            if (!requireUnique && targetNameSlug is null && prefix == targetPrefix)
            {
                try
                {
                    unsafe
                    {
                        var runtimeId = element.GetRuntimeId();
                        var hash = SlugGenerator.ComputeHashFromSafeArray(runtimeId);
                        if (hash == targetHash)
                        {
                            matchedCom = element;
                            matchedUi = ToUiElement(element, "", ref nextElementId, requireCurrentIdentity);
                            break;
                        }
                    }
                }
                catch (System.Runtime.InteropServices.COMException) when (requireCurrentIdentity) { throw; }
                catch when (!requireCurrentIdentity) { }
            }

        }

        // Strict callers need the exact provider, not a model that probes patterns before
        // uniqueness is established. Query callers materialize it after selection.
        if (requireUnique && matchedCom is not null) { return (null, matchedCom); }

        if (matchedUi is not null)
        {
            // Surface invokable ancestor
            if (matchedCom is not null && !IsInvokable(matchedCom))
            {
                var ancestor = FindInvokableAncestor(matchedCom, root);
                if (ancestor is not null)
                {
                    matchedUi.InvokableAncestor = ToUiElement(ancestor, "", ref nextElementId, requireCurrentIdentity);
                }
            }
            return (matchedUi, matchedCom);
        }

        if (hashMismatchFound && throwOnHashMismatch)
        {
            throw new InvalidOperationException(
                $"Element with slug '{targetSlug}' found by name but RuntimeId hash doesn't match — " +
                "the UI may have changed. Re-run 'inspect' to get updated selectors.");
        }

        return (null, null);
    }

    /// <summary>
    /// Convenience wrapper that returns only the UiElement model from slug resolution.
    /// </summary>
    private UiElement? FindElementBySlug(string targetSlug, IUIAutomationElement root)
    {
        return FindElementBySlugWithCom(targetSlug, root).Model;
    }

    // --- Private helpers ---

    private static bool IsScopedReadFailure(UiElement element, Exception exception, bool patternAcquired) =>
        element.RequiresCurrentIdentity
        && (patternAcquired || exception is not (ArgumentNullException or InvalidCastException
            or System.Runtime.InteropServices.COMException { HResult: unchecked((int)0x80040204) }));

    /// <summary>
    /// Uses the provider element retained when the model was created. Touching ProcessId before
    /// returning it keeps stale/provider failures explicit even in operation paths that probe
    /// optional properties or patterns inside narrow fallback catches.
    /// </summary>
    private IUIAutomationElement? GetAutomationElement(UiTarget uiTarget, UiElement element,
        bool strictIdentity = false, bool requireCurrentIdentity = false, CancellationToken ct = default)
    {
        if (element.Context is { } context)
        {
            try
            {
                _ = s_getElementProcessId(context.AutomationElement);
                if (strictIdentity && !string.IsNullOrEmpty(element.AutomationId) &&
                    element.Selector == element.AutomationId)
                {
                    // A caller committing to an AutomationId requires uniqueness even when initial
                    // selection retained a provider. Validate that identity, but never replace it.
                    var match = ResolveComElement(uiTarget, element, strictIdentity: true, ct: ct);
                    if (match is null || !s_compareElements(this, context.AutomationElement, match))
                    {
                        throw new InvalidOperationException(
                            $"Element {element.Id} is stale or AutomationId '{element.AutomationId}' now identifies a different element. Re-run 'inspect' or 'search'.");
                    }
                }
            }
            catch (System.Runtime.InteropServices.COMException ex) when (ex.HResult == UiaElementNotAvailable)
            {
                if (requireCurrentIdentity && element.RequiresCurrentIdentity)
                {
                    throw;
                }
                throw new InvalidOperationException(
                    $"Element {element.Id} is stale. Re-run 'inspect' or 'search'.",
                    ex);
            }
            return context.AutomationElement;
        }

        return ResolveComElement(uiTarget, element, strictIdentity, requireCurrentIdentity, ct);
    }

    /// <summary>
    /// Re-finds a live COM UIA element from our serialized UiElement model.
    /// Uses slug-based resolution first (most precise), then falls back to
    /// AutomationId or Name+Type property matching. Explicit actions use strictIdentity:
    /// resolve only the supplied slug or unique AutomationId, without rebinding on a miss.
    /// </summary>
    private IUIAutomationElement? ResolveComElement(UiTarget uiTarget, UiElement element,
        bool strictIdentity = false, bool requireCurrentIdentity = false, CancellationToken ct = default)
    {
        Interlocked.Increment(ref _serializedElementResolutionCount);

        // A serialized slug still names an exact identity even though its in-process metadata is gone.
        if (requireCurrentIdentity && element.Selector is { } selector && SlugGenerator.ParseSlug(selector) is not null)
        {
            element.RequiresCurrentIdentity = true;
        }
        // Read queries must not substitute a same-name replacement for the identity they matched.
        requireCurrentIdentity &= element.RequiresCurrentIdentity;
        if (requireCurrentIdentity && element.Selector is null)
        {
            throw new UiElementNotFoundException(element.AutomationId ?? element.Name ?? element.Type);
        }
        // Strict identity must not recover a closed source or target HWND onto a sibling window.
        IUIAutomationElement? root;
        try
        {
            if (element.WindowHandle is { } elHwnd && elHwnd != 0 && (strictIdentity || elHwnd != uiTarget.WindowHandle))
            {
                root = GetRootElementForHwnd((nint)elHwnd, strictIdentity || requireCurrentIdentity);
                _logger.LogDebug("Resolving element on source HWND {Hwnd}", elHwnd);
            }
            else if (strictIdentity && uiTarget.WindowHandle != 0)
            {
                root = GetRootElementForHwnd((nint)uiTarget.WindowHandle, requireCurrentIdentity: true);
            }
            else
            {
                root = GetRootElement(uiTarget, requireCurrentIdentity);
            }
        }
        catch (COMException ex) when (strictIdentity && !requireCurrentIdentity && ex.HResult == UiaElementNotAvailable &&
            (element.WindowHandle is not null and not 0 || uiTarget.WindowHandle != 0))
        {
            return null;
        }

        if (root is null)
        {
            if (requireCurrentIdentity) { throw new UiElementNotFoundException(element.Selector!); }
            return null;
        }

        // Explicit actions commit to one identity. A promoted selector equals AutomationId;
        // otherwise a selector must be a runtime slug, never a query to reinterpret on a miss.
        if (strictIdentity && !string.IsNullOrEmpty(element.Selector) &&
            element.Selector != element.AutomationId)
        {
            if (SlugGenerator.ParseSlug(element.Selector) is null)
            {
                throw new InvalidOperationException(
                    $"Element selector '{element.Selector}' is not an exact runtime slug or matching AutomationId. Re-run 'inspect' or 'search'.");
            }
            if (element.WindowHandle is null or 0 && !uiTarget.IsExplicitWindow)
            {
                // With no source boundary, prove uniqueness across the app before probing patterns.
                return QueryConstrained(uiTarget, new UiSelector { Slug = element.Selector }, 2,
                    requireUnique: true, ct: ct, windowRoot: root).FirstOrDefault().Element;
            }
            return FindElementBySlugWithCom(element.Selector, root, ct: ct, requireUnique: true).ComElement;
        }

        // Try slug-based resolution first (most precise — uses RuntimeId hash)
        if (!strictIdentity && element.Selector is not null)
        {
            var (_, comElement) = FindElementBySlugWithCom(element.Selector, root,
                throwOnHashMismatch: !requireCurrentIdentity, ct: ct, requireCurrentIdentity: requireCurrentIdentity);
            if (comElement is not null)
            {
                return comElement;
            }
            if (requireCurrentIdentity) { throw new UiElementNotFoundException(element.Selector); }
        }

        // Fall back to AutomationId (stable but not unique across duplicates)
        if (element.AutomationId is not null)
        {
            if (strictIdentity && element.AutomationId.Length == 0)
            {
                throw new InvalidOperationException("Explicit actions require a runtime slug or a nonempty AutomationId. Re-run 'inspect' or 'search'.");
            }
            if (strictIdentity)
            {
                // Without a recorded source HWND, an app target commits to app-wide uniqueness.
                var appTarget = element.WindowHandle is null or 0 && !uiTarget.IsExplicitWindow ? uiTarget : null;
                return FindUniqueExplicitAutomationId(root, element.AutomationId, appTarget, ct);
            }
            var condition = _automation.CreatePropertyCondition(
                UIA_PROPERTY_ID.UIA_AutomationIdPropertyId,
                ComVariant.Create(element.AutomationId));
            var found = root.FindFirst(TreeScope.TreeScope_Descendants, condition);
            if (found is not null)
            {
                return found;
            }
        }

        if (strictIdentity)
        {
            throw new InvalidOperationException(
                "Explicit actions require a runtime slug or a nonempty AutomationId; Name and Type cannot identify an exact element. Re-run 'inspect' or 'search'.");
        }

        // Fall back to Name + ControlType
        if (element.Name is not null)
        {
            var typeId = MapControlType(element.Type);
            var nameCondition = _automation.CreatePropertyCondition(
                UIA_PROPERTY_ID.UIA_NamePropertyId,
                ComVariant.Create(element.Name));

            IUIAutomationCondition condition;
            if (typeId != 0)
            {
                var typeCondition = _automation.CreatePropertyCondition(
                    UIA_PROPERTY_ID.UIA_ControlTypePropertyId,
                    ComVariant.Create(typeId));
                condition = _automation.CreateAndCondition(nameCondition, typeCondition);
            }
            else
            {
                condition = nameCondition;
            }

            var found = root.FindFirst(TreeScope.TreeScope_Descendants, condition);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private IUIAutomationElement? FindUniqueExplicitAutomationId(
        IUIAutomationElement root, string automationId, UiTarget? appTarget, CancellationToken ct)
    {
        // FindAll can return a nonempty but incomplete result across provider boundaries.
        // A bounded/best-effort search cannot prove uniqueness either. Walk the entire ControlView
        // iteratively, and never return a candidate after a traversal or property-read failure.
        try
        {
            var matches = CollectExplicitMatches(root, appTarget, automationId, allowSubstring: false, ct);
            if (matches.Count > 1)
            {
                throw new InvalidOperationException(
                    $"AutomationId '{automationId}' is no longer unique. Re-run 'inspect' or 'search' for an exact selector.");
            }
            return matches.Count == 0 ? null : matches[0].Element;
        }
        catch (COMException ex) when (ex.HResult != unchecked((int)0x80040201)) // UIA_E_ELEMENTNOTAVAILABLE remains stale.
        {
            throw new InvalidOperationException(
                $"Cannot verify AutomationId '{automationId}' is unique because the ControlView could not be read completely. Re-run 'inspect' or 'search'.", ex);
        }
    }

    private IEnumerable<IUIAutomationElement> EnumerateExplicitControlView(IUIAutomationElement root, CancellationToken ct)
    {
        var walker = s_getExplicitIdentityWalker(this);
        var rootWindow = FindEnclosingWindow(root, walker);
        var visitedWindows = new HashSet<nint> { rootWindow };
        var pending = new Stack<(IUIAutomationElement Parent, nint Window)>();
        pending.Push((root, rootWindow));
        while (pending.TryPop(out var entry))
        {
            ct.ThrowIfCancellationRequested();
            var child = walker.GetFirstChildElement(entry.Parent);
            while (child is not null)
            {
                ct.ThrowIfCancellationRequested();
                var childWindow = EnterWindow(child, entry.Window, visitedWindows, out var revisited);
                if (revisited)
                {
                    // The rest of this sibling chain was read on the first visit.
                    break;
                }

                yield return child;
                ct.ThrowIfCancellationRequested();
                pending.Push((child, childWindow));
                child = walker.GetNextSiblingElement(child);
            }
        }
    }

    /// <summary>
    /// Get all windows associated with an app: same-PID windows + cross-process owned windows.
    /// Excludes internal system windows (PseudoConsoleWindow, IME, etc.).
    /// </summary>
    private List<(nint Hwnd, int Pid, string Title)> GetAllAppWindows(UiTarget uiTarget)
    {
        return s_getAllAppWindows(this, uiTarget);
    }

    private List<(nint Hwnd, int Pid, string Title)> GetAllAppWindowsCore(UiTarget uiTarget)
    {
        var windows = FindWindowsByPid(uiTarget.ProcessId);

        // Remove internal system windows from same-PID results
        windows.RemoveAll(w => IsInternalWindow(UiTargetResolver.GetWindowClassName(w.Hwnd)));

        // Find cross-process owned windows (file pickers, system dialogs)
        var appHwnds = new HashSet<nint>(windows.Select(w => w.Hwnd));
        var hwnd = global::Windows.Win32.Foundation.HWND.Null;
        while (true)
        {
            hwnd = global::Windows.Win32.PInvoke.FindWindowEx(
                global::Windows.Win32.Foundation.HWND.Null, hwnd, null, (string?)null);
            if (hwnd.IsNull) { break; }
            if (!global::Windows.Win32.PInvoke.IsWindowVisible(hwnd)) { continue; }
            if (appHwnds.Contains((nint)hwnd)) { continue; }

            var owner = global::Windows.Win32.PInvoke.GetWindow(hwnd,
                global::Windows.Win32.UI.WindowsAndMessaging.GET_WINDOW_CMD.GW_OWNER);
            if (!owner.IsNull && appHwnds.Contains((nint)owner))
            {
                // Skip internal system windows
                var className = UiTargetResolver.GetWindowClassName((nint)hwnd);
                if (IsInternalWindow(className)) { continue; }

                unsafe
                {
                    uint pid = 0;
                    global::Windows.Win32.PInvoke.GetWindowThreadProcessId(hwnd, &pid);
                    var titleChars = new char[512];
                    fixed (char* buffer = titleChars)
                    {
                        var len = global::Windows.Win32.PInvoke.GetWindowText(hwnd, buffer, 512);
                        var title = len > 0 ? new string(buffer, 0, len) : "";
                        windows.Add(((nint)hwnd, (int)pid, title));
                    }
                }
            }
        }

        return windows;
    }

    /// <summary>Window classes that are internal system/framework windows with no useful UI elements.</summary>
    private static readonly HashSet<string> InternalWindowClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "PseudoConsoleWindow",
        "IME",
        "MSCTFIME UI",
    };

    private static bool IsInternalWindow(string? className) =>
        className is not null && InternalWindowClasses.Contains(className);

    /// <summary>Get UIA root element for a specific HWND.</summary>
    private IUIAutomationElement? GetRootElementForHwnd(nint hwnd, bool requireCurrentIdentity = false)
    {
        return s_getRootElementForHwnd(this, hwnd, requireCurrentIdentity);
    }

    private IUIAutomationElement? GetRootElementForHwndCore(nint hwnd, bool requireCurrentIdentity = false)
    {
        try
        {
            return s_elementFromHandle(this, hwnd);
        }
        catch when (!requireCurrentIdentity)
        {
            return null;
        }
    }

    /// <summary>
    /// Search for an element across all popup/owned windows of the app.
    /// Called when FindSingleElementAsync fails to find the element on the main window.
    /// </summary>
    private UiElement? FindElementOnOtherWindows(UiTarget uiTarget, UiSelector selector, CancellationToken ct)
    {
        return s_findElementOnOtherWindows(this, uiTarget, selector, ct);
    }

    private UiElement? FindElementOnOtherWindowsCore(UiTarget uiTarget, UiSelector selector, CancellationToken ct)
    {
        var allWindows = GetAllAppWindows(uiTarget);
        var mainHwnd = (nint)uiTarget.WindowHandle;

        foreach (var (hwnd, pid, title) in allWindows)
        {
            ct.ThrowIfCancellationRequested();
            if (hwnd == mainHwnd) { continue; }

            try
            {
            var windowRoot = GetRootElementForHwnd(hwnd);
            if (windowRoot is null) { continue; }

            _logger.LogDebug("Searching popup/owned window HWND {Hwnd} \"{Title}\"", hwnd, title);

            UiElement? found = null;

            if (selector.IsSlug)
            {
                found = FindElementBySlug(selector.Slug!, windowRoot);
            }
            else if (selector.Query is not null)
            {
                // Try exact AutomationId first
                var exactAidCondition = _automation.CreatePropertyCondition(
                    UIA_PROPERTY_ID.UIA_AutomationIdPropertyId,
                    ComVariant.Create(selector.Query));
                var exactMatch = windowRoot.FindFirst(TreeScope.TreeScope_Descendants, exactAidCondition);
                if (exactMatch is not null)
                {
                    var nextId = 0;
                    found = ToUiElement(exactMatch, "", ref nextId);
                }
                else
                {
                    var matches = FindQueryMatches(windowRoot, selector, int.MaxValue, ct);
                    var recoveredExactMatch = FindExactAutomationIdMatch(matches, selector.Query);
                    matches = PreferExactNameMatches(matches, selector.Query);
                    if (recoveredExactMatch is not null)
                    {
                        var nextId = 0;
                        found = ToUiElement(recoveredExactMatch, "", ref nextId);
                    }
                    else if (matches.Count == 1)
                    {
                        var nextId = 0;
                        found = ToUiElement(matches[0], "", ref nextId);
                    }
                    else if (matches.Count > 1)
                    {
                        // Disambiguate: prefer the only invokable element
                        IUIAutomationElement? invokable = null;
                        int invokableCount = 0;
                        foreach (var match in matches)
                        {
                            if (IsInvokable(match)) { invokable = match; invokableCount++; }
                        }
                        if (invokableCount == 1 && invokable is not null)
                        {
                            var nextId = 0;
                            found = ToUiElement(invokable, "", ref nextId);
                        }
                    }
                }
            }

            if (found is not null)
            {
                SetResolvedWindowHandle(found, found.Context!.AutomationElement, uiTarget.ProcessId, hwnd);
                _logger.LogDebug("Found element on HWND {Hwnd} \"{Title}\"", hwnd, title);
                return found;
            }
            }
            catch (System.Runtime.InteropServices.COMException ex)
            {
                _logger.LogDebug("COM error searching HWND {Hwnd}: {Message}", hwnd, ex.Message);
            }
        }

        return null;
    }

    private IUIAutomationElement? GetRootElement(UiTarget uiTarget, bool requireCurrentIdentity = false)
    {
        return s_getRootElement(this, uiTarget, requireCurrentIdentity);
    }

    private IUIAutomationElement? GetRootElementCore(UiTarget uiTarget, bool requireCurrentIdentity = false)
    {
        // If we have a specific window handle, use it directly
        if (uiTarget.WindowHandle != 0)
        {
            try
            {
                var element = s_elementFromHandle(this, (nint)uiTarget.WindowHandle);
                if (element is not null)
                {
                    var name = SafeGetBstr(() => element.get_CurrentName());
                    _logger.LogDebug("ElementFromHandle(stored HWND {Hwnd}): \"{Name}\"", uiTarget.WindowHandle, name ?? "(null)");
                    return element;
                }
            }
            catch (Exception ex) when (!requireCurrentIdentity)
            {
                _logger.LogDebug("Stored HWND {Hwnd} failed: {Error}", uiTarget.WindowHandle, ex.Message);
            }

            // An explicit window is the whole scope. Its process may host other windows (for
            // example ApplicationFrameHost hosts every packaged app's frame), so once the window is
            // gone, don't fall back to another window of that process.
            if (uiTarget.IsExplicitWindow)
            {
                return null;
            }
        }

        var root = s_getDesktopRootElement(this);
        if (root is null)

        {

            return null;

        }

        var condition = _automation.CreatePropertyCondition(
            UIA_PROPERTY_ID.UIA_ProcessIdPropertyId,
            ComVariant.Create(uiTarget.ProcessId));

        var all = root.FindAll(TreeScope.TreeScope_Children, condition);
        var count = all?.get_Length() ?? 0;
        _logger.LogDebug("UIA FindAll for PID {Pid}: {Count} top-level elements", uiTarget.ProcessId, count);

        if (count > 0)
        {
            // Log all found elements
            for (int i = 0; i < count; i++)
            {
                var el = all!.GetElement(i);
                var name = SafeGetBstr(() => el.get_CurrentName());
                var rect = el.get_CurrentBoundingRectangle();
                _logger.LogDebug("  [{Index}] \"{Name}\" bounds=({L},{T},{R},{B})", i, name ?? "(null)", rect.left, rect.top, rect.right, rect.bottom);
            }

            if (count == 1)
            {
                return all!.GetElement(0);
            }

            // Multiple top-level elements — try matching by window title
            var titleQuery = uiTarget.WindowTitle;
            if (titleQuery is not null && !int.TryParse(titleQuery, out _))
            {
                for (int i = 0; i < count; i++)
                {
                    var el = all!.GetElement(i);
                    var name = SafeGetBstr(() => s_getCurrentBstr(el, UIA_PROPERTY_ID.UIA_NamePropertyId), requireCurrentIdentity);
                    if (name is not null && name.Contains(titleQuery, StringComparison.OrdinalIgnoreCase))
                    {
                        _logger.LogDebug("Matched window by query \"{Query}\": \"{Name}\"", titleQuery, name);
                        return el;
                    }
                }
            }

            // Fall back to largest bounds
            IUIAutomationElement? best = null;
            long bestArea = 0;
            for (int i = 0; i < count; i++)
            {
                var el = all!.GetElement(i);
                var r = el.get_CurrentBoundingRectangle();
                long area = (long)(r.right - r.left) * (r.bottom - r.top);
                if (area > bestArea) { best = el; bestArea = area; }
            }
            return best ?? all!.GetElement(0);
        }

        // PID-based search failed — fallback: find HWND via Process and use ElementFromHandle
        _logger.LogDebug("PID search returned 0 elements, trying ElementFromHandle fallback");
        try
        {
            var mainWindowHandle = s_getMainWindowHandleForProcessId(uiTarget.ProcessId);
            if (mainWindowHandle != 0)
            {
                var element = s_elementFromHandle(this, mainWindowHandle);
                if (element is not null)
                {
                    var name = SafeGetBstr(() => element.get_CurrentName());
                    _logger.LogDebug("ElementFromHandle found: \"{Name}\"", name ?? "(null)");
                    return element;
                }
            }
        }
        catch (Exception ex) when (!requireCurrentIdentity)
        {
            _logger.LogDebug("ElementFromHandle failed: {Error}", ex.Message);
        }

        return null;
    }

    /// <summary>
    /// Manual tree walk search using TreeWalker. Slower than FindAll but reliable —
    /// works around UIA FindAll bugs where WebView2 controls stall the tree traversal
    /// and cause sibling elements after the WebView to be skipped.
    /// </summary>
    private List<IUIAutomationElement> ManualTreeSearch(
        IUIAutomationElement root,
        string query,
        int maxResults,
        CancellationToken ct)
    {
        return s_manualTreeSearch(this, root, query, maxResults, ct);
    }

    private List<IUIAutomationElement> ManualTreeSearchCore(
        IUIAutomationElement root,
        string query,
        int maxResults,
        CancellationToken ct)
    {
        return ManualTreeSearchCore(
            root,
            maxResults,
            element =>
            {
                var name = SafeGetBstr(() => element.get_CurrentName());
                var aid = SafeGetBstr(() => element.get_CurrentAutomationId());
                return (aid is not null && aid.Contains(query, StringComparison.OrdinalIgnoreCase)) ||
                    (name is not null && name.Contains(query, StringComparison.OrdinalIgnoreCase));
            },
            ct);
    }

    private List<IUIAutomationElement> ManualTreeSearchByAutomationId(
        IUIAutomationElement root,
        string automationId,
        int maxResults,
        CancellationToken ct)
    {
        return ManualTreeSearchCore(
            root,
            maxResults,
            element => string.Equals(
                SafeGetBstr(() => element.get_CurrentAutomationId()),
                automationId,
                StringComparison.Ordinal),
            ct);
    }

    private List<IUIAutomationElement> ManualTreeSearchCore(
        IUIAutomationElement root,
        int maxResults,
        Func<IUIAutomationElement, bool> matches,
        CancellationToken ct,
        bool throwOnTraversalFailure = false)
    {
        var results = new List<IUIAutomationElement>();
        if (maxResults <= 0)
        {
            return results;
        }

        foreach (var element in EnumerateSearchDescendants(root, ct, throwOnTraversalFailure))
        {
            if (matches(element))
            {
                results.Add(element);
                if (results.Count >= maxResults) { break; }
            }
        }

        return results;
    }

    private IEnumerable<IUIAutomationElement> EnumerateSearchDescendants(
        IUIAutomationElement root, CancellationToken ct, bool throwOnTraversalFailure = false)
    {
        ct.ThrowIfCancellationRequested();
        var walker = s_getControlViewWalker(this);
        var rootWindow = FindEnclosingWindow(root, walker);
        var visitedWindows = new HashSet<nint> { rootWindow };
        var pending = new Stack<(IUIAutomationElement Element, nint EnclosingWindow)>();
        TryPushTraversalElement(
            () => walker.GetFirstChildElement(root),
            rootWindow,
            pending,
            "first child of the search root",
            throwOnTraversalFailure);

        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (element, enclosingWindow) = pending.Pop();

            var elementWindow = EnterWindow(element, enclosingWindow, visitedWindows, out var revisited);
            if (revisited)
            {
                // Its sibling and children were queued on the first visit.
                continue;
            }

            TryPushTraversalElement(
                () => walker.GetNextSiblingElement(element),
                enclosingWindow,
                pending,
                "next sibling",
                throwOnTraversalFailure);
            TryPushTraversalElement(
                () => walker.GetFirstChildElement(element),
                elementWindow,
                pending,
                "first child",
                throwOnTraversalFailure);

            yield return element;
        }
    }

    /// <summary>
    /// Records the native window that <paramref name="element"/> starts, if any, and returns the
    /// window that encloses its children.
    /// </summary>
    /// <remarks>
    /// The Control View is not always a tree: a WinUI 3 WebView2 lists the window's XAML input site
    /// among its children, and that input site contains the WebView2 again. Such cycles cross native
    /// window boundaries, so a walk ends if it never enters the same window twice.
    /// <para>
    /// Only an element whose handle differs from <paramref name="enclosingWindow"/> starts a window.
    /// Windowless content reports 0, or its host's handle, and is never tracked, so content that
    /// shares its host's handle cannot hide its siblings. RuntimeIds are not used because a XAML
    /// popup window's root reports the same RuntimeId as its island.
    /// </para>
    /// </remarks>
    private static nint EnterWindow(
        IUIAutomationElement element, nint enclosingWindow, HashSet<nint> visitedWindows, out bool revisited)
    {
        var hwnd = ReadNativeWindowHandle(element);
        if (hwnd == 0 || hwnd == enclosingWindow)
        {
            revisited = false;
            return enclosingWindow;
        }

        revisited = !visitedWindows.Add(hwnd);
        return hwnd;
    }

    /// <summary>
    /// Returns the native window that contains a walk's <paramref name="root"/>: its own, or its
    /// nearest windowed ancestor's when the root is windowless (for example, a <c>--root</c> scope).
    /// </summary>
    private static nint FindEnclosingWindow(IUIAutomationElement root, IUIAutomationTreeWalker walker)
    {
        IUIAutomationElement? current = root;
        for (var remaining = 64; current is not null && remaining > 0; remaining--)
        {
            var hwnd = ReadNativeWindowHandle(current);
            if (hwnd != 0)
            {
                return hwnd;
            }

            try
            {
                current = walker.GetParentElement(current);
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException)
            {
                break;
            }
        }

        return 0;
    }

    private static nint ReadNativeWindowHandle(IUIAutomationElement element)
    {
        try
        {
            return (nint)element.get_CurrentNativeWindowHandle();
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            return 0;
        }
    }

    private void TryPushTraversalElement(
        Func<IUIAutomationElement?> getElement,
        nint enclosingWindow,
        Stack<(IUIAutomationElement Element, nint EnclosingWindow)> pending,
        string relationship,
        bool throwOnTraversalFailure = false)
    {
        try
        {
            var element = getElement();
            if (element is not null)
            {
                pending.Push((element, enclosingWindow));
            }
        }
        catch (Exception ex) when (!throwOnTraversalFailure && ex is COMException or InvalidCastException)
        {
            _logger.LogDebug("UIA Control View traversal could not read {Relationship}: {Message}", relationship, ex.Message);
        }
    }

    /// <summary>
    /// Uses the fast bulk descendant query first, then completes a result set that has not reached
    /// its requested cap with the reliable Control View walk. UIA providers can return a nonzero
    /// but incomplete bulk result, so zero-only fallback is insufficient.
    /// </summary>
    private List<IUIAutomationElement> FindAllDescendantMatches(
        IUIAutomationElement root,
        IUIAutomationCondition condition,
        int maxResults,
        Func<List<IUIAutomationElement>> manualSearch,
        Func<IUIAutomationElement, bool>? matches = null,
        bool requireCurrentIdentity = false,
        bool completeEmptyResults = true,
        CancellationToken ct = default)
    {
        var results = new List<IUIAutomationElement>();
        if (maxResults <= 0)
        {
            return results;
        }

        var bulkMatches = s_findAllDescendants(root, condition);
        if (bulkMatches is not null)
        {
            // A provider can report the same element twice in one bulk result.
            var bulkIdentities = new HashSet<string>(StringComparer.Ordinal);
            var bulkCount = bulkMatches.get_Length();
            for (var i = 0; i < bulkCount && results.Count < maxResults; i++)
            {
                ct.ThrowIfCancellationRequested();
                var element = bulkMatches.GetElement(i);
                if ((matches is null || matches(element)) &&
                    (TryGetElementIdentity(element, requireCurrentIdentity) is { } identity
                        ? bulkIdentities.Add(identity)
                        : !ContainsElement(results, element, requireCurrentIdentity)))
                {
                    results.Add(element);
                }
            }
        }

        if (results.Count >= maxResults)
        {
            return results;
        }

        if (results.Count == 0 && !completeEmptyResults)
        {
            return results;
        }

        var bulkResultCount = results.Count;
        var identities = new HashSet<string>();
        var unidentifiedResults = new List<IUIAutomationElement>();
        foreach (var result in results)
        {
            var identity = TryGetElementIdentity(result, requireCurrentIdentity);
            if (identity is not null)
            {
                identities.Add(identity);
            }
            else
            {
                unidentifiedResults.Add(result);
            }
        }

        foreach (var candidate in manualSearch())
        {
            if (results.Count >= maxResults)
            {
                break;
            }

            var identity = TryGetElementIdentity(candidate, requireCurrentIdentity);
            if (identity is not null)
            {
                if (!identities.Add(identity))
                {
                    continue;
                }

                if (ContainsElement(unidentifiedResults, candidate, requireCurrentIdentity))
                {
                    identities.Remove(identity);
                    continue;
                }

                results.Add(candidate);
            }
            else if (!ContainsElement(results, candidate, requireCurrentIdentity))
            {
                results.Add(candidate);
                unidentifiedResults.Add(candidate);
            }
        }

        if (results.Count > bulkResultCount)
        {
            _logger.LogDebug(
                "Control View walk supplemented {BulkCount} bulk matches with {AdditionalCount} omitted matches",
                bulkResultCount,
                results.Count - bulkResultCount);
        }

        return results;
    }

    private List<IUIAutomationElement> FindExactAutomationIdMatches(
        IUIAutomationElement root,
        string automationId,
        int maxResults,
        CancellationToken ct)
    {
        var condition = _automation.CreatePropertyCondition(
            UIA_PROPERTY_ID.UIA_AutomationIdPropertyId,
            ComVariant.Create(automationId));
        return FindAllDescendantMatches(
            root,
            condition,
            maxResults,
            () => ManualTreeSearchByAutomationId(root, automationId, maxResults, ct),
            ct: ct, completeEmptyResults: false);
    }

    private List<IUIAutomationElement> FindQueryMatches(
        IUIAutomationElement root,
        UiSelector selector,
        int maxResults,
        CancellationToken ct)
    {
        var condition = BuildCondition(selector);
        return condition is null || selector.Query is null
            ? []
            : FindAllDescendantMatches(
                root,
                condition,
                maxResults,
                () => ManualTreeSearch(root, selector.Query, maxResults, ct), ct: ct);
    }

    private List<IUIAutomationElement> FindPreferredQueryMatches(
        IUIAutomationElement root,
        UiSelector selector,
        int maxResults,
        CancellationToken ct)
    {
        var matches = FindQueryMatches(root, selector, int.MaxValue, ct);
        var preferredMatches = PreferExactAutomationIdMatches(matches, selector.Query!);
        return preferredMatches.Count <= maxResults
            ? preferredMatches
            : preferredMatches.GetRange(0, maxResults);
    }

    private static List<IUIAutomationElement> PreferExactAutomationIdMatches(
        List<IUIAutomationElement> matches,
        string automationId)
    {
        var exactMatches = matches
            .Where(match => string.Equals(
                SafeGetBstr(() => match.get_CurrentAutomationId()),
                automationId,
                StringComparison.Ordinal))
            .ToList();
        return exactMatches.Count > 0 ? exactMatches : matches;
    }

    /// <summary>When a text query matches several elements and exactly one has a Name equal to the
    /// query (ignoring case), keeps only that one. Callers apply this after the exact-AutomationId
    /// preference; several exact Names keep the existing disambiguation over all matches.</summary>
    private static List<IUIAutomationElement> PreferExactNameMatches(
        List<IUIAutomationElement> matches,
        string query)
    {
        if (matches.Count <= 1) { return matches; }
        var exactMatches = matches
            .Where(match => IsExactNameMatch(SafeGetBstr(() => match.get_CurrentName()), query))
            .Take(2)
            .ToList();
        return exactMatches.Count == 1 ? exactMatches : matches;
    }

    private static bool IsExactNameMatch(string? name, string query) =>
        string.Equals(name, query, StringComparison.OrdinalIgnoreCase);

    private static IUIAutomationElement? FindExactAutomationIdMatch(
        IEnumerable<IUIAutomationElement> matches,
        string automationId)
    {
        return matches.FirstOrDefault(match => string.Equals(
            SafeGetBstr(() => match.get_CurrentAutomationId()),
            automationId,
            StringComparison.Ordinal));
    }

    private static unsafe string? TryGetElementIdentity(IUIAutomationElement element, bool requireCurrentIdentity = false)
    {
        global::Windows.Win32.System.Com.SAFEARRAY* runtimeId = null;
        try
        {
            runtimeId = element.GetRuntimeId();
            if (runtimeId == null)
            {
                return null;
            }

            var count = (int)runtimeId->rgsabound[0].cElements;
            var data = (int*)runtimeId->pvData;
            if (count <= 0 || data is null)
            {
                return null;
            }

            var identity = new System.Text.StringBuilder(count * 12);
            for (var i = 0; i < count; i++)
            {
                identity.Append(data[i]).Append(';');
            }
            return identity.ToString();
        }
        catch (Exception ex) when (!requireCurrentIdentity && ex is COMException or InvalidCastException)
        {
            return null;
        }
        finally
        {
            if (runtimeId != null)
            {
                _ = SafeArrayDestroy(runtimeId);
            }
        }
    }

    [LibraryImport("oleaut32.dll")]
    private static unsafe partial int SafeArrayDestroy(global::Windows.Win32.System.Com.SAFEARRAY* safeArray);

    private bool ContainsElement(List<IUIAutomationElement> elements, IUIAutomationElement candidate,
        bool requireCurrentIdentity = false)
    {
        foreach (var element in elements)
        {
            try
            {
                if (s_compareElements(this, element, candidate))
                {
                    return true;
                }
            }
            catch (Exception ex) when (!requireCurrentIdentity && ex is COMException or InvalidCastException)
            {
                if (ReferenceEquals(element, candidate))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private IUIAutomationCondition? BuildCondition(UiSelector selector)
    {
        if (selector.Query is not null)
        {
            // Plain text search: substring match on Name OR AutomationId (case-insensitive)
            var nameCondition = _automation.CreatePropertyConditionEx(
                UIA_PROPERTY_ID.UIA_NamePropertyId,
                ComVariant.Create(selector.Query),
                PropertyConditionFlags.PropertyConditionFlags_MatchSubstring | PropertyConditionFlags.PropertyConditionFlags_IgnoreCase);

            var autoIdCondition = _automation.CreatePropertyConditionEx(
                UIA_PROPERTY_ID.UIA_AutomationIdPropertyId,
                ComVariant.Create(selector.Query),
                PropertyConditionFlags.PropertyConditionFlags_MatchSubstring | PropertyConditionFlags.PropertyConditionFlags_IgnoreCase);

            return _automation.CreateOrCondition(nameCondition, autoIdCondition);
        }

        return null;
    }


    /// <summary>
    /// Checks if an element supports any invokable pattern (Invoke, Toggle, SelectionItem, ExpandCollapse).
    /// </summary>
    private static bool IsInvokable(IUIAutomationElement element)
    {
        try
        {
            var obj = element.GetCurrentPattern(UIA_PATTERN_ID.UIA_InvokePatternId);
            if (obj is IUIAutomationInvokePattern) { return true; }
        }
        catch { }
        try
        {
            var obj = element.GetCurrentPattern(UIA_PATTERN_ID.UIA_TogglePatternId);
            if (obj is IUIAutomationTogglePattern) { return true; }
        }
        catch { }
        try
        {
            var obj = element.GetCurrentPattern(UIA_PATTERN_ID.UIA_SelectionItemPatternId);
            if (obj is IUIAutomationSelectionItemPattern) { return true; }
        }
        catch { }
        try
        {
            var obj = element.GetCurrentPattern(UIA_PATTERN_ID.UIA_ExpandCollapsePatternId);
            if (obj is IUIAutomationExpandCollapsePattern) { return true; }
        }
        catch { }
        return false;
    }

    /// <summary>
    /// Walks up the tree from an element to find the nearest ancestor that supports an invoke pattern.
    /// Stops at the root element to avoid walking past the target window.
    /// </summary>
    private IUIAutomationElement? FindInvokableAncestor(IUIAutomationElement element, IUIAutomationElement root)
    {
        return s_findInvokableAncestor(this, element, root);
    }

    private IUIAutomationElement? FindInvokableAncestorCore(IUIAutomationElement element, IUIAutomationElement root)
    {
        var walker = _automation.get_ControlViewWalker();
        var current = walker.GetParentElement(element);
        var maxDepth = 10; // prevent runaway walks

        while (current is not null && maxDepth-- > 0)
        {
            // Stop at the root window
            try
            {
                if (_automation.CompareElements(current, root))
                {
                    break;
                }
            }
            catch
            {
                break;
            }

            if (IsInvokable(current))
            {
                return current;
            }

            try
            {
                current = walker.GetParentElement(current);
            }
            catch
            {
                break;
            }
        }

        return null;
    }

    internal static void DeduplicateInspectedElements(List<UiElement> elements, IReadOnlyDictionary<UiElement, string> identities)
    {
        var children = new Dictionary<UiElement, List<UiElement>>();
        var roots = new List<UiElement>();
        var ancestors = new Stack<UiElement>();
        foreach (var element in elements)
        {
            if (element.Type == "---")
            {
                ancestors.Clear();
                continue;
            }
            while (ancestors.Count > 0 && ancestors.Peek().Depth >= element.Depth) { ancestors.Pop(); }
            if (ancestors.Count == 0) { roots.Add(element); }
            else { children[ancestors.Peek()].Add(element); }
            children.Add(element, []);
            ancestors.Push(element);
        }

        // Choose the shallowest captured route first: a depth-limited visit in the main
        // tree must not hide children available through a shallower popup route.
        var pending = new Queue<UiElement>(roots);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var retained = new HashSet<UiElement>();
        while (pending.TryDequeue(out var element))
        {
            if (identities.TryGetValue(element, out var identity) && !seen.Add(identity)) { continue; }
            retained.Add(element);
            foreach (var child in children[element]) { pending.Enqueue(child); }
        }

        var retainedWindows = retained.Select(element => element.WindowHandle).ToHashSet();
        elements.RemoveAll(element => element.Type == "---"
            ? !retainedWindows.Contains(element.WindowHandle)
            : !retained.Contains(element));
    }

    private bool WalkTree(IUIAutomationElement element, int maxDepth, int currentDepth, string path, List<UiElement> results, ref int nextElementId,
                          Dictionary<UiElement, string> inspectedIdentities,
                          string? parentSelector = null, List<string>? ancestorTypes = null,
                          HashSet<nint>? topLevelWindowHandles = null, nint currentWindowHandle = 0,
                          Dictionary<nint, int>? walkedWindowDepths = null, nint enclosingWindow = 0)
    {
        if (walkedWindowDepths is null)
        {
            enclosingWindow = FindEnclosingWindow(element, s_getControlViewWalker(this));
            walkedWindowDepths = new() { [enclosingWindow] = currentDepth };
        }

        // Unlike a search, inspect stops at maxDepth, so a window first reached near the limit is
        // walked again if a shorter path reaches it later. Each re-walk starts strictly shallower,
        // so cycles still end.
        var hwnd = ReadNativeWindowHandle(element);
        var startsWindow = hwnd != 0 && hwnd != enclosingWindow;
        var elementWindow = startsWindow ? hwnd : enclosingWindow;
        if (startsWindow && currentDepth > 0 && hwnd != currentWindowHandle &&
            topLevelWindowHandles?.Contains(hwnd) == true)
        {
            return true;
        }

        if (startsWindow)
        {
            if (walkedWindowDepths.TryGetValue(hwnd, out var walkedDepth) && walkedDepth <= currentDepth)
            {
                return false;
            }

            walkedWindowDepths[hwnd] = currentDepth;
        }

        // DevTools' chrome is not the app's; inspecting the pane itself (depth 0) still shows it.
        if (currentDepth > 0 && IsDevToolsChrome(element))
        {
            return true;
        }

        var uiElement = ToUiElement(element, path, ref nextElementId);
        var identity = TryGetElementIdentity(element);
        if (identity is not null) { inspectedIdentities.Add(uiElement, identity); }
        uiElement.Depth = currentDepth;
        uiElement.ParentSelector = parentSelector;
        if (ancestorTypes is { Count: > 0 })
        {
            uiElement.AncestorPath = ancestorTypes.ToArray();
        }
        results.Add(uiElement);

        if (currentDepth >= maxDepth)
        {
            // Peek for children so we can hint that the tree was truncated.
            try
            {
                var peekWalker = s_getControlViewWalker(this);
                if (peekWalker.GetFirstChildElement(element) is not null)
                {
                    uiElement.HasMoreChildren = true;
                }
            }
            catch { /* COM errors here are non-fatal — leave HasMoreChildren null */ }
            return true;
        }

        var children = ReadChildren(element);

        // Build ancestor list for children: parent's ancestors + this element's type.
        var childAncestors = ancestorTypes is null ? new List<string>(currentDepth + 1) : new List<string>(ancestorTypes);
        childAncestors.Add(uiElement.Type);
        var childParentSelector = uiElement.Selector ?? uiElement.Id;

        var childIndex = 0;
        foreach (var child in children)
        {
            var childPath = string.IsNullOrEmpty(path) ? $"/{childIndex}" : $"{path}/{childIndex}";
            var childStart = results.Count;
            var windowsBeforeChild = new Dictionary<nint, int>(walkedWindowDepths);
            try
            {
                var walked = WalkTree(
                    child,
                    maxDepth,
                    currentDepth + 1,
                    childPath,
                    results,
                    ref nextElementId,
                    inspectedIdentities,
                    childParentSelector,
                    childAncestors,
                    topLevelWindowHandles,
                    currentWindowHandle,
                    walkedWindowDepths,
                    elementWindow);
                if (!walked)
                {
                    // The rest of this sibling chain was already walked at the same or a shallower depth.
                    break;
                }
            }
            catch (COMException ex) when (ex.HResult == UiaElementNotAvailable)
            {
                // Throws if this element is gone too, so its parent leaves it out, or the inspect fails if it is
                // the element being inspected. Otherwise only the child is gone and its siblings are still listed.
                _ = element.get_CurrentControlType();
                _logger.LogDebug("Leaving out an element that disappeared during the read: {Path}", childPath);
                results.RemoveRange(childStart, results.Count - childStart);

                // A window read inside the discarded part may also be listed under a live element.
                walkedWindowDepths.Clear();
                foreach (var (window, depth) in windowsBeforeChild) { walkedWindowDepths[window] = depth; }
            }
            childIndex++;
        }

        return true;
    }

    /// <summary>
    /// Lists an element's children before any of them is read. A control removed from the UI reports no next
    /// sibling, so stepping to the next one only after the slow read would silently drop the rest.
    /// </summary>
    private List<IUIAutomationElement> ReadChildren(IUIAutomationElement element)
    {
        var walker = s_getControlViewWalker(this);
        for (var attemptsLeft = 3; ; attemptsLeft--)
        {
            var children = new List<IUIAutomationElement>();
            var child = walker.GetFirstChildElement(element);
            while (child is not null)
            {
                children.Add(child);
                try
                {
                    child = walker.GetNextSiblingElement(child);
                }
                catch
                {
                    child = null;
                }
            }

            // A child removed while listing ends the list early in the same silent way, so list again.
            if (children.Count == 0 || attemptsLeft == 1 || IsLastChild(walker, element, children[^1]))
            {
                return children;
            }
        }
    }

    private bool IsLastChild(IUIAutomationTreeWalker walker, IUIAutomationElement parent, IUIAutomationElement child)
    {
        try
        {
            var last = walker.GetLastChildElement(parent);
            return last is null || s_compareElements(this, last, child);
        }
        catch (Exception ex)
        {
            // Only a vanished element is a reason to list again; otherwise keep what the provider gave.
            return ex.HResult != UiaElementNotAvailable;
        }
    }

    private static UiElement ToUiElement(IUIAutomationElement element, string path, ref int nextElementId,
        bool requireCurrentIdentity = false)
    {
        var id = $"e{nextElementId++}";
        var rect = element.get_CurrentBoundingRectangle();
        var type = GetControlTypeName(element.get_CurrentControlType());
        var name = SafeGetBstr(() => s_getCurrentBstr(element, UIA_PROPERTY_ID.UIA_NamePropertyId), requireCurrentIdentity);
        var automationId = SafeGetBstr(() => s_getCurrentBstr(element, UIA_PROPERTY_ID.UIA_AutomationIdPropertyId), requireCurrentIdentity);

        // Try to get current value for editable elements (TextBox, ComboBox, etc.)
        string? value = null;
        bool? isEditable = null;
        IUIAutomationValuePattern? valuePattern = null;
        try
        {
            valuePattern = (IUIAutomationValuePattern)element.GetCurrentPattern(UIA_PATTERN_ID.UIA_ValuePatternId);
            var bstr = valuePattern.get_CurrentValue();
            var v = bstr.ToString();
            if (!string.IsNullOrEmpty(v))
            {
                value = v;
            }
        }
        catch { }

        // Writability is independent of reading the value: set-value doesn't need the old text.
        if (valuePattern is not null)
        {
            try
            {
                if (!(bool)valuePattern.get_CurrentIsReadOnly())
                {
                    isEditable = true;
                }
            }
            catch (COMException)
            {
                // The provider can't report writability; leave IsEditable unset like any other optional hint.
            }
        }

        // Try to get toggle state for checkboxes/toggles
        string? toggleState = null;
        try
        {
            var pattern = (IUIAutomationTogglePattern)element.GetCurrentPattern(UIA_PATTERN_ID.UIA_TogglePatternId);
            toggleState = pattern.get_CurrentToggleState() switch
            {
                global::Windows.Win32.UI.Accessibility.ToggleState.ToggleState_On => "on",
                global::Windows.Win32.UI.Accessibility.ToggleState.ToggleState_Off => "off",
                global::Windows.Win32.UI.Accessibility.ToggleState.ToggleState_Indeterminate => "indeterminate",
                _ => null
            };
        }
        catch { }

        // Try to get expand/collapse state
        string? expandState = null;
        try
        {
            var pattern = (IUIAutomationExpandCollapsePattern)element.GetCurrentPattern(UIA_PATTERN_ID.UIA_ExpandCollapsePatternId);
            var state = pattern.get_CurrentExpandCollapseState();
            if (state != global::Windows.Win32.UI.Accessibility.ExpandCollapseState.ExpandCollapseState_LeafNode)
            {
                expandState = state switch
                {
                    global::Windows.Win32.UI.Accessibility.ExpandCollapseState.ExpandCollapseState_Expanded => "expanded",
                    global::Windows.Win32.UI.Accessibility.ExpandCollapseState.ExpandCollapseState_Collapsed => "collapsed",
                    _ => null
                };
            }
        }
        catch { }

        // Generate semantic slug from RuntimeId
        string? selector = null;
        try
        {
            unsafe
            {
                var runtimeId = element.GetRuntimeId();
                selector = SlugGenerator.GenerateSlugFromSafeArray(type, automationId, name, runtimeId);
            }
        }
        catch when (!requireCurrentIdentity) { }

        // Check scroll capability
        string? scrollDir = null;
        try
        {
            var sp = (IUIAutomationScrollPattern)element.GetCurrentPattern(UIA_PATTERN_ID.UIA_ScrollPatternId);
            var v = (bool)sp.get_CurrentVerticallyScrollable();
            var h = (bool)sp.get_CurrentHorizontallyScrollable();
            if (v && h) { scrollDir = "vh"; }
            else if (v) { scrollDir = "v"; }
            else if (h) { scrollDir = "h"; }
        }
        catch { }

        // Detect any actionable UIA pattern; used by inspect --interactive to surface
        // truly clickable elements (including framework-Custom controls) instead of relying
        // on a hard-coded ControlType allowlist.
        var isInvokable = toggleState is not null
                       || expandState is not null
                       || HasPattern(element, UIA_PATTERN_ID.UIA_InvokePatternId)
                       || HasPattern(element, UIA_PATTERN_ID.UIA_SelectionItemPatternId);

        return new UiElement
        {
            Context = new UiElementContext(element),
            RequiresCurrentIdentity = requireCurrentIdentity,
            Id = id,
            Type = type,
            Name = name,
            AutomationId = automationId,
            ClassName = SafeGetBstr(() => s_getCurrentBstr(element, UIA_PROPERTY_ID.UIA_ClassNamePropertyId), requireCurrentIdentity),
            IsEnabled = element.get_CurrentIsEnabled(),
            IsOffscreen = element.get_CurrentIsOffscreen(),
            X = rect.left,
            Y = rect.top,
            Width = rect.right - rect.left,
            Height = rect.bottom - rect.top,
            Value = value,
            ToggleState = toggleState,
            ExpandState = expandState,
            ScrollDir = scrollDir,
            Selector = selector,
            IsInvokable = isInvokable,
            IsEditable = isEditable,
        };
    }

    private static nint GetTopLevelWindowHandle(IUIAutomationElement element)
    {
        try
        {
            var native = element.get_CurrentNativeWindowHandle();
            if (native.IsNull) { return 0; }

            var root = global::Windows.Win32.PInvoke.GetAncestor(
                native,
                global::Windows.Win32.UI.WindowsAndMessaging.GET_ANCESTOR_FLAGS.GA_ROOT);
            return root.IsNull ? (nint)native : (nint)root;
        }
        catch (COMException)
        {
            return 0;
        }
    }

    /// <summary>
    /// The top-level window of the target app that shows <paramref name="element"/>, or 0 when no UIA
    /// ancestor has a native window.
    /// </summary>
    private nint ResolveTopLevelWindowHandle(IUIAutomationElement element, int processId)
        => ResolveWindows(element, processId).App;

    private (nint App, nint Nearest) ResolveWindows(IUIAutomationElement element, int processId)
        => SelectAppWindow(
            EnumerateAncestorWindows(element),
            processId,
            static hwnd => (int)SystemUiQuery.s_getProcessIdForWindow(hwnd),
            static hwnd => SystemUiQuery.s_getWindowOwner(hwnd));

    private IEnumerable<nint> EnumerateAncestorWindows(IUIAutomationElement element)
    {
        IUIAutomationTreeWalker? walker = null;
        IUIAutomationElement? current = element;
        // Web pages can nest deeply, and the app's window sits above the page's own.
        var remaining = 100;
        while (current is not null && remaining-- > 0)
        {
            var hwnd = GetTopLevelWindowHandle(current);
            if (hwnd != 0) { yield return hwnd; }

            try
            {
                walker ??= s_getControlViewWalker(this);
                current = walker.GetParentElement(current);
            }
            catch (COMException)
            {
                yield break;
            }
        }
    }

    /// <summary>
    /// Picks the nearest window that belongs to <paramref name="processId"/> or is owned by one of its
    /// windows.
    /// </summary>
    /// <remarks>
    /// An app can show content that another process keeps in a separate, unowned top-level window, as
    /// a composition-hosted web view does. UIA places that content inside the app's window, which is
    /// the one on screen that shows it and takes clicks. When no window belongs to the app, this
    /// returns the nearest one so callers' target checks still refuse it.
    /// </remarks>
    internal static (nint App, nint Nearest) SelectAppWindow(
        IEnumerable<nint> windowsFromElementUp,
        int processId,
        Func<nint, int> getProcessId,
        Func<nint, nint> getOwner)
    {
        nint nearest = 0;
        foreach (var window in windowsFromElementUp)
        {
            if (nearest == 0) { nearest = window; }

            var current = window;
            for (var hop = 0; hop <= MaxPopupOwnerHops && current != 0; hop++)
            {
                if (getProcessId(current) == processId) { return (window, nearest); }
                current = getOwner(current);
            }
        }

        return (nearest, nearest);
    }

    private void SetResolvedWindowHandle(
        UiElement model,
        IUIAutomationElement element,
        int processId,
        long fallbackWindowHandle)
    {
        var (app, nearest) = ResolveWindows(element, processId);
        model.WindowHandle = app != 0 ? app : fallbackWindowHandle;
        model.KeyboardWindowHandle = nearest != app ? nearest : null;
    }

    private static bool HasPattern(IUIAutomationElement element, UIA_PATTERN_ID patternId)
    {
        try
        {
            return element.GetCurrentPattern(patternId) is not null;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Promotes unique AutomationIds to selectors. When an element's AutomationId is unique
    /// across the full UIA tree, use it directly as the selector instead of a generated slug.
    /// AutomationIds are developer-set, stable across layout changes, and more readable.
    /// </summary>
    private void PromoteUniqueAutomationIds(
        IUIAutomationElement root,
        IList<UiElement> elements,
        long mainWindowHandle = 0,
        HashSet<nint>? promotableWindowHandles = null)
    {
        // Collect AutomationIds from the inspected elements that could be promoted
        var candidateAids = new HashSet<string>();
        foreach (var el in elements)
        {
            if (el.AutomationId is not null)
            {
                candidateAids.Add(el.AutomationId);
            }
        }

        if (candidateAids.Count == 0)
        {
            return;
        }

        // Build frequency map from the FULL tree to check global uniqueness
        var aidCounts = new Dictionary<string, int>();
        try
        {
            var allElements = root.FindAll(
                TreeScope.TreeScope_Descendants,
                _automation.CreateTrueCondition());

            if (allElements is not null)
            {
                var count = allElements.get_Length();
                for (var i = 0; i < count; i++)
                {
                    try
                    {
                        var aid = SafeGetBstr(() => allElements.GetElement(i).get_CurrentAutomationId());
                        if (aid is not null && candidateAids.Contains(aid))
                        {
                            aidCounts[aid] = aidCounts.GetValueOrDefault(aid) + 1;
                        }
                    }
                    catch { }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug("AutomationId uniqueness check failed: {Message}", ex.Message);
            return;
        }

        // Promote elements with globally unique AutomationIds
        // Skip elements from other windows — the frequency map only covers the main window tree
        foreach (var el in elements)
        {
            if (el.AutomationId is not null &&
                (promotableWindowHandles is not null
                    ? el.WindowHandle is { } hwnd && promotableWindowHandles.Contains((nint)hwnd)
                    : mainWindowHandle == 0 || el.WindowHandle == mainWindowHandle) &&
                aidCounts.TryGetValue(el.AutomationId, out var count) && count == 1)
            {
                el.Selector = el.AutomationId;
            }
        }
    }

    private static global::Windows.Win32.Foundation.BSTR GetCurrentBstr(IUIAutomationElement element, UIA_PROPERTY_ID property) =>
        property switch
        {
            UIA_PROPERTY_ID.UIA_NamePropertyId => element.get_CurrentName(),
            UIA_PROPERTY_ID.UIA_AutomationIdPropertyId => element.get_CurrentAutomationId(),
            UIA_PROPERTY_ID.UIA_ClassNamePropertyId => element.get_CurrentClassName(),
            UIA_PROPERTY_ID.UIA_AcceleratorKeyPropertyId => element.get_CurrentAcceleratorKey(),
            UIA_PROPERTY_ID.UIA_AccessKeyPropertyId => element.get_CurrentAccessKey(),
            UIA_PROPERTY_ID.UIA_HelpTextPropertyId => element.get_CurrentHelpText(),
            _ => throw new ArgumentOutOfRangeException(nameof(property)),
        };

    private static unsafe string GetBstr(Func<global::Windows.Win32.Foundation.BSTR> getter)
    {
        // UIA transfers ownership of returned BSTRs. A null BSTR is an empty string,
        // not a failed property read; getter failures must reach the query's caller.
        var bstr = getter();
        try { return bstr.ToString() ?? ""; }
        finally { Marshal.FreeBSTR((nint)bstr.Value); }
    }

    private static string? SafeGetBstr(Func<global::Windows.Win32.Foundation.BSTR> getter,
        bool requireCurrentIdentity = false)
    {
        if (requireCurrentIdentity) { return GetBstr(getter); }
        try
        {
            var val = GetBstr(getter);
            return string.IsNullOrEmpty(val) ? null : val;
        }
        catch
        {
            return null;
        }
    }

    internal static string GetControlTypeName(UIA_CONTROLTYPE_ID controlType) => UiControlTypes.GetName((int)controlType);

    internal static int MapControlType(string typeName) => UiControlTypes.GetId(typeName);
}
