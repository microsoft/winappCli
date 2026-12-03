// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
// Part of DevToolsTap.cpp; included into that translation unit, not compiled on its own.

static TreeCb g_treeCb;

#ifdef WINAPP_DEVTOOLS_NATIVE_RUNTIME_TESTS
static HRESULT (*g_testEnqueueUiOperation)(void*, IUnknown*, bool*) = nullptr;
static HRESULT (*g_testPropertyMutation)(InstanceHandle, const std::wstring&, const std::wstring&,
    const std::wstring&, bool) = nullptr;
static HRESULT (*g_testResourceAssignment)(InstanceHandle, const std::wstring& prop, const std::wstring& key,
    bool asTheme, std::wstring* error) = nullptr;
#endif

static HRESULT EnqueueUiOperation(void* dispatcher, IUnknown* handler, bool* enqueued)
{
#ifdef WINAPP_DEVTOOLS_NATIVE_RUNTIME_TESTS
    if (g_testEnqueueUiOperation) return g_testEnqueueUiOperation(dispatcher, handler, enqueued);
#endif
    return DevToolsDispatcherTryEnqueue(dispatcher, handler, enqueued);
}

// Run a closure on the app UI thread and return its HRESULT. Each call owns its handler, completion event,
// closure, and result so independent named-pipe connection threads cannot overwrite one another.
static HRESULT RunOnUiThread(std::function<HRESULT()> fn, bool* completed = nullptr)
{
    if (completed) *completed = false;
    if (!g_dispatcher) return E_FAIL;
    return DevToolsUiDispatch_Run(g_dispatcher, EnqueueUiOperation, [fn = std::move(fn), scope = g_windowScope]() {
        TapWindowScopeGuard guard(scope);
        DevToolsPerf_LatchUiThread();
        if (scope) {
            for (const auto& member : scope->members)
                if (!WindowElementCurrent_ui(member.first)) return E_ACCESSDENIED;
        }
        return fn();
    }, 10000, completed);
}

// A Window. request cannot use RunOnUiThread: that helper waits on the dispatcher turn, which would leave the
// connection's read thread parked in the same UI -> pipe -> UI wait shape the binding bridge rejects. Window requests
// instead post one independently-owned callback and return from dispatch immediately.
struct UiResponseHandler final : IDispatcherQueueHandler
{
    UiResponseHandler(DevToolsConn* connection, std::wstring requestId, std::function<std::wstring()> operation)
        : conn(connection), id(std::move(requestId)), fn(std::move(operation))
    {
        DevToolsEvents_Retain(conn);
    }

    ~UiResponseHandler()
    {
        if (conn) DevToolsEvents_Release(conn);
    }

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** value) override
    {
        if (!value) return E_POINTER;
        if (riid == IID_IUnknown || riid == __uuidof(IDispatcherQueueHandler) || riid == __uuidof(IAgileObject)) {
            *value = static_cast<IDispatcherQueueHandler*>(this);
            AddRef();
            return S_OK;
        }
        *value = nullptr;
        return E_NOINTERFACE;
    }

    ULONG STDMETHODCALLTYPE AddRef() override
    {
        return refs.fetch_add(1, std::memory_order_relaxed) + 1;
    }

    ULONG STDMETHODCALLTYPE Release() override
    {
        ULONG remaining = refs.fetch_sub(1, std::memory_order_acq_rel) - 1;
        if (remaining == 0) delete this;
        return remaining;
    }

    HRESULT STDMETHODCALLTYPE Invoke() override
    {
        // A C++ exception must never escape a COM callback: this runs on the application's UI thread, invoked by the
        // DispatcherQueue, with no framing or dispatch boundary anywhere on the stack to catch it.
        try {
            std::wstring response;
            try {
                response = fn ? fn() : DevToolsRpcError(id, DevToolsErr::InternalError, L"missing UI operation", L"internal");
            } catch (const std::bad_alloc&) {
                response = DevToolsRpcError(id, DevToolsErr::InternalError, L"out of memory", L"internal",
                                       L"\"hresult\":\"0x8007000E\"");
            } catch (...) {
                response = DevToolsRpcError(id, DevToolsErr::InternalError, L"window operation failed", L"internal",
                                       L"\"hresult\":\"0x80004005\"");
            }
            DevToolsEvents_EnqueueResponse(conn, response);
        } catch (...) {
        }
        DevToolsEvents_Release(conn);
        conn = nullptr;
        fn = nullptr;
        return S_OK;
    }

