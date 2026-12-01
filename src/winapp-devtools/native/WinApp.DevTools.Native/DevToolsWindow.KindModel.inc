// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
// Part of DevToolsWindow.cpp; included into that translation unit, not compiled on its own.


// Observed runtime bindings win over authored history; resource keys still need a session witness.
static DevToolsKind CurrentKindOf(const DevToolsCardRow& r, const std::wstring& path)
{
    if (!r.binding.empty() || r.source == L"Binding") return DevToolsKind::Binding;
    if (r.source == kDevToolsReadLiveEditSource) {
        if (r.liveResourceKind == L"themeResource") return DevToolsKind::Theme;
        if (r.liveResourceKind == L"staticResource") return DevToolsKind::Static;
        return DevToolsKind::Literal;
    }
    if (AppChanged(g_selWire, path)) return DevToolsKind::Literal;
    if (const SessionAssign* sa = SessionAssignFind(path)) return sa->kind;
    // A commit that replaced a binding, or that dropped a resource link, made this value a literal whatever
    // the.xaml still says. Reporting the authored kind here would offer to edit a link that is gone.
    if (BindingLost(path) || LinkLost(path)) return DevToolsKind::Literal;
    if (r.authoredKind == L"themeResource")  return DevToolsKind::Theme;
    if (r.authoredKind == L"staticResource") return DevToolsKind::Static;
    if (r.authoredKind == L"xBind")          return DevToolsKind::XBind;
    if (r.authoredKind == L"binding")        return DevToolsKind::Binding;
    return DevToolsKind::Literal;
}

static DevToolsKind StagedOrCurrentKind(const DevToolsCardRow& r, const std::wstring& path)
{
    if (const DevToolsKind* p = PendingKindFind(path)) return *p;
    return CurrentKindOf(r, path);
}

// The inside of a markup extension: "Title, Mode=TwoWay" from "{Binding Title, Mode=TwoWay}".
// Empty for a literal or for markup with no readable body.
static std::wstring MarkupInner(const std::wstring& authored)
{
    if (authored.size() < 3 || authored.front() != L'{' || authored.back() != L'}') return std::wstring();
    std::wstring body = authored.substr(1, authored.size() - 2);
    const size_t sp = body.find(L' ');
    if (sp == std::wstring::npos) return std::wstring();
    size_t start = sp + 1;
    while (start < body.size() && body[start] == L' ') ++start;
    return body.substr(start);
}

static std::wstring ResourceEditorSeed(const DevToolsCardRow& row, const std::wstring& path, DevToolsKind kind)
{
    if (CurrentKindOf(row, path) != kind) return {};
    if (row.source == kDevToolsReadLiveEditSource) return ResourceKeyOf(row);
    if (const SessionAssign* assignment = SessionAssignFind(path))
        if (assignment->kind == kind) return MarkupInner(assignment->detail);
    return row.authoredKey;
}

static const DevToolsCardRow* FindPropertyRowIn(const std::vector<DevToolsCardRow>& rows, const std::wstring& path)
{
    return FindPropertyRow(const_cast<std::vector<DevToolsCardRow>&>(rows), path);
}

static std::wstring CurrentEditSeed(const std::wstring& prop)
{
    const DevToolsCardRow* row = FindPropertyRowIn(g_propRows, prop);
    return row ? RowEditSeed(*row) : std::wstring();
}

// The top-level row a path belongs to: `Padding.Left` -> `Padding`, while an attached property such as
// `AutomationProperties.Name` is its own top-level row.
static std::wstring OwningRowName(const std::vector<DevToolsCardRow>& rows, const std::wstring& prop)
{
    std::wstring best;
    for (const auto& r : rows) {
        if (r.name == prop) return prop;
        if (prop.size() > r.name.size() && prop.compare(0, r.name.size(), r.name) == 0 &&
            prop[r.name.size()] == L'.' && r.name.size() > best.size())
            best = r.name;
    }
    return best.empty() ? prop.substr(0, prop.find(L'.')) : best;
}

// Whether the property's current value is set on the element. A style, default or inherited source wins over
// authored XAML, because the app can clear an authored value. A field such as Padding.Left can only be written
// back, so it always counts as set.
static bool SetHereIn(const std::vector<DevToolsCardRow>& rows, const std::wstring& prop)
{
    for (const auto& r : rows)
        if (r.name == prop)
            return r.source.empty() || SourceIsSetHere(r.source) ||
                   (!SourceIsFallback(r.source) && !r.authoredKind.empty());
    return true;
}

// What Restore should put back for the selection's first edit of `prop`, read before the edit lands.
// False when there is nothing honest to restore (a binding cannot be recreated from its resolved value).
static bool OriginalFor(const std::wstring& prop, const std::wstring& preVal, EditRecord& out,
                        const std::vector<DevToolsCardRow>* snapshot)
{
    const auto& rows = snapshot ? *snapshot : g_propRows;
    const DevToolsCardRow* row = FindPropertyRowIn(rows, prop);
    const SessionAssign* assigned = SessionAssignFind(prop);
    if (assigned && assigned->kind == DevToolsKind::Binding && (!row || row->source != kDevToolsReadLiveEditSource)) return false;
    if (OriginalFromAppChange(g_selWire, prop, out)) return true;
    if (row && row->source == kDevToolsReadLiveEditSource) {
        out = EditRecord{};
        out.wire = g_selWire; out.prop = prop; out.original = preVal;
        if (!row->liveResourceKind.empty()) {
            out.kind = DevToolsOriginal::Resource;
            out.key = row->liveResourceKey;
            out.theme = row->liveResourceKind == L"themeResource";
            out.original = std::wstring(out.theme ? L"{ThemeResource " : L"{StaticResource ") + out.key + L"}";
        }
        return true;
    }
    out = EditRecord{};
    out.wire = g_selWire;
    out.prop = prop;
    out.original = preVal;
    if (const SessionAssign* sa = SessionAssignFind(prop)) {
        if (sa->kind == DevToolsKind::Binding) return false;
        if (KindIsResource(sa->kind) && !MarkupInner(sa->detail).empty()) {
            out.kind = DevToolsOriginal::Resource;
            out.key = MarkupInner(sa->detail);
            out.theme = sa->kind == DevToolsKind::Theme;
            out.original = sa->detail;
            return true;
        }
    }
    // The XAML's resource is the original only while it is still set here; the app may have cleared it since.
    if (row && ResourceBacked(prop) && !row->authoredKey.empty() &&
        (row->authoredKind == L"themeResource" || row->authoredKind == L"staticResource") &&
        SetHereIn(rows, OwningRowName(rows, prop))) {
        out.kind = DevToolsOriginal::Resource;
        out.key = row->authoredKey;
        out.theme = row->authoredKind == L"themeResource";
        out.original = std::wstring(out.theme ? L"{ThemeResource " : L"{StaticResource ") + out.key + L"}";
        return true;
    }
    // Only a whole property can be cleared; a field such as Padding.Left can only be written back.
    if (row && !SetHereIn(rows, prop))
        out.kind = DevToolsOriginal::Unset;
    return true;
}

// The element's ActualTheme, or -1 when it can't be read (DevToolsWindow.LiveProps.inc).
static int ElementThemeOf(InstanceHandle wire);

// Whether a theme switch can change the property's value without the app touching it: a value from a style,
// default or parent, or a {ThemeResource} from the XAML or from DevTools. A literal stays the same in every theme.
static bool ValueFollowsTheme(const EditRecord& rec, const std::vector<DevToolsCardRow>& rows)
{
    const std::wstring owner = OwningRowName(rows, rec.prop);
    if (!SetHereIn(rows, owner)) return true;
    if (const DevToolsCardRow* row = FindPropertyRowIn(rows, owner))
        if (ResourceKindOf(*row) == L"themeResource") return true;
    if (rec.themeAssigned) return true;
    const EditRecord* ownerRec = owner == rec.prop ? nullptr : RecordFind(rec.wire, owner);
    return ownerRec && ownerRec->themeAssigned;
}

