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
        add(905, L"Microsoft.UI.Xaml.Controls.TextBlock", {1, smallWindow});
        g_treeEpoch.fetch_add(1);
        check(unique && ExecuteQuery_ui(request).find(L"\"truncatedBy\":\"tree-changed\"") != std::wstring::npos,
            "an exact match is refused when a popup opened in the window after its elements were listed");
        FreeSlot_nolock(905); g_type.erase(905); surfaces.erase(905);
    }
    g_fixtureKeyDelay = 2100;
    const auto slow = call(L"DevTools.ping", smallWindow);
    g_fixtureKeyDelay = 0;
    check(slow.find(L"window-scope-unavailable") != std::wstring::npos && slow.find(L"Use -a without -w or --root") != std::wstring::npos,
        "a window that cannot be read in time says the app is too large and names -a");

    {
        // The Reactor list is slow to build in a large app, so a window's own list is reused until the tree changes.
        static std::atomic<int> describes{0};
        g_testReactorDescribeOnce = [](InstanceHandle, bool* complete) { ++describes; *complete = true; return true; };
        const auto status = [](bool reactor) {
            std::lock_guard<std::mutex> lock(g_reactorStatusLock);
            g_reactorStatus = TapReactorStatus{};
            g_reactorStatus.present = reactor;
            if (reactor) { g_reactorStatus.agent = L"ok"; g_reactorStatus.annotations = L"agent"; }
            g_reactorStatusAt = reactor ? GetTickCount64() : 0;
        };
        const auto refreshes = [](std::shared_ptr<const TapWindowScope> scope) {
            TapWindowScopeGuard guard(std::move(scope));
            describes = 0;
            TapReactorRefreshAuthored();
            return describes.load();
        };
        auto codeVersion = TapReactorCodeVersion();
        const auto note = [&codeVersion](std::shared_ptr<const TapWindowScope> scope, bool complete = true) {
            TapWindowScopeGuard guard(std::move(scope));
            TapReactorNoteDescribed_nolock(g_treeEpoch.load(), codeVersion, complete, 0);
        };
        status(true);
        g_reactorCacheWhole = false; g_reactorCacheWindows.clear();
        const auto before = capture(smallWindow);
        check(refreshes(before) == 1, "a window whose Reactor elements were never described is described");
        note(before);
        check(refreshes(before) == 0 && refreshes(capture(largeWindow)) == 1 && refreshes(nullptr) == 1,
            "a described window is reused for that window only");
        g_treeEpoch.fetch_add(1);
        check(refreshes(capture(smallWindow)) == 1, "a tree change describes the window again");
        note(before);
        check(refreshes(capture(smallWindow)) == 1, "a list made from elements captured before a tree change is not reused");
        note(capture(smallWindow)); note(capture(smallWindow), false);
        check(refreshes(capture(smallWindow)) == 1, "an incomplete list is not reused");

        note(capture(smallWindow));
        for (auto& surface : surfaces) if (surface.second.key == 2) surface.second.window = smallWindow;
        check(refreshes(capture(smallWindow)) == 1, "a window that gained a XAML root without a tree change is described again");
        for (auto& surface : surfaces) if (surface.second.key == 2) surface.second.window = largeWindow;
        g_reactorRefreshRunning = true; // the reload would start its own refresh in the background
        TapReactorPumpLine("EVENT {\"kind\":\"hotReload\"}");
        g_reactorRefreshRunning = g_reactorRefreshPending = false;
        note(capture(smallWindow));
        check(refreshes(capture(smallWindow)) == 1, "a list that a hot reload overtook is not reused");
        codeVersion = TapReactorCodeVersion();
        note(capture(smallWindow));
        check(refreshes(capture(smallWindow)) == 0, "a list made after the hot reload is reused");

        // A request that waited for a description of the same tree uses it.
        static HANDLE entered = nullptr, finish = nullptr;
        entered = CreateEventW(nullptr, TRUE, FALSE, nullptr); finish = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        g_testReactorDescribeOnce = [](InstanceHandle, bool* complete) {
            ++describes; SetEvent(entered); WaitForSingleObject(finish, 5000);
            g_reactorCacheEpoch = g_treeEpoch.load(); g_reactorCacheWhole = true;
            *complete = true;
            return true;
        };
        describes = 0;
        std::thread first([] { TapReactorRefreshAuthored(); });
        WaitForSingleObject(entered, 5000);
        std::thread second([] { TapReactorRefreshAuthored(); });
        Sleep(200);
        SetEvent(finish);
        first.join(); second.join();
        CloseHandle(entered); CloseHandle(finish);
        check(describes == 1, "a request that waited for a description of the same tree does not repeat it");
        g_testReactorDescribeOnce = nullptr;
        g_reactorCacheWhole = false; g_reactorCacheWindows.clear();
        status(false);
    }

    g_fixtureSurfaces = nullptr;
    DestroyWindow(smallWindow); DestroyWindow(largeWindow);
    g_diag = previousDiagnostics; g_vts3 = previousService;
    g_queryDiagnostics = nullptr; g_testPropertyMutation = nullptr; g_testEnqueueUiOperation = nullptr; g_dispatcher = nullptr;
    g_slots.clear(); g_freeSlots.clear(); g_ihToSlot.clear();
    g_type.clear(); g_children.clear(); g_parent.clear(); g_nameOf.clear(); g_byName.clear();
}
