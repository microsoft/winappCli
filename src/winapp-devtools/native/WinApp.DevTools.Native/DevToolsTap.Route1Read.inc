// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
// Part of DevToolsTap.cpp; included into that translation unit, not compiled on its own.

// Same root-detection + DFS + orphan-sweep as CmdEnumerate, but emits plain {handle,name,type,depth} structs. handle
// carries the OPAQUE generation-stamped WIRE handle (NOT a raw InstanceHandle): the app tree churns while the window
// stays open, so the click handler must re-resolve the wire to a live raw handle under the census lock right before
// reading props (dereferencing a stale raw handle in GetPropertyValuesChain is a use-after-free -- the same reason
// property.get is wire-based; see Route1ReadProps / CmdElementProps).

// Selection is breadth-first (see SelectBoundedBreadthFirst); EMISSION stays depth-first so the flat list still reads
// top-down as a tree. Those are deliberately different orders: the first decides what survives the cap, the second
// decides how it is displayed.
static void FlattenCensusNode(const CensusSnapshot& cs, InstanceHandle h, int depth,
                              const std::set<InstanceHandle>& included,
                              std::set<InstanceHandle>& emitted, std::vector<DevToolsWindowNode>& out)
{
    if (depth > kMaxEnumDepth) return;
    DevToolsWindowNode n;
    auto wi = cs.wire.find(h); n.handle = (wi != cs.wire.end()) ? (InstanceHandle)wi->second : 0;
    auto nm = cs.name.find(h); if (nm != cs.name.end()) n.name = nm->second;
    auto ty = cs.type.find(h); n.type = (ty != cs.type.end()) ? ty->second : std::wstring(L"?");
    auto su = cs.sourceUri.find(h); if (su != cs.sourceUri.end()) n.sourceUri = su->second;
    n.depth = depth;
    out.push_back(std::move(n));
    auto ch = cs.children.find(h);
    if (ch == cs.children.end()) return;
    for (InstanceHandle child : ch->second) {
        if (cs.type.find(child) == cs.type.end()) continue;
        if (included.find(child) == included.end()) continue;
        if (!emitted.insert(child).second) continue;
        FlattenCensusNode(cs, child, depth + 1, included, emitted, out);
    }
}

// What must not happen is SILENT truncation: a header printing the truncated `nodes.size()` as "VISUAL TREE · N
// NODES" states a partial count as if it were the whole tree.
static std::vector<DevToolsWindowNode> SnapshotFlatCensus(size_t* outTotal, CensusSnapshot* outSnapshot = nullptr)
{
    CensusSnapshot cs;
    {
        CensusSharedLock lock;
        cs.type = g_type; cs.children = { g_children.begin(), g_children.end() }; cs.parent = { g_parent.begin(), g_parent.end() };
        cs.name = g_nameOf;
        for (auto& kv : g_type) cs.wire[kv.first] = PackWire_nolock(kv.first);
        SourceInfo_Snapshot(cs.sourceUri);
    }
    if (outSnapshot) ComputeSelectorFacts(cs);
    if (outSnapshot) *outSnapshot = cs;
    if (!FilterWindowCensus(cs)) {
        if (outTotal) *outTotal = g_windowScope->members.size();
        return {};
    }
    if (outTotal) *outTotal = cs.type.size();

    int budget = kMaxTreeWalk;
    std::set<InstanceHandle> included;
    SelectBoundedBreadthFirst(cs, CollectRoots(cs), -1, budget, included);
    if (budget > 0) {
        std::vector<InstanceHandle> unreached;
        for (auto& kv : cs.type) {
            if (included.find(kv.first) == included.end()) unreached.push_back(kv.first);
        }
        if (!unreached.empty()) SelectBoundedBreadthFirst(cs, unreached, -1, budget, included);
    }

    std::vector<DevToolsWindowNode> out;
    std::set<InstanceHandle> emitted;
    for (auto& kv : cs.type) {
        InstanceHandle h = kv.first;
        if (included.find(h) == included.end()) continue;
        auto pit = cs.parent.find(h);
        if (pit != cs.parent.end() && included.find(pit->second) != included.end()) continue;
        if (!emitted.insert(h).second) continue;
        FlattenCensusNode(cs, h, 0, included, emitted, out);
    }
    return out;
}

static void Route1ReadPreview(InstanceHandle wire, std::wstring& out, std::wstring* searchText = nullptr,
                             std::vector<DevToolsBatch::PreviewValue>* values = nullptr);
static void ReadPreviewFacts(InstanceHandle wire, DevToolsBatch::PreviewFacts& out);