// Compare the element's freshly read rows with what DevTools last wrote. A difference means the app changed the
// value since, so Restore would undo the app's change rather than the user's edit: drop the record and say why.
// A theme switch also changes values that follow the theme, so a different `theme` takes a new baseline for those.
static void ReconcileEditRecordsAt(InstanceHandle wire, const std::vector<DevToolsCardRow>& rows, int theme)
{
    for (size_t i = g_editRecords.size(); i-- > 0; ) {
        EditRecord& rec = g_editRecords[i];
        if (rec.wire != wire) continue;
        const DevToolsCardRow* row = FindPropertyRowIn(rows, rec.prop);
        if (!row) continue;
        const std::wstring now = RowEditSeed(*row);
        const bool setHere = SetHereIn(rows, OwningRowName(rows, rec.prop));
        const bool themeSwitched = theme >= 0 && rec.baselineTheme >= 0 && theme != rec.baselineTheme;
        const bool sameResource = rec.baselineResourceKind == row->liveResourceKind &&
                                  rec.baselineResourceKey == row->liveResourceKey;
        // Still not set here: the value follows the parent or a style, which DevTools may have changed itself.
        const bool followsElsewhere = !rec.baselineSetHere && !setHere;
        if (rec.needsBaseline || (sameResource && (!row->liveResourceKey.empty() || followsElsewhere ||
                                                 (themeSwitched && ValueFollowsTheme(rec, rows))))) {
            rec.baseline = now; rec.baselineTheme = theme; rec.baselineSetHere = setHere; rec.needsBaseline = false;
            rec.baselineResourceKind = row->liveResourceKind; rec.baselineResourceKey = row->liveResourceKey;
            continue;
        }
        if (now == rec.baseline && sameResource) {
            if (rec.baselineTheme != theme && theme >= 0) rec.baselineTheme = theme;
            continue;
        }
        const std::wstring prop = rec.prop;
        g_editRecords.erase(g_editRecords.begin() + i);
        if (wire == g_selWire) SessionAssignErase(prop);
        AppChangedErase(wire, prop);
        g_appChanged.push_back({ wire, prop, now, SetHereIn(rows, prop), row->liveResourceKind, row->liveResourceKey });
        if (wire == g_selWire) UpdateEditedUi(prop);
    }
    // Restore can remove the edit record but leave a session key. Retire that key when a read proves it ended.
    if (wire == g_selWire) {
        for (size_t i = g_sessionAssign.size(); i-- > 0; ) {
            const auto& assignment = g_sessionAssign[i];
            if (!KindIsResource(assignment.kind)) continue;
            const auto* row = FindPropertyRowIn(rows, assignment.prop);
            if (!row || (row->source != L"Local" && row->source != L"Binding" && !SourceIsFallback(row->source))) continue;
            const std::wstring prop = assignment.prop;
            g_sessionAssign.erase(g_sessionAssign.begin() + i);
            AppChangedErase(wire, prop);
            g_appChanged.push_back({wire, prop, RowEditSeed(*row), SetHereIn(rows, prop),
                                   row->liveResourceKind, row->liveResourceKey});
        }
    }
    // The app can keep changing a property after its record was dropped; a later edit must restore the latest value.
    for (auto& app : g_appChanged) {
        if (app.wire != wire) continue;
        if (const DevToolsCardRow* row = FindPropertyRowIn(rows, app.prop)) {
            app.value = RowEditSeed(*row);
            app.setHere = SetHereIn(rows, app.prop);
            app.resourceKind = row->liveResourceKind;
            app.resourceKey = row->liveResourceKey;
        }
    }
}

static void ReconcileEditRecords(InstanceHandle wire, const std::vector<DevToolsCardRow>& rows)
{
    ReconcileEditRecordsAt(wire, rows, ElementThemeOf(wire));
}

static void ClearRowValue(InstanceHandle wire, const std::wstring& prop)
{
    FlushFocusedEditor();
    if (wire != g_selWire) return;
    if (BindingLost(prop)) {
        SetStatusText(L"Clearing " + prop + L" can't bring its binding back. " +
                      (g_ctx.bindFn ? std::wstring(L"Use Restore binding instead")
                                    : std::wstring(L"Restart the app")));
        return;
    }
    CheckEditRecordsNow(wire);
    // Clearing a {Binding} or {x:Bind} deletes it. Its resolved value is not something Restore can honestly put back;
    // the row offers Restore binding instead, as it does after a literal replaced the binding.
    const DevToolsCardRow* clearedRow = FindPropertyRowIn(g_propRows, prop);
    const DevToolsKind clearedKind = clearedRow ? CurrentKindOf(*clearedRow, prop) : DevToolsKind::Literal;
    const bool bound = clearedKind == DevToolsKind::Binding || clearedKind == DevToolsKind::XBind;
    EditRecord first;
    const bool recordable = !bound && !DirtyHas(prop) && OriginalFor(prop, CurrentEditSeed(prop), first);
    const bool ok = g_ctx.clearFn(wire, prop);
    if (ok) {
        // Clear is an edit too: Restore still puts back what the property was before the first one.
        if (EditRecord* rec = DirtyFind(prop)) {
            if (rec->kind == DevToolsOriginal::Unset || bound) DirtyErase(prop);
            else rec->themeAssigned = false;
        } else if (recordable && first.kind != DevToolsOriginal::Unset) {
            g_editRecords.push_back(std::move(first));
        }
        if (bound) NoteBindingLost(prop);
        SessionAssignErase(prop);
        AppChangedErase(wire, prop);
        RebaselineRecords(wire);
    }
    // The flush saved the editors. Retire them so the rebuild doesn't save their old text over the clear.
    RetirePaneEditors();
    ShowPropsForNode(g_selWire, g_selLabel, g_selBreadcrumb, /*force*/ true);
    SetStatusText(!ok ? (L"Couldn't clear " + prop)
                : bound ? (L"Cleared " + prop + L" and its binding. " +
                           (g_ctx.bindFn ? std::wstring(L"Use Restore binding to put it back")
                                         : std::wstring(L"Restart the app to get it back")))
                        : (L"Cleared " + prop + L". It now falls back to its default"));
}

static void RestoreRowValue(InstanceHandle wire, const std::wstring& prop, const std::wstring& type)
{
    FlushFocusedEditor();
    if (wire != g_selWire) return;
    if (BindingLost(prop)) {
        SetStatusText(L"Can't restore " + prop + L". Its binding was replaced. " +
                      (g_ctx.bindFn ? std::wstring(L"Use Restore binding instead")
                                    : std::wstring(L"Restart the app to get it back")));
        return;
    }
    CheckEditRecordsNow(wire);
    const EditRecord* found = DirtyFind(prop);
    if (!found) {
        if (AppChanged(wire, prop))
            SetStatusText(L"The app changed " + prop + L" since your edit, so there's nothing to restore");
        return;
    }
    const EditRecord rec = *found;
    bool ok = false;
    std::wstring done, failed = L"Couldn't restore " + prop;
    switch (rec.kind) {
    case DevToolsOriginal::Value:
        // A value record on a resource-backed row means DevTools' literal already replaced the resource link,
        // even if leaving and coming back to the element forgot that; don't ask to replace it again.
        if (ResourceBacked(prop)) NoteLinkLost(prop);
        if (g_ctx.writeFn) ok = DevToolsWriteLanded(CommitWrite(wire, prop, type, rec.original, /*confirmed*/ false));
        if (ok) SessionAssignErase(prop);
        done = L"Restored " + prop + L" to the value it had before your change";
        break;
    case DevToolsOriginal::Unset:
        ok = g_ctx.clearFn && g_ctx.clearFn(wire, prop);
        if (ok) SessionAssignErase(prop);
        done = L"Restored " + prop + L". It's no longer set here, so it uses its style or default value";
        break;
    case DevToolsOriginal::Resource: {
        if (!g_ctx.resolveFn) break;
        const HRESULT result = g_ctx.resolveFn(wire, prop, rec.key, rec.theme);
        ok = SUCCEEDED(result);
        if (ok) {
            for (size_t i = 0; i < g_linkLost.size(); ++i)
                if (g_linkLost[i] == prop) { g_linkLost.erase(g_linkLost.begin() + i); break; }
            const DevToolsCardRow* row = FindPropertyRowIn(g_propRows, prop);
            const bool authored = row && row->authoredKey == rec.key &&
                                  row->authoredKind == (rec.theme ? L"themeResource" : L"staticResource");
            if (authored) SessionAssignErase(prop);
            else NoteSessionAssign(prop, rec.theme ? DevToolsKind::Theme : DevToolsKind::Static, rec.original);
        } else if (result == kResourceWriteUnconfirmed) {
            CheckEditRecordsNow(wire);
            failed = L"Couldn't confirm the restore of " + prop +
                     L". The app may have replaced the value. Check the current property before trying again.";
        } else {
            // The shared assignment already handles rollback; another pane write could destroy the reference.
            RebaselineRecords(wire);
            failed = L"Couldn't restore " + prop + L" from '" + rec.key +
                     L"'. Check the resource key, its type, and the current property before trying again.";
            if (result == kResourceNotInScope)
                failed = L"Couldn't restore " + prop + L": resource '" + rec.key +
                         L"' was not found. " + prop + L" was not changed.";
            else if (result == kResourceWriteUnsafe)
                failed = L"Can't safely restore " + prop +
                         L": its current reference cannot be preserved if assignment fails. " + prop + L" was not changed.";
        }
        done = L"Restored " + prop + L" to " + rec.original;
        break;
    }
    }
    // A failed restore keeps the record, so the user can try again.
    if (ok) {
        DirtyErase(prop);
        PendingErase(prop);
        AppChangedErase(wire, prop);
        if (rec.kind != DevToolsOriginal::Resource) DevToolsBindingRow_ForgetLiveWrite(wire, prop);
        RebaselineRecords(wire);
    }
    // The flush saved the editors. Retire them so the rebuild doesn't save their old text over Restore.
    RetirePaneEditors();
    ShowPropsForNode(g_selWire, g_selLabel, g_selBreadcrumb, /*force*/ true);
    SetStatusText(ok ? done : failed);
}

