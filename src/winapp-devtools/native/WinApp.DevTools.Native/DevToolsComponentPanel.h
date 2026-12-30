// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
//
// The Reactor "Component" section of the inspector's property pane: the props,
// hooks (with an editor for each settable state value), contexts and event handlers of the component that renders the
// selected element. The data comes from the managed agent (Reactor.component and Reactor.element), which needs the UI
// thread, so it is fetched on a worker and applied back on the dispatcher.
#pragma once

#include <algorithm>
#include <atomic>
#include <chrono>
#include <cwchar>
#include <cwctype>
#include <functional>
#include <memory>
#include <string>
#include <thread>
#include <vector>

#include "DevToolsProtocol.h"
#include "DevToolsText.h"

struct DevToolsComponentHook
{
    int index = 0;
    std::wstring name;                          // the C# variable the hook was assigned to, when Reactor recorded it
    std::wstring kind, type, value, context;
    bool editable = false;
    bool redacted = false;
};

struct DevToolsComponentHandler
{
    std::wstring name, method, site;
    bool invokable = false;
};

// How often the component rendered while the inspector was open, and why (Reactor.renders through the agent).
struct DevToolsComponentRenders
{
    std::wstring state;                                    // ok, off (not counting yet), unsupported; empty: no answer
    long long count = 0;
    std::vector<std::pair<std::wstring, long long>> recent; // reason, elapsed microseconds; newest first
};

struct DevToolsComponentView
{
    bool ok = false;
    bool exact = true;                          // the component is mounted at the element, not an ancestor
    std::wstring problem;                       // why there is no component to show
    std::wstring name, kind, defined, declared; // `<Counter>`, `class component`, `App.cs:71 (Counter.Render)`, `App.cs:44`
    bool stale = false;
    bool hasProps = false;
    std::wstring propsType;
    std::vector<std::pair<std::wstring, std::wstring>> props;
    std::vector<DevToolsComponentHook> hooks;
    std::vector<std::pair<std::wstring, std::wstring>> contexts;
    std::vector<DevToolsComponentHandler> handlers;
    std::vector<std::pair<std::wstring, std::wstring>> themeBindings; // property, resource key (ThemeRef)
    DevToolsComponentRenders renders;
};

// Brushes the markup uses: overlay palette colors or {ThemeResource ...} references.
struct DevToolsComponentColors
{
    std::wstring text, textDim, accent, caution;
};

inline std::wstring DevToolsComponentLeaf(const std::wstring& path, long long line)
{
    const size_t slash = path.find_last_of(L"\\/");
    std::wstring leaf = slash == std::wstring::npos ? path : path.substr(slash + 1);
    return line > 0 ? leaf + L":" + std::to_wstring(line) : leaf;
}

// A WinUI property the element's C# sets: a record property (`TextField(..., Width: 320)`) or a modifier (`.Width(320)`).
struct DevToolsReactorOwnedProperty
{
    std::wstring property, name, value;
    bool modifier = false;
    bool redacted = false;
    bool operator==(const DevToolsReactorOwnedProperty& o) const
    {
        return property == o.property && name == o.name && value == o.value && modifier == o.modifier && redacted == o.redacted;
    }
};

// What the selected element's own C# says about its properties (Reactor.element), so the property pane can say where a
// value comes from the way `winapp devtools get-property` does. Empty for a control no Reactor element created.
struct DevToolsReactorElementFacts
{
    std::wstring element;                       // the Reactor element kind: Button, TextField ...
    std::wstring site;                          // the call site: `App.cs:23`
    std::wstring renderedBy;                    // the component whose re-render reapplies the C# values
    std::vector<DevToolsReactorOwnedProperty> owned;
    std::vector<std::pair<std::wstring, std::wstring>> themes; // property, resource key (ThemeRef)
    bool operator==(const DevToolsReactorElementFacts& o) const
    {
        return element == o.element && site == o.site && renderedBy == o.renderedBy && owned == o.owned && themes == o.themes;
    }

    bool Empty() const { return owned.empty() && themes.empty(); }