private:
    std::atomic<ULONG> refs{1};
    DevToolsConn* conn;
    std::wstring id;
    std::function<std::wstring()> fn;
};

// Post one response-producing operation to the app dispatcher without waiting. On success the callback owns
// the eventual response; on failure the caller must return a synchronous error response.
static HRESULT PostRpcToUi(DevToolsConn* conn, const std::wstring& id, std::function<std::wstring()> fn)
{
    if (!conn || !g_dispatcher) return E_FAIL;
    auto* handler = new (std::nothrow) UiResponseHandler(conn, id, std::move(fn));
    if (!handler) return E_OUTOFMEMORY;
    bool enqueued = false;
    HRESULT hr = EnqueueUiOperation(g_dispatcher, handler, &enqueued);
    handler->Release();
    if (FAILED(hr)) return hr;
    return enqueued ? S_OK : E_FAIL;
}

// Post cleanup that owns no connection response. Used when a disconnect removes the final subscriber: the
// connection thread must not touch XAML objects, and the callback rechecks the count to tolerate a new enable
// racing ahead of this dispatcher turn.
static HRESULT PostToUi(std::function<void()> fn)
{
    if (!g_dispatcher) return E_FAIL;
    auto* handler = new (std::nothrow) UiResponseHandler(nullptr, L"", [fn = std::move(fn)]() {
        fn();
        return std::wstring();
    });
    if (!handler) return E_OUTOFMEMORY;
    bool enqueued = false;
    HRESULT hr = EnqueueUiOperation(g_dispatcher, handler, &enqueued);
    handler->Release();
    if (FAILED(hr)) return hr;
    return enqueued ? S_OK : E_FAIL;
}

// Shared live-property mutation primitives, dispatched to the app UI thread.
static std::vector<std::wstring> Split(const std::wstring& s, wchar_t d) {
    std::vector<std::wstring> out; size_t start = 0, p;
    while ((p = s.find(d, start)) != std::wstring::npos) { out.push_back(s.substr(start, p - start)); start = p + 1; }
    out.push_back(s.substr(start)); return out;
}
static std::wstring HrStr(HRESULT hr) { wchar_t b[16]; _snwprintf_s(b, _countof(b), _TRUNCATE, L"0x%08X", hr); return b; }

// A single pass (not sequential replaces) is required so a literal backslash-n on the wire (`\\` + `n`) round-trips
// as backslash-n and is NOT mistaken for a newline.
static bool TryUnescapeField(const std::wstring& in, std::wstring& out) {
    out.clear();
    out.reserve(in.size());
    for (size_t i = 0; i < in.size(); i++) {
        wchar_t c = in[i];
        if (c != L'\\') { out += c; continue; }
        if (i + 1 >= in.size()) return false;
        switch (in[++i]) {
            case L'\\': out += L'\\'; break;
            case L'n':  out += L'\n'; break;
            case L'r':  out += L'\r'; break;
            default:    return false;
        }
    }
    return true;
}

// GetPropertyValuesChain hands back two caller-owned arrays whose BSTR members we own. Free every one
// (and the arrays themselves) on EVERY path - otherwise each call leaks the target's whole 100-200 entry
// property chain into its process.
static void FreePropChain(unsigned int sc, PropertyChainSource* s, unsigned int pc, PropertyChainValue* v)
{
    if (v) {
        for (unsigned int i = 0; i < pc; i++) {
            SysFreeString(v[i].Type); SysFreeString(v[i].DeclaringType); SysFreeString(v[i].ValueType);
            SysFreeString(v[i].ItemType); SysFreeString(v[i].Value); SysFreeString(v[i].PropertyName);
        }
        CoTaskMemFree(v);
    }
    if (s) {
        for (unsigned int i = 0; i < sc; i++) {
            SysFreeString(s[i].TargetType); SysFreeString(s[i].Name);
            SysFreeString(s[i].SrcInfo.FileName); SysFreeString(s[i].SrcInfo.Hash);
        }
        CoTaskMemFree(s);
    }
}