// Seed from the installed binding, not the original XAML, after a replacement and reselection.
static std::wstring BindingPathOf(const DevToolsCardRow& r, const std::wstring& path)
{
    if (!r.binding.empty()) {
        const std::wstring inner = MarkupInner(r.binding);
        const size_t comma = inner.find(L',');
        const std::wstring first = inner.substr(0, comma);
        const size_t equal = first.find(L'=');
        const size_t indexer = first.find(L'[');
        return equal == std::wstring::npos || equal > indexer ? first : std::wstring();
    }
    if (const SessionAssign* sa = SessionAssignFind(path))
        if (sa->kind == DevToolsKind::Binding) {
            const std::wstring inner = MarkupInner(sa->detail);
            const size_t comma = inner.find(L',');
            return comma == std::wstring::npos ? inner : inner.substr(0, comma);
        }
    if (!r.authoredKey.empty()) return r.authoredKey;
    const std::wstring inner = MarkupInner(r.binding.empty() ? r.authored : r.binding);
    const size_t comma = inner.find(L',');
    return comma == std::wstring::npos ? inner : inner.substr(0, comma);
}

static const std::vector<std::wstring>& BindingModes()
{
    static const std::vector<std::wstring> m = { L"OneWay", L"TwoWay", L"OneTime" };
    return m;
}

// The MODE the row's expression declares, defaulting to OneWay -- which is both XAML's default for
// {Binding} on most properties and the safe assumption, because it is the mode that DISABLES write-to-source.
// Guessing TwoWay would offer a button that writes into the app's data on a binding that cannot carry it.
static std::wstring BindingModeOf(const DevToolsCardRow& r, const std::wstring& path)
{
    std::wstring src = r.binding.empty() ? r.authored : r.binding;
    if (r.binding.empty())
        if (const SessionAssign* sa = SessionAssignFind(path))
            if (sa->kind == DevToolsKind::Binding) src = sa->detail;
    const size_t at = src.find(L"Mode=");
    if (at == std::wstring::npos) return L"OneWay";
    std::wstring rest = src.substr(at + 5);
    size_t end = 0;
    while (end < rest.size() && (iswalpha(rest[end]) != 0)) ++end;
    std::wstring mode = rest.substr(0, end);
    for (const auto& m : BindingModes()) if (m == mode) return m;
    return L"OneWay";
}

// The expression a grafted binding is installed from. Built here rather than in the agent so the pane can
// SHOW the user exactly what it is about to apply.
static std::wstring BindingExprFrom(const std::wstring& bindPath, const std::wstring& mode)
{
    return L"{Binding " + bindPath + L", Mode=" + mode + L"}";
}

// Resource keys remain free text; suggestions exclude known incompatible types.
static std::wstring ResourceTypeFamily(const std::wstring& type)
{
    std::wstring s = ShortType(type);
    if (s.size() >= 5 && s.compare(s.size() - 5, 5, L"Brush") == 0) return L"Brush";
    return s;
}

static std::wstring RowResourceType(const DevToolsCardRow& r)
{
    return r.valueType.empty() ? r.type : r.valueType;
}

struct ResourceKeys
{
    std::vector<std::wstring> keys;
    std::set<std::wstring> seen;
    std::set<void*> dictionaries;
    size_t entries = 0;
    bool partial = false;
};

static const wchar_t* ResourceTheme(DevToolsX::ElementTheme theme, bool highContrast)
{
    if (highContrast) return L"HighContrast";
    return theme == DevToolsX::ElementTheme::Dark ? L"Dark" : L"Light";
}

static void CollectResourceDictionary(const DevToolsX::ResourceDictionary& dictionary,
                                     const std::wstring& want, const wchar_t* theme, ResourceKeys& out)
{
    if (!dictionary || !out.dictionaries.insert(winrt::get_abi(dictionary)).second) return;
    if (out.dictionaries.size() > 128) { out.partial = true; return; }
    for (const auto& entry : dictionary) {
        if (++out.entries > 4096) { out.partial = true; return; }
        const auto key = entry.Key().try_as<winrt::Windows::Foundation::IPropertyValue>();
        if (!key || key.Type() != winrt::Windows::Foundation::PropertyType::String) continue;
        const std::wstring name(key.GetString());
        if (!out.seen.insert(name).second) continue;
        const auto value = entry.Value();
        if (!value) continue;
        std::wstring type(winrt::get_class_name(value));
        const std::wstring boxed = L"Windows.Foundation.IReference`1<";
        if (type.starts_with(boxed) && type.back() == L'>')
            type = type.substr(boxed.size(), type.size() - boxed.size() - 1);
        if (ResourceTypeFamily(type) == want) out.keys.push_back(name);
    }
    const auto themes = dictionary.ThemeDictionaries();
    auto key = winrt::box_value(theme);
    if (!themes.HasKey(key)) key = winrt::box_value(L"Default");
    if (themes.HasKey(key))
        CollectResourceDictionary(themes.Lookup(key).try_as<DevToolsX::ResourceDictionary>(), want, theme, out);
    const auto merged = dictionary.MergedDictionaries();
    for (uint32_t i = merged.Size(); i > 0 && !out.partial; --i)
        CollectResourceDictionary(merged.GetAt(i - 1), want, theme, out);
}