    // The same properties set the same way, whatever their current values: what decides how the pane's rows read.
    bool SameShape(const DevToolsReactorElementFacts& o) const
    {
        if (element != o.element || site != o.site || renderedBy != o.renderedBy || themes != o.themes ||
            owned.size() != o.owned.size())
            return false;
        for (size_t i = 0; i < owned.size(); ++i) {
            const auto& a = owned[i];
            const auto& b = o.owned[i];
            if (a.property != b.property || a.name != b.name || a.modifier != b.modifier || a.redacted != b.redacted) return false;
        }
        return true;
    }

    const DevToolsReactorOwnedProperty* OwnerOf(const std::wstring& property) const
    {
        for (const auto& o : owned)
            if (_wcsicmp(o.property.c_str(), property.c_str()) == 0) return &o;
        return nullptr;
    }

    std::wstring ThemeOf(const std::wstring& property) const
    {
        for (const auto& [p, key] : themes)
            if (_wcsicmp(p.c_str(), property.c_str()) == 0) return key;
        return {};
    }

    // The DERIVED FROM line: `ThemeRef TextFillColorSecondaryBrush  ·  App.cs:40`, `.Width(320)  ·  App.cs:23`.
    std::wstring Origin(const std::wstring& property) const
    {
        std::wstring body;
        if (const std::wstring key = ThemeOf(property); !key.empty()) {
            body = L"ThemeRef " + key;
        } else if (const auto* o = OwnerOf(property)) {
            const std::wstring value = o->redacted ? std::wstring(L"<redacted>") : o->value;
            body = o->modifier ? L"." + o->name + L"(" + value + L")"
                               : (element.empty() ? std::wstring() : element + L" ") + o->name + L" = " + value;
        } else {
            return {};
        }
        return site.empty() ? body : body + L"  \u00B7  " + site;
    }

    // The one line an edit of a C#-set property is followed by; the CLI's set-property prints the same.
    std::wstring OwnedWarning(const std::wstring& property) const
    {
        if (!OwnerOf(property)) return {};
        return property + L" is set in C#" + (site.empty() ? std::wstring() : L" (" + site + L")") +
            L"; Reactor reapplies its C# value when " + (renderedBy.empty() ? std::wstring(L"its component") : L"<" + renderedBy + L">") +
            L" re-renders with a changed value.";
    }
};

inline DevToolsReactorElementFacts DevToolsReactorElementFacts_Parse(const std::wstring& elementJson)
{
    DevToolsReactorElementFacts facts;
    DevToolsJson e;
    if (!DevToolsJsonParse(elementJson, e) || !e.IsObject() || e.GetString(L"state") != L"ok" || !e.GetBool(L"tagged", false))
        return facts;
    facts.element = e.GetString(L"element");
    const std::wstring file = e.GetString(L"fileOnDisk", e.GetString(L"file"));
    if (!file.empty()) facts.site = DevToolsComponentLeaf(file, e.GetInt(L"line", 0));
    facts.renderedBy = e.GetString(L"owner");
    if (facts.renderedBy.empty())
        if (const DevToolsJson* component = e.Find(L"component"); component && component->IsObject())
            facts.renderedBy = component->GetString(L"name");
    auto read = [&](const wchar_t* member, const wchar_t* nameField, bool modifier) {
        const DevToolsJson* items = e.Find(member);
        if (!items || items->type != DevToolsJsonType::Array) return;
        for (const auto& item : items->arr) {
            if (!item.IsObject() || item.GetString(L"property").empty()) continue;
            DevToolsReactorOwnedProperty owned;
            owned.property = item.GetString(L"property");
            owned.name = item.GetString(nameField, owned.property);
            owned.value = item.GetString(L"value");
            owned.modifier = modifier;
            owned.redacted = item.GetBool(L"redacted", false);
            facts.owned.push_back(std::move(owned));
        }
    };
    read(L"props", L"name", false);
    read(L"modifiers", L"modifier", true);
    if (const DevToolsJson* bindings = e.Find(L"themeBindings"); bindings && bindings->type == DevToolsJsonType::Array) {
        for (const auto& b : bindings->arr) {
            if (!b.IsObject() || b.GetString(L"property").empty() || b.GetString(L"resourceKey").empty()) continue;
            facts.themes.emplace_back(b.GetString(L"property"), b.GetString(L"resourceKey"));
        }
    }
    return facts;
}

