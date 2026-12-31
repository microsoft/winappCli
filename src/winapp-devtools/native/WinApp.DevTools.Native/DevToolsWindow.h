// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

#pragma once

#include <unknwn.h>
#include <inspectable.h>
#include <xamlom.h>
#include <string>
#include <vector>
#include <utility>
#include <functional>
#include "DevToolsOverlay.h"
#include "DevToolsRead.h"
#include "DevToolsWriteGate.h"

// Node handles are opaque generation-stamped wires; callbacks must re-resolve them before live reads.
struct DevToolsWindowNode
{
    InstanceHandle handle = 0;
    std::wstring   name;
    std::wstring   type;
    int            depth = 0;
    std::wstring   preview;
    std::wstring   searchText;
    bool           previewRead = false;
    std::wstring   sourceUri;
    // Set when a Microsoft.UI.Reactor element produced this control: what the row shows instead of the WinUI type
    // (`<Counter>` for a component, the element kind when it differs) and its C# call site (`App.cs:35`).
    std::wstring   reactorLabel;
    std::wstring   reactorSource;
    // The path of keys, C# names and components that leads to this Reactor element, wherever Reactor renders it.
    std::wstring   reactorId;
};

using DevToolsWindowRowsFn      = std::function<void(InstanceHandle wire, std::wstring& outType,
                                                std::wstring& outName, std::vector<DevToolsCardRow>& outRows,
                                                std::wstring& outAuthoredState, std::wstring& outAuthoredXaml)>;
using DevToolsWindowReadInputFn = std::function<bool(IInspectable* box, std::wstring& outText)>;
// Write outcome distinguishes failure, binding-replace refusal, and confirmed data loss.
using DevToolsWindowWriteFn     = std::function<DevToolsWriteOutcome(InstanceHandle wire, const std::wstring& prop,
                                                           const std::wstring& type, const std::wstring& value,
                                                           bool confirmBindingReplace, std::wstring* reason)>;
// clearFn - reset one curated property to its inherited/default value on the node (IVisualTreeService::
// ClearProperty). Returns false on a stale handle or if the property index cannot be resolved.
using DevToolsWindowClearFn     = std::function<bool(InstanceHandle wire, const std::wstring& prop)>;

// Preflight refusals never write. An unconfirmed write may be the app's replacement value.
inline constexpr HRESULT kResourceNotInScope = HRESULT_FROM_WIN32(ERROR_RESOURCE_NAME_NOT_FOUND);
inline constexpr HRESULT kResourceWriteUnsafe = HRESULT_FROM_WIN32(ERROR_NOT_SUPPORTED);
inline constexpr HRESULT kResourceLookupFailed = HRESULT_FROM_WIN32(ERROR_READ_FAULT);
inline constexpr HRESULT kResourceWriteUnconfirmed = HRESULT_FROM_WIN32(ERROR_WRITE_FAULT);
using DevToolsWindowResolveFn   = std::function<HRESULT(InstanceHandle wire, const std::wstring& prop,
                                                const std::wstring& resourceName, bool asTheme)>;

using DevToolsWindowBindFn      = std::function<bool(InstanceHandle wire, const std::wstring& op,
                                                const std::wstring& prop, const std::wstring& payload,
                                                const std::wstring& mode, std::wstring* outJson)>;

using DevToolsWindowSourceFn    = std::function<bool(InstanceHandle wire, std::wstring& outFile,
                                                unsigned int& outLine, unsigned int& outCol)>;

using DevToolsWindowLayout = DevToolsReadLayout;
using DevToolsWindowLayoutFn    = std::function<bool(InstanceHandle wire, DevToolsWindowLayout& out)>;

using DevToolsWindowHighlightFn = std::function<void(InstanceHandle /*wire; 0 = clear*/, bool /*select*/)>;

using DevToolsWindowWireLiveFn  = std::function<bool(InstanceHandle /*wire*/)>;

using DevToolsWindowCensusCountFn = std::function<size_t()>;

