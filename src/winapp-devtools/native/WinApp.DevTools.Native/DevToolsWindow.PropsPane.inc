// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
// Part of DevToolsWindow.cpp; included into that translation unit, not compiled on its own.

// A re-read rebuilds the pane. It is safe unless it would discard an edit: a queued write, a pending resource
// choice, or text the user is typing into a property editor (an editor commits when it loses focus). The property
// filter is not an edit: the rebuilt pane keeps its text, and *filterFocused asks the caller to focus it again.
static bool CanRereadSelection(bool* filterFocused)
{
    if (filterFocused) *filterFocused = false;
    if (!g_pendingWrites.empty() || !g_pendingKind.empty()) return false;
    if (!g_inspectorContent) return true;
    try {
        winrt::Windows::Foundation::IInspectable object{ nullptr };
        winrt::copy_from_abi(object, g_inspectorContent);
        auto root = object.as<DevToolsX::FrameworkElement>();
        bool input = false, filter = false;
        for (auto node = DevToolsXI::FocusManager::GetFocusedElement(root.XamlRoot()).try_as<DevToolsX::DependencyObject>();
             node; node = DevToolsXM::VisualTreeHelper::GetParent(node)) {
            input = input || node.try_as<DevToolsXC::TextBox>() || node.try_as<DevToolsXC::ComboBox>();
            auto fe = node.try_as<DevToolsX::FrameworkElement>();
            if (!fe) continue;
            filter = filter || fe.Name() == L"PropFilter";
            if (fe.Name() == L"PropsHost") {
                if (filterFocused) *filterFocused = filter;
                return !input || filter;
            }
        }
    } catch (const winrt::hresult_error&) {}
    return true;
}

static void UpdateDetailsHeader(const std::wstring& type, const std::wstring& name,
                                const std::wstring& label, const std::wstring& breadcrumb);

// The Reactor section read the selected element's C#. Build the pane again when that changes what its rows say: which
// properties the C# sets or binds to a theme. A C# value that changes on every render (a timer's text) is kept for the
// next read without rebuilding the pane each time.
static void OnReactorElementFacts(unsigned long long raw, const DevToolsReactorElementFacts& facts)
{
    const InstanceHandle wire = static_cast<InstanceHandle>(raw);
    if (!wire || wire != g_selWire) return;
    const bool had = g_reactorFactsWire == wire;
    const bool rebuild = had ? !g_reactorFacts.SameShape(facts) : !facts.Empty();
    g_reactorFactsWire = wire;
    g_reactorFacts = facts;
    if (rebuild) DevToolsWindow_RereadSelection(wire);
}

static void WireCommentBox(void* frameworkElement);
static void ShowSelectionComment();
static void ReleaseCommentBoxUi();

// The pane's fixed parts, found once when the pane is built.
struct PaneShell
{
    DevToolsX::FrameworkElement root{ nullptr };
    DevToolsX::UIElement noProps{ nullptr }, unavailable{ nullptr }, layoutUnavailable{ nullptr }, toolbar{ nullptr },
                         repeater{ nullptr }, showAll{ nullptr }, reactorSection{ nullptr }, reactorReading{ nullptr };
    DevToolsXC::Panel pendingReferences{ nullptr }, reactorBody{ nullptr };
};
static PaneShell g_paneShell;

