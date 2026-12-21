// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

#include "DevToolsBindingRow.h"
#include "DevToolsPathSyntax.h"
#include "DevToolsProtocol.h"   // the tap's JSON reader; the agent's answer arrives as one compact JSON object
#include <algorithm>
#include <cwchar>
#include <utility>
#include <vector>

const wchar_t* DevToolsBindingRow_PendingText() { return L"Checking this binding\u2026"; }

DevToolsBindingRowView DevToolsBindingRow_FromJson(const std::wstring& json)
{
    DevToolsBindingRowView v;

    DevToolsJson j;
    if (json.empty() || !DevToolsJsonParse(json, j) || !j.IsObject()) {
        v.show = true;
        v.unavailable = true;
        v.headEmphasis = L"Diagnosis unavailable";
        v.subtitle = L"the app did not answer";
        return v;
    }

    const std::wstring state  = j.GetString(L"state");
    const std::wstring path   = j.GetString(L"path");
    const std::wstring seg    = j.GetString(L"segment");
    const std::wstring reason = j.GetString(L"reason");

    if (state == L"none") return v;

    v.show = true;

    if (state == L"evaluated" || state == L"ok") {
        v.headEmphasis = L"Path/type evaluation only";
        v.subtitle = reason.empty() ? L"Target freshness and change notifications were not checked." : reason;
        for (const auto* field : { L"sourceValue", L"resolvedValue", L"targetValue" }) {
            if (j.HasKey(field)) v.subtitle += L"  \u00b7  " + std::wstring(field) + L": " + j.GetString(field);
        }
        if (j.HasKey(L"targetUnavailable")) v.subtitle += L"  \u00b7  target unavailable: " + j.GetString(L"targetUnavailable");
        return v;
    }

    if (state == L"confirmation-required") {
        v.headEmphasis = L"Confirm owner-wide restore";
        v.subtitle = j.GetString(L"restoreOwner") + L": " + j.GetString(L"warning");
        if (j.HasKey(L"restoreDisclosure")) v.subtitle += L"  " + j.GetString(L"restoreDisclosure");
        return v;
    }

    if (state == L"bad-segment" || state == L"null-link") {
        DevToolsPath_SplitAroundSegment(path, seg, &v.head, &v.headEmphasis, &v.headTail);
        v.subtitle = reason;
        v.isFault = true;
        return v;
    }

    if (state == L"no-datacontext") {
        v.headEmphasis = L"No DataContext";
        v.subtitle = reason;
        v.isFault = true;
        return v;
    }

    if (state == L"threw") {
        v.headEmphasis = seg.empty() ? path : seg;
        v.subtitle = reason;
        v.isFault = true;
        return v;
    }

    if (state == L"silent") {
        v.headEmphasis = path.empty() ? std::wstring(L"the bound value") : path;
        std::wstring resolved = j.GetString(L"resolvedValue");
        std::wstring rtype    = j.GetString(L"resolvedType");
        std::wstring tprop    = j.GetString(L"targetProperty");
        std::wstring ttype    = j.GetString(L"targetType");
        v.subtitle = L"resolves to " + resolved;
        if (!rtype.empty()) v.subtitle += L" (" + rtype + L")";
        if (!tprop.empty() && !ttype.empty()) v.subtitle += L"  \u00b7  " + tprop + L" expects " + ttype;
        if (j.HasKey(L"sourceValue")) v.subtitle += L"  \u00b7  source: " + j.GetString(L"sourceValue");
        if (j.HasKey(L"targetValue")) v.subtitle += L"  \u00b7  target: " + j.GetString(L"targetValue");
        if (j.HasKey(L"targetUnavailable")) v.subtitle += L"  \u00b7  target unavailable: " + j.GetString(L"targetUnavailable");
        if (!reason.empty()) v.subtitle += L"  \u00b7  " + reason;
        v.isFault = false;
        return v;
    }

    v.suppressNativeWalk = j.GetString(L"nativeFallback") == L"False";
    v.unavailable = !v.suppressNativeWalk;
    v.headEmphasis = L"Diagnosis unavailable";
    v.subtitle = reason.empty() ? L"this app could not answer" : reason;
    return v;
}

