// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
// Part of DevToolsWindow.cpp; included into that translation unit, not compiled on its own.

// Group a curated property into one of four inspector sections so the pane reads by concern instead of one
// long list. Unknown properties fall into "Other". Pure name lookup (0 ABI); the grouping is presentation-only
// and never reorders the editable-index assignment (see BuildEditMap).
static int PropGroupIndex(const std::wstring& n)
{
    static const wchar_t* layout[] = { L"Width", L"Height", L"Margin", L"Padding", L"HorizontalAlignment",
        L"VerticalAlignment", L"MinWidth", L"MinHeight", L"MaxWidth", L"MaxHeight", L"Grid.Row", L"Grid.Column" };
    static const wchar_t* appearance[] = { L"Foreground", L"Background", L"BorderBrush", L"BorderThickness",
        L"Opacity", L"Visibility", L"CornerRadius", L"Fill", L"Stroke" };
    static const wchar_t* text[] = { L"Text", L"Content", L"FontSize", L"FontFamily", L"FontWeight",
        L"FontStyle", L"CharacterSpacing", L"TextWrapping" };
    // Behavior is its own OPEN group because "Other" is collapsed by default. IsEnabled is the curated set's
    // one boolean, and it was landing in that collapsed group - so the boolean editor shipped but nobody could
    // reach it without expanding a section named "Other". "Why is this control dead?" is a first-class
    // debugging question and deserves a visible row.
    static const wchar_t* behavior[] = { L"IsEnabled", L"IsChecked", L"IsReadOnly", L"IsTabStop",
        L"IsHitTestVisible" };
    for (auto k : layout)     if (n == k) return 0;
    for (auto k : appearance) if (n == k) return 1;
    for (auto k : text)       if (n == k) return 2;
    for (auto k : behavior)   if (n == k) return 3;
    return 4;
}
static const wchar_t* GroupTitle(int g)
{
    switch (g) {
        case 0: return L"Layout"; case 1: return L"Appearance"; case 2: return L"Text";
        case 3: return L"Behavior"; default: return L"Other";
    }
}

static std::vector<std::wstring> EnumMembersFor(const std::wstring& type) { return DevToolsEnumMembersFor(type); }

static std::vector<std::wstring> EnumMembersForRow(const DevToolsCardRow& r)
{
    return !r.enumValues.empty() ? r.enumValues : EnumMembersFor(r.type);
}

static int PropGroupIndexForView(const DevToolsCardRow& r)
{
    if (!ShowingSetView()) return PropGroupIndex(r.name);
    return (!r.authoredKind.empty() || SourceIsSetHere(r.source)) ? 0 : 1;
}
static const wchar_t* GroupTitleForView(int g)
{
    if (!ShowingSetView()) return GroupTitle(g);
    return g == 0 ? L"Authored on this element" : L"From a style";
}
static int PropGroupCount() { return ShowingSetView() ? 2 : 5; }

static bool OnlySetKeeps(const DevToolsCardRow& r)
{
    if (!ShowingSetView()) return true;
    return SourceIsSetHere(r.source) || !r.authoredKind.empty()
        || r.source == L"Style" || r.source == L"Built-in style";
}

static std::wstring PropShowAllLabel(const std::vector<DevToolsCardRow>& rows)
{
    if (g_propShowAll) return L"Show common properties only";
    return L"Show all " + std::to_wstring(rows.size()) + L" properties";
}

// Is a row rendered in the CURRENT pane? ONE rule, so the pane's item list and BuildEditMap's numbering
// cannot disagree about which rows exist. A child is rendered exactly when its parent is, so callers pass the
// OWNING top-level row either way.
static bool PropRowIsRendered(const DevToolsCardRow& owner)
{
    if (!OnlySetKeeps(owner)) return false;
    if (ShowingSetView() || g_propShowAll || !g_propFilterQuery.empty()) return true;
    return DevToolsRead_IsCoreProp(owner.name) || SourceIsSetHere(owner.source) || !owner.authoredKind.empty();
}

static int EnumIndexOf(const std::vector<std::wstring>& members, const std::wstring& value)
{
    return DevToolsEnumIndexOf(members, value);
}