// Wire the pane's controls once: the property rows, the Properties|Layout tabs, the Computed|Set selector, the
// filter and the comment box. Their handlers read the selected element from the window's state.
static void WirePaneShell(void* fe)
{
        auto findByName = [&](const std::wstring& n) -> IInspectable* {
            HSTRING nm = MakeStr(n); IInspectable* f = nullptr;
            DevToolsFindName(fe, nm, &f); WindowsDeleteString(nm); return f;
        };
        WirePropRepeater(fe);
        if (IInspectable* lb = findByName(L"LayoutSectionBody")) {
            lb->QueryInterface(DevToolsIid<DevToolsX::IUIElement>(), (void**)&g_layoutBody);
            g_layoutSlot.host = TreeObject<DevToolsXC::Panel>(lb);
            lb->Release();
        }
        if (IInspectable* dv = findByName(L"DetailViewSelector")) {
            try {
                winrt::Windows::Foundation::IInspectable object{ nullptr };
                winrt::copy_from_abi(object, dv);
                const auto root = object.as<DevToolsX::FrameworkElement>();
                g_detailViewSelector = object.as<DevToolsXC::SelectorBar>();
                g_detailPropertiesUi = root.FindName(L"DetailPropertiesPanel").as<DevToolsX::UIElement>();
                g_detailLayoutUi = root.FindName(L"DetailLayoutPanel").as<DevToolsX::UIElement>();
                g_detailViewSelector.SelectionChanged([gen = g_route1Gen](DevToolsXC::SelectorBar const& sender, auto&&) {
                    if (gen == g_route1Gen) ApplyDetailViewSelection(sender);
                });
            } catch (const winrt::hresult_error& e) {
                DevToolsOverlayLog(L"route1.props details tab wiring failed hr=0x%08X", e.code().value);
                SetStatusText(L"Could not prepare the details tabs. Refresh the inspector and retry.");
            }
            dv->Release();
        }
        if (IInspectable* pv = findByName(L"PropViewSelector")) {
            try {
                winrt::Windows::Foundation::IInspectable object{ nullptr };
                winrt::copy_from_abi(object, pv);
                if (auto selector = object.try_as<DevToolsXC::SelectorBar>()) {
                    selector.SelectionChanged([gen = g_route1Gen](DevToolsXC::SelectorBar const& sender, auto&&) {
                        if (gen == g_route1Gen) ApplyPropViewSelection(sender);
                    });
                }
            } catch (const winrt::hresult_error& e) {
                DevToolsOverlayLog(L"route1.props view selector wiring failed hr=0x%08X -- Computed|Set will not switch",
                              e.code().value);
            }
            pv->Release();
        }
        {
            if (IInspectable* sl = findByName(L"PropShowAllLbl")) {
                sl->QueryInterface(DevToolsIid<DevToolsXC::ITextBlock>(), &g_propShowAllLbl);
                sl->Release();
            }
            if (IInspectable* sa = findByName(L"PropShowAll")) {
                void* bb = nullptr;
                if (SUCCEEDED(sa->QueryInterface(DevToolsIid<DevToolsXCP::IButtonBase>(), &bb)) && bb) {
                    PropShowAllSink* ps = NewPaneSink<PropShowAllSink>(); ps->Init();
                    __int64 tok = 0;
                    const HRESULT hrS = DevToolsAddClick(bb, ps, &tok);
                    if (FAILED(hrS)) DevToolsOverlayLog(L"route1.wire PropShowAll add_Click FAILED hr=0x%08X -- the full list is unreachable", hrS);
                    reinterpret_cast<IUnknown*>(bb)->Release();
                }
                sa->Release();
            }
            if (IInspectable* pf = findByName(L"PropFilter")) {
                void* tbx = nullptr;
                if (SUCCEEDED(pf->QueryInterface(DevToolsIid<DevToolsXC::ITextBox>(), &tbx)) && tbx) {
                    g_propFilterTextBox = tbx;
                    PropFilterSink* fs = NewPaneSink<PropFilterSink>(); fs->Init();
                    __int64 tok = 0;
                    HRESULT hrF = DevToolsAddTextChanged(tbx, fs, &tok);
                    if (FAILED(hrF)) DevToolsOverlayLog(L"route1.wire propfilter add_TextChanged FAILED hr=0x%08X -- the filter will do nothing", hrF);
                }
                pf->Release();
            }
            if (IInspectable* nm = findByName(L"PropNoMatch")) {
                nm->QueryInterface(DevToolsIid<DevToolsX::IUIElement>(), &g_propEmptyUi);
                nm->Release();
            }
            if (IInspectable* nl = findByName(L"PropNoMatchLbl")) {
                nl->QueryInterface(DevToolsIid<DevToolsXC::ITextBlock>(), &g_propEmptyLbl);
                nl->Release();
            }
            if (IInspectable* cf = findByName(L"PropClearFilter")) {
                cf->QueryInterface(DevToolsIid<DevToolsX::IUIElement>(), &g_propEmptyClearUi);
                void* bb = nullptr;
                if (SUCCEEDED(cf->QueryInterface(DevToolsIid<DevToolsXCP::IButtonBase>(), &bb)) && bb) {
                    PropClearFilterSink* cs = NewPaneSink<PropClearFilterSink>(); cs->Init();
                    __int64 tok = 0;
                    const HRESULT hrC = DevToolsAddClick(bb, cs, &tok);
                    if (FAILED(hrC)) DevToolsOverlayLog(L"route1.wire PropClearFilter add_Click FAILED hr=0x%08X -- the empty pane has no way back", hrC);
                    reinterpret_cast<IUnknown*>(bb)->Release();
                }
                cf->Release();
            }
            if (!g_propEmptyUi)
                DevToolsOverlayLog(L"route1.wire PropNoMatch MISS -- an empty pane will render blank and say nothing");
        }

        WireCommentBox(fe);
}

// The source line's actions read the selected element's file when clicked, so each tree is wired once.
static void WireSourceTree(DevToolsX::UIElement const& tree, PaneSlot::Tree& slotTree)
{
    try {
        const auto root = tree.as<DevToolsX::FrameworkElement>();
        if (const auto status = root.FindName(L"SourceStatus").try_as<DevToolsXC::TextBlock>()) {
            slotTree.held.push_back(status);
            for (const auto& [button, action] : {
                    std::pair{ L"OpenSource", SourceAction::Open },
                    std::pair{ L"RevealSource", SourceAction::Reveal },
                    std::pair{ L"CopySourcePath", SourceAction::Copy } }) {
                const auto control = root.FindName(button).try_as<DevToolsXCP::ButtonBase>();
                if (!control) continue;
                auto* sink = NewPaneSink<SourceActionSink>();
                sink->Init(action, status);
                __int64 token = 0;
                const HRESULT hr = DevToolsAddClick(winrt::get_abi(control), sink, &token);
                if (FAILED(hr)) DevToolsOverlayLog(L"route1.source %s add_Click failed hr=0x%08X", button, hr);
            }
        }
        if (const auto toggle = root.FindName(L"AxmlToggle").try_as<DevToolsXC::Expander>()) {
            void* ex = winrt::get_abi(toggle);
            for (bool open : {true, false}) {
                auto* sink = NewPaneSink<AxmlToggleSink>(); sink->Init(open);
                __int64 tok = 0;
                const HRESULT hr = open
                    ? DevToolsAbi<DevToolsXC::IExpander>(ex)->add_Expanding(sink, DevToolsAbiTok(&tok))
                    : DevToolsAbi<DevToolsXC::IExpander>(ex)->add_Collapsed(sink, DevToolsAbiTok(&tok));
                if (FAILED(hr)) DevToolsOverlayLog(L"route1.props XAML disclosure wiring failed hr=0x%08X", hr);
            }
        }
    } catch (const winrt::hresult_error& e) {
        DevToolsOverlayLog(L"route1.source wiring failed hr=0x%08X", e.code().value);
    }
}

