// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
//
// Tests for DevToolsComponentPanel -- what the Reactor Component section of the inspector
// shows for Reactor.component / Reactor.element answers, and which editors it offers.
//
// Build/run: scripts/test-native-units.ps1 (also invoked by src/winapp-devtools/build-devtools.ps1).

#include "DevToolsComponentPanel.h"

#include <cstdio>
#include <string>

namespace {

int g_failures = 0;

void Check(bool cond, const char* what)
{
    if (!cond) { ++g_failures; std::printf("  FAIL  %s\n", what); }
    else       {              std::printf("  ok    %s\n", what); }
}

bool Has(const std::wstring& text, const std::wstring& part) { return text.find(part) != std::wstring::npos; }

const wchar_t* kCounter = LR"({"state":"ok","api":"reactor","exact":true,
  "component":{"kind":"class","name":"Counter","isRoot":false,"mounted":true},
  "definition":{"file":"/_/App.cs","fileOnDisk":"C:\\src\\App.cs","line":71,"method":"Counter.Render","stale":true},
  "declared":{"file":"C:\\src\\App.cs","line":44},
  "props":{"type":"CounterProps","values":[{"name":"Label","value":"Done today"}]},
  "hooks":[{"index":0,"kind":"state","type":"int","value":"3","canSet":true,"editable":true},
           {"index":1,"kind":"state","type":"string","value":"\"Ada \\\"L\\\"\"","canSet":true,"editable":true,"name":"owner","line":69},
           {"index":2,"kind":"context","type":"string","value":"\"Compact\"","context":"Density","canSet":false,"editable":false},
           {"index":3,"kind":"effect"}],
  "contexts":[{"hook":2,"name":"Density","value":"\"Compact\""}]})";

const wchar_t* kElement = LR"json({"state":"ok","tagged":true,"handlers":[
  {"event":"OnClick","method":"lambda in Counter.Render","signature":"()","invokable":true,"file":"C:\\src\\App.cs","line":76},
  {"event":"OnDrop","method":"App.Drop","signature":"(TaskItem item)","invokable":false}],
  "themeBindings":[{"property":"Foreground","resourceKey":"AccentTextFillColorPrimaryBrush"}]})json";

const DevToolsComponentColors kColors{ L"#FF111111", L"#FF666666", L"#FF0067C0", L"#FFC42B1C" };

void Test_ParseReadsIdentityPropsHooksContextsAndHandlers()
{
    const auto view = DevToolsComponentPanel_Parse(kCounter, kElement);
    Check(view.ok, "an ok answer parses");
    Check(view.name == L"Counter" && view.kind == L"class component", "the component's name and kind");
    Check(view.defined == L"App.cs:71 (Counter.Render)", "where its render method is defined, on this machine");
    Check(view.declared == L"App.cs:44", "where its parent declares it");
    Check(view.stale, "a definition file that changed since the build is flagged");
    Check(view.props.size() == 1 && view.propsType == L"CounterProps", "props with their type");
    Check(view.hooks.size() == 4 && view.hooks[0].editable && !view.hooks[2].editable, "hooks with which are editable");
    Check(view.contexts.size() == 1 && view.contexts[0].first == L"Density", "contexts");
    Check(view.handlers.size() == 2 && view.handlers[0].invokable && !view.handlers[1].invokable &&
          view.handlers[0].site == L"App.cs:76", "handlers with their site and whether DevTools can run them");
}

void Test_ParseExplainsWhyThereIsNoComponent()
{
    Check(!DevToolsComponentPanel_Parse(LR"({"state":"none"})", L"").ok, "no component is not ok");
    Check(Has(DevToolsComponentPanel_Parse(LR"({"state":"none"})", L"").problem, L"No Reactor component"), "and says so");
    Check(Has(DevToolsComponentPanel_Parse(LR"({"state":"unavailable","reason":"the agent is old"})", L"").problem, L"the agent is old"),
          "an unavailable answer carries its reason");
    Check(Has(DevToolsComponentPanel_Parse(L"not json", L"").problem, L"did not describe"), "garbage is not a component");
}

