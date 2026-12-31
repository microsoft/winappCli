// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

#pragma once

#include <string>
#include <functional>

struct DevToolsBindingRowView {
    bool show = false;

    bool isFault = false;

    std::wstring head;
    std::wstring headEmphasis;
    std::wstring headTail;

    std::wstring subtitle;

    bool unavailable = false;
    bool suppressNativeWalk = false;
};

DevToolsBindingRowView DevToolsBindingRow_FromJson(const std::wstring& json);

const wchar_t* DevToolsBindingRow_PendingText();

enum class DevToolsBindingTone { Unknown, Works, Broken, Warning, NotBound };

// A diagnosis reduced to a few labelled lines. The engine's caveats stay in the JSON.
struct DevToolsBindingSummary {
    DevToolsBindingTone tone = DevToolsBindingTone::Unknown;
    std::wstring status;   // "\u2713 Works", "\u2715 Broken at Titel", ...
    std::wstring reason;   // a few words, empty when the status says it all
    std::wstring source;   // the DataContext type or the x:Bind owner
    std::wstring pathMode; // "Greeting \u00b7 OneWay"
    std::wstring value;    // the resolved value
    std::wstring kind;     // "{x:Bind}" or "{Binding}"
};

DevToolsBindingSummary DevToolsBindingRow_Summary(const std::wstring& json);

// Properties changed with a live edit, per element wire. An {x:Bind} keeps reporting its source value after one,
// so the edit is the evidence that what the app shows is no longer the binding's value. UI thread only.
void DevToolsBindingRow_NoteLiveWrite(unsigned long long wire, const std::wstring& prop);
void DevToolsBindingRow_ForgetLiveWrite(unsigned long long wire, const std::wstring& prop);
bool DevToolsBindingRow_WasWrittenLive(unsigned long long wire, const std::wstring& prop);
// A live edit that assigned {ThemeResource key} (theme) or {StaticResource key}. The runtime keeps only the resolved
// value, so this is the only record of which key DevTools assigned.
void DevToolsBindingRow_NoteLiveResourceWrite(unsigned long long wire, const std::wstring& prop, bool theme,
                                              const std::wstring& key);
// The kind ("themeResource"/"staticResource") and key of a live resource edit that is still remembered.
bool DevToolsBindingRow_LiveResource(unsigned long long wire, const std::wstring& prop, std::wstring* kind,
                                     std::wstring* key);
// Whether the live edit still owns the value. The first read after an edit records the value it observes; a later
// read that observes anything else means the app wrote its own value, so the edit is forgotten for good. A
// {ThemeResource} edit survives a theme change only when the caller confirms the current resource value.
bool DevToolsBindingRow_LiveWriteHolds(unsigned long long wire, const std::wstring& prop, const std::wstring& observed,
                                       int elementTheme = -1, const std::function<bool()>& confirmThemeValue = {});

// Bindings installed by DevTools (Binding.install or the DevTools window), keyed by the runtime binding expression
// handle. Tracked separately from local/resource live writes so binding diagnosis does not mistake a live binding
// for a local override. UI thread only.
void DevToolsBindingRow_NoteLiveBinding(unsigned long long wire, const std::wstring& prop,
                                        const std::wstring& bindingId);
void DevToolsBindingRow_ForgetLiveBinding(unsigned long long wire, const std::wstring& prop);
bool DevToolsBindingRow_HasLiveBinding(unsigned long long wire, const std::wstring& prop);
bool DevToolsBindingRow_LiveBindingHolds(unsigned long long wire, const std::wstring& prop,
                                         const std::wstring& observedBindingId);
void DevToolsBindingRow_NoteCapturedLiveBinding(unsigned long long wire, const std::wstring& prop, bool live);
bool DevToolsBindingRow_CapturedWasLiveBinding(unsigned long long wire, const std::wstring& prop);
void DevToolsBindingRow_NoteHeldOriginalLiveBinding(unsigned long long wire, const std::wstring& prop, bool live,
                                                    bool keepExisting = false);
void DevToolsBindingRow_ForgetHeldOriginalLiveBinding(unsigned long long wire, const std::wstring& prop);
bool DevToolsBindingRow_TakeHeldOriginalLiveBinding(unsigned long long wire, const std::wstring& prop,
                                                    bool* hadHeldOriginal);

// Turns a working summary into "Overridden by a live edit" when a live edit put a different value on screen than
// the binding resolves to. Returns whether it did.
bool DevToolsBindingRow_ApplyLiveOverride(DevToolsBindingSummary& summary, bool writtenLive, const std::wstring& shown);

// Whether a binding the XAML declares has been replaced by a local value. Only evidence counts: an edit that replaced
// it, or the runtime reporting no binding. An unanswered diagnosis (no managed agent) is not evidence.
bool DevToolsBindingRow_ShowsReplaced(const DevToolsBindingSummary& summary, bool replacedHere, bool writtenLive);

// The status as a screen reader should say it: "\u2713 Works" -> "Works".
std::wstring DevToolsBindingRow_SpokenStatus(const std::wstring& status);