// Reads Reactor.component (and, for handlers, Reactor.element) answers into what the section shows.
inline DevToolsComponentView DevToolsComponentPanel_Parse(const std::wstring& componentJson, const std::wstring& elementJson)
{
    DevToolsComponentView view;
    DevToolsJson c;
    if (!DevToolsJsonParse(componentJson, c) || !c.IsObject()) {
        view.problem = L"The app did not describe this component.";
        return view;
    }
    const std::wstring state = c.GetString(L"state");
    if (state == L"none") { view.problem = L"No Reactor component renders this element."; return view; }
    if (state == L"absent") { view.problem = L"This app does not use Microsoft.UI.Reactor."; return view; }
    if (state != L"ok") {
        view.problem = L"Component state is unavailable: " + c.GetString(L"reason", L"the managed DevTools agent did not answer") + L".";
        return view;
    }
    view.ok = true;
    view.exact = c.GetBool(L"exact", true);
    if (const DevToolsJson* component = c.Find(L"component"); component && component->IsObject()) {
        view.name = component->GetString(L"name");
        const std::wstring kind = component->GetString(L"kind");
        view.kind = (component->GetBool(L"isRoot", false) ? L"root " : L"") +
            std::wstring(kind == L"function" ? L"function component" : kind == L"memo" ? L"memo component" : L"class component");
    }
    if (const DevToolsJson* d = c.Find(L"definition"); d && d->IsObject()) {
        const std::wstring file = d->GetString(L"fileOnDisk", d->GetString(L"file"));
        view.defined = DevToolsComponentLeaf(file, d->GetInt(L"line", 0));
        if (!d->GetString(L"method").empty()) view.defined += L" (" + d->GetString(L"method") + L")";
        view.stale = d->GetBool(L"stale", false);
    }
    if (const DevToolsJson* d = c.Find(L"declared"); d && d->IsObject())
        view.declared = DevToolsComponentLeaf(d->GetString(L"fileOnDisk", d->GetString(L"file")), d->GetInt(L"line", 0));
    if (const DevToolsJson* p = c.Find(L"props"); p && p->IsObject()) {
        view.hasProps = true;
        view.propsType = p->GetString(L"type");
        if (const DevToolsJson* values = p->Find(L"values"); values && values->type == DevToolsJsonType::Array)
            for (const auto& v : values->arr) view.props.emplace_back(v.GetString(L"name"), v.GetString(L"value"));
    }
    if (const DevToolsJson* hooks = c.Find(L"hooks"); hooks && hooks->type == DevToolsJsonType::Array) {
        for (const auto& h : hooks->arr) {
            DevToolsComponentHook hook;
            hook.index = static_cast<int>(h.GetInt(L"index", 0));
            hook.name = h.GetString(L"name");
            hook.kind = h.GetString(L"kind");
            hook.type = h.GetString(L"type");
            hook.value = h.GetString(L"value");
            hook.context = h.GetString(L"context");
            hook.editable = h.GetBool(L"editable", false);
            hook.redacted = h.GetBool(L"redacted", false);
            view.hooks.push_back(std::move(hook));
        }
    }
    if (const DevToolsJson* contexts = c.Find(L"contexts"); contexts && contexts->type == DevToolsJsonType::Array)
        for (const auto& x : contexts->arr) view.contexts.emplace_back(x.GetString(L"name"), x.GetString(L"value"));

    DevToolsJson e;
    if (DevToolsJsonParse(elementJson, e) && e.IsObject()) {
        if (const DevToolsJson* bindings = e.Find(L"themeBindings"); bindings && bindings->type == DevToolsJsonType::Array)
            for (const auto& b : bindings->arr) view.themeBindings.emplace_back(b.GetString(L"property"), b.GetString(L"resourceKey"));
        if (const DevToolsJson* handlers = e.Find(L"handlers"); handlers && handlers->type == DevToolsJsonType::Array) {
            for (const auto& h : handlers->arr) {
                DevToolsComponentHandler handler;
                handler.name = h.GetString(L"event");
                handler.method = h.GetString(L"method");
                handler.invokable = h.GetBool(L"invokable", false);
                if (!h.GetString(L"file").empty()) handler.site = DevToolsComponentLeaf(h.GetString(L"file"), h.GetInt(L"line", 0));
                view.handlers.push_back(std::move(handler));
            }
        }
    }
    return view;
}