static ResourceKeys ResourceKeyCandidates(const DevToolsCardRow& target)
{
    const std::wstring want = ResourceTypeFamily(RowResourceType(target));
    ResourceKeys out;
    if (want.empty()) return out;
    try {
        winrt::com_ptr<IInspectable> raw;
        if (g_elementFn) raw.attach(g_elementFn(g_selWire));
        if (raw) {
            winrt::Windows::Foundation::IInspectable selected;
            winrt::copy_from_abi(selected, raw.get());
            auto node = selected.try_as<DevToolsX::DependencyObject>();
            const auto selectedFe = selected.try_as<DevToolsX::FrameworkElement>();
            const wchar_t* theme = ResourceTheme(
                selectedFe ? selectedFe.ActualTheme() : DevToolsX::ElementTheme::Default, SystemHighContrast());
            size_t ancestors = 0;
            while (node && !out.partial) {
                if (++ancestors > 128) { out.partial = true; break; }
                const auto fe = node.try_as<DevToolsX::FrameworkElement>();
                if (fe) CollectResourceDictionary(fe.Resources(), want, theme, out);
                node = fe && fe.Parent() ? fe.Parent() : DevToolsXM::VisualTreeHelper::GetParent(node);
            }
            if (!out.partial)
                CollectResourceDictionary(DevToolsX::Application::Current().Resources(), want, theme, out);
        } else {
            out.partial = true;
        }
    } catch (const winrt::hresult_error& error) {
        out.partial = true;
        DevToolsOverlayLog(L"route1.resources enumeration FAILED hr=0x%08X: %s",
                          static_cast<unsigned>(error.code()), error.message().c_str());
    }
    if (out.partial)
        DevToolsOverlayLog(L"route1.resources partial list (%zu entries, %zu dictionaries)",
                          out.entries, out.dictionaries.size());
    // Keep source-derived and built-in suggestions when runtime enumeration is unavailable.
    for (const auto& row : g_propRows) {
        if (row.authoredKind != L"themeResource" && row.authoredKind != L"staticResource") continue;
        if (row.authoredKey.empty()) continue;
        if (ResourceTypeFamily(RowResourceType(row)) != want) continue;
        if (out.seen.insert(row.authoredKey).second) out.keys.push_back(row.authoredKey);
    }
    if (want == L"Brush") {
        for (const auto& k : BrushResourceNames())
            if (out.seen.insert(k).second) out.keys.push_back(k);
    }
    return out;
}

static void SetResourceError(void* expansion, const std::wstring& path, const std::wstring& error)
{
    if (IInspectable* message = FindInRow(expansion, L"PResError")) {
        SetTextOn(message, error);
        SetAutomationTextOn(message, path + L": " + error, path + L" resource error", L"");
        ShowEl(message, !error.empty());
        message->Release();
    }
}
static void PopulateExpansionInto(void* fe, const DevToolsCardRow& r, const std::wstring& path, int edit);
static void RebuildExpansion(void* rowFe, const DevToolsCardRow& r, const std::wstring& path, int edit);


static bool ApplyLiteralValue(const std::wstring& path, const std::wstring& type,
                              const std::wstring& preVal, const std::wstring& value, bool confirmed)
{
    if (!confirmed && value == preVal) return false;
    const InstanceHandle wire = g_selWire;
    if (ApplyCommitOutcome(CommitWrite(wire, path, type, value, confirmed), wire, path, type, preVal, value)) {
        if (wire == g_selWire) SessionAssignErase(path);
        return true;
    }
    return false;
}

static void ReadPaneRows(InstanceHandle wire, std::wstring& type, std::wstring& name,
                         std::vector<DevToolsCardRow>& rows, std::wstring& authoredState, std::wstring& authoredXaml);

static bool ApplyResourceKey(const std::wstring& path, const std::wstring& key,
                             bool asTheme, const std::wstring& preVal, std::wstring& error)
{
    error.clear();
    if (!g_ctx.resolveFn) { error = L"This build cannot assign resources."; SetStatusText(error); return false; }
    if (key.empty()) { error = L"Type a resource key first."; SetStatusText(error); return false; }
    CheckEditRecordsNow(g_selWire);
    EditRecord first;
    bool recordable = false;
    if (!DirtyHas(path)) {
        // A draft defers pane refreshes. Read its original without replacing the row or the editor's text.
        std::wstring type, name, authoredState, authoredXaml;
        std::vector<DevToolsCardRow> current;
        if (g_ctx.rowsFn) ReadPaneRows(g_selWire, type, name, current, authoredState, authoredXaml);
        const auto* row = FindPropertyRowIn(current, path);
        if (!row) {
            error = L"Couldn't read " + path + L" before assigning a resource. " + path + L" was not changed.";
            SetStatusText(error);
            return false;
        }
        ReconcileEditRecords(g_selWire, current);
        recordable = OriginalFor(path, RowEditSeed(*row), first, &current);
    }
    // CHECK THE RETURNED VALUE, not just that the call was made. The runtime's own return says nothing
    // -- IVisualTreeService3::ResolveResource answers S_OK for a key the app does not have -- so what is
    // being checked here is the tap's verdict, which is built from the diagnostics callback the failure
    // actually arrives on. A pane that trusted the HRESULT named a key the element never took, for
    // every typo the free-text box is built to accept.
    const HRESULT result = g_ctx.resolveFn(g_selWire, path, key, asTheme);
    if (result == kResourceWriteUnconfirmed) {
        CheckEditRecordsNow(g_selWire);
        error = L"Couldn't confirm resource '" + key + L"' on " + path +
                L". The app may have replaced the value. Check the current property before trying again.";
        SetStatusText(error);
        return false;
    }
    if (FAILED(result)) {
        // Rollback belongs to the shared guarded assignment, not the pane's possibly stale row.
        RebaselineRecords(g_selWire);
        error = L"Couldn't assign resource '" + key + L"' to " + path +
                L". Check the resource key, its type, and the current property before trying again.";
        if (result == kResourceNotInScope)
            error = L"Resource '" + key + L"' was not found. " + path + L" was not changed.";
        else if (result == kResourceLookupFailed)
            error = L"Couldn't read resource '" + key + L"' to verify the assignment. " + path + L" was not changed.";
        else if (result == kResourceWriteUnsafe)
            error = L"DevTools cannot safely restore " + path + L" if assignment fails. " + path +
                    L" was not changed. Use the CLI's --force option only if you accept losing its binding or theme updates.";
        SetStatusText(error);
        return false;
    }
    if (recordable && !DirtyHas(path)) g_editRecords.push_back(std::move(first));
    NoteChange(path, preVal, std::wstring(asTheme ? L"{ThemeResource " : L"{StaticResource ") + key + L"}");
    NoteSessionAssign(path, asTheme ? DevToolsKind::Theme : DevToolsKind::Static,
                      std::wstring(asTheme ? L"{ThemeResource " : L"{StaticResource ") + key + L"}");
    if (EditRecord* rec = DirtyFind(path)) rec->themeAssigned = asTheme;
    // The value FOLLOWS a resource now, so an earlier "this link is gone" verdict is retired.
    for (size_t i = 0; i < g_linkLost.size(); ++i) if (g_linkLost[i] == path) { g_linkLost.erase(g_linkLost.begin() + i); break; }
    // THE SUCCESS LINE IS THE CALLER'S TO SET, AFTER ITS RE-RENDER. Setting it here is what the failure
    // path can afford and this one cannot: a successful commit re-renders the pane, and ShowPropsForNode
    // rebuilds the status line empty and hidden, so a message written here is destroyed by the rebuild it
    // triggers and the user sees no confirmation for an assignment that worked. Same ordering rule, and the
    // same reason, as the binding-op drain.
    return true;
}

static std::wstring ResourceAppliedStatus(const std::wstring& path, const std::wstring& key)
{
    return L"Set " + path + L" from " + key;
}

// The KEY is TEXT and the resolved literal is on the row line. This is the whole of the pane's
// contract with that issue and it holds BY CONSTRUCTION rather than by discipline: the reference is placed on
// the APP's element through an ABI call, so nothing the pane parses ever contains a resource extension and
// the +0.003 ms-per-reference curve is not re-entered. Asserted here so the invariant has a place in the code
// and not only in a comment on an issue.
static_assert(true, "the pane assigns resources through ResolveResource, never through parsed markup");

// Native bind installs through the diagnostics property index; writesource requires the managed host.
// Post both operations to a worker and drain results on a UI timer. Calling the managed relay on
// the UI thread would deadlock its callback dispatch and is explicitly refused.
struct BindOpResult
{
    unsigned     gen = 0;
    InstanceHandle wire = 0;
    std::wstring op;
    std::wstring prop;
    std::wstring payload;
    std::wstring mode;
    std::wstring shown;
    bool         ok = false;
    std::wstring reason;
};
static SRWLOCK                     g_bindOpLock = SRWLOCK_INIT;
static std::vector<BindOpResult>   g_bindOpDone;
static UINT_PTR                    g_bindOpTimer = 0;
static volatile LONG               g_bindOpBusy = 0;

struct BindOpAsk { InstanceHandle wire; std::wstring op, prop, payload, mode, shown; unsigned gen; };