void Test_MarkupOffersEditorsOnlyForSettableStateWhenWritable()
{
    const auto view = DevToolsComponentPanel_Parse(kCounter, kElement);
    const std::wstring writable = DevToolsComponentPanel_Markup(view, false, kColors);
    Check(Has(writable, L"x:Name=\"DevToolsHook0\"") && Has(writable, L"x:Name=\"DevToolsHook1\""), "settable state gets an editor");
    Check(!Has(writable, L"DevToolsHook2") && !Has(writable, L"DevToolsHook3"), "contexts and effects do not");
    Check(Has(writable, L"Text=\"Ada &quot;L&quot;\""), "a text editor shows the text itself, unquoted and unescaped");
    Check(Has(writable, L"x:Name=\"DevToolsHandler0\"") && !Has(writable, L"DevToolsHandler1"), "only invokable handlers get Run");
    Check(Has(writable, L"&lt;Counter&gt; \u00B7 class component \u00B7 defined App.cs:71 (Counter.Render)"), "the header names the component and where it is defined");
    Check(Has(writable, L"Foreground \u2190 ThemeRef AccentTextFillColorPrimaryBrush"), "ThemeRef provenance is shown");
    std::wstring ancestor = kCounter;
    ancestor.replace(ancestor.find(L"\"exact\":true"), 12, L"\"exact\":false");
    Check(Has(DevToolsComponentPanel_Markup(DevToolsComponentPanel_Parse(ancestor, kElement), true, kColors), L"Rendered by &lt;Counter&gt;"),
          "a component found above the element says it rendered it");
    Check(Has(writable, L"changed since the app was built"), "and warns when the file changed");
    Check(Has(writable, L"Density"), "contexts are listed");

    const std::wstring readOnly = DevToolsComponentPanel_Markup(view, true, kColors);
    Check(!Has(readOnly, L"TextBox") && !Has(readOnly, L"<Button"), "a read-only session gets no editors and no Run buttons");
    Check(Has(readOnly, L"[0] state int = 3"), "it still shows the values");
    Check(view.hooks[1].name == L"owner" && view.hooks[0].name.empty(), "a hook Reactor named carries its C# variable");
    Check(Has(readOnly, L"[1] owner state string"), "a named hook shows its name next to its index");
    Check(Has(writable, L"AutomationProperties.Name=\"State [1] owner state string\""), "and its editor is named after it");
}

void Test_EditProblemSaysWhatHappened()
{
    Check(DevToolsComponentPanel_EditProblem(LR"({"state":"ok"})").empty(), "a write that worked has no problem");
    Check(DevToolsComponentPanel_EditProblem(LR"({"state":"refused","reason":"'x' is not a valid int"})") == L"'x' is not a valid int",
          "a refusal is shown as the agent said it");
    Check(Has(DevToolsComponentPanel_EditProblem(LR"({"state":"unavailable","indeterminate":true})"), L"may or may not"),
          "a timeout is indeterminate, not a failure or a success");
    Check(Has(DevToolsComponentPanel_EditProblem(LR"({"state":"threw","exception":"System.Exception","message":"boom"})"), L"boom"),
          "a handler that threw says why");
}