// Reads a reactorrenders answer. A state other than ok, off or unsupported (no component, no agent) leaves it empty.
inline DevToolsComponentRenders DevToolsComponentRenders_Parse(const std::wstring& json)
{
    DevToolsComponentRenders renders;
    DevToolsJson r;
    if (!DevToolsJsonParse(json, r) || !r.IsObject()) return renders;
    const std::wstring state = r.GetString(L"state");
    if (state != L"ok" && state != L"off" && state != L"unsupported") return renders;
    renders.state = state;
    renders.count = r.GetInt(L"count", 0);
    if (const DevToolsJson* recent = r.Find(L"recent"); recent && recent->type == DevToolsJsonType::Array)
        for (const auto& item : recent->arr)
            if (item.IsObject()) renders.recent.emplace_back(item.GetString(L"reason"), item.GetInt(L"elapsedUs", 0));
    return renders;
}

// One render as the section shows it: `state 420 µs`, `props 1.3 ms`, `hot reload 12.0 ms`.
inline std::wstring DevToolsComponentRenderText(const std::wstring& reason, long long elapsedUs)
{
    std::wstring took;
    if (elapsedUs < 1000) {
        took = std::to_wstring((std::max)(0LL, elapsedUs)) + L" \u00B5s";
    } else {
        wchar_t ms[32];
        swprintf_s(ms, L"%.1f ms", static_cast<double>(elapsedUs) / 1000.0);
        took = ms;
    }
    return (reason == L"hotReload" ? std::wstring(L"hot reload") : reason) + L" " + took;
}

// The section's two render lines: the count with the last render, and the renders before it. Empty when there is
// nothing to show.
inline std::pair<std::wstring, std::wstring> DevToolsComponentRenders_Text(const DevToolsComponentRenders& r)
{
    if (r.state == L"unsupported") return { L"This version of Microsoft.UI.Reactor doesn't report renders.", {} };
    if (r.state == L"off") return { L"Counting renders\u2026", {} };
    if (r.state != L"ok") return {};
    if (r.count == 0 || r.recent.empty()) return { L"No renders since the inspector opened.", {} };
    std::wstring summary = std::to_wstring(r.count) + (r.count == 1 ? L" render" : L" renders") +
        L" since the inspector opened \u00B7 last: " + DevToolsComponentRenderText(r.recent[0].first, r.recent[0].second);
    std::wstring earlier;
    for (size_t i = 1; i < r.recent.size(); ++i)
        earlier += (earlier.empty() ? L"Before: " : L" \u00B7 ") + DevToolsComponentRenderText(r.recent[i].first, r.recent[i].second);
    return { summary, earlier };
}

// A state value as an editor shows it: text without the quotes the agent adds.
inline std::wstring DevToolsComponentEditText(const std::wstring& value)
{
    if (value.size() >= 2 && value.front() == L'"' && value.back() == L'"') {
        std::wstring inner = value.substr(1, value.size() - 2), out;
        for (size_t i = 0; i < inner.size(); ++i) {
            if (inner[i] == L'\\' && i + 1 < inner.size()) {
                const wchar_t next = inner[++i];
                out += next == L'n' ? L'\n' : next == L'r' ? L'\r' : next;
            } else {
                out += inner[i];
            }
        }
        return out;
    }
    return value;
}

