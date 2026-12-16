// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
// Runtime XAML is parsed by the target app; every overlay entry point is UI-thread only.

#pragma once

#include <unknwn.h>
#include <inspectable.h>
#include <xamlom.h>
#include <string>
#include <functional>
#include <vector>
#include <cstdlib>
#include <cwchar>
#include "DevToolsWriteGate.h"
#include "DevToolsSurface.h"
inline bool DevToolsIsBoolType(const std::wstring& writeOrValueType)
{
    if (writeOrValueType == L"Boolean") return true;
    return writeOrValueType.size() >= 8 &&
           writeOrValueType.compare(writeOrValueType.size() - 8, 8, L"Boolean") == 0;
}

inline bool DevToolsBoolValueIsOn(const std::wstring& value)
{
    return value == L"True" || value == L"true" || value == L"1";
}

inline const wchar_t* DevToolsBoolLiteral(bool on) { return on ? L"True" : L"False"; }

inline std::vector<std::wstring> DevToolsEnumMembersFor(const std::wstring& type)
{
    if (type == L"Visibility")          return { L"Visible", L"Collapsed" };
    if (type == L"HorizontalAlignment") return { L"Left", L"Center", L"Right", L"Stretch" };
    if (type == L"VerticalAlignment")   return { L"Top", L"Center", L"Bottom", L"Stretch" };
    if (type == L"Boolean")             return { L"False", L"True" };
    return {};
}

inline int DevToolsEnumIndexOf(const std::vector<std::wstring>& members, const std::wstring& value)
{
    if (!value.empty()) {
        wchar_t* end = nullptr;
        long n = wcstol(value.c_str(), &end, 10);
        if (end && *end == L'\0' && n >= 0 && n < (long)members.size()) return (int)n;
    }
    for (size_t i = 0; i < members.size(); ++i)
        if (_wcsicmp(members[i].c_str(), value.c_str()) == 0) return (int)i;
    return -1;
}

// Seed overlay handles before attach so DevToolsTap excludes our subtree from census/pick results.
typedef void (*DevToolsSeedFn)(InstanceHandle);

// Predicate used by picking and hit testing to skip DevTools-owned elements.
typedef bool (*DevToolsIsOverlayFn)(InstanceHandle);

void DevToolsOverlayLog(const wchar_t* fmt, ...);

// Build with the target app's XamlReader/Popup and attach on the app UI thread.
HRESULT DevToolsOverlay_BuildAndInsert(IXamlDiagnostics* diag, IVisualTreeService3* vts3,
                                  InstanceHandle appPanel, unsigned int index, DevToolsSeedFn seed,
                                  InstanceHandle rootHandle, DevToolsIsOverlayFn isOverlay,
                                  std::wstring* errorMessage = nullptr);

// Hit-test a screen point in the active XamlRoot, skip overlay hits, and return app-owned bounds in DIPs.
HRESULT DevToolsOverlay_Pick(IXamlDiagnostics* diag, InstanceHandle rootHandle, int screenX, int screenY,
                        DevToolsSeedFn seed, DevToolsIsOverlayFn isOverlay, InstanceHandle* outHandle, RECT* outBoundsDip);

// Pick-point classification reports whether coordinate conversion matched the active XamlRoot.
struct DevToolsSurfacePoint
{
    bool resolved = false;
    bool outside = false;
    long contentDipX = 0;
    long contentDipY = 0;
    long contentW = 0;
    long contentH = 0;
    std::wstring activeName;
    std::wstring pointName;
    std::wstring reason;
};
// UI-thread only: reads live XAML surface state through diagnostics.
void DevToolsOverlay_ClassifyPickPoint(IXamlDiagnostics* diag, InstanceHandle rootHandle,
                                  int screenX, int screenY, DevToolsSurfacePoint* out);

// The overlay owns its active anchored surface; the tap supplies candidate roots from its census.
using DevToolsSurfaceRootsFn = std::vector<InstanceHandle>(*)();
void DevToolsOverlay_SetSurfaceRootsReader(DevToolsSurfaceRootsFn fn);