DevToolsBindingSummary DevToolsBindingRow_Summary(const std::wstring& json)
{
    DevToolsBindingSummary s;
    DevToolsJson j;
    if (json.empty() || !DevToolsJsonParse(json, j) || !j.IsObject()) {
        s.status = L"Status unknown";
        s.reason = L"the app did not answer";
        return s;
    }
    const std::wstring state = j.GetString(L"state");
    const std::wstring path  = j.GetString(L"path");
    const std::wstring seg   = j.GetString(L"segment");
    const std::wstring mode  = j.GetString(L"mode");
    s.kind = j.GetString(L"kind");
    s.source = j.GetString(L"source");
    if (s.source.empty()) s.source = j.GetString(L"dataContextType");
    if (s.source.rfind(L"DataContext=", 0) == 0) s.source = s.source.substr(12) + L" (DataContext)";
    else if (!s.source.empty() && s.kind == L"{x:Bind}") s.source += L" (x:Bind owner)";
    s.pathMode = path.empty() ? std::wstring(L"(no path)") : path;
    if (!mode.empty()) s.pathMode += L" \u00b7 " + mode;
    s.value = j.HasKey(L"resolvedValue") ? j.GetString(L"resolvedValue") : j.GetString(L"sourceValue");

    if (state == L"none") { s.tone = DevToolsBindingTone::NotBound; s.status = L"Not bound"; return s; }
    if (state == L"evaluated" || state == L"ok") { s.tone = DevToolsBindingTone::Works; s.status = L"\u2713 Works"; return s; }
    if (state == L"silent") {
        const std::wstring rtype = j.GetString(L"resolvedType"), ttype = j.GetString(L"targetType");
        if (!rtype.empty() && !ttype.empty() && rtype != ttype) {
            s.tone = DevToolsBindingTone::Warning;
            s.status = L"\u26A0 Wrong type";
            s.reason = L"resolves to " + rtype + L", " + j.GetString(L"targetProperty") + L" expects " + ttype;
        } else {
            s.tone = DevToolsBindingTone::Works;
            s.status = L"\u2713 Works";
        }
        return s;
    }
    if (state == L"bad-segment" || state == L"null-link") {
        s.tone = DevToolsBindingTone::Broken;
        s.status = L"\u2715 Broken at " + (seg.empty() ? path : seg);
        const std::wstring why = j.GetString(L"reason");
        const size_t on = why.rfind(L" on ");
        s.reason = state == L"null-link" ? std::wstring(L"the value before it is null")
                 : on != std::wstring::npos ? L"not found on " + why.substr(on + 4)
                 : std::wstring(L"not found on the source");
        s.value.clear();
        return s;
    }
    if (state == L"no-datacontext") {
        s.tone = DevToolsBindingTone::Broken;
        s.status = L"\u2715 No DataContext";
        s.reason = L"nothing to bind to";
        s.value.clear();
        return s;
    }
    if (state == L"threw") {
        s.tone = DevToolsBindingTone::Broken;
        s.status = L"\u2715 " + (seg.empty() ? path : seg) + L" threw";
        s.reason = L"its getter threw an exception";
        s.value.clear();
        return s;
    }
    s.status = L"Status unknown";
    s.reason = j.GetString(L"reason");
    return s;
}

namespace {
struct LiveWrite
{
    unsigned long long wire = 0;
    std::wstring prop;
    bool valueKnown = false;
    std::wstring value;
    std::wstring resourceKind; // "themeResource" or "staticResource" when the edit assigned a resource
    std::wstring resourceKey;
    int theme = -1;            // the element's ActualTheme when `value` was recorded
};
std::vector<LiveWrite> g_liveWrites;

struct LiveBinding {
    unsigned long long wire = 0;
    std::wstring prop;
    std::wstring bindingId;
};
struct HeldOriginalBinding {
    unsigned long long wire = 0;
    std::wstring prop;
    bool live = false;
};
std::vector<LiveBinding> g_liveBindings;
std::vector<std::pair<unsigned long long, std::wstring>> g_capturedLiveBindings;
std::vector<HeldOriginalBinding> g_heldOriginalBindings;

std::vector<LiveWrite>::iterator FindLiveWrite(unsigned long long wire, const std::wstring& prop)
{
    return std::find_if(g_liveWrites.begin(), g_liveWrites.end(),
                        [&](const LiveWrite& w) { return w.wire == wire && w.prop == prop; });
}

std::vector<LiveBinding>::iterator FindLiveBinding(unsigned long long wire, const std::wstring& prop)
{
    return std::find_if(g_liveBindings.begin(), g_liveBindings.end(),
                        [&](const LiveBinding& b) { return b.wire == wire && b.prop == prop; });
}
}