static int EnumIndexForRow(const DevToolsCardRow& r, const std::vector<std::wstring>& members, const std::wstring& value)
{
    if (!r.enumValues.empty()) {
        for (size_t i = 0; i < members.size(); ++i)
            if (_wcsicmp(members[i].c_str(), value.c_str()) == 0) return (int)i;
        return -1;
    }
    return EnumIndexOf(members, value);
}

static std::vector<std::wstring> SplitFields(const std::wstring& v, size_t count)
{
    std::vector<std::wstring> parts; std::wstring cur;
    for (wchar_t c : v) {
        if (c == L',') { parts.push_back(cur); cur.clear(); }
        else if (c != L' ') cur += c;
    }
    parts.push_back(cur);
    std::vector<std::wstring> out(count);
    if (count == 4 && parts.size() == 1)      { out[0] = out[1] = out[2] = out[3] = parts[0]; }
    else if (count == 4 && parts.size() == 2) { out[0] = out[2] = parts[0]; out[1] = out[3] = parts[1]; }
    else if (parts.size() >= count)           { for (size_t k = 0; k < count; ++k) out[k] = parts[k]; }
    else {
        for (size_t k = 0; k < parts.size() && k < count; ++k) out[k] = parts[k];
    }
    for (size_t k = 0; k < count; ++k) if (out[k].empty()) out[k] = L"0";
    return out;
}

static const std::wstring& ResourceKindOf(const DevToolsCardRow& r)
{
    return r.source == kDevToolsReadLiveEditSource ? r.liveResourceKind : r.authoredKind;
}

static const std::wstring& ResourceKeyOf(const DevToolsCardRow& r)
{
    return r.source == kDevToolsReadLiveEditSource ? r.liveResourceKey : r.authoredKey;
}

static std::wstring OriginLabel(const DevToolsCardRow& r)
{
    return DevToolsRead_OriginLabel(r.authoredKind, r.authored, r.authoredKey, r.binding, r.source, true,
                                     false, r.liveResourceKind, r.liveResourceKey);
}

// One line explaining what the origin means, used as the pill's tooltip. Written per KIND rather than per
// source, because "not set here -- value comes from Theme resource" reads as nonsense.
static std::wstring OriginTooltip(const DevToolsCardRow& r)
{
    if (r.authoredKind == L"themeResource")
        return L"Set on this element from a theme resource. The value follows the app's theme, and the brush "
               L"itself is shared with everything else that uses the same key.";
    if (r.authoredKind == L"staticResource")
        return L"Set on this element from a static resource, resolved once when the XAML loaded.";
    if (r.authoredKind == L"xBind")
        return L"Set on this element by a compiled {x:Bind}. The runtime applies it as an ordinary local "
               L"value, which is why the precedence chain reports it as Local.";
    if (r.authoredKind == L"binding")     return L"Set on this element by a runtime {Binding}.";
    if (r.authoredKind == L"templateBinding")
        return L"Supplied by the control template, from the templated parent's property of the same name.";
    if (r.authoredKind == L"customMarkup") return L"Set on this element by a markup extension.";
    if (r.source == kDevToolsReadLiveEditSource) return L"Set on this element by a live edit in DevTools";
    if (SourceIsSetHere(r.source))         return L"Set on this element (in code / XAML)";
    return L"Not set here. Value comes from " + r.source;
}

static std::wstring LayoutNumW(double v)
{
    if (!(v == v)) return L"n/a";
    wchar_t buf[32];
    _snwprintf_s(buf, _countof(buf), _TRUNCATE, L"%.2f", v);
    std::wstring s = buf;
    if (s.find(L'.') != std::wstring::npos) {
        while (!s.empty() && s.back() == L'0') s.pop_back();
        if (!s.empty() && s.back() == L'.') s.pop_back();
    }
    return s.empty() ? L"0" : s;
}