static std::wstring CmdFind(const std::wstring& query, bool appAuthoredOnly)
{
    if (g_adviseFailed.load()) return L"ERR no-tree";
    // Reactor elements are matched by component, element kind, key, C# name and call site too.
    bool missedRoot = false;
    if (!TapReactorRefreshNames(&missedRoot)) return L"ERR names-not-current";
    const std::map<unsigned long long, ReactorAnnotation> reactor = TapReactorSnapshotByWire();

    size_t censusTotal = 0;
    CensusSnapshot cs;
    const std::vector<DevToolsWindowNode> nodes = SnapshotFlatCensus(&censusTotal, &cs);
    if (!FilterWindowCensus(cs) || !WindowScopeCurrent()) return L"ERR window-scope-changed";
    if (nodes.empty()) return L"ERR not-ready";

    // A match must carry the SAME stable identity enumerate emits, so a selector copied out of a search
    // result addresses the same element as one copied out of a tree listing.
    std::map<unsigned long long, std::wstring> idByWire;
    std::set<unsigned long long> uniqueNameWires;
    for (const auto& kv : cs.wire) {
        if (!kv.second) continue;
        auto idv = cs.id.find(kv.first);
        if (idv != cs.id.end()) idByWire[kv.second] = idv->second;
        if (cs.uniqueName.find(kv.first) != cs.uniqueName.end()) uniqueNameWires.insert(kv.second);
    }

    const std::wstring normalized = DevToolsTreeLayout::NormalizeTreeFilterQuery(query);
    std::set<std::wstring> appAuthored;
    bool classificationTruncated = false;
    bool sourceInstrumented = false;
    if (appAuthoredOnly) {
        const AuthoredVerdicts verdicts = ClassifyAuthored(cs);
        if (verdicts.err) return std::wstring(L"ERR ") + verdicts.err;
        // No refusal for "nothing classified": this result already has an envelope, so the state travels
        // with the (possibly empty) match list. While the classifier is still backfilling, an empty authored
        // set means "not finished", not "this app authored nothing", and the two must not read the same.
        classificationTruncated = verdicts.truncated;
        sourceInstrumented = verdicts.sourceInstrumented;
        for (InstanceHandle h : verdicts.authored) {
            auto wi = cs.wire.find(h);
            if (wi != cs.wire.end() && wi->second) appAuthored.insert(std::to_wstring(wi->second));
        }
    }

    std::vector<bool> matched(nodes.size(), false);
    std::vector<size_t> needsText;
    for (size_t i = 0; i < nodes.size(); ++i) {
        const auto& node = nodes[i];
        if (appAuthoredOnly && appAuthored.find(std::to_wstring(node.handle)) == appAuthored.end()) continue;
        matched[i] = DevToolsTreeLayout::TreeFilterMatches(node.type, node.name, node.sourceUri, normalized);
        if (!matched[i]) {
            const auto annotation = reactor.find((unsigned long long)node.handle);
            matched[i] = annotation != reactor.end() &&
                DevToolsTreeLayout::TreeFilterMatches(L"", L"", TapReactorSearchText(annotation->second), normalized);
        }
        if (!matched[i]) needsText.push_back(i);
    }
    // Reuse the bounded caption read and lifetime checks, without truncating searchable text to the row caption.
    for (size_t begin = 0; begin < needsText.size(); begin += kMaxPreviewBatch) {
        const size_t end = (std::min)(begin + kMaxPreviewBatch, needsText.size());
        std::vector<InstanceHandle> wires;
        for (size_t j = begin; j < end; ++j) wires.push_back(nodes[needsText[j]].handle);
        auto hits = std::make_shared<std::vector<bool>>(wires.size(), false);
        const HRESULT hr = RunOnUiThread([wires, hits, normalized]() {
            for (size_t j = 0; j < wires.size(); ++j) {
                std::wstring caption, text;
                Route1ReadPreview(wires[j], caption, &text);
                (*hits)[j] = !text.empty() && DevToolsTreeLayout::TreeFilterMatches(L"", L"", text, normalized);
                if (!(*hits)[j]) {
                    // The AutomationId is what `winapp ui` selects by, so a search for one finds the element here too.
                    DevToolsBatch::PreviewFacts facts;
                    ReadPreviewFacts(wires[j], facts);
                    (*hits)[j] = !facts.automationId.empty() &&
                        DevToolsTreeLayout::TreeFilterMatches(L"", L"", facts.automationId, normalized);
                }
            }
            return S_OK;
        });
        if (FAILED(hr)) return L"ERR ui-thread";
        for (size_t j = begin; j < end; ++j) matched[needsText[j]] = (*hits)[j - begin];
    }

    std::wstring out = L"{\"matches\":[";
    size_t matches = 0;
    size_t searchedNodes = 0;
    for (size_t i = 0; i < nodes.size(); ++i) {
        const std::wstring wire = std::to_wstring((unsigned long long)nodes[i].handle);
        if (appAuthoredOnly && appAuthored.find(wire) == appAuthored.end()) continue;
        ++searchedNodes;
        const auto& node = nodes[i];
        if (!matched[i]) continue;
        if (matches++) out += L',';
        out += L"{\"handle\":\"" + wire;
        out += L"\",\"name\":\"" + DevToolsJsonEscape(node.name);
        out += L"\",\"type\":\"" + DevToolsJsonEscape(node.type);
        out += L"\",\"depth\":" + std::to_wstring(node.depth);
        // Same rule as enumerate: omitted when the runtime never attributed the element to a XAML file.
        if (!node.sourceUri.empty()) out += L",\"file\":\"" + DevToolsJsonEscape(node.sourceUri) + L"\"";
        auto idv = idByWire.find((unsigned long long)nodes[i].handle);
        if (idv != idByWire.end()) out += L",\"id\":\"" + idv->second + L"\"";
        if (uniqueNameWires.find((unsigned long long)nodes[i].handle) != uniqueNameWires.end())
            out += L",\"uniqueName\":true";
        const auto annotation = reactor.find((unsigned long long)nodes[i].handle);
        if (annotation != reactor.end()) out += L",\"reactor\":" + TapReactorMatchJson(annotation->second);
        out += L"}";
    }
    out += L"],\"query\":\"" + DevToolsJsonEscape(normalized);
    out += L"\",\"appAuthoredOnly\":";
    out += appAuthoredOnly ? L"true" : L"false";
    out += L",\"searchedNodes\":" + std::to_wstring(searchedNodes);
    out += L",\"censusNodes\":" + std::to_wstring(censusTotal);
    out += L",\"truncated\":";
    out += nodes.size() < censusTotal || missedRoot ? L"true" : L"false";
    if (appAuthoredOnly) {
        out += L",\"sourceInstrumented\":";
        out += sourceInstrumented ? L"true" : L"false";
        out += L",\"classificationTruncated\":";
        out += classificationTruncated ? L"true" : L"false";
    }
    out += L"}";
    return out;
}

// Each takes the node's opaque generation-stamped WIRE handle and MUST re-resolve it to a live raw handle under the
// census lock right before use -- dereferencing a stale RAW handle inside the diagnostics chain is a use-after-free
// (the exact discipline property.get / SetLiteral already follow).
static void Route1ReadRows(InstanceHandle wire, std::wstring& outType, std::wstring& outName,
                           std::vector<DevToolsCardRow>& outRows, std::wstring& outAuthoredState,
                           std::wstring& outAuthoredXaml);
static DevToolsWriteOutcome Route1Write(InstanceHandle wire, const std::wstring& prop, const std::wstring& type,
                                   const std::wstring& value, bool confirmBindingReplace, std::wstring* reason);
static bool Route1Clear(InstanceHandle wire, const std::wstring& prop);
static HRESULT Route1Resolve(InstanceHandle wire, const std::wstring& prop, const std::wstring& resourceName, bool asTheme);
static bool Route1Bind(InstanceHandle wire, const std::wstring& op, const std::wstring& prop,
                       const std::wstring& payload, const std::wstring& mode, std::wstring* outJson);
static bool Route1Source(InstanceHandle wire, std::wstring& outFile, unsigned int& outLine, unsigned int& outCol);
static bool Route1Layout(InstanceHandle wire, DevToolsWindowLayout& out);
static bool Route1WireLive(InstanceHandle wire);
static size_t Route1CensusCount();
static bool CardReadInputBridge(IInspectable* input, std::wstring* outText);

// Highlight bridge the Route-1 window calls (on the UI thread) when a node is selected/hovered.
static InstanceHandle RootVisual();
// (A4): both defined later in this TU, alongside the census helpers they read. Declared here because the
// surface-switch verb (Surface.setActive) has to re-anchor the overlay onto a Panel of the TARGET surface,
// and the default argument lives on the definition.
static InstanceHandle CensusRootOf_nolock(InstanceHandle h);
static void TapSurfaceCheck_ui(bool seed = false);
static HRESULT EnsureSelectionHost(InstanceHandle anchor, bool selection = true)
{
    if (!g_diag || !anchor || !WindowElementCurrent_ui(anchor)) return E_INVALIDARG;
    DevToolsSurface surface;
    if (!DevToolsSurface_Resolve(g_diag, anchor, &surface)) return E_PENDING;
    const InstanceHandle panel = FindOutermostPanel(0, surface.xamlRootKey);
    if (!panel) return E_PENDING;
    HRESULT hr;
    {
        OverlayBuildScope scope;
        hr = selection ? DevToolsOverlay_MoveSelectionToPanel(g_diag, panel) :
            DevToolsOverlay_MoveHighlightToPanel(g_diag, panel);
    }
    TapSurfaceCheck_ui();
    return hr;
}
// Make another window the inspected surface: picks, hover and the selection then happen there. RootVisual() reads the
// active surface, so every hit-test follows.
static HRESULT SwitchActiveSurface_ui(unsigned long long xamlRootKey)
{
    if (!g_diag) return E_INVALIDARG;
    const InstanceHandle panel = FindOutermostPanel(0, xamlRootKey);
    if (!panel) return E_FAIL;
    HRESULT hr;
    {
        OverlayBuildScope scope;
        hr = DevToolsOverlay_MoveSelectionToPanel(g_diag, panel);
    }
    TapSurfaceCheck_ui();
    return hr;
}
static void Route1Highlight(InstanceHandle wire, bool select)
{
    InstanceHandle ih = 0;
    if (wire != 0) {
        const wchar_t* e = nullptr;
        AcquireSRWLockShared(&g_censusLock);
        if (!ResolveWire_nolock((unsigned long long)wire, &ih, &e)) ih = 0; // stale -> clear
        ReleaseSRWLockShared(&g_censusLock);
    }
    if (select) DevToolsOverlay_SelectHandle(g_diag, RootVisual(), ih, OverlaySeed, OverlayContains);
    else        DevToolsOverlay_HighlightHandle(g_diag, RootVisual(), ih, OverlaySeed, OverlayContains, /*preview*/ true);
}

