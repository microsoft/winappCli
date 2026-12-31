// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

#include <windows.h>
#include <roapi.h>
#include <roerrorapi.h>
#include <objidl.h>
#include "../native/WinApp.DevTools.Native/DevToolsProjected.h"
#include <winrt/Windows.Foundation.Numerics.h>
#include <winrt/Windows.UI.Xaml.Controls.h>
static HRESULT ObserveInputText(void*, HSTRING*);
static HRESULT ObserveContent(void*, IInspectable**);
static HRESULT ObservePlaceholder(void*, HSTRING*);
#define DevToolsGetTextBoxText ObserveInputText
#define DevToolsGetTextBlockText ObserveInputText
#define DevToolsGetContentControlContent ObserveContent
#define DevToolsGetTextBoxHeader ObserveContent
#define DevToolsGetPlaceholderText ObservePlaceholder
static HRESULT ObserveBindingAgile(AgileReferenceOptions, REFIID, IUnknown*, IAgileReference**);
#define RoGetAgileReference ObserveBindingAgile
#include "../native/WinApp.DevTools.Native/DevToolsSurface.h"
// Which XAML root and window each element is in, when a test says so.
struct FixtureSurface { unsigned long long key = 0; HWND window = nullptr; bool uiElement = true; };
static const std::map<InstanceHandle, FixtureSurface>* g_fixtureSurfaces = nullptr;
static unsigned g_fixtureResolves = 0, g_fixtureKeyReads = 0;
static DWORD g_fixtureKeyDelay = 0;
static bool FixtureSurfaceResolve(IXamlDiagnostics*, InstanceHandle, DevToolsSurface*);
static bool FixtureSurfaceRootKey(IXamlDiagnostics*, InstanceHandle, unsigned long long*, bool*);
#define DevToolsSurface_Resolve FixtureSurfaceResolve
#define DevToolsSurface_RootKey FixtureSurfaceRootKey
#define WINAPP_DEVTOOLS_NATIVE_RUNTIME_TESTS
// Lets a test act as if the inspector window were open.
#define DevToolsWindow_IsOpen TestWindowIsOpen
#include "../native/WinApp.DevTools.Native/DevToolsTap.cpp"
#undef DevToolsWindow_IsOpen
bool DevToolsWindow_IsOpen();
static bool g_testWindowOpen = false;
bool TestWindowIsOpen() { return g_testWindowOpen || DevToolsWindow_IsOpen(); }
#include "../native/WinApp.DevTools.Native/DevToolsContentHash.h"
#include "../native/WinApp.DevTools.Native/DevToolsSettings.h"
#undef RoGetAgileReference
#undef DevToolsSurface_Resolve
#undef DevToolsSurface_RootKey
static bool FixtureSurfaceResolve(IXamlDiagnostics* diag, InstanceHandle element, DevToolsSurface* out)
{
    if (!g_fixtureSurfaces) return DevToolsSurface_Resolve(diag, element, out);
    ++g_fixtureResolves;
    const auto found = g_fixtureSurfaces->find(element);
    if (found == g_fixtureSurfaces->end() || !found->second.key) return false;
    *out = DevToolsSurface{};
    out->rootHandle = element; out->xamlRootKey = found->second.key; out->hostHwnd = found->second.window;
    return true;
}
static bool FixtureSurfaceRootKey(IXamlDiagnostics* diag, InstanceHandle element, unsigned long long* key, bool* uiElement)
{
    if (!g_fixtureSurfaces) return DevToolsSurface_RootKey(diag, element, key, uiElement);
    ++g_fixtureKeyReads;
    if (const DWORD delay = std::exchange(g_fixtureKeyDelay, 0)) Sleep(delay);
    const auto found = g_fixtureSurfaces->find(element);
    if (found == g_fixtureSurfaces->end()) return false;
    *key = found->second.key; *uiElement = found->second.uiElement;
    return true;
}
#undef DevToolsGetTextBoxText
#undef DevToolsGetTextBlockText
#undef DevToolsGetContentControlContent
#undef DevToolsGetTextBoxHeader
#undef DevToolsGetPlaceholderText
#include <condition_variable>
#include <future>
#include <iomanip>
#include <sstream>

void CommentFixtureOpen(unsigned long long raw);
void CommentFixtureResolveWriter(const wchar_t* exe, int exitCode);
std::wstring CommentFixtureLaunch(DWORD pid, const wchar_t* exe, const wchar_t* source,
    const std::wstring& token, const std::wstring& text, bool local, unsigned* spawns);

struct InputTextBox : IInspectable {
    ULONG refs = 1;
    std::wstring text;
    std::wstring placeholder;
    HRESULT readResult = S_OK;
    bool canRead = true;
    bool textBlock = false;
    bool contentControl = false;
    winrt::Windows::Foundation::IInspectable content{nullptr};
    unsigned reads = 0;
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** value) override {
        *value = nullptr;
        if (iid != IID_IUnknown && iid != __uuidof(IInspectable) &&
            !(contentControl && iid == DevToolsIid<DevToolsXC::IContentControl>()) &&
            (iid != (textBlock ? DevToolsIid<DevToolsXC::ITextBlock>() : DevToolsIid<DevToolsXC::ITextBox>()) || !canRead)) return E_NOINTERFACE;
        *value = static_cast<IInspectable*>(this); AddRef(); return S_OK;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return ++refs; }
    ULONG STDMETHODCALLTYPE Release() override { return --refs; }
    HRESULT STDMETHODCALLTYPE GetIids(ULONG* count, IID** ids) override { *count=0; *ids=nullptr; return S_OK; }
    HRESULT STDMETHODCALLTYPE GetRuntimeClassName(HSTRING* value) override { *value=nullptr; return S_OK; }
    HRESULT STDMETHODCALLTYPE GetTrustLevel(TrustLevel* value) override { *value=BaseTrust; return S_OK; }
};
static HRESULT ObserveContent(void* input, IInspectable** value)
{
    auto* box = static_cast<InputTextBox*>(input);
    *value = nullptr;
    if (box->content) box->content.as<IInspectable>().copy_to(value);
    return S_OK;
}
static HRESULT ObserveInputText(void* input, HSTRING* value)
{
    auto* box = static_cast<InputTextBox*>(input);
    ++box->reads;
    *value = nullptr;
    if (FAILED(box->readResult)) return box->readResult;
    return WindowsCreateString(box->text.data(), static_cast<UINT32>(box->text.size()), value);
}
static HRESULT ObservePlaceholder(void* input, HSTRING* value)
{
    const auto* box = static_cast<InputTextBox*>(input);
    return WindowsCreateString(box->placeholder.data(), static_cast<UINT32>(box->placeholder.size()), value);
}

static bool g_observeAgileRelease = false;
static HRESULT g_releaseApartment = E_UNEXPECTED;
static APTTYPE g_releaseType = APTTYPE_CURRENT;
static DWORD g_releaseThread = 0;
static unsigned g_observedReleases = 0;

struct ObservedAgile : IAgileReference {
    IAgileReference* inner;
    std::atomic<ULONG> refs{1};
    explicit ObservedAgile(IAgileReference* value) : inner(value) {}
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** value) override {
        if (iid != IID_IUnknown && iid != __uuidof(IAgileReference)) return inner->QueryInterface(iid,value);
        *value=this; AddRef(); return S_OK;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return ++refs; }
    ULONG STDMETHODCALLTYPE Release() override {
        const ULONG remaining=--refs;
        if (!remaining) {
            APTTYPEQUALIFIER qualifier;
            g_releaseApartment=CoGetApartmentType(&g_releaseType,&qualifier);
            g_releaseThread=GetCurrentThreadId();
            ++g_observedReleases;
            // Observe the bad context safely; do not release the real COM owner uninitialized in the red control.
            const bool repair=g_releaseApartment==CO_E_NOTINITIALIZED;
            const HRESULT initialized=repair?CoInitializeEx(nullptr,COINIT_MULTITHREADED):S_FALSE;
            inner->Release();
            if (repair && SUCCEEDED(initialized)) CoUninitialize();
            delete this;
        }
        return remaining;
    }
    HRESULT STDMETHODCALLTYPE Resolve(REFIID iid, void** value) override { return inner->Resolve(iid,value); }
};

static HRESULT ObserveBindingAgile(AgileReferenceOptions options, REFIID iid, IUnknown* object, IAgileReference** value)
{
    HRESULT hr=::RoGetAgileReference(options,iid,object,value);
    if (SUCCEEDED(hr) && g_observeAgileRelease) *value=new ObservedAgile(*value);
    return hr;
}

static std::mutex g_heldMutex;
static std::condition_variable g_heldReady;
static IUnknown* g_heldHandler = nullptr;
static InstanceHandle g_mutatedHandle = 0;
static std::wstring g_mutatedProperty, g_mutatedType, g_mutatedValue;
static bool g_wasClear = false;

static HRESULT HoldEnqueue(void*, IUnknown* handler, bool* enqueued)
{
    handler->AddRef();
    { std::lock_guard<std::mutex> lock(g_heldMutex); g_heldHandler = handler; }
    *enqueued = true;
    g_heldReady.notify_one();
    return S_OK;
}

static HRESULT ObserveMutation(InstanceHandle handle, const std::wstring& property,
    const std::wstring& type, const std::wstring& value, bool clear)
{
    g_mutatedHandle = handle;
    g_mutatedProperty = property;
    g_mutatedType = type;
    g_mutatedValue = value;
    g_wasClear = clear;
    return S_OK;
}

static std::wstring PushCommentSnapshot(long long generation, const std::wstring& commentId, int resolved = 0,
                                        const std::wstring& store = L"")
{
    const auto request = DevToolsRpcParse(L"{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"Internal.setComments\","
        L"\"params\":{\"generation\":" + std::to_wstring(generation) + L",\"resolved\":" + std::to_wstring(resolved) +
        (store.empty() ? std::wstring() : L",\"store\":\"" + DevToolsJsonEscape(store) + L"\"") +
        L",\"comments\":[{\"id\":\"" + commentId + L"\",\"text\":\"t\"}]}}");
    std::wstring reply;
    std::thread caller([&] { reply = HandleRpc(nullptr, request); });
    IUnknown* handler = nullptr;
    {
        std::unique_lock<std::mutex> lock(g_heldMutex);
        if (g_heldReady.wait_for(lock, std::chrono::seconds(3), [] { return g_heldHandler != nullptr; })) {
            handler = g_heldHandler;
            g_heldHandler = nullptr;
        }
    }
    if (handler) {
        IDispatcherQueueHandler* callback = nullptr;
        if (SUCCEEDED(handler->QueryInterface(IID_PPV_ARGS(&callback)))) { callback->Invoke(); callback->Release(); }
        handler->Release();
    }
    caller.join();
    return reply;
}

#include "external-inspector-tests.inc"

static bool QueuedMutation(bool byName, bool clear, bool replace, bool numeric = false)
{
    g_slots.clear(); g_freeSlots.clear(); g_ihToSlot.clear(); g_byName.clear(); g_nameOf.clear();
    g_sessionNonce = 17;
    MintSlot_nolock(101);
    g_byName[L"Target"] = 101;
    g_nameOf[101] = L"Target";
    const auto wire = PackWire_nolock(101);
    g_mutatedHandle = 0;
    g_mutatedProperty.clear(); g_mutatedType.clear(); g_mutatedValue.clear();
    const std::wstring target = byName ? L"\"name\":\"Target\"" :
        numeric ? L"\"handle\":" + std::to_wstring(wire) : L"\"handle\":\"" + std::to_wstring(wire) + L"\"";
    const auto request = DevToolsRpcParse(L"{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\""
        + std::wstring(clear ? L"HotReload.clearProperty" : L"HotReload.setProperty")
        + L"\",\"params\":{" + target + L",\"prop\":\"Text\""
        + (clear ? L"" : L",\"type\":\"String\",\"value\":\"File | Edit\"") + L"}}");
    std::wstring reply;
    std::thread caller([&] { reply = HandleRpc(nullptr, request); });
    IUnknown* handler = nullptr;
    {
        std::unique_lock<std::mutex> lock(g_heldMutex);
        if (g_heldReady.wait_for(lock, std::chrono::seconds(3), [] { return g_heldHandler != nullptr; })) {
            handler = g_heldHandler;
            g_heldHandler = nullptr;
        }
    }
    if (!handler) {
        caller.join();
        std::wprintf(L"Mutation did not reach UI dispatch: %s\n", reply.c_str());
        return false;
    }
    if (replace) {
        AcquireSRWLockExclusive(&g_censusLock);
        FreeSlot_nolock(101);
        MintSlot_nolock(101);
        g_byName[L"Target"] = 101;
        ReleaseSRWLockExclusive(&g_censusLock);
    }
    IDispatcherQueueHandler* callback = nullptr;
    const HRESULT queried = handler->QueryInterface(IID_PPV_ARGS(&callback));
    if (SUCCEEDED(queried)) { callback->Invoke(); callback->Release(); }
    handler->Release();
    caller.join();
    const bool safe = replace
        ? g_mutatedHandle == 0 && reply.find(L"stale-handle") != std::wstring::npos
        : g_mutatedHandle == 101 && g_mutatedProperty == L"Text" && g_wasClear == clear
            && (clear || (g_mutatedType == L"String" && g_mutatedValue == L"File | Edit"))
            && reply.find(L"\"result\":null") != std::wstring::npos;
    std::printf("Queued mutation: name=%d clear=%d replacement=%d target=%llu passed=%d\n",
        byName, clear, replace, g_mutatedHandle, safe);
    return SUCCEEDED(queried) && safe;
}

struct BindingObserver : IInspectable {
    std::atomic<ULONG> refs{1};
    winrt::com_ptr<IUnknown> marshaler;
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** out) override {
        *out = nullptr;
        if (iid == IID_IMarshal) return marshaler->QueryInterface(iid, out);
        if (iid != IID_IUnknown && iid != __uuidof(IInspectable) && iid != __uuidof(IAgileObject))
            return E_NOINTERFACE;
        *out = static_cast<IInspectable*>(this); AddRef(); return S_OK;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return ++refs; }
    ULONG STDMETHODCALLTYPE Release() override { return --refs; }
    HRESULT STDMETHODCALLTYPE GetIids(ULONG* n, IID** v) override { *n=0; *v=nullptr; return S_OK; }
    HRESULT STDMETHODCALLTYPE GetRuntimeClassName(HSTRING* v) override { *v=nullptr; return S_OK; }
    HRESULT STDMETHODCALLTYPE GetTrustLevel(TrustLevel* v) override { *v=BaseTrust; return S_OK; }
};
struct BindingDiagnostics : IXamlDiagnostics {
    BindingObserver object;
    HANDLE entered = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    HANDLE finish = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    bool hold = false;
    bool failAcquire = false;
    unsigned calls = 0;
    ~BindingDiagnostics() { CloseHandle(entered); CloseHandle(finish); }
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID, void**) override { return E_NOINTERFACE; }
    ULONG STDMETHODCALLTYPE AddRef() override { return 1; }
    ULONG STDMETHODCALLTYPE Release() override { return 1; }
    HRESULT STDMETHODCALLTYPE GetDispatcher(IInspectable**) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE GetUiLayer(IInspectable**) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE GetApplication(IInspectable**) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE GetIInspectableFromHandle(InstanceHandle, IInspectable** value) override {
        ++calls;
        if (failAcquire) { *value=nullptr; return E_FAIL; }
        if (hold) {
            SetEvent(entered);
            if (WaitForSingleObject(finish, 15000) != WAIT_OBJECT_0) return E_ABORT;
        }
        object.AddRef(); *value=&object; return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetHandleFromIInspectable(IInspectable*, InstanceHandle*) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE HitTest(RECT, unsigned int*, InstanceHandle**) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE RegisterInstance(IInspectable*, InstanceHandle*) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE GetInitializationData(BSTR*) override { return E_NOTIMPL; }
};

struct TextDiagnostics : BindingDiagnostics {
    InputTextBox text;
    HRESULT STDMETHODCALLTYPE GetIInspectableFromHandle(InstanceHandle handle, IInspectable** value) override {
        *value=nullptr;
        if(handle!=901) return E_INVALIDARG;
        text.AddRef();*value=&text;return S_OK;
    }
};

struct TextTreeService : IVisualTreeService3 {
    InputTextBox& text;
    unsigned writes=0;
    explicit TextTreeService(InputTextBox& value):text(value){}
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID,void** value) override {*value=nullptr;return E_NOINTERFACE;}
    ULONG STDMETHODCALLTYPE AddRef() override {return 1;}
    ULONG STDMETHODCALLTYPE Release() override {return 1;}
    HRESULT STDMETHODCALLTYPE AdviseVisualTreeChange(IVisualTreeServiceCallback*) override {return E_NOTIMPL;}
    HRESULT STDMETHODCALLTYPE UnadviseVisualTreeChange(IVisualTreeServiceCallback*) override {return E_NOTIMPL;}
    HRESULT STDMETHODCALLTYPE GetEnums(unsigned int* count,EnumType** values) override {*count=0;*values=nullptr;return S_OK;}
    HRESULT STDMETHODCALLTYPE CreateInstance(BSTR,BSTR,InstanceHandle*) override {++writes;return E_NOTIMPL;}
    HRESULT STDMETHODCALLTYPE GetPropertyValuesChain(InstanceHandle handle,unsigned int* sc,PropertyChainSource** sources,
        unsigned int* pc,PropertyChainValue** values) override {
        *sc=0;*pc=0;*sources=nullptr;*values=nullptr;
        if(handle!=901) return E_INVALIDARG;
        auto* s=static_cast<PropertyChainSource*>(CoTaskMemAlloc(2*sizeof(PropertyChainSource)));
        auto* v=static_cast<PropertyChainValue*>(CoTaskMemAlloc(4*sizeof(PropertyChainValue)));
        if(!s || !v){CoTaskMemFree(s);CoTaskMemFree(v);return E_OUTOFMEMORY;}
        ZeroMemory(s,2*sizeof(PropertyChainSource));ZeroMemory(v,4*sizeof(PropertyChainValue));
        s[0].Source=BaseValueSourceLocal;s[1].Source=BaseValueSourceDefault;
        const wchar_t* names[]={L"Text",L"Text",L"Content",L"Tag"};
        for(unsigned i=0;i<4;++i){
            const bool nullValue=i==1 || i==2 || (i==0 && text.text.empty());
            v[i].Index=i;v[i].PropertyName=SysAllocString(names[i]);
            v[i].Type=SysAllocString(i==2 ? L"Windows.Foundation.Object" : L"Windows.Foundation.String");
            v[i].ValueType=SysAllocString(nullValue ? L"Windows.Foundation.Object" : L"Windows.Foundation.String");
            v[i].Value=SysAllocString(i==0 && !text.text.empty() ? text.text.c_str() : L"0");
            v[i].MetadataBits=nullValue ? IsValueNull : None;
            v[i].Overridden=i==1;v[i].PropertyChainIndex=i==1 ? 1 : 0;
        }
        *sc=2;*pc=4;*sources=s;*values=v;return S_OK;
    }
    HRESULT STDMETHODCALLTYPE SetProperty(InstanceHandle,InstanceHandle,unsigned int) override {++writes;return E_NOTIMPL;}
    HRESULT STDMETHODCALLTYPE ClearProperty(InstanceHandle,unsigned int) override {++writes;return E_NOTIMPL;}
    HRESULT STDMETHODCALLTYPE GetCollectionCount(InstanceHandle,unsigned int*) override {return E_NOTIMPL;}
    HRESULT STDMETHODCALLTYPE GetCollectionElements(InstanceHandle,unsigned int,unsigned int*,CollectionElementValue**) override {return E_NOTIMPL;}
    HRESULT STDMETHODCALLTYPE AddChild(InstanceHandle,InstanceHandle,unsigned int) override {return E_NOTIMPL;}
    HRESULT STDMETHODCALLTYPE RemoveChild(InstanceHandle,unsigned int) override {return E_NOTIMPL;}
    HRESULT STDMETHODCALLTYPE ClearChildren(InstanceHandle) override {return E_NOTIMPL;}
    HRESULT STDMETHODCALLTYPE GetPropertyIndex(InstanceHandle,LPCWSTR,unsigned int*) override {return E_NOTIMPL;}
    HRESULT STDMETHODCALLTYPE GetProperty(InstanceHandle,unsigned int,InstanceHandle*) override {return E_NOTIMPL;}
    HRESULT STDMETHODCALLTYPE ReplaceResource(InstanceHandle,InstanceHandle,InstanceHandle) override {return E_NOTIMPL;}
    HRESULT STDMETHODCALLTYPE RenderTargetBitmap(InstanceHandle,RenderTargetBitmapOptions,unsigned int,unsigned int,IBitmapData**) override {return E_NOTIMPL;}
    HRESULT STDMETHODCALLTYPE ResolveResource(InstanceHandle,LPCWSTR,ResourceType,unsigned int) override {return E_NOTIMPL;}
    HRESULT STDMETHODCALLTYPE GetDictionaryItem(InstanceHandle,LPCWSTR,BOOL,InstanceHandle*) override {return E_NOTIMPL;}
    HRESULT STDMETHODCALLTYPE AddDictionaryItem(InstanceHandle,InstanceHandle,InstanceHandle) override {return E_NOTIMPL;}
    HRESULT STDMETHODCALLTYPE RemoveDictionaryItem(InstanceHandle,InstanceHandle) override {return E_NOTIMPL;}
};

static void CheckCuratedText(const std::function<void(bool,const char*)>& check)
{
    TextDiagnostics diagnostics;
    TextTreeService tree(diagnostics.text);
    g_diag=&diagnostics;g_vts3=&tree;
    for(bool block : {false,true}){
        diagnostics.text.textBlock=block;diagnostics.text.readResult=S_OK;
        for(const auto* text : {L"",L"0",L"000",L"<tag>&\"quoted\""}){
            diagnostics.text.text=text;
            std::vector<DevToolsReadProp> props;
            check(SUCCEEDED(ReadCuratedProps(901,&props,nullptr)) && props.size()==3,"actual curated Text read succeeds");
            if(props.size()!=3) continue;
            const auto& p=props[0];
            check(p.value==text && p.type==L"Windows.Foundation.String" && p.valueState.empty(),
                "curated effective Text preserves exact String value/type/state");
            check(p.chain.size()==2 && p.chain[0].value==diagnostics.text.text &&
                p.chain[1].value.empty(),"curated Text chain shows a null default as empty, not as the raw handle \"0\"");
            check(props[1].value.empty() && props[1].valueState==L"null" && props[1].type==L"Windows.Foundation.Object",
                "object Content null is not an empty String");
            check(props[2].value==L"0" && props[2].valueState.empty(),"unrelated literal String zero is preserved");
            check(diagnostics.text.refs==1,"curated Text releases resolved element and typed interface");
        }
        diagnostics.text.text=L"";diagnostics.text.readResult=E_FAIL;
        std::vector<DevToolsReadProp> props;
        ReadCuratedProps(901,&props,nullptr);
        check(props.size()==3 && props[0].valueState==L"unresolved","failed live Text getter reports unresolved instead of fabricated value");
        check(tree.writes==0 && diagnostics.text.refs==1,"failed effective getter never mutates or leaks target");
    }
    diagnostics.text.canRead=false;
    std::vector<DevToolsReadProp> props;
    ReadCuratedProps(901,&props,nullptr);
    check(props.size()==3 && props[0].value.empty() && props[0].valueState==L"null",
        "unsupported custom Text reads null, not the handle text \"0\"");
    g_diag=nullptr;g_vts3=nullptr;
}

// The chain reports a PasswordBox's secret like any other string; nothing that leaves the process may carry it.
struct SecretTreeService : TextTreeService {
    using TextTreeService::TextTreeService;
    HRESULT STDMETHODCALLTYPE GetPropertyValuesChain(InstanceHandle handle,unsigned int* sc,PropertyChainSource** sources,
        unsigned int* pc,PropertyChainValue** values) override {
        const HRESULT hr=TextTreeService::GetPropertyValuesChain(handle,sc,sources,pc,values);
        if(SUCCEEDED(hr) && *pc==4){
            SysFreeString((*values)[3].PropertyName);(*values)[3].PropertyName=SysAllocString(L"Password");
            SysFreeString((*values)[3].Value);(*values)[3].Value=SysAllocString(L"hunter2");
        }
        return hr;
    }
};

static void CheckSecretRedaction(const std::function<void(bool,const char*)>& check)
{
    {
        std::wstring xaml=L"<PasswordBox x:Name=\"SecretBox\" Password=\"hunter2\" PasswordChar=\"*\" Header='a=b Password=\"no\"'/>";
        DevToolsRead_RedactXaml(xaml);
        check(xaml==L"<PasswordBox x:Name=\"SecretBox\" Password=\"<redacted>\" PasswordChar=\"*\" Header='a=b Password=\"no\"'/>",
            "authored XAML keeps the Password attribute name and loses its value only");
        std::wstring single=L"<PasswordBox\r\n  PasswordBox.Password = 'hunter2' />";
        DevToolsRead_RedactXaml(single);
        check(single==L"<PasswordBox\r\n  PasswordBox.Password = '<redacted>' />","single quotes and attached syntax are redacted");
        std::wstring bound=L"<PasswordBox Password=\"{x:Bind Secret, Mode=TwoWay}\"/>";
        DevToolsRead_RedactXaml(bound);
        check(bound==L"<PasswordBox Password=\"{x:Bind Secret, Mode=TwoWay}\"/>","a binding names its source and stays");
        std::wstring element=L"<PasswordBox><PasswordBox.Password>hunter2</PasswordBox.Password></PasswordBox>";
        DevToolsRead_RedactXaml(element);
        check(element==L"<PasswordBox><PasswordBox.Password><redacted></PasswordBox.Password></PasswordBox>",
            "a property element's value is redacted");
    }
    TextDiagnostics diagnostics;
    SecretTreeService tree(diagnostics.text);
    g_diag=&diagnostics;g_vts3=&tree;
    diagnostics.text.text=L"visible";
    std::vector<DevToolsReadProp> props;
    check(SUCCEEDED(ReadCuratedProps(901,&props,nullptr)),"a chain with a secret still reads");
    const auto secret=std::find_if(props.begin(),props.end(),[](const DevToolsReadProp& p){return p.name==L"Password";});
    check(secret!=props.end() && secret->value==kDevToolsRedacted && secret->redacted && secret->writeType.empty(),
        "a Password row is redacted and read-only");
    bool chainClean=true;
    for(const auto& p : props) for(const auto& entry : p.chain) chainClean=chainClean && entry.value.find(L"hunter2")==std::wstring::npos;
    check(chainClean,"no precedence value carries the secret");
    const std::wstring json=DevToolsRead_SerializeProps(901,props,L"available");
    check(json.find(L"hunter2")==std::wstring::npos && json.find(L"\"value\":\"<redacted>\"")!=std::wstring::npos &&
        json.find(L"\"redacted\":true")!=std::wstring::npos,"Property.get keeps the key, redacts the value and marks it");
    check(json.find(L"\"value\":\"visible\"")!=std::wstring::npos,"other values are untouched");
    ResolveState resolved;
    check(SUCCEEDED(ResolveResourceValue(901,L"Password",&resolved)) && resolved.value==kDevToolsRedacted,
        "the quick-peek chain read is redacted too");
    std::wstring error;
    check(SetLiteral(901,L"Password",L"Windows.Foundation.String",L"typed",&error)==E_ACCESSDENIED &&
        tree.writes==0 && error.find(L"secret")!=std::wstring::npos,"a write to a secret is refused before it can echo");
    check(ResolveResourceApply(901,L"Password",L"Key",false)==E_ACCESSDENIED && tree.writes==0,
        "a resource assignment to a secret is refused");
    g_diag=nullptr;g_vts3=nullptr;
}

// A Reactor hook follows the XAML rule by its name: only a name ending in "Password" is a secret, shown redacted and
// never written.
static void CheckReactorSecretHooks(const std::function<void(bool,const char*)>& check)
{
    DevToolsJson component;
    check(DevToolsJsonParse(LR"({"state":"ok","hooks":[
        {"index":0,"kind":"state","value":"\"hunter2\"","canSet":true,"editable":true},
        {"index":1,"kind":"state","value":"\"abc123\"","canSet":true,"editable":true}]})", component),
        "a Reactor.component answer parses");
    auto& hooks = component.obj[L"hooks"].arr;
    TapReactorApplyHookName(hooks[0], L"password", 12);
    TapReactorApplyHookName(hooks[1], L"ApiToken", 13);
    check(hooks[0].GetString(L"value") == kDevToolsRedacted && hooks[0].GetBool(L"redacted", false) &&
        !hooks[0].GetBool(L"editable", true) && hooks[0].GetString(L"name") == L"password",
        "a hook named password is redacted and not editable");
    check(hooks[1].GetString(L"value") == L"\"abc123\"" && !hooks[1].GetBool(L"redacted", false) &&
        hooks[1].GetBool(L"editable", false), "a hook named ApiToken is shown, as a XAML property of that name would be");
    const std::wstring refusal = TapReactorSecretRefusal(component, L"0");
    check(refusal.find(L"\"state\":\"refused\"") != std::wstring::npos && refusal.find(L"\"code\":\"secret\"") != std::wstring::npos,
        "Reactor.setState refuses the hook named password");
    check(TapReactorSecretRefusal(component, L"1").empty() && TapReactorSecretRefusal(component, L"9").empty(),
        "and lets any other hook through to the app");

    // `var dark = UseIsDarkTheme(); var (password, setPassword) = UseState("hunter2");`: Reactor names slot 0 `dark`
    // and cannot place `password`, so DevTools cannot tell which hook holds it.
    std::vector<DevToolsReactorPublished::Hook> published(2);
    published[0].name = L"dark"; published[0].indexed = true;
    published[1].name = L"password"; published[1].indexed = false;
    check(TapReactorSecretUnplaced(published), "a password hook Reactor could not place makes the hooks uncertain");
    published[1].name = L"ApiToken";
    check(!TapReactorSecretUnplaced(published), "an unplaced hook with any other name does not");
    DevToolsJson uncertain;
    check(DevToolsJsonParse(LR"({"state":"ok","hooks":[
        {"index":0,"kind":"state","type":"string","value":"\"hunter2\"","canSet":true,"editable":true,"name":"dark"},
        {"index":1,"kind":"state","type":"int","value":"3","canSet":true,"editable":true},
        {"index":2,"kind":"ref","value":"\"x\""},
        {"index":3,"kind":"effect"}]})", uncertain), "an uncertain Reactor.component answer parses");
    auto& slots = uncertain.obj[L"hooks"].arr;
    TapReactorRedactTextHooks(uncertain.obj[L"hooks"]);
    check(slots[0].GetString(L"value") == kDevToolsRedacted && slots[0].GetBool(L"redacted", false) &&
        !slots[0].GetBool(L"editable", true), "a text hook is hidden and not editable, whatever its name");
    check(slots[2].GetString(L"value") == kDevToolsRedacted && slots[2].GetBool(L"redacted", false),
        "so is a value of unknown type");
    check(slots[1].GetString(L"value") == L"3" && !slots[1].GetBool(L"redacted", false) && slots[1].GetBool(L"editable", false),
        "a number is still shown and editable");
    check(!slots[3].Find(L"value") && !slots[3].GetBool(L"redacted", false), "a hook with no value is left alone");
    check(!TapReactorSecretRefusal(uncertain, L"0").empty() && TapReactorSecretRefusal(uncertain, L"1").empty(),
        "Reactor.setState refuses the hidden hook and lets the number through");

    // `var (pwd, setPwd) = UseState("hunter2"); ... PasswordBox(pwd, setPwd)`: the hook is named pwd, but its value
    // goes where a password goes, so it is hidden like one.
    wchar_t temp[MAX_PATH]{};
    GetTempPathW(MAX_PATH, temp);
    const std::wstring source = std::wstring(temp) + L"winapp-pwd-" + std::to_wstring(GetCurrentProcessId()) + L".cs";
    const std::string body =
        "class Login3 : Component\r\n{\r\n    public override Element Render()\r\n    {\r\n"
        "        var (pwd, setPwd) = UseState(\"hunter2\");\r\n        var (user, setUser) = UseState(\"bob\");\r\n"
        "        return VStack(TextBox(user, setUser), PasswordBox(pwd, setPwd));\r\n    }\r\n}\r\n";
    const HANDLE file = CreateFileW(source.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file != INVALID_HANDLE_VALUE) {
        DWORD written = 0;
        WriteFile(file, body.data(), (DWORD)body.size(), &written, nullptr);
        CloseHandle(file);
    }
    std::wstring escaped;
    for (const wchar_t c : source) { if (c == L'\\') escaped += L'\\'; escaped += c; }
    DevToolsJson boxed;
    check(DevToolsJsonParse(L"{\"state\":\"ok\",\"definition\":{\"fileOnDisk\":\"" + escaped + L"\",\"line\":4,\"column\":5},"
        L"\"hooks\":[{\"index\":0,\"kind\":\"state\",\"value\":\"\\\"hunter2\\\"\",\"canSet\":true,\"editable\":true,\"name\":\"pwd\"},"
        L"{\"index\":1,\"kind\":\"state\",\"value\":\"\\\"bob\\\"\",\"canSet\":true,\"editable\":true,\"name\":\"user\"}]}", boxed),
        "a Reactor.component answer with a PasswordBox parses");
    TapReactorRedactPasswordVariables(TapReactorPasswordVariables(boxed), boxed.obj[L"hooks"]);
    const auto& box = boxed.obj[L"hooks"].arr;
    check(box[0].GetString(L"value") == kDevToolsRedacted && box[0].GetBool(L"redacted", false) && !box[0].GetBool(L"editable", true),
        "a hook passed to a PasswordBox is redacted and not editable, whatever its name");
    check(box[1].GetString(L"value") == L"\"bob\"" && !box[1].GetBool(L"redacted", false), "a hook passed to a TextBox is shown");
    check(!TapReactorSecretRefusal(boxed, L"0").empty() && TapReactorSecretRefusal(boxed, L"1").empty(),
        "Reactor.setState refuses the PasswordBox hook");
    // `var dark = UseIsDarkTheme(); var (pwd, setPwd) = UseState(...)`: Reactor can't place pwd, so any text hook may be it.
    std::vector<DevToolsReactorPublished::Hook> afterDark(2);
    afterDark[0].name = L"dark"; afterDark[0].indexed = true;
    afterDark[1].name = L"pwd"; afterDark[1].indexed = false;
    check(TapReactorSecretUnplaced(afterDark, TapReactorPasswordVariables(boxed)),
        "an unplaced hook passed to a PasswordBox makes the hooks uncertain");
    check(!TapReactorSecretUnplaced(afterDark), "an unplaced pwd the body doesn't pass to a PasswordBox does not");
    DevToolsJson none, screen;
    check(DevToolsJsonParse(LR"({"state":"none","reason":"no Reactor component renders this element"})", none) &&
          DevToolsJsonParse(LR"({"state":"none","reason":"the window shows Reactor's error screen","errorScreen":true})", screen),
          "Reactor.component none answers parse");
    check(TapReactorNoComponentRefusal(none).find(L"\"code\":\"no-component\"") != std::wstring::npos &&
          TapReactorNoComponentRefusal(screen).find(L"\"code\":\"reactor-error-screen\"") != std::wstring::npos,
          "with no component, Reactor.setState refuses as the agent would, without writing");
    DeleteFileW(source.c_str());
}

