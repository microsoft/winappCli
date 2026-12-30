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
static unsigned int FindPropIndex(InstanceHandle h, const std::wstring& prop, std::wstring* declaredType = nullptr)
{
    unsigned int idx = 0xFFFFFFFF, sc = 0, pc = 0;
    PropertyChainSource* s = nullptr; PropertyChainValue* v = nullptr;
    if (g_vts3 && SUCCEEDED(ReadPropChain(h, &sc, &s, &pc, &v)) && v)
        for (unsigned int i = 0; i < pc; i++)
            if (v[i].PropertyName && prop == v[i].PropertyName) {
                idx = v[i].Index;
                if (declaredType) *declaredType = v[i].Type ? v[i].Type : L"";
                break;
            }
    FreePropChain(sc, s, pc, v);
    return idx;
}
// Defined in DevToolsTap.PropertyRead.inc; reads also identify the resource a rejected write must preserve.
static HRESULT ReadCuratedProps(InstanceHandle h, std::vector<DevToolsReadProp>* out, std::wstring* outAuthoredState,
                                std::wstring* outAuthoredXaml, const std::set<std::wstring>* projection,
                                size_t* retrievedRows,
                                std::map<std::wstring, std::pair<unsigned int, std::wstring>>* outIndices = nullptr);
static HRESULT ReadInspectableValue(IInspectable* value, const std::wstring& name,
    const std::wstring& declaredType, std::wstring* out, std::wstring* effectiveType);

// A rejected write can still leave the new value stored: TitleBar.Content = "x" fails with E_NOINTERFACE yet keeps
// "x", and the TitleBar then fail-fasts the app the next time the window is activated. So every write remembers
// the property's local value first and puts it back when the setter fails.
struct PriorLocalValue
{
    bool had = false;            // a local value was set
    bool restorable = true;      // false for a binding, which cannot be re-created from the chain
    bool resourceRestorable = false; // the original reference is known, or there is no local reference to lose
    InstanceHandle object = 0;   // an object value, by diagnostics handle
    winrt::com_ptr<IInspectable> objectRef; // keeps the object alive: a failed resource write can release it
    std::wstring type, value;    // a literal value
    std::wstring owner;          // the property's declaring type, for the message
    std::wstring prop;           // the property, for re-applying a resource
    std::wstring themeResourceKey; // restoring a ThemeResource's resolved object would stop theme updates
    bool liveThemeResource = false;
};

static HRESULT ResolveResourceApply(InstanceHandle h, const std::wstring& prop, const std::wstring& resourceName, bool asTheme,
    const winrt::Windows::Foundation::IInspectable* expected = nullptr);
enum class ResourceLookup { Found, NotFound, Unknown };
static ResourceLookup FindResourceInScope_ui(InstanceHandle h, const std::wstring& key, std::wstring* valueType,
    winrt::Windows::Foundation::IInspectable* value);
static bool ResourceAssignmentMatches(InstanceHandle h, unsigned int idx, const std::wstring& prop,
    const std::wstring& declaredType, const winrt::Windows::Foundation::IInspectable& expected);
static bool IsParsableValueType(const std::wstring& declaredType);