// Build the pane the first time a window shows an element, and make it the only child of the properties host
// (a notice may have been shown after it).
#ifdef WINAPP_DEVTOOLS_WINDOW_RUNTIME_TESTS
static bool g_testPaneShellReady = false;
#endif
static bool EnsurePaneShell()
{
#ifdef WINAPP_DEVTOOLS_WINDOW_RUNTIME_TESTS
    if (g_testPaneShellReady) return true;
#endif
    try {
        if (!g_paneShell.root) {
            // The parse pays per resource REFERENCE, and that price rises for the life of the process. Resolve them
            // to literals here, once per key per theme, so the parse asks for none.
            IInspectable* frag = nullptr;
            if (FAILED(LoadMarkupWin(InlineResourceLiterals(BuildPaneShell(), nullptr, nullptr), &frag)) || !frag) {
                DevToolsOverlayLog(L"route1.props pane load failed");
                return false;
            }
            winrt::Windows::Foundation::IInspectable object{ nullptr };
            winrt::attach_abi(object, frag);
            PaneShell shell;
            shell.root = object.as<DevToolsX::FrameworkElement>();
            const auto find = [&](const wchar_t* name) { return shell.root.FindName(name).try_as<DevToolsX::UIElement>(); };
            shell.noProps = find(L"NoProps");
            shell.unavailable = find(L"AuthoredUnavailable");
            shell.layoutUnavailable = find(L"LayoutUnavailable");
            shell.toolbar = find(L"PropToolbar");
            shell.repeater = find(L"PropRepeater");
            shell.showAll = find(L"PropShowAll");
            shell.reactorSection = find(L"ReactorSection");
            shell.reactorReading = find(L"ReactorReading");
            shell.pendingReferences = shell.root.FindName(L"PendingReferences").try_as<DevToolsXC::Panel>();
            shell.reactorBody = shell.root.FindName(L"ReactorSectionBody").try_as<DevToolsXC::Panel>();
            g_sourceSlot.host = shell.root.FindName(L"SourceSlot").try_as<DevToolsXC::Panel>();
            g_referencesSlot.host = shell.root.FindName(L"ReferencesSlot").try_as<DevToolsXC::Panel>();
            g_paneShell = shell;
            WirePaneShell(winrt::get_abi(shell.root));
        }
        auto children = TreeObject<DevToolsUIElementVector>(g_ctx.propsHostChildren);
        const auto root = g_paneShell.root.as<DevToolsX::UIElement>();
        if (children.Size() != 1 || children.GetAt(0) != root) {
            children.Clear();
            children.Append(root);
        }
        return true;
    } catch (const winrt::hresult_error& e) {
        DevToolsOverlayLog(L"route1.props pane setup failed hr=0x%08X", e.code().value);
        return false;
    }
}

// Each time the pane asks the agent for pending references. The panel is reused, so only the latest request's answer
// may fill it: an earlier one for the same element (a refresh) would add its rows again.
static unsigned long long g_pendingReferencesRequest = 0;
static unsigned long long NextPendingReferencesRequest() { return ++g_pendingReferencesRequest; }
static bool PendingReferencesCurrent(unsigned long long request, unsigned long long gen, InstanceHandle selected)
{
    return request == g_pendingReferencesRequest && gen == g_route1Gen && selected == g_selWire;
}