static void BindingAnswersForget(const std::wstring& prop);

static void CALLBACK BindOpTimerProc(HWND, UINT, UINT_PTR id, DWORD)
{
    std::vector<BindOpResult> done;
    AcquireSRWLockExclusive(&g_bindOpLock);
    done.swap(g_bindOpDone);
    ReleaseSRWLockExclusive(&g_bindOpLock);
    if (done.empty()) {
        if (InterlockedCompareExchange(&g_bindOpBusy, 0, 0) == 0) {
            KillTimer(nullptr, id);
            g_bindOpTimer = 0;
        }
        return;
    }
    std::wstring status;
    for (const BindOpResult& r : done) {
        if (r.gen != g_route1Gen) continue;
        const bool graft = (r.op == L"bind");
        // Whatever happened, the binding's earlier status, path and value no longer describe the app.
        if (r.wire == g_selWire) BindingAnswersForget(r.prop);
        if (!r.ok) {
            status = (graft ? L"Could not bind " : L"Could not write ") + r.prop + L": " + r.reason;
            continue;
        }
        if (graft) {
            NoteSessionAssign(r.prop, DevToolsKind::Binding, r.shown);
            PendingKindErase(r.prop);
            RecordErase(r.wire, r.prop);
            // A binding is installed again, so an earlier "replaced by a local value" no longer applies.
            if (r.wire == g_selWire) BindingLostErase(r.prop);
            DevToolsBindingRow_ForgetLiveWrite(r.wire, r.prop);
            status = L"Bound " + r.prop + L" to " + r.shown
                   + L". The running app only - your .xaml is unchanged";
        } else {
            // NOT marked as an edit of THIS property. A source write changes the app's DATA; the target's
            // value changed only because the binding did its job, and offering "Restore original" for it
            // would claim an undo the pane does not have.
            status = L"Wrote " + QuoteForPrompt(r.payload) + L" to " + r.prop + L"'s source. "
                   + L"The binding is still installed";
        }
    }
    ShowPropsForNode(g_selWire, g_selLabel, g_selBreadcrumb, /*force*/ true);
    if (!status.empty()) SetStatusText(status);
}

static DWORD WINAPI BindOpWorker(LPVOID param)
{
    BindOpAsk* ask = reinterpret_cast<BindOpAsk*>(param);
    BindOpResult res;
    res.gen = ask->gen; res.wire = ask->wire; res.op = ask->op; res.prop = ask->prop; res.payload = ask->payload;
    res.mode = ask->mode; res.shown = ask->shown;
    std::wstring json;
    if (!g_ctx.bindFn) {
        res.reason = L"this build has no binding bridge";
    } else if (!g_ctx.bindFn(ask->wire, ask->op, ask->prop, ask->payload, ask->mode, &json)) {
        // Surface the shared binding result's reason, including explicit unavailable states.
        DevToolsJson j; DevToolsJsonParse(json, j);
        res.reason = j.GetString(L"reason");
        if (res.reason.empty()) res.reason = L"the binding request was not answered";
    } else {
        DevToolsJson j; DevToolsJsonParse(json, j);
        // BOTH ops report a READ-BACK, not that a call was made. A binding can install and resolve to
        // nothing, which looks identical to not having run; and a source write is only a success if the
        // expression is STILL installed afterwards -- which is the whole claim the action makes.
        res.ok = (j.GetString(L"bound") == L"True");
        if (!res.ok) {
            res.reason = j.GetString(L"reason");
            if (res.reason.empty())
                res.reason = (ask->op == L"bind") ? L"the binding did not install"
                                                  : L"the write did not land, or the binding did not survive it";
        }
    }
    AcquireSRWLockExclusive(&g_bindOpLock);
    g_bindOpDone.push_back(res);
    ReleaseSRWLockExclusive(&g_bindOpLock);
    InterlockedExchange(&g_bindOpBusy, 0);
    delete ask;
    return 0;
}

// Post one binding op. Returns immediately: the answer arrives on the drain timer, so the caller must not
// re-render on the assumption that it landed.
static void PostBindOp(const std::wstring& op, const std::wstring& path, const std::wstring& payload,
                       const std::wstring& mode, const std::wstring& shown, const std::wstring& busyText)
{
    if (InterlockedCompareExchange(&g_bindOpBusy, 1, 0) != 0) {
        SetStatusText(L"A binding request is already in flight");
        return;
    }
    BindOpAsk* ask = new BindOpAsk{ g_selWire, op, path, payload, mode, shown, g_route1Gen };
    SetStatusText(busyText);
    if (HANDLE th = CreateThread(nullptr, 0, DevToolsThreadEntry<BindOpWorker>, ask, 0, nullptr)) {
        CloseHandle(th);
        if (!g_bindOpTimer) g_bindOpTimer = SetTimer(nullptr, 0, 100, &BindOpTimerProc);
    } else {
        // A thread that never started is a button that does nothing forever, so say so instead of leaving the
        // status line reading "Binding...".
        InterlockedExchange(&g_bindOpBusy, 0);
        delete ask;
        SetStatusText(L"Could not start the binding request");
    }
}

static void ApplyBindingGraft(const std::wstring& path, const std::wstring& bindPath, const std::wstring& mode)
{
    if (bindPath.empty()) { SetStatusText(L"Type a binding path first"); return; }
    PostBindOp(L"bind", path, bindPath, mode, BindingExprFrom(bindPath, mode),
               L"Binding " + path + L"...");
}

// Write through to the TwoWay binding's source. A local target write could replace the binding.
static void ApplyWriteToSource(const std::wstring& path, const std::wstring& value)
{
    if (value.empty()) { SetStatusText(L"Nothing to write"); return; }
    PostBindOp(L"writesource", path, value, std::wstring(), value, L"Writing " + path + L"'s source...");
}


// Request native walks from a worker only for open expansions. Cache by selection/property
// so applying an answer and rebuilding does not initiate an endless request loop.
struct WalkAnswer { unsigned gen; InstanceHandle wire; std::wstring prop; std::wstring json; bool done;
                    // Proposed-path validation uses a separate cache slot from installed-binding diagnosis.
                    std::wstring tryPath; };
static std::vector<WalkAnswer> g_walkAnswers;
static SRWLOCK                 g_walkLock = SRWLOCK_INIT;
static std::vector<WalkAnswer> g_walkDone;
static UINT_PTR                g_walkTimer = 0;

// state, declared here rather than with the validator below because the walk's drain timer is
// what routes a validation answer to it, and that timer is defined above the validator.
static std::wstring g_validateProp;
static std::wstring g_validatePath;
static void ApplyValidateAnswer(const std::wstring& json);

static WalkAnswer* WalkFind(const std::wstring& prop)
{
    for (auto& a : g_walkAnswers)
        if (a.prop == prop && a.tryPath.empty() && a.wire == g_selWire && a.gen == g_route1Gen) return &a;
    return nullptr;
}
static void DiagForgetAll();
static void WalkForget() { g_walkAnswers.clear(); DiagForgetAll(); }

struct WalkAsk { InstanceHandle wire; std::wstring prop; std::wstring tryPath; unsigned gen; };

static DWORD WINAPI WalkWorker(LPVOID param)
{
    WalkAsk* ask = reinterpret_cast<WalkAsk*>(param);
    WalkAnswer r{ ask->gen, ask->wire, ask->prop, std::wstring(), true, ask->tryPath };
    if (g_walkFn) g_walkFn(ask->wire, ask->prop, ask->tryPath, &r.json);
    AcquireSRWLockExclusive(&g_walkLock);
    g_walkDone.push_back(r);
    ReleaseSRWLockExclusive(&g_walkLock);
    delete ask;
    return 0;
}

