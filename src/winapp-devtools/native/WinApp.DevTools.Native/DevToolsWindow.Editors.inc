// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
// Part of DevToolsWindow.cpp; included into that translation unit, not compiled on its own.

// After Enter saves a text box, its focus-out handler still holds the text it was built with. Bring it up to
// date so leaving the box later does not count as another edit.
static void ResyncPaneEditor(const std::wstring& path)
{
    for (auto& e : g_paneEditors) {
        if (e.path != path || !e.text || !e.text->box || !g_ctx.readInputFn) continue;
        std::wstring now;
        if (!g_ctx.readInputFn(e.text->box, now)) continue;
        e.text->shown = now;
        e.text->hasShown = true;
        e.text->original = CurrentEditSeed(path);
    }
}

// Only expansion editors use this owning delegate. InitEditor makes it free itself on its last Release.
struct KindEditorSink : DevToolsSinkBase
{
    virtual HRESULT STDMETHODCALLTYPE Invoke(void*, void* args)
    {
        if (!Active()) return S_OK;
        // A write or a focus change can synchronously rebuild this expansion and unsubscribe us.
        // Keep this call's snapshot, controls and delegate alive independently of registration.
        winrt::com_ptr<IUnknown> self, heldRow = rowRoot, heldExpansion = expansionRoot, heldPublisher = publisher;
        self.copy_from(reinterpret_cast<IUnknown*>(this));
        KindCtx active = ctx;
        active.retired = &retired;
        return Run(active, args);
    }
    virtual ~KindEditorSink() = default;
    virtual HRESULT Run(const KindCtx& active, void* args) = 0;
    bool Active() const { return !retired && gen == g_route1Gen && ctx.wire == g_selWire; }
    void InitEditor(const KindCtx& c, const GUID& iid)
    {
        ctx = c;
        if (c.rowFe) rowRoot.copy_from(reinterpret_cast<IUnknown*>(c.rowFe));
        if (c.expFe) expansionRoot.copy_from(reinterpret_cast<IUnknown*>(c.expFe));
        destroy = [](DevToolsSinkBase* base) { delete static_cast<KindEditorSink*>(base); };
        InitSink(iid, g_route1Gen);
    }
    void Retire()
    {
        retired = true;
        ctx.row.reset();
        if (publisher) {
            const HRESULT hr = remove(publisher.get(), token);
            if (FAILED(hr))
                DevToolsOverlayLog(L"route1.props editor '%s' unsubscribe failed hr=0x%08X", ctx.path.c_str(), hr);
            publisher = nullptr;
        }
        rowRoot = nullptr;
        expansionRoot = nullptr;
        ctx.rowFe = ctx.expFe = nullptr;
    }
    KindCtx ctx;
    bool retired = false;
    winrt::com_ptr<IUnknown> rowRoot, expansionRoot, publisher;
    __int64 token = 0;
    HRESULT (*remove)(void*, __int64) = nullptr;
};
static std::vector<KindEditorSink*> g_kindEditorSinks;

static bool WireKindEditor(KindEditorSink* sink, void* publisher,
                           HRESULT (*add)(void*, void*, __int64*), HRESULT (*remove)(void*, __int64))
{
    sink->remove = remove;
    const HRESULT hr = add(publisher, sink, &sink->token);
    if (FAILED(hr)) {
        DevToolsOverlayLog(L"route1.props editor '%s' subscribe failed hr=0x%08X", sink->ctx.path.c_str(), hr);
        sink->Release();
        return false;
    }
    sink->publisher.copy_from(reinterpret_cast<IUnknown*>(publisher));
    g_kindEditorSinks.push_back(sink);
    return true;
}

static void RetireKindEditors(void* rowFe = nullptr)
{
    std::wstring path;
    if (rowFe) {
        for (const auto* sink : g_rowExpandSinks)
            if (sink->rowFe == rowFe) { path = sink->path; break; }
    }
    std::vector<KindEditorSink*> retiring;
    for (size_t i = g_kindEditorSinks.size(); i-- > 0; ) {
        auto* sink = g_kindEditorSinks[i];
        const bool child = !path.empty() && sink->ctx.path.compare(0, path.size() + 1, path + L".") == 0;
        if (rowFe && !(child || sink->ctx.rowFe == rowFe)) continue;
        retiring.push_back(sink);
        g_kindEditorSinks.erase(g_kindEditorSinks.begin() + i);
    }
    // Removing controls or reading their final text can reenter another handler in the retiring batch.
    for (auto* sink : retiring) sink->retired = true;
    for (auto* sink : retiring) {
        if (sink->ctx.expFe) ForgetPaneEditors(sink->ctx.path, sink->ctx.expFe);
        if (sink->ctx.expFe) ReleaseFieldBoxesWhere(std::wstring(), sink->ctx.expFe);
        if (sink->ctx.expFe && sink->ctx.expFe == g_validateExpFe) {
            if (g_validateTimer) KillTimer(nullptr, g_validateTimer);
            g_validateTimer = 0;
            g_validateExpFe = nullptr;
        }
        sink->Retire();
        sink->Release();
    }
}

// Restore uses the same subscription lifetime, without retaining a property snapshot.
struct BindRestoreSink : KindEditorSink
{
    enum class Choice { Request, Confirm, Cancel };
    HRESULT Run(const KindCtx& ctx, void*) override
    {
        if (choice != Choice::Request) {
            DiagAnswer* answer = DiagFind(ctx.path);
            DevToolsJson action;
            if (!answer || !DevToolsJsonParse(answer->action, action) ||
                action.GetString(L"state") != L"confirmation-required") return S_OK;
            if (choice == Choice::Confirm && InterlockedCompareExchange(&g_diagRestoreBusy, 1, 0) != 0) {
                SetStatusText(L"Another binding Restore is running. Try confirming again when it finishes");
                return S_OK;
            }
            answer->action.clear();
            if (void* panel = PaneRowChild(ctx.path, L"PBindRestoreConfirm")) {
                DevToolsPutVisibility(panel, 1);
                reinterpret_cast<IUnknown*>(panel)->Release();
            }
            if (choice == Choice::Cancel) {
                SetStatusText(L"Cancelled Restore binding on " + ctx.path + L". No bindings were changed");
                return S_OK;
            }
        }
        if (choice == Choice::Request && InterlockedCompareExchange(&g_diagRestoreBusy, 1, 0) != 0) return S_OK;
        SetStatusText(L"Restoring the binding on " + ctx.path + L"...");
        if (!StartDiag(ctx.path, choice == Choice::Confirm ? L"restoreconfirmed" : L"restore")) {
            InterlockedExchange(&g_diagRestoreBusy, 0);
            SetStatusText(L"Could not start restoring " + ctx.path);
        }
        return S_OK;
    }
    void Init(const std::wstring& path, Choice action = Choice::Request, void* rowFe = nullptr)
    {
        KindCtx c; c.path = path; c.wire = g_selWire; c.rowFe = rowFe;
        choice = action;
        InitEditor(c, IID_RoutedEventHandler_Del);
    }
    Choice choice = Choice::Request;
};

// A KIND was selected in the dropdown. It STAGES -- nothing is written. That is the whole of Q4: opening this
// list to see what is available must not destroy a live binding, and a kind with no content yet is not a
// valid state to apply.
struct KindSelectSink : KindEditorSink
{
    HRESULT Run(const KindCtx& ctx, void*) override
    {
        if (!ctx.row || !sel) return S_OK;
        int idx = -1;
        DevToolsGetSelectedIndex(sel, &idx);
        if (!Active()) return S_OK;
        if (idx < 0 || idx >= kDevToolsKindCount) return S_OK;
        const DevToolsKind chosen = (DevToolsKind)idx;
        const DevToolsKind current = CurrentKindOf(*ctx.row, ctx.path);
        if (chosen == DevToolsKind::XBind) {
            // The item is disabled, so this is unreachable through the UI; if a future template change made it
            // selectable, snapping back is better than staging something that can never be applied.
            SetStatusText(L"An {x:Bind} cannot be created at runtime");
            DevToolsAbi<DevToolsXCP::ISelector>(sel)->put_SelectedIndex((int)StagedOrCurrentKind(*ctx.row, ctx.path));
            return S_OK;
        }
        if (chosen == current) PendingKindErase(ctx.path);
        else                   PendingKindSet(ctx.path, chosen);
        RebuildExpansion(ctx.rowFe, *ctx.row, ctx.path, ctx.edit);
        return S_OK;
    }
    void Init(const KindCtx& c, void* selector)
    {
        sel = selector;
        InitEditor(c, IID_SelectionChanged_Del);
    }
    void* sel = nullptr;
};