// AccessKey="" reaches the chain as a null "0" handle with an Object value type, though the property is a String.
struct EmptyStringTreeService : TextTreeService {
    using TextTreeService::TextTreeService;
    HRESULT STDMETHODCALLTYPE GetPropertyValuesChain(InstanceHandle handle,unsigned int* sc,PropertyChainSource** sources,
        unsigned int* pc,PropertyChainValue** values) override {
        const HRESULT hr=TextTreeService::GetPropertyValuesChain(handle,sc,sources,pc,values);
        if(SUCCEEDED(hr) && *pc==4){
            auto& v=(*values)[3];
            SysFreeString(v.PropertyName);v.PropertyName=SysAllocString(L"AccessKey");
            SysFreeString(v.ValueType);v.ValueType=SysAllocString(L"Windows.Foundation.Object");
            v.MetadataBits=IsValueNull;
        }
        return hr;
    }
};

static void CheckEmptyString(const std::function<void(bool,const char*)>& check)
{
    TextDiagnostics diagnostics;
    EmptyStringTreeService tree(diagnostics.text);
    g_diag=&diagnostics;g_vts3=&tree;
    diagnostics.text.text=L"visible";
    std::vector<DevToolsReadProp> props;
    ReadCuratedProps(901,&props,nullptr);
    const auto key=std::find_if(props.begin(),props.end(),[](const DevToolsReadProp& p){return p.name==L"AccessKey";});
    check(key!=props.end() && key->value.empty(),
        "an empty String property reads as \"\", not \"0\"");
    ResolveState resolved;
    check(SUCCEEDED(ResolveResourceValue(901,L"AccessKey",&resolved)) && resolved.value.empty(),
        "the quick-peek read of an empty String is \"\" too");
    g_diag=nullptr;g_vts3=nullptr;
}

