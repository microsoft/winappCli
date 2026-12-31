// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
// Part of DevToolsWindow.cpp; included into that translation unit, not compiled on its own.

static void PopulateExpansionWitnesses(void* fe, const DevToolsCardRow& r, const std::wstring& path);

// A property a Reactor ThemeRef sets follows its theme resource the way {ThemeResource} does in XAML, so its row reads
// and edits as one: the THEME chip, the ThemeResource kind with its key, and the warning before a literal replaces the
// link. Only rows no XAML authored: a Reactor element has no XAML declaration.
static void ApplyReactorFacts(std::vector<DevToolsCardRow>& rows)
{
    for (auto& r : rows) {
        if (!r.authoredKind.empty() || !r.authored.empty()) continue;
        const std::wstring key = g_reactorFacts.ThemeOf(r.name);
        if (key.empty()) continue;
        r.authoredKind = L"themeResource";
        r.authoredKey = key;
        r.authored = L"{ThemeResource " + key + L"}";
    }
}

// Every read of an element's property rows: what the runtime reports, plus, for the element whose Reactor facts are
// known, what its C# says (ApplyReactorFacts). A re-read that skipped them would drop a ThemeRef row back to a literal.
static void ReadPaneRows(InstanceHandle wire, std::wstring& type, std::wstring& name, std::vector<DevToolsCardRow>& rows,
                         std::wstring& authoredState, std::wstring& authoredXaml)
{
    g_ctx.rowsFn(wire, type, name, rows, authoredState, authoredXaml);
    if (wire && wire == g_reactorFactsWire) ApplyReactorFacts(rows);
}

// What the selected Reactor element's own C# says about this property, as its DERIVED FROM line: `THEME  ·  ThemeRef
// <key>  ·  App.cs:40` or `C#  ·  .Width(320)  ·  App.cs:23`. Empty for any other row, and for one the XAML authored.
static std::wstring ReactorOriginFor(const DevToolsCardRow& r, const std::wstring& path)
{
    if (!g_reactorFactsWire || g_reactorFactsWire != g_selWire || path != r.name) return {};
    const std::wstring key = g_reactorFacts.ThemeOf(r.name);
    if (!key.empty())
        return r.authoredKind == L"themeResource" && r.authoredKey == key ? L"THEME  \u00B7  " + g_reactorFacts.Origin(r.name) : L"";
    return r.authored.empty() && g_reactorFacts.OwnerOf(r.name) ? L"C#  \u00B7  " + g_reactorFacts.Origin(r.name) : L"";
}

// Under the editor of a property the element's C# sets: a re-render can put the C# value back over an edit.
static std::wstring ReactorOwnedWarningFor(const DevToolsCardRow& r, const std::wstring& path)
{
    if (!g_reactorFactsWire || g_reactorFactsWire != g_selWire || path != r.name) return {};
    return g_reactorFacts.OwnedWarning(r.name);
}

// Expansion UI owns retained refs and event sinks for the realized row lifetime; stale generation guards callbacks.

// Property rows the repeater has recycled, pooled by the editor their expansion shows, so a reused row keeps the
// expansion it built and only fills it in for the new property.
static const int kHeaderPoolKey = -1;
// A row the factory handed out: its pool, the property it shows, and whether its expansion was built for it.
struct PooledRow { int key = 0; std::wstring path; bool expansionCurrent = false; };
static std::map<void*, PooledRow> g_pooledRows; // by IUnknown identity
static std::map<int, std::vector<winrt::com_ptr<IInspectable>>> g_rowPools;

static void* PaneIdentity(IUnknown* object)
{
    IUnknown* identity = nullptr;
    if (object && SUCCEEDED(object->QueryInterface(IID_IUnknown, reinterpret_cast<void**>(&identity))) && identity)
        identity->Release();
    return identity;
}

static int RowPoolKey(const DevToolsCardRow& r, const std::wstring& path, int edit)
{
    if (!RowHasExpansion(r, path, edit)) return 1;
    if (ExpansionTemplateForRow(r, edit) != g_tmplExpEdit) return 2;
    const DevToolsKind kind = StagedOrCurrentKind(r, path);
    if (kind != DevToolsKind::Literal) return 10 + static_cast<int>(kind);
    const std::wstring& ek = r.editKind;
    return ek == L"bool" ? 20 : ek == L"enum" ? 21 : ek == L"color" ? 22 : ek == L"fields" ? 23 : 24;
}

static IInspectable* TakePooledRow(int key)
{
    const auto it = g_rowPools.find(key);
    if (it == g_rowPools.end() || it->second.empty()) return nullptr;
    IInspectable* element = it->second.back().detach();
    it->second.pop_back();
    return element;
}

// The expansion a row has built, if any (AddRef'd).
static void* RowExpansionElement(void* rowFe)
{
    IInspectable* host = FindInRow(rowFe, L"PExpand");
    if (!host) return nullptr;
    void* expansion = nullptr;
    void* panel = nullptr;
    IInspectable* kids = nullptr;
    if (SUCCEEDED(host->QueryInterface(DevToolsIid<DevToolsXC::IPanel>(), &panel)) && panel &&
        SUCCEEDED(DevToolsPanelGetChildren(panel, &kids)) && kids) {
        unsigned int n = 0;
        DevToolsVecGetSize(kids, &n);
        IInspectable* first = nullptr;
        if (n > 0 && SUCCEEDED(DevToolsVecGetAt(kids, 0, &first)) && first) {
            first->QueryInterface(DevToolsIid<DevToolsX::IFrameworkElement>(), &expansion);
            first->Release();
        }
        kids->Release();
    }
    if (panel) reinterpret_cast<IUnknown*>(panel)->Release();
    host->Release();
    return expansion;
}

static PooledRow* FindPooledRow(void* rowFe)
{
    const auto it = g_pooledRows.find(PaneIdentity(reinterpret_cast<IUnknown*>(rowFe)));
    return it == g_pooledRows.end() ? nullptr : &it->second;
}

// A row from the pool starts closed and enabled; PopulateRowLine fills in the rest.
static void ResetPooledRow(void* rowFe)
{
    if (IInspectable* header = FindInRow(rowFe, L"PHeader")) {
        void* control = nullptr;
        if (SUCCEEDED(header->QueryInterface(DevToolsIid<DevToolsXC::IControl>(), &control)) && control) {
            DevToolsPutIsEnabled(control, true);
            reinterpret_cast<IUnknown*>(control)->Release();
        }
        header->Release();
    }
    ApplyRowExpansionState(rowFe, std::wstring(), false);
}

// The repeater is done with a row: stop its handlers, keep it for reuse.
static void RecycleRow(void* rowFe, IInspectable* element)
{
    PooledRow* row = FindPooledRow(rowFe);
    if (!row) return;
    if (!row->path.empty()) RevokePaneEvents(row->path);
    if (void* expansion = RowExpansionElement(rowFe)) {
        ForgetPaneEditors(std::wstring(), expansion, /*anyPath*/ true);
        ReleaseFieldBoxesWhere(std::wstring(), expansion);
        reinterpret_cast<IUnknown*>(expansion)->Release();
    }

    row->expansionCurrent = false;
    // Close it now, while it is out of view, so reusing it doesn't animate a collapse on screen.
    ApplyRowExpansionState(rowFe, row->path, false);
    winrt::com_ptr<IInspectable> held;
    held.copy_from(element);
    g_rowPools[row->key].push_back(std::move(held));
}

static void ReleaseRowPools()
{
    g_rowPools.clear();
    g_pooledRows.clear();
}

// The line under "Edited" that says what Restore puts back.
static std::wstring EditedWasText(const EditRecord& rec)
{
    switch (rec.kind) {
    case DevToolsOriginal::Unset:
        return L"was  not set" + (rec.original.empty() ? std::wstring() : L" (showed " + rec.original + L")");
    case DevToolsOriginal::Resource:
        return L"was  " + rec.original;
    default:
        return L"was  " + (rec.original.empty() ? std::wstring(L"(not set)") : rec.original);
    }
}
static std::wstring AppChangedText(const std::wstring& prop)
{
    return L"The app changed " + prop + L" since your edit, so there's nothing to restore";
}