using DevToolsWindowSnapshotFn = std::function<void(std::vector<DevToolsWindowNode>& outNodes, size_t& outCensusTotal)>;

using DevToolsWindowPreviewFn = std::function<void(std::vector<DevToolsWindowNode>& nodes,
                                             const std::vector<size_t>& indices)>;

// Open/close and every live XAML read must run on the app UI thread.
HRESULT DevToolsWindow_Open(IXamlDiagnostics* diag,
                       const std::vector<DevToolsWindowNode>& nodes,
                       size_t censusTotal,
                       DevToolsWindowRowsFn rowsFn,
                       DevToolsWindowReadInputFn readInputFn,
                       DevToolsWindowWriteFn writeFn,
                       DevToolsWindowClearFn clearFn,
                       DevToolsWindowResolveFn resolveFn,
                       DevToolsWindowBindFn bindFn,
                       DevToolsWindowSourceFn sourceFn,
                       DevToolsWindowLayoutFn layoutFn,
                       DevToolsWindowHighlightFn highlightFn,
                       DevToolsWindowWireLiveFn wireLiveFn,
                       DevToolsWindowCensusCountFn censusCountFn,
                       DevToolsWindowSnapshotFn snapshotFn,
                       DevToolsWindowPreviewFn previewFn,
                       DevToolsSeedFn seed,
                       InstanceHandle preselectWire = 0,
                       std::wstring* errorMessage = nullptr);

HRESULT DevToolsWindow_Close();

bool DevToolsWindow_IsOpen();

// True when Just my XAML has been turned off in the inspector (it stays off while the window is hidden). UI thread only.
bool DevToolsWindow_ShowsFrameworkRows();


struct DevToolsWindowComment
{
    std::wstring id;
    std::wstring text;
    std::wstring status;
    std::wstring element;
    std::wstring file;
    std::wstring uri;
    std::wstring anchor;
    unsigned int line = 0;
    std::wstring revision;
};

// Snapshot the pushed comment set. Returns false when no set has been pushed (nothing to show yet).
using DevToolsWindowCommentsFn = std::function<bool(std::vector<DevToolsWindowComment>* /*out*/)>;

// Resolve a comment's live anchor to a WIRE handle for selection, or 0 when its element isn't realized right
// now, which is a normal answer (another page, a virtualized item), not a failure.
using DevToolsWindowAnchorWireFn = std::function<InstanceHandle(const wchar_t* /*anchor*/)>;

using DevToolsWindowCommentResolveFn = std::function<bool(const wchar_t* /*id*/, std::function<void(int)> /*completed*/)>;

// Register the comment bridge. Safe to call before or after DevToolsWindow_Open; the view is empty (and says so)
// until it is registered. UI thread only.
// How many resolved comments the project has. They are not pushed as comments; the Comments pane counts them.
void DevToolsWindow_SetResolvedCommentCount(size_t resolved);

void DevToolsWindow_SetCommentBridge(DevToolsWindowCommentsFn commentsFn,
                                DevToolsWindowAnchorWireFn anchorWireFn,
                                DevToolsWindowCommentResolveFn resolveFn);

// Worker-only native walk callback; implementation marshals to the app UI thread.
// Empty tryPath diagnoses the installed path, nonempty validates a proposed path.
using DevToolsWindowWalkFn = std::function<bool(InstanceHandle wire, const std::wstring& prop,
                                           const std::wstring& tryPath, std::wstring* outJson)>;
void DevToolsWindow_SetPathWalk(DevToolsWindowWalkFn walkFn);

// Worker-only: ask the managed agent a Reactor question about one element (reactorcomponent, reactorelement,
// reactorsetstate, reactorinvoke, reactorrenders). Feeds the property pane's Reactor section.
using DevToolsWindowReactorAskFn = std::function<bool(InstanceHandle wire, const std::wstring& op, const std::wstring& arg,
                                                      const std::wstring& value, std::wstring* out)>;