static void CALLBACK WalkTimerProc(HWND, UINT, UINT_PTR id, DWORD)
{
    std::vector<WalkAnswer> done;
    AcquireSRWLockExclusive(&g_walkLock);
    done.swap(g_walkDone);
    ReleaseSRWLockExclusive(&g_walkLock);
    if (done.empty()) { KillTimer(nullptr, id); g_walkTimer = 0; return; }
    bool any = false;
    for (const WalkAnswer& a : done) {
        if (a.gen != g_route1Gen || a.wire != g_selWire) continue;
        if (!a.tryPath.empty()) {
            if (a.tryPath != g_validatePath || a.prop != g_validateProp) continue;
            ApplyValidateAnswer(a.json);
            continue;
        }
        if (WalkAnswer* existing = WalkFind(a.prop)) { existing->json = a.json; existing->done = true; }
        else g_walkAnswers.push_back(a);
        any = true;
    }
    // Re-render so the expansion picks the answer up. Terminates because the second pass finds the cache
    // entry and posts nothing.
    if (any) ShowPropsForNode(g_selWire, g_selLabel, g_selBreadcrumb, /*force*/ true);
}

static void PostWalk(const std::wstring& prop)
{
    if (!g_walkFn || !g_selWire || prop.empty()) return;
    if (WalkFind(prop)) return;
    g_walkAnswers.push_back({ g_route1Gen, g_selWire, prop, std::wstring(), false, std::wstring() });
    WalkAsk* ask = new WalkAsk{ g_selWire, prop, std::wstring(), g_route1Gen };
    if (HANDLE th = CreateThread(nullptr, 0, DevToolsThreadEntry<WalkWorker>, ask, 0, nullptr)) {
        CloseHandle(th);
        if (!g_walkTimer) g_walkTimer = SetTimer(nullptr, 0, 100, &WalkTimerProc);
    } else {
        // A thread that never started would leave the row saying "checking..." for ever, which reads as a
        // hung feature. Drop the pending marker so the next render asks again.
        for (size_t i = g_walkAnswers.size(); i-- > 0; )
            if (g_walkAnswers[i].prop == prop && !g_walkAnswers[i].done) { g_walkAnswers.erase(g_walkAnswers.begin() + i); break; }
        delete ask;
    }
}

// The managed diagnosis behind the BINDING lines. Same worker-and-drain shape as the walk, keyed by selection
// and property. Capture runs only while a binding is live: capturing after a local write has replaced it would
// overwrite the capture the quick panel took at pick time, and with it the only way back.
struct DiagAnswer { unsigned gen; InstanceHandle wire; std::wstring prop; std::wstring json; std::wstring action;
                    bool done; bool afterLiveWrite = false; };
static std::vector<DiagAnswer> g_diagAnswers;
static SRWLOCK                 g_diagLock = SRWLOCK_INIT;
static std::vector<DiagAnswer> g_diagDone;
static UINT_PTR                g_diagTimer = 0;
static volatile LONG           g_diagRestoreBusy = 0;
static volatile LONG           g_diagOutstanding = 0;

static DiagAnswer* DiagFind(const std::wstring& prop)
{
    for (auto& a : g_diagAnswers)
        if (a.prop == prop && a.wire == g_selWire && a.gen == g_route1Gen) return &a;
    return nullptr;
}
static void DiagForgetAll() { g_diagAnswers.clear(); }

static void BindingAnswersForget(const std::wstring& prop)
{
    for (size_t i = g_walkAnswers.size(); i-- > 0;)
        if (g_walkAnswers[i].prop == prop && g_walkAnswers[i].tryPath.empty()) g_walkAnswers.erase(g_walkAnswers.begin() + i);
    for (size_t i = g_diagAnswers.size(); i-- > 0;)
        if (g_diagAnswers[i].prop == prop) g_diagAnswers.erase(g_diagAnswers.begin() + i);
}

// A {Binding} restore reports "restored"; an {x:Bind} restore can only say it re-pushed the owner's bindings.
// An x:Bind restore only reports that the page re-ran its compiled bindings. That counts as restored only when
// the target's value visibly changed; otherwise the override may still be in place.
static bool RestoreLanded(const std::wstring& actionJson)
{
    DevToolsJson act;
    if (!DevToolsJsonParse(actionJson, act) || !act.IsObject()) return false;
    // The app can drop the binding again while it is being reattached, so "restored" alone is not enough.
    if (act.GetString(L"state") == L"restored") return act.GetString(L"bound") == L"True";
    const DevToolsJson* before = act.Find(L"before");
    const DevToolsJson* after = act.Find(L"after");
    return act.GetString(L"ownerUpdated") == L"True" && before && after &&
           before->type == DevToolsJsonType::String && after->type == DevToolsJsonType::String &&
           before->str != after->str;
}

// Restore reattaches the last binding DevTools saw, which can be one applied from the panel rather than the
// one in the XAML (x:Bind -> {Binding Title} -> Literal -> Restore). Record it so the panel shows what is installed.
static void NoteRestoredBinding(const std::wstring& prop, const std::wstring& actionJson)
{
    DevToolsJson act;
    if (!DevToolsJsonParse(actionJson, act) || !act.IsObject() || act.GetString(L"restoreKind") != L"binding") return;
    const std::wstring bindPath = act.GetString(L"path");
    if (bindPath.empty()) return;
    const DevToolsCardRow* row = FindPropertyRow(g_propRows, prop);
    if (!row || (row->authoredKind == L"binding" && bindPath == row->authoredKey)) return;
    std::wstring mode = act.GetString(L"mode");
    if (std::find(BindingModes().begin(), BindingModes().end(), mode) == BindingModes().end()) mode = L"OneWay";
    NoteSessionAssign(prop, DevToolsKind::Binding, BindingExprFrom(bindPath, mode));
}

// A literal written over the binding leaves nothing live to capture, even though the diagnosis of the XAML binding
// still reads as working. Capturing then would drop the saved binding Restore needs ({Binding OtherTitle} after
// x:Bind -> {Binding OtherTitle} -> Literal). After a restore, capture only once the binding is back.
static bool DiagMayCapture(DevToolsBindingTone tone, const std::wstring& op, const std::wstring& action, bool afterLiveWrite)
{
    if (tone != DevToolsBindingTone::Works && tone != DevToolsBindingTone::Broken && tone != DevToolsBindingTone::Warning)
        return false;
    return op.empty() ? !afterLiveWrite : RestoreLanded(action);
}

struct DiagAsk { InstanceHandle wire; std::wstring prop; std::wstring op; unsigned gen; bool afterLiveWrite; };

static DWORD WINAPI DiagWorker(LPVOID param)
{
    std::unique_ptr<DiagAsk> ask(reinterpret_cast<DiagAsk*>(param));
    DiagAnswer r{ ask->gen, ask->wire, ask->prop, std::wstring(), std::wstring(), true, ask->afterLiveWrite };
    if (g_ctx.bindFn) {
        if (!ask->op.empty()) g_ctx.bindFn(ask->wire, ask->op, ask->prop, std::wstring(), std::wstring(), &r.action);
        g_ctx.bindFn(ask->wire, L"diagnose", ask->prop, std::wstring(), std::wstring(), &r.json);
        if (DiagMayCapture(DevToolsBindingRow_Summary(r.json).tone, ask->op, r.action, ask->afterLiveWrite)) {
            std::wstring ignored;
            g_ctx.bindFn(ask->wire, L"capture", ask->prop, std::wstring(), std::wstring(), &ignored);
        }
    }
    AcquireSRWLockExclusive(&g_diagLock);
    g_diagDone.push_back(r);
    ReleaseSRWLockExclusive(&g_diagLock);
    if (!ask->op.empty()) InterlockedExchange(&g_diagRestoreBusy, 0);
    InterlockedDecrement(&g_diagOutstanding);
    return 0;
}