static void PopulateExpansionInto(void* fe, const DevToolsCardRow& r, const std::wstring& path, int edit)
{
    ForgetPaneEditors(path);
    // A reused expansion may still hold another property's editors.
    ForgetPaneEditors(std::wstring(), fe, /*anyPath*/ true);
    ReleaseFieldBoxesWhere(std::wstring(), fe);
    const DevToolsKind current = CurrentKindOf(r, path);
    const DevToolsKind shown   = StagedOrCurrentKind(r, path);
    const bool    staged  = (PendingKindFind(path) != nullptr) && (shown != current);

    KindCtx ctx;
    ctx.row = std::make_shared<const DevToolsCardRow>(r);
    ctx.wire = g_selWire;
    ctx.path = path;
    ctx.edit = edit;
    ctx.rowFe = g_expansionRowFe;
    ctx.expFe = fe;

    if (IInspectable* frame = FindInRow(fe, L"PExpFrame")) {
        SetAutomationTextOn(frame, path + L" expansion", path + L" expansion", L"");
        if (edit >= 0) {
            IInspectable* kindEl = FindInRow(fe, L"PKind");
            void* frameUi = nullptr; void* kindUi = nullptr;
            if (kindEl) kindEl->QueryInterface(DevToolsIid<DevToolsX::IUIElement>(), &kindUi);
            if (kindUi && SUCCEEDED(frame->QueryInterface(DevToolsIid<DevToolsX::IUIElement>(), &frameUi)) && frameUi) {
                ExpBackgroundFocusSink* bs = new ExpBackgroundFocusSink(); bs->Init(ctx, kindUi);
                WireKindEditor(bs, frameUi, DevToolsAddPointerPressed, DevToolsRemovePointerPressed);
                reinterpret_cast<IUnknown*>(frameUi)->Release();
            }
            if (kindUi) reinterpret_cast<IUnknown*>(kindUi)->Release();
            if (kindEl) kindEl->Release();
        }
        frame->Release();
    }

    if (IInspectable* kb = FindInRow(fe, L"PKind")) {
        std::vector<std::wstring> labels;
        for (int i = 0; i < kDevToolsKindCount; ++i) labels.push_back(KindLabel((DevToolsKind)i));
        FillCombo(kb, labels);
        // {x:Bind} STAYS IN THE LIST, GREYED, WITH ITS REASON ON ITS FACE. Each item is named for what
        // CHOOSING it does, per row, so thirty realized rows do not put thirty elements called "Literal" in a
        // UIA namespace this window shares with the overlay.
        NameKindItems(kb, path);
        void* sel = nullptr;
        if (SUCCEEDED(kb->QueryInterface(DevToolsIid<DevToolsXCP::ISelector>(), &sel)) && sel) {
            // SELECT BEFORE SUBSCRIBING, for the same reason the toggle is seeded first: put_SelectedIndex
            // raises SelectionChanged, and a handler attached first would stage a kind change the user never
            // made the moment the expansion was built.
            DevToolsAbi<DevToolsXCP::ISelector>(sel)->put_SelectedIndex((int)shown);
            if (edit >= 0) {
                KindSelectSink* ks = new KindSelectSink();
                ks->Init(ctx, sel);
                WireKindEditor(ks, sel, DevToolsAddSelectionChanged, DevToolsRemoveSelectionChanged);
            }
            reinterpret_cast<IUnknown*>(sel)->Release();
        }
        void* ctl = nullptr;
        if (SUCCEEDED(kb->QueryInterface(DevToolsIid<DevToolsXC::IControl>(), &ctl)) && ctl) {
            DevToolsPutIsEnabled(ctl, edit >= 0);
            reinterpret_cast<IUnknown*>(ctl)->Release();
        }
        SetAutomationTextOn(kb, path + L" kind", path + L" kind", L"");
        kb->Release();
    }

    PopulateKindEditor(fe, r, path, edit, shown, ctx);

    // Require explicit apply when a kind transition loses a binding/link or has no typable seed
// to restore. Reversible seeded changes need only the normal commit gesture.
    const std::wstring restoreSeed = RowEditSeed(r);
    const bool nothingToRestoreFrom = restoreSeed.empty();
    const bool bindingReplacement = shown == DevToolsKind::Binding;
    const bool irreversible = bindingReplacement ||
        (staged && (KindChangeIsIrreversible(current, shown) || nothingToRestoreFrom));
    if (IInspectable* hint = FindInRow(fe, L"PStageHint")) {
        ShowEl(hint, staged && !irreversible);
        if (staged && !irreversible) {
            SetTextOn(hint, L"Enter applies, Esc cancels. Undoable - Restore original puts "
                          + restoreSeed + L" back.");
            SetAutomationTextOn(hint, path + L" staged hint", path + L" staged hint", L"");
        }
        hint->Release();
    }
    if (IInspectable* note = FindInRow(fe, L"PReactorNote")) {
        const std::wstring warning = ReactorOwnedWarningFor(r, path);
        ShowEl(note, !warning.empty());
        if (!warning.empty()) {
            SetTextOn(note, warning);
            SetAutomationTextOn(note, path + L" C# note", path + L" C# note", L"");
        }
        note->Release();
    }
    // An existing {Binding} row is not being changed until its path or mode is: the replacement warning and its
    // Apply wait for that edit, and go away again if the edit is undone.
    const bool bindingIdle = bindingReplacement && current == DevToolsKind::Binding && !staged;
    if (IInspectable* sb = FindInRow(fe, L"PStaged")) {
        ShowEl(sb, irreversible && !bindingIdle);
        if (bindingIdle && edit >= 0) {
            try {
                winrt::Windows::Foundation::IInspectable stagedObject{ nullptr };
                winrt::copy_from_abi(stagedObject, sb);
                const auto stagedBox = stagedObject.as<DevToolsX::UIElement>();
                IInspectable* pathEl = FindInRow(fe, L"PPath");
                IInspectable* modeEl = FindInRow(fe, L"PMode");
                if (pathEl && modeEl) {
                    winrt::Windows::Foundation::IInspectable pathObject{ nullptr }, modeObject{ nullptr };
                    winrt::copy_from_abi(pathObject, pathEl);
                    winrt::copy_from_abi(modeObject, modeEl);
                    const auto pathBox = pathObject.as<DevToolsXC::TextBox>();
                    const auto modeBox = modeObject.as<DevToolsXCP::Selector>();
                    const winrt::hstring pathAtOpen = pathBox.Text();
                    const int32_t modeAtOpen = modeBox.SelectedIndex();
                    auto sync = [staged = winrt::make_weak(stagedBox), path = winrt::make_weak(pathBox),
                                 mode = winrt::make_weak(modeBox), pathAtOpen, modeAtOpen,
                                 gen = g_route1Gen, wire = g_selWire]() {
                        if (gen != g_route1Gen || wire != g_selWire) return;
                        const auto stagedBox = staged.get();
                        const auto pathBox = path.get();
                        const auto modeBox = mode.get();
                        if (!stagedBox || !pathBox || !modeBox) return;
                        const bool editing = pathBox.Text() != pathAtOpen || modeBox.SelectedIndex() != modeAtOpen;
                        stagedBox.Visibility(editing ? DevToolsX::Visibility::Visible : DevToolsX::Visibility::Collapsed);
                    };
                    const auto pathToken = pathBox.TextChanged([sync](auto&&, auto&&) { sync(); });
                    const auto modeToken = modeBox.SelectionChanged([sync](auto&&, auto&&) { sync(); });
                    TrackPaneEvent(path, [pathBox, modeBox, pathToken, modeToken] {
                        pathBox.TextChanged(pathToken);
                        modeBox.SelectionChanged(modeToken);
                    });
                }
                if (pathEl) pathEl->Release();
                if (modeEl) modeEl->Release();
            } catch (...) {
                ShowEl(sb, true);
            }
        }
        if (irreversible) {
            std::wstring head, body;
            if (bindingReplacement) {
                head = L"Replace the entire binding, not just its path or mode.";
                body = DevToolsBindingInstall_ReplacementWarning();
                if (r.authoredKind == L"xBind")
                    body += L" This replacement is temporary: generated compiled-binding updates can overwrite it. "
                            L"The authored x:Bind is not changed.";
            } else if (current == DevToolsKind::XBind || current == DevToolsKind::Binding) {
                head = L"This replaces the binding.";
                body = (current == DevToolsKind::XBind)
                     ? std::wstring(L"This overrides the compiled x:Bind, but generated updates can overwrite your edit. "
                                    L"Restore binding asks before re-applying all compiled bindings on the same owner.")
                     : ((r.authored.empty() ? std::wstring(L"The binding") : r.authored)
                        + L" stops updating this value. Restore binding can put it back; if it can't, restart the app.");
            } else if (KindIsResource(current) && !KindIsResource(shown)) {
                head = L"This cannot be undone.";
                body = L"This value stops following " + (ResourceKeyOf(r).empty() ? std::wstring(L"the resource") : ResourceKeyOf(r))
                     + L". Nothing in DevTools can re-attach it; restart the app.";
            } else if (shown == DevToolsKind::Binding) {
                head = L"Restore original will not be offered afterwards.";
                body = L"Grafting a live {Binding} replaces this value and DevTools stops remembering what it "
                       L"was. It applies to the running app only; your .xaml is not changed.";
            } else {
                head = L"Restore original will not be offered afterwards.";
                body = L"This property's current value has no text form DevTools can put back, so there is "
                       L"nothing for an undo to restore it from.";
            }
            if (IInspectable* e = FindInRow(fe, L"PStagedHead")) { SetTextOn(e, head); e->Release(); }
            if (IInspectable* e = FindInRow(fe, L"PStagedBody")) { SetTextOn(e, body); e->Release(); }
        }
        if (IInspectable* b = FindInRow(fe, L"PApply")) {
            // THE FACE AND THE ACCESSIBLE NAME SAY THE SAME THING. A button reading "Replace the x:Bind" whose
            // UIA name is "Apply Text" is a row that lies to exactly the users who cannot see the face.
            const std::wstring label = bindingReplacement ? L"Replace entire binding"
                : CommitLabelFor(current, shown, nothingToRestoreFrom);
            void* cc = nullptr;
            if (SUCCEEDED(b->QueryInterface(DevToolsIid<DevToolsXC::IContentControl>(), &cc)) && cc) {
                IInspectable* boxed = nullptr;
                if (SUCCEEDED(BoxString(label, &boxed)) && boxed) { DevToolsPutContent(cc, boxed); boxed->Release(); }
                reinterpret_cast<IUnknown*>(cc)->Release();
            }
            SetAutomationTextOn(b, label + L" on " + path, L"", L"");
            void* bb = nullptr;
            if (edit >= 0 && SUCCEEDED(b->QueryInterface(DevToolsIid<DevToolsXCP::IButtonBase>(), &bb)) && bb) {
                KindApplySink* as = new KindApplySink(); as->Init(ctx);
                WireKindEditor(as, bb, DevToolsAddClick, DevToolsRemoveClick);
                reinterpret_cast<IUnknown*>(bb)->Release();
            }
            b->Release();
        }
        if (IInspectable* b = FindInRow(fe, L"PCancel")) {
            SetAutomationTextOn(b, L"Cancel " + path, L"", L"");
            void* bb = nullptr;
            if (edit >= 0 && SUCCEEDED(b->QueryInterface(DevToolsIid<DevToolsXCP::IButtonBase>(), &bb)) && bb) {
                KindCancelSink* cs = new KindCancelSink(); cs->Init(ctx);
                WireKindEditor(cs, bb, DevToolsAddClick, DevToolsRemoveClick);
                reinterpret_cast<IUnknown*>(bb)->Release();
            }
            b->Release();
        }
        sb->Release();
    }

    if (IInspectable* er = FindInRow(fe, L"PError")) {
        const bool show = g_writeErrorWire == g_selWire && g_writeErrorPath == path;
        if (show) SetTextOn(er, g_writeErrorText);
        ShowEl(er, show);
        er->Release();
    }
    if (IInspectable* cf = FindInRow(fe, L"PConfirm")) {
        const PendingWrite* pend = PendingFind(path);
        ShowEl(cf, pend != nullptr);
        if (pend) {
            const bool link = ResourceBacked(path) && !LinkLost(path);
            const std::wstring ask = (link ? L"Replace resource with " : L"Replace binding with ")
                                   + QuoteForPrompt(pend->value) + L"?";
            if (IInspectable* ct = FindInRow(fe, L"PConfirmText")) { SetTextOn(ct, ask); ct->Release(); }
        }
        void* bb = nullptr;
        if (edit >= 0 && SUCCEEDED(cf->QueryInterface(DevToolsIid<DevToolsXCP::IButtonBase>(), &bb)) && bb) {
            ConfirmSink* cs = NewPaneSink<ConfirmSink>();
            cs->Init(g_selWire, path);
            WirePaneEvent(path, bb, cs, DevToolsAddClick, DevToolsRemoveClick);
            reinterpret_cast<IUnknown*>(bb)->Release();
        }
        cf->Release();
    }

    const EditRecord* record = DirtyFind(path);
    const bool edited = record != nullptr;
    const bool appChanged = !edited && AppChanged(g_selWire, path);
    if (IInspectable* e = FindInRow(fe, L"PEditedHdr")) { ShowEl(e, edited); e->Release(); }
    if (IInspectable* e = FindInRow(fe, L"PEditedWas")) {
        if (edited || appChanged) {
            SetTextOn(e, edited ? EditedWasText(*record) : AppChangedText(path));
            SetAutomationTextOn(e, path + L" original", path + L" original", L"");
        }
        ShowEl(e, edited || appChanged);
        e->Release();
    }
    if (IInspectable* rs = FindInRow(fe, L"PRestore")) {
        const bool wirable = edit >= 0 && g_ctx.writeFn;
        ShowEl(rs, wirable && edited && !BindingLost(path));
        SetAutomationTextOn(rs, L"Restore " + path, L"", L"");
        void* bb = nullptr;
        if (wirable && SUCCEEDED(rs->QueryInterface(DevToolsIid<DevToolsXCP::IButtonBase>(), &bb)) && bb) {
            UndoSink* us = NewPaneSink<UndoSink>();
            us->Init(g_selWire, path, r.type);
            WirePaneEvent(path, bb, us, DevToolsAddClick, DevToolsRemoveClick);
            reinterpret_cast<IUnknown*>(bb)->Release();
        }
        rs->Release();
    }
    if (IInspectable* cl = FindInRow(fe, L"PClear")) {
        // Offered only where it can do something: on a row that already IS its inherited value ClearProperty
        // is a no-op, and an affordance that cannot do what it implies is worse than none. A bound row's remedy
        // is Restore binding: clearing it blanks the property and deletes the binding.
        const bool canClear = edit >= 0 && g_ctx.clearFn &&
                              shown != DevToolsKind::XBind && shown != DevToolsKind::Binding &&
                              (SourceIsSetHere(r.source) || !r.authoredKind.empty() || edited ||
                               SessionAssignFind(path) != nullptr);
        ShowEl(cl, canClear);
        SetAutomationTextOn(cl, L"Clear value of " + path, L"", L"");
        void* bb = nullptr;
        if (canClear && SUCCEEDED(cl->QueryInterface(DevToolsIid<DevToolsXCP::IButtonBase>(), &bb)) && bb) {
            ResetSink* rk = NewPaneSink<ResetSink>();
            rk->Init(g_selWire, path);
            WirePaneEvent(path, bb, rk, DevToolsAddClick, DevToolsRemoveClick);
            reinterpret_cast<IUnknown*>(bb)->Release();
        }
        cl->Release();
    }

    PopulateExpansionWitnesses(fe, r, path);

    if (IInspectable* blk = FindInRow(fe, L"PChildren")) {
        // A reused expansion may still show another property's child rows.
        void* oldPnl = nullptr;
        IInspectable* oldKids = nullptr;
        if (SUCCEEDED(blk->QueryInterface(DevToolsIid<DevToolsXC::IPanel>(), &oldPnl)) && oldPnl &&
            SUCCEEDED(DevToolsPanelGetChildren(oldPnl, &oldKids)) && oldKids) {
            DevToolsVecClear(oldKids);
            oldKids->Release();
        }
        if (oldPnl) reinterpret_cast<IUnknown*>(oldPnl)->Release();
        if (r.children.empty()) ShowEl(blk, false);
        if (!r.children.empty()) {
            void* blkPnl = nullptr;
            void* kids = nullptr;
            if (SUCCEEDED(blk->QueryInterface(DevToolsIid<DevToolsXC::IPanel>(), &blkPnl)) && blkPnl &&
                SUCCEEDED(DevToolsPanelGetChildren(blkPnl, reinterpret_cast<IInspectable**>(&kids))) && kids) {
                std::vector<int> cedits;
                for (size_t ri = 0; ri < g_propRows.size(); ++ri) {
                    if (g_propRows[ri].name != r.name) continue;
                    if (ri < g_paneEditMap.childIdx.size()) cedits = g_paneEditMap.childIdx[ri];
                    break;
                }
                cedits.resize(r.children.size(), -1);
                void* savedRowFe = g_expansionRowFe;
                for (size_t c = 0; c < r.children.size(); ++c) {
                    const int cedit = cedits[c];
                    if (void* kfe = BuildRowElement(r.children[c], path + L"." + r.children[c].name, cedit)) {
                        void* kui = nullptr;
                        if (SUCCEEDED(reinterpret_cast<IUnknown*>(kfe)->QueryInterface(
                                DevToolsIid<DevToolsX::IUIElement>(), &kui)) && kui) {
                            DevToolsVecAppend(reinterpret_cast<IInspectable*>(kids),
                                         reinterpret_cast<IInspectable*>(kui));
                            reinterpret_cast<IUnknown*>(kui)->Release();
                        }
                        reinterpret_cast<IUnknown*>(kfe)->Release();
                    }
                }
                g_expansionRowFe = savedRowFe;
                reinterpret_cast<IUnknown*>(kids)->Release();
                ShowEl(blk, true);
            } else {
                DevToolsOverlayLog(L"route1.props MISS: row '%s' has children but no block to put them in",
                              path.c_str());
            }
        }
        blk->Release();
    }

    // A binding replaced by a literal still gets the BINDING block, so Restore binding stays reachable.
    // This includes bindings set in code or applied from the panel, which the XAML doesn't declare.
    const bool lostBinding = current == DevToolsKind::Literal && BindingLost(path);
    const bool bound = (current == DevToolsKind::XBind || current == DevToolsKind::Binding) || lostBinding;
    if (bound) { PostWalk(path); PostDiagnose(path); }
    const WalkAnswer* answer = bound ? WalkFind(path) : nullptr;
    DevToolsPathWalkView wv;
    if (answer && answer->done) wv = DevToolsPathWalk_FromJson(answer->json, DevToolsBindingRelay_AgentPresent());
    const DiagAnswer* diag = bound ? DiagFind(path) : nullptr;
    DevToolsBindingSummary sum = (diag && diag->done) ? DevToolsBindingRow_Summary(diag->json) : DevToolsBindingSummary{};
    // The XAML declares a binding but the element no longer has one: an edit replaced it with a local value.
    const bool replaced = diag && diag->done &&
        DevToolsBindingRow_ShowsReplaced(sum, BindingLost(path), DevToolsBindingRow_WasWrittenLive(g_selWire, path));
    if (replaced) {
        sum.tone = DevToolsBindingTone::Warning;
        sum.status = L"Replaced by a local value";
        sum.reason = L"until you restore it or restart the app";
    }
    // An {x:Bind} still resolves after a live edit, so its own answer cannot tell that the edit hides it.
    const bool overridden = !replaced && diag && diag->done &&
        DevToolsBindingRow_ApplyLiveOverride(sum, DevToolsBindingRow_WasWrittenLive(g_selWire, path), r.value);
    if (replaced || overridden) {
        DevToolsJson act;
        if (DevToolsJsonParse(diag->action, act) && act.IsObject() && !RestoreLanded(diag->action))
            sum.reason = act.GetString(L"state") == L"confirmation-required"
                       ? std::wstring(L"Choose whether to re-apply all compiled bindings below")
                       : (act.GetString(L"ownerUpdated") == L"True" ? std::wstring(L"Restore not confirmed: ")
                                                                    : std::wstring(L"Restore failed: "))
                       + act.GetString(L"reason");
    }
    // Without the managed answer the native walk still names a segment where a path stops, as in the quick panel;
    // otherwise the status is unknown rather than guessed.
    if (diag && diag->done && !replaced && sum.tone == DevToolsBindingTone::Unknown && answer && answer->done) {
        for (const auto& step : wv.steps) {
            if (!step.stop || step.outcome == DevToolsWalkOutcome::Resolved || step.outcome == DevToolsWalkOutcome::NotReached)
                continue;
            sum.tone = DevToolsBindingTone::Broken;
            sum.status = L"\u2715 Broken at " + step.path;
            break;
        }
    }
    const bool unknown = sum.tone == DevToolsBindingTone::Unknown;
    // With an answer in hand the labelled lines say it all; the native walk's prose is the fallback.
    const bool knows = diag && diag->done;
    const bool pending = (answer && !answer->done) || (diag && !diag->done);
    const bool broken = sum.tone == DevToolsBindingTone::Broken;
    if (knows || pending) wv.steps.clear();

    if (IInspectable* blk = FindInRow(fe, L"PDiagBlock")) {
        ShowEl(blk, bound && (knows || wv.show || pending));
        SetAutomationTextOn(blk, path + L" binding", path + L" binding", L"");
        blk->Release();
    }
    if (IInspectable* g = FindInRow(fe, L"PBindSummary")) { ShowEl(g, knows); g->Release(); }
    if (knows) {
        auto put = [&](const wchar_t* name, const std::wstring& text) {
            if (IInspectable* el = FindInRow(fe, name)) { SetTextOn(el, text); ShowEl(el, !text.empty()); el->Release(); }
        };
        put(L"PBindStatus", broken ? std::wstring() : sum.status);
        put(L"PBindStatusBad", broken ? sum.status : std::wstring());
        put(L"PBindReason", sum.reason);
        // A replaced or undiagnosed binding has no known source or path; those lines are hidden instead of blank.
        const bool noDetails = replaced || unknown;
        put(L"PBindSource", noDetails ? std::wstring() : (sum.source.empty() ? std::wstring(L"(unknown)") : sum.source));
        put(L"PBindPath", noDetails ? std::wstring() : sum.pathMode);
        put(L"PBindValue", noDetails ? std::wstring() : (sum.value.empty() ? std::wstring(broken ? L"(none)" : L"(empty)") : sum.value));
    }
    {
        // Restore is offered once a live edit replaced or overrode the binding; on a working binding it would do
        // nothing.
        const bool offer = bound && g_ctx.bindFn && (replaced || overridden);
        if (IInspectable* row = FindInRow(fe, L"PBindRestoreRow")) { ShowEl(row, offer); row->Release(); }
        if (IInspectable* b = FindInRow(fe, L"PBindRestore")) {
            SetAutomationTextOn(b, L"Restore the binding on " + path, L"", L"");
            void* bb = nullptr;
            if (offer && SUCCEEDED(b->QueryInterface(DevToolsIid<DevToolsXCP::IButtonBase>(), &bb)) && bb) {
                BindRestoreSink* rs = new BindRestoreSink();
                rs->Init(path, BindRestoreSink::Choice::Request, g_expansionRowFe);
                WireKindEditor(rs, bb, DevToolsAddClick, DevToolsRemoveClick);
                reinterpret_cast<IUnknown*>(bb)->Release();
            }
            b->Release();
        }
        DevToolsJson action;
        const bool confirm = diag && DevToolsJsonParse(diag->action, action) &&
                             action.GetString(L"state") == L"confirmation-required";
        if (IInspectable* panel = FindInRow(fe, L"PBindRestoreConfirm")) { ShowEl(panel, confirm); panel->Release(); }
        if (IInspectable* text = FindInRow(fe, L"PBindRestoreScope")) {
            SetTextOn(text, confirm ? action.GetString(L"restoreOwner") + L": " + action.GetString(L"warning") +
                                     L" " + action.GetString(L"restoreDisclosure") : std::wstring());
            text->Release();
        }
        for (const auto& entry : { std::make_pair(L"PBindRestoreYes", BindRestoreSink::Choice::Confirm),
                                   std::make_pair(L"PBindRestoreCancel", BindRestoreSink::Choice::Cancel) }) {
            if (IInspectable* button = FindInRow(fe, entry.first)) {
                SetAutomationTextOn(button, entry.second == BindRestoreSink::Choice::Confirm
                    ? L"Re-apply all compiled bindings for " + path : L"Cancel Restore binding on " + path, L"", L"");
                void* bb = nullptr;
                if (confirm && SUCCEEDED(button->QueryInterface(DevToolsIid<DevToolsXCP::IButtonBase>(), &bb)) && bb) {
                    BindRestoreSink* sink = new BindRestoreSink();
                    sink->Init(path, entry.second, g_expansionRowFe);
                    WireKindEditor(sink, bb, DevToolsAddClick, DevToolsRemoveClick);
                    reinterpret_cast<IUnknown*>(bb)->Release();
                }
                button->Release();
            }
        }
    }
    if (IInspectable* q = FindInRow(fe, L"PDiagQ")) {
        const std::wstring qline = knows ? std::wstring()
            : (pending ? std::wstring(DevToolsBindingRow_PendingText()) : wv.qHead + wv.qEmphasis + wv.qTail);
        SetTextOn(q, qline);
        SetAutomationTextOn(q, path + L" binding question", path + L" binding question", L"");
        ShowEl(q, !qline.empty());
        q->Release();
    }
    if (IInspectable* a = FindInRow(fe, L"PDiag")) {
        // While the managed answer is on its way, the native walk's prose would flash and then be replaced.
        const std::wstring text = (knows || pending) ? std::wstring() : wv.answer;
        SetTextOn(a, text);
        SetAutomationTextOn(a, path + L" binding answer", path + L" binding answer", L"");
        ShowEl(a, !text.empty());
        a->Release();
    }
    if (IInspectable* host = FindInRow(fe, L"PWalkLines")) {
        void* pnl = nullptr; void* kids = nullptr;
        if (SUCCEEDED(host->QueryInterface(DevToolsIid<DevToolsXC::IPanel>(), &pnl)) && pnl &&
            SUCCEEDED(DevToolsPanelGetChildren(pnl, reinterpret_cast<IInspectable**>(&kids))) && kids) {
            DevToolsVecClear(reinterpret_cast<IInspectable*>(kids));
            for (const DevToolsPathWalkStep& s : wv.steps) {
                IInspectable* tb = DevToolsActivate(L"Microsoft.UI.Xaml.Controls.TextBlock");
                if (!tb) continue;
                void* tbi = nullptr;
                if (SUCCEEDED(tb->QueryInterface(DevToolsIid<DevToolsXC::ITextBlock>(), &tbi)) && tbi) {
                    std::wstring line = (s.stop ? std::wstring(DevToolsPathWalk_StopMark()) + L" "
                                                : std::wstring(L"   "))
                                      + s.path + L"   " + s.value;
                    if (!s.type.empty()) line += L"  " + s.type;
                    HSTRING h = MakeStr(line);
                    DevToolsPutText(tbi, h); WindowsDeleteString(h);
                    DevToolsAbi<DevToolsXC::ITextBlock>(tbi)->put_FontSize(11.0);
                    DevToolsPutTextFontWeight(tbi, s.stop ? 700 : 400);
                    DevToolsPutTextTrimming(tbi, (int)DevToolsX::TextTrimming::CharacterEllipsis);
                    reinterpret_cast<IUnknown*>(tbi)->Release();
                }
                if (s.after) {
                    void* ui = nullptr;
                    if (SUCCEEDED(tb->QueryInterface(DevToolsIid<DevToolsX::IUIElement>(), &ui)) && ui) {
                        DevToolsAbi<DevToolsX::IUIElement>(ui)->put_Opacity(0.6);
                        reinterpret_cast<IUnknown*>(ui)->Release();
                    }
                }
                DevToolsVecAppend(reinterpret_cast<IInspectable*>(kids), tb);
                tb->Release();
            }
            reinterpret_cast<IUnknown*>(kids)->Release();
        }
        if (pnl) reinterpret_cast<IUnknown*>(pnl)->Release();
        host->Release();
    }
    if (IInspectable* frame = FindInRow(fe, L"PWalk")) { ShowEl(frame, !wv.steps.empty()); frame->Release(); }
    if (IInspectable* d = FindInRow(fe, L"PWalkAgentNote")) {
        if (wv.revealException)
            SetTextOn(d, L"The exception's type and message live inside a TargetInvocationException and do not "
                         L"survive the ABI. A managed binding host loaded before app startup can read the "
                         L"inner exception directly. Everything else on this row works "
                         L"without it.");
        ShowEl(d, wv.revealException && !knows);
        d->Release();
    }
}