static PriorLocalValue ReadPriorLocalValue(InstanceHandle h, unsigned int idx, const std::wstring& prop)
{
    PriorLocalValue prior;
    prior.prop = prop;
    std::wstring declaredType;
    unsigned int sc = 0, pc = 0;
    PropertyChainSource* s = nullptr; PropertyChainValue* v = nullptr;
    if (g_vts3 && SUCCEEDED(ReadPropChain(h, &sc, &s, &pc, &v)) && v) {
        for (unsigned int i = 0; i < pc; i++) {
            if (v[i].Index != idx) continue;
            if (declaredType.empty() && v[i].Type) declaredType = v[i].Type;
            if (prior.owner.empty() && v[i].DeclaringType) prior.owner = v[i].DeclaringType;
            const unsigned int si = v[i].PropertyChainIndex;
            if (!s || si >= sc) continue;
            prior.resourceRestorable = true;
            if (s[si].Source != 4 /*Local*/) continue;
            prior.had = true;
            if (v[i].MetadataBits & 0x10 /*binding*/) prior.restorable = false;
            else if (v[i].MetadataBits & 0x1 /*object handle*/) prior.object = v[i].Value ? _wcstoui64(v[i].Value, nullptr, 10) : 0;
            else {
                prior.type = v[i].ValueType ? v[i].ValueType : L"";
                prior.value = v[i].Value ? v[i].Value : L"";
                if (prior.value.empty() && IsParsableValueType(declaredType)) {
                    // Some structs have no chain text. Keep the exact boxed local value, not its display string.
                    prior.restorable = !v[i].Overridden && g_diag &&
                        SUCCEEDED(g_vts3->GetProperty(h, idx, &prior.object)) && prior.object &&
                        SUCCEEDED(g_diag->GetIInspectableFromHandle(prior.object, prior.objectRef.put())) && prior.objectRef;
                    if (!prior.restorable)
                        Log(L"setres: cannot capture the local value of '%s' for rollback", prop.c_str());
                }
            }
        }
    }
    FreePropChain(sc, s, pc, v);
    if (prior.had) prior.resourceRestorable = false;
    if (prior.object && !prior.objectRef && g_diag) g_diag->GetIInspectableFromHandle(prior.object, prior.objectRef.put());
    if (prior.had && prior.restorable) {
        std::vector<DevToolsReadProp> rows;
        if (SUCCEEDED(ReadCuratedProps(h, &rows, nullptr, nullptr, nullptr, nullptr))) {
            for (const auto& row : rows) {
                if (row.name != prop) continue;
                if (row.source == kDevToolsReadLiveEditSource && row.liveResourceKind == L"themeResource") {
                    prior.themeResourceKey = row.liveResourceKey;
                    prior.liveThemeResource = true;
                }
                prior.resourceRestorable = row.source == kDevToolsReadLiveEditSource ||
                    (row.source == L"Local" && (row.authoredKind.empty() || row.authoredKind == L"literal"));
                if (row.source == L"Local" && !row.authoredKey.empty() &&
                    (row.authoredKind == L"themeResource" || row.authoredKind == L"staticResource")) {
                    winrt::Windows::Foundation::IInspectable expected{nullptr};
                    // Authored XAML is history: the app may have replaced its resource with another local value.
                    prior.resourceRestorable =
                        FindResourceInScope_ui(h, row.authoredKey, nullptr, &expected) == ResourceLookup::Found &&
                        ResourceAssignmentMatches(h, idx, prop, declaredType, expected);
                    if (prior.resourceRestorable && row.authoredKind == L"themeResource")
                        prior.themeResourceKey = row.authoredKey;
                }
                break;
            }
        }
    }
    return prior;
}