// Every chain read goes through here, so a secret's value (DevToolsRead_IsSecretProperty) is replaced before any
// caller can format, compare, search or send it.
static HRESULT ReadPropChain(InstanceHandle h, unsigned int* sc, PropertyChainSource** s, unsigned int* pc, PropertyChainValue** v)
{
    const HRESULT hr = g_vts3->GetPropertyValuesChain(h, sc, s, pc, v);
    if (SUCCEEDED(hr) && *v) {
        for (unsigned int i = 0; i < *pc; i++) {
            PropertyChainValue& value = (*v)[i];
            if (!value.PropertyName || !DevToolsRead_IsSecretProperty(value.PropertyName)) continue;
            SysFreeString(value.Value);
            value.Value = SysAllocString(kDevToolsRedacted);
            value.MetadataBits &= ~static_cast<decltype(value.MetadataBits)>(0x1); // no longer an object handle
        }
    }
    return hr;
}

// Writing a secret would echo it through the write result and change events.
static bool RefuseSecretWrite(const std::wstring& prop, std::wstring* error)
{
    if (!DevToolsRead_IsSecretProperty(prop)) return false;
    if (error) *error = L"'" + prop + L"' holds a secret; DevTools does not read or write it.";
    Log(L"setprop: refused secret property '%s'", prop.c_str());
    return true;
}

// Resolve a property's diagnostics index from its chain on the UI thread. Do not cache by
// raw handle: handles can be reused for an element with different property indices.
// GetPropertyIndex needs a fully qualified name whose declaring type also requires that chain.
static unsigned int FindPropIndex(InstanceHandle h, const std::wstring& prop, std::wstring* propType = nullptr)
{
    unsigned int idx = 0xFFFFFFFF, sc = 0, pc = 0;
    PropertyChainSource* s = nullptr; PropertyChainValue* v = nullptr;
    if (g_vts3 && SUCCEEDED(ReadPropChain(h, &sc, &s, &pc, &v)) && v)
        for (unsigned int i = 0; i < pc; i++)
            if (v[i].PropertyName && prop == v[i].PropertyName) {
                idx = v[i].Index;
                if (propType && v[i].Type) *propType = v[i].Type;
                break;
            }
    FreePropChain(sc, s, pc, v);
    return idx;
}
// A rejected write can still leave the new value stored: TitleBar.Content = "x" fails with E_NOINTERFACE yet keeps
// "x", and the TitleBar then fail-fasts the app the next time the window is activated. So every write remembers
// the property's local value first and puts it back when the setter fails.
struct PriorLocalValue
{
    bool had = false;            // a local value was set
    bool restorable = true;      // false for a binding, which cannot be re-created from the chain
    InstanceHandle object = 0;   // an object value, by diagnostics handle
    winrt::com_ptr<IInspectable> objectRef; // keeps the object alive: a failed resource write can release it
    std::wstring type, value;    // a literal value
    std::wstring owner;          // the property's declaring type, for the message
    std::wstring prop;           // the property, for re-applying a resource
    std::wstring themeResourceKey; // a ThemeResource DevTools assigned; restoring its resolved object would stop theme updates
};

static HRESULT ResolveResourceApply(InstanceHandle h, const std::wstring& prop, const std::wstring& resourceName, bool asTheme);

static PriorLocalValue ReadPriorLocalValue(InstanceHandle h, unsigned int idx, const std::wstring& prop)
{
    PriorLocalValue prior;
    prior.prop = prop;
    unsigned int sc = 0, pc = 0;
    PropertyChainSource* s = nullptr; PropertyChainValue* v = nullptr;
    if (g_vts3 && SUCCEEDED(ReadPropChain(h, &sc, &s, &pc, &v)) && v) {
        for (unsigned int i = 0; i < pc; i++) {
            if (v[i].Index != idx) continue;
            if (prior.owner.empty() && v[i].DeclaringType) prior.owner = v[i].DeclaringType;
            const unsigned int si = v[i].PropertyChainIndex;
            if (!s || si >= sc || s[si].Source != 4 /*Local*/) continue;
            prior.had = true;
            if (v[i].MetadataBits & 0x10 /*binding*/) prior.restorable = false;
            else if (v[i].MetadataBits & 0x1 /*object handle*/) prior.object = v[i].Value ? _wcstoui64(v[i].Value, nullptr, 10) : 0;
            else { prior.type = v[i].ValueType ? v[i].ValueType : L""; prior.value = v[i].Value ? v[i].Value : L""; }
        }
    }
    FreePropChain(sc, s, pc, v);
    if (prior.object && g_diag) g_diag->GetIInspectableFromHandle(prior.object, prior.objectRef.put());
    std::wstring kind, key;
    if (prior.had && prior.restorable && TryAcquireSRWLockShared(&g_censusLock)) {
        const unsigned long long wire = PackWire_nolock(h);
        ReleaseSRWLockShared(&g_censusLock);
        if (DevToolsBindingRow_LiveResource(wire, prop, &kind, &key) && kind == L"themeResource")
            prior.themeResourceKey = key;
    }
    return prior;
}