// A Local value's source position is the element's opening tag. It is shown only when that tag sets the property,
// a DevTools write is named as one, and a runtime-only Local (Translation at 0,0,0) reads as Default.
struct ElementLineTreeService : TextTreeService {
    using TextTreeService::TextTreeService;
    HRESULT resourceResult = S_OK;
    std::wstring resolvedKey;
    ResourceType resolvedType = ResourceTypeStatic;
    bool localBinding = false;
    bool animatedOverBinding = false;
    std::wstring createdText;
    std::function<void()> onResourceWrite;
    HRESULT STDMETHODCALLTYPE ResolveResource(InstanceHandle,LPCWSTR key,ResourceType type,unsigned int) override {
        resolvedKey=key;resolvedType=type;
        if (onResourceWrite) onResourceWrite();
        return resourceResult;
    }
    HRESULT STDMETHODCALLTYPE CreateInstance(BSTR type,BSTR value,InstanceHandle* handle) override {
        ++writes;
        if (std::wstring(type)!=L"Windows.Foundation.String") return E_INVALIDARG;
        createdText=value;*handle=906;return S_OK;
    }
    HRESULT STDMETHODCALLTYPE SetProperty(InstanceHandle handle,InstanceHandle value,unsigned int index) override {
        ++writes;
        if (handle!=901 || value!=906 || index!=0) return E_INVALIDARG;
        text.text=createdText;return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetProperty(InstanceHandle handle,unsigned int index,InstanceHandle* value) override {
        *value=0;
        if (handle!=901 || index!=0) return E_INVALIDARG;
        *value=904;return S_OK;
    }
    const wchar_t* chainText=nullptr; // when set, the chain keeps reporting this while the live value changes
    HRESULT STDMETHODCALLTYPE GetPropertyValuesChain(InstanceHandle handle,unsigned int* sc,PropertyChainSource** sources,
        unsigned int* pc,PropertyChainValue** values) override {
        const HRESULT hr=TextTreeService::GetPropertyValuesChain(handle,sc,sources,pc,values);
        if(SUCCEEDED(hr) && *sc==2 && *pc==4){
            if(localBinding) (*values)[0].MetadataBits=IsValueBindingExpression;
            if(chainText){SysFreeString((*values)[0].Value);(*values)[0].Value=SysAllocString(chainText);}
            if(animatedOverBinding){
                (*sources)[1].Source=static_cast<BaseValueSource>(12); // Animation
                std::swap((*values)[0],(*values)[1]);
                (*values)[0].Index=(*values)[1].Index;
                (*values)[0].Overridden=FALSE;
                (*values)[1].Overridden=TRUE;
            }
            (*sources)[0].Handle=901;
            (*sources)[0].SrcInfo.FileName=SysAllocString(L"ms-appx:///MainWindow.xaml");
            (*sources)[0].SrcInfo.LineNumber=46;
            auto& v=(*values)[3];
            SysFreeString(v.PropertyName);v.PropertyName=SysAllocString(L"Translation");
            SysFreeString(v.Type);v.Type=SysAllocString(L"Windows.Foundation.Numerics.Vector3");
            SysFreeString(v.ValueType);v.ValueType=SysAllocString(L"Windows.Foundation.Numerics.Vector3");
            SysFreeString(v.Value);v.Value=SysAllocString(L"0.000000,0.000000,0.000000");
        }
        return hr;
    }
};

struct EffectiveBrush : winrt::implements<EffectiveBrush, DevToolsXM::ISolidColorBrush, DevToolsXM::IBrush>
{
    bool fail = false;
    double opacity = 1;
    winrt::Windows::UI::Color color{0x80, 0x12, 0x34, 0x56};
    winrt::Windows::UI::Color Color() const {
        if (fail) throw winrt::hresult_error(E_FAIL);
        return color;
    }
    void Color(winrt::Windows::UI::Color const&) { throw winrt::hresult_error(E_ACCESSDENIED); }
    double Opacity() const { return opacity; }
    void Opacity(double) { throw winrt::hresult_error(E_ACCESSDENIED); }
    DevToolsXM::Transform Transform() const { return nullptr; }
    void Transform(DevToolsXM::Transform const&) { throw winrt::hresult_error(E_ACCESSDENIED); }
    DevToolsXM::Transform RelativeTransform() const { return nullptr; }
    void RelativeTransform(DevToolsXM::Transform const&) { throw winrt::hresult_error(E_ACCESSDENIED); }
};

struct ResourceDiagnostics : TextDiagnostics {
    std::map<InstanceHandle,winrt::Windows::Foundation::IInspectable> values;
    HRESULT STDMETHODCALLTYPE GetIInspectableFromHandle(InstanceHandle handle,IInspectable** value) override {
        if (handle==904) { winrt::box_value(text.text).as<IInspectable>().copy_to(value);return S_OK; }
        const auto found=values.find(handle);
        if (found!=values.end()) { found->second.as<IInspectable>().copy_to(value);return S_OK; }
        return TextDiagnostics::GetIInspectableFromHandle(handle,value);
    }
};

struct BrushTreeService : TextTreeService {
    using TextTreeService::TextTreeService;
    InstanceHandle brushHandle=902;
    std::wstring color=L"#FF008000";
    BaseValueSource source=BaseValueSourceLocal;
    bool localBehindAnimation=false;
    bool localBinding=false;
    HRESULT STDMETHODCALLTYPE GetPropertyValuesChain(InstanceHandle handle,unsigned int* sc,PropertyChainSource** sources,
        unsigned int* pc,PropertyChainValue** values) override {
        const bool child=handle==brushHandle;
        const HRESULT hr=TextTreeService::GetPropertyValuesChain(child ? 901 : handle,sc,sources,pc,values);
        if(SUCCEEDED(hr) && *pc==4){
            auto& row=(*values)[0];
            SysFreeString(row.PropertyName);row.PropertyName=SysAllocString(child ? L"Color" : L"Foreground");
            const wchar_t* type=child ? L"Windows.UI.Color" : L"Microsoft.UI.Xaml.Media.SolidColorBrush";
            SysFreeString(row.Type);row.Type=SysAllocString(type);
            SysFreeString(row.ValueType);row.ValueType=SysAllocString(type);
            SysFreeString(row.Value);row.Value=SysAllocString(child ? color.c_str() : std::to_wstring(brushHandle).c_str());
            row.MetadataBits=child ? None : localBinding ? IsValueBindingExpression : IsValueHandle;
            if (!child) {
                (*sources)[0].Source=source;
                if (localBehindAnimation) {
                    (*sources)[1].Source=BaseValueSourceLocal;
                    auto& local=(*values)[1];
                    local.Index=row.Index;
                    SysFreeString(local.PropertyName);local.PropertyName=SysAllocString(L"Foreground");
                    local.MetadataBits=IsValueHandle;
                }
            }
        }
        return hr;
    }
};

struct CornerRollbackTreeService : ElementLineTreeService {
    ResourceDiagnostics& diagnostics;
    DevToolsX::CornerRadius radius{8,8,8,8};
    bool readFails=false, restoreFails=false;
    unsigned resources=0;
    explicit CornerRollbackTreeService(ResourceDiagnostics& value):ElementLineTreeService(value.text),diagnostics(value){}
    HRESULT STDMETHODCALLTYPE GetPropertyValuesChain(InstanceHandle handle,unsigned int* sc,PropertyChainSource** sources,
        unsigned int* pc,PropertyChainValue** values) override {
        const auto hr=ElementLineTreeService::GetPropertyValuesChain(handle,sc,sources,pc,values);
        if (SUCCEEDED(hr) && *pc==4) {
            for (unsigned i=0;i<2;++i) {
                auto& row=(*values)[i];
                row.Index=0;
                SysFreeString(row.PropertyName);row.PropertyName=SysAllocString(L"CornerRadius");
                SysFreeString(row.Type);row.Type=SysAllocString(L"Microsoft.UI.Xaml.CornerRadius");
                SysFreeString(row.ValueType);row.ValueType=SysAllocString(L"Microsoft.UI.Xaml.CornerRadius");
                SysFreeString(row.Value);row.Value=SysAllocString(L"");
                row.MetadataBits=None;
            }
        }
        return hr;
    }
    HRESULT STDMETHODCALLTYPE GetProperty(InstanceHandle handle,unsigned int index,InstanceHandle* value) override {
        *value=0;
        if (readFails) return E_FAIL;
        if (handle!=901 || index!=0) return E_INVALIDARG;
        diagnostics.values[905]=winrt::box_value(radius);
        *value=905;return S_OK;
    }
    HRESULT STDMETHODCALLTYPE SetProperty(InstanceHandle,InstanceHandle value,unsigned int) override {
        ++writes;
        if (restoreFails || value!=905) return E_FAIL;
        radius=winrt::unbox_value<DevToolsX::CornerRadius>(diagnostics.values.at(value));
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE ResolveResource(InstanceHandle,LPCWSTR,ResourceType,unsigned int) override {
        ++resources;radius={0,0,0,0};return E_FAIL;
    }
};

struct ConvertedResourceTreeService : BrushTreeService {
    using BrushTreeService::BrushTreeService;
    HRESULT STDMETHODCALLTYPE GetProperty(InstanceHandle handle,unsigned int index,InstanceHandle* value) override {
        *value=0;
        if (handle!=901 || index!=0) return E_INVALIDARG;
        *value=brushHandle;return S_OK;
    }
    HRESULT STDMETHODCALLTYPE ResolveResource(InstanceHandle,LPCWSTR key,ResourceType,unsigned int) override {
        if (std::wstring(key)!=L"ColorBrush") { brushHandle=0;return E_FAIL; }
        brushHandle=903;return S_OK;
    }
};

struct ResourceStringLess {
    bool operator()(const winrt::Windows::Foundation::IInspectable& left,
                    const winrt::Windows::Foundation::IInspectable& right) const {
        return winrt::unbox_value<winrt::hstring>(left) < winrt::unbox_value<winrt::hstring>(right);
    }
};

struct ThemeLookupDictionary : winrt::implements<ThemeLookupDictionary, DevToolsX::IResourceDictionary,
    winrt::Windows::Foundation::Collections::IMap<winrt::Windows::Foundation::IInspectable,
                                                winrt::Windows::Foundation::IInspectable>,
    winrt::Windows::Foundation::Collections::IIterable<
        winrt::Windows::Foundation::Collections::IKeyValuePair<winrt::Windows::Foundation::IInspectable,
                                                              winrt::Windows::Foundation::IInspectable>>> {
    using Value = winrt::Windows::Foundation::IInspectable;
    using Map = winrt::Windows::Foundation::Collections::IMap<Value, Value>;
    Map own = winrt::single_threaded_map<Value, Value>(std::map<Value, Value, ResourceStringLess>{});
    Map themes = winrt::single_threaded_map<Value, Value>(std::map<Value, Value, ResourceStringLess>{});
    Map implicit{nullptr};
    winrt::Windows::Foundation::Collections::IVector<DevToolsX::ResourceDictionary> merged =
        winrt::single_threaded_vector<DevToolsX::ResourceDictionary>();
    Value Lookup(const Value& key) {
        if (own.HasKey(key)) return own.Lookup(key);
        if (implicit && implicit.HasKey(key)) return implicit.Lookup(key);
        throw winrt::hresult_out_of_bounds{};
    }
    bool HasKey(const Value& key) { return own.HasKey(key) || (implicit && implicit.HasKey(key)); }
    uint32_t Size() { return own.Size(); }
    auto GetView() { return own.GetView(); }
    bool Insert(const Value& key, const Value& value) { return own.Insert(key, value); }
    void Remove(const Value& key) { own.Remove(key); }
    void Clear() { own.Clear(); }
    auto First() { return own.First(); }
    winrt::Windows::Foundation::Uri Source() { return nullptr; }
    void Source(const winrt::Windows::Foundation::Uri&) {}
    auto MergedDictionaries() { return merged; }
    auto ThemeDictionaries() { return themes; }
};

template<typename Check>
static void CheckResourceThemeDictionary(Check check)
{
    const auto key = winrt::box_value(L"RaceBrush");
    const auto lightValue = winrt::box_value(L"Light");
    const auto darkValue = winrt::box_value(L"Dark");
    const auto ownValue = winrt::box_value(L"Own");
    auto light = winrt::make_self<ThemeLookupDictionary>();
    auto dark = winrt::make_self<ThemeLookupDictionary>();
    auto app = winrt::make_self<ThemeLookupDictionary>();
    light->own.Insert(key, lightValue);
    dark->own.Insert(key, darkValue);
    app->themes.Insert(winrt::box_value(L"Light"), light.as<winrt::Windows::Foundation::IInspectable>());
    app->themes.Insert(winrt::box_value(L"Dark"), dark.as<winrt::Windows::Foundation::IInspectable>());
    app->implicit = light->own;
    const auto dictionary = app.as<DevToolsX::ResourceDictionary>();
    ResourceProbe probe;
    winrt::Windows::Foundation::IInspectable found{nullptr};
    check(FindInResourceDictionary(dictionary, key, L"Dark", probe, found) && found == darkValue,
          "resource confirmation uses the element's Dark theme, not the application's implicit Light lookup");
    app->own.Insert(key, ownValue);
    probe = {};
    check(FindInResourceDictionary(dictionary, key, L"Dark", probe, found) && found == ownValue,
          "an explicitly declared resource still takes precedence over theme dictionaries");
    app->own.Clear();
    app->themes.Clear();
    app->implicit = nullptr;
    app->merged.Append(light.as<DevToolsX::ResourceDictionary>());
    app->merged.Append(dark.as<DevToolsX::ResourceDictionary>());
    probe = {};
    check(FindInResourceDictionary(dictionary, key, L"Dark", probe, found) && found == darkValue,
          "resource confirmation still searches merged dictionaries last first");
}

static std::wstring WriteElementLineXaml(const std::wstring& tag)
{
    wchar_t temp[MAX_PATH]{};
    GetTempPathW(MAX_PATH, temp);
    static int seq = 0;
    const std::wstring root = std::wstring(temp) + L"winapp-provenance-" + std::to_wstring(GetCurrentProcessId()) +
                              L"-" + std::to_wstring(++seq);
    CreateDirectoryW(root.c_str(), nullptr);
    std::string text;
    for (int i = 1; i < 46; ++i) text += "<!-- -->\r\n";
    for (const wchar_t c : tag) text += static_cast<char>(c);
    text += "\r\n";
    const HANDLE file = CreateFileW((root + L"\\MainWindow.xaml").c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS,
                                    FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file != INVALID_HANDLE_VALUE) {
        DWORD written = 0;
        WriteFile(file, text.data(), (DWORD)text.size(), &written, nullptr);
        CloseHandle(file);
    }
    return root;
}

static void RemoveElementLineXaml(const std::wstring& root)
{
    DeleteFileW((root + L"\\MainWindow.xaml").c_str());
    RemoveDirectoryW(root.c_str());
}

static void CheckLocalProvenance(const std::function<void(bool,const char*)>& check)
{
    winrt::init_apartment(winrt::apartment_type::multi_threaded);
    ResourceDiagnostics diagnostics;
    ElementLineTreeService tree(diagnostics.text);
    g_diag=&diagnostics;g_vts3=&tree;
    diagnostics.text.text=L"live";
    g_slots.clear(); g_freeSlots.clear(); g_ihToSlot.clear();
    MintSlot_nolock(901);
    const unsigned long long wire=PackWire_nolock(901);
    auto text=[](const std::vector<DevToolsReadProp>& props){
        return std::find_if(props.begin(),props.end(),[](const DevToolsReadProp& p){return p.name==L"Text";});
    };
    auto read=[](std::vector<DevToolsReadProp>& props){ props.clear(); ReadCuratedProps(901,&props,nullptr); };

    std::vector<DevToolsReadProp> props;
    read(props);
    auto row=text(props);
    check(row!=props.end() && row->source==L"Local" && row->chain.size()==2 && row->chain[0].line==46,
        "a Local value keeps the element's line when its XAML cannot be read to check");
    const auto translation=std::find_if(props.begin(),props.end(),[](const DevToolsReadProp& p){return p.name==L"Translation";});
    check(translation!=props.end() && translation->source==L"Default",
        "a runtime-only Local at its unset value reads as Default");

    const std::wstring unset=WriteElementLineXaml(L"<TextBlock />");
    DevToolsAuthored_Init(unset,0);
    read(props);
    row=text(props);
    check(row!=props.end() && row->source==L"Local" && row->chain.size()==2 &&
        row->chain[0].file.empty() && row->chain[0].line==0,
        "a Local value the element's XAML does not set names no XAML line");

    const std::wstring authored=WriteElementLineXaml(L"<TextBlock Text=\"live\" />");
    DevToolsAuthored_Init(authored,0);
    read(props);
    row=text(props);
    check(row!=props.end() && row->source==L"Local" && row->chain.size()==2 &&
        !row->chain[0].file.empty() && row->chain[0].line==46,
        "a Local value the element's XAML sets keeps its XAML line");

    const std::wstring propertyElement=WriteElementLineXaml(
        L"<TextBlock>\r\n  <!-- <TextBlock.Foreground> -->\r\n  <TextBlock.Text>live</TextBlock.Text>\r\n</TextBlock>");
    DevToolsAuthored_Init(propertyElement,0);
    read(props);
    row=text(props);
    check(row!=props.end() && row->source==L"Local" && row->chain.size()==2 &&
        !row->chain[0].file.empty() && row->chain[0].line==46,
        "a Local value set by a <Type.Property> child keeps its XAML line");

    const std::wstring content=WriteElementLineXaml(L"<TextBlock>live</TextBlock>");
    DevToolsAuthored_Init(content,0);
    read(props);
    row=text(props);
    check(row!=props.end() && row->source==L"Local" && row->chain.size()==2 && row->chain[0].line==46,
        "a Local value set as the element's content keeps its XAML line");

    const std::wstring otherChild=WriteElementLineXaml(
        L"<TextBlock\r\n    Margin=\"1\">\r\n  <TextBlock.Foreground>\r\n    <SolidColorBrush Color=\"Red\" />\r\n"
        L"  </TextBlock.Foreground>\r\n</TextBlock>");
    DevToolsAuthored_Init(otherChild,0);
    read(props);
    row=text(props);
    check(row!=props.end() && row->source==L"Local" && row->chain.size()==2 &&
        row->chain[0].file.empty() && row->chain[0].line==0,
        "a body that sets only other properties names no XAML line");
    DevToolsAuthored_Init(authored,0);
    DevToolsBindingRow_NoteLiveWrite(wire,L"Text");
    read(props);
    row=text(props);
    check(row!=props.end() && row->source==kDevToolsReadLiveEditSource && row->chain.size()==2 &&
        row->chain[0].source==kDevToolsReadLiveEditSource && row->chain[0].file.empty(),
        "a DevTools write reads as DevTools, not as XAML");
    tree.chainText=L"live";
    diagnostics.text.text=L"Count: 1";
    read(props);
    row=text(props);
    check(row!=props.end() && row->source==L"Local" && row->value==L"Count: 1",
        "once the app writes a different value, it is no longer credited to DevTools, even with unchanged chain text");
    diagnostics.text.text=L"live";
    read(props);
    row=text(props);
    check(row!=props.end() && row->source==L"Local" && !DevToolsBindingRow_WasWrittenLive(wire,L"Text"),
        "and the app writing the edited value back later does not credit DevTools again");
    tree.chainText=nullptr;
    DevToolsBindingRow_ForgetLiveWrite(wire,L"Text");

    // A binding installed by DevTools over an authored x:Bind reads as DevTools and drops the XAML line from its chain.
    const std::wstring authoredXBind=WriteElementLineXaml(L"<TextBlock Text=\"{x:Bind ViewModel.Greeting, Mode=OneWay}\" />");
    DevToolsAuthored_Init(authoredXBind,0);
    tree.localBinding=true;
    tree.chainText=L"expr-1";
    DevToolsBindingRow_NoteLiveBinding(wire,L"Text",L"expr-1");
    read(props);
    row=text(props);
    check(row!=props.end() && row->source==kDevToolsReadLiveEditSource && row->valueState==L"binding" &&
          row->authored==L"{x:Bind ViewModel.Greeting, Mode=OneWay}" && row->chain.size()==2 &&
          row->chain[0].source==kDevToolsReadLiveEditSource && row->chain[0].file.empty() && row->chain[0].line==0 &&
          !DevToolsBindingRow_WasWrittenLive(wire,L"Text"),
        "a DevTools-installed binding reads as DevTools, drops the XAML chain line, and is not a local-write override");
    // When an animation overrides a DevTools-installed binding, the animation stays the winning source while the
    // underlying local binding chain entry keeps its DevTools provenance and omits the stale XAML line.
    tree.animatedOverBinding=true;
    read(props);
    row=text(props);
    check(row!=props.end() && row->source==L"Animation" && row->chain.size()==2 &&
          row->chain[0].source==L"Animation" && row->chain[0].winner &&
          row->chain[1].source==kDevToolsReadLiveEditSource && row->chain[1].file.empty() && row->chain[1].line==0,
        "an animation over a DevTools-installed binding keeps Animation as winner and DevTools on the underlying binding entry");
    {
        DevToolsJson serialized;
        const std::wstring json=DevToolsRead_SerializeProps(wire,props,L"available");
        const DevToolsJson* textJson=nullptr;
        if(DevToolsJsonParse(json,serialized) && serialized.Find(L"props")){
            for(const auto& entry : serialized.Find(L"props")->arr){
                if(entry.GetString(L"name")==L"Text"){ textJson=&entry; break; }
            }
        }
        check(textJson && textJson->GetString(L"valueSource")==L"Animation" &&
              textJson->GetString(L"origin")==L"Animation" &&
              textJson->GetString(L"authored")==L"{x:Bind ViewModel.Greeting, Mode=OneWay}" &&
              textJson->GetString(L"authoredKind")==L"xBind",
            "Property.get serializes Animation as origin when an animation overrides a DevTools edit while preserving authored history");
    }
    tree.animatedOverBinding=false;
    // Capturing a DevTools-installed binding remembers its provenance so restore re-registers the restored handle.
    DevToolsBindingRow_NoteCapturedLiveBinding(wire,L"Text",true);
    check(DevToolsBindingRow_CapturedWasLiveBinding(wire,L"Text"),
        "capturing a DevTools-installed binding records its provenance for restore");
    DevToolsBindingRow_NoteCapturedLiveBinding(wire,L"Text",false);
    check(!DevToolsBindingRow_CapturedWasLiveBinding(wire,L"Text"),
        "capturing or restoring an app binding clears captured DevTools provenance");
    tree.chainText=L"expr-2";
    read(props);
    row=text(props);
    check(row!=props.end() && row->source==L"Binding" && row->chain.size()==2 &&
          row->chain[0].source==L"Binding" && row->chain[0].line==46 && !DevToolsBindingRow_HasLiveBinding(wire,L"Text"),
        "once the runtime binding expression changes, it is no longer credited to DevTools");
    tree.localBinding=false;
    tree.chainText=nullptr;
    DevToolsBindingRow_ForgetLiveBinding(wire,L"Text");
    DevToolsAuthored_Init(authored,0);
    RemoveElementLineXaml(authoredXBind);

    DevToolsTrust_InitializePosture(DevToolsAccess::Mutation);
    g_testResourceLookup=[](InstanceHandle,const std::wstring&) { return winrt::box_value(L"live"); };
    for (const bool theme : {false,true}) {
        check(SUCCEEDED(Route1Resolve(wire,L"Text",L"InspectorResource",theme)), "the inspector resource bridge assigns a resource");
        read(props);
        row=text(props);
        check(row!=props.end() && row->source==kDevToolsReadLiveEditSource &&
              row->liveResourceKind==(theme ? L"themeResource" : L"staticResource") &&
              row->liveResourceKey==L"InspectorResource",
            "an inspector resource write is visible to CLI reads with its kind and key");
        if (row!=props.end()) {
            const auto card=ToCardRow(*row);
            check(card.liveResourceKind==row->liveResourceKind && card.liveResourceKey==row->liveResourceKey,
                "the inspector row retains the CLI's resource metadata");
        }
        const auto prior=ReadPriorLocalValue(901,0,L"Text");
        check(prior.resourceRestorable && prior.themeResourceKey==(theme ? L"InspectorResource" : L""),
            "rollback preserves a live theme reference, not a stale authored reference");
        tree.resourceResult=E_FAIL;
        check(Route1Resolve(wire,L"Text",L"RejectedResource",theme)==E_FAIL,
            "the inspector reports a rejected resource assignment");
        std::wstring kind,key;
        check(DevToolsBindingRow_LiveResource(wire,L"Text",&kind,&key) && key==L"InspectorResource",
            "a rejected assignment does not record the attempted resource key");
        tree.resourceResult=S_OK;
        DevToolsBindingRow_ForgetLiveWrite(wire,L"Text");
    }

    const std::wstring themed=WriteElementLineXaml(L"<TextBlock Text=\"{ThemeResource AppText}\" />");
    DevToolsAuthored_Init(themed,0);
    const auto prior=ReadPriorLocalValue(901,0,L"Text");
    check(prior.resourceRestorable && prior.themeResourceKey==L"AppText","rollback captures an authored ThemeResource key");
    tree.resolvedKey.clear();
    const unsigned writes=tree.writes;
    RestorePriorLocalValue(901,0,prior);
    check(tree.resolvedKey==L"AppText" && tree.resolvedType==ResourceTypeTheme && tree.writes==writes,
        "rollback re-applies an authored ThemeResource instead of pinning its resolved value");
    DevToolsBindingRow_NoteLiveWrite(wire,L"Text");
    check(ReadPriorLocalValue(901,0,L"Text").themeResourceKey.empty(),
        "a live literal over authored ThemeResource is restored as a literal");
    DevToolsBindingRow_ForgetLiveWrite(wire,L"Text");

    diagnostics.text.text=L"App replacement";
    const auto appPrior=ReadPriorLocalValue(901,0,L"Text");
    check(!appPrior.resourceRestorable && appPrior.themeResourceKey.empty() && appPrior.value==L"App replacement",
        "an app value replacing authored ThemeResource does not capture the stale authored key for rollback");
    tree.resolvedKey.clear();
    const unsigned appWrites=tree.writes;
    std::wstring error;
    check(AssignResource(901,L"Text",L"RejectedResource",false,&error)==kResourceWriteUnsafe &&
          tree.resolvedKey.empty() && tree.writes==appWrites && diagnostics.text.text==L"App replacement",
        "a failed resource edit over a stale authored reference is refused without overwriting the app");
    tree.resourceResult=E_FAIL;
    check(FAILED(AssignResource(901,L"Text",L"RejectedResource",false,&error,true)) &&
          tree.resolvedKey==L"RejectedResource" && diagnostics.text.text==L"App replacement",
        "a forced rejected edit restores the captured app value, not the old authored resource");
    tree.resourceResult=S_OK;
    diagnostics.text.text=L"live";

    for (const auto& source : {unset, std::wstring()}) {
        DevToolsAuthored_Init(source,0);
        const auto plain=ReadPriorLocalValue(901,0,L"Text");
        check(plain.resourceRestorable && plain.restorable && plain.themeResourceKey.empty(),
            "a captured plain app value needs no authored XAML literal to be restorable");
        check(SUCCEEDED(AssignResource(901,L"Text",L"OtherResource",true,&error)),
            "the CLI can replace a plain app value with a resource without force");
        DevToolsBindingRow_ForgetLiveWrite(wire,L"Text");
        check(SUCCEEDED(Route1Resolve(wire,L"Text",L"InspectorResource",true)),
            "the inspector can replace a plain app value with a resource");
        DevToolsBindingRow_ForgetLiveWrite(wire,L"Text");
        tree.resourceResult=E_FAIL;
        tree.onResourceWrite=[&] { diagnostics.text.text=L"Rejected value"; };
        error.clear();
        check(AssignResource(901,L"Text",L"RejectedResource",true,&error)==E_FAIL &&
              diagnostics.text.text==L"live" && error.find(L"previous value was kept")!=std::wstring::npos,
            "a failed resource write restores the captured plain app value");
        tree.onResourceWrite={};
        tree.resourceResult=S_OK;
    }

    tree.localBinding=true;
    DevToolsAuthored_Init(L"",0);
    check(!ReadPriorLocalValue(901,0,L"Text").resourceRestorable,
        "a binding without a recoverable reference is not safely restorable");
    tree.resolvedKey.clear();
    const unsigned unsafeWrites=tree.writes;
    check(AssignResource(901,L"Text",L"OtherResource",true,&error)==kResourceWriteUnsafe &&
          error.find(L"unsafe-resource-write|")==0 && error.find(L"--force")!=std::wstring::npos &&
          tree.writes==unsafeWrites && tree.resolvedKey.empty(),
        "an unsafe resource write is refused before ResolveResource can destroy the old reference");
    check(Route1Resolve(wire,L"Text",L"InspectorResource",true)==kResourceWriteUnsafe &&
          tree.writes==unsafeWrites && tree.resolvedKey.empty(),
        "the inspector uses the same default safety refusal and does not force an unsafe assignment");
    error.clear();
    check(SUCCEEDED(AssignResource(901,L"Text",L"OtherResource",true,&error,true)) &&
          tree.resolvedKey==L"OtherResource",
        "explicit force permits an otherwise unsafe resource assignment");
    DevToolsBindingRow_ForgetLiveWrite(wire,L"Text");
    tree.resourceResult=E_FAIL;
    error.clear();
    check(FAILED(AssignResource(901,L"Text",L"RejectedResource",true,&error,true)) &&
          error.find(L"may be lost")!=std::wstring::npos && error.find(L"previous value was kept")==std::wstring::npos,
        "a rejected forced write warns that the previous reference could not be preserved");
    tree.resourceResult=S_OK;
    tree.localBinding=false;

    tree.onResourceWrite=[&] { diagnostics.text.text=L"App replacement"; };
    error.clear();
    check(AssignResource(901,L"Text",L"OtherResource",false,&error,true)==kResourceWriteUnconfirmed &&
          error.find(L"could not confirm")!=std::wstring::npos &&
          !DevToolsBindingRow_WasWrittenLive(wire,L"Text") && diagnostics.text.text==L"App replacement",
        "a synchronous app replacement fails confirmation without recording a resource or undoing the app's value");
    diagnostics.text.text=L"live";
    DevToolsAuthored_Init(authored,0);
    check(Route1Resolve(wire,L"Text",L"InspectorResource",false)==kResourceWriteUnconfirmed &&
          !DevToolsBindingRow_WasWrittenLive(wire,L"Text"),
        "the inspector also rejects a synchronous app replacement before recording resource identity");
    tree.onResourceWrite={};
    diagnostics.text.text=L"live";
    g_testResourceLookup={};
    BrushTreeService brushes(diagnostics.text);
    g_vts3=&brushes;
    auto sharedBrush=winrt::make_self<EffectiveBrush>();
    diagnostics.values[902]=sharedBrush.as<winrt::Windows::Foundation::IInspectable>();
    diagnostics.values[903]=winrt::make<EffectiveBrush>();
    for (const bool theme : {false,true}) {
        brushes.brushHandle=902;
        sharedBrush->color={0xFF,0,0x80,0};
        brushes.color=L"#FF008000";
        DevToolsBindingRow_NoteLiveResourceWrite(wire,L"Foreground",theme,L"SharedBrush");
        read(props);
        const auto brush=std::find_if(props.begin(),props.end(),[](const DevToolsReadProp& p){return p.name==L"Foreground";});
        check(brush!=props.end() && brush->liveResourceKey==L"SharedBrush" &&
              brush->children.size()==1 && brush->children[0].name==L"Color" && brush->children[0].writeType.empty(),
            "a live-assigned shared brush exposes its Color read-only");
        sharedBrush->color={0xFF,0xFF,0xA5,0};
        brushes.color=L"#FFFFA500";
        read(props);
        const auto changed=std::find_if(props.begin(),props.end(),[](const DevToolsReadProp& p){return p.name==L"Foreground";});
        check(changed!=props.end() && changed->value==L"#FFFFA500" && changed->liveResourceKey==L"SharedBrush" &&
              changed->liveResourceKind==(theme ? L"themeResource" : L"staticResource") &&
              changed->children.size()==1 && changed->children[0].writeType.empty(),
            "mutating the same shared brush retains its resource identity and read-only children");
        sharedBrush->fail=true;
        read(props);
        const auto unreadable=std::find_if(props.begin(),props.end(),[](const DevToolsReadProp& p){return p.name==L"Foreground";});
        check(unreadable!=props.end() && unreadable->valueState==L"unresolved" &&
              unreadable->liveResourceKey==L"SharedBrush" && unreadable->children.size()==1 &&
              unreadable->children[0].writeType.empty(),
            "a failed display read does not release ownership of the same shared resource object");
        sharedBrush->fail=false;
        brushes.brushHandle=903;
        read(props);
        const auto replaced=std::find_if(props.begin(),props.end(),[](const DevToolsReadProp& p){return p.name==L"Foreground";});
        check(replaced!=props.end() && replaced->liveResourceKey.empty() &&
              !DevToolsBindingRow_WasWrittenLive(wire,L"Foreground"),
            "replacing the resource object in the same theme drops the old resource identity");
        DevToolsBindingRow_ForgetLiveWrite(wire,L"Foreground");
    }
    brushes.brushHandle=902;
    DevToolsBindingRow_NoteLiveResourceWrite(wire,L"Foreground",true,L"SharedBrush");
    read(props);
    brushes.source=static_cast<BaseValueSource>(12); // Animation
    brushes.localBehindAnimation=true;
    read(props);
    check(DevToolsBindingRow_WasWrittenLive(wire,L"Foreground"),
        "a higher-precedence animation preserves ownership while the local resource value remains in the chain");
    brushes.localBehindAnimation=false;
    brushes.source=BaseValueSourceLocal;
    read(props);
    check(std::any_of(props.begin(),props.end(),[](const auto& p){return p.liveResourceKey==L"SharedBrush";}),
        "ending the animation restores the live resource label");
    brushes.source=BaseValueSourceDefault;
    read(props);
    check(!DevToolsBindingRow_WasWrittenLive(wire,L"Foreground"),
        "observing a cleared local value forgets the resource assignment");
    brushes.source=BaseValueSourceLocal;
    read(props);
    check(std::none_of(props.begin(),props.end(),[](const auto& p){return p.liveResourceKey==L"SharedBrush";}),
        "the app reusing the old resource object as a literal does not resurrect its resource key");
    DevToolsBindingRow_NoteLiveResourceWrite(wire,L"Foreground",true,L"SharedBrush");
    read(props);
    brushes.localBinding=true;
    read(props);
    check(!DevToolsBindingRow_WasWrittenLive(wire,L"Foreground"),
        "a local binding replacing the resource assignment also ends its ownership");
    brushes.localBinding=false;
    DevToolsBindingRow_NoteLiveWrite(wire,L"Foreground");
    read(props);
    const auto brush=std::find_if(props.begin(),props.end(),[](const DevToolsReadProp& p){return p.name==L"Foreground";});
    check(brush!=props.end() && brush->children.size()==1 && brush->children[0].writeType==L"Color",
        "a literal brush still exposes its Color editor");
    DevToolsBindingRow_ForgetLiveWrite(wire,L"Foreground");

    CornerRollbackTreeService corner(diagnostics);
    g_vts3=&corner;
    const std::wstring cornerXaml=WriteElementLineXaml(L"<Border CornerRadius=\"8\" />");
    DevToolsAuthored_Init(cornerXaml,0);
    g_testResourceLookup=[](InstanceHandle,const std::wstring&) { return winrt::box_value(L"incompatible"); };
    const auto cornerPrior=ReadPriorLocalValue(901,0,L"CornerRadius");
    check(cornerPrior.resourceRestorable && cornerPrior.objectRef && cornerPrior.object==905 &&
          winrt::unbox_value<DevToolsX::CornerRadius>(
              cornerPrior.objectRef.as<winrt::Windows::Foundation::IInspectable>())==DevToolsX::CornerRadius{8,8,8,8},
        "rollback captures the exact boxed CornerRadius when its local chain text is empty");
    error.clear();
    check(AssignResource(901,L"CornerRadius",L"WrongBrush",false,&error)==E_FAIL &&
          corner.radius==DevToolsX::CornerRadius{8,8,8,8} && error.find(L"previous value was kept")!=std::wstring::npos,
        "a rejected resource assignment restores CornerRadius 8 instead of leaving the cleared default");
    corner.readFails=true;
    const auto attempts=corner.resources;
    error.clear();
    check(AssignResource(901,L"CornerRadius",L"WrongBrush",false,&error)==kResourceWriteUnsafe &&
          corner.resources==attempts && error.find(L"was not changed")!=std::wstring::npos,
        "an unreadable boxed local value is refused before attempting a destructive resource write");
    corner.readFails=false;corner.restoreFails=true;
    error.clear();
    check(AssignResource(901,L"CornerRadius",L"WrongBrush",false,&error)==E_FAIL &&
          error.find(L"previous value was kept")==std::wstring::npos &&
          error.find(L"could not be preserved")!=std::wstring::npos,
        "a failed rollback never claims that the previous value was kept");
    RemoveElementLineXaml(cornerXaml);

    ConvertedResourceTreeService converted(diagnostics.text);
    g_vts3=&converted;
    converted.color=L"#FFD13438";
    const winrt::Windows::UI::Color accent{0xFF,0xD1,0x34,0x38};
    auto firstBrush=winrt::make_self<EffectiveBrush>();
    auto restoredBrush=winrt::make_self<EffectiveBrush>();
    firstBrush->color=restoredBrush->color=accent;
    diagnostics.values[902]=firstBrush.as<winrt::Windows::Foundation::IInspectable>();
    diagnostics.values[903]=restoredBrush.as<winrt::Windows::Foundation::IInspectable>();
    g_testResourceLookup=[accent](InstanceHandle,const std::wstring& key) {
        return key==L"ColorBrush" || key==L"RejectedColor" ? winrt::box_value(accent) : winrt::box_value(L"incompatible");
    };
    DevToolsBindingRow_NoteLiveResourceWrite(wire,L"Foreground",true,L"ColorBrush");
    read(props);
    error.clear();
    check(AssignResource(901,L"Foreground",L"WrongStyle",false,&error)==kResourceWrongType && converted.brushHandle==902,
        "known incompatible resources are rejected before touching the current Color ThemeResource");
    check(AssignResource(901,L"Foreground",L"RejectedColor",false,&error)==E_FAIL && converted.brushHandle==903,
        "rollback re-applies a Color ThemeResource as a new brush after the rejected assignment");
    read(props);
    check(std::any_of(props.begin(),props.end(),[](const auto& p) {
        return p.name==L"Foreground" && p.source==kDevToolsReadLiveEditSource &&
               p.liveResourceKind==L"themeResource" && p.liveResourceKey==L"ColorBrush";
    }),"the restored Color ThemeResource keeps its identity after its resolved brush handle changes");
    DevToolsBindingRow_ForgetLiveWrite(wire,L"Foreground");
    g_testResourceLookup={};

    DevToolsAuthored_Init(L"",0);
    RemoveElementLineXaml(unset);
    RemoveElementLineXaml(authored);
    RemoveElementLineXaml(propertyElement);
    RemoveElementLineXaml(content);
    RemoveElementLineXaml(otherChild);
    RemoveElementLineXaml(themed);
    g_slots.clear(); g_freeSlots.clear(); g_ihToSlot.clear();
    g_diag=nullptr;g_vts3=nullptr;
    winrt::uninit_apartment();
}

static void CheckSearchText(const std::function<void(bool,const char*)>& check)
{
    TextDiagnostics diagnostics;
    g_diag = &diagnostics;
    g_slots.clear(); g_freeSlots.clear(); g_ihToSlot.clear();
    g_type.clear(); g_nameOf.clear(); g_children.clear(); g_parent.clear();
    MintSlot_nolock(901);
    g_type[901] = L"TextBlock";
    g_nameOf[901] = L"Heading";
    SourceUri_SeedFromAdd_nolock(901, L"ms-appx:///MainPage.xaml", 1, 1);
    g_dispatcher = reinterpret_cast<IInspectable*>(1);
    g_testEnqueueUiOperation = [](void*, IUnknown* handler, bool* enqueued) {
        winrt::com_ptr<IDispatcherQueueHandler> callback;
        const HRESULT hr = handler->QueryInterface(IID_PPV_ARGS(callback.put()));
        *enqueued = SUCCEEDED(hr);
        return FAILED(hr) ? hr : callback->Invoke();
    };
    const auto count = [](const std::wstring& query, bool authored = false) {
        DevToolsJson result;
        if (!DevToolsJsonParse(CmdFind(query, authored), result)) return size_t(-1);
        const auto matches = result.Find(L"matches");
        return matches ? matches->arr.size() : size_t(-1);
    };
    for (bool block : {false, true}) {
        diagnostics.text.textBlock = block;
        diagnostics.text.text = std::wstring(60, L'x') + L" Today's intentions";
        check(count(L"INTENTIONS") == 1, "real TextBlock/TextBox text matches beyond the short row caption");
        check(count(L"MainPage.xaml") == 1 && count(L"Heading") == 1 && count(L"TextBlock") == 1,
            "text search preserves source, name and type matching");
        diagnostics.text.text.clear();
        check(count(L"intentions") == 0 && count(L"(bound)") == 0,
            "empty Text is not a synthetic binding caption");
        diagnostics.text.readResult = E_FAIL;
        check(count(L"intentions") == 0, "failed Text read does not fabricate a match");
        diagnostics.text.readResult = S_OK;
    }
    diagnostics.text.canRead = false;
    diagnostics.text.contentControl = true;
    diagnostics.text.content = winrt::box_value(12345);
    check(count(L"12345") == 1, "numeric Content uses the existing primitive reader");
    diagnostics.text.content = winrt::box_value(true);
    check(count(L"true") == 1, "boolean Content uses the existing primitive reader");
    diagnostics.text.content = winrt::box_value(L"Save changes");
    check(count(L"save changes") == 1, "string Content matches its actual value");
    diagnostics.text.content = nullptr;
    check(count(L"Save") == 0, "null Content is not text");
    InputTextBox objectContent;
    objectContent.text = L"not a primitive caption";
    winrt::copy_from_abi(diagnostics.text.content, static_cast<IInspectable*>(&objectContent));
    check(count(L"primitive caption") == 0 && objectContent.reads == 0,
        "object Content never executes an arbitrary getter or converter");
    diagnostics.text.content = nullptr;
    g_type.erase(901);
    check(CmdFind(L"Save", false) == L"ERR not-ready", "unrealized elements are not invented by search");
    check(diagnostics.text.refs == 1, "search releases every projected element reference");
    g_testEnqueueUiOperation = nullptr; g_dispatcher = nullptr; g_diag = nullptr;
    g_type.clear(); g_nameOf.clear(); SourceUri_Evict_nolock(901);
    g_slots.clear(); g_freeSlots.clear(); g_ihToSlot.clear();
}

struct EffectiveFont : winrt::implements<EffectiveFont, DevToolsXM::IFontFamily>
{
    winrt::hstring source;
    bool fail = false;
    winrt::hstring Source() const { if (fail) throw winrt::hresult_error(E_FAIL); return source; }
};
struct EffectiveDiagnostics : BindingDiagnostics
{
    winrt::Windows::Foundation::IInspectable value{nullptr};
    HRESULT STDMETHODCALLTYPE GetIInspectableFromHandle(InstanceHandle handle, IInspectable** out) override {
        *out = nullptr;
        if (handle != 902 || !value) return E_INVALIDARG;
        value.as<IInspectable>().copy_to(out);
        return S_OK;
    }
};
struct EffectiveTree : TextTreeService
{
    std::wstring name = L"FontFamily", type = L"Microsoft.UI.Xaml.Media.FontFamily";
    std::wstring declaringType, rawValue;
    bool bound = false;
    bool nullValue = false;
    bool reportHandle = true;
    BaseValueSource source = BaseValueSourceDefault;
    using TextTreeService::TextTreeService;
    HRESULT STDMETHODCALLTYPE GetProperty(InstanceHandle, unsigned int, InstanceHandle* out) override {
        *out = nullValue ? 0 : 902; return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetPropertyValuesChain(InstanceHandle h, unsigned int* sc, PropertyChainSource** sources,
        unsigned int* pc, PropertyChainValue** values) override {
        const HRESULT hr = TextTreeService::GetPropertyValuesChain(h, sc, sources, pc, values);
        if (FAILED(hr)) return hr;
        (*sources)[0].Source = source;
        for (unsigned i = 0; i < *pc; ++i) {
            auto& row = (*values)[i];
            SysFreeString(row.PropertyName); row.PropertyName = SysAllocString(name.c_str());
            SysFreeString(row.DeclaringType); row.DeclaringType = SysAllocString(declaringType.c_str());
            SysFreeString(row.Type); row.Type = SysAllocString(type.c_str());
            SysFreeString(row.ValueType); row.ValueType = SysAllocString(type.c_str());
            SysFreeString(row.Value); row.Value = SysAllocString(reportHandle ? L"902" : rawValue.c_str());
            row.MetadataBits = static_cast<MetadataBit>((reportHandle ? IsValueHandle : 0) |
                (bound ? IsValueBindingExpression : 0));
        }
        return S_OK;
    }
};
static void CheckEffectiveValues(const std::function<void(bool,const char*)>& check)
{
    winrt::init_apartment(winrt::apartment_type::multi_threaded);
    CheckSearchText(check);
    {
        InputTextBox owner;
        EffectiveTree tree(owner);
        tree.name = L"FontSize"; tree.type = L"Windows.Foundation.Double"; tree.reportHandle = false;
        g_vts3 = &tree;
        for (const auto* declaringType : {L"Microsoft.UI.Xaml.Controls.TextBlock",
                L"Microsoft.UI.Xaml.Controls.RichTextBlock", L"Microsoft.UI.Xaml.Controls.Control",
                L"Microsoft.UI.Xaml.Controls.ContentPresenter",
                L"Example.CustomControl", L""}) {
            tree.declaringType = declaringType;
            const bool mayInherit = tree.declaringType.rfind(L"Microsoft.UI.Xaml.Controls.", 0) == 0;
            for (const auto source : {BaseValueSourceDefault, BaseValueSourceLocal,
                    BaseValueSourceStyle, static_cast<BaseValueSource>(5)}) {
                tree.source = source;
                for (const auto* value : {L"14", L"26", L"32"}) {
                    tree.rawValue = value;
                    std::vector<DevToolsReadProp> props;
                    check(SUCCEEDED(ReadCuratedProps(901, &props, nullptr)) && props.size() == 1,
                        "FontSize provenance read succeeds");
                    if (props.size() != 1) continue;
                    const auto& prop = props[0];
                    const std::wstring expected = source == BaseValueSourceDefault
                        ? (mayInherit ? L"Default or inherited" : L"Default")
                        : source == BaseValueSourceLocal ? L"Local"
                        : source == BaseValueSourceStyle ? L"Style" : L"Inherited";
                    DevToolsJson json;
                    check(DevToolsJsonParse(DevToolsRead_SerializeProps(901, props, L"noSourceInfo"), json) &&
                        json.Find(L"props") && json.Find(L"props")->arr[0].GetString(L"origin") == expected &&
                        json.Find(L"props")->arr[0].GetString(L"value") == value,
                        "FontSize origin qualifies only known framework defaults, independently of the numeric value");
                    check(prop.source == (source == BaseValueSourceDefault ? L"Default" : expected) &&
                        prop.writeType == L"Double",
                        "FontSize keeps its raw source and write capability");
                    const auto card = ToCardRow(prop);
                    check(card.source == prop.source &&
                        card.chain.size() == 4 && card.chain[0].source == expected &&
                        card.chain[1].source == L"Default",
                        "inspector keeps raw source and qualifies only the winning chain entry");
                }
            }
        }
        tree.name = L"Width"; tree.declaringType = L"Microsoft.UI.Xaml.Controls.TextBlock";
        tree.source = BaseValueSourceDefault;
        std::vector<DevToolsReadProp> props;
        ReadCuratedProps(901, &props, nullptr);
        check(props.size() == 1 && !props[0].defaultMayBeInherited && props[0].source == L"Default",
            "an unrelated default property is not labeled as possibly inherited");
        g_vts3 = nullptr;
    }
    {
        InputTextBox owner;
        EffectiveTree tree(owner);
        EffectiveDiagnostics diag;
        g_diag = &diag; g_vts3 = &tree;
        diag.value=winrt::box_value(0.5);
        check(ResourceAssignmentMatches(901,0,L"Opacity",L"Double",winrt::box_value(0.5)),
            "a separately boxed scalar resource is confirmed by its value");
        diag.value=winrt::box_value(0.75);
        check(!ResourceAssignmentMatches(901,0,L"Opacity",L"Double",winrt::box_value(0.5)),
            "a synchronously replaced scalar cannot become the resource's first baseline");
        diag.value=winrt::box_value(0.5000002);
        check(!ResourceAssignmentMatches(901,0,L"Opacity",L"Double",winrt::box_value(0.5000001)),
            "resource confirmation compares exact numbers even when their displayed text is the same");
        diag.value=winrt::box_value(DevToolsX::Thickness{1,2,3,4.0000002});
        check(!ResourceAssignmentMatches(901,0,L"Margin",L"Microsoft.UI.Xaml.Thickness",
              winrt::box_value(DevToolsX::Thickness{1,2,3,4.0000001})),
            "resource confirmation does not round structured values either");
        auto convertedBrush=winrt::make_self<EffectiveBrush>();
        diag.value=convertedBrush.as<winrt::Windows::Foundation::IInspectable>();
        const auto colorResource=winrt::box_value(convertedBrush->color);
        check(ResourceAssignmentMatches(901,0,L"Foreground",L"Microsoft.UI.Xaml.Media.Brush",colorResource),
            "a Color resource converted to a solid brush is confirmed without rejecting WinUI's conversion");
        convertedBrush->opacity=0.5;
        check(!ResourceAssignmentMatches(901,0,L"Foreground",L"Microsoft.UI.Xaml.Media.Brush",colorResource),
            "matching color alone does not confirm a converted brush whose opacity was changed");
        auto read = [&] {
            std::vector<DevToolsReadProp> props;
            check(SUCCEEDED(ReadCuratedProps(901, &props, nullptr)) && props.size() == 1, "effective property read succeeds");
            return props.empty() ? DevToolsReadProp{} : props[0];
        };
        auto font = winrt::make_self<EffectiveFont>();
        diag.value = font.as<winrt::Windows::Foundation::IInspectable>();
        for (const auto source : {BaseValueSourceDefault, static_cast<BaseValueSource>(5)}) {
            tree.source = source;
            for (const bool handleReported : {true, false}) {
                tree.reportHandle = handleReported;
                for (const auto* token : {L"XamlAutoFontFamily", L"ms-appx:///Assets/Fonts/Custom.ttf#Custom", L"Arial, Consolas", L""}) {
                    font->source = token;
                    const auto row = read();
                    check(row.value == token && row.valueState.empty() && row.writeType.empty(),
                        "default/inherited FontFamily reads exact Source without inventing a write capability");
                    check(ToCardRow(row).value == token && ToCardRow(row).valueState.empty(),
                        "wire and inspector share effective font token including empty");
                }
            }
        }
        tree.reportHandle = true;
        font->fail = true;
        check(read().valueState == L"unresolved", "failed FontFamily Source is unavailable, not empty success");
        tree.name = L"Foreground"; tree.type = L"Microsoft.UI.Xaml.Media.Brush";
        auto brush = winrt::make_self<EffectiveBrush>();
        diag.value = brush.as<winrt::Windows::Foundation::IInspectable>();
        auto row = read();
        check(row.value == L"#80123456" && row.editKind == L"color", "solid brush reads typed Color including alpha");
        brush->fail = true;
        row = read();
        check(row.valueState == L"unresolved" && row.editKind == L"none",
            "failed brush read never invents transparent black");
        tree.name = L"Content"; tree.type = L"Windows.Foundation.Object";
        for (const bool bound : {false, true}) {
            tree.bound = bound;
            for (const auto* value : {L"", L"(bound)", L"{SolidColorBrush}", L"0", L"Hello"}) {
                diag.value = winrt::box_value(winrt::hstring(value));
                row = read();
                check(row.value == value && row.type == L"Windows.Foundation.String" && row.editKind == L"text",
                    "boxed Content String including placeholder-like literals is an effective primitive");
                check(row.valueState == (bound ? L"binding" : L""), "Content retains binding provenance separately from its value");
            }
        }
        tree.bound = false;
        diag.value = font.as<winrt::Windows::Foundation::IInspectable>();
        row = read();
        check(row.value != L"(bound)" && row.valueState == L"unresolved" && row.editKind == L"none",
            "complex unbound Content is not mislabeled as a binding");
        tree.bound = true;
        row = read();
        check(row.source == L"Binding" && row.valueState == L"unresolved",
            "complex bound Content preserves binding provenance without an editable placeholder");
        tree.nullValue = true;
        row = read();
        check(row.valueState == L"null" && row.value.empty(), "null bound Content differs from failed or complex reads");
        // The write contract: every type DevToolsRead_DeriveWriteType lets you write reads back as text, even when the
        // runtime leaves the chain's text empty (it does for CornerRadius), so a successful edit is confirmed.
        tree.nullValue = false; tree.bound = false; tree.reportHandle = false;
        namespace WF = winrt::Windows::Foundation;
        for (const auto& writable : DevToolsRead_ParsableTypes()) {
            if (writable == L"String") continue;  // "" is a real string value, not a failed read
            WF::IInspectable boxed{nullptr};
            std::wstring ns = L"Windows.Foundation.", expected;
            if (writable == L"Double") boxed = winrt::box_value(2.5), expected = L"2.5";
            else if (writable == L"Single") boxed = winrt::box_value(2.5f), expected = L"2.5";
            else if (writable == L"Int32") boxed = winrt::box_value(int32_t{7}), expected = L"7";
            else if (writable == L"Int64") boxed = winrt::box_value(int64_t{7}), expected = L"7";
            else if (writable == L"Boolean") boxed = winrt::box_value(true), expected = L"True";
            else if (writable == L"Thickness") boxed = winrt::box_value(DevToolsX::Thickness{1, 2, 3, 4}), ns = L"Microsoft.UI.Xaml.", expected = L"1,2,3,4";
            else if (writable == L"CornerRadius") boxed = winrt::box_value(DevToolsX::CornerRadius{4, 4, 4, 4}), ns = L"Microsoft.UI.Xaml.", expected = L"4,4,4,4";
            else if (writable == L"Point") boxed = winrt::box_value(WF::Point{1, 2}), expected = L"1,2";
            else if (writable == L"Vector2") boxed = winrt::box_value(WF::Numerics::float2{1, 2}), ns = L"Windows.Foundation.Numerics.", expected = L"1,2";
            else if (writable == L"Vector3") boxed = winrt::box_value(WF::Numerics::float3{1, 2, 3}), ns = L"Windows.Foundation.Numerics.", expected = L"1,2,3";
            std::string label; for (wchar_t ch : writable) label += static_cast<char>(ch);
            check(boxed != nullptr, ("contract test knows how to box writable type " + label).c_str());
            if (!boxed) continue;
            tree.name = L"Probe"; tree.type = ns + writable;
            diag.value = boxed;
            row = read();
            check(row.value == expected,
                ("writable " + label + " reads back its live value when the runtime's text is empty").c_str());
        }
        check(tree.writes == 0, "effective value reads never mutate the app");
        // An enum the diagnostics API does not list (the Microsoft.UI.Xaml.Controls ones, an app's own) is named from
        // the .winmd that defines it, and is editable without --type. Windows.UI.Xaml.Controls.ScrollBarVisibility stands
        // in for a Controls enum: it is not in this fake's GetEnums either, and its metadata ships with Windows.
        {
            namespace WUXC = winrt::Windows::UI::Xaml::Controls;
            const std::wstring enumType = L"Windows.UI.Xaml.Controls.ScrollBarVisibility";
            tree.name = L"VerticalScrollBarVisibility"; tree.type = enumType;
            for (const bool asNumber : {false, true}) {
                // Boxed as the enum, or as the bare Int32 a style hands back.
                diag.value = asNumber ? winrt::box_value(int32_t{3}) : winrt::box_value(WUXC::ScrollBarVisibility::Visible);
                row = read();
                check(row.value == L"Visible" && row.type == enumType,
                    "an enum GetEnums does not list reads as its member name, not empty or a type placeholder");
                check(row.editKind == L"enum" && row.writeType == enumType && row.enumValues.size() == 4,
                    "an enum outside the core namespace is editable by its full type name, so set-property needs no --type");
            }
            diag.value = winrt::box_value(int32_t{42});
            check(read().value == L"42", "a value the enum does not name reads as its number, never as nothing");
            std::wstring number;
            check(ReadBoxedEnum(reinterpret_cast<IInspectable*>(winrt::get_abi(winrt::box_value(WUXC::ScrollBarVisibility::Hidden))),
                    enumType, &number) && number == L"2",
                "an IReference<Enum> without IPropertyValue reads through the interface ID computed from the enum's name");
            DevToolsEnumTable flags;
            check(LoadEnumFromMetadata(L"Windows.Storage.FileAttributes", &flags) && flags.isUnsigned &&
                    std::find(flags.names.begin(), flags.names.end(), L"ReadOnly") != flags.names.end(),
                "a flags enum's members and unsigned base type come from its metadata");
            DevToolsEnumTable notEnum;
            check(!LoadEnumFromMetadata(L"Windows.Foundation.Uri", &notEnum), "a class is not mistaken for an enum");
            // `--fields HorizontalScrollBarVisibility` names an attached-style property without its owner.
            tree.name = L"ScrollViewer.HorizontalScrollBarVisibility";
            diag.value = winrt::box_value(int32_t{3});
            const std::set<std::wstring> wanted{ L"HorizontalScrollBarVisibility" };
            std::vector<DevToolsReadProp> fields;
            check(SUCCEEDED(ReadCuratedProps(901, &fields, nullptr, nullptr, &wanted)) && fields.size() == 1 &&
                    fields[0].name == L"HorizontalScrollBarVisibility" && fields[0].value == L"Visible",
                "a field named without its owner reads the one attached-style property it can mean");
            // search --fields prints what get-property prints: a structured value is its text, not a type placeholder.
            DevToolsReadProp size;
            size.name = L"ActualSize"; size.type = L"Windows.Foundation.Numerics.Vector2"; size.value = L"1264,906";
            size.fields = DevToolsRead_FieldLabels(size.type);
            const auto sizeJson = QueryValueJson(&size, size.name, L"");
            check(sizeJson.find(L"\"value\":\"1264,906\"") != std::wstring::npos && sizeJson.find(L"\"valueState\":\"value\"") != std::wstring::npos,
                "a field with a structured value reports it as text, as get-property does");
        }
        g_diag = nullptr; g_vts3 = nullptr;
    }
    winrt::uninit_apartment();
}

static bool BindingCallerScope()
{
    if (FAILED(CoInitializeEx(nullptr,COINIT_APARTMENTTHREADED))) return false;
    bool passed=true;
    for (bool failAcquire : {false,true}) {
        BindingDiagnostics diagnostics;
        diagnostics.failAcquire=failAcquire;
        g_diag=&diagnostics;
        g_slots.clear(); g_freeSlots.clear(); g_ihToSlot.clear();
        MintSlot_nolock(505);
        const auto wire=PackWire_nolock(505);
        g_observeAgileRelease=true; g_observedReleases=0;
        HRESULT before=E_UNEXPECTED, after=E_UNEXPECTED, uiResult=E_FAIL;
        DWORD callerId=0;
        std::wstring reply;
        std::thread ui([&] {
            uiResult=CoInitializeEx(nullptr,COINIT_APARTMENTTHREADED);
            if (FAILED(uiResult)) return;
            CoCreateFreeThreadedMarshaler(&diagnostics.object,diagnostics.object.marshaler.put());
            IUnknown* handler=nullptr;
            {
                std::unique_lock<std::mutex> lock(g_heldMutex);
                if(g_heldReady.wait_for(lock,std::chrono::seconds(3),[]{return g_heldHandler!=nullptr;})) {
                    handler=g_heldHandler; g_heldHandler=nullptr;
                }
            }
            if(handler) {
                IDispatcherQueueHandler* callback=nullptr;
                if(SUCCEEDED(handler->QueryInterface(IID_PPV_ARGS(&callback)))) {callback->Invoke();callback->Release();}
                handler->Release();
            }
            CoUninitialize();
        });
        std::thread caller([&] {
            callerId=GetCurrentThreadId();
            APTTYPE type; APTTYPEQUALIFIER qualifier;
            before=CoGetApartmentType(&type,&qualifier);
            reply=CmdBindingOp(wire,L"diagnose",L"Text",L"supplied");
            after=CoGetApartmentType(&type,&qualifier);
        });
        caller.join(); ui.join();
        const bool context=failAcquire ? g_observedReleases==0 : (g_observedReleases==1 && g_releaseThread==callerId
            && SUCCEEDED(g_releaseApartment) && g_releaseType==APTTYPE_MTA);
        const ULONG referenceCount=diagnostics.object.refs.load();
        const bool result=SUCCEEDED(uiResult) && before==CO_E_NOTINITIALIZED && after==CO_E_NOTINITIALIZED
            && context && referenceCount==1
            && (failAcquire ? reply==L"ERR not-found" : reply.find(L"unavailable")!=std::wstring::npos);
        std::ostringstream diagnostic;
        diagnostic << "Binding caller scope failAcquire=" << failAcquire
            << std::hex << std::uppercase << std::setfill('0')
            << " before=" << std::setw(8) << static_cast<ULONG>(before)
            << " release=" << std::setw(8) << static_cast<ULONG>(g_releaseApartment)
            << std::dec << " releaseType=" << g_releaseType
            << std::hex << " after=" << std::setw(8) << static_cast<ULONG>(after)
            << std::dec << " refs=" << referenceCount << " releases=" << g_observedReleases
            << " sameThread=" << (g_releaseThread==callerId) << " pass=" << result << '\n';
        std::fputs(diagnostic.str().c_str(), stdout);
        passed=passed && result;
        g_observeAgileRelease=false;
        diagnostics.object.marshaler=nullptr;
        g_diag=nullptr;
    }
    CoUninitialize();
    return passed;
}

static bool BindingCallerRejectsSta()
{
    CoInitializeEx(nullptr,COINIT_APARTMENTTHREADED);
    const auto oldDispatcher=g_dispatcher;
    g_dispatcher=nullptr;
    const auto wire=PackWire_nolock(505);
    const auto response=CmdBindingOp(wire,L"diagnose",L"Text",L"supplied");
    APTTYPE type; APTTYPEQUALIFIER qualifier;
    const HRESULT apartment=CoGetApartmentType(&type,&qualifier);
    const bool passed=response==L"ERR "+HrStr(RPC_E_CHANGED_MODE) && SUCCEEDED(apartment)
        && (type==APTTYPE_STA || type==APTTYPE_MAINSTA);
    std::wprintf(L"Binding STA init refusal=%s preservedSTA=%d pass=%d\n",response.c_str(),SUCCEEDED(apartment),passed);
    g_dispatcher=oldDispatcher;
    CoUninitialize();
    return passed;
}

static bool InitialBindingTimeout(bool running)
{
    BindingDiagnostics diagnostics;
    if (FAILED(CoCreateFreeThreadedMarshaler(&diagnostics.object, diagnostics.object.marshaler.put()))) return false;
    diagnostics.hold = running;
    g_diag = &diagnostics;
    g_slots.clear(); g_freeSlots.clear(); g_ihToSlot.clear();
    MintSlot_nolock(303);
    const auto wire = PackWire_nolock(303);
    std::wstring reply;
    const auto start = GetTickCount64();
    std::thread caller([&] { reply = CmdBindingOp(wire, L"diagnose", L"Text", L"supplied"); });
    IUnknown* handler = nullptr;
    {
        std::unique_lock<std::mutex> lock(g_heldMutex);
        if (g_heldReady.wait_for(lock, std::chrono::seconds(3), [] { return g_heldHandler != nullptr; })) {
            handler = g_heldHandler; g_heldHandler = nullptr;
        }
    }
    if (!handler) { caller.join(); g_diag=nullptr; return false; }
    auto invoke = [&] {
        CoInitializeEx(nullptr, COINIT_MULTITHREADED);
        IDispatcherQueueHandler* callback = nullptr;
        if (SUCCEEDED(handler->QueryInterface(IID_PPV_ARGS(&callback)))) {
            callback->Invoke(); callback->Release();
        }
        handler->Release();
        CoUninitialize();
    };
    std::thread ui;
    if (running) {
        ui = std::thread(invoke);
        if (WaitForSingleObject(diagnostics.entered, 3000) != WAIT_OBJECT_0) {
            SetEvent(diagnostics.finish); caller.join(); ui.join(); g_diag=nullptr; return false;
        }
    }
    caller.join();
    const auto elapsed = GetTickCount64() - start;
    SetEvent(diagnostics.finish);
    if (running) ui.join(); else invoke();
    const ULONG refs = diagnostics.object.refs.load();
    const bool safe = refs == 1 && diagnostics.calls == (running ? 1u : 0u)
        && elapsed >= 9500 && elapsed < 12000 && reply == L"ERR not-found";
    std::printf("Initial binding running=%d elapsed=%llu refs=%lu calls=%u safe=%d\n",
        running, elapsed, refs, diagnostics.calls, safe);
    // Observer storage stays allocated until all callbacks are joined, including the red control.
    while (diagnostics.object.refs > 1) diagnostics.object.Release();
    g_diag = nullptr;
    return safe;
}

static bool CompleteBindingRelay()
{
    BindingDiagnostics diagnostics;
    if (FAILED(CoCreateFreeThreadedMarshaler(&diagnostics.object, diagnostics.object.marshaler.put()))) return false;
    g_diag = &diagnostics;
    g_slots.clear(); g_freeSlots.clear(); g_ihToSlot.clear();
    MintSlot_nolock(404);
    const auto wire = PackWire_nolock(404);
    DevToolsBindingRow_NoteLiveWrite(wire, L"Text");
    bool passed = true;
    for (const wchar_t* op : {L"capture", L"restore"}) {
        const auto name = L"\\\\.\\pipe\\winapp-devtools-binding-" + std::to_wstring(GetCurrentProcessId());
        HANDLE pipe = CreateNamedPipeW(name.c_str(), PIPE_ACCESS_DUPLEX | FILE_FLAG_FIRST_PIPE_INSTANCE,
            PIPE_TYPE_BYTE | PIPE_WAIT, 1, 4096, 4096, 0, nullptr);
        if (pipe == INVALID_HANDLE_VALUE) { g_diag=nullptr; return false; }
        bool identity = false;
        std::thread peer([&] {
            CoInitializeEx(nullptr, COINIT_MULTITHREADED);
            if (ConnectNamedPipe(pipe, nullptr) || GetLastError() == ERROR_PIPE_CONNECTED) {
                auto exact = [&](void* value, DWORD bytes) {
                    auto target = static_cast<char*>(value);
                    while (bytes) {
                        DWORD got=0;
                        if (!ReadFile(pipe,target,bytes,&got,nullptr)||!got) return false;
                        target+=got; bytes-=got;
                    }
                    return true;
                };
                char header[9]; DWORD length=0;
                if (exact(header,9) && std::string(header,9)=="BINDING2\n" && exact(&length,4) && length <= 65536) {
                    std::vector<char> bytes(length);
                    if (exact(bytes.data(),length)) {
                        winrt::com_ptr<IStream> stream;
                        if (SUCCEEDED(CreateStreamOnHGlobal(nullptr,TRUE,stream.put()))) {
                            ULONG written=0; stream->Write(bytes.data(),length,&written);
                            LARGE_INTEGER zero{}; stream->Seek(zero,STREAM_SEEK_SET,nullptr);
                            winrt::com_ptr<IInspectable> object;
                            if (SUCCEEDED(CoUnmarshalInterface(stream.get(),__uuidof(IInspectable),object.put_void()))) {
                                auto original = static_cast<IInspectable*>(&diagnostics.object);
                                winrt::com_ptr<IUnknown> a, b;
                                original->QueryInterface(IID_PPV_ARGS(a.put()));
                                object->QueryInterface(IID_PPV_ARGS(b.put()));
                                identity = a.get() == b.get();
                            }
                        }
                        for (int i=0;i<3;++i) {
                            DWORD size=0;
                            if(!exact(&size,4)||size>65536) { identity=false;break; }
                            std::vector<char> field(size);
                            if(!exact(field.data(),size)) { identity=false;break; }
                        }
                    }
                }
                const char response[]="BINDING2 {\"state\":\"none\"}\n";
                DWORD sent=0; WriteFile(pipe,response,sizeof(response)-1,&sent,nullptr);
                FlushFileBuffers(pipe);
            }
            DisconnectNamedPipe(pipe);
            CoUninitialize();
        });
        std::wstring reply;
        std::thread caller([&] { reply=CmdBindingOp(wire,op,L"Text",L"supplied"); });
        IUnknown* handler=nullptr;
        {
            std::unique_lock<std::mutex> lock(g_heldMutex);
            if (g_heldReady.wait_for(lock,std::chrono::seconds(3),[]{return g_heldHandler!=nullptr;})) {
                handler=g_heldHandler; g_heldHandler=nullptr;
            }
        }
        if (handler) {
            IDispatcherQueueHandler* callback=nullptr;
            if(SUCCEEDED(handler->QueryInterface(IID_PPV_ARGS(&callback)))) {callback->Invoke();callback->Release();}
            handler->Release();
        }
        caller.join(); peer.join(); CloseHandle(pipe);
        const ULONG referenceCount=diagnostics.object.refs.load();
        passed = passed && handler && identity && reply == L"{\"state\":\"none\"}" && referenceCount == 1;
        std::wprintf(L"Actual binding op=%s acquired/resolved IUnknown same=%d baseline-refs=%lu\n",
            op,identity,referenceCount);
    }
    g_diag=nullptr;
    // The peer answered "none", not "restored": the edited value is still what the app shows.
    const bool keptEdit = DevToolsBindingRow_WasWrittenLive(wire, L"Text");
    DevToolsBindingRow_ForgetLiveWrite(wire, L"Text");
    return passed && keptEdit && diagnostics.calls==2;
}

struct GuestNegotiationDiagnostics : BindingDiagnostics {
    std::wstring initialization;
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** value) override {
        *value = nullptr;
        if (iid != IID_IUnknown && iid != __uuidof(IXamlDiagnostics)) return E_NOINTERFACE;
        *value = static_cast<IXamlDiagnostics*>(this);
        AddRef();
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetInitializationData(BSTR* value) override {
        *value = SysAllocStringLen(initialization.data(), static_cast<UINT>(initialization.size()));
        return *value ? S_OK : E_OUTOFMEMORY;
    }
};

static int GuestNegotiation(int argc, wchar_t** argv)
{
    // Exercise the shipping SetSite/init parser/immutable authority/Hello producer without a window or injection.
    GuestNegotiationDiagnostics diagnostics;
    DevToolsTap tap;
    for (int index = 2; index < argc; ++index) {
        // Model the UDK's 260-wchar packet using its actual CRT copy operation.
        wchar_t packet[MAX_PATH]{};
        auto previous = _set_thread_local_invalid_parameter_handler(
            [](const wchar_t*, const wchar_t*, const wchar_t*, unsigned int, uintptr_t) {});
        const int copied = wcscpy_s(packet, _countof(packet), argv[index]);
        _set_thread_local_invalid_parameter_handler(previous);
        std::fprintf(stderr, "modeled-udk-copy units=%zu errno=%d returned=%zu\n",
            wcslen(argv[index]), copied, wcslen(packet));
        diagnostics.initialization = packet;
        if (FAILED(tap.SetSite(&diagnostics))) return 2;
    }
    tap.SetSite(nullptr);
    const auto sibling = GuestSiblingWriterPath();
    std::fprintf(stderr, "writer-sibling=%d\n", !sibling.empty() && g_cliExe == sibling);
    std::fprintf(stderr, "comment-unavailable=%d\n", DevToolsOverlay_GuestCommentToken(L"", L"") == L"unavailable");
    DevToolsRpcRequest request{};
    request.method = L"DevTools.negotiate";
    request.hasId = true;
    request.idRaw = L"1";
    request.params.type = DevToolsJsonType::Object;
    const auto response = HandleRpc(nullptr, request);
    const int count = WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, response.data(),
        static_cast<int>(response.size()), nullptr, 0, nullptr, nullptr);
    if (!count) return 3;
    std::string bytes(count, '\0');
    if (!WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, response.data(),
        static_cast<int>(response.size()), bytes.data(), count, nullptr, nullptr)) return 3;
    return std::fwrite(bytes.data(), 1, bytes.size(), stdout) == bytes.size() ? 0 : 4;
}

#include "query-runtime-tests.inc"
#include "window-scope-runtime-tests.inc"

// ResolveResource answers S_OK for a missing key; the failure arrives on the resource-error callback and the lookup
// clears the property. Models both, plus the literal write the restore uses.
struct ResourceTreeService : TextTreeService {
    bool local = true;
    bool bound = false;
    std::wstring bindingId;
    std::wstring pending;
    std::vector<std::wstring> resolved;
    using TextTreeService::TextTreeService;
    HRESULT STDMETHODCALLTYPE GetProperty(InstanceHandle handle,unsigned int index,InstanceHandle* value) override {
        *value=0;
        if (handle!=901 || index!=0) return E_INVALIDARG;
        *value=904;return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetPropertyValuesChain(InstanceHandle handle,unsigned int* sc,PropertyChainSource** sources,
        unsigned int* pc,PropertyChainValue** values) override {
        const HRESULT hr=TextTreeService::GetPropertyValuesChain(handle,sc,sources,pc,values);
        if(SUCCEEDED(hr) && !local) (*values)[0].PropertyChainIndex=1;
        if(SUCCEEDED(hr) && bound) {
            (*values)[0].MetadataBits=static_cast<MetadataBit>(static_cast<long long>((*values)[0].MetadataBits)|0x10);
            if(!bindingId.empty()){ SysFreeString((*values)[0].Value); (*values)[0].Value=SysAllocString(bindingId.c_str()); }
        }
        // An animation shows its own value; the element's local value (the text) sits under it, overridden.
        if(SUCCEEDED(hr) && animated){
            auto* v=*values;
            (*sources)[1].Source=static_cast<BaseValueSource>(12);
            SysFreeString(v[0].Value); v[0].Value=SysAllocString(L"Animated");
            SysFreeString(v[0].ValueType); v[0].ValueType=SysAllocString(L"Windows.Foundation.String");
            v[0].MetadataBits=None; v[0].PropertyChainIndex=1;
            if(local && (bound || !text.text.empty())){
                SysFreeString(v[1].Value); v[1].Value=SysAllocString(bound ? L"{Binding}" : text.text.c_str());
                SysFreeString(v[1].ValueType); v[1].ValueType=SysAllocString(L"Windows.Foundation.String");
                v[1].Index=0; v[1].Overridden=true; v[1].PropertyChainIndex=0;
                v[1].MetadataBits=bound ? static_cast<MetadataBit>(0x10) : None;
            }
        }
        return hr;
    }
    bool animated = false;
    HRESULT STDMETHODCALLTYPE ResolveResource(InstanceHandle,LPCWSTR key,ResourceType,unsigned int) override {
        resolved.push_back(key);
        if(std::wstring(key)==L"Missing"){
            AcquireSRWLockExclusive(&g_resErrLock);++g_resErr.seq;ReleaseSRWLockExclusive(&g_resErrLock);
            local=false;text.text.clear();
            return S_OK;
        }
        // Like a TwoWay binding left in place: the value goes through it to the source, and the binding stays.
        if(bound){ text.text=L"from "+std::wstring(key); writtenThrough=true; return S_OK; }
        local=true;text.text=L"from "+std::wstring(key);
        return S_OK;
    }
    bool writtenThrough = false;
    HRESULT STDMETHODCALLTYPE CreateInstance(BSTR,BSTR value,InstanceHandle* out) override {pending=value;*out=0x5000;return S_OK;}
    HRESULT STDMETHODCALLTYPE SetProperty(InstanceHandle,InstanceHandle value,unsigned int) override {
        if(value!=0x5000) return E_INVALIDARG;
        local=true;text.text=pending;return S_OK;
    }
    HRESULT STDMETHODCALLTYPE ClearProperty(InstanceHandle,unsigned int) override {
        if(failClear) return E_FAIL;
        local=false;bound=false;text.text.clear();return S_OK;
    }
    bool failClear = false;
};

static void CheckResourceAssign(const std::function<void(bool,const char*)>& check)
{
    winrt::init_apartment(winrt::apartment_type::multi_threaded);
    ResourceDiagnostics diagnostics;
    ResourceTreeService tree(diagnostics.text);
    auto* previousDiagnostics=g_diag; auto* previousService=g_vts3;
    g_diag=&diagnostics;g_vts3=&tree;
    g_testResourceLookup=[](InstanceHandle,const std::wstring& key) { return winrt::box_value(L"from "+key); };
    g_slots.clear(); g_freeSlots.clear(); g_ihToSlot.clear(); g_nameOf.clear(); g_byName.clear(); g_type.clear();
    { std::lock_guard<std::mutex> lock(g_sessionEditsMutex); g_sessionEdits.clear(); }
    MintSlot_nolock(901);
    g_type[901]=L"Microsoft.UI.Xaml.Controls.TextBox"; g_nameOf[901]=L"Title";
    const auto handle=std::to_wstring(PackWire_nolock(901));
    g_dispatcher=reinterpret_cast<IInspectable*>(1);
    g_testEnqueueUiOperation=QueryEnqueue;
    DevToolsTrust_InitializePosture(DevToolsAccess::Mutation);
    auto assign=[&](const std::wstring& target,const wchar_t* key){
        DevToolsJson parsed;
        DevToolsJsonParse(HandleRpc(nullptr,DevToolsRpcParse(L"{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"Resource.assign\","
            L"\"params\":{"+target+L",\"prop\":\"Text\",\"key\":\""+key+L"\"}}")),parsed);
        return parsed;
    };

    diagnostics.text.text=L"Hello";
    auto missing=assign(L"\"handle\":\""+handle+L"\"",L"Missing");
    const DevToolsJson* error=missing.Find(L"error");
    check(error && error->GetString(L"message").find(L"'Missing' was not found")!=std::wstring::npos &&
        error->Find(L"data") && error->Find(L"data")->GetString(L"token")==L"resource-not-found",
        "Resource.assign reports an unknown key as an error even though ResolveResource answered S_OK");
    check(error && error->Find(L"data") && error->Find(L"data")->GetBool(L"restored",false) &&
        tree.local && diagnostics.text.text==L"Hello" && tree.pending==L"Hello",
        "and writes the previous literal back after the failed lookup cleared it");

    auto assigned=assign(L"\"name\":\"Title\"",L"Greeting");
    const DevToolsJson* result=assigned.Find(L"result");
    check(result && result->GetString(L"after")==L"from Greeting" && result->GetString(L"before")==L"Hello" &&
        result->GetString(L"kind")==L"staticResource" && !result->Find(L"previousKind"),
        "a key the app has is assigned by name, reporting the value before and after");
    {
        std::wstring kind, assignedKey;
        check(DevToolsBindingRow_LiveResource(std::stoull(handle), L"Text", &kind, &assignedKey) &&
            kind==L"staticResource" && assignedKey==L"Greeting",
            "the assignment is recorded as a DevTools resource, as set-property --resource records it");
    }
    const DevToolsJson* undoList=result ? result->Find(L"undo") : nullptr;
    const DevToolsJson* undo=undoList && undoList->type==DevToolsJsonType::Array && undoList->arr.size()==1 ? &undoList->arr[0] : nullptr;
    check(undo && undo->GetString(L"method")==L"HotReload.setProperty" && undo->Find(L"params") &&
        undo->Find(L"params")->GetString(L"value")==L"Hello" && undo->Find(L"params")->GetString(L"handle")==handle,
        "and answers with the literal write that undoes it, addressed by handle");

    tree.resolved.clear();
    auto again=assign(L"\"handle\":\""+handle+L"\"",L"Missing");
    check(again.Find(L"error") && tree.local && diagnostics.text.text==L"from Greeting" &&
        tree.resolved==std::vector<std::wstring>{L"Missing",L"Greeting"},
        "a failed key after an earlier assignment re-assigns that earlier key, not its resolved value");
    {
        // A missing key on a property an animation is showing puts back the element's own value under it.
        { std::lock_guard<std::mutex> lock(g_sessionEditsMutex); g_sessionEdits.clear(); }
        const std::wstring saved=diagnostics.text.text;
        diagnostics.text.text=L"Hello"; tree.local=true; tree.animated=true;
        auto animated=assign(L"\"handle\":\""+handle+L"\"",L"Missing");
        const DevToolsJson* data=animated.Find(L"error") ? animated.Find(L"error")->Find(L"data") : nullptr;
        check(data && data->GetString(L"token")==L"resource-not-found" && data->GetBool(L"restored",false) &&
            tree.local && diagnostics.text.text==L"Hello",
            "a missing key on an animated property puts back the value under the animation instead of clearing it");
        // A binding under the animation is protected like any binding: with no saved copy, an unconfirmed key is refused.
        tree.bound=true; tree.resolved.clear();
        auto boundUnder=assign(L"\"handle\":\""+handle+L"\"",L"Missing");
        check(boundUnder.Find(L"error") && boundUnder.Find(L"error")->Find(L"data") &&
            boundUnder.Find(L"error")->Find(L"data")->GetString(L"token")==L"resource-unconfirmed" && tree.bound && tree.resolved.empty(),
            "a missing key on an animated property whose own value is a binding leaves the binding in place");
        tree.bound=false;        tree.animated=false; diagnostics.text.text=saved; tree.local=true;
        { std::lock_guard<std::mutex> lock(g_sessionEditsMutex); g_sessionEdits.clear(); }
        assign(L"\"handle\":\""+handle+L"\"",L"Greeting");
    }
    auto chained=assign(L"\"handle\":\""+handle+L"\"",L"Other");
    const DevToolsJson* chainedList=chained.Find(L"result") ? chained.Find(L"result")->Find(L"undo") : nullptr;
    const DevToolsJson* chainedUndo=chainedList && chainedList->type==DevToolsJsonType::Array && chainedList->arr.size()==1 ? &chainedList->arr[0] : nullptr;
    check(chainedUndo && chainedUndo->GetString(L"method")==L"Resource.assign" &&
        chainedUndo->Find(L"params")->GetString(L"key")==L"Greeting",
        "and the undo of a second assignment re-assigns the first key");
    {
        // set-property --resource records only the DevTools write, not a session record; undo still names its key.
        { std::lock_guard<std::mutex> lock(g_sessionEditsMutex); g_sessionEdits.clear(); }
        auto afterCli=assign(L"\"handle\":\""+handle+L"\"",L"Greeting");
        const DevToolsJson* list=afterCli.Find(L"result") ? afterCli.Find(L"result")->Find(L"undo") : nullptr;
        const DevToolsJson* step=list && list->type==DevToolsJsonType::Array && list->arr.size()==1 ? &list->arr[0] : nullptr;
        check(step && step->GetString(L"method")==L"Resource.assign" && step->Find(L"params")->GetString(L"key")==L"Other",
            "a key assigned by another DevTools write is undone by key, not as the value it produced");
        assign(L"\"handle\":\""+handle+L"\"",L"Other");
    }

    const std::wstring beforeSecret=diagnostics.text.text;
    DevToolsJson secret;
    DevToolsJsonParse(HandleRpc(nullptr,DevToolsRpcParse(L"{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"Binding.install\","
        L"\"params\":{\"handle\":\""+handle+L"\",\"prop\":\"Text\",\"path\":\"Vm.Password\"}}")),secret);
    check(secret.Find(L"error") && secret.Find(L"error")->GetInt(L"code",0)==DevToolsErr::RefusedUnsafe &&
        secret.Find(L"error")->Find(L"data") && secret.Find(L"error")->Find(L"data")->GetString(L"token")==L"refused-secret" &&
        diagnostics.text.text==beforeSecret,
        "Binding.install refuses a path that reads a secret before touching the property, with its own token");
    for (const wchar_t* indexed : {L"Pairs[0].Value", L"Accounts[0].Pairs[1].Value", L"Items[0]"}) {
        DevToolsJson refusedIndexer;
        DevToolsJsonParse(HandleRpc(nullptr,DevToolsRpcParse(L"{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"Binding.install\","
            L"\"params\":{\"handle\":\""+handle+L"\",\"prop\":\"Text\",\"path\":\""+indexed+L"\"}}")),refusedIndexer);
        check(refusedIndexer.Find(L"error") && refusedIndexer.Find(L"error")->Find(L"data") &&
            refusedIndexer.Find(L"error")->Find(L"data")->GetString(L"token")==L"bad-path" && diagnostics.text.text==beforeSecret,
            "Binding.install refuses an indexed path, whose entries DevTools can't check for a password, before touching the property");
    }

    DevToolsJson listed;
    DevToolsJsonParse(HandleRpc(nullptr,DevToolsRpcParse(L"{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"Resource.list\","
        L"\"params\":{\"handle\":\""+handle+L"\",\"prop\":\"Text\"}}")),listed);
    const DevToolsJson* keys=listed.Find(L"result") ? listed.Find(L"result")->Find(L"keys") : nullptr;
    check(keys && keys->type==DevToolsJsonType::Array && listed.Find(L"result")->GetBool(L"partial",false),
        "Resource.list answers with a key list, partial when the element has no resource scope to search");
    DevToolsJson unknown;
    DevToolsJsonParse(HandleRpc(nullptr,DevToolsRpcParse(L"{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"Resource.list\","
        L"\"params\":{\"handle\":\""+handle+L"\",\"prop\":\"NoSuchProperty\"}}")),unknown);
    check(unknown.Find(L"error") && unknown.Find(L"error")->Find(L"data") &&
        unknown.Find(L"error")->Find(L"data")->GetString(L"token")==L"unknown-property",
        "and refuses a property the element does not have");
    {
        // Writing the XAML value back over the wire makes the property read as XAML again, not as a DevTools edit.
        tree.local=true; tree.bound=false; diagnostics.text.text=L"Authored";
        { std::lock_guard<std::mutex> lock(g_sessionEditsMutex); g_sessionEdits.clear(); }
        DevToolsBindingRow_ForgetLiveWrite(std::stoull(handle), L"Text");
        g_protocolOriginals.clear();
        g_testAuthoredLiteral=true;
        auto write=[&](const wchar_t* text){
            HandleRpc(nullptr,DevToolsRpcParse(L"{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"HotReload.setProperty\","
                L"\"params\":{\"handle\":\""+handle+L"\",\"prop\":\"Text\",\"type\":\"String\",\"value\":\""+text+L"\"}}"));
        };
        write(L"Edited");
        const bool marked=DevToolsBindingRow_WasWrittenLive(std::stoull(handle), L"Text");
        write(L"Authored");
        check(marked && !DevToolsBindingRow_WasWrittenLive(std::stoull(handle), L"Text") && diagnostics.text.text==L"Authored",
            "a protocol write that puts the XAML value back drops the DevTools mark, so the property reads as XAML");
        g_protocolOriginals.clear();
        g_testAuthoredLiteral=false;
        DevToolsReadProp themed; themed.name=L"Text"; themed.source=L"Local"; themed.value=L"Caption";
        themed.authoredKind=L"themeResource";
        DevToolsReadProp literal=themed; literal.authoredKind=L"literal";
        DevToolsReadProp unknownSource=themed; unknownSource.authoredKind.clear();
        check(ProtocolOriginalEligible(literal) && !ProtocolOriginalEligible(themed) && !ProtocolOriginalEligible(unknownSource),
            "only a XAML literal is remembered; writing a ThemeResource's current text back keeps the DevTools mark");
    }
    { std::lock_guard<std::mutex> lock(g_sessionEditsMutex); g_sessionEdits.clear(); }
    g_testEnqueueUiOperation=nullptr; g_dispatcher=nullptr;
    g_slots.clear(); g_freeSlots.clear(); g_ihToSlot.clear(); g_nameOf.clear(); g_type.clear();
    g_diag=previousDiagnostics; g_vts3=previousService;
    g_testResourceLookup={};
    winrt::uninit_apartment();
}

// Stands in for the managed agent's pipe: answers each binding op with `answer(op)` and records the ops it saw.
struct FakeBindingAgent {
    std::function<std::wstring(const std::wstring&)> answer;
    std::vector<std::wstring> ops;
    std::mutex mutex;
    std::atomic<bool> stopping{false};
    std::wstring name=L"\\\\.\\pipe\\winapp-devtools-binding-"+std::to_wstring(GetCurrentProcessId());
    HANDLE pipe=INVALID_HANDLE_VALUE;
    std::thread thread;
    explicit FakeBindingAgent(std::function<std::wstring(const std::wstring&)> reply):answer(std::move(reply)) {
        pipe=CreateNamedPipeW(name.c_str(),PIPE_ACCESS_DUPLEX|FILE_FLAG_FIRST_PIPE_INSTANCE,PIPE_TYPE_BYTE|PIPE_WAIT,1,4096,4096,0,nullptr);
        if(pipe!=INVALID_HANDLE_VALUE) thread=std::thread([this]{Serve();});
    }
    ~FakeBindingAgent() {
        if(pipe==INVALID_HANDLE_VALUE) return;
        stopping=true;
        HANDLE wake=CreateFileW(name.c_str(),GENERIC_READ|GENERIC_WRITE,0,nullptr,OPEN_EXISTING,0,nullptr);
        if(wake!=INVALID_HANDLE_VALUE) CloseHandle(wake);
        thread.join();
        CloseHandle(pipe);
    }
    std::vector<std::wstring> Ops() { std::lock_guard<std::mutex> lock(mutex); return ops; }
    bool Exact(void* value,DWORD bytes) {
        auto target=static_cast<char*>(value);
        while(bytes){ DWORD got=0; if(!ReadFile(pipe,target,bytes,&got,nullptr)||!got) return false; target+=got; bytes-=got; }
        return true;
    }
    bool Field(std::string* out) {
        DWORD size=0;
        if(!Exact(&size,4)||size>65536) return false;
        out->assign(size,'\0');
        return !size || Exact(out->data(),size);
    }
    void Serve() {
        while(!stopping) {
            if(!ConnectNamedPipe(pipe,nullptr) && GetLastError()!=ERROR_PIPE_CONNECTED) break;
            char header[9]; DWORD length=0; std::string op,prop,authored;
            if(!stopping && Exact(header,9) && std::string(header,9)=="BINDING2\n" && Exact(&length,4) && length<=65536) {
                std::vector<char> packet(length);
                if(Exact(packet.data(),length) && Field(&op) && Field(&prop) && Field(&authored)) {
                    const std::wstring wide(op.begin(),op.end());
                    { std::lock_guard<std::mutex> lock(mutex); ops.push_back(wide); }
                    const std::string reply="BINDING2 "+DevToolsToUtf8(answer(wide))+"\n";
                    DWORD sent=0; WriteFile(pipe,reply.data(),static_cast<DWORD>(reply.size()),&sent,nullptr);
                    FlushFileBuffers(pipe);
                }
            }
            DisconnectNamedPipe(pipe);
        }
    }
};

// Runs each UI turn on its own thread, so the binding relay (which refuses to run on the UI thread) can be reached.
static HRESULT AgentThreadEnqueue(void*,IUnknown* handler,bool* enqueued)
{
    IDispatcherQueueHandler* callback=nullptr;
    const HRESULT hr=handler->QueryInterface(IID_PPV_ARGS(&callback));
    if(FAILED(hr)) return hr;
    *enqueued=true;
    std::thread([callback]{
        const HRESULT com=CoInitializeEx(nullptr,COINIT_MULTITHREADED);
        callback->Invoke(); callback->Release();
        if(SUCCEEDED(com)) CoUninitialize();
    }).detach();
    return S_OK;
}

static std::function<void(InstanceHandle,const std::wstring&)> g_bindingInstallFake;
static std::wstring g_bindingInstallMode;
static std::wstring g_bindingInstallAnswer;
static std::wstring FakeBindingInstall(InstanceHandle ih,const std::wstring& prop,const std::wstring& path,const std::wstring& mode)
{
    g_bindingInstallMode=mode;
    if(g_bindingInstallFake) g_bindingInstallFake(ih,path);
    return g_bindingInstallAnswer;
}

static void CheckBindingEdits(const std::function<void(bool,const char*)>& check)
{
    winrt::init_apartment(winrt::apartment_type::multi_threaded);
    ResourceDiagnostics diagnostics;
    ResourceTreeService tree(diagnostics.text);
    auto* previousDiagnostics=g_diag; auto* previousService=g_vts3;
    g_diag=&diagnostics;g_vts3=&tree;
    g_testResourceLookup=[](InstanceHandle,const std::wstring& key) { return winrt::box_value(L"from "+key); };
    g_slots.clear(); g_freeSlots.clear(); g_ihToSlot.clear(); g_nameOf.clear(); g_byName.clear(); g_type.clear();
    { std::lock_guard<std::mutex> lock(g_sessionEditsMutex); g_sessionEdits.clear(); }
    MintSlot_nolock(901);
    g_type[901]=L"Microsoft.UI.Xaml.Controls.TextBox"; g_nameOf[901]=L"Title";
    const auto handle=std::to_wstring(PackWire_nolock(901));
    g_dispatcher=reinterpret_cast<IInspectable*>(1);
    g_testEnqueueUiOperation=QueryEnqueue;
    g_testBindingInstall=FakeBindingInstall;
    DevToolsTrust_InitializePosture(DevToolsAccess::Mutation);
    auto call=[](const std::wstring& method,const std::wstring& params){
        DevToolsJson parsed;
        DevToolsJsonParse(HandleRpc(nullptr,DevToolsRpcParse(L"{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\""+method+
            L"\",\"params\":{"+params+L"}}")),parsed);
        return parsed;
    };
    auto token=[](const DevToolsJson& reply){
        const DevToolsJson* error=reply.Find(L"error");
        return error && error->Find(L"data") ? error->Find(L"data")->GetString(L"token") : std::wstring();
    };
    // The relay needs an MTA caller that is not the UI thread, as a pipe connection thread is.
    auto callAgent=[&call](const std::wstring& method,const std::wstring& params){
        DevToolsJson reply;
        std::thread caller([&]{ reply=call(method,params); });
        caller.join();
        return reply;
    };
    const std::wstring target=L"\"handle\":\""+handle+L"\",\"prop\":\"Text\"";

    // A successful install, with no managed agent to ask about secrets.
    diagnostics.text.text=L"Hello"; tree.local=true;
    g_bindingInstallFake=[&](InstanceHandle,const std::wstring& path){
        diagnostics.text.text=L"bound "+path;
        tree.bound=true; tree.bindingId=L"expr-1";
    };
    g_bindingInstallAnswer=L"{\"state\":\"bound\",\"bound\":\"True\",\"after\":\"expr-1\"}";
    auto installed=call(L"Binding.install",target+L",\"path\":\"Vm.Title\",\"mode\":\"twoway\"");
    const DevToolsJson* result=installed.Find(L"result");
    const DevToolsJson* undo=result ? result->Find(L"undo") : nullptr;
    check(result && result->GetString(L"state")==L"bound" && result->GetString(L"before")==L"Hello" &&
        result->GetString(L"after")==L"bound Vm.Title" && result->GetString(L"mode")==L"TwoWay" && g_bindingInstallMode==L"TwoWay",
        "Binding.install reports the value the new binding produces, and takes mode in any letter case");
    check(undo && undo->type==DevToolsJsonType::Array && undo->arr.size()==2 &&
        undo->arr[0].GetString(L"method")==L"HotReload.clearProperty" &&
        undo->arr[1].GetString(L"method")==L"HotReload.setProperty" && undo->arr[1].Find(L"params")->GetString(L"value")==L"Hello" &&
        result->GetString(L"warning").find(L"prior managed capture")==std::wstring::npos,
        "and its undo clears the binding before writing the literal back; the warning has no window-only note");
    {
        auto got=call(L"Property.get",L"\"handle\":\""+handle+L"\"");
        const DevToolsJson* gotProps=got.Find(L"result") ? got.Find(L"result")->Find(L"props") : nullptr;
        const DevToolsJson* textRow=nullptr;
        if (gotProps && gotProps->type==DevToolsJsonType::Array) {
            for (const auto& entry : gotProps->arr) {
                if (entry.GetString(L"name")==L"Text") { textRow=&entry; break; }
            }
        }
        check(textRow && textRow->GetString(L"valueSource")==kDevToolsReadLiveEditSource &&
              textRow->GetString(L"origin").rfind(kDevToolsReadLiveEditSource,0)==0,
            "Property.get after Binding.install credits DevTools instead of any prior XAML binding");
        // A literal write through a surviving TwoWay binding must keep DevTools binding provenance.
        auto writeThrough=call(L"HotReload.setProperty",target+L",\"value\":\"Edited\"");
        check(writeThrough.Find(L"result")!=nullptr && diagnostics.text.text==L"Edited",
            "HotReload.setProperty writes through a TwoWay installed binding");
        auto afterWrite=call(L"Property.get",L"\"handle\":\""+handle+L"\"");
        const DevToolsJson* afterProps=afterWrite.Find(L"result") ? afterWrite.Find(L"result")->Find(L"props") : nullptr;
        const DevToolsJson* afterRow=nullptr;
        if (afterProps && afterProps->type==DevToolsJsonType::Array) {
            for (const auto& entry : afterProps->arr) {
                if (entry.GetString(L"name")==L"Text") { afterRow=&entry; break; }
            }
        }
        check(afterRow && afterRow->GetString(L"valueSource")==kDevToolsReadLiveEditSource &&
              afterRow->GetString(L"origin").rfind(kDevToolsReadLiveEditSource,0)==0,
            "Property.get keeps DevTools provenance after a literal write through a TwoWay installed binding");
    }
    tree.bound=false; tree.bindingId.clear();
    DevToolsBindingRow_ForgetLiveBinding(PackWire_nolock(901),L"Text");
    DevToolsBindingRow_ForgetLiveWrite(PackWire_nolock(901),L"Text");

    // Wrong JSON types are refused before anything is touched.
    diagnostics.text.text=L"Hello";
    for (const wchar_t* bad : {L",\"path\":\"Vm.Title\",\"mode\":null", L",\"path\":true", L",\"path\":\"Vm.Title\",\"mode\":\"Sideways\""})
        check(token(call(L"Binding.install",target+bad))==L"bad-args" && diagnostics.text.text==L"Hello",
            "Binding.install refuses a mode or path of the wrong type or value");
    check(token(call(L"Binding.install",L"\"handle\":7,\"prop\":\"Text\",\"path\":\"Vm.Title\""))==L"bad-args",
        "and a numeric handle");

    // An install the runtime refused is an error, not a result.
    g_bindingInstallFake=nullptr;
    g_bindingInstallAnswer=L"{\"state\":\"unavailable\",\"reason\":\"the XAML runtime refused the binding\"}";
    auto refused=call(L"Binding.install",target+L",\"path\":\"Vm.Title\"");
    check(token(refused)==L"binding-unavailable" && refused.Find(L"error")->GetInt(L"code",0)==DevToolsErr::CapabilityUnsupported &&
        refused.Find(L"error")->GetString(L"message").find(L"refused the binding")!=std::wstring::npos && diagnostics.text.text==L"Hello",
        "a binding the runtime would not install is reported as an error that says why");
    // The property may have changed without ending in the new binding: put back what was there.
    g_bindingInstallFake=[&](InstanceHandle,const std::wstring& path){ diagnostics.text.text=L"bound "+path; };
    g_bindingInstallAnswer=L"{\"state\":\"bound\",\"bound\":\"True\",\"after\":\"x\",\"uncertain\":\"the XAML runtime reported an error while setting it\"}";
    auto uncertain=call(L"Binding.install",target+L",\"path\":\"Vm.Draft\"");
    check(token(uncertain)==L"binding-unavailable" && !uncertain.Find(L"result") &&
        uncertain.Find(L"error")->Find(L"data")->GetBool(L"restored",false) && diagnostics.text.text==L"Hello" &&
        uncertain.Find(L"error")->GetString(L"message").find(L"Nothing was changed")==std::wstring::npos,
        "an install that errored but may have changed the property puts the previous value back and says so");
    // An uncertain install over an uncaptured existing XAML binding must not relabel the app's binding as DevTools.
    tree.bound=true; tree.bindingId=L"app-xaml-binding";
    g_bindingInstallFake=nullptr;
    g_bindingInstallAnswer=L"{\"state\":\"bound\",\"bound\":\"True\",\"after\":\"app-xaml-binding\",\"uncertain\":\"the XAML runtime reported an error while setting it\"}";
    auto uncertainOverBinding=call(L"Binding.install",target+L",\"path\":\"Vm.Draft\"");
    check(token(uncertainOverBinding)==L"binding-unavailable",
        "an uncertain install over an uncaptured XAML binding returns an error");
    {
        auto got=call(L"Property.get",L"\"handle\":\""+handle+L"\"");
        const DevToolsJson* gotProps=got.Find(L"result") ? got.Find(L"result")->Find(L"props") : nullptr;
        const DevToolsJson* textRow=nullptr;
        if (gotProps && gotProps->type==DevToolsJsonType::Array) {
            for (const auto& entry : gotProps->arr) {
                if (entry.GetString(L"name")==L"Text") { textRow=&entry; break; }
            }
        }
        check(textRow && textRow->GetString(L"valueSource")==L"Binding",
            "an uncertain Binding.install does not relabel the app's own XAML binding as DevTools");
    }
    tree.bound=false; tree.bindingId.clear();
    g_bindingInstallAnswer=L"{\"state\":\"bound\",\"bound\":\"False\",\"after\":\"\",\"uncertain\":\"the property did not show a binding afterwards\"}";
    auto vanished=call(L"Binding.install",target+L",\"path\":\"Vm.Draft\"");
    check(token(vanished)==L"binding-unavailable" && vanished.Find(L"error")->Find(L"data")->GetBool(L"restored",false) &&
        diagnostics.text.text==L"Hello",
        "and so does a set that succeeded but left no binding to read back");
    tree.bound=true;
    g_bindingInstallAnswer=L"{\"state\":\"bound\",\"bound\":\"True\",\"after\":\"x\",\"uncertain\":\"the XAML runtime reported an error while setting it\"}";
    auto either=call(L"Binding.install",target+L",\"path\":\"Vm.Draft\"");
    check(token(either)==L"binding-unavailable" && !either.Find(L"error")->Find(L"data")->GetBool(L"restored",true) &&
        either.Find(L"error")->GetString(L"message").find(L"may show either binding")!=std::wstring::npos,
        "without a saved copy of an app binding, it says the property may show either binding instead of claiming no change");
    tree.bound=false; diagnostics.text.text=L"Hello"; tree.local=true; g_bindingInstallFake=nullptr;

    // A bound property with no saved copy of its binding (no agent): only a key the inspector can see is tried.
    tree.bound=true; tree.resolved.clear();
    auto unconfirmed=call(L"Resource.assign",target+L",\"key\":\"Missing\"");
    check(token(unconfirmed)==L"resource-unconfirmed" && tree.resolved.empty() && tree.bound && diagnostics.text.text==L"Hello",
        "Resource.assign does not risk an app binding it could not save on a key it cannot find");
    tree.bound=false;

    check(token(call(L"Binding.walk",target+L",\"path\":5"))==L"bad-args", "Binding.walk refuses a path that is not a string");
    for (const wchar_t* secretPath : {L"Creds.Password.Value", L"AdminPassword.Value", L"Settings[DbPassword]"}) {
        auto secretWalk=call(L"Binding.walk",target+L",\"path\":\""+secretPath+L"\"");
        check(token(secretWalk)==L"refused-secret" && secretWalk.Find(L"error")->GetInt(L"code",0)==DevToolsErr::RefusedUnsafe &&
            !secretWalk.Find(L"result"),
            "Binding.walk refuses a proposed path through a secret before walking it, as Binding.install does");
    }
    auto badPath=call(L"Binding.walk",target+L",\"path\":\"Vm..Title\"");
    check(badPath.Find(L"result") && badPath.Find(L"result")->GetString(L"state")==L"bad-path" &&
        !badPath.Find(L"result")->GetBool(L"resolves",true),
        "and answers a malformed proposed path as not resolving, without walking it");

    // With a managed agent: secrets the path does not name, held originals and source writes.
    g_testEnqueueUiOperation=AgentThreadEnqueue;
    {
        // The app's second root (a window or popup) stops answering after its button was described as stepOne.
        static bool secondRootAnswers=false;
        static int asked=0;
        FakeBindingAgent agent([](const std::wstring& op) -> std::wstring {
            if(op!=L"reactor") return L"{\"state\":\"none\"}";
            return asked++%2==0 || secondRootAnswers ? L"{\"state\":\"ok\",\"nodes\":[],\"files\":[]}" : L"{\"state\":\"unavailable\",\"reason\":\"the app UI thread did not respond\"}";
        });
        MintSlot_nolock(902); g_type[902]=L"Microsoft.UI.Xaml.Controls.Button"; diagnostics.values[902]=winrt::box_value(L"button");
        const auto reactorStatus=[](bool present){
            std::lock_guard<std::mutex> lock(g_reactorStatusLock);
            g_reactorStatus=TapReactorStatus{};
            g_reactorStatus.present=present;
            if(present){ g_reactorStatus.agent=L"ok"; g_reactorStatus.annotations=L"agent"; }
            g_reactorStatusAt=present ? GetTickCount64() : 0;
        };
        const auto remember=[](bool stepOne){
            ReactorAnnotation button;
            button.wire=PackWire_nolock(902); button.element=L"Button"; button.name=L"stepOne";
            AcquireSRWLockExclusive(&g_reactorAuthoredLock);
            g_reactorAnnotations.clear();
            if(stepOne) g_reactorAnnotations[902]=button;
            ReleaseSRWLockExclusive(&g_reactorAuthoredLock);
        };
        const auto find=[&]{ reactorStatus(true); return callAgent(L"VisualTree.find",L"\"query\":\"stepOne\""); };
        remember(true);
        check(token(find())==L"names-not-current" && asked==2,
            "a search fails when one of the app's roots did not answer and its elements' names could not be read again");
        remember(false);
        const auto truncated=[&]{ const auto reply=find(); const auto* result=reply.Find(L"result"); return !result ? -1 : result->GetBool(L"truncated",false) ? 1 : 0; };
        check(truncated()==1, "a root that never answered does not stop searches, but finding nothing is not proof the element is gone");
        reactorStatus(true); asked=0; g_mutatedHandle=0;
        const auto write=callAgent(L"Property.setQuery",L"\"with\":[\"key==save\"],\"property\":\"Text\",\"value\":\"Changed\"");
        check(write.Find(L"result") && write.Find(L"result")->GetBool(L"truncated",false) && !write.Find(L"result")->GetBool(L"ok",true) && g_mutatedHandle==0,
            "and a write by key is refused, because the root that did not answer may hold another match");
        secondRootAnswers=true;
        remember(true);
        check(truncated()==0, "and once every root answers, searches are complete again");

        // The UI thread misses one turn before anything was described (finding the roots, or reading what Reactor
        // published on the controls): "no match" would let wait-for --gone say gone.
        static int missedTurn=0;
        g_testEnqueueUiOperation=[](void* queue,IUnknown* handler,bool* enqueued){
            return --missedTurn==0 ? E_FAIL : AgentThreadEnqueue(queue,handler,enqueued);
        };
        for(const int turn : {1,2}) {
            missedTurn=turn;
            remember(false);
            check(token(find())==L"names-not-current", "a first search fails when the app's UI thread did not answer");
        }
        g_testEnqueueUiOperation=AgentThreadEnqueue;
        reactorStatus(false);
        g_reactorKnownAbsent.store(false);
        FreeSlot_nolock(902); g_type.erase(902); diagnostics.values.erase(902);
    }
    {
        FakeBindingAgent agent([](const std::wstring& op) -> std::wstring {
            if(op==L"diagnose") return L"{\"state\":\"evaluated\",\"redacted\":true}";
            return L"{\"state\":\"none\"}";
        });
        diagnostics.text.text=L"Hello";
        g_bindingInstallFake=[&](InstanceHandle,const std::wstring&){ diagnostics.text.text=L"Login { User = ada, Password = hunter2 }"; };
        g_bindingInstallAnswer=L"{\"state\":\"bound\",\"bound\":\"True\",\"after\":\"expr-2\"}";
        auto leak=callAgent(L"Binding.install",target+L",\"path\":\"CurrentLogin\"");
        check(token(leak)==L"refused-secret" && leak.Find(L"error")->Find(L"data")->GetBool(L"restored",false) &&
            diagnostics.text.text==L"Hello" && leak.Find(L"error")->GetString(L"message").find(L"hunter2")==std::wstring::npos &&
            agent.Ops().empty(),
            "Binding.install puts the old value back when the new value's text prints a password, with no agent needed");
        g_bindingInstallFake=[&](InstanceHandle,const std::wstring&){ diagnostics.text.text=L""; };
        auto later=callAgent(L"Binding.install",target+L",\"path\":\"Selected\"");
        check(token(later)==L"refused-secret" && diagnostics.text.text==L"Hello" &&
            agent.Ops()==std::vector<std::wstring>{L"diagnose"},
            "and when the agent redacts it, as for a member that is null now but holds a password-printing type");
    }
    {
        // A loaded agent that can't answer (a timeout, an oversized reply) is no check at all, so the install goes.
        std::wstring diagnoseAnswer=L"{\"state\":\"unavailable\",\"reason\":\"the binding transfer timed out\"}";
        FakeBindingAgent agent([&](const std::wstring& op) -> std::wstring {
            return op==L"diagnose" ? diagnoseAnswer : std::wstring(L"{\"state\":\"none\"}");
        });
        diagnostics.text.text=L"Hello"; tree.local=true; tree.bound=false;
        g_bindingInstallFake=[&](InstanceHandle,const std::wstring&){ diagnostics.text.text=L"System.Collections.Generic.Dictionary`2"; };
        g_bindingInstallAnswer=L"{\"state\":\"bound\",\"bound\":\"True\",\"after\":\"expr-7\"}";
        auto unanswered=callAgent(L"Binding.install",target+L",\"path\":\"Creds\"");
        check(token(unanswered)==L"binding-unavailable" && unanswered.Find(L"error")->Find(L"data")->GetBool(L"restored",false) &&
            diagnostics.text.text==L"Hello",
            "Binding.install does not keep a binding the loaded agent could not check, and puts the old value back");
        diagnoseAnswer=L"{\"state\":\"unavailable\",\"reason\":\"'Text' is not a dependency property on TextBox\"}";
        check(callAgent(L"Binding.install",target+L",\"path\":\"Title\"").Find(L"result")!=nullptr,
            "CONTROL: a property the agent can't see gets the text check alone, as in an app without the agent");
    }
    {
        // A secret refused over a binding DevTools installed earlier: the rollback reinstalls that binding and does
        // not save the refused one as the app's original.
        FakeBindingAgent agent([](const std::wstring&) -> std::wstring { return L"{\"state\":\"none\"}"; });
        diagnostics.text.text=L"Hello"; tree.bound=false; tree.local=true;
        g_bindingInstallFake=[&](InstanceHandle,const std::wstring& path){
            diagnostics.text.text=path==L"Current" ? L"Login { User = ada, Password = hunter2 }" : L"bound "+path;
            tree.bound=true;
        };
        g_bindingInstallAnswer=L"{\"state\":\"bound\",\"bound\":\"True\",\"after\":\"bound Name\"}";
        auto first=callAgent(L"Binding.install",target+L",\"path\":\"Name\"");
        check(first.Find(L"result") && diagnostics.text.text==L"bound Name", "a first install over a literal");
        auto secretOverInstalled=callAgent(L"Binding.install",target+L",\"path\":\"Current\"");
        const auto ops=agent.Ops();
        check(token(secretOverInstalled)==L"refused-secret" && secretOverInstalled.Find(L"error")->Find(L"data")->GetBool(L"restored",false) &&
            diagnostics.text.text==L"bound Name" &&
            std::find(ops.begin(),ops.end(),std::wstring(L"captureoriginal"))==ops.end(),
            "a refused secret over an installed binding puts that binding back and saves nothing in its place");
        tree.bound=false;
    }
    {
        // A key over a TwoWay binding DevTools saved: the binding is cleared first, so the key never reaches the data.
        FakeBindingAgent agent([](const std::wstring& op) -> std::wstring {
            if(op==L"captureoriginal") return L"{\"state\":\"captured\",\"restoreKind\":\"binding\"}";
            return L"{\"state\":\"none\"}";
        });
        { std::lock_guard<std::mutex> lock(g_sessionEditsMutex); g_sessionEdits.clear(); }
        diagnostics.text.text=L"Hello"; tree.bound=true; tree.local=true; tree.writtenThrough=false;
        auto assigned=callAgent(L"Resource.assign",target+L",\"key\":\"Greeting\"");
        const DevToolsJson* a=assigned.Find(L"result");
        const DevToolsJson* aUndo=a ? a->Find(L"undo") : nullptr;
        check(a && a->GetString(L"after")==L"from Greeting" && !tree.writtenThrough && !tree.bound &&
            aUndo && aUndo->arr.size()==1 && aUndo->arr[0].GetString(L"method")==L"Binding.restore",
            "Resource.assign over a saved binding clears it first, so nothing is written through to the app's data");
        tree.bound=false;
    }
    {
        FakeBindingAgent agent([](const std::wstring& op) -> std::wstring {
            if(op==L"captureoriginal") return L"{\"state\":\"captured\",\"restoreKind\":\"binding\"}";
            return L"{\"state\":\"released\"}";
        });
        tree.bound=true;
        g_bindingInstallFake=nullptr;
        g_bindingInstallAnswer=L"{\"state\":\"unavailable\",\"reason\":\"the XAML runtime refused the binding\"}";
        auto failed=callAgent(L"Binding.install",target+L",\"path\":\"Vm.Title\"");
        check(token(failed)==L"binding-unavailable" &&
            agent.Ops()==std::vector<std::wstring>{L"captureoriginal",L"releaseoriginal"},
            "a failed install lets go of the original binding it saved, so a later capture is not misreported");
        tree.bound=false;
    }
    {
        // The protocol's restore asks for the original a protocol edit saved; the in-app window's own "restore" doesn't.
        FakeBindingAgent agent([](const std::wstring&) -> std::wstring { return L"{\"state\":\"restored\"}"; });
        callAgent(L"Binding.restore",target);
        callAgent(L"Binding.restore",target+L",\"confirmOwnerRebind\":true");
        check(agent.Ops()==std::vector<std::wstring>{L"restoreoriginal",L"restoreoriginalconfirmed"},
            "Binding.restore uses the protocol's restore of a saved original, leaving the window's restore as on main");
    }
    {
        // Both restore routes (restoreoriginal falling back to explicit capture, and window restore) preserve DevTools
        // provenance when restoring a captured DevTools-installed binding, while a held app original restores as Binding.
        const unsigned long long wire=PackWire_nolock(901);
        auto propSource=[&]() -> std::wstring {
            auto got=call(L"Property.get",L"\"handle\":\""+handle+L"\"");
            const DevToolsJson* gotProps=got.Find(L"result") ? got.Find(L"result")->Find(L"props") : nullptr;
            if(gotProps && gotProps->type==DevToolsJsonType::Array){
                for(const auto& entry : gotProps->arr){
                    if(entry.GetString(L"name")==L"Text") return entry.GetString(L"valueSource");
                }
            }
            return {};
        };
        bool hasHeldOriginal=false;
        std::wstring heldId, explicitId;
        FakeBindingAgent agent([&](const std::wstring& op) -> std::wstring {
            if(op==L"capture"){
                explicitId=tree.bindingId;
                return L"{\"state\":\"captured\",\"restoreKind\":\"binding\"}";
            }
            if(op==L"captureoriginal"){
                if(hasHeldOriginal) return L"{\"state\":\"captured\",\"restoreKind\":\"binding\",\"heldOriginal\":\"True\"}";
                hasHeldOriginal=true; heldId=tree.bindingId;
                return L"{\"state\":\"captured\",\"restoreKind\":\"binding\"}";
            }
            if(op==L"releaseoriginal"){ hasHeldOriginal=false; heldId.clear(); return L"{\"state\":\"released\"}"; }
            if(op==L"clear"){ tree.bound=false; tree.bindingId.clear(); return L"{\"state\":\"cleared\"}"; }
            if(op==L"restoreoriginal" || op==L"restoreoriginalconfirmed"){
                tree.bound=true;
                if(hasHeldOriginal){ tree.bindingId=heldId+L"-restored"; hasHeldOriginal=false; heldId.clear(); }
                else { tree.bindingId=explicitId+L"-restored"; }
                return L"{\"state\":\"restored\",\"restoreKind\":\"binding\"}";
            }
            if(op==L"restore" || op==L"restoreconfirmed"){
                tree.bound=true; tree.bindingId=explicitId+L"-window";
                return L"{\"state\":\"restored\",\"restoreKind\":\"binding\"}";
            }
            return L"{\"state\":\"none\"}";
        });
        // Route 1: literal -> Binding.install -> Binding.capture -> Binding.clearValue -> Binding.restore (restoreoriginal fallback).
        diagnostics.text.text=L"Literal"; tree.local=true; tree.bound=false; tree.bindingId.clear();
        DevToolsBindingRow_ForgetLiveBinding(wire,L"Text");
        DevToolsBindingRow_ForgetHeldOriginalLiveBinding(wire,L"Text");
        DevToolsBindingRow_NoteCapturedLiveBinding(wire,L"Text",false);
        g_bindingInstallFake=[&](InstanceHandle,const std::wstring&){ tree.bound=true; tree.bindingId=L"dt-expr-1"; };
        g_bindingInstallAnswer=L"{\"state\":\"bound\",\"bound\":\"True\",\"after\":\"dt-expr-1\"}";
        callAgent(L"Binding.install",target+L",\"path\":\"Vm.Title\"");
        callAgent(L"Binding.capture",target);
        callAgent(L"Binding.clearValue",target);
        callAgent(L"Binding.restore",target);
        check(propSource()==kDevToolsReadLiveEditSource,
            "Binding.restore falling back to an explicit capture of a DevTools-installed binding keeps DevTools provenance");

        // Route 2: app binding -> captureoriginal -> Binding.install -> Binding.capture -> Binding.restore restores the
        // held app original as Binding, and a subsequent window restore brings back the captured DevTools binding as DevTools.
        tree.bound=true; tree.bindingId=L"app-expr-1";
        DevToolsBindingRow_ForgetLiveBinding(wire,L"Text");
        DevToolsBindingRow_ForgetHeldOriginalLiveBinding(wire,L"Text");
        DevToolsBindingRow_NoteCapturedLiveBinding(wire,L"Text",false);
        g_bindingInstallFake=[&](InstanceHandle,const std::wstring&){ tree.bound=true; tree.bindingId=L"dt-expr-2"; };
        g_bindingInstallAnswer=L"{\"state\":\"bound\",\"bound\":\"True\",\"after\":\"dt-expr-2\"}";
        callAgent(L"Binding.install",target+L",\"path\":\"Vm.Title\"");
        callAgent(L"Binding.capture",target);
        callAgent(L"Binding.restore",target);
        check(propSource()==L"Binding",
            "Binding.restore of a held app original reports Binding even when an explicit capture holds a DevTools binding");
        CmdBindingOp(wire,L"restore",L"Text");
        check(propSource()==kDevToolsReadLiveEditSource,
            "window restore through CmdBindingOp re-registers an explicitly captured DevTools-installed binding");
        tree.bound=false; tree.bindingId.clear();
        DevToolsBindingRow_ForgetLiveBinding(wire,L"Text");
        DevToolsBindingRow_ForgetHeldOriginalLiveBinding(wire,L"Text");
        DevToolsBindingRow_NoteCapturedLiveBinding(wire,L"Text",false);
    }
    {
        // An earlier edit already holds the app's original: a failed second edit must not let go of it.
        FakeBindingAgent agent([](const std::wstring& op) -> std::wstring {
            if(op==L"captureoriginal") return L"{\"state\":\"captured\",\"restoreKind\":\"binding\",\"heldOriginal\":\"True\"}";
            return L"{\"state\":\"released\"}";
        });
        tree.bound=true;
        g_bindingInstallAnswer=L"{\"state\":\"unavailable\",\"reason\":\"the XAML runtime refused the binding\"}";
        auto failed=callAgent(L"Binding.install",target+L",\"path\":\"Vm.Title\"");
        check(token(failed)==L"binding-unavailable" && agent.Ops()==std::vector<std::wstring>{L"captureoriginal"},
            "a failed edit keeps an original an earlier edit saved, so Binding.restore can still undo that edit");
        tree.bound=false;
    }
    {
        // The value that prints a password cannot be removed: the error says it is still there.
        FakeBindingAgent agent([](const std::wstring&) -> std::wstring { return L"{\"state\":\"none\"}"; });
        diagnostics.text.text=L"Hello"; tree.local=true; tree.failClear=true;
        g_bindingInstallFake=[&](InstanceHandle,const std::wstring&){ diagnostics.text.text=L"Login { User = ada, Password = hunter2 }"; };
        g_bindingInstallAnswer=L"{\"state\":\"bound\",\"bound\":\"True\",\"after\":\"expr-3\"}";
        auto stuck=callAgent(L"Binding.install",target+L",\"path\":\"CurrentLogin\"");
        check(token(stuck)==L"refused-secret" && !stuck.Find(L"error")->Find(L"data")->GetBool(L"restored",true) &&
            stuck.Find(L"error")->GetString(L"message").find(L"still in place")!=std::wstring::npos,
            "a rollback whose clear fails says the new value is still in place, not that it was cleared");
        tree.failClear=false;
    }
    {
        // A literal written over an installed TwoWay binding goes through it and keeps it, so its record stays.
        { std::lock_guard<std::mutex> lock(g_sessionEditsMutex); g_sessionEdits.clear(); }
        const unsigned long long wire=PackWire_nolock(901);
        SessionEditNoteBinding(wire, L"Text", L"Vm.Title", L"TwoWay", L"expr-5");
        RunOnUiThread([]() -> HRESULT { return SetLiteral(901, L"Text", L"String", L"typed"); });
        DevToolsSessionEdit kept;
        check(SessionEditFind(wire, L"Text", &kept) && !kept.resource && kept.path==L"Vm.Title",
            "a literal write keeps the record of a binding DevTools installed");
        RunOnUiThread([]() -> HRESULT { return ClearLiteral(901, L"Text"); });
        check(!SessionEditFind(wire, L"Text", &kept), "and a clear forgets it");
    }
    {
        std::wstring writeAnswer;
        FakeBindingAgent agent([&](const std::wstring&) { return writeAnswer; });
        writeAnswer=L"{\"state\":\"wroteSource\",\"before\":\"Hello\",\"after\":\"Hi\",\"sourceTarget\":\"Vm.Title\",\"sourceBefore\":\"Hello\\nthere\",\"bound\":\"True\"}";
        auto wrote=callAgent(L"Binding.writeSource",target+L",\"value\":\"Hi\"");
        const DevToolsJson* w=wrote.Find(L"result");
        check(w && w->GetString(L"state")==L"wroteSource" && w->GetString(L"sourceBefore")==L"Hello\nthere" &&
            !w->Find(L"undo") && agent.Ops()==std::vector<std::wstring>{L"writesourceprotocol"},
            "Binding.writeSource asks for the protocol's write, which reports the source's old value exactly, and no undo");
        check(token(callAgent(L"Binding.writeSource",target))==L"bad-args", "and says value is required when it is missing");
        writeAnswer=L"{\"state\":\"unavailable\",\"reason\":\"this binding is OneWay, so its source cannot be written\"}";
        auto oneWay=callAgent(L"Binding.writeSource",target+L",\"value\":\"Hi\"");
        check(token(oneWay)==L"binding-unavailable" &&
            oneWay.Find(L"error")->GetString(L"message").find(L"OneWay")!=std::wstring::npos,
            "a source write that cannot happen is an error that says why");
    }

    // A literal written after a key forgets the key, so the next edit's undo puts the literal back.
    g_testEnqueueUiOperation=QueryEnqueue;
    { std::lock_guard<std::mutex> lock(g_sessionEditsMutex); g_sessionEdits.clear(); }
    diagnostics.text.text=L"Hello"; tree.local=true;
    check(call(L"Resource.assign",target+L",\"key\":\"Greeting\"").Find(L"result")!=nullptr, "a key is assigned");
    RunOnUiThread([]() -> HRESULT { return SetLiteral(901, L"Text", L"String", L"from Greeting"); });
    auto afterLiteral=call(L"Resource.assign",target+L",\"key\":\"Other\"");
    const DevToolsJson* literalUndo=afterLiteral.Find(L"result") ? afterLiteral.Find(L"result")->Find(L"undo") : nullptr;
    check(literalUndo && literalUndo->arr.size()==1 && literalUndo->arr[0].GetString(L"method")==L"HotReload.setProperty",
        "a literal written over a key, even one with the same text, is undone as that literal");

    // The new methods, and Binding.restore, run inside a window or root scope like HotReload.setProperty.
    const std::wstring rootScope=L",\"root\":\""+handle+L"\"";
    for (const wchar_t* method : {L"Resource.assign", L"Resource.list", L"Binding.install", L"Binding.writeSource", L"Binding.restore"})
        check(token(call(method,target+rootScope))!=L"window-scope-unsupported", "each edit method accepts a root scope");
    check(token(call(L"Overlay.show",rootScope.substr(1)))==L"window-scope-unsupported",
        "CONTROL: a process-wide method still refuses one");

    g_bindingInstallFake=nullptr; g_testBindingInstall=nullptr;
    { std::lock_guard<std::mutex> lock(g_sessionEditsMutex); g_sessionEdits.clear(); }
    g_testEnqueueUiOperation=nullptr; g_dispatcher=nullptr;
    g_slots.clear(); g_freeSlots.clear(); g_ihToSlot.clear(); g_nameOf.clear(); g_type.clear();
    g_diag=previousDiagnostics; g_vts3=previousService;
    g_testResourceLookup={};
    winrt::uninit_apartment();
}
static void CheckMalformedMutationHandles(const std::function<void(bool, const char*)>& check)
{
    TextDiagnostics diagnostics;
    auto* previousDiagnostics = g_diag;
    g_diag = &diagnostics;
    g_slots.clear(); g_freeSlots.clear(); g_ihToSlot.clear(); g_nameOf.clear(); g_byName.clear();
    MintSlot_nolock(101);
    g_nameOf[101] = L"Target"; g_byName[L"Target"] = 101;
    const auto handle = std::to_wstring(PackWire_nolock(101));
    g_dispatcher = reinterpret_cast<IInspectable*>(1);
    g_testEnqueueUiOperation = QueryEnqueue;
    g_testPropertyMutation = ObserveMutation;
    const auto checkMalformedRead = [&check](const std::wstring& malformed) {
        for (const auto& [method, key, extra] : std::initializer_list<std::tuple<const wchar_t*, const wchar_t*, const wchar_t*>>{
                {L"Property.get", L"handle", L""}, {L"Layout.get", L"handle", L""}, {L"Source.get", L"handle", L""},
                {L"Resource.resolve", L"handle", L",\"prop\":\"Text\""}, {L"VisualTree.enumerate", L"rootHandle", L""}}) {
            const auto response = HandleRpc(nullptr, DevToolsRpcParse(
                L"{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"" + std::wstring(method) + L"\",\"params\":{\"" +
                key + L"\":\"" + malformed + L"\"" + extra + L"}}"));
            DevToolsJson parsed;
            check(DevToolsJsonParse(response, parsed) && parsed.Find(L"error") &&
                parsed.Find(L"error")->GetInt(L"code", 0) == DevToolsErr::InvalidParams && !parsed.Find(L"result") &&
                response.find(L"canonical non-zero decimal") != std::wstring::npos,
                "malformed read handle returns invalid parameters with the handle rule, not another element's data");
        }
    };
    for (const auto& malformed : {handle + L"abc", handle + L",456", L"0" + handle, L" " + handle,
        handle + L" ", L"+" + handle, L"-" + handle, std::wstring(L"0x123"),
        std::wstring(L"18446744073709551616"), std::wstring(L"")}) {
        g_mutatedHandle = 0;
        const auto dispatches = g_queryDispatches;
        for (const auto* method : {L"HotReload.setProperty", L"HotReload.clearProperty", L"Overlay.highlight", L"Selection.select"}) {
            const std::wstring verb(method);
            const auto arguments = verb == L"HotReload.setProperty" ? L",\"prop\":\"Text\",\"type\":\"String\",\"value\":\"Changed\"" :
                verb == L"HotReload.clearProperty" ? L",\"prop\":\"Text\"" : L"";
            const auto response = HandleRpc(nullptr, DevToolsRpcParse(
                L"{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"" + std::wstring(method) +
                L"\",\"params\":{\"handle\":\"" + malformed + L"\"" + arguments + L"}}"));
            DevToolsJson parsed;
            check(DevToolsJsonParse(response, parsed) && parsed.Find(L"error") &&
                parsed.Find(L"error")->GetInt(L"code", 0) == DevToolsErr::InvalidParams &&
                !parsed.Find(L"result"), "malformed mutation handle returns invalid parameters, not a result");
        }
        for (const auto& command : {L"hotreload.setprop|#" + malformed + L"|Text|String|Changed",
            L"hotreload.clearprop|#" + malformed + L"|Text", L"highlight|" + malformed,
            L"selection.select|" + malformed})
            check(HandleCommand(command) == L"ERR bad-args", "private mutation bridge rejects the full malformed handle");
        check(g_mutatedHandle == 0 && g_queryDispatches == dispatches,
            "malformed targeting never dispatches UI work or invokes a mutation callback");
        if (malformed.empty()) continue;
        checkMalformedRead(malformed);
        check(g_queryDispatches == dispatches, "malformed read handles never dispatch UI work");
    }
    // '|' separates bridge fields, so a read must reject it before the line is split.
    const auto dispatchesBeforePipe = g_queryDispatches;
    for (const auto* force : {L"\"true\"", L"1", L"null"}) {
        const auto response = HandleRpc(nullptr, DevToolsRpcParse(
            L"{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"HotReload.setProperty\",\"params\":{\"handle\":\"" +
            handle + L"\",\"prop\":\"Text\",\"type\":\"\",\"value\":\"Key\",\"resource\":\"theme\",\"force\":" +
            force + L"}}"));
        check(response.find(L"bad-args") != std::wstring::npos && g_queryDispatches == dispatchesBeforePipe,
            "resource force must be a boolean and malformed values never reach the UI dispatcher");
    }
    checkMalformedRead(handle + L"|5");
    check(g_queryDispatches == dispatchesBeforePipe, "a handle containing '|' never dispatches a read");
    const auto enumerate = [](const std::wstring& params) {
        return HandleRpc(nullptr, DevToolsRpcParse(
            L"{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"VisualTree.enumerate\",\"params\":{" + params + L"}}"));
    };
    const auto wholeTree = enumerate(L"");
    for (const auto* absent : {L"null", L"\"\""})
        check(enumerate(L"\"rootHandle\":" + std::wstring(absent)) == wholeTree &&
            wholeTree.find(L"canonical non-zero decimal") == std::wstring::npos,
            "an empty or null rootHandle enumerates the whole tree, the same as omitting it");
    for (const auto* invalid : {L"0", L"null", L"true", L"[]"}) {
        for (const auto* method : {L"HotReload.setProperty", L"HotReload.clearProperty"}) {
            g_mutatedHandle = 0;
            const auto arguments = std::wstring(method) == L"HotReload.setProperty"
                ? L",\"type\":\"String\",\"value\":\"Changed\"" : L"";
            const auto response = HandleRpc(nullptr, DevToolsRpcParse(
                L"{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"" + std::wstring(method) +
                L"\",\"params\":{\"handle\":" + invalid + L",\"name\":\"Target\",\"prop\":\"Text\"" + arguments + L"}}"));
            check(response.find(std::to_wstring(DevToolsErr::InvalidParams)) != std::wstring::npos && !g_mutatedHandle,
                "invalid handle value cannot fall back to a named mutation target");
        }
    }
    for (const auto* method : {L"HotReload.setProperty", L"HotReload.clearProperty"}) {
        const auto arguments = std::wstring(method) == L"HotReload.setProperty"
            ? L",\"type\":\"String\",\"value\":\"Changed\"" : L"";
        const auto response = HandleRpc(nullptr, DevToolsRpcParse(
            L"{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"" + std::wstring(method) +
            L"\",\"params\":{\"handle\":\"0\",\"prop\":\"Text\"" + arguments + L"}}"));
        check(response.find(std::to_wstring(DevToolsErr::InvalidParams)) != std::wstring::npos,
            "property mutations do not accept the zero handle");
    }
    OverlayFixtureSeedHighlight(101);
    check(HandleCommand(L"highlight|0") == L"OK" && DevToolsOverlay_GetHighlightHandle() == 0,
        "canonical zero still clears the highlight");
    OverlayFixtureSeedHighlight(101);
    check(HandleCommand(L"selection.select|0").rfind(L"selection|", 0) == 0 && DevToolsOverlay_GetHighlightHandle() == 0,
        "canonical zero still deselects");
    for (const auto* zero : {L"\"0\"", L"0"}) for (const auto* method : {L"Overlay.highlight", L"Selection.select"}) {
        OverlayFixtureSeedHighlight(101);
        const auto response = HandleRpc(nullptr, DevToolsRpcParse(
            L"{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"" + std::wstring(method) +
            L"\",\"params\":{\"handle\":" + zero + L"}}"));
        check(response.find(L"\"result\":") != std::wstring::npos && DevToolsOverlay_GetHighlightHandle() == 0,
            "string and numeric zero retain RPC clear and deselect semantics");
    }
    // A '|' in a structural field would shift the '|'-delimited bridge fields into a different write.
    for (const auto* params : {
            L"\"method\":\"HotReload.setProperty\",\"params\":{\"name\":\"Target|Text|String|x\",\"prop\":\"Tag\",\"type\":\"String\",\"value\":\"hi\"}",
            L"\"method\":\"HotReload.setProperty\",\"params\":{\"name\":\"Target\",\"prop\":\"Text|String|x\",\"type\":\"String\",\"value\":\"hi\"}",
            L"\"method\":\"HotReload.setProperty\",\"params\":{\"name\":\"Target\",\"prop\":\"Text\",\"type\":\"String|x\",\"value\":\"hi\"}",
            L"\"method\":\"HotReload.clearProperty\",\"params\":{\"name\":\"Target|Text\",\"prop\":\"Tag\"}",
            L"\"method\":\"HotReload.clearProperty\",\"params\":{\"name\":\"Target\",\"prop\":\"Text|Tag\"}"}) {
        g_mutatedHandle = 0;
        const auto dispatches = g_queryDispatches;
        const auto response = HandleRpc(nullptr, DevToolsRpcParse(
            L"{\"jsonrpc\":\"2.0\",\"id\":1," + std::wstring(params) + L"}"));
        DevToolsJson parsed;
        check(DevToolsJsonParse(response, parsed) && parsed.Find(L"error") &&
            parsed.Find(L"error")->GetInt(L"code", 0) == DevToolsErr::InvalidParams &&
            g_mutatedHandle == 0 && g_queryDispatches == dispatches,
            "a '|' in name, prop or type is rejected before any mutation");
    }
    g_mutatedHandle = 0;
    check(HandleCommand(L"hotreload.clearprop|Target|Text|Tag") == L"ERR bad-args" && g_mutatedHandle == 0,
        "private clear bridge rejects extra fields");
    // A resource write reaches the engine as hotreload.setres; a key that isn't in scope comes back as InvalidParams.
    g_testResourceAssignment = [](InstanceHandle, const std::wstring&, const std::wstring& key, bool, std::wstring* error) {
        if (key == L"KnownBrush") return S_OK;
        if (error) *error = L"resource-not-found|Resource '" + key + L"' was not found.";
        return HRESULT_FROM_WIN32(ERROR_RESOURCE_NAME_NOT_FOUND);
    };
    for (const auto* key : {L"KnownBrush", L"MissingBrush"}) {
        DevToolsJson parsed;
        const bool parsedOk = DevToolsJsonParse(HandleRpc(nullptr, DevToolsRpcParse(
            L"{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"HotReload.setProperty\",\"params\":{\"name\":\"Target\","
            L"\"prop\":\"Foreground\",\"resource\":\"theme\",\"value\":\"" + std::wstring(key) + L"\"}}")), parsed);
        if (std::wstring(key) == L"KnownBrush")
            check(parsedOk && parsed.Find(L"result") && !parsed.Find(L"error"), "an in-scope resource key is assigned");
        else
            check(parsedOk && parsed.Find(L"error") &&
                parsed.Find(L"error")->GetInt(L"code", 0) == DevToolsErr::InvalidParams,
                "a resource key that isn't in scope returns invalid parameters");
    }
    g_testResourceAssignment = nullptr;
    // A Brush property takes a Brush or a Color resource and nothing else; value-type pairs WinUI may convert are
    // left to the runtime.
    const std::wstring brushProp = L"Microsoft.UI.Xaml.Media.Brush";
    check(!ResourceTypeKnownMismatch(L"Microsoft.UI.Xaml.Media.SolidColorBrush", true, brushProp) &&
        !ResourceTypeKnownMismatch(L"Windows.UI.Color", false, brushProp),
        "a Brush or Color resource fits a Brush property");
    check(ResourceTypeKnownMismatch(L"Microsoft.UI.Xaml.Style", false, brushProp) &&
        ResourceTypeKnownMismatch(L"Microsoft.UI.Xaml.Media.FontFamily", false, brushProp) &&
        ResourceTypeKnownMismatch(L"String", false, brushProp) &&
        ResourceTypeKnownMismatch(L"Microsoft.UI.Xaml.Thickness", false, brushProp),
        "a Style, FontFamily, String or Thickness resource is refused for a Brush property");
    check(!ResourceTypeKnownMismatch(L"Double", false, L"Microsoft.UI.Xaml.GridLength") &&
        !ResourceTypeKnownMismatch(L"Microsoft.UI.Xaml.Thickness", false, L"Double") &&
        !ResourceTypeKnownMismatch(L"Double", false, L"Windows.UI.Text.FontWeight") &&
        ResourceTypeKnownMismatch(L"Microsoft.UI.Xaml.Style", false, L"Double") &&
        !ResourceTypeKnownMismatch(L"", false, brushProp),
        "value-type pairs and unknown types are left to the runtime; a Style on a Double is refused");
    check(ResourceTypeKnownMismatch(L"Microsoft.UI.Xaml.Media.FontFamily", false, L"Double") &&
        !ResourceTypeKnownMismatch(L"String", false, L"Microsoft.UI.Xaml.Media.FontFamily"),
        "a FontFamily resource is refused for a Double property; a String on a FontFamily is left to the runtime");
    g_diag = previousDiagnostics;
}

// An opening ComboBox or Flyout moves its content with an Add under the new parent and no Remove from the old one,
// and a closing one removes it with no parent at all. The census must never keep a child it no longer knows: a
// whole-app query write treats such a child as an element it could not evaluate and refuses as incomplete.
static void CheckCensusFollowsReparentsAndParentlessRemoves(const std::function<void(bool,const char*)>& check)
{
    auto event = [](InstanceHandle handle, InstanceHandle parent, unsigned index, const wchar_t* type, VisualMutationType mutation) {
        ParentChildRelation relation{}; relation.Parent = parent; relation.Child = handle; relation.ChildIndex = index;
        VisualElement element{}; element.Handle = handle; element.Type = const_cast<BSTR>(type);
        g_treeCb.OnVisualTreeChange(relation, element, mutation);
    };
    auto kids = [](InstanceHandle parent) {
        CensusSharedLock lock;
        const auto found = g_children.find(parent);
        return found == g_children.end() ? std::vector<InstanceHandle>{} : found->second;
    };
    event(7001, 0, 0, L"Microsoft.UI.Xaml.Controls.Grid", Add);
    event(7002, 7001, 0, L"Microsoft.UI.Xaml.Controls.ComboBox", Add);
    event(7004, 7001, 1, L"Microsoft.UI.Xaml.Controls.ItemsPresenter", Add);
    event(7003, 7002, 0, L"Microsoft.UI.Xaml.Controls.Primitives.CarouselPanel", Add);
    event(7003, 7004, 0, L"Microsoft.UI.Xaml.Controls.Primitives.CarouselPanel", Add);
    event(7005, 7001, 2, L"Microsoft.UI.Xaml.Controls.Canvas", Add);
    event(7005, 7004, 1, L"Microsoft.UI.Xaml.Controls.Canvas", Add);
    event(7005, 7001, 0, nullptr, Remove);
    check(kids(7002).empty() && kids(7004) == std::vector<InstanceHandle>{7003, 7005} && kids(7001) == std::vector<InstanceHandle>{7002, 7004},
        "a reparent lists the element once, under its new parent, and a stale remove from the old parent keeps it");
    event(7003, 7004, 1, L"Microsoft.UI.Xaml.Controls.Primitives.CarouselPanel", Add);
    check(kids(7004) == std::vector<InstanceHandle>{7005, 7003},
        "an element added again under the same parent moves to its new index and is listed once");
    event(7003, 0, 0, nullptr, Remove);
    event(7005, 0, 0, nullptr, Remove);
    bool known = true;
    {
        CensusSharedLock lock;
        for (const InstanceHandle parent : {7001ull, 7002ull, 7004ull})
            if (const auto found = g_children.find(parent); found != g_children.end())
                for (const auto child : found->second) known = known && g_type.count(child);
    }
    check(known && kids(7004).empty(), "a remove without a parent detaches the element from the parent it was added under");
    for (const InstanceHandle handle : {7004ull, 7002ull, 7001ull}) event(handle, 0, 0, nullptr, Remove);
    const int countBeforePopup = g_elemCount.load();
    event(7010, 0, 0, L"Microsoft.UI.Xaml.Controls.MenuFlyoutPresenter", Add);
    event(7011, 7010, 0, L"Microsoft.UI.Xaml.Controls.MenuFlyoutItem", Add);
    const auto popupWire = PackWire_nolock(7010);
    const auto itemWire = PackWire_nolock(7011);
    OverlaySeed(7010);
    check(g_elemCount.load() == countBeforePopup && !g_type.count(7010) && !g_type.count(7011) &&
        !g_ihToSlot.count(7010) && !g_ihToSlot.count(7011) && OverlayContains(7010) && OverlayContains(7011),
        "seeding a realized menu removes its presenter and items from the app census");
    InstanceHandle resolved = 0;
    const wchar_t* reason = nullptr;
    check(!ResolveWire_nolock(popupWire, &resolved, &reason) && !ResolveWire_nolock(itemWire, &resolved, &reason),
        "a late-seeded menu retires the app handles minted before its Opened event");
    event(7011, 0, 0, nullptr, Remove);
    event(7010, 0, 0, nullptr, Remove);
}

// The tree callback builds a VisualTree.changed delta only while a client subscribes, and a subscriber gets every one.
static void CheckTreeDeltasFollowSubscription(const std::function<void(bool,const char*)>& check)
{
    const auto name = L"\\\\.\\pipe\\winapp-devtools-delta-test-" + std::to_wstring(GetCurrentProcessId());
    HANDLE server = CreateNamedPipeW(name.c_str(), PIPE_ACCESS_DUPLEX | FILE_FLAG_OVERLAPPED,
        PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT, 1, 65536, 65536, 0, nullptr);
    HANDLE client = server == INVALID_HANDLE_VALUE ? INVALID_HANDLE_VALUE
        : CreateFileW(name.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING, 0, nullptr);
    DevToolsConn* conn = client == INVALID_HANDLE_VALUE ? nullptr : DevToolsEvents_Register(server);
    if (!conn) { check(false, "tree delta test pipe"); return; }
    auto add = [](InstanceHandle handle) {
        ParentChildRelation relation{}; relation.Child = handle;
        VisualElement element{}; element.Handle = handle; element.Type = const_cast<BSTR>(L"Microsoft.UI.Xaml.Controls.Grid");
        g_treeCb.OnVisualTreeChange(relation, element, Add);
    };
    // Everything the writer sent up to a marker response; the queue is FIFO, so it holds every earlier delta.
    auto readThrough = [&](const char* marker) {
        DevToolsEvents_EnqueueResponse(conn, std::wstring(L"{\"marker\":\"") + std::wstring(marker, marker + strlen(marker)) + L"\"}");
        std::string text;
        for (int i = 0; i < 300 && text.find(marker) == std::string::npos; ++i) {
            DWORD available = 0;
            if (PeekNamedPipe(client, nullptr, 0, nullptr, &available, nullptr) && available) {
                std::string chunk(available, '\0');
                DWORD read = 0;
                if (ReadFile(client, chunk.data(), available, &read, nullptr)) text.append(chunk.data(), read);
            } else Sleep(10);
        }
        return text;
    };
    add(7101);
    const auto unsubscribed = readThrough("first");
    DevToolsEvents_SetDomain(conn, DevToolsDomain_VisualTree, true);
    add(7102);
    const auto subscribed = readThrough("second");
    check(unsubscribed.find("first") != std::string::npos && unsubscribed.find("VisualTree.changed") == std::string::npos,
        "no tree delta is sent while nobody subscribes to VisualTree");
    check(subscribed.find("VisualTree.changed") != std::string::npos && subscribed.find("second") != std::string::npos,
        "a VisualTree subscriber receives the delta for an element added after it subscribed");
    DevToolsEvents_Unregister(conn);
    CloseHandle(client);
    CloseHandle(server);
    for (const InstanceHandle handle : {7101ull, 7102ull}) {
        ParentChildRelation relation{}; VisualElement element{}; element.Handle = handle;
        g_treeCb.OnVisualTreeChange(relation, element, Remove);
    }
}

// Comment.changed and Surface.changed: when each fires and what it names.
static void CheckCommentAndSurfaceEvents(const std::function<void(bool,const char*)>& check)
{
    check(DevToolsEvents_DomainBit(L"Comment") == DevToolsDomain_Comment &&
          DevToolsEvents_DomainBit(L"Surface") == DevToolsDomain_Surface &&
          DevToolsDomain_Comment != DevToolsDomain_Surface && DevToolsDomain_Surface > DevToolsDomain_Reactor,
          "Comment and Surface each have their own subscription bit");

    auto comment = [](const wchar_t* id, const wchar_t* text) {
        DevToolsWindowComment c; c.id = id; c.text = text; return c;
    };
    const std::vector<DevToolsWindowComment> one{ comment(L"a", L"x") };
    const std::vector<DevToolsWindowComment> two{ comment(L"a", L"x"), comment(L"b", L"y") };
    check(TapCommentChange(one, 0, one, 0).empty(), "an unchanged comment set raises no event");
    check(TapCommentChange(one, 0, two, 0) == L"{\"reason\":\"added\",\"id\":\"b\",\"total\":2}", "one new comment is added");
    check(TapCommentChange(two, 0, one, 0) == L"{\"reason\":\"deleted\",\"id\":\"b\",\"total\":1}",
          "one comment gone with no new resolved one is deleted");
    check(TapCommentChange(two, 1, one, 2) == L"{\"reason\":\"resolved\",\"id\":\"b\",\"total\":1}",
          "one comment gone while the resolved count grows is resolved");
    check(TapCommentChange(one, 1, two, 0) == L"{\"reason\":\"updated\",\"id\":\"b\",\"total\":2}",
          "a reopened comment is updated");
    check(TapCommentChange(one, 0, { comment(L"a", L"edited") }, 0) == L"{\"reason\":\"updated\",\"id\":\"a\",\"total\":1}",
          "an edited comment is updated");
    check(TapCommentChange({}, 0, two, 0) == L"{\"total\":2}", "several changes at once name no reason or id");
    check(TapCommentChange(one, 2, one, 1) == L"{\"total\":1}", "a change only to resolved comments still raises an event");

    TapSurfaceSeen seen;
    check(TapSurfaceChange(seen, { 1, 2 }, 1, L"Main") == L"{\"reason\":\"added\",\"surfaceCount\":2,\"activeSurface\":\"Main\"}",
          "the first surfaces reported are added");
    check(TapSurfaceChange(seen, { 1, 2 }, 1, L"Main").empty(), "the same surfaces and active one raise no event");
    check(TapSurfaceChange(seen, { 1, 2 }, 2, L"Second") == L"{\"reason\":\"active\",\"surfaceCount\":2,\"activeSurface\":\"Second\"}",
          "switching the active surface is reported");
    check(TapSurfaceChange(seen, { 1 }, 1, L"Main") == L"{\"reason\":\"removed\",\"surfaceCount\":1,\"activeSurface\":\"Main\"}",
          "a closed window is removed");
    check(TapSurfaceChange(seen, { 3 }, 3, L"Other") == L"{\"surfaceCount\":1,\"activeSurface\":\"Other\"}",
          "a window opened while another closed names no reason");

    const auto name = L"\\\\.\\pipe\\winapp-devtools-comment-event-test-" + std::to_wstring(GetCurrentProcessId());
    HANDLE server = CreateNamedPipeW(name.c_str(), PIPE_ACCESS_DUPLEX | FILE_FLAG_OVERLAPPED,
        PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT, 1, 65536, 65536, 0, nullptr);
    HANDLE client = server == INVALID_HANDLE_VALUE ? INVALID_HANDLE_VALUE
        : CreateFileW(name.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING, 0, nullptr);
    DevToolsConn* conn = client == INVALID_HANDLE_VALUE ? nullptr : DevToolsEvents_Register(server);
    if (!conn) { check(false, "comment event test pipe"); return; }
    auto readThrough = [&](const char* marker) {
        DevToolsEvents_EnqueueResponse(conn, std::wstring(L"{\"marker\":\"") + std::wstring(marker, marker + strlen(marker)) + L"\"}");
        std::string text;
        for (int i = 0; i < 300 && text.find(marker) == std::string::npos; ++i) {
            DWORD available = 0;
            if (PeekNamedPipe(client, nullptr, 0, nullptr, &available, nullptr) && available) {
                std::string chunk(available, '\0');
                DWORD read = 0;
                if (ReadFile(client, chunk.data(), available, &read, nullptr)) text.append(chunk.data(), read);
            } else Sleep(10);
        }
        return text;
    };
    g_commentsGeneration = -1;
    PushCommentSnapshot(20, L"first");
    const auto unsubscribed = readThrough("first");
    DevToolsEvents_SetDomain(conn, DevToolsDomain_Comment, true);
    PushCommentSnapshot(21, L"first");
    const auto unchanged = readThrough("second");
    PushCommentSnapshot(22, L"next");
    const auto changed = readThrough("third");
    check(unsubscribed.find("first") != std::string::npos && unsubscribed.find("Comment.changed") == std::string::npos,
          "no Comment.changed is sent while nobody subscribes to Comment");
    check(unchanged.find("second") != std::string::npos && unchanged.find("Comment.changed") == std::string::npos,
          "a push that changes nothing sends no Comment.changed");
    check(changed.find("\"method\":\"Comment.changed\"") != std::string::npos && changed.find("\"total\":1") != std::string::npos,
          "a Comment subscriber hears a push that changed the comments");

    // Comment.list reports a store that no longer parses, as `winapp devtools comments list` does.
    wchar_t tempDir[MAX_PATH]{};
    GetTempPathW(MAX_PATH, tempDir);
    const std::wstring store = std::wstring(tempDir) + L"winapp-comment-store-test-" + std::to_wstring(GetCurrentProcessId()) + L".json";
    auto writeStore = [&](const char* text) {
        HANDLE file = CreateFileW(store.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
        DWORD written = 0;
        if (file != INVALID_HANDLE_VALUE) { WriteFile(file, text, static_cast<DWORD>(strlen(text)), &written, nullptr); CloseHandle(file); }
    };
    auto list = [] {
        return HandleRpc(nullptr, DevToolsRpcParse(L"{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"Comment.list\",\"params\":{}}"));
    };
    writeStore("{\"version\":1,\"comments\":[]}");
    PushCommentSnapshot(23, L"stored", 0, store);
    check(list().find(L"\"stored\"") != std::wstring::npos, "Comment.list lists the pushed comments while their store parses");
    writeStore("{ not json");
    const auto corrupt = list();
    check(corrupt.find(L"comment-store-corrupt") != std::wstring::npos && corrupt.find(L"\"stored\"") == std::wstring::npos &&
          corrupt.find(L"Fix or delete the file") != std::wstring::npos,
          "Comment.list reports a store broken by hand instead of its last comments");
    writeStore("{\"version\":1,\"comments\":[]}");
    HandleRpc(nullptr, DevToolsRpcParse(L"{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"Internal.setComments\",\"params\":{\"store\":\"" +
        DevToolsJsonEscape(store) + L"\",\"storeError\":\"UI comments store is corrupt: version 2\"}}"));
    check(list().find(L"version 2") != std::wstring::npos, "and the error the CLI reported when it could not read the store");
    PushCommentSnapshot(1, L"stored", 0, store);
    check(list().find(L"\"stored\"") != std::wstring::npos,
          "a later push that read the store clears the error, even when the repaired file restarts its generation");
    PushCommentSnapshot(30, L"kept", 0, store);
    writeStore("{ not json");
    check(list().find(L"comment-store-corrupt") != std::wstring::npos, "a store broken by hand while the app runs is reported");
    DeleteFileW(store.c_str());
    PushCommentSnapshot(2, L"fresh", 0, store);
    const auto afterDelete = list();
    check(afterDelete.find(L"\"fresh\"") != std::wstring::npos && afterDelete.find(L"\"kept\"") == std::wstring::npos,
          "after that store is deleted, the CLI's reload replaces the old comments even though its generation starts over");
    DeleteFileW(store.c_str());
    {
        std::lock_guard<std::mutex> lock(g_commentsMutex);
        g_commentsStore.clear();
        g_commentsStoreError.clear();
        g_commentsStoreSeenBroken = false;
    }

    // A response too big for the pipe holds the writer, so the next two events wait in the queue together.
    DevToolsEvents_SetDomain(conn, DevToolsDomain_Surface, true);
    DevToolsEvents_SetDomain(conn, DevToolsDomain_Focus, true);
    DevToolsEvents_EnqueueResponse(conn, L"{\"filler\":\"" + std::wstring(200000, L'x') + L"\"}");
    Sleep(100);
    TapBroadcastSurfaceChanged(L"{\"reason\":\"active\",\"surfaceCount\":2,\"activeSurface\":\"Second\"}");
    DevToolsEvents_Broadcast(DevToolsDomain_Focus, DevToolsRpcEvent(L"Focus.changed", L"{\"generation\":1}", L"null"),
                             DevToolsCoalesce_KeepNewest, L"changed");
    const auto both = readThrough("fourth");
    check(both.find("\"method\":\"Surface.changed\"") != std::string::npos && both.find("\"method\":\"Focus.changed\"") != std::string::npos,
          "a queued Surface.changed and Focus.changed are both delivered, neither replaces the other");

    // Focus.changed names what took focus, so a client can label it without another call.
    const unsigned long long lastPick = g_lastPickHandle.load();
    AcquireSRWLockExclusive(&g_censusLock);
    g_type[7301] = L"Microsoft.UI.Xaml.Controls.ComboBoxItem"; g_nameOf[7301] = L"ItemB"; MintSlot_nolock(7301);
    ReleaseSRWLockExclusive(&g_censusLock);
    OnOverlayFocused(7301);
    const auto focused = readThrough("fifth");
    check(focused.find("\"type\":\"Microsoft.UI.Xaml.Controls.ComboBoxItem\"") != std::string::npos &&
          focused.find("\"name\":\"ItemB\"") != std::string::npos,
          "Focus.changed carries the focused element's type and x:Name");
    AcquireSRWLockExclusive(&g_censusLock);
    g_type.erase(7301); g_nameOf.erase(7301); FreeSlot_nolock(7301);
    ReleaseSRWLockExclusive(&g_censusLock);
    g_lastPickHandle.store(lastPick);
    DevToolsEvents_Unregister(conn);
    CloseHandle(client);
    CloseHandle(server);
    g_commentsGeneration = -1;
}

int wmain(int argc, wchar_t** argv)
{
    if (argc == 3 && std::wstring(argv[1]) == L"--resolve-writer") {
        Sleep(150);
        return _wtoi(argv[2]);
    }
    if (argc > 3 && std::wstring(argv[1]) == L"devtools" && std::wstring(argv[2]) == L"comments") {
        Sleep(150);
        return 0;
    }
    if (argc == 8 && std::wstring(argv[1]) == L"--overlay-comment-command") {
        DevToolsTrust_InitializePosture(DevToolsAccess::Mutation);
        const InstanceHandle raw = 0x12345678;
        const std::wstring outcome = argv[4];
        g_sessionNonce = 17;
        MintSlot_nolock(101);
        g_type[101] = L"Grid";
        if (outcome != L"untracked") MintSlot_nolock(raw);
        g_type[raw] = L"TextBlock";
        g_nameOf[raw] = L"BoundTitle";
        const auto initialWire = PackWire_nolock(raw);
        DevToolsOverlay_SetAnchorBridge(
            [](InstanceHandle h, std::wstring* anchor) { return TapAnchorOf(h, anchor); },
            &TapResolveAnchor, &TapWireOf);
        CommentFixtureOpen(raw);
        auto retire = [&] {
            FreeSlot_nolock(raw);
            if (outcome == L"retired") g_type.erase(raw);
            else MintSlot_nolock(raw);
        };
        if (outcome == L"retired" || outcome == L"reused") retire();
        if (outcome == L"new-session") ++g_sessionNonce;
        unsigned spawns = 0;
        const auto command = CommentFixtureLaunch(wcstoul(argv[3], nullptr, 10), argv[2], argv[7],
            argv[6], argv[5], outcome == L"local", &spawns);
        if (outcome == L"retired-after-command" || outcome == L"reused-after-command") {
            FreeSlot_nolock(raw);
            if (outcome == L"retired-after-command") g_type.erase(raw);
            else MintSlot_nolock(raw);
        }
        if (outcome == L"new-session-after-command") ++g_sessionNonce;
        int count = 0;
        auto parsed = command.empty() ? nullptr : CommandLineToArgvW(command.c_str(), &count);
        std::wstring json = L"{\"spawns\":" + std::to_wstring(spawns) +
            L",\"raw\":\"" + std::to_wstring(raw) + L"\",\"initialWire\":\"" + std::to_wstring(initialWire) +
            L"\",\"currentWire\":\"" + std::to_wstring(PackWire_nolock(raw)) +
            L"\",\"tree\":" + CmdEnumerate({L"visualtree.enumerate"}) + L",\"args\":[";
        for (int i = 1; i < count; ++i) {
            if (i > 1) json += L",";
            json += L"\"" + DevToolsJsonEscape(parsed[i]) + L"\"";
        }
        if (parsed) LocalFree(parsed);
        json += L"]}";
        const int length = WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, json.data(),
            static_cast<int>(json.size()), nullptr, 0, nullptr, nullptr);
        std::string bytes(length, '\0');
        if (!length || !WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, json.data(),
            static_cast<int>(json.size()), bytes.data(), length, nullptr, nullptr)) return 3;
        return std::fwrite(bytes.data(), 1, bytes.size(), stdout) == bytes.size() ? 0 : 4;
    }
    if (argc == 3 && std::wstring(argv[1]) == L"--writer-failure") {
        std::wprintf(L"%s", DevToolsCommentText::WriterFailureStatus(wcstoul(argv[2], nullptr, 10)).c_str());
        return 0;
    }
    if (argc == 9 && std::wstring(argv[1]) == L"--comment-command") {
        const auto args = DevToolsCommentText::AddArguments(wcstoul(argv[3], nullptr, 10), argv[5], argv[6], argv[4]);
        const auto command = DevToolsCommentText::WriterCommand(argv[2], args, argv[8], argv[7]);
        int count = 0;
        auto parsed = CommandLineToArgvW(command.c_str(), &count);
        if (!parsed) return 2;
        std::wstring json = L"[";
        for (int i = 1; i < count; ++i) {
            if (i > 1) json += L",";
            json += L"\"" + DevToolsJsonEscape(parsed[i]) + L"\"";
        }
        LocalFree(parsed);
        json += L"]";
        const int length = WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, json.data(),
            static_cast<int>(json.size()), nullptr, 0, nullptr, nullptr);
        std::string bytes(length, '\0');
        if (!length || !WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, json.data(),
            static_cast<int>(json.size()), bytes.data(), length, nullptr, nullptr)) return 3;
        return std::fwrite(bytes.data(), 1, bytes.size(), stdout) == bytes.size() ? 0 : 4;
    }
    if (argc == 5 && std::wstring(argv[1]) == L"--read-source") {
        wchar_t* end = nullptr;
        const auto built = _wcstoui64(argv[4], &end, 10);
        if (!built || !end || *end) return 2;
        DevToolsAuthored_Init(argv[2], built);
        std::wstring text;
        const auto state = DevToolsAuthored_ReadElement(argv[3], 1, &text);
        std::wprintf(L"%s", DevToolsAuthored_StateToken(state));
        return 0;
    }
    if (argc >= 3 && std::wstring(argv[1]) == L"--guest-negotiation") return GuestNegotiation(argc, argv);
    if (argc != 1) return 2;
    int failed = 0;
    int checks = 0;
    auto check = [&](bool condition, const char* name) {
        ++checks;
        if (!condition) { ++failed; std::printf("FAIL %s\n", name); }
    };
    InputTextBox input;
    for (const auto* value : { L"", L"0", L"000", L"<tag> & \"quoted\"" }) {
        input.text = value;
        std::wstring actual = L"unread";
        check(CardReadInputBridge(&input, &actual) && actual == value,
              "shared input bridge reads exact live text, including empty and literal zero");
        check(input.refs == 1, "input bridge releases queried TextBox");
    }
    input.readResult = E_FAIL;
    std::wstring unchanged = L"unchanged";
    check(!CardReadInputBridge(&input, &unchanged) && unchanged == L"unchanged",
          "failed live getter is not successful empty text");
    input.readResult = S_OK;
    input.canRead = false;
    check(!CardReadInputBridge(&input, &unchanged), "unsupported input is refused");
    CheckCuratedText(check);
    CheckSecretRedaction(check);
    CheckReactorSecretHooks(check);
    {
        const std::wstring settings = DevToolsSettingsFile(L"Probe");
        wchar_t profile[MAX_PATH] = L"";
        GetEnvironmentVariableW(L"USERPROFILE", profile, MAX_PATH);
        check(!settings.empty() && _wcsnicmp(settings.c_str(), profile, wcslen(profile)) == 0 &&
            settings.ends_with(L"\\.winapp\\state\\devtools-Probe.setting"),
            "DevTools UI preferences are per user, in the CLI's user state folder");
    }
    CheckEmptyString(check);
    CheckLocalProvenance(check);
    CheckResourceThemeDictionary(check);
    CheckEffectiveValues(check);
    CheckCensusFollowsReparentsAndParentlessRemoves(check);
    CheckTreeDeltasFollowSubscription(check);
    CheckQueries(check);
    CheckWindowScope(check);
    CheckResourceAssign(check);
    CheckBindingEdits(check);
    DevToolsTrust_InitializePosture(DevToolsAccess::Mutation);
    {
        wchar_t self[MAX_PATH]{};
        check(GetModuleFileNameW(nullptr, self, MAX_PATH) != 0, "resolve regression locates its own child executable");
        wchar_t oldRoot[32768]{};
        const auto oldRootLength = GetEnvironmentVariableW(L"WINAPP_DEVTOOLS_SOURCE_ROOT", oldRoot, _countof(oldRoot));
        SetEnvironmentVariableW(L"WINAPP_DEVTOOLS_SOURCE_ROOT", L".");
        const auto oldCli = g_cliExe;
        g_cliExe = self;
        DevToolsWindowComment comment;
        comment.id = L"local-resolve-child"; comment.text = L"local saved comment"; comment.status = L"open";
        for (const int exitCode : {0, 7}) {
            CommentFixtureResolveWriter(self, exitCode);
            unsigned calls = 0;
            int outcome = -1;
            const auto began = GetTickCount64();
            check(TapResolveComment(comment.id.c_str(), [&](int result) { ++calls; outcome = result; }),
                "local resolve starts the owned child writer");
            check(calls == 0, "local resolve does not acknowledge CreateProcess as a saved comment");
            while (!calls && GetTickCount64() - began < 5000) {
                MSG message;
                while (PeekMessageW(&message, nullptr, 0, 0, PM_REMOVE)) {
                    TranslateMessage(&message);
                    DispatchMessageW(&message);
                }
                Sleep(10);
            }
            check(calls == 1 && outcome == exitCode, "local resolve reports the real asynchronous child exit exactly once");
            if (!calls) return 1; // Do not leave a timer holding references to a timed-out test's stack.
        }
        CommentFixtureResolveWriter(L"Z:\\missing-winapp-comment-writer.exe", 0);
        unsigned failedCalls = 0;
        check(!TapResolveComment(comment.id.c_str(), [&](int result) { if (result != 0) ++failedCalls; }) &&
            failedCalls == 1, "local resolve reports CreateProcess failure once without a pending writer");
        CommentFixtureResolveWriter(nullptr, 0);
        g_cliExe = oldCli;
        SetEnvironmentVariableW(L"WINAPP_DEVTOOLS_SOURCE_ROOT", oldRootLength ? oldRoot : nullptr);
    }
    CheckMalformedMutationHandles(check);
    auto call = [&](const wchar_t* method) {
        DevToolsRpcRequest request{};
        request.method = method;
        request.hasId = true;
        request.idRaw = L"1";
        request.params.type = DevToolsJsonType::Object;
        return HandleRpc(nullptr, request);
    };
    for (const auto* method : { L"Comment.add", L"Comment.resolve", L"Comment.delete" }) {
        const auto response = call(method);
        check(response.find(L"\"error\"") != std::wstring::npos, "comment mutation refuses missing host");
        check(response.find(L"no-cli") != std::wstring::npos, "comment refusal identifies host prerequisite");
        check(response.find(std::to_wstring(DevToolsErr::CapabilityUnsupported)) != std::wstring::npos,
              "comment refusal has CapabilityUnsupported code");
    }
    check(call(L"Comment.list").find(L"\"total\":0") != std::wstring::npos, "empty comment snapshot is real data");
    const auto negotiated = call(L"DevTools.negotiate");
    check(negotiated.find(L"Comment.add") != std::wstring::npos, "real host-dependent methods remain implemented");
    check(negotiated.find(L"Internal.") == std::wstring::npos, "internal methods are not advertised");
    check(negotiated.find(L"\"reactor\":{\"present\":false,\"agent\":\"absent\"}") != std::wstring::npos,
          "negotiate says an app without Reactor and without a managed agent has no Reactor");
    {
        const auto described = call(L"Reactor.describe");
        check(described.find(L"\"state\":\"absent\"") != std::wstring::npos &&
              described.find(L"\"nodes\":[]") != std::wstring::npos,
              "Reactor.describe answers absent without walking the tree");
        // A cached Reactor element counts as authored only while its census slot still has the generation it was
        // described at; a reused slot is a different element.
        CensusSnapshot cs;
        cs.type[11] = L"Microsoft.UI.Xaml.Controls.Button";
        cs.type[12] = L"Microsoft.UI.Xaml.Controls.TextBlock";
        cs.wire[11] = 1101;
        cs.wire[12] = 1299;
        AcquireSRWLockExclusive(&g_reactorAuthoredLock);
        g_reactorAnnotations.clear();
        g_reactorByWire.clear();
        for (const auto& [ih, wire] : { std::pair<InstanceHandle, unsigned long long>{ 11, 1101 }, { 12, 1201 }, { 13, 1301 } }) {
            ReactorAnnotation annotation;
            annotation.wire = wire;
            annotation.element = L"Button";
            g_reactorAnnotations[ih] = annotation;
            g_reactorByWire[wire] = ih;
        }
        ReleaseSRWLockExclusive(&g_reactorAuthoredLock);
        std::set<InstanceHandle> authored;
        TapReactorAddAuthored(cs, authored);
        check(authored == std::set<InstanceHandle>{ 11 }, "Reactor-authored elements join the authored set by live wire only");
        check(TapReactorAuthoredWire(1101) && !TapReactorAuthoredWire(1299),
              "the inspector asks the same Reactor-authored set by wire");

        // What every surface shows for a Reactor element comes from the same annotation.
        ReactorAnnotation button;
        button.wire = 1101;
        button.element = L"Button";
        button.key = L"inc";
        button.file = L"C:\\src\\TaskBoard\\App.cs";
        button.line = 74;
        button.owner = L"Counter";
        check(TapReactorLabel(button) == L"Button" && TapReactorShortSource(button) == L"App.cs:74",
              "an element reads as its kind and its call site as File.cs:line");
        const std::wstring searchText = TapReactorSearchText(button);
        check(searchText.find(L"key=inc") != std::wstring::npos && searchText.find(L"App.cs:74") != std::wstring::npos,
              "search matches an element by key and by call site");
        const std::wstring match = TapReactorMatchJson(button);
        check(match.find(L"\"owner\":\"Counter\"") != std::wstring::npos && match.find(L"\"line\":74") != std::wstring::npos,
              "a search match carries the rendering component and the call site");
        ReactorAnnotation counter;
        counter.wire = 1201;
        counter.element = L"Component";
        counter.component = L"Counter";
        check(TapReactorLabel(counter) == L"<Counter>" &&
              TapReactorSearchText(counter).find(L"<Counter>") != std::wstring::npos,
              "a component element reads and matches as <Counter>");
        ReactorAnnotation root;
        root.wire = 1301;
        root.element = L"VStack";
        root.host = true;
        root.hostKind = L"window";
        root.windowKey = L"Settings";
        root.rootName = L"SettingsPage";
        root.mountFile = L"C:\\nowhere\\App.cs";
        root.mountLine = 12;
        const std::wstring surface = TapReactorSurfaceJson(root);
        check(TapReactorLabel(root) == L"<SettingsPage>" &&
              surface.find(L"\"root\":{\"kind\":\"class\",\"name\":\"SettingsPage\"}") != std::wstring::npos &&
              surface.find(L"\"mountLine\":12") != std::wstring::npos && surface.find(L"\"windowKey\":\"Settings\"") != std::wstring::npos,
              "Surface.list names a window's Reactor root and where it was mounted");
        {
            ReactorSource named;
            named.node = counter;
            named.exact = true;
            check(TapReactorSourceJson(named).find(L"\"name\"") == std::wstring::npos,
                  "Source.get's Reactor part has no name for an element assigned to no variable");
            named.node.name = L"SaveButton";
            named.node.nameSource = L"csharp-variable";
            check(TapReactorSourceJson(named).find(L"\"name\":\"SaveButton\",\"nameSource\":\"csharp-variable\"") != std::wstring::npos,
                  "Source.get's Reactor part names the C# variable, so a comment on the element keeps it like an x:Name");
        }
        AcquireSRWLockExclusive(&g_reactorAuthoredLock);
        g_reactorAnnotations[11] = button;
        g_reactorAnnotations[12] = counter;
        ReleaseSRWLockExclusive(&g_reactorAuthoredLock);
        std::vector<DevToolsWindowNode> rows(3);
        rows[0].handle = 1101; rows[0].type = L"Microsoft.UI.Xaml.Controls.Button";
        rows[1].handle = 1201; rows[1].type = L"Microsoft.UI.Xaml.Controls.Border";
        rows[2].handle = 1299; rows[2].type = L"Microsoft.UI.Xaml.Controls.TextBlock";
        TapReactorLabelNodes(rows);
        check(rows[0].reactorLabel.empty() && rows[0].reactorSource == L"key=inc  App.cs:74",
              "an inspector row keeps a matching WinUI type and shows the key and call site");
        check(rows[1].reactorLabel == L"<Counter>" && rows[2].reactorLabel.empty() && rows[2].reactorSource.empty(),
              "a component row reads <Counter>; a control no Reactor element produced is unchanged");
        {
            // A Hot Reload that swaps two buttons keeps both controls and swaps only what they show.
            const auto described = [](ReactorAnnotation first, ReactorAnnotation second) {
                const auto before = TapReactorSnapshotByWire();
                const auto version = g_reactorAuthoredVersion.load();
                first.wire = 1501; second.wire = 1502;
                AcquireSRWLockExclusive(&g_reactorAuthoredLock);
                g_reactorAnnotations = { { 21, first }, { 22, second } };
                TapReactorIndexAnnotations_locked(before);
                ReleaseSRWLockExclusive(&g_reactorAuthoredLock);
                return g_reactorAuthoredVersion.load() != version;
            };
            ReactorAnnotation add, reset;
            add.element = reset.element = L"Button";
            add.name = L"addButton"; add.line = 26;
            reset.name = L"resetButton"; reset.line = 27;
            described(add, reset);
            check(!described(add, reset), "describing the same elements again leaves the inspector alone");
            check(described(reset, add), "a reorder that reuses its controls relabels the inspector");
            add.line = 40;
            check(described(reset, add), "so does an edit that only moves a call site");

            // Opening the inspector again keeps the rows it shows, so a pick made before they are refreshed stays protected.
            const auto shown = g_reactorShownVersion.load();
            const auto diag = std::exchange(g_diag, reinterpret_cast<IXamlDiagnostics*>(1));
            g_testWindowOpen = true;
            OpenInprocWindow();
            g_testWindowOpen = false;
            g_diag = diag;
            check(g_reactorShownVersion.load() == shown && shown != g_reactorAuthoredVersion.load(),
                  "opening an open inspector does not mark its old rows as current");
        }
        {
            // Two containers of the same shape, each with a deleteButton, swapped over the same controls.
            const auto label = [](const wchar_t* first, const wchar_t* second, unsigned int line, const wchar_t* key = L"") {
                ReactorAnnotation top, box, inner;
                top.element = box.element = L"Stack"; inner.element = L"Button";
                inner.name = L"deleteButton"; inner.line = line; inner.key = key;
                std::vector<DevToolsWindowNode> nodes(5);
                AcquireSRWLockExclusive(&g_reactorAuthoredLock);
                g_reactorAnnotations.clear();
                const auto put = [&](size_t i, InstanceHandle parent, ReactorAnnotation a) {
                    a.wire = 1601 + i; a.parent = parent;
                    nodes[i].handle = a.wire;
                    g_reactorAnnotations[31 + i] = a;
                };
                put(0, 0, top);
                box.name = first;  put(1, 31, box); put(2, 32, inner);
                box.name = second; put(3, 31, box); put(4, 34, inner);
                ReleaseSRWLockExclusive(&g_reactorAuthoredLock);
                TapReactorLabelNodes(nodes);
                return nodes;
            };
            const auto before = label(L"apples", L"pears", 40), after = label(L"pears", L"apples", 41);
            check(before[2].reactorId == after[4].reactorId && before[2].reactorId != after[2].reactorId,
                  "an element's identity follows its container to another control, wherever its call site moved");
            check(before[0].reactorId == after[0].reactorId, "the root keeps its identity");
            check(label(L"apples", L"pears", 40, L"k")[2].reactorId.find(L"deleteButton") == std::wstring::npos,
                  "a key takes precedence over the C# name");
            const auto unnamed = label(L"", L"", 40), firstNamed = label(L"apples", L"", 40);
            check(unnamed[1].reactorId != unnamed[3].reactorId && firstNamed[3].reactorId == unnamed[3].reactorId,
                  "unnamed siblings are told apart by their place, which naming another sibling does not change");
            const auto same = label(L"row", L"row", 40);
            check(same[1].reactorId == same[3].reactorId, "siblings with one name stay ambiguous, so neither is followed");
        }
        {
            // A ReactorHostControl selected by its XAML x:Name sits above the island root it renders, so get-state
            // through it still names the root component's hooks.
            ReactorAnnotation island;
            island.wire = 1401;
            island.host = true;
            island.hostKind = L"island";
            island.rootName = L"LibPanel";
            DevToolsReactorPublished::Hook on;
            on.name = L"on";
            island.hooks = { on };
            AcquireSRWLockExclusive(&g_reactorAuthoredLock);
            g_reactorAnnotations[14] = island;
            ReleaseSRWLockExclusive(&g_reactorAuthoredLock);
            g_parent[14] = 15; g_parent[15] = 16; // island root -> ContentPresenter -> ReactorHostControl
            const auto hosted = TapReactorHostedRootHooks(16, L"LibPanel");
            check(hosted.size() == 1 && hosted[0].name == L"on", "a host control above an island root names its root's hooks");
            check(TapReactorHostedRootHooks(16, L"OtherPanel").empty(), "but not for another root component");
            check(TapReactorHostedRootHooks(17, L"LibPanel").empty(), "and not from an element the island is not inside");
            g_parent.erase(14); g_parent.erase(15);
        }
        AcquireSRWLockExclusive(&g_reactorAuthoredLock);
        g_reactorAnnotations.clear();
        g_reactorByWire.clear();
        ReleaseSRWLockExclusive(&g_reactorAuthoredLock);
        check(call(L"Reactor.element").find(L"\"error\"") != std::wstring::npos, "Reactor.element requires a handle");
        check(DevToolsProtocolFindMethod(L"Reactor.element") != nullptr, "Reactor.element is a protocol method");
        for (const auto* method : { L"Reactor.component", L"Reactor.setState", L"Reactor.rerender", L"Reactor.invokeHandler",
                                    L"Resource.get", L"Resource.set" }) {
            check(DevToolsProtocolFindMethod(method) != nullptr, "each Reactor component and resource method is a protocol method");
            check(call(method).find(L"\"error\"") != std::wstring::npos, "and requires its parameters");
        }
        const auto* setState = DevToolsProtocolFindMethod(L"Reactor.setState");
        const auto* component = DevToolsProtocolFindMethod(L"Reactor.component");
        const auto* resourceSet = DevToolsProtocolFindMethod(L"Resource.set");
        check(setState && setState->access == DevToolsAccess::Mutation && resourceSet && resourceSet->access == DevToolsAccess::Mutation &&
              component && component->access == DevToolsAccess::Read, "writes need Mutation access; reading a component needs Read");
        auto callWith = [&](const wchar_t* method, const wchar_t* params) {
            DevToolsRpcRequest request{};
            request.method = method;
            request.hasId = true;
            request.idRaw = L"1";
            DevToolsJsonParse(params, request.params);
            return HandleRpc(nullptr, request);
        };
        check(callWith(L"Reactor.setState", L"{\"handle\":\"1\",\"hook\":-1,\"value\":\"1\"}").find(L"\"error\"") != std::wstring::npos,
              "a negative hook index is refused before the app is asked");
        check(callWith(L"Resource.set", L"{\"handle\":\"1\",\"key\":\"K\",\"value\":\"1\",\"scope\":\"window\"}").find(L"\"error\"") != std::wstring::npos,
              "Resource.set takes only element or app scope");

        // Reactor trace events: the agent's stream fills the kept log and the error count. With no app
        // dispatcher the overlay refresh is skipped; an earlier test's fake dispatcher token must not be posted to.
        auto* const dispatcherBeforeReactor = g_dispatcher;
        g_dispatcher = nullptr;
        {
            std::lock_guard<std::mutex> lock(g_reactorPumpLock);
            g_reactorLog.clear();
            g_reactorErrors = 0;
        }
        TapReactorPumpLine("EVENT {\"seq\":1,\"kind\":\"renderError\",\"level\":\"error\",\"event\":\"RenderError\",\"log\":true,\"replay\":true,\"component\":\"Counter\"}");
        TapReactorPumpLine("EVENT {\"seq\":2,\"kind\":\"state\",\"level\":\"verbose\",\"event\":\"StateChange\"}");
        TapReactorPumpLine("EVENT {\"seq\":3,\"kind\":\"warning\",\"level\":\"warning\",\"event\":\"Warning\",\"log\":true,\"message\":\"m\"}");
        TapReactorPumpLine("not an event line");
        TapReactorPumpLine("EVENT {broken");
        {
            std::lock_guard<std::mutex> lock(g_reactorPumpLock);
            check(g_reactorLog.size() == 2 && g_reactorLog[0].severity == 3 && g_reactorLog[1].seq == 3,
                  "warnings and errors are kept in order; state changes and malformed lines are not");
            check(g_reactorErrors == 1, "a render error counts toward the overlay's error badge, replayed or not");
            g_reactorLog.clear();
            g_reactorErrors = 0;
            g_reactorWarnings = 0;
        }
        // Keyed-list bailouts (Reactor's old dev menu was the only place they showed) count once each on the badge.
        TapReactorPumpLine("EVENT {\"seq\":4,\"kind\":\"keyedList\",\"level\":\"warning\",\"event\":\"KeyedListDiagnostic\",\"log\":true,\"control\":\"ListView\",\"problem\":\"duplicateKey\",\"count\":1,\"first\":true}");
        TapReactorPumpLine("EVENT {\"seq\":5,\"kind\":\"keyedList\",\"level\":\"warning\",\"event\":\"KeyedListDiagnostic\",\"log\":true,\"control\":\"ListView\",\"problem\":\"duplicateKey\",\"count\":4}");
        {
            std::lock_guard<std::mutex> lock(g_reactorPumpLock);
            check(g_reactorLog.size() == 2, "both keyed-list entries are kept in the log");
            check(g_reactorWarnings == 1 && g_reactorErrors == 0,
                  "a keyed-list bailout counts on the badge once; firing again is logged but not counted");
            g_reactorLog.clear();
            g_reactorWarnings = 0;
        }
        check(DevToolsProtocolFindMethod(L"Reactor.logs") != nullptr && DevToolsProtocolFindMethod(L"Reactor.enable") != nullptr,
              "Reactor.logs and Reactor.enable are protocol methods");
        check(call(L"Reactor.logs").find(L"\"state\":\"absent\"") != std::wstring::npos,
              "Reactor.logs answers absent in an app without Reactor");
        check(callWith(L"Reactor.logs", L"{\"level\":\"loud\"}").find(L"bad-args") != std::wstring::npos &&
              callWith(L"Reactor.logs", L"{\"since\":-1}").find(L"\"error\"") != std::wstring::npos,
              "Reactor.logs refuses an unknown level or a negative seq");
        check(callWith(L"Reactor.enable", L"{\"renders\":1}").find(L"bad-args") != std::wstring::npos,
              "Reactor.enable takes renders as a boolean");
        check(callWith(L"Reactor.enable", L"{\"renders\":true}").find(L"\"enabled\":true") != std::wstring::npos &&
              call(L"Reactor.disable").find(L"\"enabled\":false") != std::wstring::npos,
              "the Reactor domain is enabled and disabled like the others");

        // A comment marker's anchor for a Reactor element names its project-relative call site.
        ReactorAnnotation site;
        site.file = L"C:\\nowhere\\TaskBoard\\App.cs";
        site.line = 74;
        site.column = 13;
        site.element = L"Button";
        site.key = L"inc";
        site.owner = L"Counter";
        const auto encoded = DevToolsReactorAnchor::Encode(TapReactorSiteOf(site));
        DevToolsReactorAnchor::Site decoded;
        check(DevToolsReactorAnchor::Decode(encoded, &decoded) && decoded.file == L"App.cs" && decoded.line == 74 &&
              decoded.column == 13 && decoded.owner == L"Counter" && decoded.key == L"inc",
              "a Reactor element's marker anchor carries its call site, key and component");
        check(TapResolveAnchor(encoded.c_str()) == 0, "an anchor no live element matches resolves to nothing");
        g_dispatcher = dispatcherBeforeReactor;
    }
    for (const auto* method : { L"Internal.pageInspectable", L"Internal.contentRoot", L"DevTools.cancel" }) {
        const auto response = call(method);
        check(response.find(std::to_wstring(DevToolsErr::MethodNotFound)) != std::wstring::npos,
              "excluded or unsupported method is refused");
    }
    check(DevToolsProtocolFindMethod(L"DevTools.ping") != nullptr, "native ping remains implemented");
    check(DevToolsProtocolFindMethod(L"HotReload.setProperty") != nullptr, "inspector property editing remains");
    // Only enqueue and terminal COM setters are replaced; RPC, census and dispatch operation are real.
    g_dispatcher = reinterpret_cast<IInspectable*>(1); // The enqueue adapter never dereferences this token.
    g_testEnqueueUiOperation = HoldEnqueue;
    g_testPropertyMutation = ObserveMutation;
    const int inspectorChecks = checks, inspectorFailures = failed;
    CheckExternalInspector(check);
    std::printf("External inspector: checks=%d passed=%d failed=%d\n",
        checks - inspectorChecks, checks - inspectorChecks - (failed - inspectorFailures),
        failed - inspectorFailures);
    check(BindingCallerScope(), "actual binding state release owns MTA with initially uninitialized caller");
    check(BindingCallerRejectsSta(), "binding initialization failure preserves caller STA and reports HRESULT");
    for (bool byName : { false, true }) for (bool clear : { false, true }) {
        check(QueuedMutation(byName, clear, false), "unchanged selected element is mutated successfully");
        check(QueuedMutation(byName, clear, true), "retired selection cannot mutate a replacement element");
    }
    for (bool clear : {false, true}) {
        check(QueuedMutation(false, clear, false, true), "canonical numeric JSON handles still mutate the selected element");
        check(QueuedMutation(false, clear, true, true), "numeric JSON handles cannot mutate a retired replacement");
    }
    {
        const auto newer = PushCommentSnapshot(5, L"newer");
        const auto older = PushCommentSnapshot(3, L"older");
        check(newer.find(L"\"stale\":false") != std::wstring::npos && older.find(L"\"stale\":true") != std::wstring::npos,
              "an older store generation is reported stale");
        {
            std::lock_guard<std::mutex> lock(g_commentsMutex);
            check(g_comments.size() == 1 && g_comments[0].id == L"newer",
                  "an older store generation cannot replace a newer comment snapshot");
        }
        g_commentsGeneration = -1;
        check(PushCommentSnapshot(7, L"counted", 2).find(L"\"stale\":false") != std::wstring::npos,
              "a push that counts resolved comments is accepted");
        g_commentsGeneration = -1;
    }
    CheckCommentAndSurfaceEvents(check);
    {
        // A comment set larger than one pipe line arrives in parts and is applied once, from the last part.
        auto part = [](const std::wstring& batch, int index, int count, const std::wstring& data) {
            DevToolsJson params;
            DevToolsJsonParse(L"{\"batch\":\"" + batch + L"\",\"part\":" + std::to_wstring(index) + L",\"parts\":" +
                std::to_wstring(count) + L",\"data\":\"" + DevToolsJsonEscape(data) + L"\"}", params);
            return params;
        };
        std::wstring set = L"{\"generation\":9,\"comments\":[";
        for (int i = 0; i < 1000; ++i)
            set += (i ? L"," : L"") + std::wstring(L"{\"id\":\"c") + std::to_wstring(i) + L"\",\"text\":\"note \\\"" + std::to_wstring(i) + L"\\\"\"}";
        set += L"]}";
        const std::wstring first = set.substr(0, set.size() / 3), second = set.substr(first.size(), set.size() / 3),
            third = set.substr(first.size() + second.size());
        DevToolsJson joined; std::wstring error;
        const auto a = TapStageCommentPart(part(L"A", 0, 3, first), &joined, &error);
        const auto other = TapStageCommentPart(part(L"B", 0, 2, L"{\"comments\":"), &joined, &error);
        const auto b = TapStageCommentPart(part(L"A", 1, 3, second), &joined, &error);
        const auto c = TapStageCommentPart(part(L"A", 2, 3, third), &joined, &error);
        const DevToolsJson* comments = joined.Find(L"comments");
        check(a == 1 && other == 1 && b == 2 && c == 0 && error.empty() && comments && comments->arr.size() == 1000 &&
              joined.GetInt(L"generation", -1) == 9 && comments->arr[999].GetString(L"text") == L"note \"999\"",
              "a 1,000-comment set arrives in parts, alongside another push, and is applied whole");
        error.clear();
        TapStageCommentPart(part(L"C", 0, 3, first), &joined, &error);
        TapStageCommentPart(part(L"C", 2, 3, third), &joined, &error);
        check(!error.empty(), "a part that skips one fails the push instead of applying a partial set");
        error.clear();
        TapStageCommentPart(part(L"D", 1, 2, second), &joined, &error);
        check(!error.empty(), "a part without its batch's first part is refused");
        std::lock_guard<std::mutex> lock(g_commentPushMutex);
        g_commentPushStages.clear();
    }
    {
        // A push the app cannot use is said in the app, not only in the reply.
        const auto request = DevToolsRpcParse(L"{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"Internal.setComments\","
            L"\"params\":{\"batch\":\"E\",\"part\":1,\"parts\":2,\"data\":\"x\"}}");
        std::wstring reply;
        std::thread caller([&] { reply = HandleRpc(nullptr, request); });
        IUnknown* handler = nullptr;
        {
            std::unique_lock<std::mutex> lock(g_heldMutex);
            if (g_heldReady.wait_for(lock, std::chrono::seconds(3), [] { return g_heldHandler != nullptr; })) {
                handler = g_heldHandler;
                g_heldHandler = nullptr;
            }
        }
        if (handler) {
            IDispatcherQueueHandler* callback = nullptr;
            if (SUCCEEDED(handler->QueryInterface(IID_PPV_ARGS(&callback)))) { callback->Invoke(); callback->Release(); }
            handler->Release();
        }
        caller.join();
        check(handler && reply.find(L"comment-push-incomplete") != std::wstring::npos,
              "an unusable comment push fails with a reason and raises a notice in the app");
    }
    {
        // TextBox (app) -> Grid (template) -> PlaceholderTextContentPresenter (template): a pick on the placeholder
        // selects the TextBox the developer wrote.
        g_parent.clear();
        g_parent[3] = 2; g_parent[2] = 1; g_parent[1] = 0; g_parent[6] = 3;
        AcquireSRWLockExclusive(&g_sourceUriLock);
        g_sourceInfo.clear();
        g_sourceInfo[1] = SourceInfoEntry{ L"ms-appx:///MainPage.xaml", 0 };
        g_sourceInfo[2] = SourceInfoEntry{ L"ms-appx:///Microsoft.UI.Xaml/Themes/themeresources.xaml", 0 };
        g_sourceInfo[3] = SourceInfoEntry{ L"ms-appx:///Microsoft.UI.Xaml/Themes/themeresources.xaml", 0 };
        g_sourceInfo[4] = SourceInfoEntry{ L"", 0 };
        g_sourceInfo[6] = SourceInfoEntry{ L"", 0 };
        g_sourceInfo[5] = SourceInfoEntry{ L"ms-appx:///Microsoft.UI.Xaml/Themes/generic.xaml", 0 };
        ReleaseSRWLockExclusive(&g_sourceUriLock);
        check(PickTarget(3) == 1, "a pick on a control template part selects its nearest app-authored ancestor");
        check(PickTarget(1) == 1, "a pick on app XAML keeps the hit");
        check(PickTarget(6) == 1, "runtime-generated text with no source selects its nearest app-authored ancestor");
        check(PickTarget(4) == 4, "a sourceless hit with no app-authored ancestor is kept");
        check(PickTarget(5) == 5, "a framework hit with no app-authored ancestor is kept");
        // With a bound source root, authored means a file under it, whatever the package layout contains.
        wchar_t temp[MAX_PATH]{};
        GetTempPathW(MAX_PATH, temp);
        const std::wstring root = std::wstring(temp) + L"winapp-pick-root-" + std::to_wstring(GetCurrentProcessId());
        CreateDirectoryW(root.c_str(), nullptr);
        CreateDirectoryW((root + L"\\Pages").c_str(), nullptr);
        const std::wstring page = root + L"\\Pages\\Main.xaml";
        const HANDLE created = CreateFileW(page.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (created != INVALID_HANDLE_VALUE) CloseHandle(created);
        DevToolsAuthored_Init(root, 0);
        AcquireSRWLockExclusive(&g_sourceUriLock);
        g_sourceInfo[1] = SourceInfoEntry{ L"ms-appx:///Pages/Main.xaml", 0 };
        ReleaseSRWLockExclusive(&g_sourceUriLock);
        check(PickTarget(3) == 1, "with a source root, a template part selects the ancestor declared in a project file");
        AcquireSRWLockExclusive(&g_sourceUriLock);
        g_sourceInfo[1] = SourceInfoEntry{ L"ms-appx:///Pages/NotInProject.xaml", 0 };
        ReleaseSRWLockExclusive(&g_sourceUriLock);
        check(PickTarget(3) == 3, "an ancestor whose source is not a project file is not treated as authored");
        {
            // A packaged app compiles its own pages into resources.pri, while a referenced library's XAML is copied
            // loose beside the exe. With a source root, "your XAML" follows the project on disk, as a pick does,
            // not that layout scan: the app's page is authored and the library's file outside the project is not.
            AcquireSRWLockExclusive(&g_sourceUriLock);
            g_sourceInfo[1] = SourceInfoEntry{ L"ms-appx:///Pages/Main.xaml", 0 };
            g_sourceInfo[2] = SourceInfoEntry{ L"ms-appx:///LibW/Control1.xaml", 0 };
            ReleaseSRWLockExclusive(&g_sourceUriLock);
            const bool had1 = g_type.count(1) != 0, had2 = g_type.count(2) != 0;
            if (!had1) { MintSlot_nolock(1); g_type[1] = L"Page"; }
            if (!had2) { MintSlot_nolock(2); g_type[2] = L"TextBlock"; }
            CensusSnapshot cs;
            cs.type = g_type; cs.children = { g_children.begin(), g_children.end() }; cs.parent = { g_parent.begin(), g_parent.end() };
            for (auto& kv : g_type) cs.wire[kv.first] = PackWire_nolock(kv.first);
            SourceInfo_Snapshot(cs.sourceUri);
            const AuthoredVerdicts verdicts = ClassifyAuthored(cs, true);
            check(!verdicts.err && verdicts.authored.count(1) == 1 && verdicts.authored.count(2) == 0 && !verdicts.denylistFallback,
                  "with a source root, the default tree shows the project's page and not a library file outside it");
            if (!had1) g_type.erase(1);
            if (!had2) g_type.erase(2);
        }
        // An app-authored ControlTemplate (NavigationViewItem -> template Border "Backplate" -> text): a pick on
        // the template part selects the item the developer declared, not the part.
        const std::wstring styles = root + L"\\Styles.xaml";
        const std::string stylesText =
            "<ResourceDictionary>\r\n"
            "  <!-- <ControlTemplate> in a comment does not count -->\r\n"
            "  <Style TargetType=\"NavigationViewItem\"><Setter Property=\"Template\"><Setter.Value>\r\n"
            "    <ControlTemplate TargetType=\"NavigationViewItem\">\r\n"
            "      <Border x:Name=\"Backplate\" />\r\n"
            "    </ControlTemplate>\r\n"
            "  </Setter.Value></Setter></Style>\r\n"
            "  <DataTemplate><TextBlock /></DataTemplate>\r\n"
            "</ResourceDictionary>\r\n";
        const HANDLE stylesFile = CreateFileW(styles.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (stylesFile != INVALID_HANDLE_VALUE) {
            DWORD written = 0;
            WriteFile(stylesFile, stylesText.data(), (DWORD)stylesText.size(), &written, nullptr);
            CloseHandle(stylesFile);
        }
        DevToolsAuthored_Init(root, 0);
        AcquireSRWLockExclusive(&g_sourceUriLock);
        g_sourceInfo[1] = SourceInfoEntry{ L"ms-appx:///Pages/Main.xaml", 0, 1, 1 };
        g_sourceInfo[2] = SourceInfoEntry{ L"ms-appx:///Styles.xaml", 0, 5, 7 };
        g_sourceInfo[3] = SourceInfoEntry{ L"", 0 };
        ReleaseSRWLockExclusive(&g_sourceUriLock);
        check(DevToolsAuthored_IsControlTemplatePart(L"ms-appx:///Styles.xaml", 5, 7), "a declaration inside <ControlTemplate> is a template part");
        check(!DevToolsAuthored_IsControlTemplatePart(L"ms-appx:///Styles.xaml", 8, 17), "a DataTemplate declaration is not a template part");
        check(!DevToolsAuthored_IsControlTemplatePart(L"ms-appx:///Styles.xaml", 3, 3), "a commented <ControlTemplate> does not open a template");
        check(PickTarget(3) == 1, "a pick inside the app's own ControlTemplate selects the declared templated parent");
        check(PickTarget(2) == 1, "a pick on an app-authored template part selects the declared templated parent");
        DeleteFileW(styles.c_str());
        DevToolsAuthored_Init(L"", 0);
        DeleteFileW(page.c_str());
        RemoveDirectoryW((root + L"\\Pages").c_str());
        RemoveDirectoryW(root.c_str());
        g_parent.clear();
        AcquireSRWLockExclusive(&g_sourceUriLock);
        g_sourceInfo.clear();
        ReleaseSRWLockExclusive(&g_sourceUriLock);
    }
    {
        // After a navigation, several hundred new elements lack source info: one request classifies all of them.
        for (InstanceHandle h = 5001; h <= 5350; ++h) { MintSlot_nolock(h); g_type[h] = L"TextBlock"; }
        CensusSnapshot cs;
        cs.type = g_type; cs.children = { g_children.begin(), g_children.end() }; cs.parent = { g_parent.begin(), g_parent.end() };
        for (auto& kv : g_type) cs.wire[kv.first] = PackWire_nolock(kv.first);
        SourceInfo_Snapshot(cs.sourceUri);
        const AuthoredVerdicts verdicts = ClassifyAuthored(cs, true);
        check(!verdicts.err && verdicts.classifiedNodes >= 350,
              "one request classifies a navigation's worth of new elements");
        for (InstanceHandle h = 5001; h <= 5350; ++h) g_type.erase(h);
        AcquireSRWLockExclusive(&g_sourceUriLock);
        g_sourceInfo.clear();
        ReleaseSRWLockExclusive(&g_sourceUriLock);
    }
    {
        // Reactor.component asks about one element. While a list churns elsewhere (the cache is never current), an
        // element already described is answered from the cache, a new one gets a description of its own subtree,
        // and a whole-tree refresh describes once instead of retrying while the tree keeps changing.
        static int describes = 0;
        static InstanceHandle described = 1;
        g_testReactorDescribeOnce = [](InstanceHandle subtree, bool* complete) {
            ++describes;
            described = subtree;
            *complete = false;
            g_treeEpoch.fetch_add(1);
            return true;
        };
        static bool exactAnswer = true;
        g_testReactorAgent = [](unsigned long long, const wchar_t*) -> std::wstring {
            return std::wstring(L"{\"state\":\"ok\",\"exact\":") + (exactAnswer ? L"true" : L"false") +
                   L",\"component\":{\"kind\":\"class\",\"name\":\"VRow\"},"
                   L"\"hooks\":[{\"index\":0,\"kind\":\"state\",\"value\":\"0\"}]}";
        };
        {
            std::lock_guard<std::mutex> lock(g_reactorStatusLock);
            g_reactorStatus = TapReactorStatus{};
            g_reactorStatus.present = true;
            g_reactorStatus.agent = L"ok";
            g_reactorStatus.annotations = L"agent";
            g_reactorStatusAt = GetTickCount64();
        }
        MintSlot_nolock(7001);
        MintSlot_nolock(7002);
        MintSlot_nolock(7003);
        const auto row = PackWire_nolock(7001), fresh = PackWire_nolock(7002), inner = PackWire_nolock(7003);
        AcquireSRWLockExclusive(&g_reactorAuthoredLock);
        ReactorAnnotation vrow;
        vrow.wire = row;
        vrow.element = L"Component";
        vrow.component = L"VRow";
        DevToolsReactorPublished::Hook clicks;
        clicks.name = L"clicks";
        clicks.line = 68;
        vrow.hooks.push_back(clicks);
        DevToolsReactorPublished::Hook filter;
        filter.name = L"filter";
        filter.index = 1;   // dropped, as the next hook has none
        filter.line = 74;
        vrow.hooks.push_back(filter);
        filter.name = L"unplaced";
        filter.indexed = false;
        filter.line = 0;
        vrow.hooks.push_back(filter);
        g_reactorAnnotations[7001] = vrow;
        g_reactorCacheWhole = false;
        ReleaseSRWLockExclusive(&g_reactorAuthoredLock);

        const std::wstring known = CmdReactorComponent(row);
        check(describes == 0 && known.find(L"\"name\":\"clicks\"") != std::wstring::npos,
              "Reactor.component on a described element asks the agent only, and names hooks from the cache");
        check(known.find(L"\"line\":68,\"name\":\"clicks\"") != std::wstring::npos, "a named hook says the line Reactor recorded");
        check(known.find(L"\"unindexedHooks\":[{\"line\":74,\"name\":\"filter\"},{\"name\":\"unplaced\"}]") != std::wstring::npos,
              "so does a hook without an index, and one with no recorded line leaves it out");
        CmdReactorComponent(fresh);
        check(describes == 1 && described == 7002,
              "a component the cache does not know yet gets one description of its own subtree, not the whole tree");
        describes = 0;
        exactAnswer = false;
        CmdReactorComponent(inner);
        check(describes == 2 && described == 0,
              "an element inside a component the cache does not know yet: its subtree, then the whole tree to find the component");
        exactAnswer = true;
        describes = 0;
        TapReactorRefreshAuthored();
        check(describes == 1 && described == 0, "a whole-tree refresh describes once while the tree keeps changing");

        {
            // A component's definition comes from the build's PDB. Once the app runs the file as edited, the answer is no
            // longer stale and says where the body is now; an edit that wasn't applied still is.
            wchar_t temp[MAX_PATH]{};
            GetTempPathW(MAX_PATH, temp);
            const std::wstring source = std::wstring(temp) + L"winapp-hot-reload-" + std::to_wstring(GetCurrentProcessId()) + L".cs";
            auto write = [&](const char* text) {
                const HANDLE file = CreateFileW(source.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
                if (file == INVALID_HANDLE_VALUE) return;
                DWORD written = 0;
                WriteFile(file, text, (DWORD)strlen(text), &written, nullptr);
                CloseHandle(file);
            };
            static std::wstring agentAnswer, compiled;
            std::wstring built(64, L'0');
            g_testReactorAgent = [](unsigned long long, const wchar_t*) { return agentAnswer; };
            auto answerFor = [&](const wchar_t* component, const wchar_t* declared, int line, int column) {
                const std::wstring file = DevToolsJsonEscape(source);
                agentAnswer = std::wstring(L"{\"state\":\"ok\",\"exact\":true,\"component\":{") + component + L"},";
                if (*declared) agentAnswer += L"\"declared\":{\"file\":\"" + file + L"\"," + declared + L"},";
                agentAnswer += L"\"definition\":{\"file\":\"" + file + L"\",\"line\":" + std::to_wstring(line) + L",\"column\":" +
                    std::to_wstring(column) + L",\"method\":\"Counter.Render\",\"checksumAlgorithm\":\"SHA256\",\"checksum\":\"" +
                    built + L"\",\"compiled\":[" + compiled + L"]}}";
                DevToolsJson answer;
                DevToolsJsonParse(CmdReactorComponent(row), answer);
                const DevToolsJson* at = answer.Find(L"definition");
                if (at && at->Find(L"compiled")) return std::wstring(L"leaks compiled");
                return !at ? std::wstring(L"none") : std::to_wstring(at->GetInt(L"line", 0)) + L":" +
                    std::to_wstring(at->GetInt(L"column", 0)) + (at->GetBool(L"stale", false) ? L" stale" : L"");
            };
            const wchar_t* counter = L"\"kind\":\"class\",\"name\":\"Counter\"";
            const char* edited = "// added\nclass Counter : Component\n{\n    public override Element Render()\n    {\n"
                                 "        return Memo(ctx => TextBlock(\"x\"));\n    }\n}\n";
            auto runs = [](const char* text) { compiled = L"\"00\",\"" + DevToolsContentHash(std::wstring(text, text + strlen(text))) + L"\""; };
            write(edited);
            check(answerFor(counter, L"", 4, 5) == L"4:5 stale", "an edited file is stale when the app says nothing about what it runs");
            runs("class Counter : Component { public override Element Render() => Memo(ctx => TextBlock(\"some other text, as built, long enough to hash\")); }");
            check(answerFor(counter, L"", 4, 5) == L"4:5 stale", "and while the app runs other source, whenever the file was saved");
            runs(edited);
            check(answerFor(counter, L"", 4, 5) == L"5:5", "once the app runs it, the definition is current and its line follows the edit");
            check(answerFor(L"\"kind\":\"memo\",\"name\":\"Memo\"", L"\"line\":6,\"column\":16", 5, 28) == L"6:28",
                  "a function component's follows its call site");
            check(answerFor(L"\"kind\":\"function\",\"name\":\"Row\"", L"", 4, 5) == L"4:5 stale",
                  "a body the source doesn't place still says its line may have moved");
            write((std::string(edited) + "}").c_str());
            check(answerFor(counter, L"", 4, 5) == L"4:5 stale", "a later edit the app doesn't run is stale again");
            built = DevToolsAuthored_FileHash(source, L"SHA256");
            check(answerFor(counter, L"", 4, 5) == L"4:5 stale", "so is the file as built, while the app runs an edit since undone");
            runs((std::string(edited) + "}").c_str());
            check(answerFor(counter, L"", 4, 5) == L"4:5", "a file as built that the app runs keeps the build's line");
            // Handler lines come from the build too, and an edit leaves nothing to correct them by.
            agentAnswer = L"{\"state\":\"ok\",\"tagged\":true,\"handlers\":[{\"event\":\"OnClick\",\"file\":\"" +
                DevToolsJsonEscape(source) + L"\",\"line\":4,\"checksumAlgorithm\":\"SHA256\",\"checksum\":\"" +
                DevToolsAuthored_FileHash(source, L"SHA256") + L"\"}]}";
            const std::wstring asBuilt = CmdReactorElement(row);
            check(asBuilt.find(L"\"line\":4") != std::wstring::npos && asBuilt.find(L"checksum") == std::wstring::npos,
                  "a handler in a file as built shows its line, whatever the time of the app's .exe");
            write(edited);
            const std::wstring moved = CmdReactorElement(row);
            check(moved.find(L"\"line\"") == std::wstring::npos && moved.find(L"\"event\":\"OnClick\"") != std::wstring::npos,
                  "a handler in a file edited since shows no line rather than one that may be wrong");
            DeleteFileW(source.c_str());
        }
        {
            // Which hooks a component's answer names, given what Reactor published: `0:dark,?:filter`.
            wchar_t temp[MAX_PATH]{};
            GetTempPathW(MAX_PATH, temp);
            const std::wstring source = std::wstring(temp) + L"winapp-hook-index-" + std::to_wstring(GetCurrentProcessId()) + L".cs";
            static std::wstring agentAnswer;
            g_testReactorAgent = [](unsigned long long, const wchar_t*) { return agentAnswer; };
            auto answerFor = [&](const char* first, const wchar_t* hooks, const wchar_t* published, bool edited) {
                const std::string text = std::string("class VRow : Component\n{\n    public override Element Render()\n    {\n        ") + first +
                    "\n        var (filter, setFilter) = UseState(\"all\");\n        return TextBlock(filter);\n    }\n}\n";
                const HANDLE file = CreateFileW(source.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
                if (file != INVALID_HANDLE_VALUE) {
                    DWORD written = 0;
                    WriteFile(file, text.data(), (DWORD)text.size(), &written, nullptr);
                    CloseHandle(file);
                }
                agentAnswer = L"{\"state\":\"ok\",\"exact\":true,\"component\":{\"kind\":\"class\",\"name\":\"VRow\"},\"definition\":{\"file\":\"" +
                    DevToolsJsonEscape(source) + L"\",\"line\":4,\"column\":5,\"checksumAlgorithm\":\"SHA256\",\"checksum\":\"" +
                    (edited ? std::wstring(64, L'0') : DevToolsAuthored_FileHash(source, L"SHA256")) + L"\"},\"hooks\":[" + hooks + L"]}";
                AcquireSRWLockExclusive(&g_reactorAuthoredLock);
                g_reactorAnnotations[7001] = vrow;
                g_reactorAnnotations[7001].hooks = DevToolsReactorPublished::ParseHooks(published);
                ReleaseSRWLockExclusive(&g_reactorAuthoredLock);
                DevToolsJson answer;
                DevToolsJsonParse(CmdReactorComponent(row), answer);
                std::wstring names;
                if (const DevToolsJson* live = answer.Find(L"hooks"))
                    for (const auto& hook : live->arr)
                        names += hook.GetString(L"name", L"-") + (hook.GetBool(L"redacted", false) ? L"(redacted)," : L",");
                if (const DevToolsJson* unindexed = answer.Find(L"unindexedHooks"))
                    for (const auto& hook : unindexed->arr) names += L"?" + hook.GetString(L"name") + L",";
                return names;
            };
            const wchar_t* one = L"{\"index\":0,\"kind\":\"state\",\"type\":\"string\",\"value\":\"\\\"all\\\"\",\"canSet\":true,\"editable\":true}";
            const std::wstring two = L"{\"index\":0,\"kind\":\"persisted\",\"value\":\"\\\"\\\"\"},{\"index\":1,\"kind\":\"state\",\"value\":\"\\\"all\\\"\"}";
            const char* dark = "var dark = UseIsDarkTheme();";
            const char* draft = "var (draft, setDraft) = UsePersisted(\"k\", \"\");";
            check(answerFor(dark, one, L"0:dark@5;?:filter@6", false) == L"-,?dark,?filter,",
                  "a live hook is not named after a UseIsDarkTheme before it, which adds no hook");
            check(answerFor(dark, one, L"0:dark@5;?:password@6", false) == L"-(redacted),?dark,?password,",
                  "and is hidden when the hook Reactor could not place is a password");
            check(answerFor(draft, two.c_str(), L"0:draft@5;?:filter@6", false) == L"draft,-,?filter,",
                  "a UsePersisted hook keeps its name, which the C# confirms");
            check(answerFor("var (draft, setDraft) = UsePersisted(\"k\", \"\"); var dark = UseIsDarkTheme();", two.c_str(),
                            L"0:draft@5;?:dark@5;?:filter@6", false) == L"draft,-,?dark,?filter,",
                  "whatever hook comes after it");
            check(answerFor("var password = UsePinHook();", L"{\"index\":0,\"kind\":\"state\",\"type\":\"int\",\"value\":\"1234\",\"canSet\":true,\"editable\":true}",
                            L"0:password@5;?:filter@6", false) == L"-(redacted),?password,?filter,",
                  "a password's index is hidden whatever its type, also when it may be another hook's");
            check(answerFor(draft, two.c_str(), L"0:draft@5;?:filter@6", true) == L"-,-,?draft,?filter,",
                  "but not when the file changed since the build");
            DeleteFileW(source.c_str());
        }

        g_testReactorDescribeOnce = nullptr;
        g_testReactorAgent = nullptr;
        AcquireSRWLockExclusive(&g_reactorAuthoredLock);
        g_reactorAnnotations.clear();
        ReleaseSRWLockExclusive(&g_reactorAuthoredLock);
        {
            std::lock_guard<std::mutex> lock(g_reactorStatusLock);
            g_reactorStatus = TapReactorStatus{};
            g_reactorStatusAt = 0;
            g_reactorKnownAbsent.store(false);
        }
        {
            // The UI thread asks this on every tree change; a probe holds the status lock across a pipe exchange.
            std::unique_lock<std::mutex> probe(g_reactorStatusLock);
            auto asked = std::async(std::launch::async, [] { return TapReactorMaybePresent(); });
            const bool answered = asked.wait_for(std::chrono::seconds(2)) == std::future_status::ready;
            probe.unlock();
            check(answered && asked.get(), "TapReactorMaybePresent answers while a Reactor probe holds the status lock");
        }
    }
    {
        // Classification under churn: an element a Reactor call site created needs no XAML source read, and one that
        // left the tree since the snapshot has nothing left to read; neither leaves `search` incomplete forever.
        MintSlot_nolock(7101);
        const auto rowWire = PackWire_nolock(7101);
        AcquireSRWLockExclusive(&g_reactorAuthoredLock);
        ReactorAnnotation row;
        row.wire = rowWire;
        row.element = L"Component";
        row.component = L"ChurnRow";
        g_reactorAnnotations[7101] = row;
        ReleaseSRWLockExclusive(&g_reactorAuthoredLock);
        CensusSnapshot cs;
        cs.type[7101] = L"Microsoft.UI.Xaml.Controls.Border";
        cs.type[7102] = L"Microsoft.UI.Xaml.Controls.TextBlock";
        cs.wire[7101] = rowWire;
        cs.wire[7102] = rowWire + 1; // re-created since: its handle no longer resolves
        cs.parent[7102] = 7101;
        cs.children[7101] = { 7102 };
        const AuthoredVerdicts verdicts = ClassifyAuthored(cs, true);
        check(!verdicts.err && !verdicts.truncated && verdicts.authored.count(7101) == 1,
              "a Reactor element is classified without a source read, and a re-created one does not block completion");
        AcquireSRWLockExclusive(&g_reactorAuthoredLock);
        g_reactorAnnotations.clear();
        ReleaseSRWLockExclusive(&g_reactorAuthoredLock);
    }
    const HRESULT apartment = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    check(SUCCEEDED(apartment), "binding test COM initialization");
    if (SUCCEEDED(apartment)) {
        const HRESULT parseError = static_cast<HRESULT>(0x802B000A);
        const std::wstring detail = L"Cannot find Resource \"AcrylicBackgroundFillColorDefaultBrush\".\nC:\\owned\\fixture";
        check(RoOriginateErrorW(parseError, static_cast<UINT>(detail.size()), detail.c_str()) != FALSE,
              "originate an isolated XAML parse diagnostic");
        const auto captured = DevToolsXamlErrorMessage(parseError);
        check(captured.find(L"AcrylicBackgroundFillColorDefaultBrush") != std::wstring::npos,
              "capture the actual missing resource on the failing thread");
        const auto response = BridgeErrToRpc(L"1", L"ERR build-failed|" + BridgeEscape(captured));
        check(response.find(L"\"token\":\"build-failed\"") != std::wstring::npos,
              "overlay parse failure retains its stable protocol token");
        check(response.find(DevToolsJsonEscape(captured)) != std::wstring::npos,
              "overlay parse diagnostic survives bridge and JSON escaping");
        check(DevToolsXamlErrorMessage(S_OK).empty(), "successful XAML load has no diagnostic");
        const std::wstring longDetail = std::wstring(511, L'x') + L"\U0001F600" + std::wstring(4096, L'x');
        check(RoOriginateErrorW(parseError, static_cast<UINT>(longDetail.size()), longDetail.c_str()) != FALSE,
              "originate a long isolated XAML diagnostic");
        const auto bounded = DevToolsXamlErrorMessage(parseError);
        check(bounded.size() <= 2048 &&
              WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, bounded.data(),
                  static_cast<int>(bounded.size()), nullptr, 0, nullptr, nullptr) > 0,
              "bounded XAML diagnostic preserves valid UTF-16");
        check(InitialBindingTimeout(false), "Pending binding timeout cancels diagnostics acquisition");
        check(InitialBindingTimeout(true), "Running binding timeout releases late diagnostics acquisition");
        check(CompleteBindingRelay(), "actual CmdBindingOp and relay preserve fake diagnostics identity across capture/restore transports, and a restore that did not happen keeps the live edit");
        CoUninitialize();
    }
    g_testPropertyMutation = nullptr;
    g_testEnqueueUiOperation = nullptr;
    g_dispatcher = nullptr;
    std::printf("Native dispatcher: checks=%d passed=%d failed=%d skipped=0\n", checks, checks - failed, failed);
    return failed ? 1 : 0;
}