void Test_ElementFactsSayWhatTheElementsCSharpSets()
{
    const wchar_t* kInput = LR"json({"state":"ok","tagged":true,"element":"TextField","file":"/_/App.cs","fileOnDisk":"C:\\src\\App.cs",
      "line":23,"owner":"ReleaseForm",
      "props":[{"name":"Placeholder","property":"PlaceholderText","value":"\"Project\""},
               {"name":"Text","property":"Password","value":"<redacted>","redacted":true}],
      "modifiers":[{"modifier":"Width","property":"Width","value":"320"}],
      "themeBindings":[{"property":"Foreground","resourceKey":"TextFillColorSecondaryBrush"},{"property":"","resourceKey":"X"}]})json";
    const auto facts = DevToolsReactorElementFacts_Parse(kInput);
    Check(facts.element == L"TextField" && facts.site == L"App.cs:23" && facts.renderedBy == L"ReleaseForm",
          "the element kind, its call site on this machine and the component that renders it");
    Check(facts.owned.size() == 3 && facts.themes.size() == 1, "record properties, modifiers and ThemeRefs; a binding with no property is skipped");
    Check(facts.ThemeOf(L"foreground") == L"TextFillColorSecondaryBrush" && facts.ThemeOf(L"Background").empty(),
          "a ThemeRef is found by its WinUI property name, case-insensitively");
    Check(facts.Origin(L"Foreground") == L"ThemeRef TextFillColorSecondaryBrush  \u00B7  App.cs:23",
          "a ThemeRef property reads as the theme resource it follows, and where");
    Check(facts.Origin(L"Width") == L".Width(320)  \u00B7  App.cs:23", "a modifier reads as the C# call");
    Check(facts.Origin(L"PlaceholderText") == L"TextField Placeholder = \"Project\"  \u00B7  App.cs:23",
          "a record property reads as the element's property and value");
    Check(facts.Origin(L"Password") == L"TextField Text = <redacted>  \u00B7  App.cs:23", "a secret value is not shown");
    Check(facts.Origin(L"Height").empty(), "a property the C# does not set has no C# origin");
    Check(facts.OwnedWarning(L"Width") ==
              L"Width is set in C# (App.cs:23); Reactor reapplies its C# value when <ReleaseForm> re-renders with a changed value.",
          "an edit of a C#-set property is warned about in the words get-property uses");
    Check(facts.OwnedWarning(L"Height").empty() && facts.OwnedWarning(L"Foreground").empty(),
          "a property the C# does not set has no warning");

    std::wstring noOwner = kInput;
    noOwner.replace(noOwner.find(L"\"owner\":\"ReleaseForm\","), 22, L"");
    Check(Has(DevToolsReactorElementFacts_Parse(noOwner).OwnedWarning(L"Width"), L"when its component re-renders"),
          "without a known owner the warning names no component");
    Check(DevToolsReactorElementFacts_Parse(kInput) == facts, "the same answer gives equal facts");
    std::wstring ticked = kInput;
    ticked.replace(ticked.find(L"\"320\""), 5, L"\"321\"");
    Check(DevToolsReactorElementFacts_Parse(ticked).SameShape(facts) && !(DevToolsReactorElementFacts_Parse(ticked) == facts),
          "a C# value that changed keeps the same shape, so the pane is not rebuilt for every render");
    std::wstring moved = kInput;
    const std::wstring widthModifier = L"\"modifier\":\"Width\",\"property\":\"Width\"";
    moved.replace(moved.find(widthModifier), widthModifier.size(), L"\"modifier\":\"Height\",\"property\":\"Height\"");
    Check(!DevToolsReactorElementFacts_Parse(moved).SameShape(facts), "a different property the C# sets is a different shape");

    Check(DevToolsReactorElementFacts_Parse(LR"({"state":"ok","tagged":false,"themeBindings":[{"property":"Foreground","resourceKey":"K"}]})").Empty(),
          "a control no Reactor element created has no facts");
    Check(DevToolsReactorElementFacts_Parse(LR"({"state":"unavailable"})").Empty() && DevToolsReactorElementFacts_Parse(L"not json").Empty(),
          "nor does an unavailable or broken answer");
}