// Written on the UI thread (PublishOverlayPick); plain atomics suffice (no cross-field invariant). Declared here so
// InprocInspect below can read it; PublishOverlayPick (which writes it) lives further down.
static std::atomic<unsigned long long> g_lastPickHandle{0};
static std::atomic<unsigned long>      g_lastPickGen{0};

// What the CLI last pushed with Internal.setComments. Two readers with different needs: the overlay wants
// id/text/anchor to draw a marker, the DevTools window wants the whole record to list. The tap holds it once so
// the two surfaces cannot show different sets. Written on the pipe thread, read on the UI thread -> mutex.
static std::mutex                    g_commentsMutex;
static long long                     g_commentsGeneration = -1; // UI thread only
static std::vector<DevToolsWindowComment> g_comments;
static std::wstring                  g_cliExe;

static long long                     g_commentsResolved = 0; // UI thread only
static std::wstring                  g_commentsStore, g_commentsStoreError; // under g_commentsMutex
static unsigned long long            g_commentsStoreErrorStamp = 0;          // under g_commentsMutex
static bool                          g_commentsStoreSeenBroken = false;      // under g_commentsMutex

// The store file's last write time, or 0 when it is missing.
static unsigned long long TapCommentStoreStamp(const std::wstring& path)
{
    WIN32_FILE_ATTRIBUTE_DATA data{};
    if (path.empty() || !GetFileAttributesExW(path.c_str(), GetFileExInfoStandard, &data)) return 0;
    return (static_cast<unsigned long long>(data.ftLastWriteTime.dwHighDateTime) << 32) | data.ftLastWriteTime.dwLowDateTime;
}

// The CLI's error text when the store file the comments came from no longer parses as JSON. The app only checks
// that it parses: a hand edit that breaks it shows in Comment.list, as `winapp devtools comments list` reports it.
static std::wstring TapCommentStoreError(const std::wstring& path)
{
    HANDLE file = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                              nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file == INVALID_HANDLE_VALUE) return {};
    LARGE_INTEGER size{};
    std::string bytes;
    if (GetFileSizeEx(file, &size) && size.QuadPart > 0 && size.QuadPart <= 64ll * 1024 * 1024) {
        bytes.resize(static_cast<size_t>(size.QuadPart));
        DWORD read = 0;
        if (!ReadFile(file, bytes.data(), static_cast<DWORD>(bytes.size()), &read, nullptr)) bytes.clear();
        bytes.resize(read);
    }
    CloseHandle(file);
    if (bytes.size() >= 3 && bytes.compare(0, 3, "\xEF\xBB\xBF") == 0) bytes.erase(0, 3);
    if (bytes.find_first_not_of(" \t\r\n") == std::string::npos) return {};
    std::wstring text(MultiByteToWideChar(CP_UTF8, 0, bytes.data(), static_cast<int>(bytes.size()), nullptr, 0), L'\0');
    MultiByteToWideChar(CP_UTF8, 0, bytes.data(), static_cast<int>(bytes.size()), text.data(), static_cast<int>(text.size()));
    DevToolsJson root;
    if (!text.empty() && DevToolsJsonParse(text, root) && root.IsObject()) return {};
    return L"UI comments store is corrupt (invalid JSON): " + path + L". It was left unchanged. Fix or delete the file to continue.";
}

static bool TapComments(std::vector<DevToolsWindowComment>* out)
{
    if (!out) return false;
    std::lock_guard<std::mutex> lock(g_commentsMutex);
    *out = g_comments;
    return true;
}

// Comment.changed params for one applied push, or empty when nothing changed. The reason and id are
// named only when exactly one comment changed; a resolved comment leaves the open set and raises `resolved`.
static std::wstring TapCommentChange(const std::vector<DevToolsWindowComment>& before, long long resolvedBefore,
                                     const std::vector<DevToolsWindowComment>& after, long long resolvedAfter)
{
    auto same = [](const DevToolsWindowComment& a, const DevToolsWindowComment& b) {
        return a.text == b.text && a.anchor == b.anchor && a.status == b.status && a.element == b.element &&
               a.file == b.file && a.uri == b.uri && a.line == b.line && a.revision == b.revision;
    };
    std::vector<std::wstring> added, removed, updated;
    for (const auto& c : after) {
        auto it = std::find_if(before.begin(), before.end(), [&](const auto& b) { return b.id == c.id; });
        if (it == before.end()) added.push_back(c.id);
        else if (!same(*it, c)) updated.push_back(c.id);
    }
    for (const auto& b : before)
        if (std::none_of(after.begin(), after.end(), [&](const auto& c) { return c.id == b.id; })) removed.push_back(b.id);
    const long long resolvedDelta = resolvedAfter - resolvedBefore;
    if (added.empty() && removed.empty() && updated.empty() && resolvedDelta == 0) return {};
    const wchar_t* reason = nullptr;
    std::wstring id;
    if (added.size() == 1 && removed.empty() && updated.empty() && (resolvedDelta == 0 || resolvedDelta == -1)) {
        reason = resolvedDelta == 0 ? L"added" : L"updated";
        id = added[0];
    } else if (removed.size() == 1 && added.empty() && updated.empty() && (resolvedDelta == 0 || resolvedDelta == 1)) {
        reason = resolvedDelta == 0 ? L"deleted" : L"resolved";
        id = removed[0];
    } else if (updated.size() == 1 && added.empty() && removed.empty() && resolvedDelta == 0) {
        reason = L"updated";
        id = updated[0];
    }
    std::wstring params = L"{";
    if (reason) params += L"\"reason\":\"" + std::wstring(reason) + L"\",\"id\":\"" + DevToolsJsonEscape(id) + L"\",";
    return params + L"\"total\":" + std::to_wstring(after.size()) + L"}";
}

// What Surface.changed last announced; a check broadcasts only when the surfaces or the active one differ.
struct TapSurfaceSeen {
    bool valid = false;
    std::vector<InstanceHandle> roots;
    unsigned long long overlayActive = 0;
    std::vector<unsigned long long> keys;
    unsigned long long active = 0;
};
static TapSurfaceSeen g_surfaceSeen; // UI thread only

// Surface.changed params when `keys` (sorted) or `active` differ from `seen`, else empty. Updates `seen`.
static std::wstring TapSurfaceChange(TapSurfaceSeen& seen, const std::vector<unsigned long long>& keys,
                                     unsigned long long active, const std::wstring& activeName)
{
    if (seen.valid && keys == seen.keys && active == seen.active) return {};
    bool grew = false, shrank = false;
    for (auto k : keys) if (!std::binary_search(seen.keys.begin(), seen.keys.end(), k)) grew = true;
    for (auto k : seen.keys) if (!std::binary_search(keys.begin(), keys.end(), k)) shrank = true;
    seen.valid = true;
    seen.keys = keys;
    seen.active = active;
    std::wstring params = L"{";
    if (grew != shrank) params += grew ? L"\"reason\":\"added\"," : L"\"reason\":\"removed\",";
    else if (!grew) params += L"\"reason\":\"active\",";
    return params + L"\"surfaceCount\":" + std::to_wstring(keys.size()) +
           L",\"activeSurface\":\"" + DevToolsJsonEscape(activeName) + L"\"}";
}