// Defined in DevToolsTap.PropertyRead.inc; writes read the property they wrote through it.
static HRESULT ReadCuratedProps(InstanceHandle h, std::vector<DevToolsReadProp>* out, std::wstring* outAuthoredState,
                                std::wstring* outAuthoredXaml, const std::set<std::wstring>* projection,
                                size_t* retrievedRows,
                                std::map<std::wstring, std::pair<unsigned int, std::wstring>>* outIndices = nullptr);

static HRESULT RestorePriorLocalValue(InstanceHandle h, unsigned int idx, const PriorLocalValue& prior)
{
    if (!prior.restorable || !WindowElementCurrent_ui(h)) return E_FAIL;
    HRESULT hr = prior.themeResourceKey.empty() ? E_FAIL
                                                : ResolveResourceApply(h, prior.prop, prior.themeResourceKey, true);
    if (SUCCEEDED(hr)) {
        // Re-applied the resource, so the property keeps following the theme. Record it again, as a successful write
        // does, so a later read still labels it with the DevTools key rather than the XAML one.
        if (TryAcquireSRWLockShared(&g_censusLock)) {
            const unsigned long long wire = PackWire_nolock(h);
            ReleaseSRWLockShared(&g_censusLock);
            DevToolsBindingRow_NoteLiveResourceWrite(wire, prior.prop, true, prior.themeResourceKey);
            std::vector<DevToolsReadProp> written;
            const std::set<std::wstring> only{ prior.prop };
            ReadCuratedProps(h, &written, nullptr, nullptr, &only, nullptr, nullptr);
        }
    } else if (!prior.had) hr = g_vts3->ClearProperty(h, idx);
    else if (prior.object) {
        InstanceHandle object = prior.object;
        if (prior.objectRef) g_diag->GetHandleFromIInspectable(prior.objectRef.get(), &object);
        hr = g_vts3->SetProperty(h, object, idx);
    }
    else {
        BSTR tn = SysAllocString(prior.type.c_str()), vv = SysAllocString(prior.value.c_str());
        InstanceHandle valH = 0;
        hr = (tn && vv) ? g_vts3->CreateInstance(tn, vv, &valH) : E_OUTOFMEMORY;
        if (SUCCEEDED(hr) && valH) hr = g_vts3->SetProperty(h, valH, idx);
        SysFreeString(tn); SysFreeString(vv);
    }
    Log(L"setprop: restored the previous value after a rejected write (hr=0x%08X had=%d object=%llu type='%s' resource='%s')",
        hr, prior.had ? 1 : 0, prior.object, prior.type.c_str(), prior.themeResourceKey.c_str());
    return hr;
}

// Takes (and so clears) the error WinUI originated on this thread. Left in place, a later failure on this thread, for
// example the control's own window-activation handler, reports it and fail-fasts the app.
static void ClearOriginatedError()
{
    IRestrictedErrorInfo* info = nullptr;
    if (SUCCEEDED(GetRestrictedErrorInfo(&info)) && info) info->Release();
}

// Defined in DevToolsTap.EditRpc.inc. A literal write forgets an assigned key; a clear forgets any edit record.
static void SessionEditForget(unsigned long long wire, const std::wstring& prop, bool resourceOnly);