struct KindApplySink : KindEditorSink
{
    HRESULT Run(const KindCtx& ctx, void*) override
    {
        // A late focus-out after the selection moved would otherwise write this element's edit to the new one.
        if (gen != g_route1Gen || !ctx.row || retired || ctx.wire != g_selWire) return S_OK;
        CommitKind(ctx, true);
        return S_OK;
    }
    void Init(const KindCtx& c) { InitEditor(c, IID_RoutedEventHandler_Del); }
};
struct KindCancelSink : KindEditorSink
{
    HRESULT Run(const KindCtx& ctx, void*) override
    {
        if (gen != g_route1Gen || !ctx.row) return S_OK;
        PendingKindErase(ctx.path);
        RebuildExpansion(ctx.rowFe, *ctx.row, ctx.path, ctx.edit);
        if (gen == g_route1Gen && ctx.wire == g_selWire) SetStatusText(L"Cancelled");
        return S_OK;
    }
    void Init(const KindCtx& c) { InitEditor(c, IID_RoutedEventHandler_Del); }
};

// The {x:Bind} EXIT. It stages {Binding} -- it does not apply it -- so the user sees the pre-filled path and
// the banner naming what a graft does before anything happens. That is the whole difference from the round-9
// design, where the same graft happened as a side effect of typing and had to be warned about after the fact.
struct XBindExitSink : KindEditorSink
{
    HRESULT Run(const KindCtx& ctx, void*) override
    {
        if (gen != g_route1Gen || !ctx.row) return S_OK;
        PendingKindSet(ctx.path, DevToolsKind::Binding);
        RebuildExpansion(ctx.rowFe, *ctx.row, ctx.path, ctx.edit);
        return S_OK;
    }
    void Init(const KindCtx& c) { InitEditor(c, IID_RoutedEventHandler_Del); }
};

// Focus reveals the same explanation as the tooltip for keyboard/touch access.
// The invocation holds the expansion root; retirement makes queued callbacks inert.
struct XBindInfoRevealSink : KindEditorSink
{
    HRESULT Run(const KindCtx&, void*) override
    {
        if (gen != g_route1Gen || !target) return S_OK;
        ShowEl(target, show);
        return S_OK;
    }
    void Init(const KindCtx& c, IInspectable* t, bool s)
    {
        target = t;
        show = s;
        InitEditor(c, IID_RoutedEventHandler_Del);
    }
    IInspectable* target = nullptr;
    bool show = false;
};

// Whether closing the color picker writes its color: not when Esc closed it, and not when nothing changed.
static bool ColorPickerApplies(bool escaped, const std::wstring& chosen, const std::wstring& shown)
{
    return !escaped && _wcsicmp(chosen.c_str(), shown.c_str()) != 0;
}

// A picker closing after the selection moved must not touch its hex box: the row may have been reused for another
// property, and the box now shows that property's value.
static bool ColorPickerTargetLive(const LostFocusSink& commit)
{
    return !commit.retired && !commit.detached && commit.selWire == g_selWire;
}

struct KindKeySink : KindEditorSink
{
    HRESULT Run(const KindCtx& ctx, void* args) override
    {
        if (gen != g_route1Gen || !ctx.row || !args || ctx.wire != g_selWire) return S_OK;
        int key = 0;
        if (FAILED(DevToolsGetKey(args, &key))) return S_OK;
        if (!Active()) return S_OK;
        if (key == 13 /*Enter*/) {
            if (resourceQuery) return S_OK; // AutoSuggestBox distinguishes choosing a suggestion from submitting text.
            if (DevToolsEditText::StartsNewLine(multiline, (GetKeyState(VK_SHIFT) & 0x8000) != 0,
                    (GetKeyState(VK_CONTROL) & 0x8000) != 0)) return S_OK;
            DevToolsPutHandled(args, true);
            const unsigned seq = g_commitSeq;
            CommitKind(ctx);
            if (Active() && seq != g_commitSeq && DevToolsWriteLanded(g_lastCommitOc)) ResyncPaneEditor(ctx.path);
        }
        else if (key == 27 /*Escape*/ && PendingKindFind(ctx.path)) {
            if (resourceQuery) {
                if (IInspectable* el = FindInRow(ctx.expFe, L"PResKey")) {
                    winrt::Windows::Foundation::IInspectable object{nullptr};
                    winrt::attach_abi(object, el);
                    auto suggest = object.try_as<DevToolsXC::IAutoSuggestBox>();
                    if (suggest && suggest.IsSuggestionListOpen()) return S_OK;
                }
            }
            DevToolsPutHandled(args, true);
            PendingKindErase(ctx.path);
            RebuildExpansion(ctx.rowFe, *ctx.row, ctx.path, ctx.edit);
        }
        return S_OK;
    }
    void Init(const KindCtx& c, bool lines = false, bool resource = false)
    { InitEditor(c, IID_KeyEventHandler_Del); multiline = lines; resourceQuery = resource; }
    bool multiline = false;
    bool resourceQuery = false;
};

struct ExpBackgroundFocusSink : KindEditorSink
{
    HRESULT Run(const KindCtx&, void*) override
    {
        if (gen != g_route1Gen || !target) return S_OK;
        bool moved = false;
        DevToolsFocus(target, 1 /*Pointer*/, &moved);
        return S_OK;
    }
    // The executing invocation holds the expansion that owns this target.
    void Init(const KindCtx& c, void* focusTargetUi)
    { target = focusTargetUi; InitEditor(c, IID_PointerEventHandler_Del); }
    void* target = nullptr;
};

struct PathValidateSink : KindEditorSink
{
    HRESULT Run(const KindCtx& ctx, void*) override
    {
        std::wstring text;
        if (box && g_ctx.readInputFn && g_ctx.readInputFn(box, text) && Active())
            ValidateOnType(ctx.path, text);
        return S_OK;
    }
    void Init(const KindCtx& c, IInspectable* b)
    {
        box = b;
        g_validateExpFe = c.expFe;
        InitEditor(c, IID_TextChanged_Del);
    }
    IInspectable* box = nullptr; // the expansion root keeps it alive during a callback
};

// Contains-matching, so typing "Primary" finds TextFillColorPrimaryBrush. Keeps the candidates' order.
static std::vector<std::wstring> FilterResourceKeys(const std::vector<std::wstring>& keys, std::wstring query)
{
    std::transform(query.begin(), query.end(), query.begin(), towlower);
    std::vector<std::wstring> matches;
    for (const auto& key : keys) {
        std::wstring folded = key;
        std::transform(folded.begin(), folded.end(), folded.begin(), towlower);
        if (folded.find(query) != std::wstring::npos) matches.push_back(key);
    }
    return matches;
}

// Pointer and keyboard suggestion choices fill the field, never the running app.
struct ResSuggestSink : DevToolsSinkBase
{
    virtual HRESULT STDMETHODCALLTYPE Invoke(void* sender, void* args)
    {
        if (gen != g_route1Gen || !sender || !args) return S_OK;
        try {
            DevToolsXC::IAutoSuggestBox box{nullptr};
            DevToolsXC::IAutoSuggestBoxSuggestionChosenEventArgs chosen{nullptr};
            winrt::copy_from_abi(box, sender);
            winrt::copy_from_abi(chosen, args);
            box.Text(winrt::unbox_value<winrt::hstring>(chosen.SelectedItem()));
        } catch (const winrt::hresult_error& e) {
            DevToolsOverlayLog(L"route1.props resource suggestion failed hr=0x%08X", e.code().value);
        }
        return S_OK;
    }
    void Init()
    {
        InitSink(DevToolsIid<winrt::Windows::Foundation::TypedEventHandler<DevToolsXC::AutoSuggestBox,
            DevToolsXC::AutoSuggestBoxSuggestionChosenEventArgs>>(), g_route1Gen);
    }
};

static void SetResourceNote(void* expansion, const ResourceKeys& candidates, bool anyMatch)
{
    if (IInspectable* note = FindInRow(expansion, L"PResNote")) {
        SetTextOn(note, !g_ctx.resolveFn
            ? L"This build cannot assign resources."
            : candidates.partial
                ? L"Some resources could not be listed. You can still type a key and press Enter."
                : !anyMatch
                    ? L"No matching keys. Type a key from your app's resources and press Enter."
                    : L"Choose a key or type one, then press Enter to apply it.");
        note->Release();
    }
}

using ResourceKeyChangedEventHandler = winrt::Windows::Foundation::TypedEventHandler<DevToolsXC::AutoSuggestBox,
    DevToolsXC::AutoSuggestBoxTextChangedEventArgs>;

// Any new key makes the last lookup error stale. Only typing refilters, so choosing a suggestion closes the list.
// A delegate rather than a sink: the editor owns it, so its snapshot of up to 4096 keys is freed with the editor.
static ResourceKeyChangedEventHandler ResourceKeyChangedHandler(void* expansion, std::wstring path, ResourceKeys candidates)
{
    return [expansion, path = std::move(path), candidates = std::move(candidates),
            gen = g_route1Gen, wire = g_selWire](const DevToolsXC::AutoSuggestBox& box,
                                                 const DevToolsXC::AutoSuggestBoxTextChangedEventArgs& args) {
        if (gen != g_route1Gen || wire != g_selWire) return;
        SetResourceError(expansion, path, L"");
        if (!box || !args) return;
        try {
            if (args.Reason() != DevToolsXC::AutoSuggestionBoxTextChangeReason::UserInput) return;
            const auto matches = FilterResourceKeys(candidates.keys, std::wstring(box.Text()));
            SetResourceNote(expansion, candidates, !matches.empty());
            auto items = winrt::single_threaded_vector<winrt::Windows::Foundation::IInspectable>();
            for (const auto& key : matches) items.Append(winrt::box_value(key));
            box.ItemsSource(items);
            box.IsSuggestionListOpen(items.Size() > 0);
        } catch (const winrt::hresult_error& e) {
            DevToolsOverlayLog(L"route1.props resource filtering failed hr=0x%08X", e.code().value);
        }
    };
}