// Refresh surfaces on the UI thread; anchor 0 keeps the current live surface when possible.
bool DevToolsOverlay_RefreshSurfaces(IXamlDiagnostics* diag, InstanceHandle anchor);

// Surface snapshots are read-only protocol state from the last refresh.
const DevToolsSurface& DevToolsOverlay_ActiveSurface();
const DevToolsSurface& DevToolsOverlay_ToolbarSurface();
const std::vector<DevToolsSurface>& DevToolsOverlay_AllSurfaces();
// The surface whose window is in front at a screen point, or null.
const DevToolsSurface* DevToolsOverlay_SurfaceAtScreenPoint(int screenX, int screenY);
// Moves the inspected surface (selection, pick and hover) to the surface with this XamlRoot.
typedef HRESULT (*DevToolsSurfaceSwitchFn)(unsigned long long xamlRootKey);
void DevToolsOverlay_SetSurfaceSwitch(DevToolsSurfaceSwitchFn fn);

// Reparent across XamlRoots on the UI thread; selection bounds are root-local and must be dropped.
HRESULT DevToolsOverlay_MoveToPanel(IXamlDiagnostics* diag, InstanceHandle newPanel);

// Recovery searches stay within the canonical XamlRoot.
using DevToolsFindHostPanelFn = InstanceHandle(*)(unsigned long long xamlRootKey);
using DevToolsSelectionHostFn = HRESULT(*)(InstanceHandle anchor, bool selection);
void DevToolsOverlay_SetSelectionHostBridge(DevToolsSelectionHostFn fn);
HRESULT DevToolsOverlay_MoveSelectionToPanel(IXamlDiagnostics* diag, InstanceHandle panel, bool recovering = false);
HRESULT DevToolsOverlay_MoveHighlightToPanel(IXamlDiagnostics* diag, InstanceHandle panel);
HRESULT DevToolsOverlay_RecoverHost(IXamlDiagnostics* diag, DevToolsFindHostPanelFn findPanel,
                                  InstanceHandle* currentPanel);
bool DevToolsOverlay_IsToolbarRequested();

// Highlight a live app handle by probing the same hit-test path used by picking. `preview` draws the lighter
// hover outline (inspector tree hover) unless the target is already the selection.
HRESULT DevToolsOverlay_HighlightHandle(IXamlDiagnostics* diag, InstanceHandle rootHandle, InstanceHandle target,
                                   DevToolsSeedFn seed, DevToolsIsOverlayFn isOverlay, bool preview = false);

// Commit selection chrome on the UI thread; hover callers use highlight-only state.
HRESULT DevToolsOverlay_SelectHandle(IXamlDiagnostics* diag, InstanceHandle rootHandle, InstanceHandle target,
                                DevToolsSeedFn seed, DevToolsIsOverlayFn isOverlay);

// A true result means the detached DevTools window owns this pick completion.
typedef bool (*DevToolsPickedFn)(InstanceHandle);
void DevToolsOverlay_SetPickedSink(DevToolsPickedFn sink);

// Maps a raw hit to the element a pick selects. UI thread only.
typedef InstanceHandle (*DevToolsPickTargetFn)(InstanceHandle hit);
// True while picks select raw hits (Just my XAML off); hover re-picks when it changes.
typedef bool (*DevToolsPickRawFn)();
void DevToolsOverlay_SetPickTarget(DevToolsPickTargetFn target, DevToolsPickRawFn raw);

// Focus tracking has independent in-process and external owners.
typedef void (*DevToolsFocusedFn)(InstanceHandle);
void DevToolsOverlay_SetFocusedSink(DevToolsFocusedFn sink);
// Tracking stays active until both focus owners are disabled.
bool DevToolsOverlay_SetFocusTracking(bool enabled);
bool DevToolsOverlay_SetExternalFocusTracking(bool enabled);

