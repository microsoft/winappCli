// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Runtime.InteropServices;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Accessibility;

namespace Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation.Tests;

public partial class RealUiAutomationTests
{
    [TestMethod]
    [DataRow("zzznotthere", 0)]
    [DataRow("SendButton", 1)]
    public async Task SearchAsync_ControlViewCycleThroughWebView2_Terminates(string query, int expected)
    {
        var tree = FakeControlView.WebView2Cycle();
        var svc = NewService();

        // Without cycle protection the walk never ends; the deadline turns that into a failure.
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var results = await svc.SearchAsync(tree.Target, new UiSelector { Query = query }, 50, deadline.Token);

        Assert.HasCount(expected, results);
        tree.AssertEachElementExpandedOnce();
    }

    [TestMethod]
    public async Task FindSingleElementAsync_RequireUnique_ControlViewCycleThroughWebView2_Terminates()
    {
        var tree = FakeControlView.WebView2Cycle();
        var svc = NewService();

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var result = await svc.FindSingleElementAsync(
            tree.Target, new UiSelector { Query = "zzznotthere" }, requireUnique: true, deadline.Token);

        Assert.IsNull(result);
        tree.AssertEachElementExpandedOnce();
    }

    [TestMethod]
    public async Task InspectAsync_ControlViewCycleThroughWebView2_ListsEachElementOnce()
    {
        var tree = FakeControlView.WebView2Cycle();
        var svc = NewService();

        var elements = await svc.InspectAsync(tree.Target, null, 40, CancellationToken.None);

        Assert.AreSequenceEqual(
            tree.AutomationIds,
            elements.Select(element => element.AutomationId).ToArray(),
            SequenceOrder.InAnyOrder);
    }

    [TestMethod]
    public async Task SearchAsync_WindowlessRoot_KeepsSiblingsThatReportTheHostWindow()
    {
        // A scoped walk starts at a windowless pane whose two controls report the host window's handle.
        var tree = new FakeControlView();
        var window = tree.Element("window", 0x100);
        var pane = tree.Element("pane", 0);
        var first = tree.Element("match-first", 0x100);
        var second = tree.Element("match-second", 0x100);
        tree.Link(window, pane);
        tree.Link(pane, first, second);
        tree.Install(pane);
        var svc = NewService();

        var results = await svc.SearchAsync(tree.Target, new UiSelector { Query = "match" }, 50, CancellationToken.None);

        Assert.AreEqual(
            "match-first,match-second",
            string.Join(",", results.Select(result => result.AutomationId).Order()));
    }

    [TestMethod]
    public async Task InspectAsync_WindowFirstReachedAtDepthLimit_ExpandsThroughShorterPath()
    {
        // The browser window is reached at depth 3 through a pane chain, and later at depth 1.
        var tree = new FakeControlView();
        var window = tree.Element("window", 0x100);
        var outer = tree.Element("outer", 0);
        var inner = tree.Element("inner", 0);
        var browser = tree.Element("browser", 0x300);
        var page = tree.Element("page", 0);
        tree.Link(window, outer, browser);
        tree.Link(outer, inner);
        tree.Link(inner, browser);
        tree.Link(browser, page);
        tree.Install(window);
        var svc = NewService();

        var elements = await svc.InspectAsync(tree.Target, null, 3, CancellationToken.None);

        var expanded = elements.Single(element => element.AutomationId == "page");
        Assert.AreEqual(2, expanded.Depth);
    }