struct ResQuerySink : DevToolsSinkBase
{
    virtual HRESULT STDMETHODCALLTYPE Invoke(void*, void* args)
    {
        if (gen != g_route1Gen || !ctx.row || !args || ctx.wire != g_selWire) return S_OK;
        try {
            DevToolsXC::IAutoSuggestBoxQuerySubmittedEventArgs submitted{nullptr};
            winrt::copy_from_abi(submitted, args);
            if (!submitted.ChosenSuggestion()) CommitKind(ctx);
        } catch (const winrt::hresult_error& e) {
            DevToolsOverlayLog(L"route1.props resource submission failed hr=0x%08X", e.code().value);
        }
        return S_OK;
    }
    void Init(const KindCtx& c)
    {
        ctx = c;
        InitSink(DevToolsIid<winrt::Windows::Foundation::TypedEventHandler<DevToolsXC::AutoSuggestBox,
            DevToolsXC::AutoSuggestBoxQuerySubmittedEventArgs>>(), g_route1Gen);
    }
    KindCtx ctx;
};

// Write a test value THROUGH a TwoWay binding to its SOURCE. Deliberately an action and not a field: it
// changes the app's DATA rather than its appearance, and looking like value editing is exactly the ambiguity
// the kind-specific editor removed. The binding survives -- and that is asserted by the agent's read-back
// rather than assumed, because the obvious route (a local write on the target) demonstrably does not.
struct WriteToSourceSink : KindEditorSink
{
    HRESULT Run(const KindCtx& ctx, void*) override
    {
        if (gen != g_route1Gen || !ctx.row) return S_OK;
        const auto value = ReadBox(ctx.expFe, L"PWriteVal");
        if (Active()) ApplyWriteToSource(ctx.path, value);
        return S_OK;
    }
    void Init(const KindCtx& c) { InitEditor(c, IID_RoutedEventHandler_Del); }
};

// Unset editors say which value is absent instead of showing runtime sentinel tokens as editable text.
static std::wstring RowShownValue(const DevToolsCardRow& r)
{
    std::wstring shown = r.value;
    const bool unset = r.valueState == L"unset";
    if (unset)                              shown = L"Auto";
    else if (r.valueState == L"null")       shown = L"(null)";
    else if (r.valueState == L"unresolved") shown = ShortType(r.value.empty() ? r.type : r.value);
    else if (shown.empty() && ShortType(r.type) != L"String") shown = RowAuthoredLiteral(r);
    const bool noValue = RowValueIsMissing(r);
    if (noValue && shown.size() > 2 && shown.front() == L'{' && shown.back() == L'}')
        shown = shown.substr(1, shown.size() - 2);
    if (r.source == kDevToolsReadLiveEditSource && !r.liveResourceKind.empty())
        shown += L" [" + OriginLabel(r) + L"]";
    return shown;
}

static std::wstring RowAccessibleName(const DevToolsCardRow& r, const std::wstring& path)
{
    const auto shown = RowShownValue(r);
    return path + L", " + (shown.empty() ? L"(empty)" : shown);
}

static void NamePropertyHeader(IInspectable* header, const DevToolsCardRow& r, const std::wstring& path)
{
    SetAutomationTextOn(header, RowAccessibleName(r, path), path + L" value", L"");
}

// The brush each text palette donor had when a row first copied it. Row copies keep that brush after a theme
// change, so RecolorPaneRows looks for it and swaps in the donor's new brush.
struct RowBrushSlot { IInspectable** donor; DevToolsXM::Brush copied; };
static RowBrushSlot g_rowBrushes[] = {
    { &g_palPrimary, nullptr }, { &g_palSecondary, nullptr }, { &g_palTertiary, nullptr },
};

static void ForgetRowBrushes()
{
    for (RowBrushSlot& slot : g_rowBrushes) slot.copied = nullptr;
}

// The palette slots hold donor TextBlocks, not brushes. put_Foreground rejects a TextBlock, so copy the
// donor's current brush instead. The copy does not follow a later theme change; RecolorPaneRows fixes that.
static void PutDonorForeground(void* textBlock, IInspectable* donor)
{
    if (!textBlock || !donor) return;
    void* donorText = nullptr;
    if (FAILED(donor->QueryInterface(DevToolsIid<DevToolsXC::ITextBlock>(), &donorText)) || !donorText) return;
    IInspectable* brush = nullptr;
    if (SUCCEEDED(DevToolsGetTextForeground(donorText, &brush)) && brush) {
        DevToolsPutTextForeground(textBlock, brush);
        for (RowBrushSlot& slot : g_rowBrushes) {
            if (*slot.donor != donor || slot.copied) continue;
            try { slot.copied = TreeObject<DevToolsXM::Brush>(brush); } catch (const winrt::hresult_error&) {}
        }
        brush->Release();
    }
    reinterpret_cast<IUnknown*>(donorText)->Release();
}

static void RecolorPaneText(DevToolsX::DependencyObject const& node,
                            std::vector<std::pair<DevToolsXM::Brush, DevToolsXM::Brush>> const& swaps)
{
    if (const auto text = node.try_as<DevToolsXC::TextBlock>()) {
        const auto foreground = text.Foreground();
        for (const auto& [from, to] : swaps) {
            if (foreground == from) { text.Foreground(to); break; }
        }
    }
    const int count = DevToolsXM::VisualTreeHelper::GetChildrenCount(node);
    for (int i = 0; i < count; ++i) RecolorPaneText(DevToolsXM::VisualTreeHelper::GetChild(node, i), swaps);
}

// Repaint property rows after a theme change without rebuilding them, so an open editor and its draft stay.
// Only text that still holds a brush copied from the old theme's palette changes.
static void RecolorPaneRows()
{
    std::vector<std::pair<DevToolsXM::Brush, DevToolsXM::Brush>> swaps;
    try {
        for (RowBrushSlot& slot : g_rowBrushes) {
            if (!slot.copied || !*slot.donor) continue;
            const auto current = TreeObject<DevToolsXC::TextBlock>(*slot.donor).Foreground();
            if (!current || current == slot.copied) continue;
            swaps.emplace_back(slot.copied, current);
            slot.copied = current;
        }
        if (!swaps.empty() && g_propRepeater)
            RecolorPaneText(TreeObject<DevToolsX::DependencyObject>(g_propRepeater), swaps);
    } catch (const winrt::hresult_error& error) {
        DevToolsOverlayLog(L"route1.props recolor failed hr=0x%08X", error.code().value);
    }
}

static bool ParseArgbHex(const std::wstring& hex, uint32_t& argb)
{
    if (hex.size() != 9 || hex[0] != L'#') return false;
    wchar_t* end = nullptr;
    argb = static_cast<uint32_t>(wcstoul(hex.c_str() + 1, &end, 16));
    return end == hex.c_str() + 9;
}

// Swap a brush the pane's markup set locally if its color is one the old theme inlined. Values that come from a
// control template or a live resource are not local, so they keep following the theme on their own.
static void RecolorLocalBrush(DevToolsX::DependencyObject const& node, DevToolsX::DependencyProperty const& property,
                              std::vector<std::pair<uint32_t, uint32_t>> const& swaps)
{
    const auto brush = node.ReadLocalValue(property).try_as<DevToolsXM::SolidColorBrush>();
    if (!brush) return;
    const auto c = brush.Color();
    const uint32_t argb = (uint32_t(c.A) << 24) | (uint32_t(c.R) << 16) | (uint32_t(c.G) << 8) | c.B;
    for (const auto& [from, to] : swaps) {
        if (argb != from) continue;
        node.SetValue(property, DevToolsXM::SolidColorBrush{ winrt::Windows::UI::Color{
            uint8_t(to >> 24), uint8_t(to >> 16), uint8_t(to >> 8), uint8_t(to) } });
        return;
    }
}

static void RecolorInlines(DevToolsXDoc::InlineCollection const& inlines, std::vector<std::pair<uint32_t, uint32_t>> const& swaps)
{
    for (auto const& item : inlines) {
        RecolorLocalBrush(item, DevToolsXDoc::TextElement::ForegroundProperty(), swaps);
        if (const auto span = item.try_as<DevToolsXDoc::Span>()) RecolorInlines(span.Inlines(), swaps);
    }
}