static std::wstring LayoutLine(const std::wstring& label, const std::wstring& value, bool emphasise)
{
    std::wstring m = L"<Grid Margin=\"0,0,0,2\"><Grid.ColumnDefinitions>"
                     L"<ColumnDefinition Width=\"104\"/><ColumnDefinition Width=\"*\"/>"
                     L"</Grid.ColumnDefinitions>";
    m += L"<TextBlock Grid.Column=\"0\" Text=\"" + DevToolsXmlEscape(label) + L"\" FontSize=\"12\""
         DT_FG_SECONDARY L" TextWrapping=\"NoWrap\""
         L" TextTrimming=\"CharacterEllipsis\"/>";
    m += L"<TextBlock Grid.Column=\"1\" Text=\"" + DevToolsXmlEscape(value) + L"\" FontSize=\"12\""
         L" FontFamily=\"Consolas\" TextWrapping=\"NoWrap\" TextTrimming=\"CharacterEllipsis\" Foreground=\"";
    m += emphasise ? L"{ThemeResource TextFillColorPrimaryBrush}" : L"{ThemeResource TextFillColorSecondaryBrush}";
    m += L"\"/></Grid>";
    return m;
}

// Derive inward sizes from RenderSize; only margin lies outside it.
struct DevToolsRing
{
    bool present = false;
    double l = 0, t = 0, r = 0, b = 0;
    bool Zero() const { return fabs(l) < 0.005 && fabs(t) < 0.005 && fabs(r) < 0.005 && fabs(b) < 0.005; }
};

static DevToolsRing RingFromRows(const std::vector<DevToolsCardRow>& rows, const wchar_t* name)
{
    DevToolsRing g;
    for (const auto& r : rows) {
        if (r.name != name) continue;
        if (r.value.empty()) return g;
        const std::vector<std::wstring> f = SplitFields(r.value, 4);
        double v[4] = { 0, 0, 0, 0 };
        for (size_t k = 0; k < 4; ++k) {
            wchar_t* end = nullptr;
            v[k] = wcstod(f[k].c_str(), &end);
            const bool finite = (v[k] == v[k]) && v[k] > -1e18 && v[k] < 1e18;
            if (end == f[k].c_str() || !finite) return g;
        }
        g.present = true; g.l = v[0]; g.t = v[1]; g.r = v[2]; g.b = v[3];
        return g;
    }
    return g;
}

static std::wstring BoxSizeText(double w, double h)
{
    return LayoutNumW(w > 0 ? w : 0) + L" \u00D7 " + LayoutNumW(h > 0 ? h : 0);
}

static bool SystemHighContrast()
{
    HIGHCONTRASTW hc{};
    hc.cbSize = sizeof(hc);
    if (!SystemParametersInfoW(SPI_GETHIGHCONTRAST, sizeof(hc), &hc, 0)) return false;
    return (hc.dwFlags & HCF_HIGHCONTRASTON) != 0;
}