static void RebuildExpansion(void* rowFe, const DevToolsCardRow& r, const std::wstring& path, int edit)
{
    if (!rowFe) return;
    RetireKindEditors(rowFe);
    RetireRowExpandSinks(rowFe, /*descendantsOnly*/ true);
    RevokePaneEvents(path);
    if (IInspectable* host = FindInRow(rowFe, L"PExpand")) {
        void* pnl = nullptr; void* kids = nullptr;
        if (SUCCEEDED(host->QueryInterface(DevToolsIid<DevToolsXC::IPanel>(), &pnl)) && pnl &&
            SUCCEEDED(DevToolsPanelGetChildren(pnl, reinterpret_cast<IInspectable**>(&kids))) && kids)
        {
            DevToolsVecClear(reinterpret_cast<IInspectable*>(kids));
            reinterpret_cast<IUnknown*>(kids)->Release();
        }
        if (pnl) reinterpret_cast<IUnknown*>(pnl)->Release();
        host->Release();
    }
    ReleaseFieldBoxes(path);
    if (EnsureExpansion(rowFe, r, path, edit)) ApplyRowExpansionState(rowFe, path, true);
}


static bool EnsureExpansion(void* rowFe, const DevToolsCardRow& r, const std::wstring& path, int edit)
{
    IInspectable* host = FindInRow(rowFe, L"PExpand");
    if (!host) return false;
    void* pnl = nullptr;
    void* kids = nullptr;
    bool ok = false;
    if (SUCCEEDED(host->QueryInterface(DevToolsIid<DevToolsXC::IPanel>(), &pnl)) && pnl &&
        SUCCEEDED(DevToolsPanelGetChildren(pnl, reinterpret_cast<IInspectable**>(&kids))) && kids)
    {
        unsigned int n = 0;
        DevToolsVecGetSize(reinterpret_cast<IInspectable*>(kids), &n);
        PooledRow* pooled = FindPooledRow(rowFe);
        if (n > 0 && (!pooled || pooled->expansionCurrent)) {
            ok = true;
        } else if (n > 0) {
            // A reused row keeps the expansion it built for another property; fill it in for this one.
            if (void* expFe = RowExpansionElement(rowFe)) {
                RevokePaneEvents(path);
                g_expansionRowFe = rowFe;
                PopulateExpansionInto(expFe, r, path, edit);
                g_expansionRowFe = nullptr;
                reinterpret_cast<IUnknown*>(expFe)->Release();
                ok = true;
            }
        } else if (IInspectable* tmpl = ExpansionTemplateForRow(r, edit)) {
            void* dt = nullptr;
            if (SUCCEEDED(tmpl->QueryInterface(DevToolsIid<DevToolsX::IDataTemplate>(), &dt)) && dt) {
                IInspectable* content = nullptr;
                const HRESULT hr = DevToolsTemplateLoadContent(dt, &content);
                reinterpret_cast<IUnknown*>(dt)->Release();
                // LoadContent can answer S_OK with nothing, and an expansion that never materialized
                // reads exactly like a row with nothing to show.
                if (FAILED(hr) || !content) {
                    DevToolsOverlayLog(L"route1.props expansion LoadContent produced nothing for '%s' hr=0x%08X",
                                  path.c_str(), hr);
                } else {
                    void* expFe = nullptr;
                    if (SUCCEEDED(content->QueryInterface(DevToolsIid<DevToolsX::IFrameworkElement>(), &expFe)) && expFe) {
                        // PopulateExpansionInto reaches the row LINE (for the display value it repaints on
                        // commit) through this, because the expansion's own namescope stops at its root.
                        g_expansionRowFe = rowFe;
                        PopulateExpansionInto(expFe, r, path, edit);
                        g_expansionRowFe = nullptr;
                        DevToolsVecAppend(reinterpret_cast<IInspectable*>(kids),
                                     reinterpret_cast<IInspectable*>(expFe));
                        reinterpret_cast<IUnknown*>(expFe)->Release();
                        ok = true;
                    }
                    content->Release();
                }
            }
        } else {
            DevToolsOverlayLog(L"route1.props no expansion template for row '%s'", path.c_str());
        }
    }
    if (kids) reinterpret_cast<IUnknown*>(kids)->Release();
    if (pnl)  reinterpret_cast<IUnknown*>(pnl)->Release();
    host->Release();
    if (ok)
        if (PooledRow* row = FindPooledRow(rowFe)) row->expansionCurrent = true;
    return ok;
}