static void RecolorLiteralTree(DevToolsX::DependencyObject const& node, std::vector<std::pair<uint32_t, uint32_t>> const& swaps)
{
    namespace Shapes = winrt::Microsoft::UI::Xaml::Shapes;
    if (const auto text = node.try_as<DevToolsXC::TextBlock>()) {
        RecolorLocalBrush(node, DevToolsXC::TextBlock::ForegroundProperty(), swaps);
        RecolorInlines(text.Inlines(), swaps);
    } else if (node.try_as<DevToolsXC::Control>()) {
        RecolorLocalBrush(node, DevToolsXC::Control::ForegroundProperty(), swaps);
        RecolorLocalBrush(node, DevToolsXC::Control::BackgroundProperty(), swaps);
        RecolorLocalBrush(node, DevToolsXC::Control::BorderBrushProperty(), swaps);
    } else if (node.try_as<DevToolsXC::Border>()) {
        RecolorLocalBrush(node, DevToolsXC::Border::BackgroundProperty(), swaps);
        RecolorLocalBrush(node, DevToolsXC::Border::BorderBrushProperty(), swaps);
    } else if (node.try_as<DevToolsXC::Panel>()) {
        RecolorLocalBrush(node, DevToolsXC::Panel::BackgroundProperty(), swaps);
    } else if (node.try_as<DevToolsXC::IconElement>()) {
        RecolorLocalBrush(node, DevToolsXC::IconElement::ForegroundProperty(), swaps);
    } else if (node.try_as<Shapes::Shape>()) {
        RecolorLocalBrush(node, Shapes::Shape::FillProperty(), swaps);
        RecolorLocalBrush(node, Shapes::Shape::StrokeProperty(), swaps);
    }
    const int count = DevToolsXM::VisualTreeHelper::GetChildrenCount(node);
    for (int i = 0; i < count; ++i) RecolorLiteralTree(DevToolsXM::VisualTreeHelper::GetChild(node, i), swaps);
}

// The pane's markup has theme resources baked in as fixed colors (InlineResourceLiterals). After a theme change,
// repaint those colors in place, so the layout box, notes and notices follow the theme and open editors stay.
static void RecolorPaneLiterals()
{
    std::vector<std::pair<uint32_t, uint32_t>> swaps;
    for (const auto& [before, after] : RefreshResourceLiterals()) {
        uint32_t from = 0, to = 0;
        if (ParseArgbHex(before, from) && ParseArgbHex(after, to)) swaps.emplace_back(from, to);
    }
    if (swaps.empty() || !g_ctx.propsHostChildren) return;
    try {
        for (auto const& child : TreeObject<DevToolsUIElementVector>(g_ctx.propsHostChildren))
            RecolorLiteralTree(child, swaps);
    } catch (const winrt::hresult_error& error) {
        DevToolsOverlayLog(L"route1.props literal recolor failed hr=0x%08X", error.code().value);
    }
}

static void PopulateRowValue(IInspectable* v, const DevToolsCardRow& r, const std::wstring& path)
{
    SetTextOn(v, RowShownValue(r));
    SetAutomationTextOn(v, RowAccessibleName(r, path), path + L" shown", L"");
    const bool noValue = RowValueIsMissing(r);
    void* tb = nullptr;
    if (SUCCEEDED(v->QueryInterface(DevToolsIid<DevToolsXC::ITextBlock>(), &tb)) && tb) {
        PutDonorForeground(tb, noValue ? g_palSecondary : g_palPrimary);
        DevToolsPutFontStyle(tb, noValue ? 2 /*Italic*/ : 0 /*Normal*/);
        reinterpret_cast<IUnknown*>(tb)->Release();
    }
}

// Populate top-level and child rows through one path/edit map. Collapsed-state signals use
// type styles, not fills that High Contrast can replace.
static void PopulateRowLine(void* fe, const DevToolsCardRow& r, const std::wstring& path, int edit)
{
    // The NAME, always in the secondary brush so the value reads first. A value set on this element gets bold
    // so "what I set" pops out of the defaulted majority; an UNSET one goes italic. Weight and style carry
    // that difference because both survive High Contrast.
    const bool setHere = !r.authoredKind.empty() || SourceIsSetHere(r.source);
    const bool unset   = r.valueState == L"unset";
    if (IInspectable* n = FindInRow(fe, L"PName")) {
        SetTextOn(n, r.name);
        void* tb = nullptr;
        if (SUCCEEDED(n->QueryInterface(DevToolsIid<DevToolsXC::ITextBlock>(), &tb)) && tb) {
            DevToolsPutTextFontWeight(tb, setHere ? 700 : 400);
            DevToolsPutFontStyle(tb, unset ? 2 /*Italic*/ : 0 /*Normal*/);
            PutDonorForeground(tb, g_palSecondary);
            reinterpret_cast<IUnknown*>(tb)->Release();
        }
        n->Release();
    }

    // The changed MARKER states a fact; it is not an action, and its name must not read as one.
    if (IInspectable* d = FindInRow(fe, L"PDot"))
        { SetAutomationTextOn(d, path + L" changed", L"", L""); d->Release(); }

    if (IInspectable* v = FindInRow(fe, L"PValue")) {
        PopulateRowValue(v, r, path);
        v->Release();
    }

    if (IInspectable* d = FindInRow(fe, L"PDot")) {
        ShowEl(d, DirtyHas(path));
        d->Release();
    }

    const bool expandable = RowHasExpansion(r, path, edit);
    std::shared_ptr<const DevToolsCardRow> shared;
    if (expandable) shared = std::make_shared<const DevToolsCardRow>(r);
    if (IInspectable* header = FindInRow(fe, L"PHeader")) {
        NamePropertyHeader(header, r, path);
        void* control = nullptr;
        if (!expandable && SUCCEEDED(header->QueryInterface(DevToolsIid<DevToolsXC::IControl>(), &control)) && control) {
            DevToolsPutIsEnabled(control, false);
            reinterpret_cast<IUnknown*>(control)->Release();
        }
        void* expander = nullptr;
        if (expandable && SUCCEEDED(header->QueryInterface(DevToolsIid<DevToolsXC::IExpander>(), &expander)) && expander) {
            WireRowExpansion(shared, path, edit, fe, expander);
            reinterpret_cast<IUnknown*>(expander)->Release();
        }
        header->Release();
    }

    if (expandable && PropIsExpanded(r.name)) {
        if (EnsureExpansion(fe, r, path, edit)) ApplyRowExpansionState(fe, path, true);
    }
}

static void NameKindItems(IInspectable* combo, const std::wstring& path)
{
    if (!combo) return;
    void* ic = nullptr;
    if (FAILED(combo->QueryInterface(DevToolsIid<DevToolsXC::IItemsControl>(), &ic)) || !ic) return;
    IInspectable* raw = nullptr;
    void* items = nullptr;
    if (SUCCEEDED(DevToolsAbi<DevToolsXC::IItemsControl>(ic)->get_Items(reinterpret_cast<void**>(&raw))) && raw) {
        raw->QueryInterface(
            DevToolsIid<winrt::Windows::Foundation::Collections::IVector<winrt::Windows::Foundation::IInspectable>>(),
            &items);
        raw->Release();
    }
    reinterpret_cast<IUnknown*>(ic)->Release();
    if (!items) return;
    for (int i = 0; i < kDevToolsKindCount; ++i) {
        IInspectable* item = nullptr;
        if (FAILED(DevToolsVecGetAt(reinterpret_cast<IInspectable*>(items), (unsigned)i, &item)) || !item) continue;
        const bool xbind = ((DevToolsKind)i == DevToolsKind::XBind);
        if (xbind) {
            void* ctl = nullptr;
            if (SUCCEEDED(item->QueryInterface(DevToolsIid<DevToolsXC::IControl>(), &ctl)) && ctl) {
                DevToolsPutIsEnabled(ctl, false);
                reinterpret_cast<IUnknown*>(ctl)->Release();
            }
            SetAutomationTextOn(item, std::wstring(L"{x:Bind} unavailable for ") + path + L" - " + kXBindWhy,
                                L"", L"");
        } else {
            SetAutomationTextOn(item, L"Make " + path + L" a " + KindLabel((DevToolsKind)i), L"", L"");
        }
        item->Release();
    }
    reinterpret_cast<IUnknown*>(items)->Release();
}

// An empty text clears the placeholder: a reused editor may still show the previous property's.
static void SetPlaceholderOn(IInspectable* el, const std::wstring& text)
{
    if (!el) return;
    void* tx = nullptr;
    if (SUCCEEDED(el->QueryInterface(DevToolsIid<DevToolsXC::ITextBox>(), &tx)) && tx) {
        HSTRING h = MakeStr(text);
        DevToolsPutPlaceholderText(tx, h);
        WindowsDeleteString(h);
        reinterpret_cast<IUnknown*>(tx)->Release();
    }
}

// Editor part names are shared by automation wiring and live kind selection; keep the taxonomy in one place.
static const wchar_t* const kAllEditorParts[] =
    { L"PEdit", L"PToggle", L"PCombo", L"PHex", L"PResKey", L"PPath", L"PXExpr" };