// One ring around `inner`. The numbers sit in REAL CELLS of a 3x3 grid whose outer tracks are the band
// widths, so a number is centred in the band it measures and cannot overdraw the ring inside it.
static std::wstring RingMarkup(const wchar_t* label, const DevToolsRing& g,
                               const std::wstring& ink, const std::wstring& dim, const std::wstring& tint,
                               bool hc, const std::wstring& inner)
{
    // Callers do not build a ring for a property the type lacks, so `present` is always true here.
    const bool zero = g.Zero();
    // Wide enough for the widest side value, and never so narrow that a two-digit number touches a stroke.
    const size_t widest = (std::max)(LayoutNumW(g.l).size(), LayoutNumW(g.r).size());
    const double bandW = (std::max)(28.0, 6.0 * (double)widest + 12.0);
    const std::wstring bw = LayoutNumW(bandW);
    const std::wstring numInk = ink;

    std::wstring autoName = zero
        ? std::wstring(label) + L" 0 on all sides"
        : std::wstring(label) + L" " + LayoutNumW(g.l) + L" left, " + LayoutNumW(g.t) + L" top, " +
          LayoutNumW(g.r) + L" right, " + LayoutNumW(g.b) + L" bottom";
    auto cell = [&numInk](int row, int col, const std::wstring& text) {
        return L"<TextBlock Grid.Row=\"" + std::to_wstring(row) + L"\" Grid.Column=\"" + std::to_wstring(col) +
               L"\" Text=\"" + DevToolsXmlEscape(text) + L"\" FontSize=\"11\" FontFamily=\"Consolas\" Foreground=\"" + numInk +
               L"\" HorizontalAlignment=\"Center\" VerticalAlignment=\"Center\""
               L" AutomationProperties.AccessibilityView=\"Raw\"/>";
    };

    std::wstring body = L"<Grid AutomationProperties.Name=\"" + DevToolsXmlEscape(autoName) + L"\">"
        L"<Grid.ColumnDefinitions><ColumnDefinition Width=\"" + bw + L"\"/><ColumnDefinition Width=\"*\"/>"
        L"<ColumnDefinition Width=\"" + bw + L"\"/></Grid.ColumnDefinitions>"
        L"<Grid.RowDefinitions><RowDefinition Height=\"24\"/><RowDefinition Height=\"*\"/>"
        L"<RowDefinition Height=\"20\"/></Grid.RowDefinitions>";
    body += L"<TextBlock Grid.Row=\"0\" Grid.Column=\"0\" Grid.ColumnSpan=\"3\" Text=\"" + std::wstring(label) +
            L"\" FontSize=\"10\" Foreground=\"" + dim + L"\" HorizontalAlignment=\"Left\""
            L" VerticalAlignment=\"Top\" Margin=\"5,3,0,0\""
            L" AutomationProperties.AccessibilityView=\"Raw\"/>";
    body += cell(0, 1, LayoutNumW(g.t));
    body += cell(2, 1, LayoutNumW(g.b));
    body += cell(1, 0, LayoutNumW(g.l));
    body += cell(1, 2, LayoutNumW(g.r));
    body += L"<Grid Grid.Row=\"1\" Grid.Column=\"1\">" + inner + L"</Grid></Grid>";

    return L"<Border BorderThickness=\"1\" BorderBrush=\"" + dim +
           (hc ? L"\"" : L"\" Background=\"" + tint + L"\"") + L">" + body + L"</Border>";
}

static std::wstring DetailRow(const std::wstring& term, const std::wstring& value,
                             const std::wstring& ink, const std::wstring& dim)
{
    return L"<Grid Margin=\"0,0,0,3\" ColumnSpacing=\"8\"><Grid.ColumnDefinitions><ColumnDefinition Width=\"2*\"/>"
           L"<ColumnDefinition Width=\"3*\"/></Grid.ColumnDefinitions>"
           L"<TextBlock Grid.Column=\"0\" Text=\"" + DevToolsXmlEscape(term) + L"\" FontSize=\"11\" Foreground=\"" + dim +
           L"\" TextWrapping=\"Wrap\"/>"
           L"<TextBlock Grid.Column=\"1\" Text=\"" + DevToolsXmlEscape(value) + L"\" FontSize=\"11\" FontFamily=\"Consolas\""
           L" Foreground=\"" + ink + L"\" TextWrapping=\"Wrap\"/></Grid>";
}
static std::wstring DetailGroup(const std::wstring& caption, const std::wstring& dim)
{
    return L"<TextBlock Text=\"" + DevToolsXmlEscape(caption) + L"\" FontSize=\"10\" CharacterSpacing=\"80\""
           L" Foreground=\"" + dim + L"\" TextWrapping=\"Wrap\" Margin=\"0,0,0,5\"/>";
}