// Set a literal property: CreateInstance from a XAML type-converter literal, then SetProperty. UI thread.
static HRESULT SetLiteral(InstanceHandle h, const std::wstring& prop, const std::wstring& type, const std::wstring& value,
                          std::wstring* error = nullptr)
{
    if (!WindowElementCurrent_ui(h)) return E_ACCESSDENIED;
    if (RefuseSecretWrite(prop, error)) return E_ACCESSDENIED;
#ifdef WINAPP_DEVTOOLS_NATIVE_RUNTIME_TESTS
    if (g_testPropertyMutation) return g_testPropertyMutation(h, prop, type, value, false);
#endif
    unsigned int idx = FindPropIndex(h, prop);
    if (idx == 0xFFFFFFFF) { Log(L"setprop: '%s' not found on %llu", prop.c_str(), h); return E_INVALIDARG; }
    const PriorLocalValue prior = ReadPriorLocalValue(h, idx, prop);
    BSTR tn = SysAllocString(type.c_str()), vv = SysAllocString(value.c_str());
    InstanceHandle valH = 0;
    bool attempted = false;
    HRESULT hr = DevToolsInspector::WriteLiteral(prop, type, value, [&]() {
        if (!tn || !vv) return E_OUTOFMEMORY;
        HRESULT converted = g_vts3->CreateInstance(tn, vv, &valH);
        return SUCCEEDED(converted) && !valH ? E_INVALIDARG : converted;
    }, [&]() {
        if (!WindowElementCurrent_ui(h)) return E_ACCESSDENIED;
        attempted = true;
        return g_vts3->SetProperty(h, valH, idx);
    }, error);
    SysFreeString(tn); SysFreeString(vv);
    if (FAILED(hr) && attempted) {
        ClearOriginatedError();
        RestorePriorLocalValue(h, idx, prior);
        ClearOriginatedError();
        if (error) {
            wchar_t hex[16]{};
            swprintf_s(hex, L"0x%08X", static_cast<unsigned int>(hr));
            const std::wstring owner = prior.owner.empty() ? std::wstring(L"The element") : DevToolsRead_ShortTypeName(prior.owner);
            *error = L"property-write-failed|Couldn't set " + prop + L": " + owner + L" rejected '" + value + L"'" +
                     (type.empty() ? std::wstring() : L" (" + DevToolsRead_ShortTypeName(type) + L")") +
                     (prior.restorable ? L". The previous value was kept (" : L" (") + hex + L")";
        }
    }
    // Every live write (quick panel, inspector, set-property) is remembered so a binding's status can say it is
    // overridden. Skipped rather than waited for when the census is being rewritten.
    if (SUCCEEDED(hr) && TryAcquireSRWLockShared(&g_censusLock)) {
        const unsigned long long wire = PackWire_nolock(h);
        ReleaseSRWLockShared(&g_censusLock);
        DevToolsBindingRow_NoteLiveWrite(wire, prop);
        SessionEditForget(wire, prop, /*resourceOnly*/ true);
        // Read the property once now, so the edit records the value it wrote before the app can write its own.
        std::vector<DevToolsReadProp> written;
        const std::set<std::wstring> only{ prop };
        ReadCuratedProps(h, &written, nullptr, nullptr, &only, nullptr, nullptr);
    }
    return hr;
}

// Reset a property to its inherited/default value: resolve its dispatcher index (same cached walk SetLiteral
// uses), then IVisualTreeService::ClearProperty. UI thread. Mirrors SetLiteral's not-found handling.
static HRESULT ClearLiteral(InstanceHandle h, const std::wstring& prop)
{
    unsigned int idx = FindPropIndex(h, prop);
    if (idx == 0xFFFFFFFF) { Log(L"clearprop: '%s' not found on %llu", prop.c_str(), h); return E_INVALIDARG; }
    if (!g_vts3) return E_NOINTERFACE;
    if (!WindowElementCurrent_ui(h)) return E_ACCESSDENIED;
    const HRESULT hr = g_vts3->ClearProperty(h, idx);
    if (SUCCEEDED(hr) && TryAcquireSRWLockShared(&g_censusLock)) {
        const unsigned long long wire = PackWire_nolock(h);
        ReleaseSRWLockShared(&g_censusLock);
        DevToolsBindingRow_ForgetLiveWrite(wire, prop);
        SessionEditForget(wire, prop, /*resourceOnly*/ false);
    }
    return hr;
}

// Defined below, next to the write path it was extracted from. Declared here because the `hotreload.clearprop`
// bridge needs the same dotted-path resolution the in-process Clear value button gets through Route1Clear.
static bool ResolveWriteTarget(InstanceHandle h, const std::wstring& path,
                               InstanceHandle* outHandle, std::wstring* outLeaf);

