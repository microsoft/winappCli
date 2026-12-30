// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation;

namespace WinApp.Cli.Services.DevTools;

/// <summary>
/// Lets every <c>winapp ui</c> command take a DevTools selector for a Microsoft.UI.Reactor element
/// (<c>&lt;Counter&gt;/Button</c>, <c>key=save</c>, <c>App.cs:35</c>, <c>#incrementButton</c>, a DevTools slug, or a
/// rendered element's C# name). DevTools resolves the selector to one live element; the UI Automation element with its
/// AutomationId, or else at its rectangle on screen, becomes the target, under its own slug. Every other selector
/// passes through unchanged.
/// </summary>
internal sealed partial class DevToolsSelectorUiAutomation(IUiAutomation inner) : IUiAutomation
{
    /// <summary>
    /// Whether a <c>winapp ui</c> selector can only be a DevTools selector: a Reactor selector, a <c>#name</c> or a
    /// DevTools slug (its identity has 10 hex digits; a UI Automation slug's has 4).
    /// </summary>
    internal static bool IsDevToolsSelector(string? selector) =>
        selector?.Trim() is { Length: > 0 } text &&
        (ReactorSelector.Parse(text) is not null || IsHashName(text) || DevToolsSlug.Parse(text) is not null);

    /// <summary>
    /// Whether a selector reads like a C# variable name. <c>winapp ui</c> searches such text by name and AutomationId,
    /// so it means a Reactor element only when it is exactly one rendered Reactor element's C# name.
    /// </summary>
    internal static bool IsCSharpName(string? selector) =>
        selector?.Trim() is { Length: > 0 } text && (char.IsLetter(text[0]) || text[0] == '_') &&
        text.All(c => char.IsLetterOrDigit(c) || c == '_');

    private static bool IsHashName(string text) => text.Length > 1 && text[0] == '#' && IsCSharpName(text[1..]);

    public List<(nint Hwnd, int Pid, string Title)> FindWindowsByTitle(string titleQuery) => inner.FindWindowsByTitle(titleQuery);
    public List<(nint Hwnd, int Pid, string Title)> FindWindowsByPid(int pid) => inner.FindWindowsByPid(pid);
    public bool TryGetWindowRect(long hwnd, out PointerRect rect) => inner.TryGetWindowRect(hwnd, out rect);

    public async Task<UiElement[]> InspectAsync(UiTarget uiTarget, string? elementId, int depth, CancellationToken ct)
    {
        var (target, id) = await TranslateIdAsync(uiTarget, elementId, ct);
        return await inner.InspectAsync(target, id, depth, ct);
    }

    public async Task<UiElement[]> InspectAncestorsAsync(UiTarget uiTarget, string elementId, CancellationToken ct)
    {
        var (target, id) = await TranslateIdAsync(uiTarget, elementId, ct);
        return await inner.InspectAncestorsAsync(target, id!, ct);
    }

    public async Task<UiElement[]> SearchAsync(UiTarget uiTarget, UiSelector selector, int maxResults, CancellationToken ct)
    {
        var (translated, cutShort) = await TranslateAsync(uiTarget, selector, ct);
        var found = await inner.SearchAsync(uiTarget, translated, maxResults, ct);
        return found.Length == 0 && cutShort is not null ? throw cutShort : found;
    }