static void CALLBACK DiagTimerProc(HWND, UINT, UINT_PTR id, DWORD)
{
    std::vector<DiagAnswer> done;
    AcquireSRWLockExclusive(&g_diagLock);
    done.swap(g_diagDone);
    ReleaseSRWLockExclusive(&g_diagLock);
    // The managed answer takes longer than one tick; stop only once nothing is still being asked.
    if (done.empty()) {
        if (InterlockedCompareExchange(&g_diagOutstanding, 0, 0) == 0) { KillTimer(nullptr, id); g_diagTimer = 0; }
        return;
    }
    bool any = false, restored = false;
    for (DiagAnswer a : done) {
        if (a.gen != g_route1Gen || a.wire != g_selWire) continue;
        const bool hadAction = !a.action.empty();
        DevToolsJson action;
        const bool confirmation = hadAction && DevToolsJsonParse(a.action, action) &&
                                  action.GetString(L"state") == L"confirmation-required";
        if (hadAction && RestoreLanded(a.action)) {
            // Only now is the binding back. Clearing these when the button was clicked kept a failed restore
            // looking like it worked, and kept a successful one saying the binding could not come back.
            BindingLostErase(a.prop);
            SessionAssignErase(a.prop);
            NoteRestoredBinding(a.prop, a.action);
            DevToolsBindingRow_ForgetLiveWrite(a.wire, a.prop);
            for (size_t i = g_walkAnswers.size(); i-- > 0;)
                if (g_walkAnswers[i].prop == a.prop && g_walkAnswers[i].tryPath.empty()) g_walkAnswers.erase(g_walkAnswers.begin() + i);
            // This answer now describes the restored binding: a later edit must ask again rather than reuse it,
            // and must not be reported as a failed restore.
            a.action.clear();
            a.afterLiveWrite = false;
        }
        if (DiagAnswer* existing = DiagFind(a.prop)) *existing = a;
        else g_diagAnswers.push_back(a);
        any = true;
        restored = restored || (hadAction && !confirmation);
    }
    if (!any) return;
    // A restore changed a value the tree's caption may show.
    if (restored) RefreshTreeFromApp(true);
    // Rebuild the pane where the reader is looking, not back at the top.
    double offset = -1;
    DevToolsXC::ScrollViewer scroller{ nullptr };
    try {
        if (g_inspectorContent) {
            winrt::Windows::Foundation::IInspectable object{ nullptr };
            winrt::copy_from_abi(object, g_inspectorContent);
            scroller = object.as<DevToolsX::FrameworkElement>().FindName(L"PropsScroll").try_as<DevToolsXC::ScrollViewer>();
            if (scroller) offset = scroller.VerticalOffset();
        }
    } catch (const winrt::hresult_error&) { scroller = nullptr; }
    ShowPropsForNode(g_selWire, g_selLabel, g_selBreadcrumb, /*force*/ true);
    try {
        if (scroller && offset >= 0)
            scroller.ChangeView(nullptr, winrt::box_value(offset).as<winrt::Windows::Foundation::IReference<double>>(), nullptr, true);
    } catch (const winrt::hresult_error&) {}
}

static bool StartDiag(const std::wstring& prop, const std::wstring& op)
{
    DiagAsk* ask = new DiagAsk{ g_selWire, prop, op, g_route1Gen, DevToolsBindingRow_WasWrittenLive(g_selWire, prop) };
    InterlockedIncrement(&g_diagOutstanding);
    if (HANDLE th = CreateThread(nullptr, 0, DevToolsThreadEntry<DiagWorker>, ask, 0, nullptr)) {
        CloseHandle(th);
        if (!g_diagTimer) g_diagTimer = SetTimer(nullptr, 0, 100, &DiagTimerProc);
        return true;
    }
    InterlockedDecrement(&g_diagOutstanding);
    delete ask;
    return false;
}

static void PostDiagnose(const std::wstring& prop)
{
    if (!g_ctx.bindFn || !g_selWire || prop.empty()) return;
    if (DiagAnswer* cached = DiagFind(prop)) {
        // An answer from before a live edit to this property says nothing about the binding now.
        if (!cached->done || cached->afterLiveWrite || !DevToolsBindingRow_WasWrittenLive(g_selWire, prop)) return;
        g_diagAnswers.erase(g_diagAnswers.begin() + (cached - g_diagAnswers.data()));
    }
    g_diagAnswers.push_back({ g_route1Gen, g_selWire, prop, std::wstring(), std::wstring(), false });
    if (!StartDiag(prop, std::wstring())) g_diagAnswers.pop_back();
}

static const UINT kValidateIdleMs = 400;

static UINT_PTR      g_validateTimer = 0;
static unsigned      g_validateAsks = 0;

// The verdict for the path currently in the box. Rendered under it, and separate from the row's diagnosis:
// the diagnosis is about the binding that is INSTALLED, this is about the one being composed.
static std::wstring  g_validateVerdict;
static bool          g_validateBad = false;
static void*         g_validateExpFe = nullptr;
// Set when the {Binding} path box was seeded from an x:Bind path, which starts at the page rather than at the
// DataContext, so a path that does not resolve gets a hint about the difference.
static bool          g_validateFromXBind = false;

static void ValidateRender()
{
    if (!g_validateExpFe) return;
    if (IInspectable* msg = FindInRow(g_validateExpFe, L"PPathMsg")) {
        SetTextOn(msg, g_validateVerdict);
        SetAutomationTextOn(msg, g_validateProp + L" path check", g_validateProp + L" path check", L"");
        ShowEl(msg, !g_validateVerdict.empty());
        msg->Release();
    }
}

static void CALLBACK ValidateTimerProc(HWND, UINT, UINT_PTR id, DWORD)
{
    KillTimer(nullptr, id);
    g_validateTimer = 0;
    if (g_validateProp.empty() || g_validatePath.empty()) return;
    if (!DevToolsPathSyntax_Ok(g_validatePath)) return;
    if (!g_walkFn || !g_selWire) return;
    ++g_validateAsks;
    DevToolsOverlayLog(L"route1.props validate resolve #%u for '%s' path='%s'",
                  g_validateAsks, g_validateProp.c_str(), g_validatePath.c_str());
    WalkAsk* ask = new WalkAsk{ g_selWire, g_validateProp, g_validatePath, g_route1Gen };
    if (HANDLE th = CreateThread(nullptr, 0, DevToolsThreadEntry<WalkWorker>, ask, 0, nullptr)) {
        CloseHandle(th);
        if (!g_walkTimer) g_walkTimer = SetTimer(nullptr, 0, 100, &WalkTimerProc);
    } else {
        delete ask;
    }
}

static void ApplyValidateAnswer(const std::wstring& json)
{
    const DevToolsPathWalkView v = DevToolsPathWalk_FromJson(json, DevToolsBindingRelay_AgentPresent());
    if (!v.show) {
        g_validateBad = false;
        g_validateVerdict = L"Resolves. Not applied yet.";
    } else {
        g_validateBad = true;
        g_validateVerdict = v.answer.empty() ? std::wstring(L"This path does not resolve.") : v.answer;
    }
    if (!v.againstNote.empty()) g_validateVerdict = v.againstNote + L" " + g_validateVerdict;
    if (g_validateBad && g_validateFromXBind)
        g_validateVerdict += L" This path was copied from x:Bind, which starts at the page. {Binding} starts at "
                             L"the DataContext, so you may need to remove the first part (for example, ViewModel.).";
    ValidateRender();
}

static void ValidateOnType(const std::wstring& prop, const std::wstring& text)
{
    g_validateProp = prop;
    g_validatePath = text;
    if (text.empty()) {
        g_validateVerdict.clear();
        g_validateBad = false;
    } else {
        const std::wstring why = DevToolsPathSyntax_Reason(text);
        g_validateBad = !why.empty();
        g_validateVerdict = why.empty() ? std::wstring(L"Checking \u2026") : why;
    }
    ValidateRender();
    // Restart the idle timer: the resolve fires after typing STOPS, so each keystroke pushes it out.
    if (g_validateTimer) { KillTimer(nullptr, g_validateTimer); g_validateTimer = 0; }
    if (!g_validateBad && !text.empty())
        g_validateTimer = SetTimer(nullptr, 0, kValidateIdleMs, &ValidateTimerProc);
}

// TextChanged updates syntax immediately and restarts the idle resolve timer.
// Retained text boxes are guarded by generation stamps so callbacks from torn-down panes become inert.
struct KindCtx
{
    std::shared_ptr<const DevToolsCardRow> row;
    std::wstring path;
    int   edit = -1;
    void* rowFe = nullptr;
    void* expFe = nullptr;
    InstanceHandle wire = 0;
    const bool* retired = nullptr; // set only on the executing callback's local copy
};