// Splitting on the dot first turns the attached case into a search for a property called "AutomationProperties",
// finds nothing, and reports a failure the caller cannot act on. The write path never had this problem because
// SetLiteral resolves the full name directly, which is why a row could be written and then not un-written.
static HRESULT ClearPropertyByPath(InstanceHandle h, const std::wstring& prop)
{
    if (!WindowElementCurrent_ui(h)) return E_ACCESSDENIED;
#ifdef WINAPP_DEVTOOLS_NATIVE_RUNTIME_TESTS
    if (g_testPropertyMutation) return g_testPropertyMutation(h, prop, L"", L"", true);
#endif
    if (FindPropIndex(h, prop) != 0xFFFFFFFF) return ClearLiteral(h, prop);
    InstanceHandle target = 0; std::wstring leaf;
    if (!ResolveWriteTarget(h, prop, &target, &leaf)) return E_INVALIDARG;
    return ClearLiteral(target, leaf);
}

// Assign a named resource in the element's lookup scope, not a recovered original resource link.
// Convert ErrorResourceNotFound observed during the call into failure, even if ResolveResource
// returned S_OK, so callers never report a miss as a successful assignment.
static HRESULT ResolveResourceApply(InstanceHandle h, const std::wstring& prop, const std::wstring& resourceName, bool asTheme)
{
    if (RefuseSecretWrite(prop, nullptr)) return E_ACCESSDENIED;
    unsigned int idx = FindPropIndex(h, prop);
    if (idx == 0xFFFFFFFF) { Log(L"resolveres: '%s' not found on %llu", prop.c_str(), h); return E_INVALIDARG; }
    if (!g_vts3) return E_NOINTERFACE;
    ResourceType rt = asTheme ? ResourceTypeTheme : ResourceTypeStatic;
    const DevToolsResourceError before = ResourceErrorSnapshot();
    HRESULT hr = g_vts3->ResolveResource(h, resourceName.c_str(), rt, idx);
    const DevToolsResourceError after  = ResourceErrorSnapshot();
    const bool notFound = after.seq != before.seq;
    Log(L"resolveres: '%s' <- %s (theme=%d) idx=%u hr=0x%08X errseq %llu->%llu", prop.c_str(), resourceName.c_str(),
        asTheme ? 1 : 0, idx, hr, before.seq, after.seq);
    if (notFound)
        Log(L"resolveres: '%s' <- %s DID NOT RESOLVE (errelem=%llu ours=%llu context='%s')", prop.c_str(),
            resourceName.c_str(), (unsigned long long)after.elem, (unsigned long long)h, after.context.c_str());
    if (SUCCEEDED(hr) && notFound) return HRESULT_FROM_WIN32(ERROR_NOT_FOUND);
    return hr;
}

// Looks a resource key up the way XAML does for one element: the element's and each ancestor's Resources, then the
// app's. Each dictionary is checked directly, then its active theme dictionary, then its merged dictionaries, last
// first. Found means the key exists; Unknown means the walk hit a limit or failed, so the runtime has the last word.
enum class ResourceLookup { Found, NotFound, Unknown };

struct ResourceProbe
{
    std::set<void*> seen;
    size_t dictionaries = 0;
    bool partial = false;
};

static bool FindInResourceDictionary(const DevToolsX::ResourceDictionary& dictionary,
                                     const winrt::Windows::Foundation::IInspectable& key, const wchar_t* theme,
                                     ResourceProbe& probe, winrt::Windows::Foundation::IInspectable& found)
{
    if (!dictionary || !probe.seen.insert(winrt::get_abi(dictionary)).second) return false;
    if (++probe.dictionaries > 128) { probe.partial = true; return false; }
    if (dictionary.HasKey(key)) { found = dictionary.Lookup(key); return true; }
    const auto themes = dictionary.ThemeDictionaries();
    auto themeKey = winrt::box_value(theme);
    if (!themes.HasKey(themeKey)) themeKey = winrt::box_value(L"Default");
    if (themes.HasKey(themeKey) &&
        FindInResourceDictionary(themes.Lookup(themeKey).try_as<DevToolsX::ResourceDictionary>(), key, theme, probe, found))
        return true;
    const auto merged = dictionary.MergedDictionaries();
    for (uint32_t i = merged.Size(); i > 0 && !probe.partial; --i)
        if (FindInResourceDictionary(merged.GetAt(i - 1), key, theme, probe, found)) return true;
    return false;
}