// Only the visible editor gets the stable accessible name; collapsed alternatives stay out of UIA.
static void NameTheEditor(void* fe, const std::wstring& path, const wchar_t* primary)
{
    if (!primary) return;
    bool named = false;
    for (const wchar_t* nm : kAllEditorParts) {
        if (wcscmp(nm, primary) != 0) continue;
        if (IInspectable* e = FindInRow(fe, nm)) {
            if (wcscmp(primary, L"PResKey") == 0) {
                SetAutomationTextOn(e, path + L" resource suggestions", path + L" resource suggestions", L"");
                try {
                    const auto box = TreeObject<DevToolsXC::AutoSuggestBox>(e);
                    auto nameInput = [name = path + L" editor"](auto const& sender, auto const&) {
                        const auto input = TreeDescendant<DevToolsXC::TextBox>(
                            sender.template as<DevToolsX::DependencyObject>());
                        if (input) {
                            DevToolsTreeA::AutomationProperties::SetName(input, name);
                            DevToolsTreeA::AutomationProperties::SetAutomationId(input, name);
                        } else {
                            DevToolsOverlayLog(L"route1.props resource input missing for '%s'", name.c_str());
                        }
                    };
                    const auto loadedToken = box.Loaded(nameInput);
                    TrackPaneEvent(path, [box, loadedToken] { box.Loaded(loadedToken); });
                    if (box.IsLoaded()) {
                        box.ApplyTemplate();
                        nameInput(box, nullptr);
                    }
                } catch (const winrt::hresult_error& error) {
                    DevToolsOverlayLog(L"route1.props resource input naming failed hr=0x%08X", error.code().value);
                }
            } else {
                SetAutomationTextOn(e, path + L" editor", path + L" editor", L"");
            }
            e->Release();
            named = true;
        }
        break;
    }
    // a primary part that is not in the expansion is a row whose editor cannot be addressed by name,
    // which is indistinguishable from a row that has no editor at all until someone tries to drive it.
    if (!named)
        DevToolsOverlayLog(L"route1.props MISS: '%s' named editor part %s is not in the expansion",
                      path.c_str(), primary);
}

static void PopulateColorSwatch(IInspectable* swatch, const std::wstring& value)
{
    if (!IsHexColor(value)) return;
    IInspectable* brush = nullptr;
    const HRESULT hr = LoadMarkupWin(L"<SolidColorBrush xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Color=\""
                                    + value + L"\"/>", &brush);
    if (SUCCEEDED(hr) && brush) {
        void* border = nullptr;
        if (SUCCEEDED(swatch->QueryInterface(DevToolsIid<DevToolsXC::IBorder>(), &border)) && border) {
            const HRESULT put = DevToolsPutBorderBackground(border, brush);
            if (FAILED(put)) DevToolsOverlayLog(L"route1.props swatch refresh failed hr=0x%08X", put);
            reinterpret_cast<IUnknown*>(border)->Release();
        }
        brush->Release();
    } else {
        DevToolsOverlayLog(L"route1.props swatch brush load failed hr=0x%08X", hr);
    }
}