    public async Task<UiScrollableContainer[]> FindScrollableContainersAsync(UiTarget uiTarget, UiSelector? rootSelector, CancellationToken ct)
    {
        if (rootSelector is null)
        {
            return await inner.FindScrollableContainersAsync(uiTarget, null, ct);
        }

        try
        {
            var (translated, _) = await TranslateAsync(uiTarget, rootSelector, ct);
            return await inner.FindScrollableContainersAsync(uiTarget, translated, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return [];
        }
    }

    // A selector DevTools can't place in the app keeps its `winapp ui` meaning, so `ui wait-for` keeps polling for an
    // element that isn't there yet. Any DevTools failure (an ambiguous selector, an app that couldn't fully answer, an
    // element UI Automation can't find) throws tagged, so `--gone` never reports it gone.
    public Task<UiElement?> FindSingleElementAsync(UiTarget uiTarget, UiSelector selector, CancellationToken ct) =>
        FindTranslatedAsync(uiTarget, selector, translated => inner.FindSingleElementAsync(uiTarget, translated, ct), ct);

    public Task<UiElement?> FindSingleElementAsync(UiTarget uiTarget, UiSelector selector, bool requireUnique, CancellationToken ct) =>
        FindTranslatedAsync(uiTarget, selector, translated => inner.FindSingleElementAsync(uiTarget, translated, requireUnique, ct), ct);

    /// <summary>
    /// The element for <c>ui wait-for --gone</c>, or null when it is gone. Elsewhere, a C# name that several elements have
    /// only means text; here those elements are still on screen, so they are listed when no text matches. With
    /// <c>--root</c> the name keeps meaning text, because the elements that have it may be outside the root.
    /// </summary>
    public Task<UiElement?> FindUnlessGoneAsync(UiTarget uiTarget, UiSelector selector, CancellationToken ct) =>
        FindTranslatedAsync(uiTarget, selector, translated => inner.FindSingleElementAsync(uiTarget, translated, ct), ct, gone: true);

    private async Task<UiElement?> FindTranslatedAsync(UiTarget target, UiSelector selector, Func<UiSelector, Task<UiElement?>> find, CancellationToken ct, bool gone = false)
    {
        UiSelector translated;
        try
        {
            (translated, var cutShort) = await TranslateAsync(target, selector, ct, gone);
            if (cutShort is not null)
            {
                if (await find(translated) is { } found)
                {
                    return found;
                }
                if (gone && cutShort.Data[SharedHandlesKey] is string[] handles && selector is { Root: null } and not { ControlType: null, ClassName: null })
                {
                    return await FindOnlyMatchAsync(target, translated, handles, find, cutShort, ct) ?? await find(translated);
                }
                // The list takes seconds, so the text may be back by the time it rules the name out.
                return gone && NoElementIsNamed(target, selector, ct) ? await find(translated) : throw cutShort;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException && !IsDevToolsFailure(ex))
        {
            // DevTools found the element but could not hand it to UI Automation, or could not search the whole app and
            // the text search failed too (several matches, say): not a sign it is gone.
            ex.Data[DevToolsKey] = true;
            throw;
        }
        return await find(translated);
    }

    /// <summary>
    /// The only one of the elements that share a C# name that has the selector's <c>--type</c> and <c>--class-name</c>;
    /// null when none has. Throws <paramref name="shared"/> when several have, or when one can't be found in UI
    /// Automation, which is what knows its type.
    /// </summary>
    private async Task<UiElement?> FindOnlyMatchAsync(UiTarget target, UiSelector selector, string[] handles,
        Func<UiSelector, Task<UiElement?>> find, Exception shared, CancellationToken ct)
    {
        UiElement? only = null;
        foreach (var handle in handles)
        {
            Resolved? placed;
            try
            {
                placed = await ResolveSlugAsync(target, handle, csharpNameOnly: false, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw shared;
            }
            if (await find(Selecting(selector, placed ?? throw shared)) is { } match)
            {
                only = only is null ? match : throw shared;
            }
        }
        return only;
    }

    // UI Automation shows a unique AutomationId as the selector (`inc`); it is searched, not read as a slug.
    private static UiSelector Selecting(UiSelector selector, Resolved resolved) => resolved.AutomationId
        ? selector with { Query = resolved.Slug, Slug = null }
        : selector with { Query = null, Slug = resolved.Slug };

    internal const string IncompleteKey = "winapp.devtools.incomplete";
    internal const string DevToolsKey = "winapp.devtools.selector";
    private const string CutShortKey = "winapp.devtools.cut-short";
    private const string NameInDoubtKey = "winapp.devtools.name-in-doubt";
    private const string SharedHandlesKey = "winapp.devtools.shared-handles";

    /// <summary>Whether DevTools could not see every window, so it cannot say whether or which element matches.</summary>
    internal static bool IsIncomplete(Exception ex) => ex.Data.Contains(IncompleteKey);

    /// <summary>Whether DevTools resolved the selector and failed for a reason of its own (ambiguous, unreadable).</summary>
    internal static bool IsDevToolsFailure(Exception ex) => ex.Data.Contains(DevToolsKey) || ex.Data.Contains(IncompleteKey);

    /// <summary>
    /// Whether the full list of Reactor elements has none whose C# name is the selector's word or its root's; either may
    /// be why no text matched. The list takes seconds in a very large app, so only <c>ui wait-for --gone</c> asks for it.
    /// </summary>
    private static bool NoElementIsNamed(UiTarget target, UiSelector selector, CancellationToken ct) =>
        TapFor(target).RequestReactorDescribe(ct) is { Ok: true } described &&
        ReactorDescription.Parse(described.ResultJson) is { IsReactor: true, Complete: true, Truncated: false } reactor &&
        !reactor.ByHandle.Values.Any(node => node.Name is { } name &&
            (CSharpNameIn(selector.Query) == name || CSharpNameIn(selector.Root?.Query) == name));

    private static string? CSharpNameIn(string? text) => text?.Trim() is { } trimmed && IsHashName(trimmed) ? trimmed[1..] : text?.Trim();

    private static VisualTreeTap TapFor(UiTarget target) =>
        new(unchecked((uint)target.ProcessId), window: target.IsExplicitWindow && target.WindowHandle != 0 ? target.WindowHandle : null);

    public bool IsSameElement(UiElement selected, UiElement current, CancellationToken ct) => inner.IsSameElement(selected, current, ct);

    public Task<Dictionary<string, object?>> GetPropertiesAsync(UiTarget uiTarget, UiElement element, string? propertyName, CancellationToken ct) =>
        inner.GetPropertiesAsync(uiTarget, element, propertyName, ct);

    public async Task<(byte[] Pixels, int Width, int Height)> ScreenshotAsync(UiTarget uiTarget, string? elementId, bool captureScreen, bool focus, CancellationToken ct)
    {
        var (target, id) = await TranslateIdAsync(uiTarget, elementId, ct);
        return await inner.ScreenshotAsync(target, id, captureScreen, focus, ct);
    }

    public Task<string> InvokeAsync(UiTarget uiTarget, UiElement element, CancellationToken ct) => inner.InvokeAsync(uiTarget, element, ct);
    public Task<UiInvokeActionResult> InvokeAsync(UiTarget uiTarget, UiElement element, UiInvokeAction action, CancellationToken ct) =>
        inner.InvokeAsync(uiTarget, element, action, ct);
    public Task SetValueAsync(UiTarget uiTarget, UiElement element, string text, CancellationToken ct) => inner.SetValueAsync(uiTarget, element, text, ct);
    public Task FocusAsync(UiTarget uiTarget, UiElement element, CancellationToken ct) => inner.FocusAsync(uiTarget, element, ct);
    public Task ScrollIntoViewAsync(UiTarget uiTarget, UiElement element, CancellationToken ct) => inner.ScrollIntoViewAsync(uiTarget, element, ct);
    public Task ScrollContainerAsync(UiTarget uiTarget, UiElement element, string? direction, string? destination, CancellationToken ct) =>
        inner.ScrollContainerAsync(uiTarget, element, direction, destination, ct);
    public Task<UiElement?> GetFocusedElementAsync(UiTarget uiTarget, CancellationToken ct) => inner.GetFocusedElementAsync(uiTarget, ct);
    public Task<string?> GetTextAsync(UiTarget uiTarget, UiElement element, CancellationToken ct) => inner.GetTextAsync(uiTarget, element, ct);
    public bool TryResolveRootWindow(UiTarget target, out nint hwnd, out string? title) => inner.TryResolveRootWindow(target, out hwnd, out title);
    public nint ResolveElementTopLevelWindow(UiTarget target, UiElement element) => inner.ResolveElementTopLevelWindow(target, element);
    public PointerRect GetVisibleWindowBounds(nint hwnd, PointerRect fallback) => inner.GetVisibleWindowBounds(hwnd, fallback);

    /// <summary>
    /// The selector UI Automation should search for. <c>CutShort</c> is set when the app is too large for DevTools to
    /// search for a C# name, so the text keeps its <c>winapp ui</c> meaning: a UI Automation match is an answer, but no
    /// match must throw <c>CutShort</c> rather than say the element isn't there. With <paramref name="gone"/>, a search
    /// that timed out and a name that several elements have are reported the same way.
    /// </summary>
    private async Task<(UiSelector Selector, Exception? CutShort)> TranslateAsync(UiTarget target, UiSelector selector, CancellationToken ct, bool gone = false, bool isRoot = false)
    {
        UiSelector? root = null;
        Exception? cutShort = null;
        if (selector.Root is { } r)
        {
            (root, cutShort) = await TranslateAsync(target, r, ct, gone, isRoot: true);
        }
        Resolved? translated = null;
        try
        {
            translated = selector.Query is { } query ? await TranslateTextAsync(target, query, ct, refuseShared: gone && !isRoot && root is null) : null;
        }
        catch (Exception ex) when (ex.Data.Contains(gone ? NameInDoubtKey : CutShortKey))
        {
            cutShort = ex;
        }
        var rooted = root == selector.Root ? selector : selector with { Root = root };
        return (translated is { } resolved ? Selecting(rooted, resolved) : rooted, cutShort);
    }

    /// <summary>
    /// The element id <c>winapp ui</c> should use, and the window to look in: the one DevTools found the element in,
    /// unless the command named a window.
    /// </summary>
    private async Task<(UiTarget Target, string? ElementId)> TranslateIdAsync(UiTarget target, string? elementId, CancellationToken ct)
    {
        Resolved? translated = null;
        try
        {
            translated = elementId is null ? null : await TranslateTextAsync(target, elementId, ct);
        }
        catch (InvalidOperationException ex) when (ex.Data.Contains(CutShortKey))
        {
            // Inspect and screenshot look for text in the target window only, and use the whole window when it isn't
            // there, so check that window first.
            var window = new UiTarget
            {
                ProcessId = target.ProcessId,
                ProcessName = target.ProcessName,
                WindowHandle = target.WindowHandle,
                IsExplicitWindow = true,
            };
            if ((await inner.SearchAsync(window, new UiSelector { Query = elementId }, 1, ct)).Length == 0)
            {
                throw;
            }
        }
        if (translated is not { } resolved)
        {
            return (target, elementId);
        }
        return target.IsExplicitWindow || resolved.Window == 0 || resolved.Window == target.WindowHandle
            ? (target, resolved.Slug)
            : (new UiTarget
            {
                ProcessId = target.ProcessId,
                ProcessName = target.ProcessName,
                WindowHandle = resolved.Window,
                IsExplicitWindow = true,
            }, resolved.Slug);
    }

    /// <summary>
    /// The UI Automation selector of a DevTools element (its slug, or its AutomationId when UI Automation shows that
    /// instead), and the window UI Automation found it in.
    /// </summary>
    private readonly record struct Resolved(string Slug, nint Window, bool AutomationId = false)
    {
        public static Resolved Of(UiElement element, nint window) =>
            new(element.Selector!, window, !string.IsNullOrEmpty(element.AutomationId) && element.Selector == element.AutomationId);
    }

    // `#name` names a Reactor element's C# variable only: in a XAML app it keeps its `winapp ui` meaning (text), rather
    // than also matching an x:Name or AutomationId, which plain `winapp ui` already searches without the `#`.
    private async Task<Resolved?> TranslateTextAsync(UiTarget target, string text, CancellationToken ct, bool refuseShared = false) =>
        text.Trim() is var trimmed && IsHashName(trimmed) ? await ResolveSlugAsync(target, trimmed[1..], csharpNameOnly: true, ct, refuseShared: true)
        : IsDevToolsSelector(trimmed) ? await ResolveSlugAsync(target, trimmed, csharpNameOnly: false, ct)
        : IsCSharpName(trimmed) ? await ResolveSlugAsync(target, trimmed, csharpNameOnly: true, ct, refuseShared)
        : null;

    /// <summary>
    /// The UI Automation slug of the element a DevTools selector names; null when the app has no DevTools attached, so
    /// the text means what it always meant to <c>winapp ui</c> (a name or AutomationId search). With
    /// <paramref name="csharpNameOnly"/>, the text is a Reactor element's C# name only when one rendered element has
    /// it, and otherwise also keeps its <c>winapp ui</c> meaning.
    /// </summary>
    private async Task<Resolved?> ResolveSlugAsync(UiTarget target, string selector, bool csharpNameOnly, CancellationToken ct, bool refuseShared = false)
    {
        var tap = TapFor(target);
        if (!File.Exists(@"\\.\pipe\" + DevToolsPipeDiscovery.PipeNameFor(target.ProcessId)) || tap.Hello(cancellationToken: ct) is not { Ok: true } hello)
        {
            return null;
        }
        string handle;
        if (csharpNameOnly)
        {
            if (ResolveCSharpName(tap, selector, ReactorPresent(hello), refuseShared, ct) is not { } named)
            {
                return null;
            }
            handle = named;
        }
        else
        {
            var resolved = DevToolsSelector.Resolve(tap, selector, ct);
            if (!resolved.Ok)
            {
                // As without DevTools, the text keeps its `winapp ui` meaning (a name or AutomationId search) when
                // DevTools looked at the whole app and found no such element, or the app has no Reactor elements.
                if (resolved.Absent || resolved.RemoteError?.Token == ReactorDescription.AbsentToken)
                {
                    return null;
                }
                // A request that failed says nothing about whether the element is there.
                var incomplete = resolved.Incomplete || resolved.RemoteError is not null;
                var message = resolved.RemoteError is { } remote ? $"DevTools could not look up '{selector}': {remote.Message}"
                    : resolved.Error ?? $"'{selector}' matched no element.";
                Exception failure = resolved.Candidates.Length > 0
                    ? Ambiguous(message, resolved.Candidates)
                    : incomplete ? new InvalidOperationException(message)
                    : new UiElementNotFoundException(selector);
                failure.Data[incomplete ? IncompleteKey : DevToolsKey] = true;
                throw failure;
            }
            // One match from a search that could not see every window may not be the element the selector means.
            if (resolved.Warning is not null)
            {
                var uncertain = new InvalidOperationException(resolved.Warning +
                    " Run the command again, or pass the element's slug from `winapp ui search` or `winapp devtools inspect`.");
                uncertain.Data[IncompleteKey] = true;
                throw uncertain;
            }
            handle = resolved.Handle!;
        }

        var bounds = ReadBounds(tap, handle, ct)
            ?? throw new InvalidOperationException($"DevTools found '{selector}' but could not read where it is on screen.");
        var props = DevToolsPropertyRow.Parse(tap.RequestProperties(handle, ct).ResultJson);
        var automationId = NonEmpty(DevToolsPropertyRow.Find(props, "AutomationProperties.AutomationId")?.Value);
        var name = UiAutomationName(props);

        var windows = new List<nint>();
        if (target.WindowHandle != 0)
        {
            windows.Add((nint)target.WindowHandle);
        }
        windows.AddRange(inner.FindWindowsByPid(target.ProcessId).Select(w => w.Hwnd).Where(h => !windows.Contains(h)));

        // The AutomationId is the element's identity in both trees, so try it first; geometry decides otherwise.
        foreach (var query in new[] { automationId, name, null }.Distinct())
        {
            var perWindow = new List<(nint Hwnd, UiElement[] Elements, (double X, double Y, double W, double H)? Expected)>();
            foreach (var hwnd in windows)
            {
                var windowTarget = new UiTarget
                {
                    ProcessId = target.ProcessId,
                    ProcessName = target.ProcessName,
                    WindowHandle = hwnd,
                    IsExplicitWindow = true,
                };
                var found = query is not null
                    ? await inner.SearchAsync(windowTarget, new UiSelector { Query = query }, 64, ct)
                    : Flatten(await inner.InspectAsync(windowTarget, null, 64, ct)).ToArray();
                // The engine reports the element's rectangle in physical screen pixels, which is what UI Automation
                // uses whatever the app's DPI awareness, and wherever its XAML island sits in the window.
                perWindow.Add((hwnd, found, bounds.Screen ?? ScreenRect(hwnd, bounds.Local)));
            }
            var all = perWindow.SelectMany(w => w.Elements).Where(e => e.Selector is not null)
                .DistinctBy(e => e.Selector, StringComparer.Ordinal).ToList();
            if (Match(all, automationId, null, null) is { Selector: not null } identified)
            {
                return Resolved.Of(identified, perWindow.First(w => w.Elements.Contains(identified)).Hwnd);
            }
            var shown = perWindow.Select(window => (window.Hwnd, Match: Match(window.Elements, automationId, name, window.Expected)))
                .FirstOrDefault(window => window.Match?.Selector is not null);
            if (shown.Match is { } match)
            {
                return Resolved.Of(match, shown.Hwnd);
            }
        }
        throw new UiElementNotFoundException(selector);
    }

    private static string? NonEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    /// <summary>Whether <c>DevTools.negotiate</c> says the app uses Microsoft.UI.Reactor (<c>reactor.present</c>).</summary>
    private static bool ReactorPresent(DevToolsProtocolResponse hello)
    {
        using var doc = hello.TryParseResult();
        return doc?.RootElement is { ValueKind: JsonValueKind.Object } root &&
            root.TryGetProperty("reactor", out var reactor) && reactor.ValueKind == JsonValueKind.Object &&
            reactor.TryGetProperty("present", out var present) && present.ValueKind == JsonValueKind.True;
    }

    /// <summary>
    /// The name UI Automation gives the element: its <c>AutomationProperties.Name</c>, or else the <c>Label</c> of a
    /// command (<c>AppBarButton</c>) or the <c>Text</c> of a menu item or text, which those controls take their name from.
    /// A command in a collapsed CommandBar is clipped, so UI Automation's rectangle is smaller than the element's and
    /// only its name can match it.
    /// </summary>
    internal static string? UiAutomationName(IReadOnlyList<DevToolsPropertyRow>? props) =>
        NonEmpty(DevToolsPropertyRow.Find(props, "AutomationProperties.Name")?.Value)
        ?? NonEmpty(DevToolsPropertyRow.Find(props, "Label")?.Value)
        ?? NonEmpty(DevToolsPropertyRow.Find(props, "Text")?.Value);

    /// <summary>
    /// The one rendered Reactor element whose C# variable is <paramref name="name"/>; null when none is, or several
    /// are, so the text keeps its <c>winapp ui</c> meaning (<c>winapp ui search button</c> lists them all). A
    /// <c>#name</c>, or a name for <c>--gone</c>, that several elements have is ambiguous instead
    /// (<paramref name="refuseShared"/>). When the app uses Reactor, a search that failed or that the node limit cut short is refused rather than read as "no such
    /// element": a C# name is never a UI Automation name, so searching it as text would report a visible element gone.
    /// The node limit cuts every search of a large app short, so that refusal is marked (<see cref="CutShortKey"/>) for
    /// the caller to use only when a text search finds nothing either. <see cref="NameInDoubtKey"/> marks the
    /// failures <c>--gone</c> treats that way.
    /// </summary>
    private static string? ResolveCSharpName(VisualTreeTap tap, string name, bool reactorPresent, bool refuseShared, CancellationToken ct)
    {
        var (result, error) = DevToolsSelector.Find(tap, name, appAuthoredOnly: false, ct);
        var named = result?.Matches.Where(m => m.IsReactor && string.Equals(m.ReactorName, name, StringComparison.Ordinal)).ToArray() ?? [];
        if (error is not null || result is null || (result.Truncated && named.Length == 0))
        {
            if (!reactorPresent)
            {
                return null;
            }
            var incomplete = new InvalidOperationException(error is not null
                ? $"DevTools could not search this app for an element named '{name}': {error.Message.TrimEnd('.')}. Run the command again."
                : $"No element matched, but DevTools could not check every element of this app for the C# name '{name}'. " +
                    $"Instead of '{name}', pass a selector from `winapp ui inspect` or `winapp ui search <its text> --type <its type>`.");
            incomplete.Data[IncompleteKey] = true;
            if (error is null)
            {
                incomplete.Data[CutShortKey] = true;
            }
            if (error is null || error.Token == "no-response")
            {
                incomplete.Data[NameInDoubtKey] = true;
            }
            throw incomplete;
        }
        if (named.Length > 1 && refuseShared)
        {
            var ambiguous = Ambiguous($"{named.Length} rendered Reactor elements are named '{name}'. Pass one of their slugs:", named);
            ambiguous.Data[DevToolsKey] = true;
            ambiguous.Data[NameInDoubtKey] = true;
            if (!result.Truncated)
            {
                ambiguous.Data[SharedHandlesKey] = named.Select(m => m.Handle).ToArray();
            }
            throw ambiguous;
        }
        if (named.Length != 1)
        {
            return null;
        }
        if (result.Truncated)
        {
            var incomplete = new InvalidOperationException(
                $"One element is named '{name}', but DevTools could not check every element of this app, so another may be. " +
                "Pass the element's slug from `winapp ui search` or `winapp devtools inspect`.");
            incomplete.Data[IncompleteKey] = true;
            throw incomplete;
        }
        return named[0].Handle;
    }

    private static UiAmbiguousSelectorException Ambiguous(string message, IEnumerable<DevToolsSelector.VisualTreeMatch> candidates)
    {
        var lines = string.Join(Environment.NewLine, candidates.Select(c =>
            $"  [{c.Selector}] {c.Label ?? c.ShortType}{(c.Detail is null ? "" : " " + c.Detail)}"));
        return new UiAmbiguousSelectorException(lines.Length > 0 ? message + Environment.NewLine + lines : message);
    }

    /// <summary>
    /// The UI Automation element DevTools' element is: the only one with its AutomationId; else the one whose bounds
    /// match its rectangle on screen; else, when it is scrolled out of view (UI Automation then reports no rectangle,
    /// or only the part still shown), the only such element with its name.
    /// </summary>
    internal static UiElement? Match(IReadOnlyList<UiElement> candidates, string? automationId, string? name,
        (double X, double Y, double W, double H)? expected)
    {
        if (automationId is not null)
        {
            var byId = candidates.Where(c => string.Equals(c.AutomationId, automationId, StringComparison.Ordinal)).ToList();
            if (byId.Count == 1)
            {
                return byId[0];
            }
            if (byId.Count > 1)
            {
                return expected is { } among ? Closest(byId, among) : null;
            }
        }
        if (expected is not { } rect)
        {
            return null;
        }
        if (Closest(candidates, rect) is { } at)
        {
            return at;
        }
        if (name is null)
        {
            return null;
        }
        var hidden = candidates.Where(c => string.Equals(c.Name, name, StringComparison.Ordinal) &&
            (c.Width <= 0 || c.Height <= 0 || Inside(c, rect, Tolerance(rect)))).ToList();
        if (hidden.Count == 1)
        {
            return hidden[0];
        }
        // A control and the text inside it can share a name (a menu item and its label): when both are on screen, the
        // control is the one whose rectangle is nearest the element's. Off screen there is nothing to tell them apart.
        if (hidden.Count == 0 || hidden.Any(c => c.Width <= 0 || c.Height <= 0))
        {
            return null;
        }
        var ranked = hidden.Select(c => (Element: c, Distance: Math.Abs(c.X - rect.X) + Math.Abs(c.Y - rect.Y) +
            Math.Abs(c.Width - rect.W) + Math.Abs(c.Height - rect.H))).OrderBy(c => c.Distance).ToList();
        return ranked[0].Distance < ranked[1].Distance ? ranked[0].Element : null;
    }

    private static double Tolerance((double X, double Y, double W, double H) rect) => Math.Max(3, Math.Min(rect.W, rect.H) * 0.1);

    private static bool Inside(UiElement element, (double X, double Y, double W, double H) rect, double tolerance) =>
        element.X >= rect.X - tolerance && element.Y >= rect.Y - tolerance &&
        element.X + element.Width <= rect.X + rect.W + tolerance && element.Y + element.Height <= rect.Y + rect.H + tolerance;

    /// <summary>The candidate whose bounds match the expected screen rectangle within a few pixels.</summary>
    internal static UiElement? Closest(IEnumerable<UiElement> candidates, (double X, double Y, double W, double H) expected)
    {
        var tolerance = Tolerance(expected);
        return candidates
            .Select(c => (Element: c, Distance: Math.Abs(c.X - expected.X) + Math.Abs(c.Y - expected.Y) +
                Math.Abs(c.Width - expected.W) + Math.Abs(c.Height - expected.H)))
            .Where(c => Math.Abs(c.Element.X - expected.X) <= tolerance && Math.Abs(c.Element.Y - expected.Y) <= tolerance &&
                Math.Abs(c.Element.Width - expected.W) <= tolerance && Math.Abs(c.Element.Height - expected.H) <= tolerance)
            .OrderBy(c => c.Distance)
            .Select(c => c.Element)
            .FirstOrDefault();
    }

    private static IEnumerable<UiElement> Flatten(IEnumerable<UiElement> elements)
    {
        foreach (var element in elements)
        {
            yield return element;
            foreach (var child in Flatten(element.Children ?? []))
            {
                yield return child;
            }
        }
    }

    /// <summary>
    /// Where DevTools says the element is: its offset and size in device-independent pixels relative to its XAML root,
    /// and, when the engine reports it, its rectangle in physical screen pixels.
    /// </summary>
    internal readonly record struct ElementBounds((double X, double Y, double W, double H) Local, (double X, double Y, double W, double H)? Screen);

    internal static ElementBounds? ReadBounds(VisualTreeTap tap, string handle, CancellationToken ct)
    {
        using var doc = tap.RequestLayout(handle, ct).TryParseResult();
        // UI Automation reports the arranged (render) box; a TextBlock's actual text box can be smaller.
        if (doc?.RootElement is not { ValueKind: JsonValueKind.Object } root || !root.TryGetProperty("offset", out var offset) ||
            !(root.TryGetProperty("render", out var size) || root.TryGetProperty("actual", out size)))
        {
            return null;
        }
        (double, double, double, double)? screen = root.TryGetProperty("screen", out var s) && s.ValueKind == JsonValueKind.Object
            ? (s.GetProperty("x").GetDouble(), s.GetProperty("y").GetDouble(), s.GetProperty("w").GetDouble(), s.GetProperty("h").GetDouble())
            : null;
        return new ElementBounds((offset.GetProperty("x").GetDouble(), offset.GetProperty("y").GetDouble(),
            size.GetProperty("w").GetDouble(), size.GetProperty("h").GetDouble()), screen);
    }

    private static (double X, double Y, double W, double H)? ScreenRect(nint hwnd, (double X, double Y, double W, double H) bounds)
    {
        // This process is per-monitor aware, so the origin is in physical pixels like UI Automation's bounds.
        var origin = new POINT();
        if (!ClientToScreen(hwnd, ref origin))
        {
            return null;
        }
        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        return monitor != 0 && GetDpiForMonitor(monitor, MonitorDpiEffective, out var dpi, out _) == 0
            ? ScreenRect((origin.X, origin.Y), dpi, bounds)
            : null;
    }

    /// <summary>
    /// A rectangle in a window's XAML DIPs, in physical screen pixels. A physical pixel per DIP is the monitor's scale
    /// whatever the app's DPI awareness: a DPI-unaware window reports 96 DPI and renders at scale 1, and Windows
    /// stretches it to the monitor's scale. So the window's own DPI must not be used here.
    /// </summary>
    internal static (double X, double Y, double W, double H) ScreenRect((int X, int Y) clientOrigin, uint monitorDpi,
        (double X, double Y, double W, double H) bounds)
    {
        var scale = monitorDpi == 0 ? 1.0 : monitorDpi / 96.0;
        return (clientOrigin.X + bounds.X * scale, clientOrigin.Y + bounds.Y * scale, bounds.W * scale, bounds.H * scale);
    }

    private const uint MonitorDefaultToNearest = 2;
    private const int MonitorDpiEffective = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ClientToScreen(nint hwnd, ref POINT point);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromWindow(nint hwnd, uint flags);

    [LibraryImport("shcore.dll")]
    private static partial int GetDpiForMonitor(nint monitor, int dpiType, out uint dpiX, out uint dpiY);
}