    [TestMethod]
    [DataRow("get_CurrentBoundingRectangle", true, "window,first,last", DisplayName = "Gone before it is read")]
    [DataRow("get_CurrentIsEnabled", true, "window,first,last", DisplayName = "Gone partway through its properties")]
    [DataRow("GetFirstChildElement", true, "window,first,last", DisplayName = "Gone before its children are read")]
    [DataRow("get_CurrentIsEnabled", false, "window,first,removed,last", DisplayName = "Removed but still readable")]
    public async Task InspectAsync_ControlRemovedDuringRead_KeepsItsSiblings(string removedAt, bool unavailable, string expected)
    {
        var tree = new FakeControlView();
        var window = tree.Element("window", 0x100);
        var first = tree.Element("first", 0);
        var removed = tree.Element("removed", 0);
        var last = tree.Element("last", 0);
        tree.Link(window, first, removed, last);
        tree.RemoveDuring(removed, removedAt, unavailable);
        tree.Install(window);
        var svc = NewService();

        var elements = await svc.InspectAsync(tree.Target, null, 3, CancellationToken.None);

        Assert.AreEqual(expected, string.Join(",", elements.Select(element => element.AutomationId)));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task InspectAsync_ControlRemovedWhileListingChildren_ListsThemAgain(bool unavailable)
    {
        var tree = new FakeControlView();
        var window = tree.Element("window", 0x100);
        var first = tree.Element("first", 0);
        var removed = tree.Element("removed", 0);
        var last = tree.Element("last", 0);
        tree.Link(window, first, removed, last);
        tree.RemoveDuring(removed, "GetNextSiblingElement", unavailable);
        tree.Install(window);
        var svc = NewService();

        var elements = await svc.InspectAsync(tree.Target, null, 3, CancellationToken.None);

        Assert.AreEqual("window,first,last", string.Join(",", elements.Select(element => element.AutomationId)));
    }

    [TestMethod]
    public async Task InspectAsync_PanelRemovedWhileItsChildrenAreRead_LeavesOutThePanel()
    {
        var tree = new FakeControlView();
        var window = tree.Element("window", 0x100);
        var panel = tree.Element("panel", 0);
        var first = tree.Element("first", 0);
        var second = tree.Element("second", 0);
        var last = tree.Element("last", 0);
        tree.Link(window, panel, last);
        tree.Link(panel, first, second);
        tree.RemoveDuring(second, "get_CurrentBoundingRectangle", unavailable: true, panel, first);
        tree.Install(window);
        var svc = NewService();

        var elements = await svc.InspectAsync(tree.Target, null, 3, CancellationToken.None);

        Assert.AreEqual("window,last", string.Join(",", elements.Select(element => element.AutomationId)));
    }

    [TestMethod]
    public async Task InspectAsync_RemovedPanelSharedAWindow_ListsTheWindowUnderTheOtherPanel()
    {
        var tree = new FakeControlView();
        var window = tree.Element("window", 0x100);
        var closing = tree.Element("closing", 0);
        var live = tree.Element("live", 0);
        var browser = tree.Element("browser", 0x300);
        var page = tree.Element("page", 0);
        var button = tree.Element("button", 0);
        tree.Link(window, closing, live);
        tree.Link(closing, browser, button);
        tree.Link(live, browser);
        tree.Link(browser, page);
        tree.RemoveDuring(button, "get_CurrentBoundingRectangle", unavailable: true, closing);
        tree.Install(window);
        var svc = NewService();

        var elements = await svc.InspectAsync(tree.Target, null, 4, CancellationToken.None);

        Assert.AreEqual("window,live,browser,page", string.Join(",", elements.Select(element => element.AutomationId)));
    }

    [TestMethod]
    public async Task InspectAsync_InspectedElementRemovedWhileItsChildrenAreRead_Throws()
    {
        var tree = new FakeControlView();
        var window = tree.Element("window", 0x100);
        var child = tree.Element("child", 0);
        tree.Link(window, child);
        tree.RemoveDuring(child, "get_CurrentBoundingRectangle", unavailable: true, window);
        tree.Install(window);
        var svc = NewService();

        await Assert.ThrowsExactlyAsync<COMException>(
            () => svc.InspectAsync(tree.Target, null, 3, CancellationToken.None));
    }

    /// <summary>
    /// A synthetic Control View. Navigation depends only on the element, as in UIA, so one element
    /// can be listed under more than one parent.
    /// </summary>
    private sealed class FakeControlView
    {
        private readonly Dictionary<IUIAutomationElement, IUIAutomationElement> _firstChild = [];
        private readonly Dictionary<IUIAutomationElement, IUIAutomationElement> _nextSibling = [];
        private readonly Dictionary<IUIAutomationElement, IUIAutomationElement> _lastChild = [];
        private readonly Dictionary<IUIAutomationElement, IUIAutomationElement> _parent = [];
        private readonly Dictionary<IUIAutomationElement, int> _expansions = [];
        private readonly List<(string AutomationId, IUIAutomationElement Element)> _elements = [];
        private readonly HashSet<IUIAutomationElement> _removed = [];
        private (IUIAutomationElement Trigger, string Member, bool Unavailable, IUIAutomationElement[] Elements)? _removal;
        private IUIAutomationElement? _root;

        public UiTarget Target { get; } = new()
        {
            ProcessId = Environment.ProcessId,
            ProcessName = "fake-control-view",
            WindowHandle = 0x100,
            IsExplicitWindow = true,
        };

        public string[] AutomationIds => _elements.Select(element => element.AutomationId).ToArray();

        /// <summary>
        /// A WinUI 3 window with a WebView2: the WebView2's children include the window's XAML
        /// input site, which contains the WebView2 again.
        /// </summary>
        public static FakeControlView WebView2Cycle()
        {
            var tree = new FakeControlView();
            var window = tree.Element("window", 0x100);
            var bridge = tree.Element("bridge", 0x200);
            var browser = tree.Element("browser", 0x300);
            var inputSite = tree.Element("inputSite", 0x400);
            var webView = tree.Element("webView", 0x500);
            var send = tree.Element("SendButton", 0);
            tree.Link(window, bridge);
            tree.Link(bridge, browser, inputSite);
            tree.Link(inputSite, webView, send);
            // The WebView2 lists the browser window, whose next sibling is the input site.
            tree._firstChild[webView] = browser;
            tree.Install(window);
            return tree;
        }

        public IUIAutomationElement Element(string automationId, nint hwnd)
        {
            IUIAutomationElement? element = null;
            element = ComProxy<IUIAutomationElement>((method, _) => OnCall(element!, method.Name) switch
            {
                "FindAll" => ElementArray(),
                "get_CurrentNativeWindowHandle" => new HWND(hwnd),
                "get_CurrentAutomationId" => StringBstr(automationId),
                "get_CurrentName" => StringBstr(automationId),
                "get_CurrentClassName" => EmptyBstr(),
                "get_CurrentControlType" => UIA_CONTROLTYPE_ID.UIA_PaneControlTypeId,
                "get_CurrentBoundingRectangle" => new RECT { left = 1, top = 2, right = 11, bottom = 12 },
                "get_CurrentIsEnabled" => new BOOL(true),
                "get_CurrentIsOffscreen" => new BOOL(false),
                "GetCurrentPattern" => null,
                _ => ThrowCom(),
            });
            _elements.Add((automationId, element));
            return element;
        }

        public void Link(IUIAutomationElement parent, params IUIAutomationElement[] children)
        {
            _firstChild[parent] = children[0];
            _lastChild[parent] = children[^1];
            for (var i = 0; i < children.Length; i++)
            {
                _parent[children[i]] = parent;
                if (i + 1 < children.Length)
                {
                    _nextSibling[children[i]] = children[i + 1];
                }
            }
        }

        /// <summary>
        /// Removes an element, and any others given, from the UI when the walk makes the named call on it. A removed
        /// element has no next sibling; an unavailable one also fails every later call, as UIA does once the
        /// provider is gone.
        /// </summary>
        public void RemoveDuring(
            IUIAutomationElement element, string member, bool unavailable, params IUIAutomationElement[] others) =>
            _removal = (element, member, unavailable, [element, .. others]);

        private string OnCall(IUIAutomationElement element, string member)
        {
            if (_removal is { } removal)
            {
                if (ReferenceEquals(removal.Trigger, element) && removal.Member == member)
                {
                    _removed.UnionWith(removal.Elements);
                }
                if (removal.Unavailable && _removed.Contains(element))
                {
                    throw new COMException("element not available", unchecked((int)0x80040201));
                }
            }
            return member;
        }

        private IUIAutomationElement? NextPresent(IUIAutomationElement element)
        {
            var next = _nextSibling.GetValueOrDefault(element);
            while (next is not null && _removed.Contains(next)) { next = _nextSibling.GetValueOrDefault(next); }
            return next;
        }

        public void Install(IUIAutomationElement root)
        {
            _root = root;
            var walker = ComProxy<IUIAutomationTreeWalker>((method, args) =>
            {
                var element = (IUIAutomationElement)args![0]!;
                switch (OnCall(element, method.Name))
                {
                    case "GetFirstChildElement":
                        _expansions[element] = _expansions.GetValueOrDefault(element) + 1;
                        return _firstChild.GetValueOrDefault(element);
                    case "GetLastChildElement":
                        return _lastChild.GetValueOrDefault(element);
                    case "GetNextSiblingElement":
                        return _removed.Contains(element) ? null : NextPresent(element);
                    case "GetParentElement":
                        return _parent.GetValueOrDefault(element);
                    default:
                        return ThrowCom();
                }
            });

            UiAutomationService.s_getRootElement = (_, _, _) => root;
            UiAutomationService.s_findAllDescendants = (_, _) => ElementArray();
            UiAutomationService.s_getControlViewWalker = _ => walker;
            UiAutomationService.s_getExplicitIdentityWalker = _ => walker;
            UiAutomationService.s_compareElements = (_, first, second) => ReferenceEquals(first, second);
            UiAutomationService.s_elementFromHandle = (_, _) => root;
            UiAutomationService.s_findInvokableAncestor = (_, _, _) => null;
        }

        public void AssertEachElementExpandedOnce()
        {
            foreach (var (automationId, element) in _elements.Where(entry => entry.Element != _root))
            {
                Assert.IsTrue(_expansions.GetValueOrDefault(element) <= 1, $"{automationId} children were read more than once.");
            }
        }
    }
}
