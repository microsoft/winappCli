// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
// `winapp ui ... -w <window>`: which elements a request about one window may read and change.

static void CheckWindowScope(const std::function<void(bool, const char*)>& check)
{
    QueryDiagnostics diagnostics;
    QueryTreeService service(diagnostics);
    auto* previousDiagnostics = g_diag; auto* previousService = g_vts3;
    g_diag = &diagnostics; g_vts3 = &service; g_queryDiagnostics = &diagnostics;
    g_slots.clear(); g_freeSlots.clear(); g_ihToSlot.clear();
    g_type.clear(); g_children.clear(); g_parent.clear(); g_nameOf.clear(); g_byName.clear();
    g_dispatcher = reinterpret_cast<IInspectable*>(1);
    g_testEnqueueUiOperation = QueryEnqueue;
    g_testPropertyMutation = QueryMutation;
    DevToolsTrust_InitializePosture(DevToolsAccess::Mutation);

    const auto window = [] { return CreateWindowExW(0, L"Static", L"", 0, 0, 0, 0, 0, HWND_MESSAGE, nullptr, nullptr, nullptr); };
    const HWND smallWindow = window(), largeWindow = window();
    std::map<InstanceHandle, FixtureSurface> surfaces;
    g_fixtureSurfaces = &surfaces;
    const auto add = [&](InstanceHandle raw, const wchar_t* type, FixtureSurface surface, InstanceHandle parent = 0) {
        MintSlot_nolock(raw);
        g_type[raw] = type;
        surfaces[raw] = surface;
        if (parent) { g_parent[raw] = parent; g_children[parent].push_back(raw); }
    };
    // One small window beside a window that alone is over the element limit.
    add(901, L"Microsoft.UI.Xaml.Controls.TextBlock", {1, smallWindow});
    add(902, L"Microsoft.UI.Xaml.Controls.TextBox", {2, largeWindow});
    diagnostics.elements[901].textBlock = true;
    diagnostics.elements[901].text = L"Small";
    diagnostics.elements[902].text = L"Large";
    add(903, L"Microsoft.UI.Xaml.Documents.Run", {0, nullptr, false}, 901);
    add(904, L"Test.Detached", {0, nullptr}, 901);
    for (InstanceHandle raw = 10000; raw < 10000 + kMaxTreeWalk; ++raw) add(raw, L"Test.Container", {2, largeWindow});

    const auto call = [](const wchar_t* method, HWND hwnd, const std::wstring& parameters = L"") {
        return HandleRpc(nullptr, DevToolsRpcParse(L"{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"" + std::wstring(method) +
            L"\",\"params\":{\"window\":\"" + std::to_wstring(reinterpret_cast<uintptr_t>(hwnd)) + L"\"" + parameters + L"}}"));
    };
    g_fixtureResolves = 0;
    check(call(L"DevTools.ping", smallWindow).find(L"\"count\":2}") != std::wstring::npos,
        "a small window is scoped in an app over the element limit: its element and its text run, not a detached element under it");
    check(g_fixtureResolves <= 4, "which window a XAML root is in is asked once per root, not once per element");
    check(call(L"DevTools.ping", largeWindow).find(L"\"count\":" + std::to_wstring(kMaxTreeWalk + 1) + L"}") != std::wstring::npos,
        "a window over the element limit is scoped whole");

    FreeSlot_nolock(904); g_type.erase(904); g_parent.erase(904); g_children[901] = {903};
    const std::wstring setText = L",\"ofType\":\"TextBlock\",\"property\":\"Text\",\"value\":\"Changed\"";
    g_mutatedHandle = 0;
    check(call(L"Property.setQuery", largeWindow, setText).find(L"\"status\":\"not-applied\"") != std::wstring::npos &&
        g_mutatedHandle == 0, "a write to one window never changes the only matching element when it is in another window");
    check(call(L"Property.setQuery", smallWindow, setText).find(L"\"status\":\"applied\"") != std::wstring::npos &&
        g_mutatedHandle == 901, "a write to a small window works in an app over the element limit");
    g_mutatedHandle = 0;
    const auto capped = call(L"Property.setQuery", largeWindow, L",\"ofType\":\"TextBox\",\"property\":\"Text\",\"value\":\"Changed\"");
    check(capped.find(L"\"truncatedBy\":\"census-cap\"") != std::wstring::npos && g_mutatedHandle == 0,
        "a window over the element limit still cannot prove a unique match, so it refuses the write");

    const auto capture = [](HWND hwnd) {
        auto scope = std::make_shared<TapWindowScope>();
        scope->hwnd = hwnd;
        return SUCCEEDED(CaptureWindowScope_ui(*scope)) ? scope : nullptr;
    };
    {
        const auto scope = capture(largeWindow);
        g_fixtureKeyReads = 0;
        check(scope && WindowMembersCurrent_ui(*scope) && g_fixtureKeyReads == 1,
            "while the tree is unchanged, a UI-thread turn re-checks each root instead of every element");
        surfaces[10005] = {1, smallWindow};
        g_treeEpoch.fetch_add(1);
        check(scope && !WindowMembersCurrent_ui(*scope), "an element that moved to another window ends the scope");
        surfaces[10005] = {2, largeWindow};
        check(scope && WindowMembersCurrent_ui(*scope), "a tree change that leaves the window's elements alone keeps the scope");
        for (auto& surface : surfaces) if (surface.second.key == 2) surface.second.window = smallWindow;
        check(scope && !WindowMembersCurrent_ui(*scope), "a XAML root that moved to another window ends the scope without a tree change");
        for (auto& surface : surfaces) if (surface.second.key == 2) surface.second.window = largeWindow;
    }
    {
        // A popup is a tree of its own: nothing in the captured window leads to it.
        const auto scope = capture(smallWindow);
        TapWindowScopeGuard guard(scope);
        TapQueryRequest request;
        request.type = L"TextBlock"; request.exact = true;
        const bool unique = ExecuteQuery_ui(request).find(L"\"ok\":true") != std::wstring::npos;
        // No tree change: a XAML root can also move here from another window.
        add(905, L"Microsoft.UI.Xaml.Controls.TextBlock", {1, smallWindow});
        check(unique && ExecuteQuery_ui(request).find(L"\"truncatedBy\":\"tree-changed\"") != std::wstring::npos,
            "an exact match is refused when the window gained a popup or another XAML root after its elements were listed");
        FreeSlot_nolock(905); g_type.erase(905); surfaces.erase(905);
    }
    g_fixtureKeyDelay = 2100;
    const auto slow = call(L"DevTools.ping", smallWindow);
    g_fixtureKeyDelay = 0;
    check(slow.find(L"window-scope-unavailable") != std::wstring::npos && slow.find(L"Use -a without -w or --root") != std::wstring::npos,
        "a window that cannot be read in time says the app is too large and names -a");

    {
        // A re-render can turn one Button into another C# element without a tree change, so a window's Reactor
        // elements are read again for every request: a remembered name could press the wrong button.
        static int describes = 0;
        static InstanceHandle described = 0;
        g_testReactorDescribeOnce = [](InstanceHandle subtree, bool* complete) {
            ++describes; described = subtree; *complete = true; return true;
        };
        const auto status = [](bool reactor) {
            std::lock_guard<std::mutex> lock(g_reactorStatusLock);
            g_reactorStatus = TapReactorStatus{};
            g_reactorStatus.present = reactor;
            if (reactor) { g_reactorStatus.agent = L"ok"; g_reactorStatus.annotations = L"agent"; }
            g_reactorStatusAt = reactor ? GetTickCount64() : 0;
        };
        status(true);
        for (const bool wholeAppListed : {false, true}) {
            describes = 0;
            g_reactorCacheWhole = wholeAppListed;
            g_reactorCacheEpoch = g_treeEpoch.load();
            for (int request = 0; request < 2; ++request) call(L"VisualTree.find", smallWindow, L",\"query\":\"stepOne\"");
            check(describes == 2, wholeAppListed ? "a -w search does not reuse the list an -a search left"
                : "each -w search reads the window's Reactor elements again");
        }
        g_reactorCacheWhole = false;
        // --root reads that element's own subtree. Starting from the window's top elements, which are outside it, finds
        // nothing and then forgets every Reactor name under the root.
        const auto underRoot = [&](const wchar_t* method, const std::wstring& parameters) {
            described = 0;
            HandleRpc(nullptr, DevToolsRpcParse(L"{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"" + std::wstring(method) +
                L"\",\"params\":{\"root\":\"" + std::to_wstring(PackWire_nolock(901)) + L"\"" + parameters + L"}}"));
            return described == 901;
        };
        check(underRoot(L"VisualTree.find", L",\"query\":\"stepOne\"") && underRoot(L"VisualTree.enumerate", L",\"annotate\":true") &&
            underRoot(L"Reactor.describe", L""), "a --root request reads the Reactor elements under that root");
        g_testReactorDescribeOnce = nullptr;
        status(false);
    }

    g_fixtureSurfaces = nullptr;
    DestroyWindow(smallWindow); DestroyWindow(largeWindow);
    g_diag = previousDiagnostics; g_vts3 = previousService;
    g_queryDiagnostics = nullptr; g_testPropertyMutation = nullptr; g_testEnqueueUiOperation = nullptr; g_dispatcher = nullptr;
    g_slots.clear(); g_freeSlots.clear(); g_ihToSlot.clear();
    g_type.clear(); g_children.clear(); g_parent.clear(); g_nameOf.clear(); g_byName.clear();
}