// The diagram is compact, not to scale; the values remain exact. Details stay behind More.
static std::wstring BuildBoxModel(const DevToolsWindowLayout& L, const std::vector<DevToolsCardRow>& rows,
                                  const std::wstring& ink, const std::wstring& dim, std::wstring& more)
{
    const DevToolsRing margin  = RingFromRows(rows, L"Margin");
    const DevToolsRing border  = RingFromRows(rows, L"BorderThickness");
    const DevToolsRing padding = RingFromRows(rows, L"Padding");

    const double rw = (double)L.renderW, rh = (double)L.renderH;
    const double bw = border.present  ? border.l + border.r : 0,  bh = border.present  ? border.t + border.b : 0;
    const double pw = padding.present ? padding.l + padding.r : 0, ph = padding.present ? padding.t + padding.b : 0;
    const std::wstring sBorder  = BoxSizeText(rw, rh);
    const std::wstring sContent = BoxSizeText(rw - bw - pw, rh - bh - ph);
    const bool degenerate = (rw - bw - pw) < 0 || (rh - bh - ph) < 0;

    const std::wstring tintMargin  = L"{ThemeResource DevToolsMarginFill}";
    const std::wstring tintPadding = L"{ThemeResource DevToolsPaddingFill}";
    const std::wstring tintContent = L"{ThemeResource DevToolsContentFill}";

    const bool hc = SystemHighContrast();
    std::wstring m = L"<Grid MinHeight=\"32\">";
    if (!hc) {
        m += L"<Rectangle Fill=\"" + tintContent + L"\""
             L" HorizontalAlignment=\"Stretch\" VerticalAlignment=\"Stretch\"/>";
    }
    m += L"<Border BorderThickness=\"1\" BorderBrush=\"" + ink + L"\"/>";
    m += L"<StackPanel Spacing=\"1\" Margin=\"6,4,6,4\" HorizontalAlignment=\"Center\""
         L" VerticalAlignment=\"Center\">";
    m += L"<TextBlock Text=\"" + DevToolsXmlEscape(degenerate ? std::wstring(L"n/a") : sContent) +
         L"\" FontSize=\"12\" FontFamily=\"Consolas\" FontWeight=\"SemiBold\" Foreground=\"" + ink +
         L"\" HorizontalAlignment=\"Center\" TextTrimming=\"CharacterEllipsis\" TextWrapping=\"NoWrap\""
         L" AutomationProperties.Name=\"content box " + DevToolsXmlEscape(sContent) + L"\"/>";
    m += L"</StackPanel></Grid>";

    if (padding.present) m = RingMarkup(L"padding", padding, ink, dim, tintPadding, hc, m);
    if (margin.present) m = RingMarkup(L"margin", margin, ink, dim, tintMargin, hc, m);

    std::wstring out = L"<StackPanel Spacing=\"0\" Margin=\"0,8,0,0\""
                       L" AutomationProperties.AutomationId=\"WinAppDevToolsBoxModel\">";
    out += LR"(<StackPanel.Resources><ResourceDictionary><ResourceDictionary.ThemeDictionaries>
<ResourceDictionary x:Key="Light"><SolidColorBrush x:Key="DevToolsMarginFill" Color="#F3DAC8"/>
<SolidColorBrush x:Key="DevToolsPaddingFill" Color="#DFE8CD"/><SolidColorBrush x:Key="DevToolsContentFill" Color="#BBDAD6"/></ResourceDictionary>
<ResourceDictionary x:Key="Dark"><SolidColorBrush x:Key="DevToolsMarginFill" Color="#5C4235"/>
<SolidColorBrush x:Key="DevToolsPaddingFill" Color="#334D3C"/><SolidColorBrush x:Key="DevToolsContentFill" Color="#315459"/></ResourceDictionary>
<ResourceDictionary x:Key="HighContrast"><SolidColorBrush x:Key="DevToolsMarginFill" Color="{ThemeResource SystemColorWindowColor}"/>
<SolidColorBrush x:Key="DevToolsPaddingFill" Color="{ThemeResource SystemColorWindowColor}"/><SolidColorBrush x:Key="DevToolsContentFill" Color="{ThemeResource SystemColorWindowColor}"/></ResourceDictionary>
</ResourceDictionary.ThemeDictionaries></ResourceDictionary></StackPanel.Resources>)";
    out += m;
    out += L"</StackPanel>";

    more = DetailGroup(L"THIS ELEMENT", dim);
    if (L.haveDesired)
        more += DetailRow(L"asked for", BoxSizeText(L.desiredW, L.desiredH) +
                          (margin.present && !margin.Zero() ? std::wstring(L" with margin") : std::wstring()), ink, dim);
    if (L.haveRender)  more += DetailRow(L"arranged",  sBorder, ink, dim);
    if (border.present)
        more += DetailRow(L"border (left, top, right, bottom)",
            LayoutNumW(border.l) + L", " + LayoutNumW(border.t) + L", " +
            LayoutNumW(border.r) + L", " + LayoutNumW(border.b), ink, dim);
    if (L.haveOffset)  more += DetailRow(L"placed at", LayoutNumW(L.offsetX) + L", " + LayoutNumW(L.offsetY), ink, dim);
    if (L.haveActual && L.haveRender &&
        (fabs(L.actualW - rw) > 0.5 || fabs(L.actualH - rh) > 0.5))
        more += DetailRow(L"text extent", BoxSizeText(L.actualW, L.actualH), ink, dim);
    if (degenerate)
        more += L"<TextBlock Text=\"Content is negative. Padding and border exceed the arranged size.\""
                L" FontSize=\"11\" TextWrapping=\"Wrap\" Margin=\"0,0,0,3\" Foreground=\"" + dim + L"\"/>";

    if (!L.parentType.empty()) {
        more += L"<TextBlock Height=\"8\"/>";
        more += DetailGroup(L"ARRANGED BY " + ShortType(L.parentType), dim);
        if (!L.parentOrientation.empty()) more += DetailRow(L"orientation", L.parentOrientation, ink, dim);
        if (!L.parentPadding.empty())     more += DetailRow(L"its padding", L.parentPadding, ink, dim);
        if (!L.parentSpacing.empty())     more += DetailRow(L"its spacing", L.parentSpacing, ink, dim);
        if (L.childIndex >= 0 && L.childCount > 0)
            more += DetailRow(L"this child", std::to_wstring(L.childIndex + 1) + L" of " +
                                             std::to_wstring(L.childCount), ink, dim);
        if (!L.gridRow.empty() || !L.gridColumn.empty()) {
            std::wstring cell = L"row " + (L.gridRow.empty() ? std::wstring(L"0") : L.gridRow) +
                                L", col " + (L.gridColumn.empty() ? std::wstring(L"0") : L.gridColumn);
            auto span = [](const std::wstring& s) { return !s.empty() && s != L"1"; };
            if (span(L.gridRowSpan))    cell += L" (spans " + L.gridRowSpan + L" rows)";
            if (span(L.gridColumnSpan)) cell += L" (spans " + L.gridColumnSpan + L" cols)";
            more += DetailRow(L"grid cell", cell, ink, dim);
        }
    }
    return out;
}