void Test_RendersShowTheCountTheLastReasonAndTheOnesBefore()
{
    auto view = DevToolsComponentPanel_Parse(kCounter, kElement);
    view.renders = DevToolsComponentRenders_Parse(LR"({"state":"ok","count":12,"recent":[
      {"reason":"state","elapsedUs":420},
      {"reason":"props","elapsedUs":1260},{"reason":"hotReload","elapsedUs":12000}]})");
    const std::wstring markup = DevToolsComponentPanel_Markup(view, true, kColors);
    Check(Has(markup, L"12 renders since the inspector opened \u00B7 last: state 420 \u00B5s"), "the count and why it last rendered");
    Check(Has(markup, L"Before: props 1.3 ms \u00B7 hot reload 12.0 ms"), "the renders before it, newest first");
    Check(Has(markup, L"x:Name=\"DevToolsComponentRenders\"") && Has(markup, L"x:Name=\"DevToolsComponentEarlierRenders\""),
          "both lines are named so the section can update them in place");

    const auto one = DevToolsComponentRenders_Text(DevToolsComponentRenders_Parse(
        LR"({"state":"ok","count":1,"recent":[{"reason":"mount","elapsedUs":90}]})"));
    Check(one.first == L"1 render since the inspector opened \u00B7 last: mount 90 \u00B5s" && one.second.empty(), "one render, nothing before it");
    Check(DevToolsComponentRenders_Text(DevToolsComponentRenders_Parse(LR"({"state":"ok","count":0,"recent":[]})")).first ==
              L"No renders since the inspector opened.", "a component that has not rendered since the inspector opened");
    Check(Has(DevToolsComponentRenders_Text(DevToolsComponentRenders_Parse(LR"({"state":"unsupported"})")).first, L"doesn't report renders"),
          "an older Reactor says it can't count");
    for (const wchar_t* answer : { LR"({"state":"none"})", LR"({"state":"unavailable","reason":"x"})", L"not json" }) {
        auto none = view;
        none.renders = DevToolsComponentRenders_Parse(answer);
        Check(!Has(DevToolsComponentPanel_Markup(none, true, kColors), L"Renders"), "no answer shows no Renders heading");
    }
}

void Test_RedrawShowsTheLatestPolledCountAndAReopenStartsAgain()
{
    auto first = DevToolsComponentPanel_Parse(kCounter, kElement);
    first.renders = DevToolsComponentRenders_Parse(LR"({"state":"ok","count":3,"recent":[{"reason":"state","elapsedUs":420}]})");
    DevToolsComponentShown shown;
    shown.Set(7, std::make_shared<const DevToolsComponentView>(first));
    const auto polled = DevToolsComponentRenders_Parse(LR"({"state":"ok","count":10,"recent":[{"reason":"state","elapsedUs":420}]})");
    shown.SetRenders(7, polled);
    Check(Has(DevToolsComponentPanel_Markup(*shown.For(7), true, kColors), L"10 renders since the inspector opened"),
          "a re-read redraws the count the section last polled, not the one it first read");
    shown.SetRenders(8, DevToolsComponentRenders_Parse(LR"({"state":"ok","count":99,"recent":[{"reason":"state","elapsedUs":1}]})"));
    Check(shown.For(8) == nullptr && Has(DevToolsComponentPanel_Markup(*shown.For(7), true, kColors), L"10 renders"),
          "another element's count doesn't change what the section redraws");

    shown.ForgetRenders();
    const std::wstring reopened = DevToolsComponentPanel_Markup(*shown.For(7), true, kColors);
    Check(Has(reopened, L"No renders since the inspector opened.") && Has(reopened, L"&lt;Counter&gt;"),
          "after a reopen the redraw keeps the component but not the previous session's count");

    auto old = first;
    old.renders = DevToolsComponentRenders_Parse(LR"({"state":"unsupported"})");
    shown.Set(7, std::make_shared<const DevToolsComponentView>(old));
    shown.ForgetRenders();
    Check(Has(DevToolsComponentPanel_Markup(*shown.For(7), true, kColors), L"report renders"),
          "an older Reactor still says it can't count after a reopen");
}

}   // namespace

int RunComponentPanelTests()
{
    std::printf("DevToolsComponentPanel tests -- the Reactor Component section\n");
    Test_ParseReadsIdentityPropsHooksContextsAndHandlers();
    Test_ParseExplainsWhyThereIsNoComponent();
    Test_MarkupOffersEditorsOnlyForSettableStateWhenWritable();
    Test_EditProblemSaysWhatHappened();
    Test_ElementFactsSayWhatTheElementsCSharpSets();
    Test_RendersShowTheCountTheLastReasonAndTheOnesBefore();
    Test_RedrawShowsTheLatestPolledCountAndAReopenStartsAgain();
    return g_failures;
}