// The queue key is unique to this event, so a queued Surface.changed never replaces another domain's event.
static void TapBroadcastSurfaceChanged(const std::wstring& params)
{
    DevToolsEvents_Broadcast(DevToolsDomain_Surface, DevToolsRpcEvent(L"Surface.changed", params, L"null"),
                             DevToolsCoalesce_KeepNewest, L"Surface.changed");
}

// Reads the app's surfaces without touching overlay state and announces a change to Surface subscribers.
// `seed` records the current state silently, so a new subscriber hears only later changes.
static void TapSurfaceCheck_ui(bool seed)
{
    if (!g_diag || (!seed && !DevToolsEvents_AnySubscribed(DevToolsDomain_Surface))) return;
    std::vector<InstanceHandle> roots = TapCensusRoots();
    std::sort(roots.begin(), roots.end());
    const DevToolsSurface& overlayActive = DevToolsOverlay_ActiveSurface();
    if (!seed && g_surfaceSeen.valid && roots == g_surfaceSeen.roots &&
        overlayActive.xamlRootKey == g_surfaceSeen.overlayActive) return;
    g_surfaceSeen.roots = roots;
    g_surfaceSeen.overlayActive = overlayActive.xamlRootKey;
    std::vector<unsigned long long> keys;
    unsigned long long active = 0;
    std::wstring activeName;
    for (const auto& s : DevToolsSurface_ResolveAll(g_diag, roots)) {
        keys.push_back(s.xamlRootKey);
        if (s.xamlRootKey == overlayActive.xamlRootKey) { active = s.xamlRootKey; activeName = s.displayName; }
    }
    std::sort(keys.begin(), keys.end());
    keys.erase(std::unique(keys.begin(), keys.end()), keys.end());
    if (seed) g_surfaceSeen.valid = false;
    const std::wstring params = TapSurfaceChange(g_surfaceSeen, keys, active, activeName);
    if (!seed && !params.empty()) TapBroadcastSurfaceChanged(params);
}
static void OnSurfaceTreeChanged() { TapSurfaceCheck_ui(); }

// A comment's live anchor -> a WIRE handle the window can select, or 0 when its element isn't realized right
// now. Same resolver the marker re-anchoring uses, so "the window says it's here" and "there's a marker on it"
// can never disagree.
static InstanceHandle TapCommentAnchorWire(const wchar_t* anchor)
{
    InstanceHandle ih = TapResolveAnchor(anchor);
    if (!ih) return 0;
    CensusSharedLock lock;
    return (InstanceHandle)PackWire_nolock(ih);
}

static std::wstring TapQuoteArg(const std::wstring& in)
{
    return DevToolsCommentText::QuoteArgument(in);
}

// That is the ONLY form the DevTools window may use: it calls on the app UI thread, and blocking there for a CLI
// process would freeze the app being inspected. A protocol verb runs on its own per-connection pipe thread, so it
// waits and reports what the child actually did: "CreateProcess succeeded" is not evidence the comment was written.
static int TapRunCli(const std::wstring& args, DWORD waitMs, const std::wstring& revision = L"")
{
    if (!DevToolsTrust_MutationEnabled()) return -4;
    std::wstring exe;
    {
        std::lock_guard<std::mutex> lock(g_commentsMutex);
        exe = g_cliExe;
    }
    if (exe.empty()) return -1;

    std::wstring cmd = TapQuoteArg(exe) + L" " + args;
    if (DevToolsOverlay_GuestCommentsJson() != L"null") {
        if (waitMs == 0) return -5; // Guest UI writes must use the asynchronous acknowledged owner.
        GUID operation{};
        wchar_t value[40]{};
        if (FAILED(CoCreateGuid(&operation)) || !StringFromGUID2(operation, value, _countof(value))) return -2;
        std::wstring key;
        for (const auto c : std::wstring(value)) if (c != L'{' && c != L'}' && c != L'-') key += c;
        cmd += L" --guest-comments " + TapQuoteArg(DevToolsOverlay_GuestCommentToken(key, revision)) + L" --json";
    }
    wchar_t rootBuf[1024]{};
    DWORD n = GetEnvironmentVariableW(L"WINAPP_DEVTOOLS_SOURCE_ROOT", rootBuf, (DWORD)_countof(rootBuf));
    if (n > 0 && n < _countof(rootBuf)) cmd += L" --source-root " + TapQuoteArg(std::wstring(rootBuf, n));

    std::vector<wchar_t> mutableCmd(cmd.begin(), cmd.end());
    mutableCmd.push_back(L'\0');
    STARTUPINFOW si{}; si.cb = sizeof(si);
    PROCESS_INFORMATION pi{};
    if (!CreateProcessW(exe.c_str(), mutableCmd.data(), nullptr, nullptr, FALSE,
                        CREATE_NO_WINDOW | DETACHED_PROCESS, nullptr, nullptr, &si, &pi)) {
        Log(L"comments.cli CreateProcess failed gle=%lu", GetLastError());
        return -2;
    }
    CloseHandle(pi.hThread);
    if (waitMs == 0) { CloseHandle(pi.hProcess); return 0; }

    int result = -3;
    if (WaitForSingleObject(pi.hProcess, waitMs) == WAIT_OBJECT_0) {
        DWORD code = 0;
        result = GetExitCodeProcess(pi.hProcess, &code) ? (int)code : -3;
    }
    CloseHandle(pi.hProcess);
    Log(L"comments.cli exit=%d for `%s`", result, args.c_str());
    return result;
}

// True when the CLI has told us where winapp.exe is (verb `devtools.cli|`). Without it the store has no
// reachable writer, which a mutating verb must say rather than fail obscurely inside CreateProcess.
static bool CliExeRegistered()
{
    std::lock_guard<std::mutex> lock(g_commentsMutex);
    return !g_cliExe.empty();
}

static std::wstring TapMintCommentId()
{
    GUID g{};
    if (FAILED(CoCreateGuid(&g))) {
        // Not a security token, just an id. A clock+counter fallback keeps this from ever returning "cmt_".
        static std::atomic<unsigned long long> s_seq{0};
        wchar_t buf[32]{};
        swprintf_s(buf, L"cmt_%08llx%04llx", (unsigned long long)GetTickCount64() & 0xFFFFFFFFull,
                   (unsigned long long)(++s_seq) & 0xFFFFull);
        return buf;
    }
    wchar_t buf[32]{};
    swprintf_s(buf, L"cmt_%08lx%04hx", g.Data1, g.Data2);
    return buf;
}

static bool TapResolveComment(const wchar_t* id, std::function<void(int)> completed)
{
    if (!id || !*id) return false;
    if (DevToolsOverlay_GuestCommentsJson() != L"null") {
        std::vector<DevToolsWindowComment> items;
        TapComments(&items);
        for (const auto& item : items) if (item.id == id)
            return DevToolsOverlay_ResolveComment(item.id, item.revision, std::move(completed));
        return false;
    }
    return DevToolsOverlay_ResolveComment(id, L"", std::move(completed));
}