static std::wstring BuildParentDecidesBlock(const DevToolsWindowLayout& L)
{
    if (L.parentType.empty()) return L"";
    const bool anyDetail = !L.parentOrientation.empty() || !L.parentSpacing.empty() || !L.parentPadding.empty()
                        || L.childIndex >= 0 || L.haveInParent || !L.gridRow.empty() || !L.gridColumn.empty();
    if (!anyDetail) return L"";

    std::wstring m;
    m += L"<TextBlock Text=\"PARENT DECIDES\"" DT_SECTION_CAPTION
         L" Margin=\"0,10,0,0\"/>";
    m += L"<StackPanel Spacing=\"0\" Margin=\"0,-4,0,0\""
         L" AutomationProperties.AutomationId=\"WinAppDevToolsParentDecides\">";

    m += LayoutLine(L"Container", ShortType(L.parentType), true);
    if (!L.parentOrientation.empty()) m += LayoutLine(L"Orientation", L.parentOrientation, false);
    if (!L.parentPadding.empty())     m += LayoutLine(L"Its padding", L.parentPadding, false);
    if (!L.parentSpacing.empty())     m += LayoutLine(L"Its spacing", L.parentSpacing, false);
    if (L.haveParentBox)              m += LayoutLine(L"Its content box", LayoutNumW(L.parentW) + L" \u00D7 " + LayoutNumW(L.parentH), false);
    if (L.haveInParent)               m += LayoutLine(L"Placed in it at", LayoutNumW(L.inParentX) + L", " + LayoutNumW(L.inParentY), false);
    if (L.childIndex >= 0 && L.childCount > 0)
        m += LayoutLine(L"Child", std::to_wstring(L.childIndex + 1) + L" of " + std::to_wstring(L.childCount), false);
    if (!L.gridRow.empty() || !L.gridColumn.empty()) {
        std::wstring cell = L"row " + (L.gridRow.empty() ? std::wstring(L"0") : L.gridRow)
                          + L", col " + (L.gridColumn.empty() ? std::wstring(L"0") : L.gridColumn);
        auto span = [](const std::wstring& s) { return !s.empty() && s != L"1"; };
        if (span(L.gridRowSpan))    cell += L" (spans " + L.gridRowSpan + L" rows)";
        if (span(L.gridColumnSpan)) cell += L" (spans " + L.gridColumnSpan + L" cols)";
        m += LayoutLine(L"Grid cell", cell, false);
    }

    std::wstring why;
    auto num = [](const std::wstring& s, double& outV) -> bool {
        if (s.empty()) return false;
        wchar_t* end = nullptr;
        const double v = wcstod(s.c_str(), &end);
        if (end == s.c_str() || !(v == v)) return false;
        outV = v; return true;
    };
    if (L.haveInParent && L.childIndex == 0) {
        double padTop = 0, padLeft = 0;
        if (!L.parentPadding.empty()) {
            const std::vector<std::wstring> p = SplitFields(L.parentPadding, 4);
            num(p[0], padLeft); num(p[1], padTop);
        }
        if ((padTop > 0.5 || padLeft > 0.5) &&
            fabs((double)L.inParentY - padTop) < 0.5 && fabs((double)L.inParentX - padLeft) < 0.5)
        {
            why = L"It sits exactly on " + ShortType(L.parentType) + L"'s padding (" +
                  LayoutNumW(padLeft) + L", " + LayoutNumW(padTop) +
                  L"). It is the FIRST child, so no spacing applies. That gap belongs to the parent, "
                  L"not to this element's Margin.";
        }
    } else if (L.childIndex > 0 && !L.parentSpacing.empty()) {
        double sp = 0;
        if (num(L.parentSpacing, sp) && sp > 0.5) {
            why = L"It is child " + std::to_wstring(L.childIndex + 1) + L", so " + ShortType(L.parentType) +
                  L"'s Spacing (" + LayoutNumW(sp) + L") is added above it on top of any Margin.";
        }
    }
    if (!why.empty()) {
        m += L"<Border" DT_NOTE_BOX L">";
        m += L"<TextBlock Text=\"" + DevToolsXmlEscape(why) + L"\""
             DT_NOTE_TEXT L"/></Border>";
    }
    m += L"</StackPanel>";
    return m;
}