// Payload-free state changes force clients to re-read getters and avoid stale old/new values.
typedef void (*DevToolsOverlayStateChangedFn)(void);
void DevToolsOverlay_SetStateChangedSink(DevToolsOverlayStateChangedFn sink);

// Query the shared picker without arming it.
bool DevToolsOverlay_IsPickArmed();

// Toolbar visibility also requires a live root still hosting overlay content.
bool DevToolsOverlay_IsToolbarVisible();

// Show/hide only the rail; pick, highlight, comments, and layout state survive.
HRESULT DevToolsOverlay_SetToolbarVisible(bool visible);

// Returns the raw handle currently drawn, not merely the last requested target.
InstanceHandle DevToolsOverlay_GetHighlightHandle();
// Whether the in-app comment flyout is open: a selection the user made in the app, not one the inspector drew.
bool DevToolsOverlay_IsCommentFlyoutOpen();

// Reads the layout-toggle latch without recomputing geometry.
bool DevToolsOverlay_IsLayoutAdornersOn();
// Where the chrome is hosted: "uiLayer", "popup" (fallback) or "none" (not built). UI thread only.
const wchar_t* DevToolsOverlay_HostPath();
// Test hook (Internal.overlayHost): place chrome built from now on in the fallback Popup host. UI thread only.
void DevToolsOverlay_ForcePopupHost(bool force);
bool DevToolsOverlay_IsPopupHostForced();
// Chrome covered by an open windowed popup stops taking input until it is uncovered. UI thread; call after tree changes.
void DevToolsOverlay_YieldToWindowedPopups();
// Makes every piece of chrome transparent for a screenshot of the app, or puts it back. UI thread.
HRESULT DevToolsOverlay_HideChromeForCapture(bool hide);

// Captures the last layout rectangles actually drawn; callers must ignore rects when placed is 0.
struct DevToolsOverlayLayoutRects
{
    int on;
    int placed;
    unsigned long long handle;
    RECT box;
    RECT margin;
    RECT padding;
    int haveMargin;
    int havePadding;
    int marginBands;
    int padBands;
    wchar_t sizeText[32];
};
HRESULT DevToolsOverlay_GetLayoutRects(DevToolsOverlayLayoutRects* out);

// Uses the toolbar path, including persistence; UI-thread only.
HRESULT DevToolsOverlay_SetLayoutAdorners(bool on);

// Removed-handle batches are delivered later on the dispatcher so consumers avoid teardown reentry.
typedef void (*DevToolsNodeRemovedFn)(InstanceHandle);
bool DevToolsTap_SetNodeRemovedSink(DevToolsNodeRemovedFn fn);

// Diagnostic census count for DevTools-owned elements still excluded from app totals.
size_t DevToolsTap_ExcludedElementCount();

// Stable anchors use source-qualified authored ancestry, not transient handles or line numbers.
typedef bool (*DevToolsAnchorOfFn)(InstanceHandle h, std::wstring* outAnchor);
// Unresolved anchors mean “not back yet”; callers must not treat 0 as permanent deletion.
typedef InstanceHandle (*DevToolsResolveAnchorFn)(const wchar_t* anchor);
typedef unsigned long long (*DevToolsWireOfFn)(InstanceHandle raw);
void DevToolsOverlay_SetAnchorBridge(DevToolsAnchorOfFn anchorOf, DevToolsResolveAnchorFn resolve, DevToolsWireOfFn wireOf);

// Comment editors shell out to the CLI so the CLI remains the only comment-store writer.
void DevToolsOverlay_SetCliExe(const wchar_t* path);
void DevToolsOverlay_SetGuestComments(const std::wstring& start, const std::wstring& binding, const std::wstring& epoch);
std::wstring DevToolsOverlay_GuestCommentsJson();
std::wstring DevToolsOverlay_GuestCommentToken(const std::wstring& operation, const std::wstring& revision);
// Tells the user the comment markers and count may be out of date. UI thread only.
void DevToolsOverlay_NoticeCommentsStale();
// Shows the toolbar and moves keyboard focus to it, as Ctrl+Shift+F12 does. UI thread only.
bool DevToolsOverlay_FocusToolbar();
bool DevToolsOverlay_ResolveComment(const std::wstring& id, const std::wstring& revision,
    std::function<void(int)> completed);