// The section body: a StackPanel whose settable hooks are TextBoxes named DevToolsHook<index> (absent when read-only)
// and whose invokable handlers have a Run button named DevToolsHandler<n>. DevToolsComponentStatus carries the result
// of the last edit.
inline std::wstring DevToolsComponentPanel_Markup(const DevToolsComponentView& view, bool readOnly, const DevToolsComponentColors& colors)
{
    auto text = [&](const std::wstring& value, const std::wstring& brush, const wchar_t* extra = L"") {
        return L"<TextBlock Text=\"" + DevToolsXmlEscape(value) + L"\" TextWrapping=\"Wrap\" FontSize=\"12\" Foreground=\"" +
            brush + L"\"" + extra + L"/>";
    };
    auto heading = [&](const std::wstring& value) {
        return L"<TextBlock Text=\"" + DevToolsXmlEscape(value) + L"\" FontSize=\"12\" FontWeight=\"SemiBold\" Margin=\"0,6,0,0\" Foreground=\"" +
            colors.text + L"\"/>";
    };
    std::wstring m = L"<StackPanel xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\""
                     L" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" Spacing=\"4\""
                     L" AutomationProperties.AutomationId=\"DevToolsComponentBody\">";
    if (!view.ok) {
        m += text(view.problem, colors.textDim);
        return m + L"</StackPanel>";
    }
    std::wstring where = (view.exact ? L"<" : L"Rendered by <") + view.name + L"> \u00B7 " + view.kind;
    if (!view.defined.empty()) where += L" \u00B7 defined " + view.defined;
    if (!view.declared.empty()) where += L" \u00B7 declared " + view.declared;
    m += text(where, colors.textDim, L" AutomationProperties.AutomationId=\"DevToolsComponentWhere\"");
    if (view.stale) m += text(L"The source file changed since the app was built; lines may have moved.", colors.caution);
    if (const auto [summary, earlier] = DevToolsComponentRenders_Text(view.renders); !summary.empty()) {
        m += heading(L"Renders");
        m += L"<TextBlock x:Name=\"DevToolsComponentRenders\" Text=\"" + DevToolsXmlEscape(summary) +
             L"\" TextWrapping=\"Wrap\" FontSize=\"12\" Foreground=\"" + colors.text +
             L"\" AutomationProperties.AutomationId=\"DevToolsComponentRenders\"/>";
        m += L"<TextBlock x:Name=\"DevToolsComponentEarlierRenders\" Text=\"" + DevToolsXmlEscape(earlier) +
             L"\" TextWrapping=\"Wrap\" FontSize=\"12\" Foreground=\"" + colors.textDim + L"\"" +
             (earlier.empty() ? L" Visibility=\"Collapsed\"" : L"") +
             L" AutomationProperties.AutomationId=\"DevToolsComponentEarlierRenders\"/>";
    }
    if (!view.themeBindings.empty()) {
        m += heading(L"Theme resources");
        for (const auto& [property, key] : view.themeBindings) m += text(property + L" \u2190 ThemeRef " + key, colors.text);
    }

    if (view.hasProps) {
        m += heading(view.propsType.empty() ? L"Props" : L"Props (" + view.propsType + L")");
        if (view.props.empty()) m += text(L"No props.", colors.textDim);
        for (const auto& [name, value] : view.props) m += text(name + L" = " + value, colors.text);
    }

    m += heading(L"Hooks");
    if (view.hooks.empty()) m += text(L"No hooks.", colors.textDim);
    for (const auto& hook : view.hooks) {
        std::wstring label = L"[" + std::to_wstring(hook.index) + L"] " + (hook.name.empty() ? L"" : hook.name + L" ") + hook.kind;
        if (!hook.type.empty()) label += L" " + hook.type;
        if (!hook.context.empty()) label += L" (" + hook.context + L")";
        if (hook.editable && !readOnly) {
            const std::wstring id = L"DevToolsHook" + std::to_wstring(hook.index);
            m += L"<Grid ColumnSpacing=\"8\"><Grid.ColumnDefinitions><ColumnDefinition Width=\"*\"/><ColumnDefinition Width=\"140\"/>"
                 L"</Grid.ColumnDefinitions>" + text(label, colors.text, L" VerticalAlignment=\"Center\"") +
                 L"<TextBox x:Name=\"" + id + L"\" Grid.Column=\"1\" FontSize=\"12\" MinHeight=\"28\" Padding=\"6,3\" Text=\"" +
                 DevToolsXmlEscape(DevToolsComponentEditText(hook.value), true) + L"\" AutomationProperties.AutomationId=\"" + id +
                 L"\" AutomationProperties.Name=\"" + DevToolsXmlEscape(L"State " + label) +
                 L"\" ToolTipService.ToolTip=\"Enter applies the value live (set-state); the C# is unchanged.\"/></Grid>";
        } else {
            m += text(hook.value.empty() ? label : label + L" = " + hook.value, colors.text);
        }
    }
    if (!view.contexts.empty()) {
        m += heading(L"Contexts");
        for (const auto& [name, value] : view.contexts) m += text(name + L" = " + value, colors.text);
    }
    if (!view.handlers.empty()) {
        m += heading(L"Handlers");
        for (size_t i = 0; i < view.handlers.size(); ++i) {
            const auto& h = view.handlers[i];
            const std::wstring line = h.name + L" \u2192 " + h.method + (h.site.empty() ? L"" : L"  " + h.site);
            if (h.invokable && !readOnly) {
                const std::wstring id = L"DevToolsHandler" + std::to_wstring(i);
                m += L"<Grid ColumnSpacing=\"8\"><Grid.ColumnDefinitions><ColumnDefinition Width=\"*\"/><ColumnDefinition Width=\"Auto\"/>"
                     L"</Grid.ColumnDefinitions>" + text(line, colors.text, L" VerticalAlignment=\"Center\"") +
                     L"<Button x:Name=\"" + id + L"\" Grid.Column=\"1\" Content=\"Run\" FontSize=\"12\" Padding=\"10,2\""
                     L" AutomationProperties.AutomationId=\"" + id + L"\" AutomationProperties.Name=\"" +
                     DevToolsXmlEscape(L"Run " + h.name) + L"\"/></Grid>";
            } else {
                m += text(line, colors.text);
            }
        }
    }
    m += L"<TextBlock x:Name=\"DevToolsComponentStatus\" Visibility=\"Collapsed\" TextWrapping=\"Wrap\" FontSize=\"12\" Foreground=\"" +
         colors.caution + L"\" AutomationProperties.AutomationId=\"DevToolsComponentStatus\" AutomationProperties.LiveSetting=\"Polite\"/>";
    return m + L"</StackPanel>";
}