static void Route1SnapshotTree(std::vector<DevToolsWindowNode>& outNodes, size_t& outCensusTotal)
{
    outCensusTotal = 0;
    WINAPP_DEVTOOLS_PERF(DevToolsPerfSite::WinSnapshot);
    outNodes = SnapshotFlatCensus(&outCensusTotal);
    TapReactorLabelNodes(outNodes);
}

// Called from RebuildTreeRows -- the one place that knows which nodes become rows -- with the render selection, so a
// caption is read exactly when a row will display it and never for a snapshot that gets discarded.
static void Route1FillPreviews(std::vector<DevToolsWindowNode>& nodes, const std::vector<size_t>& indices)
{
    WINAPP_DEVTOOLS_PERF(DevToolsPerfSite::WinPreview);
    size_t read = 0, got = 0;
    for (size_t i : indices) {
        if (i >= nodes.size() || nodes[i].previewRead) continue;
        nodes[i].previewRead = true;
        ++read;
        if (!nodes[i].handle) continue;
        Route1ReadPreview(nodes[i].handle, nodes[i].preview, &nodes[i].searchText);
        if (!nodes[i].preview.empty()) ++got;
    }
    Log(L"route1.preview captured %zu/%zu node previews (%zu rows requested)", got, read, indices.size());
}

// Read from pipe threads (state replies, disconnect) and written from the UI thread, so unlike the overlay state
// tracker further down it carries its own lock -- see DevToolsOwnedState.h.
static DevToolsOwnedState g_ownedState;

// Use CmdBindingWalk for both an installed path and a nonempty proposed tryPath.
// Call from a worker: the shared native walk marshals to the app UI thread itself.
static bool WindowPathWalkBridge(InstanceHandle wire, const std::wstring& prop, const std::wstring& tryPath,
                                 std::wstring* out)
{
    if (!out || !wire || prop.empty()) return false;
    std::wstring reply = CmdBindingWalk((unsigned long long)wire, prop, tryPath);
    // An `ERR <token>` is a handle that no longer resolves. Answer NOTHING rather than a walk-shaped object:
    // an empty walk under a real question reads as "the path is fine", which is the one thing it must not say.
    if (reply.rfind(L"ERR ", 0) == 0) return false;
    *out = reply;
    return true;
}

static DevToolsCardRow ToCardRow(const DevToolsReadProp& p);

// Tells every client which control is selected now.
static void BroadcastSelection(unsigned long long wire, const std::wstring& origin)
{
    const unsigned long long gen = g_lastPickGen.fetch_add(1, std::memory_order_release) + 1;
    const std::wstring params = L"{\"generation\":" + std::to_wstring(gen) +
                                L",\"handle\":\"" + std::to_wstring(wire) + L"\"}";
    DevToolsEvents_Broadcast(DevToolsDomain_Selection, DevToolsRpcEvent(L"Selection.picked", params, origin),
                        DevToolsCoalesce_KeepNewest, L"picked");
}

// Called on the app UI thread by OnInspectClick, so it snapshots the census and builds the window synchronously (no
// RunOnUiThread hop). Returns true on success so OnInspectClick can fall back to the external host on failure.
static HRESULT OpenInprocWindow(std::wstring* errorMessage = nullptr)
{
    if (!g_diag) { Log(L"route1.inproc no g_diag"); return E_FAIL; }
    std::vector<DevToolsWindowNode> nodes;
    size_t censusTotal = 0;
    // An open window keeps its rows, and labeling a snapshot it does not show would mark them current.
    if (!DevToolsWindow_IsOpen()) Route1SnapshotTree(nodes, censusTotal);
    OverlayBuildScope scope;
    DevToolsWindow_SetCommentBridge(
        &TapComments,
        &TapCommentAnchorWire,
        DevToolsTrust_MutationEnabled() ? &TapResolveComment : nullptr);
    // the window asks for its OWN binding walk, natively. Registered before the open for the
    // same reason the comment bridge is -- the first expansion the user opens must be able to ask.
    DevToolsWindow_SetPathWalk(&WindowPathWalkBridge);
    // "Just my code": Reactor call sites count as authored. The set is described off the UI thread and the
    // window is reclassified when it changes.
    DevToolsWindow_SetCodeAuthored(&TapReactorAuthoredWire, &TapReactorRefreshInspectorAsync, &TapReactorDescribedSinceNow);
    // The last pick names the same element, so reopening the window or picking its old control still works.
    DevToolsWindow_SetSelectionMoved([](InstanceHandle from, InstanceHandle to) {
        unsigned long long picked = from;
        if (g_lastPickHandle.compare_exchange_strong(picked, to, std::memory_order_relaxed)) BroadcastSelection(to, L"null");
    });
    // The property pane's Reactor section asks through the same commands as Reactor.* (wire handles here).
    DevToolsWindow_SetReactorAsk([](InstanceHandle wire, const std::wstring& op, const std::wstring& arg, const std::wstring& value,
                                    std::wstring* out) {
        return TapReactorAskWire(static_cast<unsigned long long>(wire), op, arg, value, out);
    });
    DevToolsWindow_SetShownChanged(&TapReactorInspectorShown);
    // The property pane's References section (LabeledBy, XYFocus*, ...), read live on the UI thread.
    DevToolsWindow_SetReferences([](InstanceHandle wire) -> std::wstring {
        InstanceHandle ih = 0; const wchar_t* e = nullptr; bool ok;
        AcquireSRWLockShared(&g_censusLock); ok = ResolveWire_nolock((unsigned long long)wire, &ih, &e); ReleaseSRWLockShared(&g_censusLock);
        if (!ok) return {};
        bool truncated = false;
        return DevToolsReferencesMarkup(TapReferences_ui(ih, &truncated), truncated);
    });
    // ...and the ones only Reactor knows (targets not created yet), asked from a worker after the pane is built.
    DevToolsWindow_SetPendingReferences([](InstanceHandle wire, bool withHeader) -> std::wstring {
        return DevToolsPendingReferencesMarkup(TapPendingReferences(static_cast<unsigned long long>(wire)), withHeader);
    });
    DevToolsWindow_SetElementResolver([](InstanceHandle wire) -> IInspectable* {
        InstanceHandle ih = 0; const wchar_t* e = nullptr; bool ok;
        AcquireSRWLockShared(&g_censusLock);
        ok = ResolveWire_nolock((unsigned long long)wire, &ih, &e);
        ReleaseSRWLockShared(&g_censusLock);
        IInspectable* element = nullptr;
        if (!ok || !g_diag || FAILED(g_diag->GetIInspectableFromHandle(ih, &element))) return nullptr;
        return element;
    }, [](InstanceHandle wire, const std::vector<std::wstring>& names, std::vector<DevToolsCardRow>* rows) {
        InstanceHandle ih = 0; const wchar_t* e = nullptr; bool ok;
        AcquireSRWLockShared(&g_censusLock);
        ok = ResolveWire_nolock((unsigned long long)wire, &ih, &e);
        ReleaseSRWLockShared(&g_censusLock);
        const std::set<std::wstring> projection(names.begin(), names.end());
        std::vector<DevToolsReadProp> props;
        if (!ok || FAILED(ReadCuratedProps(ih, &props, nullptr, nullptr, &projection))) return false;
        for (const auto& p : props) rows->push_back(ToCardRow(p));
        return true;
    });
    // Hand the last in-app pick (published by PublishOverlayPick as a wire handle) to the window so it opens with
    // that element selected. 0 when nothing was picked (plain toolbar Inspect) -> window opens with no selection.
    InstanceHandle preselect = DevToolsOverlay_InspectRequest().settings ? 0 : g_lastPickHandle.load(std::memory_order_relaxed);
    // "Open in DevTools" names its element, which a comment marker opens without a pick.
    if (const InstanceHandle reveal = DevToolsOverlay_InspectRequest().element) {
        unsigned long long wire;
        { AcquireSRWLockShared(&g_censusLock); wire = PackWire_nolock(reveal); ReleaseSRWLockShared(&g_censusLock); }
        if (wire) {
            preselect = wire;
            g_lastPickHandle.store(wire, std::memory_order_relaxed);
            DevToolsWindow_NotePick(wire, TapReactorRowsCurrent());
        }
    }
    const bool canMutate = DevToolsTrust_MutationEnabled();
    HRESULT hr = DevToolsWindow_Open(g_diag, nodes, censusTotal, &Route1ReadRows,
                                [](IInspectable* box, std::wstring& t) { return CardReadInputBridge(box, &t); },
                            canMutate ? &Route1Write : nullptr,
                            canMutate ? &Route1Clear : nullptr,
                            canMutate ? &Route1Resolve : nullptr,
                            canMutate ? &Route1Bind : nullptr,
                            &Route1Source, &Route1Layout, &Route1Highlight,
                            &Route1WireLive, &Route1CensusCount, &Route1SnapshotTree, &Route1FillPreviews,
                            OverlaySeed, preselect, errorMessage);
    Log(L"route1.inproc DevToolsWindow_Open hr=0x%08X nodes=%zu", hr, nodes.size());
    if (SUCCEEDED(hr)) TapReactorRefreshInspectorAsync();
    return hr;
}