// The References section (LabeledBy, XYFocus*, ...) and, for a Reactor element, the component that renders it.
// References the agent knows only later, and the component, arrive after the pane is shown.
static void UpdateReferencesAndReactor(const std::vector<DevToolsCardRow>& rows, const std::wstring& authoredState)
{
    const auto shown = [](bool v) { return v ? DevToolsX::Visibility::Visible : DevToolsX::Visibility::Collapsed; };
    const InstanceHandle wire = g_selWire;
    DevToolsX::UIElement references{ nullptr };
    if (!g_selReferencesMarkup.empty())
        references = ShowInPaneSlot(g_referencesSlot, kPaneSectionOpen + g_selReferencesMarkup + L"</StackPanel>", nullptr);
    else
        HidePaneSlot(g_referencesSlot);
    if (g_referencesSlot.host) g_referencesSlot.host.Visibility(shown(references != nullptr));

    // Reactor targets that aren't shown yet: only the agent knows, and it can't be asked on the UI thread, so they
    // are appended when the answer arrives, unless the selection has moved on or the pane asked again by then.
    const unsigned long long request = NextPendingReferencesRequest();
    if (const auto& pending = g_paneShell.pendingReferences) {
        auto children = pending.Children();
        if (children.Size()) children.Clear();
        if (g_pendingReferencesFn && wire) {
            winrt::weak_ref<DevToolsXC::Panel> weakHost = pending;
            auto queue = DevToolsD::DispatcherQueue::GetForCurrentThread();
            std::thread([fetch = g_pendingReferencesFn, selected = wire, withHeader = references == nullptr, queue, weakHost,
                         gen = g_route1Gen, request]() {
                const std::wstring markup = fetch(selected, withHeader);
                if (markup.empty() || !queue) return;
                queue.TryEnqueue([markup, weakHost, selected, gen, request]() {
                    if (!PendingReferencesCurrent(request, gen, selected)) return;
                    auto panel = weakHost.get();
                    if (!panel) return;
                    try { panel.Children().Append(DevToolsXMk::XamlReader::Load(markup).as<DevToolsX::UIElement>()); }
                    catch (const winrt::hresult_error&) {}
                });
            }).detach();
        }
    }

    g_reactorSection.Clear();
    const bool reactor = !rows.empty() && (authoredState == L"csharp" || !g_selReactorLabel.empty());
    if (const auto& section = g_paneShell.reactorSection) section.Visibility(shown(reactor));
    const auto& body = g_paneShell.reactorBody;
    if (!reactor || !body) return;
    // Begin shows what it read before for the same element; otherwise the section reads "Reading the component".
    if (const auto& reading = g_paneShell.reactorReading) {
        auto children = body.Children();
        if (children.Size() != 1 || children.GetAt(0) != reading) {
            children.Clear();
            children.Append(reading);
        }
    }
    const auto ask = g_reactorAskFn;
    g_reactorSection.Begin(body, static_cast<unsigned long long>(wire), !g_ctx.writeFn,
        { L"{ThemeResource TextFillColorPrimaryBrush}", L"{ThemeResource TextFillColorSecondaryBrush}",
          L"{ThemeResource AccentTextFillColorPrimaryBrush}", L"{ThemeResource SystemFillColorCautionBrush}" },
        ask ? DevToolsComponentSection::AskFn([ask](unsigned long long w, const std::wstring& op, const std::wstring& arg,
                                                   const std::wstring& value, std::wstring* out) {
            return ask(static_cast<InstanceHandle>(w), op, arg, value, out);
        }) : DevToolsComponentSection::AskFn(), OnReactorElementFacts);
}