// The status line after an edit: empty when it worked, the refusal otherwise.
inline std::wstring DevToolsComponentPanel_EditProblem(const std::wstring& answerJson)
{
    DevToolsJson a;
    if (!DevToolsJsonParse(answerJson, a) || !a.IsObject()) return L"The app did not answer.";
    const std::wstring state = a.GetString(L"state");
    if (state == L"ok") return {};
    if (state == L"threw") return L"The handler threw " + a.GetString(L"exception") + L": " + a.GetString(L"message");
    if (a.GetBool(L"indeterminate", false)) return L"The app did not answer in time; the change may or may not have been applied.";
    std::wstring reason = a.GetString(L"reason", L"the app refused the change");
    if (!reason.empty()) reason[0] = static_cast<wchar_t>(towupper(reason[0]));
    return reason;
}

// What the section last showed, redrawn while it asks again when the pane is rebuilt for the same element. It keeps
// the polled render count, so the redraw never shows an older count than the section already showed.
class DevToolsComponentShown
{
public:
    std::shared_ptr<const DevToolsComponentView> For(unsigned long long raw) const { return raw == raw_ ? view_ : nullptr; }

    void Set(unsigned long long raw, std::shared_ptr<const DevToolsComponentView> view)
    {
        raw_ = raw;
        view_ = std::move(view);
    }

    void SetRenders(unsigned long long raw, const DevToolsComponentRenders& renders)
    {
        if (raw != raw_ || !view_) return;
        auto view = std::make_shared<DevToolsComponentView>(*view_);
        view->renders = renders;
        view_ = std::move(view);
    }

    // The inspector was hidden: the next session counts from zero, so don't redraw this session's renders.
    void ForgetRenders()
    {
        if (!view_ || view_->renders.state != L"ok") return;
        SetRenders(raw_, { L"ok", 0, {} });
    }

private:
    unsigned long long raw_ = 0;
    std::shared_ptr<const DevToolsComponentView> view_;
};

#ifdef DEVTOOLS_COMPONENT_PANEL_WINRT
// Fills a Component section and wires its editors. UI thread only; the agent is asked on a worker. Begin replaces
// whatever it showed before.
class DevToolsComponentSection
{
public:
    using AskFn = std::function<bool(unsigned long long raw, const std::wstring& op, const std::wstring& arg,
                                     const std::wstring& value, std::wstring* out)>;
    // Called on the UI thread with what the element's own C# sets, each time the section reads the element.
    using ElementFn = std::function<void(unsigned long long raw, const DevToolsReactorElementFacts& facts)>;