// Presentation registration and routing are serialized with native window operations on the app UI thread.
static unsigned long long g_externalInspectorOwner = 0;
static std::wstring g_externalInspectorName;

static void ClearExternalInspector_ui()
{
    g_externalInspectorOwner = 0;
    g_externalInspectorName.clear();
}

static unsigned long long ExternalInspectorOwner_ui()
{
    return DevToolsEvents_IsOwnerLive(g_externalInspectorOwner) ? g_externalInspectorOwner : 0;
}

// The app is in front when its toolbar or a pick hands off to an external inspector. Windows lets that inspector
// (VS Code) come forward only if the foreground process allows it.
static void AllowInspectorForeground_ui()
{
    DWORD foregroundPid = 0;
    if (!ExternalInspectorOwner_ui() || !GetWindowThreadProcessId(GetForegroundWindow(), &foregroundPid) ||
        foregroundPid != GetCurrentProcessId()) return;
    if (!AllowSetForegroundWindow(ASFW_ANY)) Log(L"inspector.foreground grant failed error=%lu", GetLastError());
}

// A client that arms a pick is usually in front of the app, so the click would land elsewhere. Windows refuses a
// background SetForegroundWindow; sharing the foreground thread's input state for the call lets it through.
static bool BringAppToFront_ui(HWND hwnd)
{
    hwnd = hwnd ? GetAncestor(hwnd, GA_ROOT) : nullptr;
    if (!hwnd || !IsWindow(hwnd)) return false;
    if (IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);
    const HWND foreground = GetForegroundWindow();
    if (foreground == hwnd) return true;
    const DWORD self = GetCurrentThreadId();
    const DWORD other = foreground ? GetWindowThreadProcessId(foreground, nullptr) : 0;
    const bool attached = other && other != self && AttachThreadInput(self, other, TRUE);
    BringWindowToTop(hwnd);
    SetForegroundWindow(hwnd);
    if (attached) AttachThreadInput(self, other, FALSE);
    const bool front = GetForegroundWindow() == hwnd;
    if (!front) Log(L"selection.arm could not bring the app to the front");
    return front;
}

static bool RequestExternalInspector_ui(const DevToolsInspectRequest& request)
{
    const unsigned long long owner = ExternalInspectorOwner_ui();
    if (!owner) return false;
    unsigned long long wire = g_lastPickHandle.load(std::memory_order_relaxed);
    if (request.element) {
        AcquireSRWLockShared(&g_censusLock);
        wire = PackWire_nolock(request.element);
        ReleaseSRWLockShared(&g_censusLock);
        if (wire) g_lastPickHandle.store(wire, std::memory_order_relaxed);
    }
    std::wstring params = std::wstring(L"{\"view\":\"") + (request.comments ? L"comments" : L"inspect") + L"\"";
    if (wire) params += L",\"handle\":\"" + std::to_wstring(wire) + L"\"";
    params += L"}";
    AllowInspectorForeground_ui();
    return DevToolsEvents_SendToOwner(owner, DevToolsRpcEvent(L"Inspector.openRequested", params));
}

static bool InprocInspect(std::wstring* error)
{
    const DevToolsInspectRequest& request = DevToolsOverlay_InspectRequest();
    if (!request.settings && RequestExternalInspector_ui(request)) return true;
    // A pick has already selected its element in an inspector on screen; it only needs to be in view.
    if (!request.activate && !request.comments && !request.settings && DevToolsWindow_RevealWithoutFocus()) return true;
    g_ownedState.Reconcile(DevToolsStateAxis::Window, DevToolsWindow_IsOpen() ? 1ull : 0ull);
    HRESULT hr = OpenInprocWindow(error);
    const bool open = SUCCEEDED(hr) && DevToolsWindow_IsOpen();
    if (open && request.comments) DevToolsWindow_ShowComments();
    if (open && request.settings) DevToolsWindow_ShowSettings();
    g_ownedState.Reconcile(DevToolsStateAxis::Window, open ? 1ull : 0ull);
    return open;
}


// Read a property's concrete resource value on the UI thread. The chain supplies its value
// string; color normalization is separate from authored static/theme classification.
struct ResolveState { std::wstring type; std::wstring value; };
static HRESULT ResolveResourceValue(InstanceHandle h, const std::wstring& prop, ResolveState* st)
{
    if (!g_vts3) return E_FAIL;
    unsigned int sc = 0, pc = 0;
    PropertyChainSource* s = nullptr; PropertyChainValue* v = nullptr;
    HRESULT hr = ReadPropChain(h, &sc, &s, &pc, &v);
    if (SUCCEEDED(hr) && v) {
        for (unsigned int i = 0; i < pc; i++) {
            if (v[i].PropertyName && prop == v[i].PropertyName) {
                st->type = v[i].ValueType ? v[i].ValueType : (v[i].Type ? v[i].Type : L"");
                // A null value arrives as the handle text "0"; show it as empty, like the property rows.
                st->value = ((long long)v[i].MetadataBits & 0x20) || !v[i].Value ? L"" : v[i].Value;
                break;
            }
        }
    }
    FreePropChain(sc, s, pc, v);
    return hr;
}

// The DISPLAY name for a type the diagnostics property chain reported. See DevToolsRead_ShortTypeName: the chain
// reports two different shapes and the assembly-qualified one cannot be reduced by "last dotted segment".
static std::wstring ShortTypeName(const std::wstring& t)
{
    return DevToolsRead_ShortTypeName(t);
}