// Saves a comment on element through the in-app comment writer, for the inspector: id updates that comment, an
// empty id adds a new one. Returns the id written. completed gets 0 once it is saved, nonzero otherwise; it may
// run before this returns. UI thread only.
std::wstring DevToolsOverlay_AddComment(IInspectable* element, const std::wstring& text, const std::wstring& id,
    std::function<void(int)> completed);

// Persisted comments are keyed by stable id and optional rebuild-stable anchor.
struct DevToolsOverlayComment
{
    const wchar_t* id;
    const wchar_t* text;
    const wchar_t* anchor;
    const wchar_t* revision = nullptr;
};

// Replace pushed comments. An unversioned push keeps markers authored in this session by a racing add; an
// authoritative (store-generation-ordered) push owns the whole set, and local writer completions defer to it.
HRESULT DevToolsOverlay_SetComments(IXamlDiagnostics* diag, InstanceHandle root,
                               const DevToolsOverlayComment* items, size_t count, size_t* outPlaced, bool authoritative);


// The tap routes to its registered client or native window. False is logged locally;
// *error, when the callback sets it, is shown to the user.
typedef bool (*DevToolsInprocInspectFn)(std::wstring* error);
void DevToolsOverlay_SetInprocInspect(DevToolsInprocInspectFn fn);
// What an inspector open request asks for. UI thread only.
struct DevToolsInspectRequest
{
    InstanceHandle element = 0;   // the element to select; 0 keeps the last pick
    bool activate = true;         // false: an inspector already on screen is brought forward without focus
    bool comments = false;        // show the Comments pane
    bool settings = false;        // show Settings in the native window, not an external inspector
    bool record = false;          // open Performance and start or stop recording
};
void DevToolsOverlay_SetRecording(bool recording);
const DevToolsInspectRequest& DevToolsOverlay_InspectRequest();


// Precedence entries mirror DevToolsReadChainEntry without pulling wire-only fields into overlay ABI.
struct DevToolsCardChainEntry
{
    std::wstring source;
    std::wstring value;
    std::wstring file;
    unsigned int line = 0;
    bool winner = false;
};

// Card rows carry shared display/write metadata; empty write type means read-only.
struct DevToolsCardRow
{
    std::wstring name;
    std::wstring type;
    std::wstring value;
    std::wstring source;
    std::wstring valueType;
    std::wstring binding;
    std::wstring authored;
    std::wstring authoredKind;
    std::wstring authoredKey;
    std::wstring liveResourceKind;
    std::wstring liveResourceKey;
    std::vector<std::wstring> fields;
    std::vector<std::wstring> enumValues;
    std::wstring valueState;
    std::wstring editKind;
    std::vector<DevToolsCardChainEntry> chain;
    std::vector<DevToolsCardRow> children;
};

// Reads a live target IInspectable owned by the caller.
typedef bool (*DevToolsCardReadFn)(IInspectable* target, std::wstring* outType, std::wstring* outName,
                              std::vector<DevToolsCardRow>* outRows, std::wstring* outAuthoredState,
                              std::wstring* outAuthoredXaml);
// Reads TextBox text through diagnostics so the overlay needs no TextBox ABI.
typedef bool (*DevToolsCardReadInputFn)(IInspectable* input, std::wstring* outText);
void DevToolsOverlay_SetCardBridge(DevToolsCardReadFn read, DevToolsCardReadInputFn readInput);
// Bracket card insertion so card elements self-exclude by live handle.
typedef void (*DevToolsCardScopeFn)(int on);
void DevToolsOverlay_SetCardScope(DevToolsCardScopeFn scope);
// Freeze the census while async TextBox template parts appear and disappear.
typedef void (*DevToolsCardFreezeFn)(int on);
void DevToolsOverlay_SetCardFreeze(DevToolsCardFreezeFn freeze);