    void Begin(DevToolsXC::Panel body, unsigned long long raw, bool readOnly, DevToolsComponentColors colors, AskFn ask,
               ElementFn onElement = {})
    {
        Clear();
        if (!body || !raw || !ask) return;
        auto s = std::make_shared<State>();
        s->body = body;
        s->raw = raw;
        s->readOnly = readOnly;
        s->colors = std::move(colors);
        s->ask = std::move(ask);
        s->onElement = std::move(onElement);
        s->shown = shown_;
        s->queue = DevToolsD::DispatcherQueue::GetForCurrentThread();
        state_ = s;
        // The pane is rebuilt for the same element (an edit, a re-read): show what it showed while it asks again.
        if (const auto view = shown_->For(raw)) Show(s, *view, {});
        Fetch(s, {});
    }

    void Clear()
    {
        if (state_) {
            state_->live = false;
            if (state_->timer) state_->timer.Stop();
        }
        state_.reset();
    }

    // The inspector was hidden: stop asking, and don't show this session's render count when it is shown again.
    void Hide()
    {
        shown_->ForgetRenders();
        // The hidden pane is revealed before it is rebuilt, so its lines must not keep the old count either.
        if (state_) if (const auto view = shown_->For(state_->raw)) ShowRenders(*state_, view->renders);
        Clear();
    }

private:
    struct State
    {
        DevToolsXC::Panel body{ nullptr };
        unsigned long long raw = 0;
        bool readOnly = true;
        DevToolsComponentColors colors;
        AskFn ask;
        ElementFn onElement;
        std::shared_ptr<DevToolsComponentShown> shown;
        DevToolsD::DispatcherQueue queue{ nullptr };
        DevToolsXC::StackPanel loaded{ nullptr };
        DevToolsD::DispatcherQueueTimer timer{ nullptr }; // refreshes the render lines while the section is shown
        std::atomic<bool> live{ true };
        std::atomic<bool> busy{ false };
        std::atomic<bool> polling{ false };
    };
    std::shared_ptr<State> state_;
    std::shared_ptr<DevToolsComponentShown> shown_ = std::make_shared<DevToolsComponentShown>();

    // Ask for the component (after an optional write) on a worker, then show it on the UI thread.
    static void Fetch(const std::shared_ptr<State>& s, std::function<std::wstring(State&)> write)
    {
        if (s->busy.exchange(true)) return;
        std::thread([s, write]() {
            std::wstring problem;
            if (write) problem = write(*s);
            std::wstring component, element, renders;
            s->ask(s->raw, L"reactorcomponent", L"", L"", &component);
            s->ask(s->raw, L"reactorelement", L"", L"", &element);
            DevToolsComponentView parsed = DevToolsComponentPanel_Parse(component, element);
            if (parsed.ok && s->ask(s->raw, L"reactorrenders", L"", L"", &renders))
                parsed.renders = DevToolsComponentRenders_Parse(renders);
            const auto view = std::make_shared<const DevToolsComponentView>(std::move(parsed));
            const auto facts = std::make_shared<const DevToolsReactorElementFacts>(DevToolsReactorElementFacts_Parse(element));
            if (!s->queue || !s->live) { s->busy = false; return; }
            s->queue.TryEnqueue([s, view, facts, problem]() {
                s->busy = false;
                if (!s->live) return;
                s->shown->Set(s->raw, view);
                Show(s, *view, problem);
                // Last: the callback may rebuild the pane, which replaces this section.
                if (s->onElement) s->onElement(s->raw, *facts);
            });
        }).detach();
    }