static void* LoadRowElement(const std::wstring& path)
{
    IInspectable* tmpl = g_tmplRow;
    if (!tmpl) { DevToolsOverlayLog(L"route1.props no row template for '%s'", path.c_str()); return nullptr; }
    void* dt = nullptr;
    if (FAILED(tmpl->QueryInterface(DevToolsIid<DevToolsX::IDataTemplate>(), &dt)) || !dt) return nullptr;
    IInspectable* content = nullptr;
    const HRESULT hr = DevToolsTemplateLoadContent(dt, &content);
    reinterpret_cast<IUnknown*>(dt)->Release();
    // LoadContent can answer S_OK with nothing, and a row that never materialized reads exactly like
    // a fast one.
    if (FAILED(hr) || !content) {
        DevToolsOverlayLog(L"route1.props LoadContent produced nothing for '%s' hr=0x%08X", path.c_str(), hr);
        return nullptr;
    }
    void* fe = nullptr;
    content->QueryInterface(DevToolsIid<DevToolsX::IFrameworkElement>(), &fe);
    content->Release();
    return fe;
}

static void* BuildRowElement(const DevToolsCardRow& r, const std::wstring& path, int edit)
{
    void* fe = LoadRowElement(path);
    if (fe) PopulateRowLine(fe, r, path, edit);
    return fe;
}