static void PopulateKindEditor(void* fe, const DevToolsCardRow& r, const std::wstring& path, int edit,
                               DevToolsKind kind, const KindCtx& ctx)
{
    static const wchar_t* const kBlocks[] =
        { L"PEdText", L"PEdBool", L"PEdEnum", L"PEdColor", L"PEdFields", L"PEdRes", L"PEdBind", L"PEdXBind" };
    const wchar_t* show = L"PEdText";
    const wchar_t* primary = L"PEdit";

    if (kind == DevToolsKind::XBind)            { show = L"PEdXBind"; primary = L"PXExpr"; }
    else if (kind == DevToolsKind::Binding)     { show = L"PEdBind";  primary = L"PPath"; }
    else if (KindIsResource(kind))         { show = L"PEdRes";   primary = L"PResKey"; }
    else {
        // LITERAL -> the tap's editKind, which is the ONE taxonomy for "how do I render and edit this?"
        // (DevToolsRead.h:78-88). "none" falls back to a plain text box, which is what the header says a surface
        // must do when the value has no structured shape but the property is still settable.
        const std::wstring ek = r.editKind;
        if (ek == L"bool")        { show = L"PEdBool";   primary = L"PToggle"; }
        else if (ek == L"enum")   { show = L"PEdEnum";   primary = L"PCombo"; }
        else if (ek == L"color")  { show = L"PEdColor";  primary = L"PHex"; }
        // "fields" has no single templated editor -- its boxes are created per label off the wire -- so the
        // "<prop> editor" name goes on the FIRST box, in the loop that makes them.
        else if (ek == L"fields") { show = L"PEdFields"; primary = nullptr; }
    }
    for (const wchar_t* b : kBlocks) {
        if (IInspectable* el = FindInRow(fe, b)) { ShowEl(el, wcscmp(b, show) == 0); el->Release(); }
    }

    auto wireKeys = [&](const wchar_t* name, bool multiline = false, bool resourceQuery = false) {
        if (IInspectable* el = FindInRow(fe, name)) {
            void* ui = nullptr;
            if (SUCCEEDED(el->QueryInterface(DevToolsIid<DevToolsX::IUIElement>(), &ui)) && ui) {
                KindKeySink* ks = new KindKeySink(); ks->Init(ctx, multiline, resourceQuery);
                WireKindEditor(ks, ui, DevToolsAddPreviewKeyDown, DevToolsRemovePreviewKeyDown);
                reinterpret_cast<IUnknown*>(ui)->Release();
            }
            el->Release();
        }
    };

    switch (kind) {
    case DevToolsKind::XBind: {
        const std::wstring expr = r.authored.empty()
            ? std::wstring(L"{x:Bind ...}  (the source for this element could not be read)")
            : r.authored;
        if (IInspectable* e = FindInRow(fe, L"PXExpr")) { SetTextOn(e, expr); e->Release(); }
        static const wchar_t* const kXBindHeadline =
            L"{x:Bind} is compiled at build time, so it cannot be edited here.";
        static const wchar_t* const kXBindDetail =
            L"An {x:Bind} is compiled into generated code when the app is built, and the runtime exposes no "
            L"way to create or change one.\n\n"
            L"Choosing {Binding} installs a temporary runtime binding. Generated compiled-binding updates "
            L"can overwrite it. Your .xaml is not changed.";
        if (IInspectable* e = FindInRow(fe, L"PXWhy")) { SetTextOn(e, kXBindHeadline); e->Release(); }
        if (IInspectable* t = FindInRow(fe, L"PXInfoText")) {
            SetTextOn(t, kXBindDetail);
            ShowEl(t, false);
            SetAutomationTextOn(t, L"Why " + path + L" cannot be edited", L"", L"");
            if (IInspectable* b = FindInRow(fe, L"PXInfo")) {
                // Named per row: thirty realized rows must not put thirty elements called "More information"
                // into a UIA namespace this window shares with the in-app overlay.
                SetAutomationTextOn(b, L"Why " + path + L" cannot be edited, and what switching to a Binding does",
                                    L"", L"");
                void* ui = nullptr;
                if (SUCCEEDED(b->QueryInterface(DevToolsIid<DevToolsX::IUIElement>(), &ui)) && ui) {
                    XBindInfoRevealSink* on = new XBindInfoRevealSink();  on->Init(ctx, t, true);
                    XBindInfoRevealSink* off = new XBindInfoRevealSink(); off->Init(ctx, t, false);
                    WireKindEditor(on, ui, DevToolsAddGotFocus, DevToolsRemoveGotFocus);
                    WireKindEditor(off, ui, DevToolsAddLostFocus, DevToolsRemoveLostFocus);
                    reinterpret_cast<IUnknown*>(ui)->Release();
                }
                b->Release();
            }
            t->Release();
        }
        if (IInspectable* b = FindInRow(fe, L"PXBindExit")) {
            SetAutomationTextOn(b, L"Switch " + path + L" to a Binding", L"", L"");
            void* bb = nullptr;
            if (edit >= 0 && SUCCEEDED(b->QueryInterface(DevToolsIid<DevToolsXCP::IButtonBase>(), &bb)) && bb) {
                XBindExitSink* xs = new XBindExitSink(); xs->Init(ctx);
                WireKindEditor(xs, bb, DevToolsAddClick, DevToolsRemoveClick);
                reinterpret_cast<IUnknown*>(bb)->Release();
            }
            b->Release();
        }
        break;
    }

    case DevToolsKind::Theme:
    case DevToolsKind::Static: {
        if (IInspectable* e = FindInRow(fe, L"PResLbl"))
            { SetTextOn(e, kind == DevToolsKind::Theme ? L"THEME RESOURCE KEY" : L"STATIC RESOURCE KEY"); e->Release(); }
        // SEEDING: a resource kind the row ALREADY has keeps its key; a newly staged one starts EMPTY with a
        // typeahead, because there is no key to carry over from a literal or a binding.
        const std::wstring seedKey = ResourceEditorSeed(r, path, kind);
        ResourceKeys candidates = g_ctx.resolveFn ? ResourceKeyCandidates(r) : ResourceKeys{};
        SetResourceNote(fe, candidates, !FilterResourceKeys(candidates.keys, seedKey).empty());
        if (IInspectable* e = FindInRow(fe, L"PResKey")) {
            void* box = nullptr;
            if (SUCCEEDED(e->QueryInterface(DevToolsIid<DevToolsXC::IAutoSuggestBox>(), &box)) && box) {
                HSTRING h = MakeStr(seedKey);
                DevToolsAbi<DevToolsXC::IAutoSuggestBox>(box)->put_Text(DevToolsAbiStr(h));
                WindowsDeleteString(h);
                const auto changed = ResourceKeyChangedHandler(fe, path, std::move(candidates));
                auto* chosen = NewPaneSink<ResSuggestSink>(); chosen->Init();
                auto* submitted = NewPaneSink<ResQuerySink>(); submitted->Init(ctx);
                __int64 textTok = 0, choiceTok = 0, queryTok = 0;
                const HRESULT textHr = DevToolsAbi<DevToolsXC::IAutoSuggestBox>(box)->add_TextChanged(winrt::get_abi(changed), DevToolsAbiTok(&textTok));
                const HRESULT choiceHr = DevToolsAbi<DevToolsXC::IAutoSuggestBox>(box)->add_SuggestionChosen(chosen, DevToolsAbiTok(&choiceTok));
                const HRESULT queryHr = DevToolsAbi<DevToolsXC::IAutoSuggestBox>(box)->add_QuerySubmitted(submitted, DevToolsAbiTok(&queryTok));
                winrt::com_ptr<IUnknown> held;
                held.copy_from(reinterpret_cast<IUnknown*>(box));
                TrackPaneEvent(path, [held, textHr, choiceHr, queryHr, textTok, choiceTok, queryTok]() mutable {
                    auto* suggest = DevToolsAbi<DevToolsXC::IAutoSuggestBox>(held.get());
                    if (SUCCEEDED(textHr)) suggest->remove_TextChanged(*DevToolsAbiTok(&textTok));
                    if (SUCCEEDED(choiceHr)) suggest->remove_SuggestionChosen(*DevToolsAbiTok(&choiceTok));
                    if (SUCCEEDED(queryHr)) suggest->remove_QuerySubmitted(*DevToolsAbiTok(&queryTok));
                });
                if (FAILED(textHr) || FAILED(choiceHr) || FAILED(queryHr))
                    DevToolsOverlayLog(L"route1.props resource wiring failed text=0x%08X choice=0x%08X query=0x%08X",
                        textHr, choiceHr, queryHr);
                reinterpret_cast<IUnknown*>(box)->Release();
            }
            e->Release();
        }
        wireKeys(L"PResKey", false, true);
        break;
    }

    case DevToolsKind::Binding: {
        // SEEDING: -> {Binding} takes the EXISTING path, which is the graft case. Coming from an {x:Bind}
        // that is exactly what makes the exit useful: the path the developer wrote is already there. An x:Bind
        // path starts at the page, though, so it is checked right away instead of waiting for the first keystroke.
        const std::wstring seeded = BindingPathOf(r, path);
        const bool fromXBind = CurrentKindOf(r, path) == DevToolsKind::XBind;
        if (IInspectable* e = FindInRow(fe, L"PPath")) {
            void* tx = nullptr;
            if (SUCCEEDED(e->QueryInterface(DevToolsIid<DevToolsXC::ITextBox>(), &tx)) && tx) {
                HSTRING h = MakeStr(seeded); DevToolsPutTextBoxText(tx, h); WindowsDeleteString(h);
                reinterpret_cast<IUnknown*>(tx)->Release();
            }
            if (edit >= 0) {
                void* tbx = nullptr;
                if (SUCCEEDED(e->QueryInterface(DevToolsIid<DevToolsXC::ITextBox>(), &tbx)) && tbx) {
                    PathValidateSink* vs = new PathValidateSink();
                    vs->Init(ctx, e);
                    WireKindEditor(vs, tbx, DevToolsAddTextChanged, DevToolsRemoveTextChanged);
                    reinterpret_cast<IUnknown*>(tbx)->Release();
                }
            }
            e->Release();
        }
        g_validateVerdict.clear();
        g_validateBad = false;
        g_validateProp = path;
        g_validatePath.clear();
        g_validateFromXBind = fromXBind;
        if (IInspectable* m = FindInRow(fe, L"PPathMsg")) { SetTextOn(m, L""); ShowEl(m, false); m->Release(); }
        if (fromXBind && edit >= 0 && !seeded.empty()) ValidateOnType(path, seeded);
        const std::wstring mode = BindingModeOf(r, path);
        if (IInspectable* e = FindInRow(fe, L"PMode")) {
            FillCombo(e, BindingModes());
            void* sel = nullptr;
            if (SUCCEEDED(e->QueryInterface(DevToolsIid<DevToolsXCP::ISelector>(), &sel)) && sel) {
                int idx = 0;
                for (size_t i = 0; i < BindingModes().size(); ++i) if (BindingModes()[i] == mode) idx = (int)i;
                DevToolsAbi<DevToolsXCP::ISelector>(sel)->put_SelectedIndex(idx);
                reinterpret_cast<IUnknown*>(sel)->Release();
            }
            SetAutomationTextOn(e, path + L" binding mode", path + L" binding mode", L"");
            e->Release();
        }
        // WRITE A TEST VALUE, gated on Mode. It is a FIELD of the binding editor and not a bolt-on action,
        // because writing through exists only because Mode is TwoWay -- it is a property of the binding, not
        // of the value. On OneWay it is DISABLED with its reason on its face, never hidden.
        const bool twoWay = (mode == L"TwoWay");
        // The VALUE to push. Seeded with what the element currently shows, so "write the thing I can see back
        // through the binding" is one click -- and typing over it is how a real test value gets there.
        if (IInspectable* e = FindInRow(fe, L"PWriteVal")) {
            void* tx = nullptr;
            if (SUCCEEDED(e->QueryInterface(DevToolsIid<DevToolsXC::ITextBox>(), &tx)) && tx) {
                HSTRING h = MakeStr(RowEditSeed(r)); DevToolsPutTextBoxText(tx, h); WindowsDeleteString(h);
                reinterpret_cast<IUnknown*>(tx)->Release();
            }
            void* ctl = nullptr;
            if (SUCCEEDED(e->QueryInterface(DevToolsIid<DevToolsXC::IControl>(), &ctl)) && ctl) {
                DevToolsPutIsEnabled(ctl, twoWay && edit >= 0);
                reinterpret_cast<IUnknown*>(ctl)->Release();
            }
            SetAutomationTextOn(e, path + L" test value", path + L" test value", L"");
            e->Release();
        }
        if (IInspectable* b = FindInRow(fe, L"PWriteSrc")) {
            IInspectable* boxed = nullptr;
            const std::wstring label = twoWay ? L"Write to source" : L"OneWay";
            void* cc = nullptr;
            if (SUCCEEDED(b->QueryInterface(DevToolsIid<DevToolsXC::IContentControl>(), &cc)) && cc) {
                if (SUCCEEDED(BoxString(label, &boxed)) && boxed) { DevToolsPutContent(cc, boxed); boxed->Release(); }
                reinterpret_cast<IUnknown*>(cc)->Release();
            }
            void* ctl = nullptr;
            if (SUCCEEDED(b->QueryInterface(DevToolsIid<DevToolsXC::IControl>(), &ctl)) && ctl) {
                DevToolsPutIsEnabled(ctl, twoWay && edit >= 0);
                reinterpret_cast<IUnknown*>(ctl)->Release();
            }
            SetAutomationTextOn(b, twoWay ? (L"Write " + path + L" to its source")
                                          : (L"Write " + path + L" to its source - OneWay, the source cannot be written"),
                                L"", L"");
            void* bb = nullptr;
            if (twoWay && edit >= 0 && SUCCEEDED(b->QueryInterface(DevToolsIid<DevToolsXCP::IButtonBase>(), &bb)) && bb) {
                WriteToSourceSink* ws = new WriteToSourceSink(); ws->Init(ctx);
                WireKindEditor(ws, bb, DevToolsAddClick, DevToolsRemoveClick);
                reinterpret_cast<IUnknown*>(bb)->Release();
            }
            b->Release();
        }
        if (IInspectable* e = FindInRow(fe, L"PBindNote")) {
            std::wstring note = twoWay
                ? L"A literal write to a TwoWay binding is not destructive: the expression stays installed and "
                  L"the write goes through to the source. Applied to the running app only."
                : L"Applied with SetBinding to the running app only - your .xaml is not changed.";
            if (r.authoredKind == L"xBind")
                note += L" This replacement is temporary: generated compiled-binding updates can overwrite it.";
            SetTextOn(e, note);
            e->Release();
        }
        wireKeys(L"PPath");
        break;
    }

    default: {
        const std::wstring ek = r.editKind;
        const std::wstring seed = RowEditSeed(r);
        if (ek == L"bool") {
            if (IInspectable* t = FindInRow(fe, L"PToggle")) {
                void* ts = nullptr;
                if (SUCCEEDED(t->QueryInterface(DevToolsIid<DevToolsXC::IToggleSwitch>(), &ts)) && ts) {
                    DevToolsTogglePutIsOn(ts, DevToolsBoolValueIsOn(r.value));
                    if (edit >= 0) {
                        BoolToggleSink* bs = NewPaneSink<BoolToggleSink>();
                        bs->Init(g_selWire, path, r.type, DevToolsBoolLiteral(DevToolsBoolValueIsOn(seed)), ts);
                        const HRESULT hrT = WirePaneEvent(path, ts, bs, DevToolsAddToggled, DevToolsRemoveToggled);
                        if (FAILED(hrT))
                            DevToolsOverlayLog(L"route1.props bool row '%s' add_Toggled FAILED hr=0x%08X -- it will not commit",
                                          path.c_str(), hrT);
                    }
                    reinterpret_cast<IUnknown*>(ts)->Release();
                } else {
                    DevToolsOverlayLog(L"route1.props MISS: bool row '%s' editor is not a ToggleSwitch", path.c_str());
                }
                t->Release();
            }
        } else if (ek == L"enum") {
            if (IInspectable* c = FindInRow(fe, L"PCombo")) {
                const std::vector<std::wstring> members = EnumMembersForRow(r);
                FillCombo(c, members);
                void* sel = nullptr;
                if (SUCCEEDED(c->QueryInterface(DevToolsIid<DevToolsXCP::ISelector>(), &sel)) && sel) {
                    DevToolsAbi<DevToolsXCP::ISelector>(sel)->put_SelectedIndex(EnumIndexForRow(r, members, r.value));
                    if (edit >= 0) {
                        const int cur = EnumIndexForRow(r, members, seed);
                        const std::wstring orig = cur >= 0 ? members[(size_t)cur] : seed;
                        EnumSelectSink* es = NewPaneSink<EnumSelectSink>();
                        es->Init(g_selWire, path, r.type, orig, members, sel);
                        const HRESULT hrS = WirePaneEvent(path, sel, es, DevToolsAddSelectionChanged, DevToolsRemoveSelectionChanged);
                        if (FAILED(hrS))
                            DevToolsOverlayLog(L"route1.props enum row '%s' add_SelectionChanged FAILED hr=0x%08X -- it will not commit",
                                          path.c_str(), hrS);
                    }
                    reinterpret_cast<IUnknown*>(sel)->Release();
                }
                c->Release();
            }
        } else if (ek == L"color") {
            if (IInspectable* sw = FindInRow(fe, L"PSwatch")) {
                PopulateColorSwatch(sw, seed);
                sw->Release();
            }
            LostFocusSink* hexCommit = nullptr;
            IInspectable* hexBox = nullptr;
            if (IInspectable* hx = FindInRow(fe, L"PHex")) {
                void* tx = nullptr;
                if (SUCCEEDED(hx->QueryInterface(DevToolsIid<DevToolsXC::ITextBox>(), &tx)) && tx) {
                    HSTRING h = MakeStr(seed); DevToolsPutTextBoxText(tx, h); WindowsDeleteString(h);
                    reinterpret_cast<IUnknown*>(tx)->Release();
                }
                SetPlaceholderOn(hx, RowEditPlaceholder(r));
                if (edit >= 0) {
                    void* ui = nullptr; void* box = nullptr;
                    hx->QueryInterface(DevToolsIid<DevToolsX::IUIElement>(), &ui);
                    hx->QueryInterface(DevToolsIid<DevToolsXC::ITextBox>(), &box);
                    if (ui && box) {
                        LostFocusSink* commit = NewPaneSink<LostFocusSink>();
                        commit->Init(g_selWire, path, r.type, seed, reinterpret_cast<IInspectable*>(box));
                        WirePaneEvent(path, ui, commit, DevToolsAddLostFocus, DevToolsRemoveLostFocus);
                        RegisterPaneEditor(path, ui, &commit->retired, commit,
                                           [commit] { commit->Invoke(nullptr, nullptr); }, ctx.expFe);
                        hexCommit = commit;
                        hexBox = hx; hexBox->AddRef();
                    }
                    if (ui) reinterpret_cast<IUnknown*>(ui)->Release();
                    if (box) reinterpret_cast<IUnknown*>(box)->Release();
                }
                hx->Release();
            }
            // The swatch opens a full color picker. Closing it writes the chosen color through the hex box's own
            // commit, so the picker and typing share one write path and one change check.
            if (IInspectable* sb = FindInRow(fe, L"PSwatchBtn")) {
                try {
                    winrt::Windows::Foundation::IInspectable object{ nullptr };
                    winrt::copy_from_abi(object, sb);
                    const auto button = object.as<DevToolsXC::Button>();
                    button.IsEnabled(hexCommit != nullptr);
                    DevToolsXA::AutomationProperties::SetName(button, L"Pick a color for " + path);
                    if (hexCommit && hexBox) {
                        winrt::Windows::Foundation::IInspectable boxObject{ nullptr };
                        winrt::copy_from_abi(boxObject, hexBox);
                        const auto hex = boxObject.as<DevToolsXC::TextBox>();
                        const unsigned gen = g_route1Gen;
                        hexCommit->AddRef();
                        const std::shared_ptr<LostFocusSink> commit(hexCommit, [](LostFocusSink* s) { s->Release(); });
                        const auto swatchToken = button.Click([hex, commit, gen](auto&& sender, auto&&) {
                            if (gen != g_route1Gen) return;
                            DevToolsXC::ColorPicker picker;
                            picker.IsAlphaEnabled(true);
                            picker.IsColorChannelTextInputVisible(false);
                            picker.IsHexInputVisible(true);
                            const std::wstring seedHex = hex.Text().c_str();
                            if (IsHexColor(seedHex)) {
                                const auto channel = [&](size_t at) {
                                    return static_cast<uint8_t>(wcstoul(seedHex.substr(at, 2).c_str(), nullptr, 16));
                                };
                                picker.Color(winrt::Windows::UI::Color{ channel(1), channel(3), channel(5), channel(7) });
                            }
                            DevToolsXC::Flyout flyout;
                            flyout.Content(picker);
                            // Esc cancels, as it does in every other editor; any other way of closing applies.
                            const auto escaped = std::make_shared<bool>(false);
                            picker.PreviewKeyDown([escaped](auto&&, DevToolsXI::KeyRoutedEventArgs const& args) {
                                if (args.Key() == winrt::Windows::System::VirtualKey::Escape) *escaped = true;
                            });
                            // The flyout closes during Esc's key-down, wherever focus is inside it.
                            flyout.Closing([escaped](auto&&, auto&&) {
                                if (GetKeyState(VK_ESCAPE) & 0x8000) *escaped = true;
                            });
                            flyout.Closed([picker, hex, commit, gen, escaped](auto&&, auto&&) {
                                if (gen != g_route1Gen || !ColorPickerTargetLive(*commit)) return;
                                const auto c = picker.Color();
                                wchar_t chosen[10];
                                swprintf_s(chosen, L"#%02X%02X%02X%02X", c.A, c.R, c.G, c.B);
                                if (!ColorPickerApplies(*escaped, chosen, hex.Text().c_str())) return;
                                hex.Text(chosen);
                                commit->Invoke(nullptr, nullptr);
                            });
                            flyout.ShowAt(sender.template as<DevToolsX::FrameworkElement>());
                        });
                        TrackPaneEvent(path, [button, swatchToken] { button.Click(swatchToken); });
                    }
                } catch (...) {
                    DevToolsOverlayLog(L"route1.props color picker for '%s' could not be wired", path.c_str());
                }
                sb->Release();
            }
            if (hexBox) hexBox->Release();
            if (IInspectable* pb = FindInRow(fe, L"PPreset")) {
                if (edit >= 0 && g_ctx.writeFn) {
                    std::vector<std::wstring> presets;
                    for (const auto& cp : ColorPresets()) presets.push_back(cp.second);
                    FillCombo(pb, presets);
                    void* psel = nullptr;
                    if (SUCCEEDED(pb->QueryInterface(DevToolsIid<DevToolsXCP::ISelector>(), &psel)) && psel) {
                        // Placeholder-only: nothing is pre-selected, so building the expansion cannot commit.
                        EnumSelectSink* ps = NewPaneSink<EnumSelectSink>();
                        ps->Init(g_selWire, path, r.type, seed, presets, psel);
                        ps->textEditor = hexCommit;
                        if (hexCommit) hexCommit->AddRef();
                        WirePaneEvent(path, psel, ps, DevToolsAddSelectionChanged, DevToolsRemoveSelectionChanged);
                        reinterpret_cast<IUnknown*>(psel)->Release();
                    }
                    SetAutomationTextOn(pb, path + L" colour preset", path + L" colour preset", L"");
                    ShowEl(pb, true);
                }
                pb->Release();
            }
            wireKeys(L"PHex");
        } else if (ek == L"fields") {
            // ONE editor shape for every flat struct. The number of boxes and their names come off the wire
            // (DevToolsRead.h:83-87), so a Thickness gets four, a Point two and a Vector3 three without a branch.
            if (IInspectable* lbl = FindInRow(fe, L"PFieldsLbl"))
                { SetTextOn(lbl, ShortType(r.type)); lbl->Release(); }
            if (IInspectable* host = FindInRow(fe, L"PFieldBoxes")) {
                // Boxes left under this expansion are from an earlier build of it; only the new ones are the value.
                ReleaseFieldBoxesWhere(path, ctx.expFe);
                const std::vector<std::wstring> vals = SplitFields(seed, r.fields.size());
                void* pnl = nullptr; void* kids = nullptr;
                if (SUCCEEDED(host->QueryInterface(DevToolsIid<DevToolsXC::IPanel>(), &pnl)) && pnl &&
                    SUCCEEDED(DevToolsPanelGetChildren(pnl, reinterpret_cast<IInspectable**>(&kids))) && kids)
                {
                    // A reused expansion still holds the boxes it made for another property.
                    DevToolsVecClear(reinterpret_cast<IInspectable*>(kids));
                    for (size_t i = 0; i < r.fields.size(); ++i) {
                        IInspectable* col = DevToolsActivate(L"Microsoft.UI.Xaml.Controls.StackPanel");
                        IInspectable* cap = NewTextBlock(r.fields[i]);
                        IInspectable* bx  = DevToolsActivate(L"Microsoft.UI.Xaml.Controls.TextBox");
                        if (!col || !bx) { if (col) col->Release(); if (cap) cap->Release(); if (bx) bx->Release(); continue; }
                        if (cap) {
                            void* ctb = nullptr;
                            if (SUCCEEDED(cap->QueryInterface(DevToolsIid<DevToolsXC::ITextBlock>(), &ctb)) && ctb) {
                                DevToolsAbi<DevToolsXC::ITextBlock>(ctb)->put_FontSize(10.0);
                                PutDonorForeground(ctb, g_palTertiary);
                                reinterpret_cast<IUnknown*>(ctb)->Release();
                            }
                        }
                        void* tx = nullptr;
                        if (SUCCEEDED(bx->QueryInterface(DevToolsIid<DevToolsXC::ITextBox>(), &tx)) && tx) {
                            HSTRING h = MakeStr(i < vals.size() ? vals[i] : std::wstring());
                            DevToolsPutTextBoxText(tx, h); WindowsDeleteString(h);
                            reinterpret_cast<IUnknown*>(tx)->Release();
                        }
                        void* bctl = nullptr;
                        if (SUCCEEDED(bx->QueryInterface(DevToolsIid<DevToolsXC::IControl>(), &bctl)) && bctl) {
                            DevToolsPutControlFontSize(bctl, 12.0);
                            reinterpret_cast<IUnknown*>(bctl)->Release();
                        }
                        void* bfe = nullptr;
                        if (SUCCEEDED(bx->QueryInterface(DevToolsIid<DevToolsX::IFrameworkElement>(), &bfe)) && bfe) {
                            DevToolsPutWidth(bfe, 64.0);
                            reinterpret_cast<IUnknown*>(bfe)->Release();
                        }
                        SetAutomationTextOn(bx, i == 0 ? (path + L" editor") : (path + L" " + r.fields[i]),
                                            path + L" " + r.fields[i], L"");
                        void* cpnl = nullptr; void* ckids = nullptr;
                        if (SUCCEEDED(col->QueryInterface(DevToolsIid<DevToolsXC::IPanel>(), &cpnl)) && cpnl &&
                            SUCCEEDED(DevToolsPanelGetChildren(cpnl, reinterpret_cast<IInspectable**>(&ckids))) && ckids)
                        {
                            if (cap) DevToolsVecAppend(reinterpret_cast<IInspectable*>(ckids), cap);
                            DevToolsVecAppend(reinterpret_cast<IInspectable*>(ckids), bx);
                            reinterpret_cast<IUnknown*>(ckids)->Release();
                        }
                        if (cpnl) reinterpret_cast<IUnknown*>(cpnl)->Release();
                        DevToolsVecAppend(reinterpret_cast<IInspectable*>(kids), col);
                        if (edit >= 0) {
                            void* bui = nullptr;
                            if (SUCCEEDED(bx->QueryInterface(DevToolsIid<DevToolsX::IUIElement>(), &bui)) && bui) {
                                KindApplySink* fs = new KindApplySink(); fs->Init(ctx);
                                if (WireKindEditor(fs, bui, DevToolsAddLostFocus, DevToolsRemoveLostFocus)) {
                                    winrt::com_ptr<KindApplySink> owner;
                                    owner.copy_from(fs);
                                    RegisterPaneEditor(path, bui, &fs->retired, nullptr,
                                                       [owner] { owner->Invoke(nullptr, nullptr); }, ctx.expFe);
                                }
                                KindKeySink* ks = new KindKeySink(); ks->Init(ctx);
                                WireKindEditor(ks, bui, DevToolsAddPreviewKeyDown, DevToolsRemovePreviewKeyDown);
                                reinterpret_cast<IUnknown*>(bui)->Release();
                            }
                        }
                        g_fieldBoxes.push_back({ path, i, bx, ctx.expFe });
                        col->Release();
                    }
                    reinterpret_cast<IUnknown*>(kids)->Release();
                }
                if (pnl) reinterpret_cast<IUnknown*>(pnl)->Release();
                host->Release();
            }
        } else {
            if (IInspectable* e = FindInRow(fe, L"PEdTextLbl"))
                { SetTextOn(e, ek == L"number" ? L"NUMBER" : L"VALUE"); e->Release(); }
            if (IInspectable* e = FindInRow(fe, L"PEdit")) {
                void* tx = nullptr;
                if (SUCCEEDED(e->QueryInterface(DevToolsIid<DevToolsXC::ITextBox>(), &tx)) && tx) {
                    // A single-line box keeps only the first line, so a multi-line value gets a multi-line editor.
                    const bool multiline = DevToolsEditText::IsMultiline(seed);
                    DevToolsPutTextBoxMultiline(tx, multiline);
                    void* efe = nullptr;
                    if (SUCCEEDED(e->QueryInterface(DevToolsIid<DevToolsX::IFrameworkElement>(), &efe)) && efe) {
                        DevToolsAbi<DevToolsX::IFrameworkElement>(efe)->put_MaxHeight(multiline ? 160.0 : INFINITY);
                        reinterpret_cast<IUnknown*>(efe)->Release();
                    }
                    HSTRING h = MakeStr(seed); DevToolsPutTextBoxText(tx, h); WindowsDeleteString(h);
                    reinterpret_cast<IUnknown*>(tx)->Release();
                }
                SetPlaceholderOn(e, RowEditPlaceholder(r));
                // Enter applies even here, so a multi-line editor says how to add a line instead.
                const bool multilineHint = DevToolsEditText::IsMultiline(seed);
                if (IInspectable* hint = FindInRow(fe, L"PEditHint")) { ShowEl(hint, multilineHint); hint->Release(); }
                try {
                    winrt::Windows::Foundation::IInspectable object{ nullptr };
                    winrt::copy_from_abi(object, e);
                    DevToolsXA::AutomationProperties::SetHelpText(object.as<DevToolsX::DependencyObject>(),
                        multilineHint ? L"Enter applies. Shift+Enter adds a new line" : L"");
                } catch (const winrt::hresult_error&) {}
                e->Release();
            }
            if (edit >= 0) {
                if (IInspectable* ed = FindInRow(fe, L"PEdit")) {
                    void* edUi = nullptr; void* box = nullptr;
                    ed->QueryInterface(DevToolsIid<DevToolsX::IUIElement>(), &edUi);
                    ed->QueryInterface(DevToolsIid<DevToolsXC::ITextBox>(), &box);
                    if (edUi && box) {
                        LostFocusSink* commit = NewPaneSink<LostFocusSink>();
                        commit->Init(g_selWire, path, r.type, seed, reinterpret_cast<IInspectable*>(box));
                        const HRESULT hrM = WirePaneEvent(path, edUi, commit, DevToolsAddLostFocus, DevToolsRemoveLostFocus);
                        if (FAILED(hrM))
                            DevToolsOverlayLog(L"route1.props row '%s' commit wiring FAILED hr=0x%08X -- it will not commit",
                                          path.c_str(), hrM);
                        else
                            RegisterPaneEditor(path, edUi, &commit->retired, commit,
                                               [commit] { commit->Invoke(nullptr, nullptr); }, ctx.expFe);
                    } else {
                        DevToolsOverlayLog(L"route1.props MISS: editable row '%s' expansion has no editor -- it will never commit",
                                      path.c_str());
                    }
                    if (edUi) reinterpret_cast<IUnknown*>(edUi)->Release();
                    if (box) reinterpret_cast<IUnknown*>(box)->Release();
                    ed->Release();
                }
            }
            wireKeys(L"PEdit", DevToolsEditText::IsMultiline(seed));
        }
        break;
    }
    }

    NameTheEditor(fe, path, primary);
}