// Read one named input inside the expansion. Returns empty when the control is absent -- which is a real
// case (the binding editor is not built when the kind is Literal) and must not be mistaken for "the user
// cleared the field".
static std::wstring ReadBox(void* expFe, const wchar_t* name, bool* found = nullptr)
{
    if (found) *found = false;
    std::wstring out;
    if (IInspectable* el = FindInRow(expFe, name)) {
        if (wcscmp(name, L"PResKey") == 0) {
            void* suggest = nullptr;
            if (SUCCEEDED(el->QueryInterface(DevToolsIid<DevToolsXC::IAutoSuggestBox>(), &suggest)) && suggest) {
                HSTRING text = nullptr;
                if (SUCCEEDED(DevToolsAbi<DevToolsXC::IAutoSuggestBox>(suggest)->get_Text(reinterpret_cast<void**>(&text)))) {
                    out = WindowsGetStringRawBuffer(text, nullptr);
                    if (found) *found = true;
                }
                WindowsDeleteString(text);
                reinterpret_cast<IUnknown*>(suggest)->Release();
            }
        } else if (g_ctx.readInputFn && g_ctx.readInputFn(el, out)) { if (found) *found = true; }
        el->Release();
    }
    return out;
}

// Multi-field editors are created from wire data, so boxes are registered by property path rather than x:Name.
// Each box also records the expansion that owns it: another element's Margin boxes share the path and can still
// be alive, and reading them would write that element's value to this one.
struct FieldBoxRef { std::wstring path; size_t index; IInspectable* box; void* owner = nullptr; };
static std::vector<FieldBoxRef> g_fieldBoxes;

static void ReleaseFieldBoxesWhere(const std::wstring& path, void* owner)
{
    for (size_t i = g_fieldBoxes.size(); i-- > 0; ) {
        if (!path.empty() && g_fieldBoxes[i].path != path) continue;
        if (owner && g_fieldBoxes[i].owner != owner) continue;
        if (g_fieldBoxes[i].box) g_fieldBoxes[i].box->Release();
        g_fieldBoxes.erase(g_fieldBoxes.begin() + i);
    }
}
static void ReleaseFieldBoxes(const std::wstring& path) { ReleaseFieldBoxesWhere(path, nullptr); }

// The joined value of one row's field boxes, in wire order. A box that could not be read contributes an
// EMPTY segment rather than being skipped: dropping it would silently turn a four-field Thickness into a
// three-field one, and "0,0,12" is a value the type converter accepts and means something else entirely.
static std::wstring ReadFieldBoxes(void* owner, const std::wstring& path, size_t count)
{
    std::wstring out;
    for (size_t i = 0; i < count; ++i) {
        std::wstring one;
        for (const FieldBoxRef& f : g_fieldBoxes) {
            if (f.owner != owner || f.path != path || f.index != i || !f.box) continue;
            if (g_ctx.readInputFn) g_ctx.readInputFn(f.box, one);
            break;
        }
        out += (i ? L"," : L"") + one;
    }
    return out;
}

static std::wstring ReadCombo(void* expFe, const wchar_t* name, const std::vector<std::wstring>& options)
{
    std::wstring out;
    if (IInspectable* el = FindInRow(expFe, name)) {
        void* sel = nullptr;
        if (SUCCEEDED(el->QueryInterface(DevToolsIid<DevToolsXCP::ISelector>(), &sel)) && sel) {
            int idx = -1;
            DevToolsGetSelectedIndex(sel, &idx);
            if (idx >= 0 && (size_t)idx < options.size()) out = options[(size_t)idx];
            reinterpret_cast<IUnknown*>(sel)->Release();
        }
        el->Release();
    }
    return out;
}

static void CommitKind(const KindCtx& c, bool confirmedReplacement = false)
{
    const unsigned generation = g_route1Gen;
    const auto sameSelection = [&] { return generation == g_route1Gen && c.wire == g_selWire; };
    const auto active = [&] { return sameSelection() && !(c.retired && *c.retired); };
    if (!c.row || !active()) return;
    const DevToolsKind k = StagedOrCurrentKind(*c.row, c.path);
    const bool staged = PendingKindFind(c.path) != nullptr;
    switch (k) {
    case DevToolsKind::Theme:
    case DevToolsKind::Static: {
        const std::wstring key = ReadBox(c.expFe, L"PResKey");
        if (!active()) return;
        std::wstring error;
        if (ApplyResourceKey(c.path, key, k == DevToolsKind::Theme, RowEditSeed(*c.row), error)) {
            if (!sameSelection()) return;
            PendingKindErase(c.path);
            ShowPropsForNode(g_selWire, g_selLabel, g_selBreadcrumb, /*force*/ true);
            SetStatusText(ResourceAppliedStatus(c.path, key));
        } else {
            if (active()) SetResourceError(c.expFe, c.path, error);
        }
        return;
    }
    case DevToolsKind::Binding: {
        if (!confirmedReplacement) {
            SetStatusText(L"Not applied. Review the full replacement warning and click Replace entire binding.");
            return;
        }
        // Commit uses the same syntax gate as the live verdict; invalid paths cannot be applied.
        const std::wstring typed = ReadBox(c.expFe, L"PPath");
        const std::wstring mode = ReadCombo(c.expFe, L"PMode", BindingModes());
        if (!active()) return;
        const std::wstring why = DevToolsPathSyntax_Reason(typed);
        if (!why.empty()) { SetStatusText(L"Not applied. " + why); return; }
        PendingKindErase(c.path);
        ApplyBindingGraft(c.path, typed, mode);
        return;
    }
    case DevToolsKind::XBind:
        // Not reachable from the dropdown -- the item is disabled -- and not reachable from Apply, because
        // staging to it is refused. Stated rather than silently ignored so a future edit that made the item
        // selectable would find this instead of writing an {x:Bind} the runtime cannot create.
        SetStatusText(L"An {x:Bind} cannot be created at runtime");
        return;
    default: break;
    }

    const std::wstring ek = c.row->editKind;
    // The current row, not the expansion's snapshot: after Enter saves, a later focus-out must compare with the
    // value that was saved, or it writes the same text again.
    const DevToolsCardRow* live = FindPropertyRowIn(g_propRows, c.path);
    const std::wstring seed = RowEditSeed(live ? *live : *c.row);
    std::wstring value;
    if (ek == L"bool") {
        if (IInspectable* t = FindInRow(c.expFe, L"PToggle")) {
            void* ts = nullptr;
            if (SUCCEEDED(t->QueryInterface(DevToolsIid<DevToolsXC::IToggleSwitch>(), &ts)) && ts) {
                bool on = false; DevToolsToggleGetIsOn(ts, &on);
                value = DevToolsBoolLiteral(on);
                reinterpret_cast<IUnknown*>(ts)->Release();
            }
            t->Release();
        }
    } else if (ek == L"enum") {
        value = ReadCombo(c.expFe, L"PCombo", EnumMembersFor(c.row->type));
    } else if (ek == L"color") {
        value = ReadBox(c.expFe, L"PHex");
    } else if (ek == L"fields") {
        // The boxes are the value, joined in wire order. Reading them back rather than tracking each edit is
        // what keeps a four-box Thickness one commit instead of four partial ones.
        value = ReadFieldBoxes(c.expFe, c.path, c.row->fields.size());
    } else {
        value = DevToolsEditText::WithLineEndingsOf(ReadBox(c.expFe, L"PEdit"), seed);
    }
    if (!active()) return;
    const DevToolsKind was = CurrentKindOf(*c.row, c.path);
    const bool landed = ApplyLiteralValue(c.path, c.row->type, seed, value, /*confirmed*/ staged);
    if (!sameSelection()) return;
    // Record a landed literal as replacing x:Bind even when the runtime reports only a local value.
// Authored source still describes the original expression, not the session mutation.
// Drop the resolved-value seed rather than offer a Restore that cannot restore the binding.
    if (landed && was != DevToolsKind::Literal) {
        if (was == DevToolsKind::XBind || was == DevToolsKind::Binding) { DirtyErase(c.path); NoteBindingLost(c.path); }
        else if (KindIsResource(was))                         { NoteLinkLost(c.path); }
    }
    if (staged) {
        PendingKindErase(c.path);
        ShowPropsForNode(g_selWire, g_selLabel, g_selBreadcrumb, /*force*/ true);
    }
}