static ResourceLookup FindResourceInScope_ui(InstanceHandle h, const std::wstring& key, std::wstring* valueType,
                                             bool* valueIsBrush = nullptr)
{
    if (!g_diag) return ResourceLookup::Unknown;
    try {
        winrt::com_ptr<IInspectable> raw;
        if (FAILED(g_diag->GetIInspectableFromHandle(h, raw.put())) || !raw) return ResourceLookup::Unknown;
        winrt::Windows::Foundation::IInspectable element;
        winrt::copy_from_abi(element, raw.get());
        HIGHCONTRASTW contrast{ sizeof(contrast) };
        const bool highContrast = SystemParametersInfoW(SPI_GETHIGHCONTRAST, sizeof(contrast), &contrast, 0) &&
                                  (contrast.dwFlags & HCF_HIGHCONTRASTON);
        const auto fe = element.try_as<DevToolsX::FrameworkElement>();
        const wchar_t* theme = highContrast ? L"HighContrast"
            : fe && fe.ActualTheme() == DevToolsX::ElementTheme::Dark ? L"Dark" : L"Light";
        const auto boxedKey = winrt::box_value(key);
        ResourceProbe probe;
        winrt::Windows::Foundation::IInspectable found{ nullptr };
        bool hit = false;
        auto node = element.try_as<DevToolsX::DependencyObject>();
        for (size_t ancestors = 0; node && !hit && !probe.partial; ++ancestors) {
            if (ancestors > 128) { probe.partial = true; break; }
            const auto current = node.try_as<DevToolsX::FrameworkElement>();
            if (current) hit = FindInResourceDictionary(current.Resources(), boxedKey, theme, probe, found);
            node = current && current.Parent() ? current.Parent() : DevToolsXM::VisualTreeHelper::GetParent(node);
        }
        if (!hit && !probe.partial && DevToolsX::Application::Current())
            hit = FindInResourceDictionary(DevToolsX::Application::Current().Resources(), boxedKey, theme, probe, found);
        if (hit) {
            if (valueType && found) {
                std::wstring type(winrt::get_class_name(found));
                const std::wstring boxed = L"Windows.Foundation.IReference`1<";
                if (type.starts_with(boxed) && type.back() == L'>') type = type.substr(boxed.size(), type.size() - boxed.size() - 1);
                *valueType = type;
            }
            if (valueIsBrush && found) *valueIsBrush = static_cast<bool>(found.try_as<DevToolsXM::Brush>());
            return ResourceLookup::Found;
        }
        return probe.partial ? ResourceLookup::Unknown : ResourceLookup::NotFound;
    } catch (const winrt::hresult_error& e) {
        Log(L"setres: resource lookup for '%s' failed hr=0x%08X", key.c_str(), static_cast<unsigned>(e.code()));
        return ResourceLookup::Unknown;
    }
}

// Returned when the key was checked and refused before anything was written.
static const HRESULT kResourceNotInScope = HRESULT_FROM_WIN32(ERROR_RESOURCE_NAME_NOT_FOUND);
static const HRESULT kResourceWrongType = HRESULT_FROM_WIN32(ERROR_INVALID_DATATYPE);

// True when the resource can never be assigned to the property. A Brush property takes only a Brush or a Color
// (WinUI builds a SolidColorBrush from a Color). Otherwise only a Style, template or Brush paired with a different
// well-known type is refused; value types such as Double and Thickness are left to the runtime, which converts some
// of them. Refusing up front matters: a refused ResolveResource can leave the element resolving later
// ThemeResources in the wrong theme.
static bool ResourceTypeKnownMismatch(const std::wstring& resourceType, bool resourceIsBrush, const std::wstring& propType)
{
    if (resourceType.empty() && !resourceIsBrush) return false;
    const auto family = [](const std::wstring& type) {
        const std::wstring s = DevToolsRead_ShortTypeName(type);
        return s.size() >= 5 && s.compare(s.size() - 5, 5, L"Brush") == 0 ? std::wstring(L"Brush") : s;
    };
    const std::wstring a = resourceIsBrush ? std::wstring(L"Brush") : family(resourceType), b = family(propType);
    if (b == L"Brush") return a != L"Brush" && a != L"Color";
    // WinUI accepts a FontFamily resource on a number property and stores a meaningless tiny value, so FontFamily is
    // refused like an object type. A String on a FontFamily property is still left to the runtime.
    if (a == L"String" && b == L"FontFamily") return false;
    static const std::set<std::wstring> objects{ L"Brush", L"Style", L"DataTemplate", L"ControlTemplate",
        L"ItemsPanelTemplate", L"FontFamily" };
    static const std::set<std::wstring> known{ L"Brush", L"Style", L"DataTemplate", L"ControlTemplate",
        L"ItemsPanelTemplate", L"Double", L"Thickness", L"Color", L"CornerRadius", L"Boolean", L"FontWeight",
        L"GridLength", L"FontFamily", L"String" };
    return a != b && known.count(a) && known.count(b) && (objects.count(a) || objects.count(b));
}