static HRESULT RestorePriorLocalValue(InstanceHandle h, unsigned int idx, const PriorLocalValue& prior)
{
    if (!prior.restorable) return kResourceWriteUnsafe;
    if (!WindowElementCurrent_ui(h)) return E_ACCESSDENIED;
    HRESULT hr = prior.themeResourceKey.empty() ? E_FAIL
                                                : ResolveResourceApply(h, prior.prop, prior.themeResourceKey, true);
    if (hr == kResourceWriteUnconfirmed) return hr;
    const bool resourceRestored = SUCCEEDED(hr);
    if (SUCCEEDED(hr)) {
        if (prior.liveThemeResource) {
            // Color resources create a new brush on re-application. Confirm its new handle before the next read.
            AcquireSRWLockShared(&g_censusLock);
            const auto wire = PackWire_nolock(h);
            ReleaseSRWLockShared(&g_censusLock);
            DevToolsBindingRow_NoteLiveResourceWrite(wire, prior.prop, true, prior.themeResourceKey);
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
    if (resourceRestored && prior.liveThemeResource) {
        std::vector<DevToolsReadProp> written;
        const std::set<std::wstring> only{prior.prop};
        ReadCuratedProps(h, &written, nullptr, nullptr, &only, nullptr, nullptr);
    }
    return !prior.themeResourceKey.empty() && !resourceRestored && SUCCEEDED(hr) ? kResourceWriteUnsafe : hr;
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
        const HRESULT restored = RestorePriorLocalValue(h, idx, prior);
        ClearOriginatedError();
        if (error) {
            wchar_t hex[16]{};
            swprintf_s(hex, L"0x%08X", static_cast<unsigned int>(hr));
            const std::wstring owner = prior.owner.empty() ? std::wstring(L"The element") : DevToolsRead_ShortTypeName(prior.owner);
            *error = L"property-write-failed|Couldn't set " + prop + L": " + owner + L" rejected '" + value + L"'" +
                     (type.empty() ? std::wstring() : L" (" + DevToolsRead_ShortTypeName(type) + L")") +
                     (SUCCEEDED(restored) ? L". The previous value was kept (" :
                      L". The previous value could not be restored; read the current property before trying again (") + hex + L")";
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
        DevToolsBindingRow_ForgetLiveBinding(wire, prop);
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

// Looks a resource key up the way XAML does for one element: the element's and each ancestor's Resources, then the
// app's, then framework resources. Each dictionary is checked directly, then its active theme dictionary, then
// its merged dictionaries, last first. Unknown means the expected value cannot be verified.
#ifdef WINAPP_DEVTOOLS_NATIVE_RUNTIME_TESTS
static std::function<winrt::Windows::Foundation::IInspectable(InstanceHandle, const std::wstring&)> g_testResourceLookup;
#endif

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
    // HasKey/Lookup can use the application's theme even when this element uses another theme.
    const auto requested = winrt::unbox_value<winrt::hstring>(key);
    for (const auto& entry : dictionary) {
        const auto name = entry.Key().try_as<winrt::Windows::Foundation::IReference<winrt::hstring>>();
        if (name && name.Value() == requested) { found = entry.Value(); return true; }
    }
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
    winrt::Windows::Foundation::IInspectable* value = nullptr)
{
    if (!g_diag) return ResourceLookup::Unknown;
    try {
#ifdef WINAPP_DEVTOOLS_NATIVE_RUNTIME_TESTS
        if (g_testResourceLookup) {
            const auto found = g_testResourceLookup(h, key);
            if (value) *value = found;
            if (valueType && found) {
                std::wstring type(winrt::get_class_name(found));
                const std::wstring boxed = L"Windows.Foundation.IReference`1<";
                if (type.starts_with(boxed) && type.back() == L'>') type = type.substr(boxed.size(), type.size() - boxed.size() - 1);
                *valueType = type;
            }
            return found ? ResourceLookup::Found : ResourceLookup::NotFound;
        }
#endif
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
        if (!hit && !probe.partial && !key.empty()) {
            // Core keys are identifiers. Scoped keys were searched verbatim; never parse arbitrary key text as markup.
            const bool frameworkKey = std::all_of(key.begin(), key.end(), [](wchar_t c) {
                return (c >= L'A' && c <= L'Z') || (c >= L'a' && c <= L'z') ||
                       (c >= L'0' && c <= L'9') || c == L'_' || c == L'.' || c == L'-';
            });
            if (frameworkKey) {
                // Dictionary Lookup uses the app's theme. An unattached element resolves core resources for this
                // target's theme without changing the app or target; Tag retains any boxed resource value.
                const auto targetTheme = fe ? fe.ActualTheme() :
                    DevToolsX::Application::Current() &&
                    DevToolsX::Application::Current().RequestedTheme() == DevToolsX::ApplicationTheme::Dark
                        ? DevToolsX::ElementTheme::Dark : DevToolsX::ElementTheme::Light;
                const std::wstring markup = L"<Border xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\""
                    L" RequestedTheme=\"" + std::wstring(targetTheme == DevToolsX::ElementTheme::Dark ? L"Dark" : L"Light") +
                    L"\" Tag=\"{ThemeResource " + key + L"}\"/>";
                try {
                    found = DevToolsXMk::XamlReader::Load(markup).as<DevToolsXC::Border>().Tag();
                    hit = true;
                } catch (const winrt::hresult_error& error) {
                    Log(L"setres: framework lookup for '%s' failed hr=0x%08X",
                        key.c_str(), static_cast<unsigned>(error.code()));
                    ClearOriginatedError();
                    constexpr HRESULT xamlParseFailed = static_cast<HRESULT>(0x802B000A);
                    if (error.code() != xamlParseFailed) probe.partial = true;
                }
            } else {
                Log(L"setres: framework lookup skipped for non-identifier key '%s'", key.c_str());
            }
        }
        if (hit) {
            if (value) *value = found;
            if (valueType && found) {
                std::wstring type(winrt::get_class_name(found));
                const std::wstring boxed = L"Windows.Foundation.IReference`1<";
                if (type.starts_with(boxed) && type.back() == L'>') type = type.substr(boxed.size(), type.size() - boxed.size() - 1);
                *valueType = type;
            }
            return ResourceLookup::Found;
        }
        return probe.partial ? ResourceLookup::Unknown : ResourceLookup::NotFound;
    } catch (const winrt::hresult_error& e) {
        Log(L"setres: resource lookup for '%s' failed hr=0x%08X", key.c_str(), static_cast<unsigned>(e.code()));
        return ResourceLookup::Unknown;
    }
}

static bool ResourceAssignmentMatches(InstanceHandle h, unsigned int idx, const std::wstring& prop,
    const std::wstring& declaredType, const winrt::Windows::Foundation::IInspectable& expected)
{
    namespace WF = winrt::Windows::Foundation;
    try {
        InstanceHandle handle = 0;
        HRESULT hr = g_vts3->GetProperty(h, idx, &handle);
        winrt::com_ptr<IInspectable> raw;
        if (SUCCEEDED(hr) && handle) hr = g_diag->GetIInspectableFromHandle(handle, raw.put());
        if (FAILED(hr) || (handle && !raw)) {
            Log(L"setres: '%s' readback failed hr=0x%08X", prop.c_str(), FAILED(hr) ? hr : E_UNEXPECTED);
            return false;
        }
        WF::IInspectable actual{nullptr};
        if (raw) winrt::copy_from_abi(actual, raw.get());
        if (!expected || !actual) return !expected && !actual;
        if (expected.as<IUnknown>().get() == actual.as<IUnknown>().get()) return true;
        // A different shared object is not the resource, even if its displayed color matches.
        if (expected.try_as<DevToolsX::DependencyObject>()) return false;

        bool comparable = false;
        auto same = [&]<typename T>() {
            const auto right = actual.try_as<WF::IReference<T>>();
            if (!right) return false;
            comparable = true;
            auto left = expected.try_as<WF::IReference<T>>();
            if (!left) {
                auto type = winrt::xaml_typename<T>();
                if (DevToolsRead_ShortTypeName(declaredType) != type.Name)
                    type = {winrt::hstring(declaredType), winrt::Windows::UI::Xaml::Interop::TypeKind::Metadata};
                left = DevToolsXMk::XamlBindingHelper::ConvertValue(type, expected).try_as<WF::IReference<T>>();
            }
            if (!left) return false;
            const auto a = left.Value(), b = right.Value();
            if constexpr (std::is_floating_point_v<T>) return a == b || (a != a && b != b);
            else return a == b;
        };
        // Compare boxed values, not the rounded text shown in the property grid.
        const bool matched = same.operator()<bool>() || same.operator()<uint8_t>() ||
            same.operator()<int16_t>() || same.operator()<uint16_t>() || same.operator()<int32_t>() ||
            same.operator()<uint32_t>() || same.operator()<int64_t>() || same.operator()<uint64_t>() ||
            same.operator()<float>() || same.operator()<double>() || same.operator()<char16_t>() ||
            same.operator()<winrt::hstring>() || same.operator()<winrt::guid>() ||
            same.operator()<WF::DateTime>() || same.operator()<WF::TimeSpan>() ||
            same.operator()<WF::Point>() || same.operator()<WF::Size>() || same.operator()<WF::Rect>() ||
            same.operator()<WF::Numerics::float2>() || same.operator()<WF::Numerics::float3>() ||
            same.operator()<WF::Numerics::float4>() || same.operator()<WF::Numerics::float3x2>() ||
            same.operator()<WF::Numerics::float4x4>() ||
            same.operator()<DevToolsX::Thickness>() || same.operator()<DevToolsX::CornerRadius>() ||
            same.operator()<DevToolsX::GridLength>() || same.operator()<DevToolsX::Duration>() ||
            same.operator()<winrt::Windows::UI::Color>() || same.operator()<winrt::Windows::UI::Text::FontWeight>();
        if (comparable) return matched;

        if (const auto brush = actual.try_as<DevToolsXM::SolidColorBrush>()) {
            if (const auto color = expected.try_as<WF::IReference<winrt::Windows::UI::Color>>())
                return color.Value() == brush.Color() && brush.Opacity() == 1;
            const auto converted = DevToolsXMk::XamlBindingHelper::ConvertValue(
                winrt::xaml_typename<DevToolsXM::Brush>(), expected).try_as<DevToolsXM::SolidColorBrush>();
            return converted && converted.Color() == brush.Color() && converted.Opacity() == brush.Opacity();
        }
        if (const auto family = actual.try_as<DevToolsXM::FontFamily>()) {
            const auto converted = DevToolsXMk::XamlBindingHelper::ConvertValue(
                winrt::xaml_typename<DevToolsXM::FontFamily>(), expected).try_as<DevToolsXM::FontFamily>();
            return converted && converted.Source() == family.Source();
        }
        const auto converted = DevToolsXMk::XamlBindingHelper::ConvertValue(
            {winrt::hstring(declaredType), winrt::Windows::UI::Xaml::Interop::TypeKind::Metadata}, expected);
        std::wstring a, b;
        return converted && ReadInspectableValue(static_cast<IInspectable*>(winrt::get_abi(converted)),
                   prop, declaredType, &a, nullptr) == S_OK &&
               ReadInspectableValue(raw.get(), prop, declaredType, &b, nullptr) == S_OK && a == b;
    } catch (const winrt::hresult_error& e) {
        Log(L"setres: '%s' resource confirmation failed hr=0x%08X", prop.c_str(), static_cast<unsigned>(e.code()));
        ClearOriginatedError();
        return false;
    }
}

// Capture the resource before invoking the setter: the app can replace the property synchronously.
static HRESULT ResolveResourceApply(InstanceHandle h, const std::wstring& prop, const std::wstring& resourceName, bool asTheme,
    const winrt::Windows::Foundation::IInspectable* expected)
{
    if (RefuseSecretWrite(prop, nullptr)) return E_ACCESSDENIED;
    std::wstring declaredType;
    const unsigned int idx = FindPropIndex(h, prop, &declaredType);
    if (idx == 0xFFFFFFFF) { Log(L"resolveres: '%s' not found on %llu", prop.c_str(), h); return E_INVALIDARG; }
    if (!g_vts3) return E_NOINTERFACE;
    winrt::Windows::Foundation::IInspectable resource{nullptr};
    if (!expected) {
        const auto lookup = FindResourceInScope_ui(h, resourceName, nullptr, &resource);
        if (lookup != ResourceLookup::Found)
            return lookup == ResourceLookup::NotFound ? kResourceNotInScope : kResourceLookupFailed;
        expected = &resource;
    }
    const DevToolsResourceError before = ResourceErrorSnapshot();
    const HRESULT hr = g_vts3->ResolveResource(h, resourceName.c_str(), asTheme ? ResourceTypeTheme : ResourceTypeStatic, idx);
    const DevToolsResourceError after = ResourceErrorSnapshot();
    Log(L"resolveres: '%s' <- %s (theme=%d) idx=%u hr=0x%08X errseq %llu->%llu", prop.c_str(), resourceName.c_str(),
        asTheme ? 1 : 0, idx, hr, before.seq, after.seq);
    if (SUCCEEDED(hr) && after.seq != before.seq) return HRESULT_FROM_WIN32(ERROR_NOT_FOUND);
    if (SUCCEEDED(hr) && !ResourceAssignmentMatches(h, idx, prop, declaredType, *expected)) {
        Log(L"resolveres: '%s' <- %s was not retained", prop.c_str(), resourceName.c_str());
        return kResourceWriteUnconfirmed;
    }
    return hr;
}

static const HRESULT kResourceWrongType = HRESULT_FROM_WIN32(ERROR_INVALID_DATATYPE);

// Refuse known incompatible objects before ResolveResource, which can disturb later theme resolution on failure.
static bool ResourceTypeKnownMismatch(const std::wstring& resourceType, bool resourceIsBrush, const std::wstring& propType)
{
    if (resourceType.empty() && !resourceIsBrush) return false;
    const auto family = [](const std::wstring& type) {
        const std::wstring s = DevToolsRead_ShortTypeName(type);
        return s.size() >= 5 && s.compare(s.size() - 5, 5, L"Brush") == 0 ? std::wstring(L"Brush") : s;
    };
    const std::wstring a = resourceIsBrush ? std::wstring(L"Brush") : family(resourceType), b = family(propType);
    if (b == L"Brush") return a != L"Brush" && a != L"Color";
    // WinUI accepts a FontFamily on a number property but stores a meaningless tiny value.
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
                              std::wstring* error = nullptr, bool force = false)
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
    winrt::Windows::Foundation::IInspectable expected{nullptr};
    const ResourceLookup lookup = FindResourceInScope_ui(h, key, &valueType, &expected);
    Log(L"setres: '%s' <- %s lookup=%d type='%s'", prop.c_str(), markup.c_str(), static_cast<int>(lookup), valueType.c_str());
    if (lookup == ResourceLookup::NotFound) {
        if (error) *error = L"resource-not-found|Resource '" + key + L"' was not found in this element's resources, "
                            L"its parents' resources, or the app's resources. " + prop + L" was not changed.";
        return kResourceNotInScope;
    }
    if (lookup == ResourceLookup::Unknown) {
        if (error) *error = L"property-write-failed|DevTools could not read resource '" + key +
            L"' to verify the assignment. " + prop + L" was not changed.";
        return kResourceLookupFailed;
    }
    const bool valueIsBrush = expected && static_cast<bool>(expected.try_as<DevToolsXM::Brush>());
    if (ResourceTypeKnownMismatch(valueType, valueIsBrush, propType)) {
        if (error) *error = L"property-write-failed|Resource '" + key + L"' is a " + DevToolsRead_ShortTypeName(valueType) +
                            L", which can't be assigned to " + prop + L". " + prop + L" was not changed.";
        return kResourceWrongType;
    }
    const PriorLocalValue prior = ReadPriorLocalValue(h, idx, prop);
    if (!prior.resourceRestorable && !force) {
        if (error) *error = L"unsafe-resource-write|DevTools cannot safely restore " + prop +
            L" if the resource assignment fails. " + prop + L" was not changed. Use --force to allow the "
            L"assignment anyway; a failed write may lose its binding or theme updates.";
        Log(L"setres: refused '%s' <- %s because its previous reference cannot be restored", prop.c_str(), markup.c_str());
        return kResourceWriteUnsafe;
    }
    const HRESULT hr = ResolveResourceApply(h, prop, key, asTheme, &expected);
    if (hr == kResourceWriteUnconfirmed) {
        if (error) *error = L"property-write-failed|DevTools could not confirm " + markup + L" on " + prop +
            L". The app may have replaced the value. Read the current property before trying again.";
        return hr;
    }
    if (FAILED(hr)) {
        ClearOriginatedError();
        const HRESULT restored = RestorePriorLocalValue(h, idx, prior);
        ClearOriginatedError();
        if (error) {
            wchar_t hex[16]{};
            swprintf_s(hex, L"0x%08X", static_cast<unsigned int>(hr));
            const std::wstring kept = prior.resourceRestorable && SUCCEEDED(restored) ? L" The previous value was kept."
                : L" The previous reference could not be preserved; its binding or theme updates may be lost. "
                  L"Read the current property before trying again.";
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