void DevToolsBindingRow_NoteLiveWrite(unsigned long long wire, const std::wstring& prop)
{
    if (!wire) return;
    auto it = FindLiveWrite(wire, prop);
    if (it == g_liveWrites.end()) it = g_liveWrites.insert(g_liveWrites.end(), LiveWrite{ wire, prop });
    it->valueKnown = false;
    it->value.clear();
    it->resourceKind.clear();
    it->resourceKey.clear();
    it->theme = -1;
}

void DevToolsBindingRow_NoteLiveResourceWrite(unsigned long long wire, const std::wstring& prop, bool theme,
                                              const std::wstring& key)
{
    DevToolsBindingRow_NoteLiveWrite(wire, prop);
    const auto it = FindLiveWrite(wire, prop);
    if (it == g_liveWrites.end()) return;
    it->resourceKind = theme ? L"themeResource" : L"staticResource";
    it->resourceKey = key;
}

bool DevToolsBindingRow_LiveResource(unsigned long long wire, const std::wstring& prop, std::wstring* kind,
                                     std::wstring* key)
{
    const auto it = FindLiveWrite(wire, prop);
    if (it == g_liveWrites.end() || it->resourceKind.empty()) return false;
    if (kind) *kind = it->resourceKind;
    if (key) *key = it->resourceKey;
    return true;
}

void DevToolsBindingRow_ForgetLiveWrite(unsigned long long wire, const std::wstring& prop)
{
    const auto it = FindLiveWrite(wire, prop);
    if (it != g_liveWrites.end()) g_liveWrites.erase(it);
}

bool DevToolsBindingRow_WasWrittenLive(unsigned long long wire, const std::wstring& prop)
{
    return FindLiveWrite(wire, prop) != g_liveWrites.end();
}

bool DevToolsBindingRow_LiveWriteHolds(unsigned long long wire, const std::wstring& prop, const std::wstring& observed,
                                       int elementTheme, const std::function<bool()>& confirmThemeValue)
{
    const auto it = FindLiveWrite(wire, prop);
    if (it == g_liveWrites.end()) return false;
    if (!it->valueKnown) {
        it->valueKnown = true;
        it->value = observed;
        it->theme = elementTheme;
        return true;
    }
    if (it->resourceKind == L"themeResource" && it->theme >= 0 && elementTheme >= 0 && elementTheme != it->theme) {
        if (!confirmThemeValue || !confirmThemeValue()) {
            g_liveWrites.erase(it);
            return false;
        }
        it->value = observed; it->theme = elementTheme;
        return true;
    }
    if (it->value == observed) {
        if (elementTheme >= 0) it->theme = elementTheme;
        return true;
    }
    g_liveWrites.erase(it);
    return false;
}

void DevToolsBindingRow_NoteLiveBinding(unsigned long long wire, const std::wstring& prop,
                                        const std::wstring& bindingId)
{
    if (!wire || prop.empty() || bindingId.empty()) return;
    DevToolsBindingRow_ForgetLiveWrite(wire, prop);
    auto it = FindLiveBinding(wire, prop);
    if (it == g_liveBindings.end()) g_liveBindings.push_back(LiveBinding{ wire, prop, bindingId });
    else it->bindingId = bindingId;
}

void DevToolsBindingRow_ForgetLiveBinding(unsigned long long wire, const std::wstring& prop)
{
    const auto it = FindLiveBinding(wire, prop);
    if (it != g_liveBindings.end()) g_liveBindings.erase(it);
}

bool DevToolsBindingRow_HasLiveBinding(unsigned long long wire, const std::wstring& prop)
{
    return FindLiveBinding(wire, prop) != g_liveBindings.end();
}