// Assign {ThemeResource key} or {StaticResource key} to a property. UI thread. A key that is not in the element's
// scope is refused before anything is written, because a failed lookup can clear the property. If the runtime still
// rejects the assignment, the previous value is put back, as SetLiteral does.
static HRESULT AssignResource(InstanceHandle h, const std::wstring& prop, const std::wstring& key, bool asTheme,
                              std::wstring* error = nullptr)
{
    if (!WindowElementCurrent_ui(h)) return E_ACCESSDENIED;
    if (RefuseSecretWrite(prop, error)) return E_ACCESSDENIED;
#ifdef WINAPP_DEVTOOLS_NATIVE_RUNTIME_TESTS
    if (g_testResourceAssignment) return g_testResourceAssignment(h, prop, key, asTheme, error);
#endif
    std::wstring propType;
    const unsigned int idx = FindPropIndex(h, prop, &propType);
    if (idx == 0xFFFFFFFF) { Log(L"setres: '%s' not found on %llu", prop.c_str(), h); return E_INVALIDARG; }
    const std::wstring markup = std::wstring(asTheme ? L"{ThemeResource " : L"{StaticResource ") + key + L"}";
    std::wstring valueType;
    bool valueIsBrush = false;
    const ResourceLookup lookup = FindResourceInScope_ui(h, key, &valueType, &valueIsBrush);
    Log(L"setres: '%s' <- %s lookup=%d type='%s'", prop.c_str(), markup.c_str(), static_cast<int>(lookup), valueType.c_str());
    if (lookup == ResourceLookup::NotFound) {
        if (error) *error = L"resource-not-found|Resource '" + key + L"' was not found in this element's resources, "
                            L"its parents' resources, or the app's resources. " + prop + L" was not changed.";
        return kResourceNotInScope;
    }
    if (lookup == ResourceLookup::Found && ResourceTypeKnownMismatch(valueType, valueIsBrush, propType)) {
        if (error) *error = L"property-write-failed|Resource '" + key + L"' is a " + DevToolsRead_ShortTypeName(valueType) +
                            L", which can't be assigned to " + prop + L". " + prop + L" was not changed.";
        return kResourceWrongType;
    }
    const PriorLocalValue prior = ReadPriorLocalValue(h, idx, prop);
    const HRESULT hr = ResolveResourceApply(h, prop, key, asTheme);
    if (FAILED(hr)) {
        ClearOriginatedError();
        RestorePriorLocalValue(h, idx, prior);
        ClearOriginatedError();
        if (error) {
            wchar_t hex[16]{};
            swprintf_s(hex, L"0x%08X", static_cast<unsigned int>(hr));
            const std::wstring kept = prior.restorable ? L" The previous value was kept." : L"";
            if (hr == HRESULT_FROM_WIN32(ERROR_NOT_FOUND) && lookup == ResourceLookup::Found)
                // The key exists, so the runtime refused it because its type doesn't fit the property.
                *error = L"property-write-failed|Resource '" + key + L"'" +
                         (valueType.empty() ? std::wstring() : L" is a " + DevToolsRead_ShortTypeName(valueType) + L", which") +
                         L" can't be assigned to " + prop + L"." + kept;
            else if (hr == HRESULT_FROM_WIN32(ERROR_NOT_FOUND))
                *error = L"resource-not-found|Resource '" + key + L"' could not be resolved for " + prop + L"." + kept;
            else
                *error = L"property-write-failed|Couldn't set " + prop + L" to " + markup +
                         (valueType.empty() ? std::wstring() : L" (the resource is a " + DevToolsRead_ShortTypeName(valueType) + L")") +
                         L" (" + hex + L")." + kept;
        }
        return hr;
    }
    if (TryAcquireSRWLockShared(&g_censusLock)) {
        const unsigned long long wire = PackWire_nolock(h);
        ReleaseSRWLockShared(&g_censusLock);
        DevToolsBindingRow_NoteLiveResourceWrite(wire, prop, asTheme, key);
        std::vector<DevToolsReadProp> written;
        const std::set<std::wstring> only{ prop };
        ReadCuratedProps(h, &written, nullptr, nullptr, &only, nullptr, nullptr);
    }
    return S_OK;
}