// Show the selected element's sections and hide the ones it doesn't have.
static void UpdatePaneSections(const std::vector<DevToolsCardRow>& rows, const std::wstring& authoredState,
                               const std::wstring& authoredXaml, const DevToolsWindowLayout* layout)
{
    const auto shown = [](bool v) { return v ? DevToolsX::Visibility::Visible : DevToolsX::Visibility::Collapsed; };
    try {
        g_sourceStatus = nullptr;
        const std::wstring source = BuildSourceSection(g_selSourceFile, g_selSourceLine, authoredState, authoredXaml);
        DevToolsX::UIElement sourceTree{ nullptr };
        if (!source.empty()) {
            bool built = false;
            sourceTree = ShowInPaneSlot(g_sourceSlot, kPaneSectionOpen + source + L"</StackPanel>", &built);
            if (sourceTree && built) WireSourceTree(sourceTree, g_sourceSlot.trees.front());
            if (sourceTree) {
                const auto status = sourceTree.as<DevToolsX::FrameworkElement>().FindName(L"SourceStatus").try_as<DevToolsXC::TextBlock>();
                g_sourceStatus = status;
            }
        } else {
            HidePaneSlot(g_sourceSlot);
        }
        if (g_sourceSlot.host) g_sourceSlot.host.Visibility(shown(sourceTree != nullptr));

        ShowSelectionComment();

        if (const auto& noProps = g_paneShell.noProps) noProps.Visibility(shown(rows.empty()));
        if (const auto& line = g_paneShell.unavailable) {
            const std::wstring why = rows.empty() ? std::wstring() : AuthoredUnavailableReason(g_selSourceFile, authoredState);
            line.Visibility(shown(!why.empty()));
            DevToolsXC::ToolTipService::SetToolTip(line, why.empty() ? nullptr : winrt::box_value(why));
            DevToolsXA::AutomationProperties::SetHelpText(line, why);
        }

        UpdateReferencesAndReactor(rows, authoredState);

        bool layoutShown = false;
        if (layout && (layout->haveDesired || layout->haveRender || layout->haveOffset))
            layoutShown = ShowInPaneSlot(g_layoutSlot, kPaneSectionOpen + BuildLayoutSection(*layout, rows) + L"</StackPanel>",
                                         nullptr) != nullptr;
        else
            HidePaneSlot(g_layoutSlot);
        if (const auto& line = g_paneShell.layoutUnavailable) line.Visibility(shown(!layoutShown));

        if (const auto& toolbar = g_paneShell.toolbar) toolbar.Visibility(shown(!rows.empty()));
        if (const auto& repeater = g_paneShell.repeater) repeater.Visibility(shown(!rows.empty()));
        if (const auto& showAll = g_paneShell.showAll) showAll.Visibility(shown(!rows.empty() && !ShowingSetView()));
        if (g_propShowAllLbl) {
            HSTRING hs = MakeStr(PropShowAllLabel(rows));
            DevToolsPutText(g_propShowAllLbl, hs);
            WindowsDeleteString(hs);
        }
    } catch (const winrt::hresult_error& e) {
        DevToolsOverlayLog(L"route1.props section update failed hr=0x%08X", e.code().value);
    }
}
static void ShowPropsForNode(InstanceHandle wire, const std::wstring& label, const std::wstring& breadcrumb,
                             bool force)
{
    WINAPP_DEVTOOLS_PERF(DevToolsPerfSite::WinPropPane);
    if (!g_ctx.propsHostChildren || !g_ctx.rowsFn) return;
    if (!force && wire != 0 && wire == g_selWire) return;
    // Save the pane's editors before the pane is reused, while g_selWire still names the element they edit. Their
    // focus-out would otherwise arrive after the selection moved, with its handler already removed.
    std::wstring flushed;
    if (!g_flushingEditor) {
        const bool leaving = g_selWire != 0 && wire != g_selWire;
        const std::wstring saved = leaving ? FlushLeavingEditors() : FlushFocusedEditor();
        if (leaving) flushed = saved;
        ReleasePaneEditors(/*retire*/ !leaving);
    }
    // After the flush: saving the editor can rebuild this pane, which moves the stashed draft into a new box.
    RetireKindEditors();
    RetireRowExpandSinks();
    RevokePaneEvents();
    // Every expansion's handlers are gone, so each is filled in again before it is shown.
    for (auto& entry : g_pooledRows) entry.second.expansionCurrent = false;
    ReleasePaneSinks();
    StashCommentDraft();
    // Selecting a DIFFERENT node resets the pane state that describes what happened to the selection's rows:
    // lost bindings and links, unconfirmed writes, staged kinds. Edit records are kept for the whole session, so
    // Restore still works after the user comes back to an element; only records for elements that are gone are dropped.
    if (wire != g_dirtyNode) {
        g_bindingLost.clear(); g_linkLost.clear(); g_pendingWrites.clear();
        g_sessionAssign.clear(); g_pendingKind.clear(); WalkForget(); g_dirtyNode = wire;
        if (g_ctx.wireLiveFn) {
            for (size_t i = g_editRecords.size(); i-- > 0; )
                if (!g_ctx.wireLiveFn(g_editRecords[i].wire)) g_editRecords.erase(g_editRecords.begin() + i);
            for (size_t i = g_appChanged.size(); i-- > 0; )
                if (!g_ctx.wireLiveFn(g_appChanged[i].wire)) g_appChanged.erase(g_appChanged.begin() + i);
        }
    }
    // The message footer and property filter belong to the element being inspected; selecting a different
    // element resets both, while re-reading the same element keeps the active filter.
    if (wire != g_selWire) {
        SetStatusText(L"");
        ClearPropFilter();
    }
    g_selWire = wire; g_selLabel = label; g_selBreadcrumb = breadcrumb;

    std::wstring type, name; std::vector<DevToolsCardRow> rows;
    std::wstring authoredState, authoredXaml;
    if (g_reactorFactsWire != wire) { g_reactorFactsWire = 0; g_reactorFacts = {}; }
    { WINAPP_DEVTOOLS_PERF(DevToolsPerfSite::WinPropRead);
      ReadPaneRows(wire, type, name, rows, authoredState, authoredXaml); }
    ReconcileEditRecords(wire, rows);
    // The Reactor label (`<Counter>`, `VStack`) and C# name are the tree row's; the header shows them too.
    g_selReactorLabel.clear();
    g_selTreeName.clear();
    for (const auto& node : g_allTreeNodes) {
        if (node.handle != wire) continue;
        g_selReactorLabel = node.reactorLabel;
        g_selTreeName = node.name;
        break;
    }
    UpdateDetailsHeader(type, name, label, breadcrumb);

    const PaneEditMap emap = BuildEditMap(rows);

    // Include live resource assignments, including parent linkage on child property paths.
    g_linkedRows.clear();
    for (const auto& r : rows) {
        if (ResourceKindOf(r) != L"themeResource" && ResourceKindOf(r) != L"staticResource") continue;
        g_linkedRows.push_back(r.name);
        for (const auto& c : r.children) g_linkedRows.push_back(r.name + L"." + c.name);
    }

    g_selSourceFile.clear(); g_selSourceLine = 0;
    if (g_ctx.sourceFn) {
        std::wstring f; unsigned int ln = 0, col = 0;
        if (g_ctx.sourceFn(wire, f, ln, col)) { g_selSourceFile = f; g_selSourceLine = ln; }
    }

    g_selReferencesMarkup.clear();
    if (g_referencesFn && wire) g_selReferencesMarkup = g_referencesFn(wire);

    DevToolsWindowLayout layout; bool haveLayout = false;
    if (g_ctx.layoutFn && wire) haveLayout = g_ctx.layoutFn(wire, layout);
    g_paneLayout = layout; g_paneHaveLayout = haveLayout;

    LARGE_INTEGER freq{}, tStart{}, tShown{};
    QueryPerformanceFrequency(&freq);
    QueryPerformanceCounter(&tStart);
    // The row model the repeater reads.
    g_propRows = rows;
    g_paneEditMap = emap;
    g_propRowLabels.clear();
    g_propRowLabels.reserve(rows.size());
    for (const auto& r : rows) {
        std::wstring lab = r.name + L" " + r.value + L" " + r.authored;
        for (auto& c : lab) if (c >= L'A' && c <= L'Z') c = (wchar_t)(c + 32);
        g_propRowLabels.push_back(std::move(lab));
    }
    g_propRowTotal = rows.size();

    if (!EnsurePaneShell()) {
        // Never leave a stale, half-wired pane. Clear it and show a constant, value-free error line built from markup
        // that cannot itself fail to parse.
        DevToolsVecClear(g_ctx.propsHostChildren);
        IInspectable* errFrag = nullptr;
        if (SUCCEEDED(LoadMarkupWin(
                L"<TextBlock xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\""
                L" Text=\"Unable to render properties for this node.\" Foreground=\"#FFD08770\""
                L" FontSize=\"12\" Margin=\"12,12,12,12\" TextWrapping=\"Wrap\"/>",
                &errFrag)) && errFrag) {
            void* eui = nullptr;
            if (SUCCEEDED(errFrag->QueryInterface(DevToolsIid<DevToolsX::IUIElement>(), &eui)) && eui) {
                DevToolsVecAppend(g_ctx.propsHostChildren, reinterpret_cast<IInspectable*>(eui));
                reinterpret_cast<IUnknown*>(eui)->Release();
            }
            errFrag->Release();
        }
        return;
    }
    UpdatePaneSections(rows, authoredState, authoredXaml, haveLayout ? &layout : nullptr);
    // Fills the repeater with the rows the filter keeps.
    ApplyPropFilter(g_propFilterRaw);
    if (rows.empty() && g_propEmptyUi) DevToolsPutVisibility(g_propEmptyUi, 1);
    QueryPerformanceCounter(&tShown);
    const double ms = freq.QuadPart ? 1000.0 / (double)freq.QuadPart : 0.0;
    DevToolsOverlayLog(L"route1.props shown type=%s name=%s rows=%zu items=%zu ms=%.1f",
                  type.c_str(), name.c_str(), rows.size(), g_paneItems.size(),
                  (double)(tShown.QuadPart - tStart.QuadPart) * ms);
    if (!flushed.empty()) {
        SetStatusText(flushed);
        if (g_statusTb) {
            try {
                winrt::Windows::Foundation::IInspectable object{ nullptr };
                winrt::copy_from_abi(object, g_statusTb);
                if (auto peer = winrt::Microsoft::UI::Xaml::Automation::Peers::FrameworkElementAutomationPeer::FromElement(
                        object.as<DevToolsX::UIElement>()))
                    peer.RaiseNotificationEvent(winrt::Microsoft::UI::Xaml::Automation::Peers::AutomationNotificationKind::ActionCompleted,
                                                winrt::Microsoft::UI::Xaml::Automation::Peers::AutomationNotificationProcessing::ImportantMostRecent,
                                                flushed, L"DevToolsEditSaved");
            } catch (...) {}
        }
    }
    LiveWatchSelection();
}