bool DevToolsBindingRow_LiveBindingHolds(unsigned long long wire, const std::wstring& prop,
                                         const std::wstring& observedBindingId)
{
    const auto it = FindLiveBinding(wire, prop);
    if (it == g_liveBindings.end()) return false;
    if (!observedBindingId.empty() && it->bindingId == observedBindingId) return true;
    g_liveBindings.erase(it);
    return false;
}

void DevToolsBindingRow_NoteCapturedLiveBinding(unsigned long long wire, const std::wstring& prop, bool live)
{
    if (!wire || prop.empty()) return;
    const auto it = std::find_if(g_capturedLiveBindings.begin(), g_capturedLiveBindings.end(),
                                 [&](const auto& entry) { return entry.first == wire && entry.second == prop; });
    if (live) {
        if (it == g_capturedLiveBindings.end()) g_capturedLiveBindings.emplace_back(wire, prop);
    } else if (it != g_capturedLiveBindings.end()) {
        g_capturedLiveBindings.erase(it);
    }
}

bool DevToolsBindingRow_CapturedWasLiveBinding(unsigned long long wire, const std::wstring& prop)
{
    return std::find_if(g_capturedLiveBindings.begin(), g_capturedLiveBindings.end(),
                        [&](const auto& entry) { return entry.first == wire && entry.second == prop; }) !=
           g_capturedLiveBindings.end();
}

void DevToolsBindingRow_NoteHeldOriginalLiveBinding(unsigned long long wire, const std::wstring& prop, bool live,
                                                    bool keepExisting)
{
    if (!wire || prop.empty()) return;
    const auto it = std::find_if(g_heldOriginalBindings.begin(), g_heldOriginalBindings.end(),
                                 [&](const HeldOriginalBinding& entry) { return entry.wire == wire && entry.prop == prop; });
    if (it == g_heldOriginalBindings.end()) {
        g_heldOriginalBindings.push_back(HeldOriginalBinding{ wire, prop, live });
    } else if (!keepExisting) {
        it->live = live;
    }
}

void DevToolsBindingRow_ForgetHeldOriginalLiveBinding(unsigned long long wire, const std::wstring& prop)
{
    const auto it = std::find_if(g_heldOriginalBindings.begin(), g_heldOriginalBindings.end(),
                                 [&](const HeldOriginalBinding& entry) { return entry.wire == wire && entry.prop == prop; });
    if (it != g_heldOriginalBindings.end()) g_heldOriginalBindings.erase(it);
}

bool DevToolsBindingRow_TakeHeldOriginalLiveBinding(unsigned long long wire, const std::wstring& prop,
                                                    bool* hadHeldOriginal)
{
    if (hadHeldOriginal) *hadHeldOriginal = false;
    const auto it = std::find_if(g_heldOriginalBindings.begin(), g_heldOriginalBindings.end(),
                                 [&](const HeldOriginalBinding& entry) { return entry.wire == wire && entry.prop == prop; });
    if (it == g_heldOriginalBindings.end()) return false;
    const bool live = it->live;
    g_heldOriginalBindings.erase(it);
    if (hadHeldOriginal) *hadHeldOriginal = true;
    return live;
}

bool DevToolsBindingRow_ApplyLiveOverride(DevToolsBindingSummary& summary, bool writtenLive, const std::wstring& shown)
{
    if (!writtenLive || summary.tone != DevToolsBindingTone::Works || summary.value == shown) return false;
    summary.tone = DevToolsBindingTone::Warning;
    summary.status = L"Overridden by a live edit";
    summary.reason = L"until you restore the binding or restart the app";
    return true;
}

std::wstring DevToolsBindingRow_SpokenStatus(const std::wstring& status)
{
    for (const wchar_t* glyph : { L"\u2713 ", L"\u2715 ", L"\u26A0 " })
        if (status.rfind(glyph, 0) == 0) return status.substr(wcslen(glyph));
    return status;
}

bool DevToolsBindingRow_ShowsReplaced(const DevToolsBindingSummary& summary, bool replacedHere, bool writtenLive)
{
    if (replacedHere) return true;
    return writtenLive && (summary.tone == DevToolsBindingTone::NotBound || summary.tone == DevToolsBindingTone::Unknown);
}