// Reads the selected raw handle’s source URI/position when instrumentation exists.
typedef bool (*DevToolsSourceReadFn)(InstanceHandle raw, std::wstring* outFile, unsigned int* outLine, unsigned int* outCol);
void DevToolsOverlay_SetSourceReader(DevToolsSourceReadFn read);
// Whether the element is one the developer declared in the project (not framework or template XAML), so a comment
// on it is linked to its declaration.
typedef bool (*DevToolsDeclaredFn)(InstanceHandle raw);
void DevToolsOverlay_SetDeclaredReader(DevToolsDeclaredFn read);
// Reads whether the window hosting `element` has a SystemBackdrop. Returns false when it cannot tell.
typedef bool (*DevToolsHostBackdropFn)(IInspectable* element, bool* hasBackdrop);
void DevToolsOverlay_SetHostBackdropReader(DevToolsHostBackdropFn read);

// The C# a Microsoft.UI.Reactor element was created by, for an element with no XAML declaration: the header line
// (`<Counter> · App.cs:35`), the file on disk and the statement at the call site. UI thread only; reads a cache.
struct DevToolsCSharpSourceInfo
{
    std::wstring label;    // the Reactor element: `<Counter>` for a component, its element kind (`VStack`) otherwise,
                           // followed by its C# name when it has one (`Button #incrementButton`)
    std::wstring name;     // the C# variable the element was assigned to, shown like an x:Name; empty when none
    std::wstring header;   // `<Counter> · App.cs:35`
    std::wstring path;     // the file on this machine, or the recorded path when it is not here
    unsigned int line = 0;
    std::wstring code;     // the statement, secrets redacted; empty when the file cannot be read here
    bool exact = true;     // false: the nearest Reactor element's call site, not this element's own
};
typedef bool (*DevToolsCSharpSourceReadFn)(InstanceHandle raw, DevToolsCSharpSourceInfo* out);
void DevToolsOverlay_SetCSharpSourceReader(DevToolsCSharpSourceReadFn read);

// Microsoft.UI.Reactor trace in the overlay. UI thread only.
// The pill's badge: Reactor render and swallowed errors and keyed-list warnings since launch.
void DevToolsOverlay_SetReactorProblems(unsigned int count);
// Shows the "Highlight updates" toggle when the app's Reactor reports component renders.
void DevToolsOverlay_SetHighlightUpdatesAvailable(bool available);
bool DevToolsOverlay_HighlightUpdatesOn();
// Called (UI thread) when the user turns highlight updates on or off, so the tap asks for render events.
typedef void (*DevToolsHighlightUpdatesFn)(bool on);
void DevToolsOverlay_SetHighlightUpdatesBridge(DevToolsHighlightUpdatesFn set);
// Outlines these just-rendered elements for a moment, when highlight updates is on.
void DevToolsOverlay_FlashRendered(const std::vector<InstanceHandle>& handles);

// `fromUserPick` is call-local state; protocol/window selections must not open the comment flyout.
void DevToolsOverlay_ShowBadgeForHandle(IXamlDiagnostics* diag, InstanceHandle target, bool fromUserPick = false);

// Arms the shared full-canvas picker on the UI thread; false means no catcher can deliver a pick.
bool DevToolsOverlay_ArmPick();

// Explicit cancel tears down the catcher and clears selection; idempotent on the UI thread.
void DevToolsOverlay_DisarmPick();

// One-shot completion removes the catcher without deselecting; call outside PointerReleased.
void DevToolsOverlay_CompleteOneShotPick();

// Pick-mode notifications come from the same UI-thread point that updates the overlay button.
using DevToolsPickModeFn = void (*)(bool armed);
void DevToolsOverlay_SetPickModeSink(DevToolsPickModeFn fn);