// Capture canonical XamlRoot identity for inspector census exclusion. If unavailable, retain
// seed-based exclusion until a later live-root read succeeds.
static void CaptureInspectorXamlRoot(IInspectable* content);

// Tear down all Route-1 window state after the inspector window is closed (or found dead). Releases the
// refs we hold into the (now torn-down) inspector tree and bumps the generation so any leaked click sink
// goes inert, so the next Inspect click rebuilds a FRESH window instead of re-activating a destroyed one
// (which is a silent no-op and left the user unable to reopen). UI-thread only (same thread as Open).
// Release the comments view's cached refs (defined with the comments block below).
static void ResetCommentsViewState();

// F5 rereads the tree, every visible row's caption included, and the selected element. The pane is live, so this is a
// fallback with no UI of its own; the pane is left alone while an edit is in progress.
static void RefreshInspectorSnapshot()
{
    if (!g_inspectorContent) return;
    try {
        winrt::Windows::Foundation::IInspectable object{ nullptr };
        winrt::copy_from_abi(object, g_inspectorContent);
        auto root = object.as<DevToolsX::FrameworkElement>();
        // A tree row with focus keeps it across the rebuild.
        InstanceHandle focusWire = 0;
        for (auto node = DevToolsXI::FocusManager::GetFocusedElement(root.XamlRoot()).try_as<DevToolsX::DependencyObject>();
             node && !focusWire; node = DevToolsXM::VisualTreeHelper::GetParent(node)) {
            for (const auto& entry : g_nodeIdxByWire) {
                if (entry.second >= g_treeControls.size() || !g_treeControls[entry.second]) continue;
                winrt::Windows::Foundation::IInspectable row{ nullptr };
                winrt::copy_from_abi(row, g_treeControls[entry.second]);
                if (row.as<DevToolsX::DependencyObject>() == node) { focusWire = entry.first; break; }
            }
        }
        const bool pane = DevToolsInspector::RefreshPaneOnSnapshot(!CanRereadSelection(nullptr), false);
        if (!RefreshTreeFromApp(true)) return;
        if (pane && g_selWire) DevToolsWindow_RereadSelection(g_selWire);
        else DevToolsOverlayLog(L"route1.snapshot F5 kept the properties pane: an edit is in progress");
        if (focusWire) {
            auto row = g_nodeIdxByWire.find(focusWire);
            if (row != g_nodeIdxByWire.end() && row->second < g_treeControls.size() && g_treeControls[row->second]) {
                void* ui = nullptr;
                if (SUCCEEDED(static_cast<IUnknown*>(g_treeControls[row->second])->QueryInterface(
                        DevToolsIid<DevToolsX::IUIElement>(), &ui)) && ui) {
                    bool moved = false;
                    DevToolsFocus(ui, 2 /*Keyboard*/, &moved);
                    reinterpret_cast<IUnknown*>(ui)->Release();
                }
            }
        }
    } catch (...) {
        DevToolsOverlayLog(L"route1.snapshot F5 refresh failed");
    }
}