// `isObject` is MetadataBit::IsValueHandle - the runtime's own statement that this Value is an object reference
// rather than a display string.
static std::wstring ResolveDisplayValue(const std::wstring& name, const std::wstring& valueType,
                                        const std::wstring& raw, bool isObject,
                                        std::wstring* effectiveType, bool* readable)
{
    if (readable) *readable = !isObject;
    if (!isObject) return raw;

    const InstanceHandle handle = wcstoull(raw.c_str(), nullptr, 10);
    winrt::com_ptr<IInspectable> value;
    if (handle && g_diag) {
        HRESULT hr = g_diag->GetIInspectableFromHandle(handle, value.put());
        std::wstring text;
        if (SUCCEEDED(hr) && !value) hr = E_UNEXPECTED;
        if (SUCCEEDED(hr)) {
            hr = ReadInspectableValue(value.get(), name, valueType, &text, effectiveType);
            if (hr == S_OK) {
                if (readable) *readable = true;
                return text;
            }
        }
        if (FAILED(hr)) Log(L"property.read %s: object value unavailable handle=%llu hr=0x%08X", name.c_str(), handle, hr);
    }

    // Unresolved object value: show the type instead of a raw handle.
    // DataContext is the exception: its whole value IS its type, so the plain short type name is the answer,
    // not a "{Braced}" placeholder that reads like a failure.
    if (name == L"DataContext") { std::wstring d = ShortTypeName(valueType); return d.empty() ? std::wstring(L"(object)") : d; }
    std::wstring st = ShortTypeName(valueType);
    return st.empty() ? std::wstring(L"{object}") : (L"{" + st + L"}");
}

static std::wstring CmdResourceResolve(const std::vector<std::wstring>& p)
{
    if (p.size() < 3 || p[1].empty() || p[2].empty()) return L"ERR bad-args";
    // Validate the opaque handle, then re-resolve in the UI closure before the live read.
    unsigned long long wire = 0;
    if (!DevToolsParseWireHandle(p[1], false, &wire)) return L"ERR bad-args";
    std::wstring prop = p[2];
    { InstanceHandle ih0 = 0; const wchar_t* e = nullptr; bool ok;
      AcquireSRWLockShared(&g_censusLock); ok = ResolveWire_nolock(wire, &ih0, &e); ReleaseSRWLockShared(&g_censusLock);
      if (!ok) return std::wstring(L"ERR ") + e; }
    auto st = std::make_shared<ResolveState>();
    auto rerr = std::make_shared<const wchar_t*>(nullptr);
    bool completed = false;
    HRESULT hr = RunOnUiThread([wire, prop, st, rerr]() -> HRESULT {
        InstanceHandle ih = 0; const wchar_t* e = nullptr; bool ok;
        AcquireSRWLockShared(&g_censusLock); ok = ResolveWire_nolock(wire, &ih, &e); ReleaseSRWLockShared(&g_censusLock);
        if (!ok) { *rerr = e; return E_INVALIDARG; }
        return ResolveResourceValue(ih, prop, st.get());
    }, &completed);
    if (completed && *rerr) return std::wstring(L"ERR ") + *rerr;
    if (FAILED(hr)) return L"ERR " + HrStr(hr);
    std::wstring value = DevToolsRead_NormalizeColor(st->value);
    bool isColor = (!value.empty() && value[0] == L'#');
    std::wstring valueType = isColor ? std::wstring(L"Color") : st->type;
    return DevToolsRead_SerializeResolve(prop, value, valueType);
}

// The overlay build is deferred out of Worker to an explicit `overlay.show` request so the --json/oracle path (which
// never sends it) stays headless by construction.
static const wchar_t* TryBuildOverlay(const std::wstring& eventOrigin = L"null",
                                     unsigned long long ownerConn = 0, std::wstring* errorMessage = nullptr);
static const wchar_t* TryBuildOverlayOnUiThread(std::wstring* errorMessage = nullptr);
static void OnOverlayTreeChanged();
static std::atomic<bool> g_overlayBuilt{false};
static std::wstring TypeOf(InstanceHandle h);
static std::wstring NameOf(InstanceHandle h);
// Census x:Name lookup WITHOUT taking the lock (caller already holds it). Used by the JSON dispatch to label a
// handle-addressed write in its Property.changed payload while it already holds the shared census lock.
static std::wstring NameOf_nolock(InstanceHandle h);
static InstanceHandle RootVisual();

// The generation counter increments on every pick so the window can tell a fresh pick from a repeat of the same
// handle. (Definitions moved above InprocInspect so it can pre-select the picked node on window open.)
static bool PublishOverlayPick(InstanceHandle h, bool releaseCommit) {
    // Publish it as the opaque WIRE handle so the inspector window - which only ever sees wire handles (from
    // visualtree.enumerate) - matches it against its tree and auto-selects. Pack under the census lock (SHARED:
    // PackWire only reads g_ihToSlot/g_slots).
    unsigned long long wire;
    { AcquireSRWLockShared(&g_censusLock); wire = PackWire_nolock(h); ReleaseSRWLockShared(&g_censusLock); }
    g_lastPickHandle.store(wire, std::memory_order_relaxed);
    DevToolsWindow_NotePick(wire, TapReactorRowsCurrent());
    unsigned long long gen = g_lastPickGen.fetch_add(1, std::memory_order_release) + 1;

    // PublishOverlayPick runs on the UI thread, as does the in-proc window, so the call is direct. wire==0 (no live
    // slot) is the window's "no selection" sentinel, matching the Selection.picked broadcast below.
    const bool claimedByWindow = !ExternalInspectorOwner_ui() &&
        DevToolsWindow_IsOpen() && DevToolsWindow_OnPicked(wire, releaseCommit);

    // This runs on the UI thread, so it must only ENQUEUE. DevToolsEvents_Broadcast does exactly that (a slow
    // client's writer thread does the blocking I/O).
    std::wstring params = L"{\"generation\":" + std::to_wstring(gen) +
                          L",\"handle\":\"" + std::to_wstring(wire) + L"\"}";
    AllowInspectorForeground_ui();
    DevToolsEvents_Broadcast(DevToolsDomain_Selection, DevToolsRpcEvent(L"Selection.picked", params, L"null"),
                        DevToolsCoalesce_KeepNewest, L"picked");
    return claimedByWindow;
}

// UI thread only: a missing cache entry is read from the live property chain.
static std::wstring SourceOf_ui(InstanceHandle h, unsigned int* line = nullptr, unsigned int* column = nullptr)
{
    AcquireSRWLockShared(&g_sourceUriLock);
    const auto it = g_sourceInfo.find(h);
    const bool cached = it != g_sourceInfo.end();
    std::wstring file = cached ? it->second.file : std::wstring();
    if (cached && line) *line = it->second.line;
    if (cached && column) *column = it->second.column;
    ReleaseSRWLockShared(&g_sourceUriLock);
    if (cached) return file;
    file = BackfillSourceInfo(h);
    return line || column ? SourceOf_ui(h, line, column) : file;
}

// With a bound source root, "authored" means a file under it: the package scan misses XAML compiled into
// resources.pri, and a partial scan would misclassify the app's own pages.
static bool IsAuthoredSource(const std::wstring& source)
{
    return DevToolsAuthored_HasSourceRoot() ? DevToolsAuthored_IsProjectSource(source) : DevToolsAppXaml_IsAppAuthored(source);
}

