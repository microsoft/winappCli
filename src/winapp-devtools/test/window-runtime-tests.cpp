// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

#include "../native/WinApp.DevTools.Native/DevToolsProjected.h"
#include <commctrl.h>
static HRESULT FindTestName(void*, HSTRING, IInspectable**);
static HRESULT PutTestText(void*, HSTRING);
static HRESULT GetTestText(void*, HSTRING*);
static HRESULT PutTestAutomationName(void*, void*, HSTRING);
static HRESULT PutTestAutomationId(void*, void*, HSTRING);
static HRESULT GetTestElement(void*, int, IInspectable**);
static HRESULT GetTestToggle(void*, bool*);
static HRESULT PutTestVisibility(void*, int);
static HRESULT PutTestChecked(void*, IInspectable*);
static HRESULT PutTestEnabled(void*, bool);
static IInspectable* ActivateTestElement(const wchar_t*);
static HRESULT TestPanelChildren(void*, IInspectable**);
static HRESULT TestClearChildren(void*);
static HRESULT TestAppendChild(void*, IInspectable*);
static HRESULT TestFontSize(void*, double) { return S_OK; }
static HRESULT TestTrimming(void*, int) { return S_OK; }
static HRESULT TestSelectedIndex(void*, int*);
static HRESULT TestPutSelectedIndex(void*, int);
static HRESULT TestLoadMarkup(void*, HSTRING, IInspectable**);
static HRESULT TestBorderBackground(void*, void*);
static bool focusTrackingAvailable = true;
static bool TestSetFocusTracking(bool) { return focusTrackingAvailable; }
static int testFontStyle = -1;
static HRESULT PutTestFontStyle(void*, int style) { testFontStyle=style; return S_OK; }
static HRESULT PutTestForeground(void*, void*);
static HRESULT GetTestForeground(void*, IInspectable**);
static unsigned focusCalls = 0;
static HRESULT TestFocus(void*, int, bool* success) { ++focusCalls; *success=true; return S_OK; }
static HRESULT TestActualTheme(void*, int*);
static HRESULT TestCaptionTheme(void*, DevToolsW::TitleBarTheme);
static HRESULT TestRemoveTheme(void*, __int64);
static HRESULT TestGetAppWindow(void*, IInspectable**);
static HRESULT TestGetCaption(void*, IInspectable**);
static HRESULT TestAddTheme(void*, void*, __int64*);
static LRESULT CALLBACK TestNativeClose(HWND, UINT, WPARAM, LPARAM);
static double testViewport = 0.0;
static HRESULT TestViewport(void*, double* value) { *value = testViewport; return S_OK; }
static void* titleBarDragElement = nullptr;
static void* loadedHandler = nullptr;
static bool contentExtended = false;
static unsigned setTitleBarCalls = 0, loadedAdds = 0;
static HRESULT extendResult = S_OK, setTitleBarResult = S_OK, addLoadedResult = S_OK;
static HRESULT TestExtendContent(void*, bool value)
{
    if (value && FAILED(extendResult)) return extendResult;
    contentExtended = value;
    return S_OK;
}
static HRESULT TestSetTitleBar(void*, void* element)
{
    ++setTitleBarCalls;
    if (FAILED(setTitleBarResult)) return setTitleBarResult;
    titleBarDragElement = element;
    return S_OK;
}
static HRESULT TestAddLoaded(void*, void* handler, __int64* token)
{
    ++loadedAdds;
    if (FAILED(addLoadedResult)) return addLoadedResult;
    loadedHandler = handler;
    *token = 7;
    return S_OK;
}
static HRESULT TestAddRowEvent(void*, void*, __int64*);
static HRESULT TestRemoveRowEvent(void*, __int64);
static HRESULT TestRecycleElement(void*, IInspectable**);
// Work the pane posts to the dispatcher; tests run it to simulate the end of the current event.
static std::vector<DevToolsD::DispatcherQueueHandler> postedWork;
static bool dispatcherAvailable = false;
static bool TestPostLowPriority(const DevToolsD::DispatcherQueueHandler& work)
{
    if (!dispatcherAvailable) return false;
    postedWork.push_back(work);
    return true;
}
#define DevToolsPostLowPriority TestPostLowPriority
static HRESULT TestVecSize(void*, unsigned int*);
static HRESULT TestVecAt(void*, unsigned int, IInspectable**);
static HRESULT TestGetIsExpanded(void*, bool*);
#define DevToolsVecGetSize TestVecSize
#define DevToolsVecGetAt TestVecAt
#define DevToolsGetIsExpanded TestGetIsExpanded
static HRESULT TestGetArgsData(void* args, IInspectable** data)
{
    winrt::Windows::Foundation::IInspectable boxed = winrt::box_value(*static_cast<int*>(args));
    *data = static_cast<IInspectable*>(winrt::detach_abi(boxed));
    return S_OK;
}
#define DevToolsGetArgsData TestGetArgsData
static HRESULT PutTestPlaceholder(void*, HSTRING);
#define DevToolsPutPlaceholderText PutTestPlaceholder
#define DevToolsFindName FindTestName
#define DevToolsPutText PutTestText
#define DevToolsSetAutomationName PutTestAutomationName
#define DevToolsSetAutomationId PutTestAutomationId
#define DevToolsRepeaterTryGetElement GetTestElement
#define DevToolsToggleGetIsOn GetTestToggle
#define DevToolsPutVisibility PutTestVisibility
#define DevToolsToggleButtonPutIsChecked PutTestChecked
#define DevToolsPutIsEnabled PutTestEnabled
#define DevToolsActivate ActivateTestElement
#define DevToolsPanelGetChildren TestPanelChildren
#define DevToolsVecClear TestClearChildren
#define DevToolsVecAppend TestAppendChild
#define DevToolsPutFontSize TestFontSize
#define DevToolsPutTextTrimming TestTrimming
#define DevToolsGetSelectedIndex TestSelectedIndex
#define DevToolsPutSelectedIndex TestPutSelectedIndex
#define DevToolsPutTextBoxText PutTestText
#define DevToolsGetTextBoxText GetTestText
#define DevToolsXamlReaderLoad TestLoadMarkup
#define DevToolsPutBorderBackground TestBorderBackground
#define DevToolsOverlay_SetFocusTracking TestSetFocusTracking
#define DevToolsPutFontStyle PutTestFontStyle
#define DevToolsPutTextForeground PutTestForeground
#define DevToolsGetTextForeground GetTestForeground
#define DevToolsFocus TestFocus
#define DevToolsGetActualTheme TestActualTheme
#define DevToolsTitleBarPutPreferredTheme TestCaptionTheme
#define DevToolsRemoveActualThemeChanged TestRemoveTheme
#define DevToolsWinGetAppWindow TestGetAppWindow
#define DevToolsAppWindowGetTitleBar TestGetCaption
#define DevToolsAddActualThemeChanged TestAddTheme
#define DefSubclassProc TestNativeClose
#define DevToolsScrollGetViewportHeight TestViewport
#define DevToolsWinPutExtendsContentIntoTitleBar TestExtendContent
#define DevToolsWinSetTitleBar TestSetTitleBar
#define DevToolsAddLoaded TestAddLoaded
#define DevToolsAddExpanding TestAddRowEvent
#define DevToolsAddCollapsed TestAddRowEvent
#define DevToolsRemoveExpanding TestRemoveRowEvent
#define DevToolsRemoveCollapsed TestRemoveRowEvent
#define DevToolsGetRecycleElement TestRecycleElement
#define WINAPP_DEVTOOLS_WINDOW_RUNTIME_TESTS
#include "../native/WinApp.DevTools.Native/DevToolsWindow.cpp"

struct TestElement : IInspectable {
    ULONG refs = 1;
    std::wstring text;
    bool checked = false;
    bool enabled = true;
    int visibility = 1;
    int selectedIndex = -1;
    std::wstring automationName, automationId;
    std::wstring placeholder;
    std::vector<IInspectable*> children;
    IInspectable* foreground = nullptr;
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID, void** value) override {
        *value=static_cast<IInspectable*>(this); AddRef(); return S_OK;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return ++refs; }
    ULONG STDMETHODCALLTYPE Release() override { return --refs; }
    HRESULT STDMETHODCALLTYPE GetIids(ULONG* count, IID** ids) override { *count=0; *ids=nullptr; return S_OK; }
    HRESULT STDMETHODCALLTYPE GetRuntimeClassName(HSTRING* value) override { *value=nullptr; return S_OK; }
    HRESULT STDMETHODCALLTYPE GetTrustLevel(TrustLevel* value) override { *value=BaseTrust; return S_OK; }
};
static std::map<__int64, RowExpandSink*> rowEvents;
static __int64 nextRowEvent = 0;
static HRESULT addRowEventResult = S_OK, removeRowEventResult = S_OK;
static HRESULT TestAddRowEvent(void*, void* handler, __int64* token)
{
    if (FAILED(addRowEventResult)) return addRowEventResult;
    auto* sink = static_cast<RowExpandSink*>(handler);
    sink->AddRef();
    rowEvents[*token = ++nextRowEvent] = sink;
    return S_OK;
}
static HRESULT TestRemoveRowEvent(void*, __int64 token)
{
    if (FAILED(removeRowEventResult)) return removeRowEventResult;
    const auto found = rowEvents.find(token);
    if (found == rowEvents.end()) return E_INVALIDARG;
    auto* sink = found->second;
    rowEvents.erase(found);
    sink->Release();
    return S_OK;
}
static std::map<__int64, KindEditorSink*> editorEvents;
static __int64 nextEditorEvent = 0;
static HRESULT addEditorResult = S_OK, removeEditorResult = S_OK;
static std::function<void()> removingEditor;
static HRESULT TestAddEditorEvent(void*, void* handler, __int64* token)
{
    if (FAILED(addEditorResult)) return addEditorResult;
    auto* sink = static_cast<KindEditorSink*>(handler);
    sink->AddRef();
    editorEvents[*token = ++nextEditorEvent] = sink;
    return S_OK;
}
static HRESULT TestRemoveEditorEvent(void*, __int64 token)
{
    if (FAILED(removeEditorResult)) return removeEditorResult;
    const auto found = editorEvents.find(token);
    if (found == editorEvents.end()) return E_INVALIDARG;
    auto* sink = found->second;
    editorEvents.erase(found);
    if (removingEditor) removingEditor();
    sink->Release();
    return S_OK;
}
static std::function<void()> selectedIndexRead;
static HRESULT TestRecycleElement(void* args, IInspectable** element)
{
    *element = static_cast<IInspectable*>(args);
    (*element)->AddRef();
    return S_OK;
}
static HRESULT PutTestVisibility(void* element, int value)
{
    static_cast<TestElement*>(element)->visibility = value;
    return S_OK;
}
static HRESULT PutTestChecked(void* element, IInspectable* value)
{
    winrt::Windows::Foundation::IInspectable boxed{nullptr};
    winrt::copy_from_abi(boxed, value);
    static_cast<TestElement*>(element)->checked = boxed.as<winrt::Windows::Foundation::IPropertyValue>().GetBoolean();
    return S_OK;
}
static HRESULT PutTestEnabled(void* element, bool value)
{
    static_cast<TestElement*>(element)->enabled = value;
    return S_OK;
}
static HRESULT PutTestForeground(void* element, void* brush)
{
    static_cast<TestElement*>(element)->foreground = static_cast<IInspectable*>(brush);
    return S_OK;
}
static HRESULT GetTestForeground(void* element, IInspectable** brush)
{
    *brush = static_cast<TestElement*>(element)->foreground;
    if (*brush) (*brush)->AddRef();
    return S_OK;
}
static TestElement testRow, testValue, testStatus, testInput, testHeader, testTitleBar;
static TestElement testExpansion, testChain, testChainWitness, testDerived, testChainWho, testSwatch, testHex, testPreset;
static bool exposeExpansion = false;
static LostFocusSink* reentrantHexCommit = nullptr;
static EnumSelectSink* presetSelectionChanged = nullptr;
static std::vector<std::unique_ptr<TestElement>> activatedElements;
static IInspectable* ActivateTestElement(const wchar_t*)
{
    activatedElements.push_back(std::make_unique<TestElement>());
    return activatedElements.back().get();
}
static HRESULT TestPanelChildren(void* panel, IInspectable** children)
{
    *children = static_cast<TestElement*>(panel);
    (*children)->AddRef();
    return S_OK;
}
static HRESULT TestClearChildren(void* panel)
{
    auto& children = static_cast<TestElement*>(panel)->children;
    for (auto* child : children) child->Release();
    children.clear();
    return S_OK;
}
static HRESULT TestAppendChild(void* panel, IInspectable* child)
{
    static_cast<TestElement*>(panel)->children.push_back(child);
    child->AddRef();
    return S_OK;
}
static HRESULT TestSelectedIndex(void* selector, int* value)
{
    *value = static_cast<TestElement*>(selector)->selectedIndex;
    if (selectedIndexRead) selectedIndexRead();
    return S_OK;
}
static HRESULT TestPutSelectedIndex(void* selector, int value)
{
    auto* element = static_cast<TestElement*>(selector);
    if (element->selectedIndex != value) {
        element->selectedIndex = value;
        if (element == &testPreset && presetSelectionChanged)
            presetSelectionChanged->Invoke(nullptr,nullptr);
    }
    return S_OK;
}
static HRESULT TestLoadMarkup(void*, HSTRING markup, IInspectable** value)
{
    *value = ActivateTestElement(L"brush");
    const std::wstring text = WindowsGetStringRawBuffer(markup, nullptr);
    const size_t start = text.find(L"Color=\"");
    if (start != std::wstring::npos)
        static_cast<TestElement*>(*value)->text = text.substr(start + 7, 9);
    return S_OK;
}
static HRESULT TestBorderBackground(void* border, void* brush)
{
    static_cast<TestElement*>(border)->text = static_cast<TestElement*>(brush)->text;
    return S_OK;
}
static bool exposeHeader = false, exposeTitleBar = false;
// A row's expansion host for the row pool tests.
static TestElement* rowExpandHost = nullptr;
static HRESULT TestVecSize(void* vector, unsigned int* size)
{
    *size = static_cast<unsigned int>(static_cast<TestElement*>(vector)->children.size());
    return S_OK;
}
static HRESULT TestVecAt(void* vector, unsigned int index, IInspectable** item)
{
    const auto& children = static_cast<TestElement*>(vector)->children;
    *item = index < children.size() ? children[index] : nullptr;
    if (*item) (*item)->AddRef();
    return *item ? S_OK : E_BOUNDS;
}
static HRESULT TestGetIsExpanded(void*, bool* expanded) { *expanded = false; return S_OK; }
static TestElement testAppWindow, testCaption;
static HRESULT appWindowResult = S_OK, captionResult = S_OK, addThemeResult = S_OK, putThemeResult = S_OK;
static unsigned themeAdds = 0;
static bool nullAppWindow = false;
static HRESULT TestGetAppWindow(void*, IInspectable** value)
{
    *value = SUCCEEDED(appWindowResult) && !nullAppWindow ? &testAppWindow : nullptr;
    if (*value) (*value)->AddRef();
    return appWindowResult;
}
static HRESULT TestGetCaption(void*, IInspectable** value)
{
    *value = SUCCEEDED(captionResult) ? &testCaption : nullptr;
    if (*value) (*value)->AddRef();
    return captionResult;
}
static HRESULT TestAddTheme(void*, void*, __int64* token)
{
    ++themeAdds;
    if (SUCCEEDED(addThemeResult)) *token = 42;
    return addThemeResult;
}
static bool realized = true;
static HRESULT FindTestName(void*, HSTRING name, IInspectable** found)
{
    UINT32 length=0;
    const auto* chars=WindowsGetStringRawBuffer(name,&length);
    *found=nullptr;
    if(std::wstring(chars,length)==L"PValue") { *found=&testValue; testValue.AddRef(); }
    if(exposeHeader && std::wstring(chars,length)==L"PHeader") { *found=&testHeader; testHeader.AddRef(); }
    if (exposeExpansion) {
        const std::wstring key(chars, length);
        if (key == L"PExpFrame") *found = &testExpansion;
        if (key == L"PChain") *found = &testChain;
        if (key == L"PWitChain") *found = &testChainWitness;
        if (key == L"PDerivedHdr") *found = &testDerived;
        if (key == L"PChainWho") *found = &testChainWho;
        if (key == L"PSwatch") *found = &testSwatch;
        if (key == L"PHex") *found = &testHex;
        if (key == L"PPreset") *found = &testPreset;
        if (key == L"PCombo") *found = &testPreset;
        if (*found && *found != &testValue && *found != &testHeader) (*found)->AddRef();
    }
    if(exposeTitleBar && std::wstring(chars,length)==L"InspectorTitleBar") { *found=&testTitleBar; testTitleBar.AddRef(); }
    if(rowExpandHost && std::wstring(chars,length)==L"PExpand") { *found=rowExpandHost; rowExpandHost->AddRef(); }
    return S_OK;
}
static PropFilterSink* reentrantPropFilter = nullptr;
static HRESULT PutTestText(void* element, HSTRING value)
{
    UINT32 length=0;
    const auto* chars=WindowsGetStringRawBuffer(value,&length);
    static_cast<TestElement*>(element)->text.assign(chars ? chars : L"",length);
    if (element == &testHex && reentrantHexCommit) reentrantHexCommit->Invoke(nullptr,nullptr);
    if (element == g_propFilterTextBox && reentrantPropFilter) reentrantPropFilter->Invoke(nullptr,nullptr);
    return S_OK;
}
static HRESULT GetTestText(void* element, HSTRING* value)
{
    const auto& text = static_cast<TestElement*>(element)->text;
    return WindowsCreateString(text.c_str(), static_cast<UINT32>(text.size()), value);
}
static HRESULT PutTestPlaceholder(void* element, HSTRING value)
{
    UINT32 length=0;
    const auto* chars=WindowsGetStringRawBuffer(value,&length);
    static_cast<TestElement*>(element)->placeholder.assign(chars ? chars : L"",length);
    return S_OK;
}
static HRESULT PutTestAutomationName(void*, void* element, HSTRING value)
{
    UINT32 length=0;
    const auto* chars=WindowsGetStringRawBuffer(value,&length);
    static_cast<TestElement*>(element)->automationName.assign(chars ? chars : L"",length);
    return S_OK;
}
static HRESULT PutTestAutomationId(void*, void* element, HSTRING value)
{
    UINT32 length=0;
    const auto* chars=WindowsGetStringRawBuffer(value,&length);
    static_cast<TestElement*>(element)->automationId.assign(chars ? chars : L"",length);
    return S_OK;
}
static HRESULT GetTestElement(void*, int, IInspectable** element)
{
    *element=realized ? &testRow : nullptr;
    if(*element) (*element)->AddRef();
    return S_OK;
}
static HRESULT GetTestToggle(void* toggle, bool* value) { *value=*static_cast<bool*>(toggle); return S_OK; }
static int actualTheme = 0;
static HRESULT themeReadResult = S_OK;
static int captionTheme = -1;
static unsigned captionWrites = 0, themeRemovals = 0;
static HRESULT removeThemeResult = S_OK;
static HRESULT TestActualTheme(void*, int* value) { *value=actualTheme; return themeReadResult; }
static HRESULT TestCaptionTheme(void*, DevToolsW::TitleBarTheme value)
{
    ++captionWrites;
    if (SUCCEEDED(putThemeResult)) captionTheme=static_cast<int>(value);
    return putThemeResult;
}
static HRESULT TestRemoveTheme(void*, __int64 token) { if (token == 42) ++themeRemovals; return removeThemeResult; }
static bool captionReleasedBeforeClose = false;
static unsigned nativeCloses = 0;
static LRESULT CALLBACK TestNativeClose(HWND, UINT message, WPARAM, LPARAM)
{
    if (message == WM_CLOSE) {
        captionReleasedBeforeClose = !g_captionThemeRoot && !g_captionTheme && !g_captionThemeSubscribed;
        ++nativeCloses;
    }
    return 123;
}