// Window-wide keys: F5 re-reads the snapshot; Ctrl+Shift+P toggles pick mode, as the Pick button's tooltip says.
struct SnapshotRefreshSink : DevToolsSinkBase
{
    virtual HRESULT STDMETHODCALLTYPE Invoke(void*, void* args)
    {
        if (gen != g_route1Gen) return S_OK;
        int key = 0;
        if (!args || FAILED(DevToolsGetKey(args, &key))) return S_OK;
        if (key == 'P') {
            const bool ctrl = (GetKeyState(VK_CONTROL) & 0x8000) != 0, shift = (GetKeyState(VK_SHIFT) & 0x8000) != 0;
            if (!ctrl || !shift || (GetKeyState(VK_MENU) & 0x8000)) return S_OK;
            DevToolsPutHandled(args, true);
            ToggleWindowPick();
            return S_OK;
        }
        if (key != VK_F5) return S_OK;
        DevToolsPutHandled(args, true);
        RefreshInspectorSnapshot();
        return S_OK;
    }
    void Init() { InitSink(IID_KeyEventHandler_Del, g_route1Gen); }
};

// Bump generation before releasing UI refs so in-flight callbacks become inert before teardown.
static void ResetRoute1State()
{
    LiveUnwatch();
    g_route1Gen++;
    RetireKindEditors();
    RetireRowExpandSinks();
    ReleaseInspectorCaptionTheme();
    if (HWND h = Route1WindowHwnd()) KillTimer(h, kRefreshTimerId);
    if (g_ctx.highlightFn) g_ctx.highlightFn(0, true);
    // Release the editable inspector state (message footer + props-host children).
    g_sourceStatus = nullptr;
    ReleaseCommentBoxUi();
    g_paneShell = {};
    ReleasePaneSlot(g_sourceSlot);
    ReleasePaneSlot(g_layoutSlot);
    ReleasePaneSlot(g_referencesSlot);
    g_reactorSection.Clear();
    NoteInspectorShown(false);
    RevokePaneEvents();
    ReleaseRowPools();
    if (g_statusTb) { reinterpret_cast<IUnknown*>(g_statusTb)->Release(); g_statusTb = nullptr; }
    if (g_statusHostUi) { reinterpret_cast<IUnknown*>(g_statusHostUi)->Release(); g_statusHostUi = nullptr; }
    ReleaseLayoutSectionRefs(); ReleasePropFilterState();
    g_detailLayoutSelected = false;
    g_axmlExpanded = false;
    g_propFilterQuery.clear(); g_propFilterRaw.clear();
    RetirePaneEditors();
    ReleasePaneSinks();
    g_editRecords.clear(); g_appChanged.clear(); g_dirtyNode = 0; g_propView = DevToolsPropView::Computed; g_propShowAll = false;
    g_bindingLost.clear(); g_linkedRows.clear(); g_linkLost.clear();
    g_sessionAssign.clear(); g_pendingKind.clear(); g_pendingWrites.clear();
    if (g_ctx.propsHostChildren) { g_ctx.propsHostChildren->Release(); g_ctx.propsHostChildren = nullptr; }
    g_selWire = 0; g_selLabel.clear(); g_selBreadcrumb.clear();
    g_selSourceFile.clear(); g_selSourceLine = 0;
    ReleaseTreeRowState();
    g_allTreeNodes.clear(); g_allTreeAppAuthored.clear();
    if (g_treeHostChildren) { g_treeHostChildren->Release(); g_treeHostChildren = nullptr; }
    g_treeA11y.clear();
    // The row palette belongs to the window being torn down. Holding it across a close would leave
    // the next window's rows reading brushes out of a dead XamlRoot.
    for (IInspectable** slot : { &g_palTransparent, &g_palAccent, &g_palPrimary, &g_palSecondary,
                                 &g_palTertiary, &g_palMonoFont, &g_palGlyphFont, &g_palCaption }) {
        if (*slot) { (*slot)->Release(); *slot = nullptr; }
    }
    ForgetRowBrushes();
    for (IInspectable** slot : { &g_tmplHeader, &g_tmplRow, &g_tmplExpRead, &g_tmplExpEdit }) {
        if (*slot) { (*slot)->Release(); *slot = nullptr; }
    }
    g_propExpanded.clear();
    if (g_propRepeater) { reinterpret_cast<IUnknown*>(g_propRepeater)->Release(); g_propRepeater = nullptr; }
    g_propRows.clear(); g_paneItems.clear();
    g_treeFilterQuery.clear(); g_selectedWire = 0; g_removedSelection = {};
    // Release the toolbar-toggle refs and reset filter/pick/focus state. If a mode was active when the window
    // tore down, disable it so the app is not left with a catcher or background focus tracking.
    g_treeAppAuthored.clear();
    if (g_jmxLbl)  { reinterpret_cast<IUnknown*>(g_jmxLbl)->Release();  g_jmxLbl  = nullptr; }
    if (g_jmxBtnCtrl) { reinterpret_cast<IUnknown*>(g_jmxBtnCtrl)->Release(); g_jmxBtnCtrl = nullptr; }
    if (g_pickBtnCtrl) { reinterpret_cast<IUnknown*>(g_pickBtnCtrl)->Release(); g_pickBtnCtrl = nullptr; }
    if (g_focusBtnCtrl) { reinterpret_cast<IUnknown*>(g_focusBtnCtrl)->Release(); g_focusBtnCtrl = nullptr; }
    if (g_pickOnUi) { reinterpret_cast<IUnknown*>(g_pickOnUi)->Release(); g_pickOnUi = nullptr; }
    if (g_focusOnUi) { reinterpret_cast<IUnknown*>(g_focusOnUi)->Release(); g_focusOnUi = nullptr; }
    if (g_focusNoticeUi) { reinterpret_cast<IUnknown*>(g_focusNoticeUi)->Release(); g_focusNoticeUi = nullptr; }
    if (g_focusNoticeTb) { reinterpret_cast<IUnknown*>(g_focusNoticeTb)->Release(); g_focusNoticeTb = nullptr; }
    if (g_treeNoMatchUi) { reinterpret_cast<IUnknown*>(g_treeNoMatchUi)->Release(); g_treeNoMatchUi = nullptr; }
    if (g_treeNoMatchTb) { reinterpret_cast<IUnknown*>(g_treeNoMatchTb)->Release(); g_treeNoMatchTb = nullptr; }
    if (g_pickRoute.IsWindowPickArmed()) { DevToolsOverlay_DisarmPick(); g_pickRoute.CancelWindowPick(); }
    if (g_hoverRevertTimer) { KillTimer(nullptr, g_hoverRevertTimer); g_hoverRevertTimer = 0; }
    if (g_focusActive) { DevToolsOverlay_SetFocusTracking(false); g_focusActive = false; }
    g_jmxActive = false; g_jmxAvailable = false;
    if (g_filterBox) { g_filterBox->Release(); g_filterBox = nullptr; }
    if (g_filterTextBox) { reinterpret_cast<IUnknown*>(g_filterTextBox)->Release(); g_filterTextBox = nullptr; }
    // Release splitter references too: retaining the shell root retains the entire inspector tree.
    if (g_splitPaneFe) { reinterpret_cast<IUnknown*>(g_splitPaneFe)->Release(); g_splitPaneFe = nullptr; }
    if (g_splitHostFe) { reinterpret_cast<IUnknown*>(g_splitHostFe)->Release(); g_splitHostFe = nullptr; }
    g_splitTarget = 0.0;
    g_ctx.rowsFn = nullptr;
    g_ctx.readInputFn = nullptr;
    g_ctx.writeFn = nullptr;
    g_ctx.clearFn = nullptr;
    g_ctx.resolveFn = nullptr;
    g_ctx.bindFn = nullptr;
    g_ctx.sourceFn = nullptr;
    g_ctx.layoutFn = nullptr;
    g_ctx.highlightFn = nullptr;
    g_ctx.wireLiveFn = nullptr;
    g_ctx.censusCountFn = nullptr;
    g_ctx.snapshotFn = nullptr;
    g_ctx.previewFn = nullptr;
    g_treeRefreshing = false;
    ResetCommentsViewState();
    if (g_inspectorXamlRoot) { g_inspectorXamlRoot->Release(); g_inspectorXamlRoot = nullptr; }
    if (g_inspectorContent)  { g_inspectorContent->Release();  g_inspectorContent  = nullptr; }
    if (g_route1WindowInsp)  { g_route1WindowInsp->Release();  g_route1WindowInsp  = nullptr; }
    g_watchdogSawApp = false;
    g_route1WindowHidden = false;
    DevToolsOverlayLog(L"route1.reset teardown complete (gen=%u excluded=%zu)", g_route1Gen, DevToolsTap_ExcludedElementCount());
}