// The element the developer declared: authored source, and not a part of a ControlTemplate (the app's own restyled
// templates included), whose parts the developer never declares per instance.
static bool IsDeclaredElement(InstanceHandle h)
{
    unsigned int line = 0, column = 0;
    const std::wstring source = SourceOf_ui(h, &line, &column);
    return !source.empty() && IsAuthoredSource(source) && !DevToolsAuthored_IsControlTemplatePart(source, line, column);
}

// Whether `node` was placed by whoever built the UI rather than by a control template: a ContentPresenter's
// content, a UserControl's content, an item in an items panel or ItemsRepeater, a popup's child, or the window's
// root. A ScrollViewer's content counts only when the ScrollViewer itself was placed: controls such as TextBox put
// their template parts in a ScrollViewer of their own.
static bool IsPlacedContent(DevToolsX::DependencyObject const& node, DevToolsX::DependencyObject const& parent);

// A ScrollViewer the app placed, possibly inside its own plain panels: walking up reaches placed content before any
// control. A template's ScrollViewer reaches the control that owns the template first.
static bool IsAppPlacedScroller(DevToolsX::DependencyObject const& scroller)
{
    DevToolsX::DependencyObject node = scroller;
    for (int depth = 0; node && depth < 64; ++depth) {
        const auto parent = DevToolsXM::VisualTreeHelper::GetParent(node);
        if (IsPlacedContent(node, parent)) return true;
        if (parent.try_as<DevToolsXC::Control>()) return false;
        node = parent;
    }
    return false;
}

static bool IsPlacedContent(DevToolsX::DependencyObject const& node, DevToolsX::DependencyObject const& parent)
{
    if (auto element = node.try_as<DevToolsX::UIElement>()) {
        if (auto root = element.XamlRoot(); root && root.Content() == element) return true;
    }
    if (!parent) return true;
    if (parent.try_as<DevToolsXC::ScrollContentPresenter>()) {
        DevToolsX::DependencyObject scroller = parent;
        for (int depth = 0; scroller && depth < 8 && !scroller.try_as<DevToolsXC::ScrollViewer>(); ++depth)
            scroller = DevToolsXM::VisualTreeHelper::GetParent(scroller);
        return scroller && scroller.try_as<DevToolsXC::ScrollViewer>() && IsAppPlacedScroller(scroller);
    }
    if (auto presenter = parent.try_as<DevToolsXC::ContentPresenter>()) return presenter.Content() == node;
    if (parent.try_as<DevToolsXC::UserControl>() || parent.try_as<DevToolsXCP::Popup>() ||
        parent.try_as<DevToolsXC::ItemsRepeater>()) return true;
    if (auto panel = parent.try_as<DevToolsXC::Panel>()) return panel.IsItemsHost();
    return false;
}

// UI built in code has no source to tell the app's elements from template parts. A hit in content the app placed
// is kept (a TextBlock in a dialog's StackPanel). A hit in a control's template selects the outermost control that
// owns the template (the TextBox, not the ScrollViewer inside it; the ComboBoxItem, not its text).
static InstanceHandle CodeBuiltPickTarget(InstanceHandle hit)
{
    try {
        winrt::com_ptr<IInspectable> object;
        if (!g_diag || FAILED(g_diag->GetIInspectableFromHandle(hit, object.put())) || !object) return hit;
        winrt::Windows::Foundation::IInspectable element{ nullptr };
        winrt::copy_from_abi(element, object.get());
        DevToolsX::DependencyObject owner{ nullptr };
        auto node = element.try_as<DevToolsX::DependencyObject>();
        for (int depth = 0; node && depth < 256; ++depth) {
            if (node.try_as<DevToolsXC::Control>()) owner = node;
            const auto parent = DevToolsXM::VisualTreeHelper::GetParent(node);
            if (IsPlacedContent(node, parent)) break;
            node = parent;
        }
        InstanceHandle handle = 0;
        if (owner && SUCCEEDED(g_diag->GetHandleFromIInspectable(
                         reinterpret_cast<IInspectable*>(winrt::get_abi(owner)), &handle)) && handle)
            return handle;
    } catch (const winrt::hresult_error&) {}
    return hit;
}

// A pick selects the author's element, not a control template's part or runtime-generated text (a Button's string
// content, a placeholder): any other hit resolves to its nearest declared ancestor -- an element with a XAML
// declaration or one a Reactor call site created. A hit with no such ancestor is kept.
static bool IsAuthoredElement(InstanceHandle h)
{
    return IsDeclaredElement(h) || TapReactorAnnotationFor(h, false, nullptr);
}

static InstanceHandle PickTarget(InstanceHandle hit)
{
    if (DevToolsWindow_ShowsFrameworkRows()) return hit;
    if (IsAuthoredElement(hit)) return hit;
    std::vector<InstanceHandle> ancestors;
    AcquireSRWLockShared(&g_censusLock);
    for (InstanceHandle current = hit; ancestors.size() < 256;) {
        const auto parent = g_parent.find(current);
        if (parent == g_parent.end() || !parent->second) break;
        current = parent->second;
        ancestors.push_back(current);
    }
    ReleaseSRWLockShared(&g_censusLock);
    for (const InstanceHandle ancestor : ancestors) {
        if (IsAuthoredElement(ancestor)) return ancestor;
    }
    // Nothing declared above it (a generated list item, a menu or dialog built in code).
    return CodeBuiltPickTarget(hit);
}

static bool OnOverlayReleasedPick(InstanceHandle h)
{
    return PublishOverlayPick(h, true);
}

// `origin` is the requesting client's SESSION connection, unlike an in-app pick's `null`: the event exists so other
// clients converge, and the client that caused it must be able to recognise its own write echoed back rather than
// applying it again and bouncing another select at the target.
static bool PublishProtocolSelection(unsigned long long wire, const std::wstring& origin)
{
    DevToolsWindow_NotePick(wire, TapReactorRowsCurrent());
    if (g_lastPickHandle.load(std::memory_order_relaxed) == wire) {
        // Selecting the element already shown is a request to look again.
        if (!ExternalInspectorOwner_ui()) DevToolsWindow_RereadSelection(wire);
        return false;
    }
    g_lastPickHandle.store(wire, std::memory_order_relaxed);
    if (!ExternalInspectorOwner_ui() && DevToolsWindow_IsOpen())
        DevToolsWindow_OnPicked(wire, /*releaseCommit*/ false);
    BroadcastSelection(wire, origin);
    return true;
}

static void OnOverlayFocused(InstanceHandle h) {
    unsigned long long wire;
    std::wstring type, name;
    {
        CensusSharedLock lock;
        wire = PackWire_nolock(h);
        if (const auto it = g_type.find(h); it != g_type.end()) type = it->second;
        name = NameOf_nolock(h);
    }
    if (!wire) return;

    g_lastPickHandle.store(wire, std::memory_order_relaxed);
    unsigned long long gen = g_lastPickGen.fetch_add(1, std::memory_order_release) + 1;
    if (DevToolsWindow_IsOpen()) DevToolsWindow_OnFocusChanged(wire);

    // Type and x:Name let a client label the event without another round trip.
    std::wstring params = L"{\"generation\":" + std::to_wstring(gen) +
                          L",\"handle\":\"" + std::to_wstring(wire) + L"\",\"type\":\"" + DevToolsJsonEscape(type) +
                          L"\",\"name\":\"" + DevToolsJsonEscape(name) + L"\"}";
    DevToolsEvents_Broadcast(DevToolsDomain_Focus, DevToolsRpcEvent(L"Focus.changed", params, L"null"),
                        DevToolsCoalesce_KeepNewest, L"changed");
}