    static void Show(const std::shared_ptr<State>& s, const DevToolsComponentView& view, const std::wstring& problem)
    {
        try {
            auto loaded = DevToolsXMk::XamlReader::Load(DevToolsComponentPanel_Markup(view, s->readOnly, s->colors)).as<DevToolsXC::StackPanel>();
            auto children = s->body.Children();
            children.Clear();
            children.Append(loaded);
            s->loaded = loaded;
            if (!view.renders.state.empty() && view.renders.state != L"unsupported") StartPolling(s);
            if (!problem.empty()) {
                if (auto status = loaded.FindName(L"DevToolsComponentStatus").try_as<DevToolsXC::TextBlock>()) {
                    status.Text(problem);
                    status.Visibility(DevToolsX::Visibility::Visible);
                }
            }
            if (s->readOnly) return;
            for (const auto& hook : view.hooks) {
                if (!hook.editable) continue;
                auto box = loaded.FindName(L"DevToolsHook" + std::to_wstring(hook.index)).try_as<DevToolsXC::TextBox>();
                if (!box) continue;
                const int index = hook.index;
                const std::wstring original = DevToolsComponentEditText(hook.value);
                std::weak_ptr<State> weak = s;
                // The handlers live on the box, so they hold it weakly.
                winrt::weak_ref<DevToolsXC::TextBox> weakBox = box;
                auto commit = [weak, index, original, weakBox]() {
                    auto st = weak.lock();
                    auto editor = weakBox.get();
                    if (!st || !st->live || !editor) return;
                    const std::wstring value(editor.Text());
                    if (value == original) return;
                    Fetch(st, [index, value](State& state) {
                        std::wstring answer;
                        state.ask(state.raw, L"reactorsetstate", std::to_wstring(index), value, &answer);
                        return DevToolsComponentPanel_EditProblem(answer);
                    });
                };
                box.KeyDown([commit](auto&&, DevToolsXI::KeyRoutedEventArgs const& e) {
                    if (e.Key() == winrt::Windows::System::VirtualKey::Enter) { e.Handled(true); commit(); }
                });
                box.LostFocus([commit](auto&&, auto&&) { commit(); });
            }
            for (size_t i = 0; i < view.handlers.size(); ++i) {
                if (!view.handlers[i].invokable) continue;
                auto button = loaded.FindName(L"DevToolsHandler" + std::to_wstring(i)).try_as<DevToolsXCP::ButtonBase>();
                if (!button) continue;
                const std::wstring name = view.handlers[i].name;
                std::weak_ptr<State> weak = s;
                button.Click([weak, name](auto&&, auto&&) {
                    if (auto st = weak.lock(); st && st->live) {
                        Fetch(st, [name](State& state) {
                            std::wstring answer;
                            state.ask(state.raw, L"reactorinvoke", name, L"", &answer);
                            return DevToolsComponentPanel_EditProblem(answer);
                        });
                    }
                });
            }
        } catch (const winrt::hresult_error&) {
            // The section stays as it was; the rest of the panel is unaffected.
        }
    }

    // Once a second while the section is live: ask for the render count again and update its two lines in place.
    static void StartPolling(const std::shared_ptr<State>& s)
    {
        if (s->timer || !s->queue) return;
        s->timer = s->queue.CreateTimer();
        s->timer.Interval(std::chrono::seconds(1));
        std::weak_ptr<State> weak = s;
        s->timer.Tick([weak](auto&& timer, auto&&) {
            auto st = weak.lock();
            if (!st || !st->live) { timer.Stop(); return; }
            if (st->busy || st->polling.exchange(true)) return;
            try {
                std::thread([st]() {
                    std::wstring answer;
                    st->ask(st->raw, L"reactorrenders", L"", L"", &answer);
                    const auto renders = DevToolsComponentRenders_Parse(answer);
                    if (!st->live || !st->queue.TryEnqueue([st, renders]() {
                            st->polling = false;
                            if (st->live) ShowRenders(*st, renders);
                        }))
                        st->polling = false;
                }).detach();
            } catch (...) {
                st->polling = false;
            }
        });
        s->timer.Start();
    }

    static void ShowRenders(State& s, const DevToolsComponentRenders& renders)
    {
        if (renders.state == L"unsupported" && s.timer) s.timer.Stop();
        const auto [summary, earlier] = DevToolsComponentRenders_Text(renders);
        if (summary.empty()) return;
        s.shown->SetRenders(s.raw, renders);
        if (!s.loaded) return;
        try {
            if (auto line = s.loaded.FindName(L"DevToolsComponentRenders").try_as<DevToolsXC::TextBlock>();
                line && line.Text() != summary)
                line.Text(summary);
            if (auto line = s.loaded.FindName(L"DevToolsComponentEarlierRenders").try_as<DevToolsXC::TextBlock>()) {
                if (line.Text() != earlier) line.Text(earlier);
                line.Visibility(earlier.empty() ? DevToolsX::Visibility::Collapsed : DevToolsX::Visibility::Visible);
            }
        } catch (const winrt::hresult_error&) {
            // The lines keep their last text.
        }
    }
};
#endif