struct PropRowFactory : DevToolsElementFactoryBase
{
    // Rows are pooled and reused: adding and removing elements costs memory WinUI never gives back. A recycled row
    // stays a child of the repeater, which keeps it out of view, until GetElement hands it out again.
HRESULT STDMETHODCALLTYPE GetElement(void* args, void** element) noexcept override
    {
        if (element) *element = nullptr;
        if (!args || !element) return E_POINTER;
        IInspectable* data = nullptr;
        if (FAILED(DevToolsGetArgsData(args, &data)) || !data) return E_FAIL;
        int idx = -1;
        const HRESULT hrU = DevToolsUnboxInt32(data, &idx);
        data->Release();
        if (FAILED(hrU) || idx < 0 || (size_t)idx >= g_paneItems.size()) {
            DevToolsOverlayLog(L"route1.props factory bad index hr=0x%08X idx=%d items=%zu", hrU, idx, g_paneItems.size());
            return E_FAIL;
        }

        const DevToolsPaneItem& item = g_paneItems[(size_t)idx];
        void* fe = nullptr;
        PooledRow pooled;
        if (item.kind == DevToolsPaneItemKind::GroupHeader) {
            pooled.key = kHeaderPoolKey;
            if (IInspectable* reused = TakePooledRow(pooled.key)) {
                reused->QueryInterface(DevToolsIid<DevToolsX::IFrameworkElement>(), &fe);
                reused->Release();
            } else {
                void* dt = nullptr;
                if (!g_tmplHeader ||
                    FAILED(g_tmplHeader->QueryInterface(DevToolsIid<DevToolsX::IDataTemplate>(), &dt)) || !dt) return E_FAIL;
                IInspectable* content = nullptr;
                const HRESULT hr = DevToolsTemplateLoadContent(dt, &content);
                reinterpret_cast<IUnknown*>(dt)->Release();
                if (FAILED(hr) || !content) {
                    DevToolsOverlayLog(L"route1.props group caption produced nothing hr=0x%08X", hr);
                    return E_FAIL;
                }
                content->QueryInterface(DevToolsIid<DevToolsX::IFrameworkElement>(), &fe);
                content->Release();
            }
            if (fe)
                if (IInspectable* n = FindInRow(fe, L"PName")) { SetTextOn(n, item.caption); n->Release(); }
        } else {
            const DevToolsCardRow& row = g_propRows[item.rowIndex];
            const int edit = item.rowIndex < g_paneEditMap.rowIdx.size()
                           ? g_paneEditMap.rowIdx[item.rowIndex] : -1;
            pooled.key = RowPoolKey(row, row.name, edit);
            pooled.path = row.name;
            if (IInspectable* reused = TakePooledRow(pooled.key)) {
                if (SUCCEEDED(reused->QueryInterface(DevToolsIid<DevToolsX::IFrameworkElement>(), &fe)) && fe)
                    ResetPooledRow(fe);
                reused->Release();
            } else {
                fe = LoadRowElement(row.name);
            }
            // Registered before the row is filled in: filling in an open row builds its expansion, which marks
            // this entry current. Registering afterwards would mark it stale and rebuild the editor on reopen.
            if (fe) {
                g_pooledRows[PaneIdentity(reinterpret_cast<IUnknown*>(fe))] = pooled;
                PopulateRowLine(fe, row, row.name, edit);
            }
        }
        if (!fe) return E_FAIL;
        void* ui = nullptr;
        const HRESULT hrElem = reinterpret_cast<IUnknown*>(fe)->QueryInterface(DevToolsIid<DevToolsX::IUIElement>(), &ui);
        void* const identity = PaneIdentity(reinterpret_cast<IUnknown*>(fe));
        if (SUCCEEDED(hrElem) && ui) g_pooledRows.emplace(identity, std::move(pooled));
        else g_pooledRows.erase(identity);
        reinterpret_cast<IUnknown*>(fe)->Release();
        if (FAILED(hrElem) || !ui) return E_FAIL;
        *element = ui;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE RecycleElement(void* args) noexcept override
    {
        IInspectable* element = nullptr;
        const HRESULT hr = DevToolsGetRecycleElement(args, &element);
        if (FAILED(hr)) {
            DevToolsOverlayLog(L"route1.props recycle element failed hr=0x%08X", hr);
            return hr;
        }
        if (element) {
            void* fe = nullptr;
            if (SUCCEEDED(element->QueryInterface(DevToolsIid<DevToolsX::IFrameworkElement>(), &fe)) && fe) {
                RetireKindEditors(fe);
                RetireRowExpandSinks(fe);
                RecycleRow(fe, element);
                reinterpret_cast<IUnknown*>(fe)->Release();
            }
            element->Release();
        }
        return S_OK;
    }
};
static PropRowFactory g_propRowFactory;


static void BuildPaneItems(const std::vector<DevToolsCardRow>& rows)
{
    g_paneItems.clear();
    for (int g = 0; g < PropGroupCount(); ++g) {
        std::vector<size_t> idxs;
        for (size_t i = 0; i < rows.size(); ++i) {
            if (PropGroupIndexForView(rows[i]) != g) continue;
            // The filter matches name AND value AND authored text, so "#FF0000FF" finds every red thing on
            // the element and "margin" finds Margin. A non-match never enters the list, so it cannot be
            // "matched but not rendered" the way it could when rows were containers being hidden.
            if (!g_propFilterQuery.empty() && i < g_propRowLabels.size() &&
                g_propRowLabels[i].find(g_propFilterQuery) == std::wstring::npos) continue;
            idxs.push_back(i);
        }
        {
            std::vector<size_t> keep;
            for (size_t i : idxs) if (PropRowIsRendered(rows[i])) keep.push_back(i);
            idxs.swap(keep);
        }
        if (idxs.empty()) continue;
        std::stable_sort(idxs.begin(), idxs.end(), [&rows](size_t a, size_t b) {
            const bool ca = DevToolsRead_IsCoreProp(rows[a].name), cb = DevToolsRead_IsCoreProp(rows[b].name);
            if (ca != cb) return ca;
            return rows[a].name < rows[b].name;
        });
        DevToolsPaneItem head; head.kind = DevToolsPaneItemKind::GroupHeader; head.group = g;
        head.caption = GroupTitleForView(g);
        g_paneItems.push_back(head);
        for (size_t i : idxs) {
            DevToolsPaneItem it; it.kind = DevToolsPaneItemKind::Row; it.rowIndex = i; it.group = g;
            g_paneItems.push_back(it);
        }
    }
}

static size_t PushPaneItemsToRepeater()
{
    size_t rowsShown = 0;
    for (const auto& it : g_paneItems) if (it.kind == DevToolsPaneItemKind::Row) ++rowsShown;
    if (!g_propRepeater) return rowsShown;
    try {
        auto items = winrt::single_threaded_vector<winrt::Windows::Foundation::IInspectable>();
        for (size_t i = 0; i < g_paneItems.size(); ++i) items.Append(winrt::box_value((int32_t)i));
        const HRESULT hr = DevToolsRepeaterPutItemsSource(g_propRepeater,
                               reinterpret_cast<IInspectable*>(winrt::get_abi(items)));
        if (FAILED(hr))
            DevToolsOverlayLog(L"route1.props put_ItemsSource FAILED hr=0x%08X -- the pane will render no rows", hr);
    } catch (...) {
        DevToolsOverlayLog(L"route1.props could not build the repeater's ItemsSource");
        return 0;
    }
    return rowsShown;
}

static size_t RebuildPaneItems()
{
    BuildPaneItems(g_propRows);
    return PushPaneItemsToRepeater();
}

struct PropShowAllSink : DevToolsSinkBase
{
    virtual HRESULT STDMETHODCALLTYPE Invoke(void*, void*)
    {
        if (gen != g_route1Gen) return S_OK;
        g_propShowAll = !g_propShowAll;
        const size_t shown = RebuildPaneItems();
        UpdatePropEmptyState(shown);
        if (g_propShowAllLbl) {
            HSTRING hs = MakeStr(PropShowAllLabel(g_propRows));
            DevToolsPutText(g_propShowAllLbl, hs);
            WindowsDeleteString(hs);
        }
        DevToolsOverlayLog(L"route1.props showAll=%d -> %zu of %zu rows", (int)g_propShowAll, shown, g_propRowTotal);
        return S_OK;
    }
    void Init() { InitSink(IID_RoutedEventHandler_Del, g_route1Gen); }
};

static IInspectable* FindInRowOrExpansion(void* rowFe, const wchar_t* name)
{
    if (IInspectable* direct = FindInRow(rowFe, name)) return direct;
    IInspectable* host = FindInRow(rowFe, L"PExpand");
    if (!host) return nullptr;
    IInspectable* found = nullptr;
    void* pnl = nullptr;
    void* kids = nullptr;
    if (SUCCEEDED(host->QueryInterface(DevToolsIid<DevToolsXC::IPanel>(), &pnl)) && pnl &&
        SUCCEEDED(DevToolsPanelGetChildren(pnl, reinterpret_cast<IInspectable**>(&kids))) && kids)
    {
        unsigned int n = 0;
        DevToolsVecGetSize(reinterpret_cast<IInspectable*>(kids), &n);
        if (n > 0) {
            IInspectable* first = nullptr;
            if (SUCCEEDED(DevToolsVecGetAt(reinterpret_cast<IInspectable*>(kids), 0, &first)) && first) {
                void* fe = nullptr;
                if (SUCCEEDED(first->QueryInterface(DevToolsIid<DevToolsX::IFrameworkElement>(), &fe)) && fe) {
                    found = FindInRow(fe, name);
                    reinterpret_cast<IUnknown*>(fe)->Release();
                }
                first->Release();
            }
        }
    }
    if (kids) reinterpret_cast<IUnknown*>(kids)->Release();
    if (pnl)  reinterpret_cast<IUnknown*>(pnl)->Release();
    host->Release();
    return found;
}

static void* PaneRowChild(const std::wstring& prop, const wchar_t* childName)
{
    if (!g_propRepeater) return nullptr;
    for (size_t i = 0; i < g_paneItems.size(); ++i) {
        const DevToolsPaneItem& it = g_paneItems[i];
        if (it.kind != DevToolsPaneItemKind::Row || it.rowIndex >= g_propRows.size()) continue;
        const auto& rootName = g_propRows[it.rowIndex].name;
        const bool exact = prop == rootName;
        if (!exact && prop.compare(0, rootName.size() + 1, rootName + L".") != 0) continue;
        const size_t dot = exact ? std::wstring::npos : rootName.size();
        IInspectable* el = nullptr;
        if (FAILED(DevToolsRepeaterTryGetElement(g_propRepeater, (int)i, &el)) || !el) return nullptr;
        void* fe = nullptr;
        void* child = nullptr;
        if (SUCCEEDED(el->QueryInterface(DevToolsIid<DevToolsX::IFrameworkElement>(), &fe)) && fe) {
            const DevToolsCardRow* model = &g_propRows[it.rowIndex];
            size_t start = dot;
            while (fe && start != std::wstring::npos) {
                const size_t end = prop.find(L'.', start + 1);
                const std::wstring name = prop.substr(start + 1, end - start - 1);
                void* next = nullptr;
                if (IInspectable* children = FindInRowOrExpansion(fe, L"PChildren")) {
                    void* panel = nullptr;
                    IInspectable* items = nullptr;
                    if (SUCCEEDED(children->QueryInterface(DevToolsIid<DevToolsXC::IPanel>(), &panel)) && panel) {
                        if (SUCCEEDED(DevToolsPanelGetChildren(panel, &items)) && items) {
                            for (size_t c = 0; c < model->children.size(); ++c) {
                                if (model->children[c].name != name) continue;
                                IInspectable* item = nullptr;
                                if (SUCCEEDED(DevToolsVecGetAt(items, static_cast<unsigned int>(c), &item)) && item) {
                                    item->QueryInterface(DevToolsIid<DevToolsX::IFrameworkElement>(), &next);
                                    item->Release();
                                }
                                model = &model->children[c];
                                break;
                            }
                            items->Release();
                        }
                        reinterpret_cast<IUnknown*>(panel)->Release();
                    }
                    children->Release();
                }
                reinterpret_cast<IUnknown*>(fe)->Release();
                fe = next;
                start = end;
            }
            if (!fe) { el->Release(); return nullptr; }
            if (IInspectable* c = FindInRowOrExpansion(fe, childName)) {
                c->QueryInterface(DevToolsIid<DevToolsX::IUIElement>(), &child);
                c->Release();
            }
            reinterpret_cast<IUnknown*>(fe)->Release();
        }
        el->Release();
        return child;
    }
    return nullptr;
}

static void PopulateExpansionWitnesses(void* fe, const DevToolsCardRow& r, const std::wstring& path)
{
    const DevToolsKind current = CurrentKindOf(r, path);
    bool anyWitness = false;
    if (IInspectable* w = FindInRow(fe, L"PWitAuthored")) {
        std::wstring line = ReactorOriginFor(r, path);
        if (!line.empty()) {
            // The element's C# is this row's source; the XAML branches below have nothing to add.
        } else if (r.authoredKind != L"literal" && !r.authored.empty()) {
            const std::wstring inner = MarkupInner(r.authored);
            const std::wstring body = inner.empty() ? (r.authoredKey.empty() ? r.authored : r.authoredKey) : inner;
            line = std::wstring(OriginChip(r)) + L"  \u00B7  " + body;
        } else if (r.authoredKind == L"literal") {
            line = L"LITERAL  \u00B7  " + r.authored;
        } else if (!r.binding.empty()) {
            const std::wstring inner = MarkupInner(r.binding);
            line = L"BIND  \u00B7  " + (inner.empty() ? r.binding : inner) + L"   (read from the live element)";
        } else if (r.source == L"Binding") {
            line = L"Binding expression unavailable.";
        }
        if (IInspectable* t = FindInRow(fe, L"POrigin")) {
            SetTextOn(t, line);
            SetAutomationTextOn(t, path + L" origin", path + L" origin", L"");
            t->Release();
        }
        ShowEl(w, !line.empty());
        anyWitness = anyWitness || !line.empty();
        w->Release();
    }
    // A recorded assignment names the key DevTools used, not a key recovered from the runtime.
    if (IInspectable* w = FindInRow(fe, L"PWitSession")) {
        std::wstring text, note;
        if (!r.liveResourceKind.empty()) {
            text = std::wstring(r.liveResourceKind == L"themeResource" ? L"{ThemeResource " : L"{StaticResource ") +
                   r.liveResourceKey + L"}";
            note = L"Assigned in DevTools. The original source has not changed.";
        } else if (r.source == kDevToolsReadLiveEditSource && !r.binding.empty()) {
            text = r.binding;
            note = L"grafted with SetBinding onto the running app. Your .xaml still says what it always said.";
        } else if (const SessionAssign* sa = SessionAssignFind(path); sa && r.source != kDevToolsReadLiveEditSource) {
            text = sa->detail;
            note = KindIsResource(sa->kind)
                ? L"assigned by ResolveResource - an ASSIGN, not a rebind. The element no longer reports this "
                  L"key; DevTools names it only because it made the change."
                : L"grafted with SetBinding onto the running app. Your .xaml still says what it always said.";
        } else if (BindingLost(path)) {
            text = L"the binding was replaced with a literal";
            note = g_ctx.bindFn
                ? L"Restore binding below can put it back. If it can't, restart the app."
                : L"This build of DevTools cannot re-attach it. Restart the app to get it back.";
        } else if (LinkLost(path)) {
            text = L"no longer follows " + (r.authoredKey.empty() ? r.authored : r.authoredKey);
            note = L"To follow a resource again, choose ThemeResource or StaticResource above and enter its key.";
        }
        if (IInspectable* t = FindInRow(fe, L"PSessionText")) {
            SetTextOn(t, text);
            SetAutomationTextOn(t, path + L" session note", path + L" session note", L"");
            t->Release();
        }
        if (IInspectable* n = FindInRow(fe, L"PSessionNote")) { SetTextOn(n, note); n->Release(); }
        ShowEl(w, !text.empty());
        anyWitness = anyWitness || !text.empty();
        w->Release();
    }
    if (IInspectable* w = FindInRow(fe, L"PWitChain")) {
        const bool have = r.chain.size() > 1;
        const bool setByDevTools = BindingLost(path) || LinkLost(path) || SessionAssignFind(path) != nullptr ||
                                   DirtyFind(path) != nullptr || DevToolsBindingRow_WasWrittenLive(g_selWire, path);
        if (IInspectable* who = FindInRow(fe, L"PChainWho")) {
            SetTextOn(who, KindIsResource(current)
                ? L"the runtime's precedence chain - a resolved resource keeps no key"
                : (current == DevToolsKind::XBind
                    ? L"the runtime's precedence chain - a compiled binding lands as a plain local value"
                    : L"the runtime's precedence chain"));
            who->Release();
        }
        if (IInspectable* cb = FindInRow(fe, L"PChain")) {
            void* kids = nullptr; void* pnl = nullptr;
            if (SUCCEEDED(cb->QueryInterface(DevToolsIid<DevToolsXC::IPanel>(), &pnl)) && pnl &&
                SUCCEEDED(DevToolsPanelGetChildren(pnl, reinterpret_cast<IInspectable**>(&kids))) && kids) {
                DevToolsVecClear(reinterpret_cast<IInspectable*>(kids));
                if (have) {
                    for (const auto& ce : r.chain) {
                        IInspectable* tb = NewTextBlock(L"");
                        if (!tb) continue;
                        std::wstring cv = ce.value;
                        const bool handleLike = cv.size() >= 10 &&
                            cv.find_first_not_of(L"0123456789") == std::wstring::npos;
                        if (handleLike) cv = ShortType(r.valueType.empty() ? r.type : r.valueType);
                        std::wstring line = (ce.winner ? std::wstring(L"\u25B8 ") : std::wstring(L"   "))
                                          + ce.source + L"  " + cv;
                        // A DevTools write makes the original local-value source line obsolete.
                        if (ce.winner && ce.source == L"Local" && setByDevTools)
                            line += L"   set by DevTools";
                        else if (!ce.file.empty() && ce.line)
                            line += L"   " + SourceFileName(ce.file) + L":" + std::to_wstring(ce.line);
                        SetTextOn(tb, line);
                        void* tbi = nullptr;
                        if (SUCCEEDED(tb->QueryInterface(DevToolsIid<DevToolsXC::ITextBlock>(), &tbi)) && tbi) {
                            DevToolsPutFontSize(tbi, 11.0);
                            DevToolsPutTextTrimming(tbi, (int)DevToolsX::TextTrimming::CharacterEllipsis);
                            reinterpret_cast<IUnknown*>(tbi)->Release();
                        }
                        DevToolsVecAppend(reinterpret_cast<IInspectable*>(kids), tb);
                        tb->Release();
                    }
                }
                reinterpret_cast<IUnknown*>(kids)->Release();
            }
            if (pnl) reinterpret_cast<IUnknown*>(pnl)->Release();
            cb->Release();
        }
        ShowEl(w, have);
        anyWitness = anyWitness || have;
        w->Release();
    }
    if (IInspectable* h = FindInRow(fe, L"PDerivedHdr")) { ShowEl(h, anyWitness); h->Release(); }
}

static std::wstring CurrentEditSeed(const std::wstring& path, const std::wstring& fallback)
{
    const auto* row = FindPropertyRow(g_propRows, path);
    return row ? RowEditSeed(*row) : fallback;
}

// Bring a realized row's edited marker, "was" line and Restore button in line with its edit record.
static void UpdateEditedUi(const std::wstring& prop)
{
    const EditRecord* rec = DirtyFind(prop);
    const bool edited = rec != nullptr;
    const bool appChanged = !edited && AppChanged(g_selWire, prop);
    if (void* dot = PaneRowChild(prop, L"PDot")) {
        DevToolsPutVisibility(dot, edited ? 0 : 1);
        reinterpret_cast<IUnknown*>(dot)->Release();
    }
    // Restore has nothing to put back once the binding is gone, and saying otherwise is the lie removed.
    if (void* rs = PaneRowChild(prop, L"PRestore")) {
        DevToolsPutVisibility(rs, (edited && !BindingLost(prop)) ? 0 : 1);
        reinterpret_cast<IUnknown*>(rs)->Release();
    }
    if (void* hdr = PaneRowChild(prop, L"PEditedHdr")) {
        DevToolsPutVisibility(hdr, edited ? 0 : 1);
        reinterpret_cast<IUnknown*>(hdr)->Release();
    }
    if (void* was = PaneRowChild(prop, L"PEditedWas")) {
        if (edited || appChanged) SetTextOn(reinterpret_cast<IInspectable*>(was), edited ? EditedWasText(*rec) : AppChangedText(prop));
        DevToolsPutVisibility(was, (edited || appChanged) ? 0 : 1);
        reinterpret_cast<IUnknown*>(was)->Release();
    }
}

static bool FeedsLayoutSection(const std::wstring& name);
static void RedrawLayoutSectionFromRows(InstanceHandle wire);

static bool RefreshCommittedValue(const std::wstring& prop)
{
    std::vector<DevToolsCardRow> fresh;
    std::wstring type, name, authoredState, authoredXaml;
    if (!g_ctx.rowsFn) {
        DevToolsOverlayLog(L"route1.props refresh read failed for '%s'", prop.c_str());
        return false;
    }
    ReadPaneRows(g_selWire, type, name, fresh, authoredState, authoredXaml);
    ReconcileEditRecords(g_selWire, fresh);
    auto* current = FindPropertyRow(g_propRows, prop);
    const auto* updated = FindPropertyRow(fresh, prop);
    if (!current || !updated) {
        DevToolsOverlayLog(L"route1.props refresh row missing for '%s'", prop.c_str());
        return false;
    }
    *current = *updated;
    for (size_t i = 0; i < g_propRows.size() && i < g_propRowLabels.size(); ++i) {
        const auto& row = g_propRows[i];
        std::wstring label = row.name + L" " + row.value + L" " + row.authored;
        for (auto& c : label) if (c >= L'A' && c <= L'Z') c = static_cast<wchar_t>(c + 32);
        g_propRowLabels[i] = std::move(label);
    }
    if (void* value = PaneRowChild(prop, L"PValue")) {
        PopulateRowValue(static_cast<IInspectable*>(value), *current, prop);
        reinterpret_cast<IUnknown*>(value)->Release();
    }
    if (void* header = PaneRowChild(prop, L"PHeader")) {
        NamePropertyHeader(static_cast<IInspectable*>(header), *current, prop);
        reinterpret_cast<IUnknown*>(header)->Release();
    }
    // Refresh evidence without rebuilding editors or replacing unfinished input.
    if (void* frame = PaneRowChild(prop, L"PExpFrame")) {
        void* fe = nullptr;
        if (SUCCEEDED(reinterpret_cast<IUnknown*>(frame)->QueryInterface(
                DevToolsIid<DevToolsX::IFrameworkElement>(), &fe)) && fe) {
            PopulateExpansionWitnesses(fe, *current, prop);
            reinterpret_cast<IUnknown*>(fe)->Release();
        }
        reinterpret_cast<IUnknown*>(frame)->Release();
    }
    if (current->editKind == L"color") {
        if (void* preset = PaneRowChild(prop, L"PPreset")) {
            void* selector = nullptr;
            HRESULT hr = reinterpret_cast<IUnknown*>(preset)->QueryInterface(
                DevToolsIid<DevToolsXCP::ISelector>(), &selector);
            if (SUCCEEDED(hr) && selector) {
                int selected = -1;
                hr = DevToolsGetSelectedIndex(selector, &selected);
                const auto& colors = ColorPresets();
                if (SUCCEEDED(hr) && selected >= 0 && static_cast<size_t>(selected) < colors.size() &&
                    _wcsicmp(colors[selected].second.c_str(), RowEditSeed(*current).c_str()) != 0) {
                    // Clearing raises SelectionChanged with -1, which cannot commit a preset.
                    hr = DevToolsPutSelectedIndex(selector, -1);
                }
                reinterpret_cast<IUnknown*>(selector)->Release();
            }
            if (FAILED(hr)) DevToolsOverlayLog(L"route1.props preset refresh failed for '%s' hr=0x%08X", prop.c_str(), hr);
            reinterpret_cast<IUnknown*>(preset)->Release();
        }
        if (void* swatch = PaneRowChild(prop, L"PSwatch")) {
            PopulateColorSwatch(static_cast<IInspectable*>(swatch), RowEditSeed(*current));
            reinterpret_cast<IUnknown*>(swatch)->Release();
        }
    }
    // The live refresh will see this row already up to date, so redraw Size & spacing here.
    if (FeedsLayoutSection(prop)) RedrawLayoutSectionFromRows(g_selWire);
    return true;
}
static int WirePropRepeater(void* fragFe)
{
    if (g_propRepeater) { reinterpret_cast<IUnknown*>(g_propRepeater)->Release(); g_propRepeater = nullptr; }
    IInspectable* rep = FindInRow(fragFe, L"PropRepeater");
    if (!rep) { DevToolsOverlayLog(L"route1.props PropRepeater not found -- the pane will render no rows"); return 0; }
    rep->QueryInterface(DevToolsIid<DevToolsXC::IItemsRepeater>(), &g_propRepeater);
    rep->Release();
    if (!g_propRepeater) return 0;
    const HRESULT hrT = DevToolsRepeaterPutItemTemplate(g_propRepeater,
                            static_cast<DevToolsElementFactoryBase*>(&g_propRowFactory));
    if (FAILED(hrT)) {
        DevToolsOverlayLog(L"route1.props put_ItemTemplate FAILED hr=0x%08X -- no row will ever be built", hrT);
        return 0;
    }
    return (int)PushPaneItemsToRepeater();
}