void DevToolsWindow_SetReactorAsk(DevToolsWindowReactorAskFn askFn);
// UI thread: called with true when the window is shown and false when it is hidden, closed or torn down (possibly
// more than once). The Reactor section's render counts run only while it is shown.
void DevToolsWindow_SetShownChanged(std::function<void(bool shown)> shownFn);

// UI thread: the References section markup for an element (LabeledBy, DescribedBy, FlowsTo, FlowsFrom, XYFocus* from and to it),
// or empty when it has none. See DevToolsReferences.h.
using DevToolsWindowReferencesFn = std::function<std::wstring(InstanceHandle wire)>;
void DevToolsWindow_SetReferences(DevToolsWindowReferencesFn referencesFn);
// Worker thread: References lines that can only be read off the UI thread (Reactor targets that aren't shown yet), as a
// StackPanel to append to the section, with its header when `withHeader`; empty when there are none.
using DevToolsWindowPendingReferencesFn = std::function<std::wstring(InstanceHandle wire, bool withHeader)>;
void DevToolsWindow_SetPendingReferences(DevToolsWindowPendingReferencesFn pendingFn);

// "Just my code" counts elements authored outside XAML (Microsoft.UI.Reactor call sites) through `authoredFn`, asked
// per wire. `refreshFn` is called (on the UI thread, must not block) whenever the tree is re-read, so the owner can
// refresh what `authoredFn` knows and then call DevToolsWindow_Reclassify. UI thread only.
using DevToolsWindowAuthoredFn = std::function<bool(InstanceHandle /*wire*/)>;
// `namesSinceFn` returns a check for later: whether the names of those elements have been read since it was called.
void DevToolsWindow_SetCodeAuthored(DevToolsWindowAuthoredFn authoredFn, std::function<void()> refreshFn,
                                    std::function<std::function<bool()>()> namesSinceFn);

// Re-run "Just my code" over the rows after the authored set changed. UI thread only; a no-op when closed.
void DevToolsWindow_Reclassify();
// The latest description changed nothing, so the names the rows show are current. UI thread only.
void DevToolsWindow_NamesCurrent();
// The user or a client chose this control, whether or not the window is open. `namesCurrent`: whether the rows show the
// latest names. When they do not, they may show the control under another element's name, so the selection stays on the
// control instead of following that name. UI thread only.
void DevToolsWindow_NotePick(InstanceHandle wire, bool namesCurrent);
// The window moved its selection from one wire to another because the selected Reactor element is in another control now.
// UI thread only.
void DevToolsWindow_SetSelectionMoved(std::function<void(InstanceHandle from, InstanceHandle to)> movedFn);

// The live element behind a wire handle (null when it is gone; the caller releases it), so the pane can follow its
// property changes, and a read of just the named properties' values. UI thread only.
using DevToolsWindowElementFn = IInspectable* (*)(InstanceHandle wire);
using DevToolsWindowValuesFn = bool (*)(InstanceHandle wire, const std::vector<std::wstring>& names,
                                        std::vector<DevToolsCardRow>* rows);
void DevToolsWindow_SetElementResolver(DevToolsWindowElementFn element, DevToolsWindowValuesFn values);

void DevToolsWindow_RefreshComments();
// Switches an open inspector to its Comments pane. UI thread only.
void DevToolsWindow_ShowComments();
void DevToolsWindow_ShowSettings();
// Brings an inspector that is on screen to the front without taking focus. False when it is closed or hidden.
bool DevToolsWindow_RevealWithoutFocus();

bool DevToolsWindow_OnPicked(InstanceHandle wire, bool releaseCommit);
// Re-reads the properties pane when `wire` is the element it shows and no edit would be lost. UI thread only.
void DevToolsWindow_RereadSelection(InstanceHandle wire);
// Re-reads the selected element's properties (its Reactor state changed). UI thread only.
void DevToolsWindow_RereadCurrentSelection();

void DevToolsWindow_OnPickModeChanged(bool armed);

void DevToolsWindow_OnFocusChanged(InstanceHandle wire);

bool DevToolsWindow_OwnsElement(IInspectable* element);