static std::wstring BuildLayoutSection(const DevToolsWindowLayout& L, const std::vector<DevToolsCardRow>& rows)
{
    // Named as resource keys, not hand-resolved literals: the pane's pre-parse substitution resolves each key
    // once and caches it for the process, and naming keys is what lets High Contrast redefine them.
    const std::wstring ink = L"{ThemeResource TextFillColorPrimaryBrush}";
    const std::wstring dim = L"{ThemeResource TextFillColorSecondaryBrush}";

    std::wstring m = L"<StackPanel Spacing=\"0\""
                     L" AutomationProperties.AutomationId=\"WinAppDevToolsBoxModel\">";

    std::wstring more;
    m += BuildBoxModel(L, rows, ink, dim, more);
    const bool haveBoth = L.haveDesired && L.haveRender;

    auto rowValue = [&rows](const wchar_t* n) -> std::wstring {
        for (const auto& r : rows) if (r.name == n) return r.value;
        return std::wstring();
    };
    auto asNumber = [](const std::wstring& s, double& out) -> bool {
        if (s.empty() || s == L"inf" || s == L"Auto") return false;
        wchar_t* end = nullptr;
        double v = wcstod(s.c_str(), &end);
        if (end == s.c_str() || !(v == v)) return false;
        out = v; return true;
    };
    std::wstring why;
    if (haveBoth) {
        // DesiredSize includes Margin and never exceeds the slot the parent offered; RenderSize excludes Margin
        // and keeps an explicit Width even when that overflows the slot. Compare like with like.
        const DevToolsRing margin = RingFromRows(rows, L"Margin");
        const double mw = margin.present ? margin.l + margin.r : 0;
        // DesiredSize is floored at zero, so negative margins or a margin wider than the slot must be clamped too.
        const double dw = L.desiredW, rw = L.renderW, took = (std::max)(0.0, rw + mw);
        const double inside = (std::max)(0.0, dw - mw);
        double maxW = 0, minW = 0, fixedW = 0;
        const bool hasMax = asNumber(rowValue(L"MaxWidth"), maxW);
        const bool hasMin = asNumber(rowValue(L"MinWidth"), minW);
        const bool hasWidth = asNumber(rowValue(L"Width"), fixedW);
        if (hasMax && fabs(rw - maxW) < 0.5)
            why = L"Its width is sitting exactly on MaxWidth (" + LayoutNumW(maxW) +
                  L"). That clamp is what decided this size, not the content and not the parent.";
        else if (hasWidth && fabs(rw - fixedW) < 0.5 && took > dw + 0.5)
            why = L"Its Width (" + LayoutNumW(fixedW) + L") is larger than the " + LayoutNumW(inside) +
                  L" its parent offered" + (mw > 0.5 ? std::wstring(L" inside its Margin") : std::wstring()) +
                  L", so it is clipped. Lower Width, or give the parent more room.";
        else if (hasMin && fabs(rw - minW) < 0.5 && minW > inside + 0.5)
            why = L"Its width is being held up by MinWidth (" + LayoutNumW(minW) +
                  L"), which is larger than the " + LayoutNumW(inside) + L" the content asked for.";
        else if (took > dw + 0.5 && !rowValue(L"HorizontalAlignment").empty() && rowValue(L"HorizontalAlignment") != L"Stretch")
            why = L"It got MORE width than it asked for even though HorizontalAlignment is " +
                  rowValue(L"HorizontalAlignment") + L". Check the parent's layout.";
        else if (took < dw - 0.5)
            why = L"It got LESS width than it asked for, so part of it may be clipped. Check the space the "
                  L"parent had to give.";
        else if (rw <= 0.5 && (double)L.renderH <= 0.5)
            why = L"It has no size. Check Visibility, an empty parent, or a zero-width constraint.";
    }
    if (!why.empty()) {
        m += L"<Border Margin=\"0,8,0,0\" Padding=\"9,7,9,7\" CornerRadius=\"4\""
             L" Background=\"{ThemeResource CardBackgroundFillColorSecondaryBrush}\">";
        m += L"<TextBlock Text=\"" + DevToolsXmlEscape(why) + L"\""
             DT_NOTE_TEXT L"/></Border>";
    }

    m += L"<StackPanel Spacing=\"0\" Margin=\"0,7,0,0\" AutomationProperties.AutomationId=\"WinAppDevToolsBoxModelDetail\">";
    m += more;
    m += L"</StackPanel>";

    m += L"</StackPanel>";
    return m;
}

// The Layout tab: UpdatePaneSections fills the body with BuildLayoutSection, or shows the line below for an element
// without a layout.
static std::wstring BuildLayoutPanel()
{
    std::wstring m = L"<StackPanel x:Name=\"DetailLayoutPanel\" Visibility=\"" +
        std::wstring(g_detailLayoutSelected ? L"Visible" : L"Collapsed") +
        L"\" AutomationProperties.AutomationId=\"WinAppDevToolsLayoutPanel\">";
    m += L"<StackPanel x:Name=\"LayoutSectionBody\""
         L" AutomationProperties.AutomationId=\"WinAppDevToolsSizeSpacingBody\"/>";
    m += L"<TextBlock x:Name=\"LayoutUnavailable\" Visibility=\"Collapsed\""
         L" Text=\"Layout information is not available for this element.\" TextWrapping=\"Wrap\""
         DT_FG_SECONDARY L"/>";
    m += L"</StackPanel>";
    return m;
}