int main()
{
    winrt::init_apartment();
    unsigned checks=0, failed=0, writes=0;
    auto check=[&](bool ok,const char* name){++checks;if(!ok){++failed;std::printf("FAIL %s\n",name);}};
    {
        TestElement rowControl, expansion, publisher;
        auto makeContext = [&] {
            KindCtx ctx;
            auto row = std::make_shared<DevToolsCardRow>();
            row->name = L"Height"; row->type = L"Double"; row->editKind = L"number";
            ctx.row = row; ctx.path = L"Height"; ctx.rowFe = &rowControl;
            ctx.expFe = &expansion; ctx.wire = g_selWire; ctx.edit = 0;
            return ctx;
        };
        for (int rebuild = 0; rebuild < 500; ++rebuild) {
            g_selWire = 42;
            auto ctx = makeContext();
            std::weak_ptr<const DevToolsCardRow> weak = ctx.row;
            auto* select = new KindSelectSink(); select->Init(ctx, &publisher);
            auto* apply = new KindApplySink(); apply->Init(ctx);
            auto* cancel = new KindCancelSink(); cancel->Init(ctx);
            auto* key = new KindKeySink(); key->Init(ctx);
            auto* exit = new XBindExitSink(); exit->Init(ctx);
            auto* write = new WriteToSourceSink(); write->Init(ctx);
            const std::vector<KindEditorSink*> sinks{ select, apply, cancel, key, exit, write };
            for (auto* sink : sinks) {
                check(WireKindEditor(sink, &publisher, TestAddEditorEvent, TestRemoveEditorEvent),
                    "each snapshot-owning editor has an owned event registration");
                sink->AddRef(); // simulate a callback already queued by the publisher
            }
            ctx.row.reset();
            check(!weak.expired() && rowControl.refs == 7 && expansion.refs == 7 && publisher.refs == 7,
                "live expansion delegates retain their snapshot and required controls");
            void* queried = nullptr;
            check(key->QueryInterface(IID_KeyEventHandler_Del, &queried) == S_OK && queried == key,
                "editor delegates expose their actual delegate IID");
            check(static_cast<IUnknown*>(queried)->Release() == 3,
                "editor QueryInterface returns an owned reference");
            if (rebuild % 3 == 0) g_propRowFactory.RecycleElement(&rowControl);
            else if (rebuild % 3 == 1) RetireKindEditors();
            else ResetRoute1State();
            check(weak.expired() && g_kindEditorSinks.empty() && editorEvents.empty() &&
                  rowControl.refs == 1 && expansion.refs == 1 && publisher.refs == 1,
                "recycle, pane replacement and window reset reclaim editor snapshots and control references");
            for (auto* sink : sinks) {
                check(sink->Invoke(nullptr, nullptr) == S_OK && !sink->ctx.row && !sink->ctx.expFe,
                    "retired queued editor events cannot access controls or apply an action");
                check(sink->Release() == 0, "queued reference is the retired editor's final reference");
            }
        }
        g_selWire = 42;
        auto ctx = makeContext();
        std::weak_ptr<const DevToolsCardRow> weak = ctx.row;
        auto* failedSink = new KindKeySink(); failedSink->Init(ctx);
        ctx.row.reset();
        addEditorResult = E_FAIL;
        check(!WireKindEditor(failedSink, &publisher, TestAddEditorEvent, TestRemoveEditorEvent) &&
              weak.expired() && rowControl.refs == 1 && expansion.refs == 1 && publisher.refs == 1,
            "failed editor registration destroys the unregistered sink, snapshot and owned control references");
        addEditorResult = S_OK;
        ctx = makeContext(); weak = ctx.row;
        auto* retained = new KindCancelSink(); retained->Init(ctx);
        WireKindEditor(retained, &publisher, TestAddEditorEvent, TestRemoveEditorEvent);
        ctx.row.reset();
        removeEditorResult = E_FAIL;
        RetireKindEditors();
        check(weak.expired() && rowControl.refs == 1 && expansion.refs == 1 && publisher.refs == 1 &&
              editorEvents.size() == 1 && retained->Invoke(nullptr, nullptr) == S_OK,
            "unsubscribe failure leaves only an inert publisher-owned delegate, not a retained editor");
        removeEditorResult = S_OK;
        TestRemoveEditorEvent(&publisher, editorEvents.begin()->first);
        ctx = makeContext();
        auto* siblingCancel = new KindCancelSink(); siblingCancel->Init(ctx);
        auto* firstRemoved = new KindKeySink(); firstRemoved->Init(ctx);
        WireKindEditor(siblingCancel, &publisher, TestAddEditorEvent, TestRemoveEditorEvent);
        WireKindEditor(firstRemoved, &publisher, TestAddEditorEvent, TestRemoveEditorEvent);
        PendingKindSet(L"Height", DevToolsKind::Theme);
        bool batchInert = false;
        removingEditor = [&] {
            siblingCancel->Invoke(nullptr, nullptr);
            batchInert = siblingCancel->retired && PendingKindFind(L"Height") != nullptr;
        };
        RetireKindEditors();
        removingEditor = nullptr;
        check(batchInert, "the whole retiring batch is inert before any unsubscribe can reenter a sibling");
        PendingKindErase(L"Height");

        struct ReentrantSink : KindEditorSink {
            bool* observed;
            TestElement* rowControl;
            TestElement* expansion;
            HRESULT Run(const KindCtx& active, void*) override {
                std::weak_ptr<const DevToolsCardRow> weak = active.row;
                RetireKindEditors();
                *observed = !weak.expired() && active.row && rowControl->refs == 2 &&
                            expansion->refs == 2 && !Active();
                return S_OK;
            }
        };
        bool observed = false;
        ctx = makeContext(); weak = ctx.row;
        auto* running = new ReentrantSink();
        running->observed = &observed; running->rowControl = &rowControl; running->expansion = &expansion;
        running->InitEditor(ctx, IID_RoutedEventHandler_Del);
        WireKindEditor(running, &publisher, TestAddEditorEvent, TestRemoveEditorEvent);
        ctx.row.reset();
        check(running->Invoke(nullptr, nullptr) == S_OK && observed && weak.expired() &&
              rowControl.refs == 1 && expansion.refs == 1 && publisher.refs == 1,
            "an executing callback owns its inputs until return even when it unsubscribes and destroys its registration");

        ctx = makeContext(); weak = ctx.row;
        auto* staleSelect = new KindSelectSink(); staleSelect->Init(ctx, &publisher);
        WireKindEditor(staleSelect, &publisher, TestAddEditorEvent, TestRemoveEditorEvent);
        publisher.selectedIndex = (int)DevToolsKind::Binding;
        selectedIndexRead = [] { RetireKindEditors(); g_selWire = 43; };
        check(staleSelect->Invoke(nullptr, nullptr) == S_OK && g_pendingKind.empty(),
            "selection-read reentrancy cannot stage an old editor's choice on a new element");
        selectedIndexRead = nullptr;
        g_selWire = 42;
        ctx = makeContext();
        auto* fieldCommit = new KindApplySink(); fieldCommit->Init(ctx);
        WireKindEditor(fieldCommit, &publisher, TestAddEditorEvent, TestRemoveEditorEvent);
        winrt::com_ptr<KindApplySink> owner; owner.copy_from(fieldCommit);
        RegisterPaneEditor(ctx.path, &publisher, &fieldCommit->retired, nullptr,
            [owner] { owner->Invoke(nullptr, nullptr); });
        owner = nullptr;
        RetireKindEditors();
        check(g_paneEditors.front().retired && *g_paneEditors.front().retired &&
              fieldCommit->Invoke(nullptr, nullptr) == S_OK,
            "pane flush registry keeps its retired field delegate alive without keeping its snapshot");
        ReleasePaneEditors(false);
        ctx.row.reset();
        TestElement otherExpansion, firstField, secondField;
        firstField.AddRef(); secondField.AddRef();
        g_fieldBoxes.push_back({L"Height", 0, &firstField, &expansion});
        g_fieldBoxes.push_back({L"Height", 0, &secondField, &otherExpansion});
        ctx = makeContext();
        auto* validating = new PathValidateSink(); validating->Init(ctx, &publisher);
        WireKindEditor(validating, &publisher, TestAddEditorEvent, TestRemoveEditorEvent);
        check(g_validateExpFe == &expansion, "current path validator owns the live verdict target");
        RetireKindEditors(&rowControl);
        check(firstField.refs == 1 && secondField.refs == 2 && g_fieldBoxes.size() == 1 &&
              !g_validateExpFe && g_kindEditorSinks.empty(),
            "retiring an expansion clears only its field boxes and cancels its control-dependent validation");
        ReleaseFieldBoxes(L"Height");
        g_selWire = 0;
    }
    {
        TestElement rowControl, publisher;
        for (int rebuild = 0; rebuild < 500; ++rebuild) {
            auto snapshot = std::make_shared<const DevToolsCardRow>();
            std::weak_ptr<const DevToolsCardRow> weak = snapshot;
            WireRowExpansion(snapshot, L"Background", 0, &rowControl, &publisher);
            snapshot.reset();
            auto* queued = g_rowExpandSinks.front();
            queued->AddRef();
            void* queried = nullptr;
            check(queued->QueryInterface(IID_IUnknown, &queried) == S_OK && queried == queued,
                "row delegates expose COM identity");
            check(static_cast<IUnknown*>(queried)->Release() == 3,
                "row delegate QueryInterface supplies an owned reference");
            check(g_rowExpandSinks.size() == 2 && rowEvents.size() == 2 &&
                  rowControl.refs == 3 && publisher.refs == 3 && !weak.expired(),
                "only the current row owns its controls and shared property snapshot");
            if (rebuild % 2) g_propRowFactory.RecycleElement(&rowControl);
            else RetireRowExpandSinks();
            check(g_rowExpandSinks.empty() && rowEvents.empty() && weak.expired() &&
                  rowControl.refs == 1 && publisher.refs == 1,
                "each pane rebuild releases obsolete controls and snapshots even with a queued event");
            check(queued->Invoke(nullptr, nullptr) == S_OK && !queued->rowFe && !queued->row,
                "a queued event is inert after retirement without retaining the old pane");
            check(queued->Release() == 0, "the last queued event releases the retired delegate");
        }
        TestElement child, sibling;
        auto snapshot = std::make_shared<const DevToolsCardRow>();
        WireRowExpansion(snapshot, L"Background", 0, &rowControl, &publisher);
        WireRowExpansion(snapshot, L"Background.Color", 1, &child, &publisher);
        WireRowExpansion(snapshot, L"Foreground", 2, &sibling, &publisher);
        RebuildExpansion(&rowControl, *snapshot, L"Background", 0);
        check(g_rowExpandSinks.size() == 4 && child.refs == 1 && rowControl.refs == 3 && sibling.refs == 3,
            "rebuilding an expansion retires child rows but preserves its header and sibling rows");
        check(g_propRowFactory.RecycleElement(&rowControl) == S_OK && rowControl.refs == 1 &&
              g_rowExpandSinks.size() == 2 && sibling.refs == 3,
            "virtualizing a row retires its handlers without retiring another property");
        RetireRowExpandSinks();
        addRowEventResult = E_FAIL;
        WireRowExpansion(snapshot, L"Background", 0, &rowControl, &publisher);
        check(g_rowExpandSinks.empty() && rowEvents.empty() && rowControl.refs == 1 && publisher.refs == 1,
            "a failed event subscription destroys its unregistered delegate and releases the row");
        addRowEventResult = S_OK;
        std::weak_ptr<const DevToolsCardRow> weak = snapshot;
        WireRowExpansion(snapshot, L"Background", 0, &rowControl, &publisher);
        snapshot.reset();
        removeRowEventResult = E_FAIL;
        RetireRowExpandSinks();
        check(weak.expired() && rowControl.refs == 1 && publisher.refs == 1 && rowEvents.size() == 2,
            "failed unsubscription still breaks ownership cycles and releases the snapshot");
        removeRowEventResult = S_OK;
        while (!rowEvents.empty()) {
            auto* sink = rowEvents.begin()->second;
            check(sink->Invoke(nullptr, nullptr) == S_OK, "unrevoked retired events remain safe");
            TestRemoveRowEvent(&publisher, rowEvents.begin()->first);
        }
        snapshot = std::make_shared<const DevToolsCardRow>();
        weak = snapshot;
        WireRowExpansion(snapshot, L"Background", 0, &rowControl, &publisher);
        snapshot.reset();
        ResetRoute1State();
        check(weak.expired() && g_rowExpandSinks.empty() && rowEvents.empty() &&
              rowControl.refs == 1 && publisher.refs == 1,
            "inspector state reset releases all row subscriptions and snapshots");
        snapshot = std::make_shared<const DevToolsCardRow>();
        KindCtx otherEditor;
        otherEditor.row = snapshot;
        weak = snapshot;
        WireRowExpansion(snapshot, L"Background", 0, &rowControl, &publisher);
        snapshot.reset();
        RetireRowExpandSinks();
        check(!weak.expired() && otherEditor.row.use_count() == 1 && rowControl.refs == 1,
            "row retirement releases only its snapshot references, not another editor's ownership");
        otherEditor.row.reset();
        check(weak.expired(), "the snapshot is destroyed when its final independent owner releases it");
    }
    {
        TestElement pickButton, pickIndicator, focusButton, focusIndicator;
        g_pickBtnCtrl = &pickButton; g_pickOnUi = &pickIndicator;
        g_focusBtnCtrl = &focusButton; g_focusOnUi = &focusIndicator;
        for (bool on : {true, false}) {
            SetModeToggleState(g_pickBtnCtrl, g_pickOnUi, on);
            check(pickButton.checked == on && pickIndicator.visibility == (on ? 0 : 1),
                "pick checked state and active indicator follow the actual mode");
        }
        FocusSink focus; focus.Init();
        focusButton.checked = true;
        focusTrackingAvailable = false;
        focus.Invoke(nullptr, nullptr);
        check(!g_focusActive && !focusButton.checked && focusIndicator.visibility == 1,
            "failed focus activation restores the unchecked state");
        focusTrackingAvailable = true;
        focusButton.checked = true;
        focus.Invoke(nullptr, nullptr);
        check(g_focusActive && focusButton.checked && focusIndicator.visibility == 0,
            "focus activation checks the button and shows its indicator");
        focusButton.checked = false;
        focus.Invoke(nullptr, nullptr);
        check(!g_focusActive && !focusButton.checked && focusIndicator.visibility == 1,
            "focus deactivation unchecks the button and hides its indicator");
        focus.Invoke(nullptr, nullptr);
        ResetAppVisibleModes(nullptr);
        check(!g_focusActive && !focusButton.checked && focusIndicator.visibility == 1,
            "closing the inspector clears focus mode and its accessible state");
        g_pickBtnCtrl = g_pickOnUi = g_focusBtnCtrl = g_focusOnUi = nullptr;
    }
    {
        g_selectedWire = 77;
        SelectNodeByWire(0);
        check(!g_selectedWire, "clearing selection works before the WinUI tree is loaded");
        SyncTreeSelection();
        check(!g_selectedWire, "synchronizing an unloaded tree does not invent a selection");
    }
    {
        TestElement rows[5];
        for (auto& row : rows) {
            g_treeRows.push_back(&row);
            g_treeControls.push_back(&row);
        }
        g_treeDepth = {0, 1, 1, 2, 2};
        g_treeAppAuthored = {1, 1, 1, 1, 1};
        g_treeShortType = {L"Grid", L"TitleBar", L"Grid", L"Button", L"TextBlock"};
        g_treeLabel = {L"grid", L"titlebar", L"grid", L"button", L"textblock"};
        g_treeCollapsed = {1, 0, 0, 0, 0};
        g_treeVisible.resize(5);
        g_treeA11y.resize(5);
        g_treeA11y[0].branch = g_treeA11y[2].branch = true;
        g_treeParents = {DevToolsTreeLayout::kNoRow, 0, 0, 2, 2};
        RecomputeTreeVisibility();
        check(g_treeVisible == std::vector<char>({1, 0, 0, 0, 0}),
            "a collapsed model excludes its descendants before any containers are realized");
        check(SetTreeRowExpanded(0, true) && !g_treeCollapsed[0] &&
              g_treeVisible == std::vector<char>({1, 1, 1, 1, 1}),
            "expanding the model reveals descendants for the WinUI tree");
        check(!SetTreeRowExpanded(1, true) && !SetTreeRowExpanded(5, true),
            "leaf and out-of-range expansion requests do not change the tree");
        check(SetTreeRowExpanded(0, false) && g_treeCollapsed[0] &&
              g_treeVisible == std::vector<char>({1, 0, 0, 0, 0}),
            "collapsing the model hides descendants");
        g_selectedWire = 77;
        ApplyTreeFilter(L"Grid");
        const auto filteredVisibility = g_treeVisible;
        const auto filteredCollapse = g_treeCollapsed;
        check(filteredVisibility == std::vector<char>({1, 0, 1, 0, 0}),
            "filtering shows all matches across collapsed branches");
        check(!SetTreeRowExpanded(0, true) && !SetTreeRowExpanded(0, false) &&
              g_treeVisible == filteredVisibility && g_treeCollapsed == filteredCollapse &&
              g_treeFilterQuery == L"grid",
            "provider expansion and collapse preserve the active filter and saved collapse state");
        check(g_selectedWire == 77,
            "filtering out the selected row retains the inspected element");
        ApplyTreeFilter(L" Grid ");
        check(g_treeVisible == filteredVisibility && g_treeCollapsed == filteredCollapse,
            "normalized filters keep the same matches and saved expansion state");
        ApplyTreeFilter(L"no match");
        check(g_treeVisible == std::vector<char>(5, 0) && g_selectedWire == 77,
            "an empty filter result does not clear the inspected element");
        ApplyTreeFilter(L"");
        check(g_treeCollapsed[0] && g_treeVisible == std::vector<char>({1, 0, 0, 0, 0}),
            "clearing the filter restores the saved collapse state");
        check(SetTreeRowExpanded(0, true) && !g_treeCollapsed[0] && g_treeVisible[1],
            "expansion works again after clearing the filter");
        g_selectedWire = 0;
        g_treeRows.clear(); g_treeControls.clear(); g_treeDepth.clear(); g_treeAppAuthored.clear();
        g_treeShortType.clear(); g_treeLabel.clear(); g_treeCollapsed.clear(); g_treeVisible.clear();
        g_treeA11y.clear(); g_treeParents.clear();
        focusCalls = 0;
    }
    {
        // Only open comments are pushed; with none open but some resolved, the pane must not claim there are none.
        size_t open = 0;
        DevToolsWindow_SetResolvedCommentCount(2);
        const std::wstring allResolved = BuildCommentsFragment({}, open);
        check(allResolved.find(L"No open comments (2 resolved)") != std::wstring::npos &&
              allResolved.find(L"comments list --all") != std::wstring::npos,
              "an all-resolved Comments pane counts the resolved comments and says how to see them");
        DevToolsWindow_SetResolvedCommentCount(0);
        check(BuildCommentsFragment({}, open).find(L"No comments for this app yet") != std::wstring::npos,
              "a project with no comments at all still says there are none");
    }
    std::map<InstanceHandle,std::wstring> values{{77,L"True"},{88,L"True"}};
    DevToolsCardRow row;
    row.name=L"IsEnabled";row.type=L"Boolean";row.valueType=L"Windows.Foundation.Boolean";
    row.value=L"True";row.source=L"Default";
    g_ctx.writeFn=[&](InstanceHandle wire,const std::wstring&,const std::wstring&,const std::wstring& value,bool,std::wstring*) {
        ++writes;values[wire]=value;return DevToolsWriteOutcome::Ok;
    };
    g_ctx.rowsFn=[&](InstanceHandle wire,std::wstring&,std::wstring&,std::vector<DevToolsCardRow>& rows,std::wstring&,std::wstring&) {
        auto fresh=row;fresh.value=values[wire];fresh.source=L"Local";rows={fresh};return true;
    };
    g_propRepeater=reinterpret_cast<void*>(1);
    g_paneItems={{DevToolsPaneItemKind::Row,0,0,L""}};
    g_propRows={row};g_selWire=g_dirtyNode=77;
    g_statusTb=&testStatus;
    testValue.text=L"True";
    RowExpandSink expansion;
    expansion.Init(std::make_shared<const DevToolsCardRow>(row),row.name,0,&testRow,false);
    bool on=false;
    BoolToggleSink toggle;
    toggle.Init(77,row.name,row.type,L"True",&on);
    g_apStatics=&testRow;exposeHeader=true;
    toggle.Invoke(nullptr,nullptr);
    g_apStatics=nullptr;exposeHeader=false;
    check(values[77]==L"False","boolean commit updates actual target");
    check(testValue.text==L"False","successful commit refreshes shown value in place");
    check(g_propRows[0].value==L"False","recycled row retains committed value");
    check(testHeader.automationName==L"IsEnabled, False" && testHeader.automationId==L"IsEnabled value",
        "committing a value refreshes the header's accessible name without changing its identity");
    check(testValue.automationName==L"IsEnabled, False" && testValue.automationId==L"IsEnabled shown",
        "committing a value refreshes the child text's accessible name without changing its identity");
    check(expansion.ExpansionRow().value==L"False","collapse/reopen resolves the refreshed row instead of captured snapshot");
    check(focusCalls==0,"commit does not move focus");
    g_apStatics=&testRow;exposeHeader=true;
    g_live.wire=g_selWire;g_live.gen=g_route1Gen;g_live.changed={row.name};
    g_valuesFn=[](InstanceHandle, const std::vector<std::wstring>&, std::vector<DevToolsCardRow>* fresh) {
        auto updated=g_propRows[0];updated.value=L"True";*fresh={updated};return true;
    };
    LiveRefreshProc(nullptr,0,0,0);
    check(testValue.text==L"True" && testHeader.automationName==L"IsEnabled, True" &&
        testValue.automationName==L"IsEnabled, True","live property changes refresh header and child accessible names");
    check(testHeader.automationId==L"IsEnabled value" && testValue.automationId==L"IsEnabled shown",
        "live property changes preserve AutomationIds");
    g_live={};g_valuesFn=nullptr;g_apStatics=nullptr;exposeHeader=false;
    realized=false;on=true;
    toggle.Invoke(nullptr,nullptr);
    check(g_propRows[0].value==L"True","offscreen commit refreshes model without a realized element");
    realized=true;
    PopulateRowLine(&testRow,g_propRows[0],row.name,-1);
    check(testValue.text==L"True","newly realized row reads refreshed snapshot");

    g_selWire=g_dirtyNode=88;g_propRows={row};testValue.text=L"True";
    on=false;
    toggle.Invoke(nullptr,nullptr);
    check(values[77]==L"False" && values[88]==L"True","late sink writes only its captured node");
    check(testValue.text==L"True" && g_propRows[0].value==L"True","late sink cannot overwrite new selection display");

    // The pane is a snapshot: opening a row reads the live value, but never over an unconfirmed write.
    values[88]=L"False";
    g_pendingWrites={{L"Other",L"String",L"x"}};
    RowExpandSink guarded;
    guarded.Init(std::make_shared<const DevToolsCardRow>(row),row.name,0,&testRow,true);
    guarded.Invoke(nullptr,nullptr);
    check(g_propRows[0].value==L"True" && !CanRereadSelection(),"a pending write keeps the snapshot");
    g_pendingWrites.clear();g_propExpanded.clear();
    check(CanRereadSelection(),"a clean pane can be re-read");
    RowExpandSink opener;
    opener.Init(std::make_shared<const DevToolsCardRow>(row),row.name,0,&testRow,true);
    opener.Invoke(nullptr,nullptr);
    check(g_propRows[0].value==L"False" && testValue.text==L"False","opening a row re-reads its live value");
    check(CanRereadSelection(),"an expanded row whose editor is not being typed in does not block a re-read");
    check(focusCalls==0,"expanding a property leaves focus on the header");
    RowExpandSink closer;
    closer.Init(std::make_shared<const DevToolsCardRow>(row),row.name,0,&testRow,false);
    closer.Invoke(nullptr,nullptr);
    check(!PropIsExpanded(row.name),"the collapsed event clears saved expansion state");
    closer.Invoke(nullptr,nullptr);
    check(!PropIsExpanded(row.name),"repeated collapsed events cannot reopen a property");
    auto shown = row;
    shown.name=L"Height";shown.value=L"NaN";shown.valueState=L"unset";
    check(RowShownValue(shown)==L"Auto","the accessible summary uses Auto rather than an unset sentinel");
    g_apStatics=&testRow;
    NamePropertyHeader(&testHeader,shown,L"Height");
    PopulateRowValue(&testValue,shown,L"Height");
    check(testHeader.automationName==L"Height, Auto" && testValue.automationName==L"Height, Auto" &&
        testValue.text==L"Auto","unset height names include the displayed Auto value");
    check(testHeader.automationId==L"Height value" && testValue.automationId==L"Height shown",
        "initial property AutomationIds remain stable");
    shown.valueState=L"null";
    check(RowShownValue(shown)==L"(null)","the accessible summary names null values");
    shown.valueState.clear();shown.value=L"200";
    check(RowShownValue(shown)==L"200","the accessible summary includes the current literal");
    PopulateRowValue(&testValue,shown,L"Size.Height");
    NamePropertyHeader(&testHeader,shown,L"Size.Height");
    check(testHeader.automationName==L"Size.Height, 200" && testValue.automationName==L"Size.Height, 200",
        "recycled nested rows name their current path and value");
    shown.type=L"String";shown.value.clear();
    NamePropertyHeader(&testHeader,shown,L"Child.Text");
    PopulateRowValue(&testValue,shown,L"Child.Text");
    check(testHeader.automationName==L"Child.Text, (empty)" && testHeader.automationId==L"Child.Text value",
        "empty and nested properties keep an explicit accessible value and full path");
    check(testValue.text.empty() && testValue.automationName==L"Child.Text, (empty)" &&
        testValue.automationId==L"Child.Text shown","an empty value clears the previous child accessible value");
    {
        // The palette slots hold donor TextBlocks, so a row must take the donor's brush, not the donor.
        TestElement primaryDonor, secondaryDonor, primaryBrush, secondaryBrush;
        primaryDonor.foreground=&primaryBrush;secondaryDonor.foreground=&secondaryBrush;
        g_palPrimary=&primaryDonor;g_palSecondary=&secondaryDonor;
        auto colored=shown;colored.type=L"Double";colored.value=L"200";colored.valueState.clear();
        PopulateRowValue(&testValue,colored,L"Width");
        check(testValue.foreground==&primaryBrush && testFontStyle==0,"a property value uses the primary text brush");
        colored.valueState=L"null";
        PopulateRowValue(&testValue,colored,L"Width");
        check(testValue.foreground==&secondaryBrush && testFontStyle==2,
            "a missing value uses the secondary text brush in italic");
        // The window keeps the copied brushes to find them after a theme change, and releases them on close.
        ForgetRowBrushes();
        check(primaryDonor.refs==1 && secondaryDonor.refs==1 && primaryBrush.refs==1 && secondaryBrush.refs==1,
            "copying a donor brush releases what it reads");
        g_palPrimary=g_palSecondary=nullptr;testValue.foreground=nullptr;
    }
    g_apStatics=nullptr;
    g_propExpanded.clear();values[88]=L"True";g_propRows={row};testValue.text=L"True";

    g_ctx.readInputFn=[](IInspectable*,std::wstring& text){text=L"bad read";return false;};
    LostFocusSink input;
    input.Init(88,L"Text",L"String",L"before",&testInput);
    const auto before=writes;
    input.Invoke(nullptr,nullptr);
    check(writes==before,"failed editor read never mutates target");
    check(testStatus.text.find(L"read")!=std::wstring::npos && testStatus.visibility==0,
        "failed editor read is visible in status");
    SetStatusText(L"");
    check(testStatus.visibility==1,"an empty status line takes no space");
    g_ctx.readInputFn=[](IInspectable*,std::wstring& text){text.clear();return true;};
    input.Invoke(nullptr,nullptr);
    check(writes==before+1 && values[88].empty(),"successful empty editor read commits empty string");
    {
        // The editor shows the first line only (single-line box) or '\r' breaks (multi-line box): closing it
        // unchanged writes nothing; an edit keeps the value's '\n' breaks.
        static std::wstring shown;
        g_ctx.readInputFn=[](IInspectable*,std::wstring& text){text=shown;return true;};
        values[88]=L"Make room for\nwhat matters.";
        for (const auto* s : {L"Make room for",L"Make room for\rwhat matters."}) {
            shown=s;
            LostFocusSink multi;multi.Init(88,L"Text",L"String",values[88],&testInput);
            const auto w=writes;
            multi.Invoke(nullptr,nullptr);
            check(writes==w && values[88]==L"Make room for\nwhat matters.","closing an unedited multi-line editor writes nothing");
        }
        LostFocusSink multi;multi.Init(88,L"Text",L"String",values[88],&testInput);
        shown=L"Make room for\ryou.";
        multi.Invoke(nullptr,nullptr);
        check(values[88]==L"Make room for\nyou.","a multi-line edit round-trips with the value's line breaks");
        values[88].clear();
        g_ctx.readInputFn=[](IInspectable*,std::wstring& text){text.clear();return true;};
    }
    row.name=L"Text";row.type=L"String";row.value=L"";row.authoredKind=L"literal";row.authored=L"original";
    g_propRows={row};
    check(RowEditSeed(row).empty(),"empty live String is not replaced with authored text");
    for (const auto* text : {L"{SolidColorBrush}", L"(bound)"}) {
        row.value = text;
        check(RowEditSeed(row) == text, "actual placeholder-like String is not discarded");
    }
    row.valueState = L"unresolved";
    check(RowEditSeed(row).empty(), "unavailable values do not seed an editor");
    row.valueState.clear(); row.value.clear();
    DevToolsCardRow font;
    font.name = L"FontFamily"; font.value = L"Georgia"; font.valueType = L"Microsoft.UI.Xaml.Media.FontFamily";
    check(!RowHasExpansion(font, font.name, -1), "read-only font with no detail has no expansion");
    check(!RowHasExpansion(font, font.name, 0), "stale edit index cannot create an empty read-only expansion");
    font.chain.resize(2);
    check(RowHasExpansion(font, font.name, -1), "read-only font retains real precedence details");
    font.chain.clear(); font.source = L"Binding";
    check(RowHasExpansion(font, font.name, -1), "unavailable binding expression remains explicit evidence");
    PopulateRowLine(&testRow,row,row.name,-1);
    check(testValue.text.empty(),"empty String renders empty after row realization");
    for (const auto& text : {L"",L"0",L"<tag>&\"quoted\""}) {
        values[88]=text;
        check(RefreshCommittedValue(L"Text") && testValue.text==text && g_propRows[0].value==text,
            "in-place String refresh preserves exact live value");
    }
    row.name=L"AutomationProperties.Name";
    g_propRows={row};
    check(RefreshCommittedValue(row.name) && testValue.text==values[88],
        "attached property names containing dots refresh as a single row");
    DevToolsCardRow parent;parent.name=L"Foreground";row.name=L"Color";parent.children={row};
    std::vector<DevToolsCardRow> nested{parent};
    check(FindPropertyRow(nested,L"Foreground.Color")==&nested[0].children[0],
        "nested property path resolves the child model");
    row.name=L"Content";row.type=L"";row.valueType=L"Windows.Foundation.Object";row.valueState=L"null";
    values[88]=L"0";g_propRows={row};
    check(RefreshCommittedValue(row.name) && testValue.text==L"(null)" && testFontStyle==2,
        "commit refresh preserves null display and absence formatting");
    row.name=L"Text";row.type=L"String";row.valueType=L"Windows.Foundation.String";row.valueState.clear();
    values[88]=L"";g_propRows={row};
    check(RefreshCommittedValue(row.name) && testValue.text.empty() && testFontStyle==0,
        "real empty String refresh removes prior absence styling");
    {
        int layoutReads=0;
        g_ctx.layoutFn=[&](InstanceHandle,DevToolsWindowLayout&) { ++layoutReads; return true; };
        g_paneHaveLayout=true;
        RefreshCommittedValue(row.name);
        check(layoutReads==0,"editing a property Size & spacing does not show leaves the section alone");
        row.name=L"Padding";g_propRows={row};
        g_apStatics=&testRow;exposeHeader=true;
        RefreshCommittedValue(row.name);
        check(layoutReads==1,"editing Padding redraws Size & spacing even though the live refresh will see no change");
        check(testHeader.automationName==L"Padding, (empty)" && testHeader.automationId==L"Padding value",
            "editing a layout property refreshes its accessible header as well as Size & spacing");
        g_apStatics=nullptr;exposeHeader=false;
        g_ctx.layoutFn=nullptr;g_paneHaveLayout=false;
        row.name=L"Text";g_propRows={row};
    }
    {
        const auto savedRows = g_ctx.rowsFn;
        const auto savedWrite = g_ctx.writeFn;
        const auto savedReadInput = g_ctx.readInputFn;
        const unsigned generation = g_route1Gen;
        exposeExpansion = true;
        PropSetExpanded(L"Content", true);
        row.name=L"Content";row.type=L"String";row.value=L"Click Me";
        row.chain.resize(2);
        row.chain[0].source=L"Local";row.chain[0].winner=true;
        row.chain[1].source=L"Default";row.chain[1].value=L"(null)";
        values[88]=row.value;g_propRows={row};
        g_ctx.rowsFn=[&](InstanceHandle wire,std::wstring&,std::wstring&,std::vector<DevToolsCardRow>& rows,std::wstring&,std::wstring&) {
            auto fresh=row;fresh.value=values[wire];fresh.chain[0].value=fresh.value;rows={fresh};return true;
        };
        testInput.text=L"unfinished other editor";
        for (const auto* text : {L"Hello D1", L"Hello again"}) {
            const auto writesBefore = writes;
            check(ApplyLiteralValue(row.name,row.type,values[88],text,false),
                "open Content expansion accepts the edit");
            check(testChain.children.size()==2 &&
                static_cast<TestElement*>(testChain.children[0])->text.find(std::wstring(L"Local  ")+text)!=std::wstring::npos,
                "open source chain uses committed readback and replaces old entries");
            check(testChainWitness.visibility==0 && testDerived.visibility==0 && testValue.text==text &&
                PropIsExpanded(row.name),"source details and header agree without collapsing the row");
            check(writes==writesBefore+1 && testInput.text==L"unfinished other editor" &&
                g_route1Gen==generation,"source refresh preserves unfinished input and never writes recursively");
        }
        row.chain.resize(1);
        RefreshCommittedValue(row.name);
        check(testChain.children.empty() && testChainWitness.visibility==1 && testDerived.visibility==1,
            "a shorter source chain clears obsolete details and hides the empty heading");
        row.chain.resize(2);
        row.name=L"Background";row.type=L"Brush";row.editKind=L"color";row.value=L"#0FFFFFFF";
        values[88]=row.value;g_propRows={row};testHex.text=row.value;
        g_xamlReaderStatics=&testRow;
        g_ctx.readInputFn=[](IInspectable* box,std::wstring& text) {
            text=static_cast<TestElement*>(box)->text;return true;
        };
        LostFocusSink hex;
        hex.Init(88,row.name,row.type,row.value,&testHex);
        reentrantHexCommit=&hex;
        EnumSelectSink preset;
        std::vector<std::wstring> colors;
        for (const auto& color : ColorPresets()) colors.push_back(color.second);
        preset.Init(88,row.name,row.type,row.value,colors,&testPreset);
        preset.textEditor=&hex;
        presetSelectionChanged=&preset;
        testPreset.selectedIndex=-1;
        for (int index : {3, 8, 3}) {
            const auto writesBefore=writes;
            TestPutSelectedIndex(&testPreset,index);
            const std::wstring expected=preset.members[index];
            check(values[88]==expected && testValue.text==expected && testHex.text==expected &&
                testSwatch.text==expected,"color preset, live value, header, hex and swatch agree");
            hex.Invoke(nullptr,nullptr);
            check(writes==writesBefore+1 && testInput.text==L"unfinished other editor" &&
                g_route1Gen==generation,"preset reseeds hex blur without recursive writes or lost drafts");
        }
        check(testPreset.selectedIndex==3,"matching committed color retains its selected preset");
        testHex.text=L"#FFFFB900";
        const auto typedWrites=writes;
        hex.Invoke(nullptr,nullptr);
        check(values[88]==testHex.text && testSwatch.text==testHex.text,
            "typing a color refreshes the swatch through the same committed readback");
        check(testPreset.selectedIndex==-1 && writes==typedWrites+1,
            "typing a different color clears the old preset without a recursive write");
        TestPutSelectedIndex(&testPreset,3);
        check(values[88]==L"#FFE81123" && testHex.text==values[88],
            "a preset can be chosen again after typing a different color");
        testHex.text=L"unfinished hex";
        const auto unchangedWrites=writes;
        preset.Invoke(nullptr,nullptr);
        check(testHex.text==values[88] && writes==unchangedWrites,
            "choosing the live preset replaces its hex draft without another write");
        g_ctx.writeFn=[&](InstanceHandle wire,const std::wstring&,const std::wstring&,const std::wstring&,bool,std::wstring*) {
            ++writes;values[wire]=L"#AA112233";return DevToolsWriteOutcome::Ok;
        };
        TestPutSelectedIndex(&testPreset,8);
        check(testHex.text==L"#AA112233" && testSwatch.text==testHex.text && testValue.text==testHex.text,
            "color controls use live readback rather than assuming the requested preset was returned");
        check(testPreset.selectedIndex==-1,"a different live readback clears the requested preset");
        g_ctx.writeFn=[](InstanceHandle,const std::wstring&,const std::wstring&,const std::wstring&,bool,std::wstring*) {
            return DevToolsWriteOutcome::Failed;
        };
        testHex.text=L"unfinished hex";
        testPreset.selectedIndex=8;
        const std::wstring committed=values[88];
        preset.Invoke(nullptr,nullptr);
        check(testHex.text==L"unfinished hex" && testSwatch.text==committed && values[88]==committed,
            "a failed preset keeps the unfinished hex and last committed swatch");
        g_ctx.writeFn=savedWrite;
        g_ctx.rowsFn=[](InstanceHandle,std::wstring&,std::wstring&,std::vector<DevToolsCardRow>&,std::wstring&,std::wstring&) {
            return false;
        };
        preset.Invoke(nullptr,nullptr);
        check(testHex.text==L"unfinished hex" && testSwatch.text==committed &&
            testStatus.text.find(L"couldn't refresh")!=std::wstring::npos,
            "a failed readback cannot overwrite unfinished input with a stale snapshot");
        g_ctx.rowsFn=savedRows;
        TestPutSelectedIndex(&testPreset,3);
        check(values[88]==L"#FFE81123" && testHex.text==values[88],
            "recovery starts with a committed red preset");
        const auto liveRows=g_ctx.rowsFn;
        const auto failedReadback=[](InstanceHandle,std::wstring&,std::wstring&,std::vector<DevToolsCardRow>&,std::wstring&,std::wstring&) {};
        g_ctx.rowsFn=failedReadback;
        TestPutSelectedIndex(&testPreset,8);
        check(values[88]==L"#FF0078D4" && g_propRows[0].value==L"#FFE81123",
            "a landed blue preset with failed readback leaves the red snapshot stale");
        const auto recoveryWrites=writes;
        g_ctx.rowsFn=liveRows;
        TestPutSelectedIndex(&testPreset,3);
        check(values[88]==L"#FFE81123" && testHex.text==values[88] &&
            testSwatch.text==values[88] && writes==recoveryWrites+1,
            "choosing cached red after a failed readback writes red to the app");
        g_ctx.rowsFn=failedReadback;
        TestPutSelectedIndex(&testPreset,8);
        const auto unavailableWrites=writes;
        TestPutSelectedIndex(&testPreset,3);
        check(values[88]==L"#FFE81123" && writes==unavailableWrites+1 &&
            testStatus.text.find(L"couldn't refresh")!=std::wstring::npos,
            "a still-unavailable readback cannot suppress the requested recovery write");
        g_ctx.rowsFn=liveRows;
        RefreshCommittedValue(row.name);
        g_ctx.rowsFn=failedReadback;
        testHex.text=L"#FF0078D4";
        hex.Invoke(nullptr,nullptr);
        check(values[88]==L"#FF0078D4" && g_propRows[0].value==L"#FFE81123",
            "a typed blue write can also leave a stale red snapshot");
        check(testPreset.selectedIndex==-1 && testHex.text==L"#FF0078D4",
            "failed typed-color readback clears the stale preset without overwriting hex input");
        const auto typedRecoveryWrites=writes;
        g_ctx.rowsFn=liveRows;
        TestPutSelectedIndex(&testPreset,3);
        check(values[88]==L"#FFE81123" && testHex.text==values[88] &&
            writes==typedRecoveryWrites+1,
            "preset recovery verifies cached equality after a typed write readback fails");
        hex.retired=true;
        testHex.text=L"retired hex draft";
        const auto retiredWrites=writes;
        hex.SyncCommittedValue(L"#FF0078D4");
        hex.Invoke(nullptr,nullptr);
        check(testHex.text==L"retired hex draft" && writes==retiredWrites,
            "a retired hex editor neither refreshes its text nor commits after a pane rebuild");
        exposeExpansion=false;g_xamlReaderStatics=nullptr;reentrantHexCommit=nullptr;presetSelectionChanged=nullptr;
        TestClearChildren(&testChain);
        activatedElements.clear();
        g_propExpanded.clear();g_editRecords.clear();g_appChanged.clear();
        g_writeErrorWire=0;g_writeErrorPath.clear();g_writeErrorText.clear();
        g_ctx.rowsFn=savedRows;g_ctx.writeFn=savedWrite;g_ctx.readInputFn=savedReadInput;
        row.name=L"Text";row.type=L"String";row.editKind.clear();row.chain.clear();g_propRows={row};
    }
    g_ctx.rowsFn=[](InstanceHandle,std::wstring&,std::wstring&,std::vector<DevToolsCardRow>&,std::wstring&,std::wstring&) {
        return false;
    };
    check(ApplyCommitOutcome(DevToolsWriteOutcome::Ok,88,L"Text",L"String",L"before",L"after") &&
        testStatus.text.find(L"couldn't refresh")!=std::wstring::npos,
        "successful write with failed readback reports display refresh failure");
    InstanceHandle written=0;
    g_selWire=77;testStatus.text=L"new selection";
    g_ctx.writeFn=[&](InstanceHandle wire,const std::wstring&,const std::wstring&,const std::wstring&,bool,std::wstring*){
        written=wire;g_selWire=g_dirtyNode=88;g_propRows={row};
        NoteSessionAssign(L"Text",DevToolsKind::Theme,L"NewSelectionResource");
        g_linkedRows={L"Text"};
        return DevToolsWriteOutcome::Ok;
    };
    check(ApplyLiteralValue(L"Text",L"String",L"before",L"after",true) && written==77,
        "reentrant literal commit uses captured target identity");
    check(SessionAssignFind(L"Text") && !LinkLost(L"Text"),
        "reentrant commit preserves new selection resource witness");
    check(testStatus.text==L"new selection" && g_propRows[0].value==row.value,
        "reentrant literal commit never refreshes the new selection");
    {
        void* repeater=g_propRepeater; g_propRepeater=nullptr; g_selWire=88;
        g_ctx.writeFn=[&](InstanceHandle,const std::wstring&,const std::wstring&,const std::wstring&,bool,std::wstring* reason){
            *reason=L"property-write-failed|Couldn't set Content: TitleBar rejected 'x' (String). The previous value was kept (0x80004005)";
            return DevToolsWriteOutcome::Failed;
        };
        check(!ApplyLiteralValue(L"Content",L"String",L"",L"x",false) &&
            testStatus.text==L"Couldn't set Content: TitleBar rejected 'x' (String). The previous value was kept (0x80004005)" &&
            g_writeErrorWire==88 && g_writeErrorPath==L"Content",
            "a refused write shows the control's reason on its row and in the status line");
        g_ctx.writeFn=[&](InstanceHandle,const std::wstring&,const std::wstring&,const std::wstring&,bool,std::wstring*){
            return DevToolsWriteOutcome::Ok;
        };
        ApplyLiteralValue(L"Content",L"String",L"x",L"",false);
        check(g_writeErrorPath.empty(), "the row's error clears on its next successful write");
        g_propRepeater=repeater;
    }
    g_statusTb=nullptr;g_propRepeater=nullptr;
    const ULONG captionRefsBefore=testRow.refs, rootRefsBefore=testValue.refs;
    g_captionTheme=&testRow;testRow.AddRef();
    g_captionThemeRoot=&testValue;testValue.AddRef();
    for (int theme : {0,1,2}) {
        actualTheme=theme;
        check(SyncInspectorCaptionTheme()==S_OK && captionTheme==theme+1,
            "native caption follows default light and dark without fabricated colors");
    }
    themeReadResult=E_FAIL;
    const unsigned writesBefore=captionWrites;
    check(SyncInspectorCaptionTheme()==E_FAIL && captionWrites==writesBefore,
        "unavailable actual theme never substitutes an invented caption theme");
    themeReadResult=S_OK;
    InspectorCaptionThemeSink themeSink;themeSink.Init();
    actualTheme=1;
    themeSink.Invoke(nullptr,nullptr);
    check(captionWrites==writesBefore+1 && captionTheme==2,
        "current window theme event updates the native caption");
    ++g_route1Gen;
    themeSink.Invoke(nullptr,nullptr);
    check(captionWrites==writesBefore+1,"retired window theme callback cannot modify current caption");
    g_captionThemeToken=42;g_captionThemeSubscribed=true;
    ReleaseInspectorCaptionTheme();
    check(themeRemovals==1 && !g_captionThemeRoot && !g_captionTheme && !g_captionThemeSubscribed &&
        testRow.refs==captionRefsBefore && testValue.refs==rootRefsBefore,
        "window teardown unsubscribes theme handler and releases both owned interfaces");
    ReleaseInspectorCaptionTheme();
    check(themeRemovals==1 && SyncInspectorCaptionTheme()==S_FALSE,
        "caption teardown is idempotent and inactive sync does not touch a closed window");
    g_captionTheme=&testRow;testRow.AddRef();
    g_captionThemeRoot=&testValue;testValue.AddRef();
    g_captionThemeToken=42;g_captionThemeSubscribed=true;
    g_route1WindowInsp=&testRow;
    TestElement closeRow, closePublisher;
    auto closeSnapshot=std::make_shared<const DevToolsCardRow>();
    std::weak_ptr<const DevToolsCardRow> closedSnapshot=closeSnapshot;
    WireRowExpansion(closeSnapshot,L"Background",0,&closeRow,&closePublisher);
    KindCtx closeCtx;
    closeCtx.row=closeSnapshot; closeCtx.path=L"Background"; closeCtx.wire=g_selWire;
    closeCtx.rowFe=&closeRow; closeCtx.expFe=&closeRow;
    auto* closeEditor=new KindCancelSink(); closeEditor->Init(closeCtx);
    WireKindEditor(closeEditor,&closePublisher,TestAddEditorEvent,TestRemoveEditorEvent);
    closeCtx.row.reset();
    closeSnapshot.reset();
    const auto selectionBeforeClose=g_selWire;
    check(Route1MinSizeProc(nullptr,WM_CLOSE,0,0,1,g_route1Gen-1)==123 &&
        g_captionThemeSubscribed && themeRemovals==1 && nativeCloses==1,
        "stale close cannot tear down the newer inspector caption");
    check(!closedSnapshot.expired() && g_rowExpandSinks.size()==2 && g_kindEditorSinks.size()==1,
        "a stale close cannot retire the newer inspector's property rows");
    check(Route1MinSizeProc(nullptr,WM_CLOSE,0,0,1,g_route1Gen)==123,
        "native close still reaches the original window procedure");
    check(captionReleasedBeforeClose && themeRemovals==2,
        "caption subscription and interfaces are released before native window destruction");
    check(closedSnapshot.expired() && g_rowExpandSinks.empty() && rowEvents.empty() &&
          g_kindEditorSinks.empty() && editorEvents.empty() &&
          closeRow.refs==1 && closePublisher.refs==1,
        "native inspector close retires row subscriptions and releases controls and snapshots");
    check(nativeCloses==2,"theme cleanup preserves native close rather than hiding the window");
    check(g_selWire==selectionBeforeClose,
        "caption teardown does not reset inspector selection or edit state");
    check(Route1MinSizeProc(nullptr,WM_CLOSE,0,0,1,g_route1Gen)==123 &&
        themeRemovals==2 && nativeCloses==3,
        "repeated close forwards normally without repeating caption teardown");
    g_route1WindowInsp=nullptr;
    ReleaseInspectorCaptionTheme();
    g_captionThemeRoot=&testValue;testValue.AddRef();
    g_captionThemeSubscribed=true;g_captionThemeToken=42;
    removeThemeResult=E_FAIL;
    check(ReleaseInspectorCaptionTheme()==E_FAIL && !g_captionThemeRoot && !g_captionThemeSubscribed,
        "subscription removal failure stays explicit while releasing owned references");
    removeThemeResult=S_OK;
    check(testRow.refs==captionRefsBefore && testValue.refs==rootRefsBefore && testInput.refs==1,
        "all teardown paths release their caption and root references");
    const auto addsBefore=themeAdds;
    actualTheme=2;
    check(ConfigureInspectorCaptionTheme(&testRow,&testValue)==S_OK &&
        g_captionThemeSubscribed && themeAdds==addsBefore+1 && captionTheme==3,
        "production caption setup synchronizes dark theme and registers updates");
    check(testAppWindow.refs==1 && testCaption.refs==2 && testValue.refs==rootRefsBefore+1,
        "caption setup retains only the theme interface and root");
    ReleaseInspectorCaptionTheme();
    check(testCaption.refs==1 && testValue.refs==rootRefsBefore,
        "caption setup ownership is fully released");
    appWindowResult=E_NOINTERFACE;
    check(ConfigureInspectorCaptionTheme(&testRow,&testValue)==S_FALSE &&
        !g_captionTheme && !g_captionThemeRoot && themeAdds==addsBefore+1,
        "unsupported caption API keeps system caption without subscribing or retaining state");
    appWindowResult=S_OK;nullAppWindow=true;
    check(ConfigureInspectorCaptionTheme(&testRow,&testValue)==S_FALSE && !g_captionThemeRoot,
        "missing AppWindow cannot create a success-shaped theme setup");
    nullAppWindow=false;captionResult=E_FAIL;
    check(ConfigureInspectorCaptionTheme(&testRow,&testValue)==S_FALSE &&
        testAppWindow.refs==1 && !g_captionTheme,
        "caption acquisition failure releases intermediate AppWindow");
    captionResult=S_OK;
    for (auto* failure : {&themeReadResult, &putThemeResult, &addThemeResult}) {
        *failure=E_FAIL;
        check(ConfigureInspectorCaptionTheme(&testRow,&testValue)==S_FALSE &&
            !g_captionTheme && !g_captionThemeRoot && !g_captionThemeSubscribed &&
            testCaption.refs==1 && testValue.refs==rootRefsBefore,
            "failed read write or subscription cannot retain partially configured caption state");
        *failure=S_OK;
    }
    check(ConfigureInspectorCaptionTheme(&testRow,&testValue)==S_OK,
        "caption setup recovers on a subsequent window after failure");
    g_route1WindowInsp=&testRow;removeThemeResult=E_FAIL;
    const auto closesBeforeFailure=nativeCloses;
    check(Route1MinSizeProc(nullptr,WM_CLOSE,0,0,1,g_route1Gen)==123 &&
        nativeCloses==closesBeforeFailure+1 && captionReleasedBeforeClose,
        "failed theme unsubscription cannot suppress actual native close");
    g_route1WindowInsp=nullptr;removeThemeResult=S_OK;
    {
        // Closing the window with its title bar clears the highlight and tag it drew on the app.
        static int clears=0;
        const auto savedHighlight=g_ctx.highlightFn;
        g_ctx.highlightFn=[](InstanceHandle wire, bool select) { if (!wire && select) ++clears; };
        g_route1WindowInsp=&testRow;clears=0;
        Route1MinSizeProc(nullptr,WM_CLOSE,0,0,1,g_route1Gen);
        check(clears==1 && !DevToolsOverlay_IsCommentFlyoutOpen(),
            "closing the inspector clears the selection it drew on the app");
        Route1MinSizeProc(nullptr,WM_CLOSE,0,0,1,g_route1Gen-1);
        check(clears==1, "a stale close does not touch the current window's selection");
        g_route1WindowInsp=nullptr;g_ctx.highlightFn=savedHighlight;
    }
    {
        // Content extends under the caption only once the TitleBar control can drag the window, and any failure
        // puts the system caption back, so the inspector never shows two caption bars or none.
        TestElement tbWindow;
        loadedAdds=0;
        check(AttachInspectorTitleBar(&tbWindow,&testTitleBar)==S_OK &&
            contentExtended && titleBarDragElement==&testTitleBar && setTitleBarCalls==1,
            "content extends under the caption and the TitleBar control drags the window");
        titleBarDragElement=nullptr;contentExtended=false;setTitleBarCalls=0;
        setTitleBarResult=E_FAIL;
        check(AttachInspectorTitleBar(&tbWindow,&testTitleBar)==E_FAIL &&
            !contentExtended && !titleBarDragElement && setTitleBarCalls==1,
            "a rejected drag region restores the system caption");
        setTitleBarResult=S_OK;setTitleBarCalls=0;extendResult=E_FAIL;
        check(AttachInspectorTitleBar(&tbWindow,&testTitleBar)==E_FAIL &&
            !contentExtended && setTitleBarCalls==0,
            "a window that cannot extend its content keeps the system caption");
        extendResult=S_OK;
        check(ConfigureInspectorTitleBar(&tbWindow,&testValue,nullptr)==S_FALSE &&
            !contentExtended && setTitleBarCalls==0 && loadedAdds==0,
            "a shell without the title bar keeps the system caption");

        exposeTitleBar=true;testTitleBar.visibility=0;
        check(ConfigureInspectorTitleBar(&tbWindow,&testValue,nullptr)==S_FALSE &&
            testTitleBar.visibility==1 && !contentExtended && setTitleBarCalls==0 && loadedAdds==0,
            "without a native window to title, the TitleBar collapses and the system caption stays");
        HWND titleHwnd=CreateWindowExW(0,L"STATIC",L"",0,0,0,0,0,HWND_MESSAGE,nullptr,nullptr,nullptr);
        check(titleHwnd!=nullptr,"a message-only window stands in for the inspector window");
        testTitleBar.visibility=0;addLoadedResult=E_FAIL;
        check(ConfigureInspectorTitleBar(&tbWindow,&testValue,titleHwnd)==S_FALSE &&
            testTitleBar.visibility==1 && !contentExtended && setTitleBarCalls==0 && !loadedHandler,
            "if the window title cannot be kept, the TitleBar collapses and the system caption stays");
        testTitleBar.visibility=0;addLoadedResult=S_OK;
        check(ConfigureInspectorTitleBar(&tbWindow,&testValue,titleHwnd)==S_OK &&
            testTitleBar.visibility==0 && contentExtended && titleBarDragElement==&testTitleBar && loadedHandler,
            "the shell's TitleBar replaces the system caption");

        // The TitleBar copies its short Title to the window when it is templated; Loaded puts the PID back.
        wchar_t pid[32];
        swprintf_s(pid,L"PID %lu",GetCurrentProcessId());
        const std::wstring expectedTitle=std::wstring(L"WinApp DevTools \u00B7 ")+pid;
        auto windowTitle=[&]() { wchar_t text[64]{}; GetWindowTextW(titleHwnd,text,_countof(text)); return std::wstring(text); };
        auto* titleSink=static_cast<InspectorWindowTitleSink*>(loadedHandler);
        if (titleSink) {
            SetWindowTextW(titleHwnd,L"WinApp DevTools");
            titleSink->Invoke(nullptr,nullptr);
            check(PidText()==pid && windowTitle()==expectedTitle,
                "the window title keeps the PID that winapp ui looks for");
            ++g_route1Gen;
            SetWindowTextW(titleHwnd,L"WinApp DevTools");
            titleSink->Invoke(nullptr,nullptr);
            check(windowTitle()==L"WinApp DevTools","a title handler from an earlier window does not rename the current one");
        }
        if (titleHwnd) DestroyWindow(titleHwnd);
        exposeTitleBar=false;testTitleBar.visibility=1;loadedHandler=nullptr;loadedAdds=0;
        titleBarDragElement=nullptr;contentExtended=false;setTitleBarCalls=0;
    }
    {
        DevToolsWindowLayout stretched{};
        stretched.haveDesired=stretched.haveRender=true;
        stretched.desiredW=80;stretched.renderW=400;stretched.renderH=32;
        DevToolsCardRow alignment;alignment.name=L"HorizontalAlignment";alignment.value=L"Stretch";
        check(BuildLayoutSection(stretched,{alignment}).find(L"MORE width")==std::wstring::npos &&
            BuildLayoutSection(stretched,{}).find(L"MORE width")==std::wstring::npos,
            "default Stretch alignment explains extra width without a warning");
        alignment.value=L"Left";
        check(BuildLayoutSection(stretched,{alignment}).find(L"even though HorizontalAlignment is Left")!=std::wstring::npos,
            "extra width despite a non-default alignment is called out");
        {
            // <TextBox Width="320" Margin="18,12"/>: DesiredSize includes the margin, RenderSize does not.
            DevToolsWindowLayout box{};
            box.haveDesired=box.haveRender=true;
            box.desiredW=356;box.desiredH=114;box.renderW=320;box.renderH=90;
            DevToolsCardRow margin;margin.name=L"Margin";margin.value=L"18,12,18,12";
            DevToolsCardRow width;width.name=L"Width";width.value=L"320";
            const auto section=BuildLayoutSection(box,{margin,width});
            check(section.find(L"LESS width")==std::wstring::npos && section.find(L"clipped")==std::wstring::npos,
                "a margin is not reported as a constraint");
            check(section.find(L"with margin")!=std::wstring::npos,
                "the asked-for size says it includes the margin");
            // <Border Width="400"/> in a 275 column: DesiredSize is clipped to the slot, RenderSize keeps Width.
            DevToolsWindowLayout wide{};
            wide.haveDesired=wide.haveRender=true;
            wide.desiredW=275;wide.desiredH=20;wide.renderW=400;wide.renderH=20;
            width.value=L"400";
            for (const wchar_t* align : {L"Stretch", L"Left"}) {
                alignment.value=align;
                const auto clipped=BuildLayoutSection(wide,{width,alignment});
                check(clipped.find(L"Its Width (400) is larger than the 275 its parent offered, so it is clipped")!=std::wstring::npos &&
                    clipped.find(L"MORE width")==std::wstring::npos,
                    "a fixed Width larger than its slot is described as clipped");
            }
            wide.desiredW=275+36;
            check(BuildLayoutSection(wide,{width,margin}).find(L"larger than the 275 its parent offered inside its Margin")!=std::wstring::npos,
                "the clipped explanation subtracts the margin from the offered space");
            DevToolsWindowLayout same=box;
            {
                // <Border Width="10" Margin="-20,0"/> fits; DesiredSize is floored at zero.
                DevToolsWindowLayout neg{};
                neg.haveDesired=neg.haveRender=true;
                neg.desiredW=0;neg.desiredH=10;neg.renderW=10;neg.renderH=10;
                DevToolsCardRow negMargin;negMargin.name=L"Margin";negMargin.value=L"-20,0,-20,0";
                DevToolsCardRow negWidth;negWidth.name=L"Width";negWidth.value=L"10";
                const auto negSection=BuildLayoutSection(neg,{negMargin,negWidth});
                check(negSection.find(L"LESS width")==std::wstring::npos && negSection.find(L"clipped")==std::wstring::npos,
                    "a negative margin is not reported as clipping");
                // <Border Width="400" Margin="10"/> in a 15 slot: the usable width is zero, not -5.
                DevToolsWindowLayout tiny{};
                tiny.haveDesired=tiny.haveRender=true;
                tiny.desiredW=15;tiny.desiredH=20;tiny.renderW=400;tiny.renderH=20;
                DevToolsCardRow tenMargin;tenMargin.name=L"Margin";tenMargin.value=L"10,10,10,10";
                width.value=L"400";
                const auto tinySection=BuildLayoutSection(tiny,{width,tenMargin});
                check(tinySection.find(L"larger than the 0 its parent offered inside its Margin")!=std::wstring::npos &&
                    tinySection.find(L"-5")==std::wstring::npos,
                    "a margin wider than the slot reports zero offered space, not a negative number");
            }
            check(FeedsLayoutSection(L"Margin") && FeedsLayoutSection(L"MaxWidth") &&
                FeedsLayoutSection(L"HorizontalAlignment") && !FeedsLayoutSection(L"Text"),
                "changing a property the explanation reads redraws Size & spacing");
            check(SameLayout(box,same),"an unchanged layout does not rebuild the pane");
            same.parentW=560;same.haveParentBox=true;
            check(!SameLayout(box,same),"a changed offered size rebuilds the pane");
            same=box;same.parentSpacing=L"24";
            check(!SameLayout(box,same),"a changed parent Spacing redraws Size & spacing");
            same=box;same.gridColumn=L"1";
            check(!SameLayout(box,same),"a changed Grid column redraws Size & spacing");
            check(!g_layoutBody && !ReplaceLayoutSection(same),
                "with no Layout panel on screen, a layout change falls back to rebuilding the pane");
        }
        DevToolsCardRow text;text.name=L"Text";text.type=L"String";text.value=L"Hi";text.source=L"Local";
        const auto detail=DetailRow(L"its padding",L"0,0,0,0",L"Black",L"Gray");
        check(detail.find(L"<ColumnDefinition Width=\"2*\"/>")!=std::wstring::npos &&
            detail.find(L"<ColumnDefinition Width=\"3*\"/>")!=std::wstring::npos &&
            detail.find(L"Width=\"78\"")==std::wstring::npos,
            "layout details share the available width instead of fixing the label column");
        check(detail.find(L"Text=\"its padding\"")!=std::wstring::npos &&
            detail.find(L"Text=\"0,0,0,0\"")!=std::wstring::npos &&
            detail.find(L"TextWrapping=\"Wrap\"/>")!=std::wstring::npos &&
            detail.find(L"NoWrap")==std::wstring::npos && detail.find(L"TextTrimming")==std::wstring::npos,
            "layout detail labels and values wrap without hiding their names behind ellipses");
        check(DetailGroup(L"ARRANGED BY MainPage",L"Gray").find(L"TextWrapping=\"Wrap\"")!=std::wstring::npos,
            "layout detail headings wrap when the parent name is long");
        g_detailLayoutSelected=false;
        const auto pane=BuildPaneShell();
        const auto view=pane.find(L"x:Name=\"PropViewSelector\""), filter=pane.find(L"PropFilter"),
            tabs=pane.find(L"x:Name=\"DetailViewSelector\""), properties=pane.find(L"x:Name=\"DetailPropertiesPanel\"");
        check(tabs<properties && properties<filter && filter<view && view!=std::wstring::npos,
            "details tabs precede Properties, whose filter keeps Computed | Set on its right");
        const auto filterTag=filter==std::wstring::npos ? std::wstring() : pane.substr(filter,pane.find(L"/>",filter)-filter);
        check(!filterTag.empty() && filterTag.find(L"FontSize=")==std::wstring::npos && filterTag.find(L"Grid.Column=")==std::wstring::npos &&
            pane.find(L"<SelectorBar x:Name=\"PropViewSelector\" Grid.Column=\"1\"")!=std::wstring::npos,
            "the property filter fills the left column at the normal text size, like the tree filter");
        check(pane.find(L"Text=\"PROPERTIES\"")==std::wstring::npos && pane.find(L"x:Name=\"Status\"")==std::wstring::npos &&
            pane.find(L"WinAppDevToolsBreadcrumb")==std::wstring::npos && pane.find(L"Edits apply")==std::wstring::npos,
            "the pane has no PROPERTIES caption; the title, breadcrumb and messages live in the window around it");
        check(pane.find(L"LayoutToggle\"")==std::wstring::npos && pane.find(L"x:Name=\"LayoutMore\"")==std::wstring::npos &&
            BuildLayoutSection(stretched,{}).find(L"WinAppDevToolsBoxModelDetail")!=std::wstring::npos,
            "Layout details have no nested More disclosure");
        const auto layoutPanel=pane.find(L"x:Name=\"DetailLayoutPanel\""), layoutBody=pane.find(L"x:Name=\"LayoutSectionBody\""),
            layoutEmpty=pane.find(L"x:Name=\"LayoutUnavailable\" Visibility=\"Collapsed\"");
        check(pane.find(L"<SelectorBarItem Text=\"Properties\" IsSelected=\"True\"")!=std::wstring::npos &&
            pane.find(L"<SelectorBarItem Text=\"Layout\" IsSelected=\"False\"")!=std::wstring::npos &&
            pane.find(L"DetailLayoutPanel\" Visibility=\"Collapsed\"")!=std::wstring::npos &&
            pane.find(L"DetailPropertiesPanel\" Spacing=\"10\" Visibility=\"Visible\"")!=std::wstring::npos &&
            layoutPanel<layoutBody && layoutBody<layoutEmpty && layoutEmpty<properties &&
            pane.find(L"LayoutSectionToggle")==std::wstring::npos,
            "Properties starts selected; Layout holds the diagram slot and its empty message directly, without an expander");
        g_detailLayoutSelected=true;
        const auto layoutPane=BuildPaneShell();
        check(layoutPane.find(L"<SelectorBarItem Text=\"Layout\" IsSelected=\"True\"")!=std::wstring::npos &&
            layoutPane.find(L"DetailLayoutPanel\" Visibility=\"Visible\"")!=std::wstring::npos &&
            layoutPane.find(L"DetailPropertiesPanel\" Spacing=\"10\" Visibility=\"Collapsed\"")!=std::wstring::npos,
            "a pane built while Layout is chosen starts on Layout");
        g_detailLayoutSelected=false;
        check(pane.find(L"x:Bind and resource sources not shown (why?)")!=std::wstring::npos &&
            pane.find(L"TextWrapping=\"Wrap\" Foreground=\"{ThemeResource TextFillColorSecondaryBrush}\" AutomationProperties.Name=\"x:Bind and resource sources not shown\"")==std::wstring::npos,
            "without the XAML source, one line says x:Bind and resource sources are not shown; the reason is on hover");
        check(AuthoredUnavailableReason(L"",L"noFile").find(L"A value an {x:Bind} sets appears as Local.")!=std::wstring::npos &&
            AuthoredUnavailableReason(L"",L"available").empty(),
            "the reason says an x:Bind value reads as Local");
        g_detailLayoutSelected=false;
        // A Reactor element: its component badge, the C# source with the statement, and no "authored values
        // unavailable" note, because the C# is its authored source.
        g_selReactorLabel=L"<Counter>";
        const auto csharp=BuildSourceSection(L"C:\\src\\App.cs",36,L"csharp",L"Component<Counter>(),");
        check(DetailsTitleText(L"Microsoft.UI.Xaml.Controls.Border",L"",L"Border")==L"<Counter>  \u00B7  Border",
            "a component row's details header names the component before its WinUI type");
        g_selTreeName=L"incrementButton";
        check(DetailsTitleText(L"Microsoft.UI.Xaml.Controls.Border",L"",L"Border")==L"<Counter>  \u00B7  Border #incrementButton",
            "and the C# variable it was assigned to");
        g_selTreeName.clear();
        check(csharp.find(L"AutomationProperties.Name=\"C# source\"")!=std::wstring::npos &&
            csharp.find(L"Component&lt;Counter&gt;(),")!=std::wstring::npos && csharp.find(L"Text=\"C# on disk\"")!=std::wstring::npos,
            "the properties pane shows the C# statement at the Reactor call site");
        check(AuthoredUnavailableReason(L"C:\\src\\App.cs",L"csharp").empty() && csharp.find(L"App.cs : 36")!=std::wstring::npos,
            "a C# element shows its call site and no missing-XAML note");
        check(pane.find(L"x:Name=\"ReactorSectionBody\"")!=std::wstring::npos &&
            pane.find(L"x:Name=\"ReactorSection\" Visibility=\"Collapsed\"")!=std::wstring::npos &&
            pane.find(L"x:Name=\"ReferencesSlot\"")!=std::wstring::npos && pane.find(L"x:Name=\"PendingReferences\"")!=std::wstring::npos,
            "the pane has a collapsed Reactor section and References slots that each selection fills");
        g_selReactorLabel.clear();
    }
    {
        const auto authoredPane = [] {
            return BuildSourceSection(L"", 0, L"verified", L"<TextBlock\n Text=\"Hello\"/>");
        };
        g_axmlExpanded = false;
        const auto collapsed = authoredPane();
        check(collapsed.find(L"<Expander x:Name=\"AxmlToggle\"") != std::wstring::npos &&
            collapsed.find(L"WinAppDevToolsAuthoredXamlToggle\" IsExpanded=\"False\"") != std::wstring::npos &&
            collapsed.find(L"WinAppDevToolsSourceNote") != std::wstring::npos &&
            collapsed.find(L"AxmlOne") == std::wstring::npos,
            "source XAML sits in a standard collapsed Expander with an on-disk note and no one-line preview");
        check(collapsed.find(L"IsTextSelectionEnabled=\"True\"") != std::wstring::npos &&
            collapsed.find(L"AxmlChev") == std::wstring::npos,
            "expanded authored XAML remains selectable and has no custom disclosure chevron");
        AxmlToggleSink expand;
        expand.Init(true);
        expand.Invoke(nullptr, nullptr);
        check(g_axmlExpanded &&
            authoredPane().find(L"WinAppDevToolsAuthoredXamlToggle\" IsExpanded=\"True\"") != std::wstring::npos,
            "expanded source XAML stays expanded after a property pane rebuild");
        AxmlToggleSink collapse;
        collapse.Init(false);
        collapse.Invoke(nullptr, nullptr);
        check(!g_axmlExpanded, "collapsing source XAML is remembered");
        ++g_route1Gen;
        expand.Invoke(nullptr, nullptr);
        check(!g_axmlExpanded, "an old source XAML callback cannot change the replacement pane");
    }
    {
        wchar_t temp[MAX_PATH]{}, directory[MAX_PATH]{};
        GetTempPathW(MAX_PATH, temp);
        const bool tempCreated = GetTempFileNameW(temp, L"src", 0, directory) != 0;
        if (tempCreated) DeleteFileW(directory);
        const bool directoryCreated = tempCreated && CreateDirectoryW(directory, nullptr);
        check(directoryCreated, "source recovery fixture directory is created");
        const std::wstring path = std::wstring(directory) + L"\\Main&Window.xaml";
        HANDLE file = directoryCreated ? CreateFileW(path.c_str(), GENERIC_WRITE, 0, nullptr,
            CREATE_NEW, FILE_ATTRIBUTE_NORMAL, nullptr) : INVALID_HANDLE_VALUE;
        check(file != INVALID_HANDLE_VALUE, "source recovery fixture file is created");
        if (file != INVALID_HANDLE_VALUE) CloseHandle(file);
        const DWORD required = GetEnvironmentVariableW(L"WINAPP_DEVTOOLS_SOURCE_ROOT", nullptr, 0);
        std::vector<wchar_t> savedRoot(required);
        if (required) GetEnvironmentVariableW(L"WINAPP_DEVTOOLS_SOURCE_ROOT", savedRoot.data(), required);
        SetEnvironmentVariableW(L"WINAPP_DEVTOOLS_SOURCE_ROOT", directory);
        const auto buildSourcePane = [](const std::wstring& uri) {
            return BuildSourceSection(uri, 55, L"", L"");
        };
        const auto pane = buildSourcePane(L"ms-appx:///Main&Window.xaml");
        const auto location = pane.find(L"WinAppDevToolsSource\"");
        const auto open = pane.find(L"x:Name=\"OpenSource\"");
        const auto reveal = pane.find(L"x:Name=\"RevealSource\"");
        const auto copy = pane.find(L"x:Name=\"CopySourcePath\"");
        const auto status = pane.find(L"x:Name=\"SourceStatus\"");
        check(location < open && open < reveal && reveal < copy && copy < status && status != std::wstring::npos,
            "a read-only element has Open, Show in File Explorer, Copy path and feedback beside its source location");
        check(pane.find(L"Main&amp;Window.xaml : 55") != std::wstring::npos &&
              pane.find(L"AutomationProperties.Name=\"Copy source file path\"") != std::wstring::npos &&
              pane.find(L"AutomationProperties.Name=\"Show source file in File Explorer\"") != std::wstring::npos,
            "source locations are escaped and recovery buttons have accessible names");
        check(pane.find(L"AutomationProperties.LiveSetting=\"Polite\""
                         L" AutomationProperties.AutomationId=\"WinAppDevToolsSourceStatus\"") != std::wstring::npos &&
              pane.find(L"x:Name=\"SourceStatus\" Text=\"\"") != std::wstring::npos,
            "source feedback is a nearby wrapping live region, initially empty for an available file");
        if (directoryCreated) DeleteFileW(path.c_str());
        const auto missing = buildSourcePane(L"ms-appx:///Main&Window.xaml");
        check(missing.find(L"x:Name=\"OpenSource\"") == std::wstring::npos &&
              missing.find(L"x:Name=\"RevealSource\"") == std::wstring::npos &&
              missing.find(L"x:Name=\"CopySourcePath\"") == std::wstring::npos &&
              missing.find(L"Source file unavailable.") != std::wstring::npos,
            "a missing source file explains the problem rather than offering unusable actions");
        check(buildSourcePane(L"").find(L"x:Name=\"SourceStatus\"") == std::wstring::npos,
            "an element without source information has no empty source section");
        std::wstring feedback;
        testStatus.text = L"Unrelated property feedback";
        g_statusTb = &testStatus;
        HandOffSource(L"ms-appx:///Main&Window.xaml", 55, L"",
            [&](const std::wstring& message) { feedback = message; });
        check(feedback.find(L"source file unavailable") != std::wstring::npos &&
              feedback.find(L"nothing on this machine opens") == std::wstring::npos &&
              testStatus.text == L"Unrelated property feedback",
            "a file removed after rendering reports unavailable beside the source, not a missing handler at the pane bottom");
        g_statusTb = nullptr;
        HandOffSource(L"ms-appx:///Main&Window.xaml", 55, L"Comment");
        SetEnvironmentVariableW(L"WINAPP_DEVTOOLS_SOURCE_ROOT", nullptr);
        const auto unconfigured = buildSourcePane(L"ms-appx:///Main&Window.xaml");
        check(unconfigured.find(L"No source folder is set.") != std::wstring::npos &&
              unconfigured.find(L"--source-root &lt;project folder&gt;") != std::wstring::npos &&
              unconfigured.find(L"Source file unavailable.") == std::wstring::npos &&
              unconfigured.find(L"x:Name=\"OpenSource\"") == std::wstring::npos &&
              unconfigured.find(L"x:Name=\"RevealSource\"") == std::wstring::npos &&
              unconfigured.find(L"x:Name=\"CopySourcePath\"") == std::wstring::npos,
            "an unset source root gives an escaped configuration hint instead of claiming the file is missing");
        HandOffSource(L"ms-appx:///Main&Window.xaml", 55, L"",
            [&](const std::wstring& message) { feedback = message; });
        check(feedback == kSourceRootMissing,
            "an existing source action reports the configuration hint if the source root is removed");
        SetEnvironmentVariableW(L"WINAPP_DEVTOOLS_SOURCE_ROOT", required ? savedRoot.data() : nullptr);
        if (directoryCreated) RemoveDirectoryW(directory);
    }
    check(!ColorPickerApplies(true,L"#FF102030",L"#FF000000") && ColorPickerApplies(false,L"#FF102030",L"#FF000000") &&
        !ColorPickerApplies(false,L"#ff000000",L"#FF000000"),
        "Esc on the color picker cancels; closing it any other way applies a changed color");
    {
        // A picker opened on one element closes after the selection moved; its row may now show another property.
        const InstanceHandle savedSel = g_selWire;
        g_selWire = 500;
        TestElement hexBox;
        LostFocusSink pickerCommit; pickerCommit.Init(500, L"Background", L"Brush", L"#FF000000", &hexBox);
        check(ColorPickerTargetLive(pickerCommit), "a picker closing on the same element applies its color");
        pickerCommit.Detach();
        g_selWire = 501;
        check(!ColorPickerTargetLive(pickerCommit),
            "a picker closing after the selection moved leaves the reused hex box alone");
        g_selWire = savedSel;
    }
    {
        // The selected element is live: a change the app makes updates only the rows that differ, an edit in
        // progress is not replaced, and a change to an open row or a property the pane does not list rebuilds it.
        using namespace DevToolsLiveRows;
        DevToolsCardRow opacity; opacity.name=L"Opacity"; opacity.value=L"1"; opacity.authored=L"1";
        DevToolsCardRow text; text.name=L"Text"; text.value=L"Start";
        const std::vector<DevToolsCardRow> shown{opacity,text};
        DevToolsCardRow changedOpacity; changedOpacity.name=L"Opacity"; changedOpacity.value=L"0.5";
        const std::vector<DevToolsCardRow> fresh{changedOpacity};
        const auto none=[](const std::wstring&){return false;};
        const auto update=Decide(shown,fresh,false,none);
        check(update.action==Action::UpdateRows && update.changed==std::vector<std::pair<size_t,size_t>>{{0,0}},
            "an app-side change updates only the row that changed, from a read of just that property");
        DevToolsCardRow sameOpacity=changedOpacity; sameOpacity.value=L"1";
        check(Decide(shown,std::vector<DevToolsCardRow>{sameOpacity},false,none).action==Action::None,
            "an unchanged value (our own write echoed back) changes nothing");
        check(Decide(shown,fresh,true,none).action==Action::Defer, "an edit in progress is not replaced; the update waits");
        check(Decide(shown,fresh,false,[](const std::wstring& p){return p==L"Opacity";}).action==Action::Rebuild,
            "a change to an open row rebuilds the pane, which keeps scroll, filter and expansion");
        DevToolsCardRow tag; tag.name=L"Tag"; tag.value=L"x";
        check(Decide(shown,std::vector<DevToolsCardRow>{tag},false,none).action==Action::Rebuild,
            "a property the pane does not list yet rebuilds it");
        DevToolsCardRow resource = opacity;
        resource.source = kDevToolsReadLiveEditSource;
        resource.liveResourceKind = L"themeResource"; resource.liveResourceKey = L"First";
        DevToolsCardRow reassigned = resource; reassigned.liveResourceKey = L"Second";
        check(Decide({resource},{reassigned},false,none).action==Action::Rebuild,
            "a different resource key rebuilds the label even when its resolved value is unchanged");
        check(Decide({resource},{reassigned},true,none).action==Action::Defer,
            "a CLI resource change does not discard an inspector draft");
        check(g_live.tokens.empty() && g_live.wire==0, "no property callbacks are held when nothing is followed");
        // The tree caption is read once per row; a live change reads it again (it stayed "Start focusing").
        static std::wstring appContent;
        g_ctx.previewFn = [](std::vector<DevToolsWindowNode>& nodes, const std::vector<size_t>& indices) {
            for (size_t i : indices) { if (nodes[i].previewRead) continue; nodes[i].previewRead = true; nodes[i].preview = appContent; }
        };
        g_allTreeNodes.assign(1, DevToolsWindowNode{});
        appContent = L"Start focusing";
        g_ctx.previewFn(g_allTreeNodes, {0});
        appContent = L"Pause focus";
        std::wstring before;
        check(RereadTreeCaption(0, &before) && before == L"Start focusing" && g_allTreeNodes[0].preview == L"Pause focus",
            "a live change rereads the selected row's tree caption");
        check(!RereadTreeCaption(0, &before), "an unchanged caption is left alone");
        g_ctx.previewFn = [](std::vector<DevToolsWindowNode>& nodes, const std::vector<size_t>& indices) {
            for (size_t i : indices) { nodes[i].previewRead = true; nodes[i].searchText = L"New accessible label"; }
        };
        check(RereadTreeCaption(0, &before) && before == L"Pause focus",
            "changed supplemental search text is refreshed even when the visible preview stays the same");
        check(!RereadTreeCaption(0, &before), "unchanged supplemental search text is left alone");
        g_ctx.previewFn = nullptr; g_allTreeNodes.clear();
    }
    {
        const InstanceHandle previousSelection = g_selWire;
        g_selWire = 500;
        DevToolsCardRow row;
        row.name = L"Foreground"; row.type = L"Brush"; row.value = L"#FF112233";
        row.authoredKind = L"themeResource"; row.authoredKey = L"FromXaml";
        row.source = kDevToolsReadLiveEditSource;
        row.liveResourceKind = L"staticResource"; row.liveResourceKey = L"FromCli";
        NoteSessionAssign(row.name, DevToolsKind::Theme, L"{ThemeResource FromInspector}");
        NoteLinkLost(row.name);
        check(CurrentKindOf(row,row.name)==DevToolsKind::Static &&
              ResourceEditorSeed(row,row.name,DevToolsKind::Static)==L"FromCli",
            "the editor uses a CLI assignment rather than stale inspector state or source XAML");
        {
            DevToolsCardRow devToolsBound;
            devToolsBound.name = L"Text"; devToolsBound.source = kDevToolsReadLiveEditSource;
            devToolsBound.valueState = L"null"; devToolsBound.isBinding = true;
            check(CurrentKindOf(devToolsBound, devToolsBound.name) == DevToolsKind::Binding,
                "an undescribed DevTools-installed binding resolving to null still classifies as Binding in the inspector");
        }
        check(RowShownValue(row)==L"#FF112233 [DevTools StaticResource FromCli]" &&
              RowAccessibleName(row,row.name).find(L"StaticResource FromCli")!=std::wstring::npos,
            "the visible and accessible inspector value labels name the same resource as the CLI");
        g_propRows = {row};
        EditRecord original;
        check(OriginalFor(row.name,row.value,original) && original.kind==DevToolsOriginal::Resource &&
              original.key==L"FromCli" && !original.theme,
            "an inspector edit remembers the CLI resource, not its resolved color, for Restore");
        EditRecord edit = original;
        edit.needsBaseline = false; edit.baseline = row.value;
        edit.baselineResourceKind = row.liveResourceKind; edit.baselineResourceKey = row.liveResourceKey;
        edit.baselineTheme = 1;
        g_editRecords = {edit};
        DevToolsCardRow newer = row; newer.liveResourceKey = L"NewerCliKey";
        ReconcileEditRecordsAt(500,{newer},2);
        check(!DirtyFind(row.name) && AppChanged(500,row.name),
            "a CLI reassignment to an equal color drops stale Restore, including during a theme switch");
        check(OriginalFor(row.name,row.value,original) && original.kind==DevToolsOriginal::Resource &&
              original.key==L"NewerCliKey",
            "the next inspector edit restores the latest CLI resource");
        g_editRecords.clear(); g_appChanged.clear();
        newer.liveResourceKind = L"themeResource";
        edit.baselineResourceKind = newer.liveResourceKind; edit.baselineResourceKey = newer.liveResourceKey;
        edit.baselineTheme = 1;
        g_editRecords = {edit}; newer.value = L"#FF445566";
        ReconcileEditRecordsAt(500,{newer},2);
        check(DirtyFind(row.name) && DirtyFind(row.name)->baseline==newer.value,
            "a theme switch keeps Restore when the assigned resource kind and key have not changed");
        newer.value=L"#FFFFA500";
        ReconcileEditRecordsAt(500,{newer},2);
        check(DirtyFind(row.name) && DirtyFind(row.name)->baseline==newer.value && !AppChanged(500,row.name),
            "mutating the same confirmed resource brush keeps Restore and refreshes its color baseline");
        NoteSessionAssign(row.name,DevToolsKind::Theme,L"{ThemeResource NewerCliKey}");
        DevToolsCardRow appRow=newer;
        appRow.source=L"Local"; appRow.value=L"#FFFF0000";
        appRow.liveResourceKind.clear(); appRow.liveResourceKey.clear();
        ReconcileEditRecordsAt(500,{appRow},2);
        check(!SessionAssignFind(row.name) && CurrentKindOf(appRow,row.name)==DevToolsKind::Literal &&
              ResourceEditorSeed(appRow,row.name,DevToolsKind::Theme).empty(),
            "an app replacement retires the inspector session key and its resource editor seed");
        g_editRecords.clear(); g_appChanged.clear();
        NoteSessionAssign(row.name,DevToolsKind::Theme,L"{ThemeResource NewerCliKey}");
        ReconcileEditRecordsAt(500,{appRow},2);
        check(!SessionAssignFind(row.name) && CurrentKindOf(appRow,row.name)==DevToolsKind::Literal &&
              OriginalFor(row.name,appRow.value,original) && original.kind==DevToolsOriginal::Value &&
              original.original==appRow.value,
            "an app replacement after Restore retires the session key even without an edit record");
        row.liveResourceKind.clear(); row.liveResourceKey.clear();
        check(CurrentKindOf(row,row.name)==DevToolsKind::Literal &&
              ResourceEditorSeed(row,row.name,DevToolsKind::Theme).empty() && RowShownValue(row)==row.value,
            "a CLI literal write removes the resource editor seed despite stale inspector history");
        DevToolsCardRow cached = newer;
        OverlayLiveValues(cached,row);
        check(cached.liveResourceKind.empty() && cached.liveResourceKey.empty(),
            "a value refresh clears resource metadata after a literal replaces the resource");
        g_ctx.resolveFn = nullptr;
        g_editRecords.clear(); g_appChanged.clear(); g_sessionAssign.clear(); g_linkLost.clear(); g_propRows.clear();
        g_selWire = previousSelection;
    }
    {
        // A live caption change rewrites a Reactor row's preview runs and keeps its Reactor identity: the call-site
        // run after the preview is not overwritten, and the accessible name and filter still read as Reactor.
        DevToolsWindowNode reactor{};
        reactor.type = L"Microsoft.UI.Xaml.Controls.Button";
        reactor.name = L"incrementButton";
        reactor.reactorLabel = L"<Counter>";
        reactor.reactorSource = L"key=inc  App.cs:74";
        DevToolsWindowNode xaml = reactor;
        xaml.reactorLabel.clear();
        xaml.reactorSource.clear();
        check(TreeRowIdentity(reactor) == L"<Counter> #incrementButton key=inc  App.cs:74",
              "a Reactor row is named by its component and call site");
        check(TreeRowIdentity(xaml) == L"Button #incrementButton", "a XAML row is named by its type");
        const auto search = TreeRowSearchText(reactor, L"Count: 3");
        check(search.find(L"Count: 3") != std::wstring::npos && search.find(L"<Counter>") != std::wstring::npos &&
              search.find(L"App.cs:74") != std::wstring::npos, "the filter still finds a Reactor row by component and call site");
    }
    {
        // A pick that opens the inspector selects its row before the tree's first layout. That reveal must wait for
        // the tree to get a size rather than be dropped.
        TestElement scroll, rowElement;
        g_treeScrollUi = &scroll;
        winrt::copy_from_abi(g_treeScroller, &scroll);
        g_treeRows.assign(117, nullptr); g_treeVisible.assign(117, 1);
        g_treeRows[116] = &rowElement;
        g_nodeIdxByWire = {{8120172924ull, 116}};
        g_selectedWire = 8120172924ull;
        testViewport = 0.0;
        BringRowIntoView(116);
        check(g_pendingRevealWire == 8120172924ull, "a reveal before the tree's first layout waits instead of being dropped");
        RevealPendingRow();
        check(g_pendingRevealWire == 8120172924ull, "it keeps waiting while the tree still has no viewport");
        testViewport = 752.0;
        g_treeRows[116] = nullptr;   // the reveal itself needs live XAML; reaching it is what is checked here
        RevealPendingRow();
        check(g_pendingRevealWire == 0, "the tree's first size makes the waiting reveal");
        g_treeRows[116] = &rowElement; testViewport = 0.0;
        BringRowIntoView(116);
        g_selectedWire = 42; testViewport = 752.0;
        RevealPendingRow();
        check(g_pendingRevealWire == 0, "a selection that changed while waiting is not revealed");
        g_treeScroller = nullptr;
        g_treeScrollUi = nullptr; g_treeRows.clear(); g_treeVisible.clear(); g_nodeIdxByWire.clear(); g_selectedWire = 0;
    }
    {
        // VStack(resetButton, addButton) loses resetButton: Reactor removes the second control, which showed addButton, and
        // shows addButton in the first one. The names are read after the control is gone.
        TestElement rowElement;
        const auto id = [](const wchar_t* name) { return L"1" + DevToolsTreeLayout::IdentityStep(L"Button", name, false, 1); };
        const auto rows = [](std::vector<std::pair<InstanceHandle, std::wstring>> shown) {
            std::vector<DevToolsWindowNode> nodes(shown.size());
            for (size_t i = 0; i < shown.size(); ++i) { nodes[i].handle = shown[i].first; nodes[i].reactorId = shown[i].second; }
            return nodes;
        };
        const auto refresh = [&](std::vector<DevToolsWindowNode> now) {
            const auto before = std::exchange(g_allTreeNodes, std::move(now));
            return FollowSelectedElement(before);
        };
        std::vector<std::pair<InstanceHandle, InstanceHandle>> moves;
        g_selectionMovedFn = [&](InstanceHandle from, InstanceHandle to) { moves.emplace_back(from, to); };
        g_ctx.wireLiveFn = [](InstanceHandle wire) { return wire != 11; };
        g_treeRows = { &rowElement }; g_treeVisible = { 1 }; g_treeCollapsed = { 0 }; g_treeDepth = { 0 };
        g_nodeIdxByWire = { { 10, 0 } };
        g_nodeSinks.clear(); g_nodeSinks.push_back(std::make_unique<NodeClickSink>());
        const auto remove = [&](const std::wstring& element) {
            moves.clear(); g_removedSelection = {}; g_commentDrafts.clear();
            g_allTreeNodes = rows({ { 10, id(L"#reset") }, { 11, element } });
            g_selWire = g_selectedWire = 11;
            g_commentDrafts[11] = { L"unsaved", element };
            OnAppTreeChanged();
            return !g_selWire && !g_selectedWire;
        };

        check(remove(id(L"#add")) && !refresh(rows({ { 10, id(L"#reset") } })) && !g_selectedWire && moves.empty(),
            "a removed control clears the selection until the names are read again");
        check(refresh(rows({ { 10, id(L"#add") } })) && g_selectedWire == 10 &&
              moves == std::vector<std::pair<InstanceHandle, InstanceHandle>>{ { 11, 10 } },
            "then the selection moves to the control that shows its element now, and clients hear of it");
        check(g_commentDrafts.size() == 1 && g_commentDrafts[10].text == L"unsaved", "its unsaved comment goes along");

        bool readSince = false;
        g_namesSinceFn = [&] { return [&] { return readSince; }; };
        remove(id(L"#add"));
        NamesRead().EndWaits();
        check(refresh(rows({ { 10, id(L"#add") } })) && g_selectedWire == 10,
            "names read before the removal do not end the wait for the ones read after it");
        readSince = true;

        remove(id(L"#add"));
        g_pendingKind.emplace_back(L"Width", DevToolsKind{}); // CanRereadSelection refuses, as with focus in the notice's comment
        check(refresh(rows({ { 10, id(L"#add") } })) && g_selectedWire == 10,
            "with nothing selected there is no edit that keeps the selection from moving");
        g_pendingKind.clear();

        remove(id(L"#add"));
        DevToolsWindow_NotePick(0, true);
        check(!refresh(rows({ { 10, id(L"#add") } })) && !g_selectedWire && moves.empty(),
            "a client that clears the selection meanwhile is not overruled");

        remove(id(L"#add"));
        check(!refresh(rows({ { 10, id(L"#reset") } })), "an element that is gone is not replaced by another one");
        NamesRead().EndWaits();
        check(!refresh(rows({ { 10, id(L"#add") } })) && !g_selectedWire && g_commentDrafts[10].text == L"unsaved",
            "one that comes back later gets its unsaved comment, not the selection");

        remove(id(L"#add"));
        g_selWire = g_selectedWire = 12;
        check(!refresh(rows({ { 10, id(L"#add") }, { 12, id(L"#other") } })) && g_selectedWire == 12 && moves.empty() &&
              g_commentDrafts[10].text == L"unsaved",
            "a selection made while waiting wins, and the unsaved comment still finds its element");

        remove(id(L""));
        check(!g_removedSelection.wire && g_commentDrafts.empty() && !refresh(rows({ { 10, id(L"") } })),
            "an element known only by its place is not followed: another one can be there now");
        g_pickedWire = 11;
        remove(id(L"#add"));
        check(!g_removedSelection.wire, "nor is a pick whose row could still name another element");

        readSince = false;
        g_allTreeNodes = rows({ { 10, id(L"#reset") }, { 11, id(L"#add") } });
        g_nodeIdxByWire = { { 10, 0 }, { 11, 0 } };
        g_selWire = g_selectedWire = 11;
        DevToolsWindow_NotePick(11, false);
        NamesRead().EndWaits();
        check(!refresh(rows({ { 10, id(L"#add") }, { 11, id(L"#reset") } })) && g_selectedWire == 11,
            "a refresh with names from before a pick does not end its protection");
        readSince = true;
        NamesRead().EndWaits();
        check(!g_pickedWire,
            "names read after the pick do");
        g_pickedNamesRead = nullptr; g_namesSinceFn = nullptr;

        g_pickedWire = 0; g_selWire = g_selectedWire = g_pendingRevealWire = 0;
        g_selectionMovedFn = nullptr; g_ctx.wireLiveFn = nullptr; g_commentDrafts.clear(); g_allTreeNodes.clear();
        g_nodeSinks.clear(); g_nodeIdxByWire.clear(); g_treeRows.clear(); g_treeVisible.clear(); g_treeCollapsed.clear(); g_treeDepth.clear();
    }
    {
        // A resolve writer finishes after the user can reopen Edit or the header's Comment box.
        // Exercise the same editor state transition the completion callback uses.
        for (const int result : {0, 0x57410001, 1, 0x57410002}) {
            for (const bool editing : {false, true}) {
                CommentBoxSaved saved;
                saved.id = L"resolve-card"; saved.text = L"saved comment";
                saved.resolving = true; saved.editing = editing;
                std::wstring draft = editing ? L"new draft while resolving" : saved.text;
                const bool closeEditor = saved.FinishResolve(result);
                if (closeEditor) draft.clear(); // The comment box clears its text only when this returns true.
                const bool success = result == 0 || result == 0x57410001;
                check(!saved.resolving, "resolve completion permits the next save or retry");
                check(saved.id == (success ? L"" : L"resolve-card"),
                    "only confirmed resolution removes the ID used by the next save");
                check(editing ? draft == L"new draft while resolving" : closeEditor == success,
                    "resolve completion retains an opened editor and its newer draft");
            }
        }
        std::function<void(int)> acknowledge;
        g_commentResolveFn = [&](const wchar_t*, std::function<void(int)> completed) {
            acknowledge = std::move(completed); return true;
        };
        int calls = 0, outcome = -1;
        ResolveCommentById(L"resolve-card", [&](int result) { ++calls; outcome = result; });
        check(calls == 0, "resolution never claims success before the writer answers");
        acknowledge(0);
        acknowledge(1);
        check(calls == 1 && outcome == 0, "a resolve completion is delivered only once");
        g_commentResolveFn = [](const wchar_t*, std::function<void(int)>) { return false; };
        ResolveCommentById(L"resolve-card", [&](int result) { ++calls; outcome = result; });
        check(calls == 2 && outcome == 1, "failed start releases the card's pending resolution");
        g_commentResolveFn = [](const wchar_t*, std::function<void(int)> completed) {
            completed(1); return false;
        };
        ResolveCommentById(L"resolve-card", [&](int result) { ++calls; outcome = result; });
        check(calls == 3 && outcome == 1, "synchronous launch failure is not delivered twice");
        g_commentResolveFn = nullptr;
    }
    {
        for (const int result : {0, 0x57410001, 1, 0x57410002}) {
            for (const bool editing : {false, true}) {
                auto saved = std::make_shared<CommentBoxSaved>();
                saved->id = L"resolve-from-list"; saved->text = L"saved comment";
                g_commentBoxSaved = saved;
                unsigned hidden = 0;
                g_presentCommentBox = [&](bool showEditor) { if (!showEditor) ++hidden; };
                std::function<void(int)> acknowledge;
                g_commentResolveFn = [&](const wchar_t*, std::function<void(int)> completed) {
                    acknowledge = std::move(completed); return true;
                };
                DevToolsWindowComment comment; comment.id = saved->id;
                g_commentRows = {comment};
                CommentResolveSink sink; sink.Init(0);
                sink.Invoke(nullptr, nullptr);
                check(saved->resolving && saved->id == comment.id && hidden == 0,
                    "resolving from the list blocks a card save without claiming success before acknowledgement");
                saved->editing = editing;
                acknowledge(result);
                acknowledge(result);
                const bool success = result == 0 || result == 0x57410001;
                check(!saved->resolving && saved->id == (success ? L"" : comment.id) &&
                      saved->text == (success ? L"" : L"saved comment"),
                    "list resolution clears the card identity on confirmed success only, so an edit cannot reopen that ID");
                check(hidden == (success && !editing ? 1u : 0u) && saved->editing == editing,
                    "list resolution hides the saved card once, but leaves an editor opened during resolution intact");
            }
        }
        auto saved = std::make_shared<CommentBoxSaved>();
        saved->id = L"resolve-from-list"; saved->text = L"saved comment";
        g_commentBoxSaved = saved;
        unsigned hidden = 0;
        g_presentCommentBox = [&](bool) { ++hidden; };
        g_commentResolveFn = [](const wchar_t*, std::function<void(int)>) { return false; };
        ResolveCommentById(saved->id);
        check(!saved->resolving && saved->id == L"resolve-from-list" && hidden == 0,
            "a list resolution that cannot start leaves the card editable for retry");
        std::function<void(int)> acknowledge;
        g_commentResolveFn = [&](const wchar_t*, std::function<void(int)> completed) {
            acknowledge = std::move(completed); return true;
        };
        ResolveCommentById(saved->id);
        auto other = std::make_shared<CommentBoxSaved>();
        other->id = L"other-comment"; other->text = L"another element's draft"; other->editing = true;
        g_commentBoxSaved = other;
        acknowledge(0);
        check(other->id == L"other-comment" && other->text == L"another element's draft" &&
              other->editing && hidden == 0,
            "switching elements before list resolution completes leaves the new card and draft untouched");
        g_commentBoxSaved.reset();
        g_presentCommentBox = nullptr;
        g_commentResolveFn = nullptr;
        g_commentRows.clear();
    }
    {
        // The inspector's comment box starts from the element's existing comment, found as the Comments pane finds it.
        DevToolsWindowComment todays; todays.id = L"cmt_a0dbf8f331a8"; todays.text = L"hello\rThis is a new comment";
        todays.status = L"open"; todays.anchor = L"source:today";
        DevToolsWindowComment other = todays; other.id = L"cmt_other"; other.anchor = L"source:other";
        DevToolsWindowComment resolved = todays; resolved.id = L"cmt_done"; resolved.status = L"resolved"; resolved.anchor = L"source:done";
        g_commentsFn = [&](std::vector<DevToolsWindowComment>* out) { *out = { other, resolved, todays }; return true; };
        g_anchorWireFn = [](const wchar_t* anchor) -> InstanceHandle {
            const std::wstring a(anchor);
            return a == L"source:today" ? 246 : a == L"source:other" ? 223 : a == L"source:done" ? 300 : 0;
        };
        DevToolsWindowComment found;
        check(SelectedElementComment(246, &found) && found.id == L"cmt_a0dbf8f331a8" && found.text == todays.text,
            "the inspector finds the selected element's existing comment");
        check(!SelectedElementComment(300, &found), "a resolved comment does not refill the inspector's box");
        check(!SelectedElementComment(999, &found), "an element without a comment starts with an empty box");
        const auto savedSelection = g_selectedWire;
        const auto savedIndices = g_nodeIdxByWire;
        auto savedSinks = std::move(g_nodeSinks);
        auto* savedStatus = g_statusTb;
        g_statusTb = &testStatus;
        g_selectedWire = 246;
        g_nodeIdxByWire[246] = 0;
        g_nodeSinks.resize(1);
        auto unavailable = todays;
        unavailable.id = L"unavailable"; unavailable.anchor = L"source:missing";
        g_commentRows = { todays, unavailable };
        GoToComment(1);
        check(testStatus.text.find(L"isn't on this screen") != std::wstring::npos,
            "an unavailable comment explains why its element cannot be selected");
        GoToComment(0);
        check(testStatus.text.empty() && g_selectedWire == 246 && g_selectedCommentId == todays.id,
            "reselecting the already-selected live comment clears the previous unavailable-element error");
        g_selectedWire = savedSelection;
        g_nodeIdxByWire = savedIndices;
        g_nodeSinks = std::move(savedSinks);
        g_statusTb = savedStatus;
        g_commentRows.clear();
        g_selectedCommentId.clear();
        g_commentsFn = nullptr; g_anchorWireFn = nullptr;
    }
    {
        // Edit records: Restore puts back what the property was before the session's first edit, on that element,
        // after the user has looked at other elements, and not after the app changed the value since.
        static std::map<InstanceHandle,std::wstring> live;
        static std::wstring liveSource = L"Local";
        static unsigned clears = 0, edits = 0;
        live = {{500,L"Hello"},{501,L"Other"}};
        DevToolsCardRow text; text.name=L"Text"; text.type=L"String"; text.valueType=L"Windows.Foundation.String";
        text.value=L"Hello"; text.source=L"Local"; text.authoredKind=L"literal"; text.authored=L"Hello";
        g_ctx.writeFn=[](InstanceHandle wire,const std::wstring&,const std::wstring&,const std::wstring& value,bool,std::wstring*){
            ++edits; live[wire]=value; liveSource=L"Local"; return DevToolsWriteOutcome::Ok;
        };
        g_ctx.clearFn=[](InstanceHandle wire,const std::wstring&){ ++clears; live[wire]=L""; liveSource=L"Default"; return true; };
        g_ctx.rowsFn=[text](InstanceHandle wire,std::wstring&,std::wstring&,std::vector<DevToolsCardRow>& rows,std::wstring&,std::wstring&) {
            auto fresh=text; fresh.value=live[wire]; fresh.source=liveSource; rows={fresh}; return true;
        };
        g_valuesFn=[](InstanceHandle wire,const std::vector<std::wstring>&,std::vector<DevToolsCardRow>* rows) {
            DevToolsCardRow fresh; fresh.name=L"Text"; fresh.type=L"String"; fresh.value=live[wire]; fresh.source=liveSource;
            rows->push_back(fresh); return true;
        };
        g_statusTb=&testStatus; g_editRecords.clear(); g_appChanged.clear();
        g_linkedRows.clear(); g_linkLost.clear(); g_bindingLost.clear(); g_sessionAssign.clear();
        g_pendingWrites.clear(); g_pendingKind.clear();
        g_selWire=g_dirtyNode=500; g_propRows={text};

        check(ApplyLiteralValue(L"Text",L"String",L"Hello",L"Edited",false) && live[500]==L"Edited",
            "an edit writes to the selected element");
        const EditRecord* rec=DirtyFind(L"Text");
        check(rec && rec->kind==DevToolsOriginal::Value && rec->original==L"Hello", "the first edit records the original value");
        ApplyLiteralValue(L"Text",L"String",L"Edited",L"Again",false);
        check(DirtyFind(L"Text") && DirtyFind(L"Text")->original==L"Hello", "a second edit keeps the first original");

        g_selWire=g_dirtyNode=501;
        check(!DirtyFind(L"Text") && RecordFind(500,L"Text"), "an edit record belongs to its element, not the selection");
        g_selWire=g_dirtyNode=500; g_propRows={text}; g_propRows[0].value=L"Again";
        check(DirtyFind(L"Text") != nullptr, "coming back to an edited element still offers Restore");

        RestoreRowValue(500,L"Text",L"String");
        check(live[500]==L"Hello" && !DirtyFind(L"Text") && testStatus.text.find(L"Restored Text")!=std::wstring::npos,
            "Restore writes the original back and clears the record");

        g_propRows={text};
        ClearRowValue(500,L"Text");
        check(clears==1 && DirtyFind(L"Text") && DirtyFind(L"Text")->original==L"Hello", "Clear is recorded as an edit");
        g_propRows={text}; g_propRows[0].value=L""; g_propRows[0].source=L"Default";
        ApplyLiteralValue(L"Text",L"String",L"",L"New",false);
        RestoreRowValue(500,L"Text",L"String");
        check(live[500]==L"Hello" && !DirtyFind(L"Text"), "Clear, then an edit, then Restore puts the original back");

        // A value from a style is not set on the element: Restore clears the property instead of pinning the value.
        DevToolsCardRow styled=text; styled.source=L"Style"; styled.authoredKind.clear(); styled.authored.clear();
        styled.value=L"FromStyle"; live[500]=L"FromStyle"; liveSource=L"Style";
        g_propRows={styled};
        ApplyLiteralValue(L"Text",L"String",L"FromStyle",L"Mine",false);
        check(DirtyFind(L"Text") && DirtyFind(L"Text")->kind==DevToolsOriginal::Unset, "a style-supplied original is recorded as not set");
        const unsigned clearsBefore=clears, editsBefore=edits;
        RestoreRowValue(500,L"Text",L"String");
        check(clears==clearsBefore+1 && edits==editsBefore && !DirtyFind(L"Text"),
            "restoring a not-set original clears the property rather than writing its old value");

        // The app changes the value after the edit: Restore would undo the app's change, so the record is dropped.
        g_propRows={text}; live[500]=L"Hello"; liveSource=L"Local";
        ApplyLiteralValue(L"Text",L"String",L"Hello",L"Edited",false);
        std::vector<DevToolsCardRow> now{text}; now[0].value=L"Edited";
        ReconcileEditRecords(500,now);
        check(DirtyFind(L"Text") != nullptr, "re-reading our own write keeps the record");
        now[0].value=L"FromApp"; live[500]=L"FromApp";
        ReconcileEditRecords(500,now);
        check(!DirtyFind(L"Text") && AppChanged(500,L"Text"), "an app change since the edit drops Restore and says why");
        // The editor still holds "Edited" from before the app's change; the app's value is the real original.
        ApplyLiteralValue(L"Text",L"String",L"Edited",L"Edited2",false);
        check(DirtyFind(L"Text") && DirtyFind(L"Text")->original==L"FromApp" && !AppChanged(500,L"Text"),
            "a new edit after an app change records the app's value as the original");

        // Every DevTools write first reads the edited properties, so an app change can't hide in the next baseline.
        check(!DirtyFind(L"Text")->needsBaseline && DirtyFind(L"Text")->baseline==L"Edited2",
            "the value read right after a write becomes the baseline");
        live[500]=L"AppAgain";
        const auto writeAll=g_ctx.writeFn;
        g_ctx.writeFn=[](InstanceHandle,const std::wstring&,const std::wstring&,const std::wstring&,bool,std::wstring*){
            return DevToolsWriteOutcome::Ok;
        };
        CommitWrite(500,L"Other",L"String",L"x",false);
        check(!DirtyFind(L"Text") && AppChangedFind(500,L"Text") && AppChangedFind(500,L"Text")->value==L"AppAgain",
            "an app change before another write drops Restore instead of becoming the new baseline");
        g_ctx.writeFn=writeAll;

        // A theme switch changes theme-following values without the app: take a new baseline, keep Restore.
        g_editRecords.clear(); g_appChanged.clear();
        EditRecord themed; themed.wire=500; themed.prop=L"Text"; themed.original=L"Hello";
        themed.baseline=L"Light"; themed.needsBaseline=false; themed.baselineTheme=1;
        g_editRecords.push_back(themed);
        DevToolsCardRow themeRow=text; themeRow.authoredKind=L"themeResource"; themeRow.authoredKey=L"Greeting";
        std::vector<DevToolsCardRow> dark{themeRow}; dark[0].value=L"Dark";
        ReconcileEditRecordsAt(500,dark,2);
        check(DirtyFind(L"Text") && DirtyFind(L"Text")->baseline==L"Dark" && !AppChanged(500,L"Text"),
            "a theme switch keeps Restore");
        dark[0].value=L"FromApp";
        ReconcileEditRecordsAt(500,dark,2);
        check(!DirtyFind(L"Text") && AppChanged(500,L"Text"), "an app change in the same theme still drops Restore");
        // A literal set on the element looks the same in every theme, so a change during a theme switch is the app's.
        g_editRecords.clear(); g_appChanged.clear();
        g_editRecords.push_back(themed);
        std::vector<DevToolsCardRow> literalDark{text}; literalDark[0].value=L"FromApp";
        ReconcileEditRecordsAt(500,literalDark,2);
        check(!DirtyFind(L"Text") && AppChanged(500,L"Text"), "an app change to a literal during a theme switch still drops Restore");
        g_editRecords.push_back(themed);
        literalDark[0].value=L"Light";
        ReconcileEditRecordsAt(500,literalDark,2);
        check(DirtyFind(L"Text") && DirtyFind(L"Text")->baselineTheme==2, "an unchanged literal keeps Restore across a theme switch");
        g_editRecords.clear(); g_appChanged.clear();
        // A {ThemeResource} that DevTools assigned still follows the theme after the selection moves away and back.
        live[500]=L"Hello"; liveSource=L"Local"; g_propRows={text};
        g_ctx.resolveFn=[](InstanceHandle wire,const std::wstring&,const std::wstring&,bool){ live[wire]=L"LightBrush"; return S_OK; };
        std::wstring resolveError;
        check(ApplyResourceKey(L"Text",L"Accent",/*asTheme*/ true,L"Hello",resolveError) && DirtyFind(L"Text") &&
              DirtyFind(L"Text")->themeAssigned, "assigning a ThemeResource marks its record as following the theme");
        g_ctx.resolveFn=nullptr;
        if (EditRecord* r=DirtyFind(L"Text")) r->baselineTheme=1;
        g_sessionAssign.clear();
        std::vector<DevToolsCardRow> darkBrush{text}; darkBrush[0].value=L"DarkBrush";
        ReconcileEditRecordsAt(500,darkBrush,2);
        check(DirtyFind(L"Text") && !AppChanged(500,L"Text"),
            "a theme switch after reselecting keeps Restore for a ThemeResource DevTools assigned");
        ApplyLiteralValue(L"Text",L"String",L"DarkBrush",L"Mine",false);
        check(DirtyFind(L"Text") && !DirtyFind(L"Text")->themeAssigned, "typing a literal over it stops following the theme");
        g_editRecords.clear(); g_appChanged.clear(); g_sessionAssign.clear(); live[500]=L"Hello";

        const auto readRows = g_ctx.rowsFn;
        const auto readValues = g_valuesFn;
        static DevToolsCardRow resourceDraft;
        resourceDraft = text;
        resourceDraft.source = kDevToolsReadLiveEditSource;
        resourceDraft.liveResourceKind = L"staticResource";
        resourceDraft.liveResourceKey = L"A";
        g_propRows = {resourceDraft};
        static std::wstring currentKey;
        currentKey = L"C";
        g_ctx.rowsFn = [&](InstanceHandle, std::wstring&, std::wstring&, std::vector<DevToolsCardRow>& rows,
                           std::wstring&, std::wstring&) {
            auto fresh = resourceDraft; fresh.liveResourceKey = currentKey;
            rows = {fresh}; return true;
        };
        g_valuesFn = [](InstanceHandle, const std::vector<std::wstring>&, std::vector<DevToolsCardRow>* rows) {
            auto fresh = resourceDraft; fresh.liveResourceKey = currentKey;
            *rows = {fresh}; return true;
        };
        g_ctx.resolveFn = [&](InstanceHandle, const std::wstring&, const std::wstring& key, bool) {
            currentKey = key; return S_OK;
        };
        check(ApplyResourceKey(L"Text", L"B", false, L"Hello", resolveError) &&
              DirtyFind(L"Text") && DirtyFind(L"Text")->key == L"C" &&
              g_propRows[0].liveResourceKey == L"A",
            "a first inspector draft captures the newer CLI resource without replacing the draft's row");
        RestoreRowValue(500, L"Text", L"String");
        check(currentKey == L"C" && !DirtyFind(L"Text"),
            "Restore after applying an inspector draft puts back the latest CLI resource, not its stale seed");
        g_ctx.rowsFn = [](InstanceHandle, std::wstring&, std::wstring&, std::vector<DevToolsCardRow>&,
                          std::wstring&, std::wstring&) { return false; };
        check(!ApplyResourceKey(L"Text", L"B", false, L"Hello", resolveError) &&
              currentKey == L"C" && !DirtyFind(L"Text") && resolveError.find(L"was not changed") != std::wstring::npos,
            "an unreadable original refuses the inspector assignment instead of recording stale Restore data");
        g_ctx.rowsFn = readRows; g_valuesFn = readValues;
        g_editRecords.clear(); g_appChanged.clear(); g_sessionAssign.clear();

        unsigned unconfirmedResolves = 0;
        g_propRows={text}; liveSource=L"Local";
        g_ctx.resolveFn=[&](InstanceHandle wire,const std::wstring&,const std::wstring&,bool) {
            ++unconfirmedResolves; live[wire]=L"AppReplacement"; return kResourceWriteUnconfirmed;
        };
        const unsigned editsUnconfirmed=edits;
        check(!ApplyResourceKey(L"Text",L"NewResource",false,L"Hello",resolveError) &&
              live[500]==L"AppReplacement" && unconfirmedResolves==1 && edits==editsUnconfirmed &&
              !DirtyFind(L"Text") && !SessionAssignFind(L"Text") &&
              resolveError.find(L"Check the current property")!=std::wstring::npos,
            "an unconfirmed inspector resource assignment preserves the app's value without rollback or a success record");
        live[500]=L"Lit"; g_propRows[0].value=L"Lit";
        EditRecord unconfirmed; unconfirmed.wire=500; unconfirmed.prop=L"Text";
        unconfirmed.kind=DevToolsOriginal::Resource; unconfirmed.key=L"OriginalResource";
        unconfirmed.original=L"{StaticResource OriginalResource}";
        unconfirmed.baseline=L"Lit"; unconfirmed.needsBaseline=false;
        g_editRecords={unconfirmed}; unconfirmedResolves=0;
        RestoreRowValue(500,L"Text",L"String");
        check(live[500]==L"AppReplacement" && unconfirmedResolves==1 && edits==editsUnconfirmed &&
              !DirtyFind(L"Text") && AppChanged(500,L"Text") &&
              testStatus.text.find(L"Check the current property")!=std::wstring::npos,
            "an unconfirmed resource Restore keeps the app's value and drops the stale Restore record");
        RestoreRowValue(500,L"Text",L"String");
        check(live[500]==L"AppReplacement" && unconfirmedResolves==1 && edits==editsUnconfirmed,
            "retrying a stale Restore does not overwrite the app's replacement");
        g_editRecords.clear(); g_appChanged.clear(); g_sessionAssign.clear();

        // The shared resource writer keeps the value; the pane never performs a second rollback.
        g_editRecords.clear(); g_appChanged.clear();
        live[500]=L"Lit"; liveSource=L"Local"; g_propRows={text}; g_propRows[0].value=L"Lit";
        EditRecord linked; linked.wire=500; linked.prop=L"Text"; linked.kind=DevToolsOriginal::Resource;
        linked.original=L"{StaticResource Accent}"; linked.key=L"Accent"; linked.baseline=L"Lit"; linked.needsBaseline=false;
        g_editRecords.push_back(linked);
        unsigned refusedResolves=0;
        g_ctx.resolveFn=[&](InstanceHandle,const std::wstring&,const std::wstring&,bool){
            ++refusedResolves; return kResourceNotInScope;
        };
        const unsigned editsRefused=edits;
        RestoreRowValue(500,L"Text",L"String");
        check(live[500]==L"Lit" && DirtyFind(L"Text") && !AppChanged(500,L"Text") &&
              edits==editsRefused && refusedResolves==1 && testStatus.text.find(L"was not changed")!=std::wstring::npos,
            "a missing resource Restore does not pin a literal or retry the resource assignment");
        // Missing-key Apply also leaves a style or binding intact, without a false restoration claim.
        for (const auto* source : {L"Style",L"Binding"}) {
            g_editRecords.clear(); g_appChanged.clear();
            live[500]=L"FromApp"; liveSource=source; g_propRows={text};
            g_propRows[0].source=source; g_propRows[0].value=live[500];
            const unsigned before=refusedResolves;
            check(!ApplyResourceKey(L"Text",L"MissingKey",false,L"OldPaneValue",resolveError) &&
                  live[500]==L"FromApp" && liveSource==source && edits==editsRefused &&
                  refusedResolves==before+1 && resolveError.find(L"was not changed")!=std::wstring::npos,
                "a preflight refusal leaves style and binding values untouched instead of writing the pane's old value");
        }
        g_ctx.resolveFn=[](InstanceHandle,const std::wstring&,const std::wstring&,bool){ return kResourceWriteUnsafe; };
        check(!ApplyResourceKey(L"Text",L"UnsafeKey",true,L"OldPaneValue",resolveError) &&
              edits==editsRefused && resolveError.find(L"--force")!=std::wstring::npos,
            "an unsafe inspector assignment explains the refusal without forcing or writing a literal");
        // An empty string is a real value and needs no pane rollback after rejection.
        g_editRecords.clear(); g_appChanged.clear();
        live[500]=L""; liveSource=L"Local"; g_propRows={text}; g_propRows[0].value=L"";
        linked.baseline=L""; g_editRecords.push_back(linked);
        g_ctx.resolveFn=[](InstanceHandle,const std::wstring&,const std::wstring&,bool){ return kResourceNotInScope; };
        const unsigned editsEmpty=edits;
        RestoreRowValue(500,L"Text",L"String");
        check(edits==editsEmpty && liveSource==L"Local" && DirtyFind(L"Text") &&
              testStatus.text.find(L"was not changed")!=std::wstring::npos,
            "a failed resource Restore preserves an empty string without another property write");
        g_ctx.resolveFn=nullptr; liveSource=L"Local";

        // Coming back to an element forgets that its resource link was replaced; Restore must still write directly.
        g_editRecords.clear(); g_appChanged.clear();
        live[500]=L"Mine"; g_propRows={text}; g_propRows[0].value=L"Mine";
        g_linkedRows={L"Text"}; g_linkLost.clear(); g_pendingWrites.clear();
        EditRecord literalOverLink; literalOverLink.wire=500; literalOverLink.prop=L"Text"; literalOverLink.original=L"Hello";
        literalOverLink.baseline=L"Mine"; literalOverLink.needsBaseline=false;
        g_editRecords.push_back(literalOverLink);
        RestoreRowValue(500,L"Text",L"String");
        check(live[500]==L"Hello" && !DirtyFind(L"Text") && g_pendingWrites.empty(),
            "Restore on a resource-backed row works after leaving and coming back to the element");
        g_linkedRows.clear(); g_linkLost.clear();

        // A field such as Foreground.Color isn't in the live read, so its baseline comes from a full read rather
        // than the pane's cached value, and the next full read doesn't mistake DevTools' own write for the app's.
        {
            static std::wstring color;
            color=L"Red";
            DevToolsCardRow fg; fg.name=L"Foreground"; fg.type=L"Brush"; fg.value=L"SolidColorBrush"; fg.source=L"Local";
            DevToolsCardRow fgColor; fgColor.name=L"Color"; fgColor.type=L"Color"; fgColor.value=L"Blue";
            fg.children={fgColor};
            const auto rowsAll=g_ctx.rowsFn;
            g_ctx.rowsFn=[fg](InstanceHandle,std::wstring&,std::wstring&,std::vector<DevToolsCardRow>& rows,std::wstring&,std::wstring&) {
                auto fresh=fg; fresh.children[0].value=color; rows={fresh}; return true;
            };
            g_editRecords.clear(); g_appChanged.clear(); g_propRows={fg};
            EditRecord colorRec; colorRec.wire=500; colorRec.prop=L"Foreground.Color"; colorRec.original=L"Blue";
            g_editRecords.push_back(colorRec);
            CheckEditRecordsNow(500);
            check(DirtyFind(L"Foreground.Color") && DirtyFind(L"Foreground.Color")->baseline==L"Red",
                "an edited field takes its baseline from a full read, not the pane's cached value");
            std::vector<DevToolsCardRow> full; std::wstring t,n,s,x;
            g_ctx.rowsFn(500,t,n,full,s,x);
            ReconcileEditRecords(500,full);
            check(DirtyFind(L"Foreground.Color") && !AppChanged(500,L"Foreground.Color"),
                "editing a field keeps its Restore");
            DevToolsCardRow liveFg=fg; liveFg.children.clear();
            ReconcileLiveValues(500,{liveFg});
            check(DirtyFind(L"Foreground.Color") != nullptr, "a live read without fields leaves a field's Restore alone");
            g_ctx.rowsFn=rowsAll; g_editRecords.clear(); g_propRows={text};
        }
        g_ctx.resolveFn=nullptr;

        // An editor removed by a rebuild can still deliver a focus-out; it must not write again.
        g_ctx.readInputFn=[](IInspectable*,std::wstring& t){ t=L"Stale"; return true; };
        LostFocusSink late; late.Init(500,L"Text",L"String",L"Edited2",&testInput);
        late.retired=true;
        const unsigned editsLate=edits;
        const std::wstring liveLate=live[500];
        late.Invoke(nullptr,nullptr);
        check(edits==editsLate && live[500]==liveLate, "a retired editor's focus-out does not write");
        {
            const auto priorReader=g_ctx.readInputFn;
            static unsigned departingReads=0;
            departingReads=0;
            g_ctx.readInputFn=[](IInspectable* box,std::wstring& text) {
                ++departingReads; text=static_cast<TestElement*>(box)->text; return true;
            };
            g_editRecords.clear(); g_appChanged.clear();
            g_selWire=g_dirtyNode=500; live[500]=L"Before"; live[501]=L"Other";
            testInput.text=L"Before";
            LostFocusSink delayed;
            delayed.Init(500,L"Text",L"String",L"Before",&testInput);
            testInput.text=L"Captured before leaving";
            RegisterPaneEditor(L"Text",&testInput,&delayed.retired,&delayed,nullptr,&testExpansion);
            ReleasePaneEditors(false);
            const unsigned readsAfterDetach=departingReads;
            g_selWire=g_dirtyNode=501;
            testInput.text=L"A different control now";
            delayed.Invoke(nullptr,nullptr);
            check(!delayed.box && live[500]==L"Captured before leaving" && live[501]==L"Other" &&
                  departingReads==readsAfterDetach,
                "a delayed blur saves captured text to its original target without reading a released control");
            delayed.Invoke(nullptr,nullptr);
            check(departingReads==readsAfterDetach && live[501]==L"Other",
                "a repeated detached blur never reads a new control or saves to the new selection");
            g_selWire=g_dirtyNode=500;
            RestoreRowValue(500,L"Text",L"String");
            check(live[500]==L"Before", "Restore retains the original value after a detached original-target save");
            g_ctx.readInputFn=priorReader;
        }
        {
            // The user types into A's box, then clicks another element before WinUI delivers the box's focus-out.
            // Moving the selection removes that handler, so the edit is saved to A first.
            const auto priorReader=g_ctx.readInputFn;
            g_ctx.readInputFn=[](IInspectable* box,std::wstring& text) { text=static_cast<TestElement*>(box)->text; return true; };
            g_editRecords.clear(); g_appChanged.clear();
            const std::wstring priorLabel=g_selLabel;
            g_selWire=g_dirtyNode=500; g_selLabel=L"TextBlock"; live[500]=L"Before"; live[501]=L"Other";
            testInput.text=L"Before";
            LostFocusSink typed;
            typed.Init(500,L"Text",L"String",L"Before",&testInput);
            testInput.text=L"Typed, then clicked away";
            RegisterPaneEditor(L"Text",&testInput,&typed.retired,&typed,[&typed]{ typed.Invoke(nullptr,nullptr); },&testExpansion);
            const std::wstring said=FlushLeavingEditors();
            ReleasePaneEditors(false);
            check(live[500]==L"Typed, then clicked away" && live[501]==L"Other" && said.find(L"Saved Text")!=std::wstring::npos,
                "an edit typed just before selecting another element is saved to its own element");
            g_selWire=g_dirtyNode=500;
            RestoreRowValue(500,L"Text",L"String");
            g_selLabel=priorLabel; g_ctx.readInputFn=priorReader;
        }
        {
            // Margin follows {ThemeResource AppMargin}. The user picks Literal, which stages a replacement that waits
            // for Replace the resource link, then selects another element without confirming. Nothing is written and
            // Margin keeps following the resource.
            const auto priorReader=g_ctx.readInputFn;
            g_ctx.readInputFn=[](IInspectable* box,std::wstring& text) { text=static_cast<TestElement*>(box)->text; return true; };
            g_editRecords.clear(); g_appChanged.clear(); g_linkLost.clear(); g_pendingWrites.clear(); g_pendingKind.clear();
            DevToolsCardRow margin=text; margin.editKind=L"fields"; margin.fields={L"Left",L"Top"};
            margin.authoredKind=L"themeResource"; margin.authoredKey=L"AppMargin"; margin.value=L"12,8";
            g_selWire=g_dirtyNode=500; g_propRows={margin}; g_linkedRows={L"Text"}; live[500]=L"12,8"; liveSource=L"Local";
            TestElement left, top; left.text=L"12"; top.text=L"8"; int owner=0;
            g_fieldBoxes.push_back({L"Text",0,&left,&owner}); g_fieldBoxes.push_back({L"Text",1,&top,&owner});
            KindCtx c; c.row=std::make_shared<const DevToolsCardRow>(margin); c.path=L"Text"; c.wire=500; c.expFe=&owner;
            PendingKindSet(L"Text", DevToolsKind::Literal);
            RegisterPaneEditor(L"Text",&left,nullptr,nullptr,[c]{ CommitKind(c, true); },&owner);
            const unsigned editsStaged=edits;
            FlushLeavingEditors();
            ReleasePaneEditors(false);
            check(edits==editsStaged && !LinkLost(L"Text"),
                "leaving an element doesn't apply a staged Literal over a resource link that wasn't confirmed");
            ReleaseFieldBoxes(L""); g_pendingKind.clear(); g_linkedRows.clear(); g_propRows={text};
            g_ctx.readInputFn=priorReader;
        }
        {
            // Text="{StaticResource Greeting}": the user picks Literal, types Hi and selects another element without
            // pressing Replace. The box's focus-out arrives after the move, when the resource check reads the new
            // element's rows. It must not write either.
            const auto priorReader=g_ctx.readInputFn;
            g_ctx.readInputFn=[](IInspectable* box,std::wstring& t) { t=static_cast<TestElement*>(box)->text; return true; };
            g_editRecords.clear(); g_appChanged.clear(); g_linkLost.clear(); g_pendingWrites.clear(); g_pendingKind.clear();
            DevToolsCardRow linked=text; linked.authoredKind=L"staticResource"; linked.authoredKey=L"Greeting";
            g_selWire=g_dirtyNode=500; g_propRows={linked}; g_linkedRows={L"Text"}; live[500]=L"Hello"; liveSource=L"Local";
            TestElement box; box.text=L"Hello";
            LostFocusSink staged; staged.Init(500,L"Text",L"String",L"Hello",&box);
            box.text=L"Hi";
            PendingKindSet(L"Text", DevToolsKind::Literal);
            RegisterPaneEditor(L"Text",&box,&staged.retired,&staged,[&staged]{ staged.Invoke(nullptr,nullptr); },&testExpansion);
            const unsigned editsStaged=edits;
            FlushLeavingEditors();
            ReleasePaneEditors(false);
            g_selWire=g_dirtyNode=501; g_linkedRows.clear(); g_pendingKind.clear();
            staged.Invoke(nullptr,nullptr);
            check(edits==editsStaged && live[500]==L"Hello",
                "a staged Literal's late focus-out after the selection moved doesn't replace the resource link");
            g_selWire=g_dirtyNode=500; g_propRows={text}; g_ctx.readInputFn=priorReader;
        }
        {
            // Margin was opened at 8,8 and left alone; the app has since set it to 16,16. Selecting another element
            // must not write the untouched boxes back over the app's value.
            const auto priorReader=g_ctx.readInputFn;
            g_ctx.readInputFn=[](IInspectable* box,std::wstring& t) { t=static_cast<TestElement*>(box)->text; return true; };
            g_editRecords.clear(); g_appChanged.clear(); g_linkLost.clear(); g_pendingWrites.clear(); g_pendingKind.clear();
            DevToolsCardRow margin=text; margin.editKind=L"fields"; margin.fields={L"Left",L"Top"}; margin.value=L"16,16";
            g_selWire=g_dirtyNode=500; g_propRows={margin}; live[500]=L"16,16"; liveSource=L"Local";
            TestElement left, top; left.text=L"8"; top.text=L"8"; int owner=0;
            g_fieldBoxes.push_back({L"Text",0,&left,&owner}); g_fieldBoxes.push_back({L"Text",1,&top,&owner});
            KindCtx c; c.row=std::make_shared<const DevToolsCardRow>(margin); c.path=L"Text"; c.wire=500; c.expFe=&owner;
            RegisterPaneEditor(L"Text",&left,nullptr,nullptr,[c]{ CommitKind(c, true); },&owner);
            RegisterPaneEditor(L"Text",&top,nullptr,nullptr,[c]{ CommitKind(c, true); },&owner);
            const unsigned editsUntouched=edits;
            FlushLeavingEditors();
            ReleasePaneEditors(false);
            check(edits==editsUntouched && live[500]==L"16,16",
                "leaving an element doesn't write untouched field boxes over the app's newer value");
            ReleaseFieldBoxes(L""); g_propRows={text};
            g_ctx.readInputFn=priorReader;
        }
        // A late save to an element that is no longer selected records the original captured while it was selected,
        // and reads that element back right away so a later app change there still drops Restore.
        g_editRecords.clear(); g_appChanged.clear();
        g_selWire=g_dirtyNode=501;
        EditRecord styledFirst; styledFirst.wire=500; styledFirst.prop=L"Text";
        styledFirst.kind=DevToolsOriginal::Unset; styledFirst.original=L"Before";
        live[500]=L"Typed"; liveSource=L"Local";
        ApplyCommitOutcome(DevToolsWriteOutcome::Ok,500,L"Text",L"String",L"Before",L"Typed",&styledFirst);
        check(RecordFind(500,L"Text") && RecordFind(500,L"Text")->kind==DevToolsOriginal::Unset && !RecordFind(501,L"Text"),
            "a late save to the previous element keeps whether its original was set on that element");
        check(RecordFind(500,L"Text") && !RecordFind(500,L"Text")->needsBaseline && RecordFind(500,L"Text")->baseline==L"Typed",
            "a late save reads its element back right away");
        std::vector<DevToolsCardRow> later{text}; later[0].value=L"FromApp";
        ReconcileEditRecords(500,later);
        check(!RecordFind(500,L"Text") && AppChanged(500,L"Text"), "an app change after a late save still drops Restore");
        g_selWire=g_dirtyNode=500;

        // The app keeps changing a property after its record was dropped: a new edit restores the latest app value.
        g_editRecords.clear(); g_appChanged.clear(); g_propRows={text};
        g_appChanged.push_back({500,L"Text",L"Tick: 10",true});
        live[500]=L"Tick: 11"; liveSource=L"Local";
        ApplyLiteralValue(L"Text",L"String",L"Tick: 10",L"Mine",false);
        check(DirtyFind(L"Text") && DirtyFind(L"Text")->original==L"Tick: 11" && !AppChanged(500,L"Text"),
            "a new edit after repeated app changes records the app's latest value");

        // After an app change, the element's old resource is no longer what Restore should put back.
        g_editRecords.clear(); g_appChanged.clear();
        DevToolsCardRow linkedRow=text; linkedRow.authoredKind=L"staticResource"; linkedRow.authoredKey=L"Greeting";
        g_propRows={linkedRow}; g_linkedRows={L"Text"};
        g_appChanged.push_back({500,L"Text",L"FromApp",true});
        EditRecord fromApp;
        check(OriginalFor(L"Text",L"Stale",fromApp) && fromApp.kind==DevToolsOriginal::Value && fromApp.original==L"FromApp",
            "after an app change the original is the app's value, not the old resource");
        g_appChanged[0].setHere=false;
        check(OriginalFor(L"Text",L"Stale",fromApp) && fromApp.kind==DevToolsOriginal::Unset,
            "after the app clears a property back to its style, Restore clears it again");
        DevToolsCardRow styledNow=text; styledNow.source=L"Style"; styledNow.authoredKind.clear();
        check(!SetHereIn({styledNow},L"Text") && SetHereIn({text},L"Text"), "a style value is not set on the element");
        DevToolsCardRow clearedAuthored=text; clearedAuthored.source=L"Style";
        check(!SetHereIn({clearedAuthored},L"Text"),
            "a property authored in XAML that the app cleared back to its style is not set on the element");
        DevToolsCardRow animated=text; animated.source=L"Animation";
        check(SetHereIn({animated},L"Text"), "an animation over an authored value still counts as set on the element");
        g_propRows={clearedAuthored}; g_appChanged.clear();
        EditRecord clearedOriginal;
        check(OriginalFor(L"Text",L"FromStyle",clearedOriginal) && clearedOriginal.kind==DevToolsOriginal::Unset,
            "Restore clears an authored property the app had cleared, instead of pinning the style's value");
        DevToolsCardRow clearedResource=clearedAuthored; clearedResource.authoredKind=L"staticResource"; clearedResource.authoredKey=L"Wide";
        g_propRows={clearedResource}; g_linkedRows={L"Text"};
        EditRecord clearedResourceOriginal;
        check(OriginalFor(L"Text",L"FromStyle",clearedResourceOriginal) && clearedResourceOriginal.kind==DevToolsOriginal::Unset,
            "Restore clears a XAML resource the app had cleared, instead of bringing the resource back");
        clearedResource.source=L"Local"; g_propRows={clearedResource};
        check(OriginalFor(L"Text",L"Wide",clearedResourceOriginal) && clearedResourceOriginal.kind==DevToolsOriginal::Resource &&
              clearedResourceOriginal.key==L"Wide", "a XAML resource that is still set is restored as the resource");
        g_linkedRows.clear(); g_appChanged.clear(); g_propRows={text};

        // Attached properties keep their full name in the pre-write read; fields read their owning property.
        DevToolsCardRow padding; padding.name=L"Padding"; DevToolsCardRow automation; automation.name=L"AutomationProperties.Name";
        const std::vector<DevToolsCardRow> owners{padding,automation};
        check(OwningRowName(owners,L"Padding.Left")==L"Padding" &&
              OwningRowName(owners,L"AutomationProperties.Name")==L"AutomationProperties.Name",
            "the pre-write read asks for attached properties by their full name");
        RegisterPaneEditor(L"Text",&testInput,&late.retired,&late,nullptr);
        late.retired=false;
        ReleasePaneEditors(/*retire*/ false);
        check(!late.retired && g_paneEditors.empty(),
            "moving to another element keeps its editors live, so a late focus-out still saves to its own element");
        RegisterPaneEditor(L"Text",&testInput,&late.retired,&late,nullptr);
        RetirePaneEditors();
        check(late.retired && g_paneEditors.empty(), "rebuilding the pane retires its editors");
        // Restore and Clear save the focused editor once, then retire it, so the rebuild can't write its old text back.
        g_propRows={text}; live[500]=L"Hello"; liveSource=L"Local"; g_editRecords.clear(); g_appChanged.clear();
        ApplyLiteralValue(L"Text",L"String",L"Hello",L"Edited",false);
        RegisterPaneEditor(L"Text",&testInput,&late.retired,&late,nullptr); late.retired=false;
        RestoreRowValue(500,L"Text",L"String");
        check(late.retired && g_paneEditors.empty() && live[500]==L"Hello", "Restore retires the editors it saved");
        RegisterPaneEditor(L"Text",&testInput,&late.retired,&late,nullptr); late.retired=false;
        ClearRowValue(500,L"Text");
        check(late.retired && g_paneEditors.empty(), "Clear retires the editors it saved");
        // When Clear or Restore refuses and leaves the pane as it is, the visible editors must keep saving.
        g_editRecords.clear(); g_appChanged.clear(); NoteBindingLost(L"Text");
        RegisterPaneEditor(L"Text",&testInput,&late.retired,&late,nullptr); late.retired=false;
        ClearRowValue(500,L"Text");
        check(!late.retired && g_paneEditors.size()==1, "a refused Clear leaves the visible editors saving");
        RestoreRowValue(500,L"Text",L"String");
        check(!late.retired && g_paneEditors.size()==1, "a refused Restore leaves the visible editors saving");
        g_bindingLost.clear();
        RestoreRowValue(500,L"Text",L"String");
        check(!late.retired && g_paneEditors.size()==1, "Restore with nothing to restore leaves the visible editors saving");
        ReleasePaneEditors(/*retire*/ false);

        // An edit over a resource that is saved because the selection moves can't be confirmed: the prompt leaves
        // with the pane. Its box's late focus-out must not save it either, because by then the resource check looks
        // at the newly selected element.
        {
            static std::wstring boxText;
            const auto savedRead=g_ctx.readInputFn;
            g_ctx.readInputFn=[](IInspectable*,std::wstring& t){ t=boxText; return true; };
            g_editRecords.clear(); g_appChanged.clear(); g_pendingWrites.clear(); g_linkLost.clear();
            g_selWire=g_dirtyNode=500; g_propRows={text}; live[500]=L"Hello"; liveSource=L"Local";
            g_linkedRows={L"Text"};
            boxText=L"Hello";
            LostFocusSink linkedBox; linkedBox.Init(500,L"Text",L"String",L"Hello",&testInput);
            boxText=L"Typed";
            PaneEditor pe; pe.path=L"Text"; pe.retired=&linkedBox.retired; pe.text=&linkedBox;
            pe.commit=[&linkedBox]{ linkedBox.Invoke(nullptr,nullptr); };
            const unsigned editsConfirm=edits;
            const std::wstring stay=FlushPaneEditor(pe,/*leaving*/ false);
            check(edits==editsConfirm && !linkedBox.retired && stay.find(L"Didn't save Text")!=std::wstring::npos,
                "a save that needs confirmation on the same element keeps its editor live");
            const std::wstring left=FlushPaneEditor(pe,/*leaving*/ true);
            check(edits==editsConfirm && linkedBox.retired && left.find(L"needs confirmation")!=std::wstring::npos,
                "leaving an element with a save that needs confirmation says it wasn't saved");
            g_selWire=g_dirtyNode=501; g_linkedRows.clear();
            linkedBox.Invoke(nullptr,nullptr);
            check(edits==editsConfirm && live[500]==L"Hello",
                "the refused editor's late focus-out doesn't save it after the selection moved");
            g_selWire=g_dirtyNode=500; g_pendingWrites.clear(); g_ctx.readInputFn=savedRead;
        }

        // After Clear the value follows the parent or a style, which DevTools itself may change: Restore stays.
        {
            g_editRecords.clear(); g_appChanged.clear();
            DevToolsCardRow inherited=text; inherited.source=L"Inherited"; inherited.value=L"14";
            EditRecord clearedRec; clearedRec.wire=500; clearedRec.prop=L"Text"; clearedRec.original=L"Hello";
            g_editRecords.push_back(clearedRec);
            std::vector<DevToolsCardRow> afterClear{inherited};
            ReconcileEditRecordsAt(500,afterClear,-1);
            check(DirtyFind(L"Text") && !DirtyFind(L"Text")->baselineSetHere, "a cleared property's baseline isn't set on the element");
            afterClear[0].value=L"20";
            ReconcileEditRecordsAt(500,afterClear,-1);
            check(DirtyFind(L"Text") && !AppChanged(500,L"Text") && DirtyFind(L"Text")->baseline==L"20",
                "a cleared property keeps Restore when the value it follows changes");
            afterClear[0].source=L"Local"; afterClear[0].value=L"FromApp";
            ReconcileEditRecordsAt(500,afterClear,-1);
            check(!DirtyFind(L"Text") && AppChanged(500,L"Text"), "the app setting a cleared property still drops Restore");
            g_editRecords.clear(); g_appChanged.clear();
            clearedRec.baseline=L"Edited"; clearedRec.needsBaseline=false;
            g_editRecords.push_back(clearedRec);
            DevToolsCardRow styledBack=text; styledBack.source=L"Style"; styledBack.value=L"FromStyle";
            ReconcileEditRecordsAt(500,{styledBack},-1);
            check(!DirtyFind(L"Text") && AppChanged(500,L"Text"),
                "the app clearing an edited value back to its style still drops Restore");
            g_editRecords.clear(); g_appChanged.clear();
        }

        // Clearing a {Binding} removes it. Restore can't bring the binding back, so the row offers Restore binding.
        {
            g_editRecords.clear(); g_appChanged.clear(); g_bindingLost.clear();
            DevToolsCardRow bound=text; bound.authoredKind=L"binding"; bound.authored=L"{Binding Name}";
            g_selWire=g_dirtyNode=500; g_propRows={bound}; live[500]=L"Hello"; liveSource=L"Local";
            ClearRowValue(500,L"Text");
            check(!DirtyFind(L"Text") && BindingLost(L"Text") &&
                  testStatus.text.find(L"and its binding")!=std::wstring::npos,
                "clearing a binding offers Restore binding instead of restoring its resolved value");
            const unsigned editsBound=edits, clearsBound=clears;
            RestoreRowValue(500,L"Text",L"String");
            check(edits==editsBound && clears==clearsBound, "Restore after clearing a binding doesn't write a literal");
            g_bindingLost.clear(); g_propRows={text};
        }

        // A multi-field editor (Margin's four boxes) reads only its own expansion's boxes. The previous
        // element's boxes have the same property path and can still be alive after the selection moves.
        {
            const auto savedRead = g_ctx.readInputFn;
            g_ctx.readInputFn=[](IInspectable* el,std::wstring& t){ t=static_cast<TestElement*>(el)->text; return true; };
            DevToolsCardRow margin=text; margin.editKind=L"fields"; margin.fields={L"Left",L"Top"};
            TestElement a0,a1,b0,b1,c0,c1,stale0,stale1; int ownerA=0, ownerB=0, ownerC=0;
            a0.text=L"8"; a1.text=L"12"; b0.text=L"5"; b1.text=L"0"; c0.text=L"1"; c1.text=L"2";
            stale0.text=L"9"; stale1.text=L"9";
            auto commitOn=[&](InstanceHandle wire, void* owner) {
                g_selWire=g_dirtyNode=wire; margin.value=live[wire]; g_propRows={margin};
                KindCtx c; c.row=std::make_shared<const DevToolsCardRow>(margin); c.path=L"Text"; c.wire=wire; c.expFe=owner;
                CommitKind(c);
            };
            g_editRecords.clear(); g_appChanged.clear(); liveSource=L"Local"; live[500]=L"0,0"; live[501]=L"0,0";
            g_fieldBoxes.push_back({L"Text",0,&a0,&ownerA}); g_fieldBoxes.push_back({L"Text",1,&a1,&ownerA});
            commitOn(500,&ownerA);
            check(live[500]==L"8,12", "a multi-field edit writes its own boxes");
            g_fieldBoxes.push_back({L"Text",0,&b0,&ownerB}); g_fieldBoxes.push_back({L"Text",1,&b1,&ownerB});
            commitOn(501,&ownerB);
            check(live[501]==L"5,0" && live[500]==L"8,12",
                "after switching elements, a multi-field edit writes the boxes on screen, not the previous element's");
            g_fieldBoxes.push_back({L"Text",0,&c0,&ownerC}); g_fieldBoxes.push_back({L"Text",1,&c1,&ownerC});
            commitOn(500,&ownerC);
            commitOn(501,&ownerB);
            check(live[500]==L"1,2" && live[501]==L"5,0", "switching back and forth keeps each editor on its own boxes");
            g_fieldBoxes.insert(g_fieldBoxes.begin(),{L"Text",0,&stale0,&ownerB});
            g_fieldBoxes.insert(g_fieldBoxes.begin()+1,{L"Text",1,&stale1,&ownerB});
            ReleaseFieldBoxesWhere(L"Text",&ownerB);
            check(std::none_of(g_fieldBoxes.begin(),g_fieldBoxes.end(),[&](const FieldBoxRef& f){ return f.owner==&ownerB; }) &&
                  g_fieldBoxes.size()==4, "rebuilding one expansion's boxes drops only that expansion's old boxes");
            ReleaseFieldBoxes(L"");
            g_ctx.readInputFn=savedRead; g_propRows={text};
        }

        // Non-curated enum rows (FlowDirection, TextAlignment, TextDecorations, etc.) carry their runtime
        // members in DevToolsCardRow::enumValues; both the dropdown and CommitKind must use them (#1495).
        {
            DevToolsCardRow flow;
            flow.name = L"FlowDirection";
            flow.type = L"FlowDirection";
            flow.editKind = L"enum";
            flow.value = L"LeftToRight";
            flow.enumValues = { L"LeftToRight", L"RightToLeft" };
            const auto members = EnumMembersForRow(flow);
            check(members == flow.enumValues,
                "EnumMembersForRow uses row.enumValues for enums outside the curated fallback list");

            DevToolsCardRow fallback;
            fallback.name = L"Visibility";
            fallback.type = L"Visibility";
            fallback.editKind = L"enum";
            const auto fallbackMembers = EnumMembersForRow(fallback);
            check(fallbackMembers == std::vector<std::wstring>{ L"Visible", L"Collapsed" },
                "EnumMembersForRow falls back to curated members when row.enumValues is empty");

            DevToolsCardRow flags;
            flags.name = L"FlagsProp";
            flags.type = L"FlagsProp";
            flags.editKind = L"enum";
            flags.enumValues = { L"None", L"A", L"B", L"C" };
            check(EnumIndexForRow(flags, flags.enumValues, L"3") == -1,
                "EnumIndexForRow leaves unnamed numeric flags combinations unselected for discovered enums");
            check(EnumIndexForRow(flags, flags.enumValues, L"B") == 2,
                "EnumIndexForRow matches discovered enum members by name");
            check(EnumIndexForRow(fallback, fallbackMembers, L"1") == 1,
                "EnumIndexForRow keeps numeric index lookup for the curated fallback list");

            const bool savedExpose = exposeExpansion;
            exposeExpansion = true;
            g_selWire = g_dirtyNode = 500;
            liveSource = L"Local";
            live[500] = L"LeftToRight";
            g_propRows = { flow };
            testPreset.selectedIndex = 1;
            KindCtx c;
            c.row = std::make_shared<const DevToolsCardRow>(flow);
            c.path = flow.name;
            c.wire = 500;
            c.expFe = &testExpansion;
            CommitKind(c);
            check(live[500] == L"RightToLeft",
                "CommitKind reads the selected member of a non-curated enum from row.enumValues");
            exposeExpansion = savedExpose;
            g_propRows = { text };
        }
        g_editRecords.clear(); g_appChanged.clear(); g_ctx.clearFn=nullptr; g_statusTb=nullptr; g_valuesFn=nullptr;
    }    std::printf("Native window: checks=%u passed=%u failed=%u skipped=0\n",checks,checks-failed,failed);
    {
        // Each selection rebuilds the pane with new event sinks. They must be freed once the pane is replaced.
        auto drain = [] { auto work = std::move(postedWork); postedWork.clear(); for (auto& w : work) w(); };
        dispatcherAvailable = true;
        ReleasePaneSinks(); drain();
        auto* filter = NewPaneSink<PropFilterSink>(); filter->Init();
        filter->AddRef(); // the reference XAML holds while the old pane's filter box is alive
        TestElement editorBox, editorUi;
        auto* commit = NewPaneSink<LostFocusSink>();
        commit->Init(0, L"Text", L"String", L"", &editorBox);
        RegisterPaneEditor(L"Text", &editorUi, &commit->retired, commit, [commit] { commit->Invoke(nullptr, nullptr); });
        check(g_paneSinks.size() == 2 && filter->refs == 2 && commit->refs == 2,
            "the pane and the editor registry each own a reference to the pane's sinks");
        ReleasePaneSinks();
        check(g_paneSinks.empty() && filter->refs == 2 && commit->refs == 2 && postedWork.size() == 1,
            "a replaced pane's sinks stay alive until the event that replaced it returns");
        drain();
        check(filter->refs == 1 && commit->refs == 1, "after that event, the replaced pane no longer owns its sinks");
        commit->AddRef();
        ReleasePaneEditors(false);
        check(editorUi.refs == 1 && commit->Release() == 0, "releasing the pane's editors drops their sink references");
        check(filter->Release() == 0, "a pane sink is freed when XAML releases the last reference");

        dispatcherAvailable = false;
        auto* kept = NewPaneSink<PropFilterSink>(); kept->Init(); kept->AddRef();
        ReleasePaneSinks();
        check(kept->refs == 2 && g_paneSinksToRelease.size() == 1,
            "without a dispatcher the sinks are kept rather than freed while one may be running");
        dispatcherAvailable = true;
        ReleasePaneSinks(); drain();
        check(g_paneSinksToRelease.empty() && kept->Release() == 0, "kept sinks are released with the next pane");
        dispatcherAvailable = false;
    }
    {
        // Rows the repeater recycles are pooled by the editor they show and reused, expansion included, so a
        // selection adds no elements to the window (#1283). Nothing of the old property may survive the reuse.
        TestElement rowFe, otherRow, host, expansion, otherExpansion, editorUi, otherEditorUi, box, otherBox;
        host.children.push_back(&expansion); expansion.AddRef();
        g_pooledRows[PaneIdentity(&rowFe)] = { 24, L"Width", true };
        unsigned revokedWidth = 0, revokedOther = 0;
        TrackPaneEvent(L"Width", [&] { ++revokedWidth; });
        TrackPaneEvent(L"Width.Left", [&] { ++revokedWidth; });
        TrackPaneEvent(L"Height", [&] { ++revokedOther; });
        RegisterPaneEditor(L"Width", &editorUi, nullptr, nullptr, [] {}, &expansion);
        RegisterPaneEditor(L"Height", &otherEditorUi, nullptr, nullptr, [] {}, &otherExpansion);
        box.AddRef(); otherBox.AddRef();
        g_fieldBoxes.push_back({ L"Width", 0, &box, &expansion });
        g_fieldBoxes.push_back({ L"Height", 0, &otherBox, &otherExpansion });

        rowExpandHost = &host;
        check(g_propRowFactory.RecycleElement(&rowFe) == S_OK && revokedWidth == 2 && revokedOther == 0 &&
              g_paneEventRevokers.size() == 1,
            "recycling a row removes the handlers of its property and child properties, and no other row's");
        check(g_paneEditors.size() == 1 && g_paneEditors[0].owner == &otherExpansion && editorUi.refs == 1 &&
              g_fieldBoxes.size() == 1 && g_fieldBoxes[0].owner == &otherExpansion && box.refs == 1 && otherBox.refs == 2,
            "a recycled row's expansion keeps no editor or field box of the property it showed");
        check(g_rowPools[24].size() == 1 && rowFe.refs == 2 && host.children.size() == 1 &&
              !FindPooledRow(&rowFe)->expansionCurrent,
            "the recycled row is pooled with its expansion, which must be filled in again before it is shown");
        check(g_propRowFactory.RecycleElement(&otherRow) == S_OK && otherRow.refs == 1 && g_rowPools[24].size() == 1,
            "an element the factory did not hand out is not pooled");
        check(!TakePooledRow(20) && g_rowPools[24].size() == 1, "a pooled row is not handed out for another editor kind");
        IInspectable* reused = TakePooledRow(24);
        check(reused == &rowFe && !TakePooledRow(24), "a pooled row is handed out again for the same editor kind");
        if (reused) reused->Release();

        FindPooledRow(&rowFe)->path = L"Height";
        DevToolsCardRow height; height.name = L"Height"; height.type = L"Double"; height.editKind = L"number";
        check(EnsureExpansion(&rowFe, height, L"Height", 0) && host.children.size() == 1 && host.children[0] == &expansion &&
              FindPooledRow(&rowFe)->expansionCurrent && revokedOther == 1 && g_paneEventRevokers.empty(),
            "a reused row fills in the expansion it kept for the new property instead of loading another");
        rowExpandHost = nullptr;

        RevokePaneEvents();
        ReleasePaneEditors(false);
        ReleaseFieldBoxes(L"");
        ReleaseRowPools();
        TestClearChildren(&host);
        check(g_rowPools.empty() && g_pooledRows.empty() && expansion.refs == 1 && otherBox.refs == 1 &&
              otherEditorUi.refs == 1,
            "closing the window releases the pooled rows and everything they held");
    }
    {
        // A reused row that is open fills in its kept expansion while the factory fills in the row. The row must
        // stay marked current afterwards, or reopening it rebuilds the editor with the old handlers still wired.
        TestElement rowFe, host, expansion;
        host.children.push_back(&expansion); expansion.AddRef();
        DevToolsCardRow height; height.name = L"Height"; height.type = L"Double"; height.editKind = L"number";
        g_selWire = 42;
        g_propRows = { height };
        g_paneEditMap.rowIdx = { 0 };
        DevToolsPaneItem item; item.kind = DevToolsPaneItemKind::Row; item.rowIndex = 0;
        g_paneItems = { item };
        PropSetExpanded(L"Height", true);
        const int pool = RowPoolKey(height, L"Height", 0);
        g_pooledRows[PaneIdentity(&rowFe)] = { pool, L"Width", false };
        rowFe.AddRef();
        winrt::com_ptr<IInspectable> pooledRow; pooledRow.attach(&rowFe);
        g_rowPools[pool].push_back(std::move(pooledRow));
        rowExpandHost = &host;
        int index = 0;
        void* handedOut = nullptr;
        check(g_propRowFactory.GetElement(&index, &handedOut) == S_OK && handedOut == &rowFe &&
              host.children.size() == 1 && FindPooledRow(&rowFe)->path == L"Height" &&
              FindPooledRow(&rowFe)->expansionCurrent,
            "a reused open row keeps its refilled expansion marked current for the new property");
        if (handedOut) static_cast<IUnknown*>(handedOut)->Release();
        rowExpandHost = nullptr;
        PropSetExpanded(L"Height", false);
        RetireKindEditors();
        RevokePaneEvents();
        ReleasePaneEditors(false);
        ReleaseFieldBoxes(L"");
        ReleaseRowPools();
        TestClearChildren(&host);
        g_propRows.clear(); g_paneItems.clear(); g_paneEditMap = {}; g_selWire = 0;
        check(rowFe.refs == 1 && expansion.refs == 1, "the factory test releases the row and its expansion");
    }
    {
        // A reused editor moves from an unset property, which shows a placeholder, to one that has none.
        TestElement editor;
        SetPlaceholderOn(&editor, L"not set - type a value");
        SetPlaceholderOn(&editor, L"");
        check(editor.placeholder.empty(), "a reused editor drops the previous property's placeholder");
    }
    {
        // Two refreshes of the same element ask for its pending references twice; only the second answer fills the
        // reused panel, so its rows don't appear twice.
        const InstanceHandle savedSel = g_selWire;
        g_selWire = 700;
        const auto gen = g_route1Gen;
        const auto first = NextPendingReferencesRequest();
        const auto second = NextPendingReferencesRequest();
        check(!PendingReferencesCurrent(first, gen, 700) && PendingReferencesCurrent(second, gen, 700),
            "an earlier pending-references answer for the same element is dropped after a refresh");
        g_selWire = 701;
        check(!PendingReferencesCurrent(second, gen, 700), "and an answer for an element no longer selected is dropped");
        g_selWire = savedSel;
    }
    {
        // The live tree refresh follows a tree that never settles at a steady pace.
        check(TreeRefreshDueAt(10000, 10000, 0) == 10250, "a single change refreshes after the debounce");
        check(TreeRefreshDueAt(10300, 10000, 0) == 10550, "a burst keeps pushing the refresh back");
        check(TreeRefreshDueAt(12900, 10000, 0) == 13000, "but no later than three seconds after its first change");
        check(TreeRefreshDueAt(20300, 20300, 20000) == 22000, "and no sooner than two seconds after the last refresh");
    }
    {
        // Selecting a different element clears the property filter so the next element never appears to have
        // only the previous filter's matches (#1532). Re-reading the same element keeps the active filter.
        const auto savedCtx = g_ctx;
        const auto savedSel = g_selWire;
        const auto savedDirty = g_dirtyNode;
        TestElement host, filterBox;
        filterBox.AddRef();
        g_testPaneShellReady = true;
        g_propFilterTextBox = &filterBox;
        g_ctx.propsHostChildren = &host;
        g_ctx.rowsFn = [](InstanceHandle wire, std::wstring& type, std::wstring& name, std::vector<DevToolsCardRow>& rows,
                          std::wstring&, std::wstring&) {
            type = wire == 801 ? L"Microsoft.UI.Xaml.Controls.ToggleSwitch" : L"Microsoft.UI.Xaml.Controls.Border";
            name = wire == 801 ? L"Toggle" : L"SamplesStat";
            DevToolsCardRow width; width.name = L"Width"; width.value = L"Auto"; width.source = L"Default";
            DevToolsCardRow margin; margin.name = L"Margin"; margin.value = L"8"; margin.source = L"Local";
            rows = { width, margin };
        };

        ShowPropsForNode(801, L"ToggleSwitch", L"", false);
        check(g_paneItems.size() == 3, "initial selection populates all property rows");
        filterBox.text = L"Width";
        ApplyPropFilter(L"Width");
        check(g_propFilterQuery == L"width" && g_propFilterRaw == L"Width" && g_paneItems.size() == 2,
            "filtering narrows the selected element's property list");

        g_paneItems.clear();
        ShowPropsForNode(801, L"ToggleSwitch", L"", /*force*/ true);
        check(g_propFilterQuery == L"width" && g_propFilterRaw == L"Width" && filterBox.text == L"Width" &&
              g_paneItems.size() == 2,
            "re-reading the same element re-applies the active property filter and preserves its original casing");

        // Synchronous TextChanged during the programmatic clear must be suppressed so it does not re-filter
        // the previous element's rows before the new element is loaded.
        auto* filterSink = NewPaneSink<PropFilterSink>(); filterSink->Init();
        reentrantPropFilter = filterSink;
        ShowPropsForNode(802, L"Border", L"", false);
        reentrantPropFilter = nullptr;
        check(g_propFilterQuery.empty() && g_propFilterRaw.empty() && filterBox.text.empty() &&
              g_paneItems.size() == 3,
            "selecting a different element clears the property filter and box and shows all matching rows");

        {
            // A reorder can show the selected element in another control. The selection moves there, but it is still the
            // same element, so its filter stays.
            const auto savedTree = g_allTreeNodes;
            TestElement rowElement;
            const auto rows = [](const wchar_t* first, const wchar_t* second) {
                std::vector<DevToolsWindowNode> nodes(2);
                nodes[0].handle = 802; nodes[0].reactorId = L"1" + DevToolsTreeLayout::IdentityStep(L"Button", first, false, 0);
                nodes[1].handle = 801; nodes[1].reactorId = L"1" + DevToolsTreeLayout::IdentityStep(L"Button", second, false, 1);
                return nodes;
            };
            g_treeRows = { &rowElement }; g_treeVisible = { 1 }; g_treeCollapsed = { 0 }; g_treeDepth = { 0 };
            g_nodeIdxByWire = { { 801, 0 } };
            g_nodeSinks.clear(); g_nodeSinks.push_back(std::make_unique<NodeClickSink>());
            g_nodeSinks[0]->Init(801, L"ToggleSwitch", L"", &g_ctx);
            g_selectedWire = 802;
            filterBox.text = L"Width";
            ApplyPropFilter(L"Width");
            g_allTreeNodes = rows(L"#reset", L"#add");
            check(FollowSelectedElement(rows(L"#add", L"#reset")) && g_selWire == 801 && g_propFilterRaw == L"Width" &&
                  filterBox.text == L"Width" && g_paneItems.size() == 2,
                "an element followed to another control keeps its property filter");
            g_allTreeNodes = savedTree;
            g_treeRows.clear(); g_treeVisible.clear(); g_treeCollapsed.clear(); g_treeDepth.clear();
            g_nodeIdxByWire.clear(); g_nodeSinks.clear();
            g_selectedWire = g_pendingRevealWire = 0;
            ClearPropFilter();
        }

        // Delayed async TextChanged after programmatic clear must be ignored when the box already matches
        // the cleared filter state, so it does not re-show the empty-state message on a removed element.
        TestElement emptyUi;
        emptyUi.visibility = 1;
        g_propEmptyUi = &emptyUi;
        g_propRows.clear(); g_propRowLabels.clear(); g_propRowTotal = 0; g_paneItems.clear();
        filterSink->Invoke(nullptr, nullptr);
        check(emptyUi.visibility == 1,
            "delayed TextChanged after clearing the filter does not re-show the empty-state message");
        g_propEmptyUi = nullptr;

        g_testPaneShellReady = false;
        ReleasePaneSinks();
        ReleasePropFilterState();
        TestClearChildren(&host);
        g_propRows.clear(); g_propRowLabels.clear(); g_paneItems.clear(); g_paneEditMap = {};
        g_ctx = savedCtx; g_selWire = savedSel; g_dirtyNode = savedDirty;
    }
    std::printf("Native window: checks=%u passed=%u failed=%u skipped=0\n",checks,checks-failed,failed);
    return failed ? 1 : 0;
}
