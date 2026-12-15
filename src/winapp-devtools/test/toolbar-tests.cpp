// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

#include "DevToolsTheme.h"
#include "DevToolsTreeLayout.h"

#include <cstdio>
#include <filesystem>
#include <fstream>
#include <string>
#include <utility>
#include "DevToolsTestCheck.h"

#include <regex>
#include <set>

static std::string ReadText(const std::filesystem::path& path)
{
    std::ifstream input(path, std::ios::binary);
    return std::string(std::istreambuf_iterator<char>(input), std::istreambuf_iterator<char>());
}

// A translation unit split into #include "X.*.inc" parts, read as the compiler sees it.
static std::string ReadUnit(const std::filesystem::path& path)
{
    std::string text = ReadText(path), out;
    size_t pos = 0;
    for (size_t at; (at = text.find("#include \"", pos)) != std::string::npos; ) {
        const size_t close = text.find('"', at + 10);
        const std::string name = text.substr(at + 10, close - at - 10);
        out += text.substr(pos, at - pos);
        out += name.size() > 4 && name.compare(name.size() - 4, 4, ".inc") == 0
            ? ReadText(path.parent_path() / name) : text.substr(at, close + 1 - at);
        pos = close + 1;
    }
    return out + text.substr(pos);
}

static size_t CountOf(const std::string& text, const std::string& value)
{
    size_t count = 0;
    for (size_t pos = text.find(value); pos != std::string::npos; pos = text.find(value, pos + value.size()))
        ++count;
    return count;
}

static void TestThemeTarget()
{
    Check(DevToolsTheme::ToggleTarget(DevToolsTheme::kLight) == DevToolsTheme::kDark,
                 "Light targets Dark");
    Check(DevToolsTheme::ToggleTarget(DevToolsTheme::kDark) == DevToolsTheme::kLight,
                 "Dark targets Light");
    Check(DevToolsTheme::ToggleTarget(DevToolsTheme::kDefault) == DevToolsTheme::kDark,
                 "an unexpected effective theme safely targets Dark");
}

static void TestThemeSwitchPaintsRoot()
{
    Check(DevToolsTheme::SwitchPaintsRoot(false, true, false, false),
                 "a window with no backdrop and no root Background gets a themed root");
    Check(!DevToolsTheme::SwitchPaintsRoot(false, true, true, false),
                 "a backdrop (Mica, Acrylic) already follows the content theme, so the root stays transparent");
    Check(!DevToolsTheme::SwitchPaintsRoot(false, true, false, true),
                 "an app's own root Background is never overwritten");
    Check(!DevToolsTheme::SwitchPaintsRoot(false, false, false, false),
                 "when the backdrop cannot be read, the root is left alone rather than covering one");
    Check(!DevToolsTheme::SwitchPaintsRoot(true, true, false, false),
                 "High Contrast keeps the system's own background");
    Check(DevToolsTheme::RootBackgroundArgb(DevToolsTheme::kDark) == 0xFF000000u &&
          DevToolsTheme::RootBackgroundArgb(DevToolsTheme::kLight) == 0xFFFFFFFFu,
                 "the root is painted the colour a window without a backdrop shows in that theme");
    Check(!DevToolsTheme::BrushPaints(false, false, false, 0),
                 "no Background paints nothing");
    Check(!DevToolsTheme::BrushPaints(true, true, true, 0),
                 "a default style's Transparent Background paints nothing, so the root can still be painted");
    Check(DevToolsTheme::BrushPaints(true, true, true, 1) && DevToolsTheme::BrushPaints(true, true, false, 0),
                 "a visible colour or any other brush is the app's own background");
}

static void TestToolbarContract()
{
    const std::filesystem::path testDir = std::filesystem::path(__FILE__).parent_path();
    const std::filesystem::path tapDir = testDir.parent_path() / "native" / "WinApp.DevTools.Native";
    const std::string xaml = ReadText(tapDir / "xaml" / "toolbar.xaml");
    const std::string selectionPanel = ReadText(tapDir / "xaml" / "selection-panel.xaml");
    const std::string windowShell = ReadText(tapDir / "xaml-window" / "window-shell.xaml");
    const std::string overlay = ReadUnit(tapDir / "DevToolsOverlay.cpp");
    const std::string theme = ReadText(tapDir / "DevToolsTheme.h");
    const std::string window = ReadUnit(tapDir / "DevToolsWindow.cpp");
    const std::string routing = ReadText(tapDir / "DevToolsTap.Route1Read.inc");
    Check(routing.find("const bool claimedByWindow = !ExternalInspectorOwner_ui() &&") != std::string::npos &&
          routing.find("if (!ExternalInspectorOwner_ui() && DevToolsWindow_IsOpen())") != std::string::npos &&
          routing.find("if (!ExternalInspectorOwner_ui()) DevToolsWindow_RereadSelection(wire);") != std::string::npos,
        "external inspector ownership suppresses native selection and reread updates without suppressing broadcasts");
    Check(!xaml.empty(), "toolbar.xaml is readable");
    Check(!selectionPanel.empty(), "selection-panel.xaml is readable");
    Check(!windowShell.empty(), "window-shell.xaml is readable");
    Check(!overlay.empty(), "DevToolsOverlay.cpp is readable");
    Check(!window.empty(), "DevToolsWindow.cpp is readable");
    const auto settingsGrid = windowShell.find("<Grid x:Name=\"SettingsPage\" Visibility=\"Collapsed\" MaxWidth=\"1000\"");
    const auto settingsScroll = windowShell.find("<ScrollViewer ZoomMode=\"Disabled\"", settingsGrid);
    Check(settingsGrid != std::string::npos &&
          settingsScroll != std::string::npos &&
          windowShell.find("<StackPanel Margin=\"24\" Spacing=\"20\">", settingsScroll) < windowShell.find("</ScrollViewer>", settingsScroll) &&
          windowShell.find("<Grid MaxWidth=", settingsScroll) == std::string::npos &&
          windowShell.find("<StackPanel Margin=\"24\" Spacing=\"20\" MaxWidth=") == std::string::npos,
        "Settings constrains its viewport before scroll measurement so resizing cannot recenter an undersized desired extent");
    Check(windowShell.find("x:Name=\"TreeScroll\" Grid.Row=\"2\" Margin=\"4,4,8,8\"") != std::string::npos &&
          windowShell.find("x:Key=\"TreeViewItemPresenterMargin\">2,1</Thickness>") != std::string::npos &&
          window.find("root.FindName(L\"ExpandCollapseChevron\").try_as<DevToolsXC::Grid>()") != std::string::npos &&
          window.find("chevron.Padding({6, 0, 6, 0})") != std::string::npos,
        "tree rows tighten the left inset and native chevron gap with a 24-DIP hit target");
    Check(std::wstring(DevToolsTreeLayout::TypeIconGlyph(L"Grid")) == L"\uE80A" &&
          std::wstring(DevToolsTreeLayout::TypeIconGlyph(L"StackPanel")) == L"\uE8FD" &&
          std::wstring(DevToolsTreeLayout::TypeIconGlyph(L"TextBlock")) == L"\uE8D2" &&
          std::wstring(DevToolsTreeLayout::TypeIconGlyph(L"Border")) == L"\uE739" &&
          std::wstring(DevToolsTreeLayout::TypeIconGlyph(L"CustomWidget")) == L"\uE739",
        "tree icons distinguish containers and text while unknown controls use a neutral outline");
    Check(window.find("icon.Glyph(DevToolsTreeLayout::TypeIconGlyph(g_treeShortType[index]))") != std::string::npos &&
          window.find("x:Name=\"TypeIcon\" FontSize=\"12\" MinWidth=\"16\"") != std::string::npos &&
          window.find("Ring thickness is schematic") == std::string::npos,
        "recycled tree rows refresh their small type icon and the box model omits the explanatory caption");
    Check(window.find("BuildFitThumb") == std::string::npos &&
          window.find("DevToolsMarginFill") != std::string::npos &&
          window.find("DevToolsPaddingFill") != std::string::npos &&
          window.find("DevToolsContentFill") != std::string::npos &&
          window.find("BoxSizeText(rw - bw - pw, rh - bh - ph)") != std::string::npos &&
          window.find("border (left, top, right, bottom)") != std::string::npos,
        "the compact box diagram keeps measured content size and exact border details without a thumbnail");
    const auto repositionStart = overlay.find("static void RepositionToolbar()");
    const auto repositionEnd = overlay.find("static void ReanchorSelectionNow();", repositionStart);
    const auto reposition = overlay.substr(repositionStart, repositionEnd - repositionStart);
    Check(reposition.find("ConstrainToolbarWidth();") != std::string::npos &&
          reposition.find("ShowARow(g_aRowOpen, /*animate*/ false);") != std::string::npos &&
          reposition.find("if (g_pinned)") != std::string::npos &&
          overlay.find("static void ShowARow(bool open, bool animate = true)") != std::string::npos &&
          overlay.find("if (animate && open && g_toolbarVisible) BeginNamedStoryboard") != std::string::npos,
        "resizing preserves toolbar geometry and state without replaying the normal open animation");
    auto tag = [](const std::string& text, const char* name) {
        const auto start = text.find(std::string("x:Name=\"") + name + "\"");
        return start == std::string::npos ? std::string() : text.substr(start, text.find('>', start) - start);
    };
    Check(tag(xaml, "DevToolsMenuSettings").find("Text=\"Settings\"") != std::string::npos,
        "the Settings menu label has no ellipsis");
    Check(tag(xaml, "DevToolsChip").find("CornerRadius=\"8\"") != std::string::npos &&
          tag(xaml, "DevToolsBar").find("CornerRadius=\"8\"") != std::string::npos &&
          xaml.find("<Border Background=\"$SURFACE$\" CornerRadius=\"8\"") != std::string::npos,
        "the compact and expanded toolbar use the same corner radius");
    const auto compactGrip = tag(xaml, "DevToolsChipGrip");
    const auto expandedGripStart = xaml.find("<PathIcon", xaml.find("x:Name=\"DevToolsToolbarMove\""));
    const auto expandedGrip = xaml.substr(expandedGripStart, xaml.find('>', expandedGripStart) - expandedGripStart);
    const auto gripData = [](const std::string& icon) {
        const auto start = icon.find("Data=\"");
        return start == std::string::npos ? std::string() : icon.substr(start, icon.find('"', start + 6) - start);
    };
    Check(!gripData(compactGrip).empty() && gripData(compactGrip) == gripData(expandedGrip) &&
          compactGrip.find("Width=\"16\" Height=\"16\" Foreground=\"$TEXTDIM$\"") != std::string::npos &&
          xaml.find("DevToolsChipDot") == std::string::npos && xaml.find("DevToolsGlowHalo") == std::string::npos,
        "the compact pill uses the expanded toolbar grab icon instead of a status dot");
    for (const char* name : { "PickBtn", "FocusBtn", "JmxBtn" }) {
        const auto button = tag(windowShell, name);
        Check(button.find("MinHeight=\"32\"") != std::string::npos &&
              button.find(" Height=") == std::string::npos && button.find(" Width=") == std::string::npos,
            "inspector command buttons grow with their scaled glyph and filter");
        Check(button.find("Padding=") == std::string::npos &&
              button.find("VerticalAlignment=\"Center\"") != std::string::npos,
            "inspector command buttons use WinUI padding without stretching to fill the row");
    }
    Check(windowShell.find("<Grid MinWidth=\"28\" MinHeight=\"28\">") == std::string::npos,
        "inspector icons do not reserve extra space inside the standard button padding");
    Check(windowShell.find("<TextBlock Text=\"&#xE90A;\" FontFamily=\"Segoe Fluent Icons,Segoe MDL2 Assets\"") != std::string::npos &&
          tag(windowShell, "AddCommentBtn").find(" Height=") == std::string::npos &&
          windowShell.find("FontSize=\"14\" IsTextScaleFactorEnabled=\"True\"") != std::string::npos,
        "the details header Comment glyph grows with text scaling");
    const auto commentStart = windowShell.find("<Button x:Name=\"AddCommentBtn\"");
    const auto commentButton = windowShell.substr(commentStart, windowShell.find("</Button>", commentStart) - commentStart);
    Check(commentButton.find("Style=\"{StaticResource SubtleButtonStyle}\"") != std::string::npos &&
          commentButton.find("Text=\"Comment\"") == std::string::npos &&
          commentButton.find("AutomationProperties.Name=\"Add comment\"") != std::string::npos &&
          commentButton.find("ToolTipService.ToolTip=\"Comment on this element\"") != std::string::npos,
        "the header comment action is icon-only and subtle without losing its accessible label or tooltip");
    const auto badge = tag(xaml, "DevToolsCommentBadge");
    Check(badge.find("MinHeight=") != std::string::npos && badge.find(" Height=") == std::string::npos &&
          badge.find("Padding=") != std::string::npos &&
          windowShell.find("<InfoBadge x:Name=\"CommentsBadge\"") != std::string::npos,
        "the toolbar badge measures its text while the inspector retains the native InfoBadge");
    Check(windowShell.find("<NavigationView x:Name=\"InspectorNav\"") != std::string::npos &&
          window.find("DevToolsXC::TreeView") != std::string::npos &&
          xaml.find("<ToggleSplitButton x:Name=\"DevToolsToolbarComments\"") != std::string::npos &&
          xaml.find("<MenuFlyout x:Name=\"DevToolsMenu\"") != std::string::npos,
        "scaling keeps native navigation, tree, split button and toolbar menus");
    Check(tag(windowShell, "DetailsHeader").find("MinHeight=\"52\"") != std::string::npos &&
          tag(windowShell, "DetailsHeader").find("Grid.Row=\"0\"") != std::string::npos &&
          windowShell.find("<RowDefinition Height=\"52\"/>") == std::string::npos,
        "the details header uses a content-sized row instead of clipping to 52 DIPs");
    Check(windowShell.find("ExpanderChevronButtonSize") == std::string::npos &&
          windowShell.find("ExpanderChevronGlyphSize") == std::string::npos &&
          windowShell.find("ColumnDefinitions=\"2*,3*\"") != std::string::npos,
        "property expanders retain platform chevrons and share the available header width");
    Check(tag(xaml, "DevToolsChip").find(" Height=") == std::string::npos &&
          tag(xaml, "DevToolsBar").find(" Width=") == std::string::npos &&
          tag(xaml, "DevToolsBar").find(" Height=") == std::string::npos &&
          overlay.find("g_protoSink[24].Bind(&IID_SizeChanged_Del, &OnToolbarSizeChanged)") != std::string::npos,
        "both floating toolbar surfaces resize and re-anchor after their content changes");
    Check(window.find("msg == WM_DPICHANGED || msg == WM_SETTINGCHANGE") != std::string::npos &&
          window.find("SetInspectorIcon(hwnd);") != std::string::npos,
        "the native caption reloads system-sized icons when display or system settings change");
    Check(xaml.find("HorizontalScrollMode=\"Enabled\" HorizontalScrollBarVisibility=\"Auto\"") != std::string::npos &&
          overlay.find("ConstrainToolbarWidth();") != std::string::npos &&
          overlay.find("content.try_as<DevToolsXC::ScrollViewer>()") != std::string::npos,
        "the toolbar keeps its actions wired and scrollable when the app is narrower than its scaled content");
    const auto bodyStart = selectionPanel.find("<ScrollViewer ");
    const auto bodyEnd = selectionPanel.find("</ScrollViewer>", bodyStart);
    Check(bodyStart != std::string::npos && bodyEnd != std::string::npos &&
          CountOf(selectionPanel, "<ScrollViewer ") == 1 &&
          selectionPanel.find("x:Name=\"DevToolsSelTitle\"", bodyStart) < bodyEnd &&
          selectionPanel.find("x:Name=\"DevToolsSelComment\"", bodyStart) < bodyEnd &&
          selectionPanel.find("x:Name=\"DevToolsSelOpen\"", bodyStart) < bodyEnd,
        "the comment header, editor and footer share one scroll path instead of clipping enlarged text");
    Check(windowShell.find("x:Name=\"PBindRestoreConfirm\" Visibility=\"Collapsed\"") != std::string::npos &&
          windowShell.find("x:Name=\"PBindRestoreYes\"") != std::string::npos &&
          windowShell.find("x:Name=\"PBindRestoreCancel\"") != std::string::npos &&
          window.find("action.GetString(L\"state\") == L\"confirmation-required\"") != std::string::npos,
          "owner-wide Restore has a separate, runtime-scoped confirmation with an explicit Cancel action");
    Check(window.find("This replacement is temporary: generated compiled-binding updates can overwrite it.") != std::string::npos &&
          windowShell.find("Generated compiled-binding updates can overwrite it.") != std::string::npos,
          "compiled-to-regular replacement warns before Apply and in the x:Bind explanation");
    Check(window.find("AutomationProperties::SetName(list, L\"UI Elements\")") != std::string::npos,
                 "the visual tree name describes its contents without repeating its role");
    const auto propsScroll = windowShell.find("<ScrollViewer x:Name=\"PropsScroll\"");
    const auto propsScrollEnd = windowShell.find('>', propsScroll);
    Check(propsScroll != std::string::npos && propsScrollEnd != std::string::npos &&
                     windowShell.substr(propsScroll, propsScrollEnd - propsScroll).find(
                         "AutomationProperties.Name=\"Properties\"") != std::string::npos,
                 "the properties scroller name describes its contents without repeating its role");
    Check(CountOf(windowShell, "<Border x:Name=\"PExpFrame\" Padding=\"8\" Background=\"Transparent\">") == 2,
                 "editable and read-only Expander content has padding without an extra frame or fill");
    Check(CountOf(selectionPanel, "AutomationProperties.AutomationId=\"DevToolsSelCommentSave\"") == 1 &&
                     selectionPanel.find("AutomationProperties.Name=\"Save comment\"") != std::string::npos &&
                     overlay.find("g_selCommentSaveSink.Bind(&IID_RoutedEventHandler_Del, &OnSelCommentSaveClick)") != std::string::npos,
                 "inline comment has one accessible Save action wired to the shared commit");
    Check(xaml.find("-10000") == std::string::npos &&
                     overlay.find("kParkedPos") == std::string::npos,
                 "hidden toolbar and comment markers do not enlarge popup bounds by parking");
    Check(xaml.find("x:Name=\"DevToolsBar\" Visibility=\"Collapsed\"") != std::string::npos &&
                     CountOf(xaml, "<Grid Visibility=\"Collapsed\" Canvas.ZIndex=\"1010\"") == 6,
                 "action bar and all docking targets start collapsed");
    Check(overlay.find("DevToolsUiEvent::GotFocus, g_protoSink[12], &OnPillGotFocus") != std::string::npos &&
                     overlay.find("DevToolsUiEvent::GotFocus, g_protoSink[13], &OnToolbarGotFocus") != std::string::npos &&
                     overlay.find("DevToolsUiEvent::LostFocus, g_protoSink[14], &OnToolbarLostFocus") != std::string::npos,
                 "keyboard focus opens actions and keeps the toolbar visible");
    Check(xaml.find("<Button x:Name=\"DevToolsChip\" Style=\"{x:Null}\" AllowFocusOnInteraction=\"False\"") != std::string::npos &&
                     overlay.find("wireNamedClick(L\"DevToolsChip\", g_protoSink[23], &OnPillInvoked)") != std::string::npos &&
                     overlay.find("AddHandler(DevToolsX::UIElement::PointerPressedEvent()") != std::string::npos,
                 "the collapsed pill is a Button UI Automation can invoke, and pressing it starts a drag");
    Check(overlay.find("SetWindowsHookExW(WH_GETMESSAGE, &PickShortcutHookProc") != std::string::npos &&
                     overlay.find("InstallPickShortcutHook();") != std::string::npos &&
                     window.find("if (key == 'P')") != std::string::npos &&
                     window.find("ToggleWindowPick();") != std::string::npos,
                 "Ctrl+Shift+P toggles pick mode from the app, including open flyouts, and from the inspector");
    const size_t splitterAt = windowShell.find("<Thumb x:Name=\"PaneSplitter\"");
    Check(splitterAt != std::string::npos &&
                     windowShell.find("IsTabStop=\"True\"", splitterAt) < windowShell.find("/>", splitterAt) &&
                     window.find("DevToolsAddPreviewKeyDown(splitUi, splitKeys, &ktok)") != std::string::npos &&
                     window.find("DevToolsAddPreviewKeyDown(thumb,") == std::string::npos,
                 "the pane splitter is a tab stop that the arrow keys move");
    Check(windowShell.find("<TextBlock x:Name=\"TreeNoMatches\" Grid.Row=\"0\" Visibility=\"Collapsed\"") != std::string::npos &&
                     window.find("SetTreeNoMatches(queryRaw, shown == 0);") != std::string::npos,
                 "a tree filter with no matches says so instead of showing an empty pane");
    const auto readStart = windowShell.find("<ContentControl x:Name=\"TmplExpRead\">");
    const auto readEnd = windowShell.find("</ContentControl>", readStart);
    const std::string readExpansion = readStart != std::string::npos && readEnd != std::string::npos
        ? windowShell.substr(readStart, readEnd - readStart) : std::string();
    for (const auto* name : {"PWitAuthored", "POrigin", "PWitSession", "PSessionText", "PSessionNote", "PWitChain", "PChain"})
        Check(CountOf(readExpansion, std::string("x:Name=\"") + name + "\"") == 1,
            "read-only expansion provides each production provenance target");

    for (const std::string& id : {
            "DevToolsToolbarPick", "DevToolsToolbarComments", "DevToolsToolbarOpenWindow",
            "DevToolsToolbarLayout", "DevToolsToolbarTheme", "DevToolsMenuKeepToolbarOpen" }) {
        Check(CountOf(xaml, "x:Name=\"" + id + "\"") == 1,
                     (id + " has exactly one namescope entry").c_str());
    }
    Check(CountOf(xaml, "AutomationProperties.AutomationId=\"DevToolsToolbarTheme\"") == 1,
                 "Theme has exactly one stable AutomationId");
    Check(xaml.find("<ToggleButton x:Name=\"DevToolsToolbarLayout\"") != std::string::npos &&
                     xaml.find("ToolTip=\"Show layout adorners") == std::string::npos,
                 "Layout adorners is a toggle for UI Automation, with a tooltip that holds in both states");
    Check(xaml.find("ToolTip=\"Layout adorners: margin, padding and alignment of the element you hover or select\"") != std::string::npos,
                 "the Layout adorners tooltip says they show for the hovered or selected element, not the whole app");
    Check(xaml.find("<ToggleButton x:Name=\"DevToolsToolbarPick\"") != std::string::npos &&
                     overlay.find("ProtoSetToggle(L\"DevToolsToolbarPick\", L\"DevToolsPickOn\", L\"DevToolsPickOff\", on);") != std::string::npos,
                 "Select element is a toggle whose state UI Automation reads, like Comment mode");
    const auto themeStart = xaml.find("<ResourceDictionary.ThemeDictionaries>");
    const auto themeEnd = xaml.find("</ResourceDictionary.ThemeDictionaries>", themeStart);
    const std::string toggleThemes = themeStart != std::string::npos && themeEnd != std::string::npos
        ? xaml.substr(themeStart, themeEnd - themeStart) : std::string();
    for (const char* name : { "Light", "Dark", "HighContrast" })
        Check(CountOf(toggleThemes, std::string("<ResourceDictionary x:Key=\"") + name + "\">") == 1,
            "selected toolbar content defines Light, Dark and High Contrast brushes");
    Check(CountOf(toggleThemes,
              "<StaticResource x:Key=\"DevToolsToggleBackground\" ResourceKey=\"AccentFillColorDefaultBrush\" />") == 2 &&
          CountOf(toggleThemes,
              "<StaticResource x:Key=\"DevToolsToggleForeground\" ResourceKey=\"TextOnAccentFillColorPrimaryBrush\" />") == 2,
        "Light and Dark retain the existing accent fill and matching icon");
    const auto hcStart = toggleThemes.find("<ResourceDictionary x:Key=\"HighContrast\">");
    const auto hcEnd = toggleThemes.find("</ResourceDictionary>", hcStart);
    const std::string highContrast = hcStart != std::string::npos && hcEnd != std::string::npos
        ? toggleThemes.substr(hcStart, hcEnd - hcStart) : std::string();
    Check(highContrast.find(
              "<SolidColorBrush x:Key=\"DevToolsToggleBackground\" Color=\"{ThemeResource SystemColorHighlightColor}\" />") != std::string::npos &&
          highContrast.find(
              "<SolidColorBrush x:Key=\"DevToolsToggleForeground\" Color=\"{ThemeResource SystemColorHighlightTextColor}\" />") != std::string::npos,
        "High Contrast uses the user's paired system highlight and highlight text colours");
    for (const char* name : { "DevToolsPickOn", "DevToolsLayoutOn" }) {
        const auto start = xaml.find(std::string("<Grid x:Name=\"") + name + "\"");
        const auto end = xaml.find("</Grid>", start);
        const std::string selected = start != std::string::npos && end != std::string::npos
            ? xaml.substr(start, end - start) : std::string();
        Check(selected.find("HighContrastAdjustment=\"None\"") != std::string::npos &&
              selected.find("Background=\"{ThemeResource DevToolsToggleBackground}\"") != std::string::npos &&
              selected.find("Foreground=\"{ThemeResource DevToolsToggleForeground}\"") != std::string::npos,
            "each selected mode preserves its system-aware background and icon pairing");
    }
    Check(CountOf(xaml, "HighContrastAdjustment=\"None\"") == 2,
        "only the two custom system-aware selected mode surfaces opt out of automatic contrast adjustment");
    Check(xaml.find("<ToggleMenuFlyoutItem x:Name=\"DevToolsMenuKeepToolbarOpen\"") != std::string::npos &&
                     xaml.find("x:Name=\"DevToolsPinOn\"") == std::string::npos &&
                     xaml.find("DevToolsProtoPinDot") == std::string::npos &&
                     overlay.find("ProtoSetToggle(L\"DevToolsMenuKeepToolbarOpen\", L\"\", L\"\", on);") != std::string::npos,
                 "Keep toolbar open uses the standard menu check state without a duplicated check visual");
    Check(xaml.find("ToolTipService.ToolTip=\"Switch app theme\"") != std::string::npos,
                 "Theme tooltip is short enough not to clip at the window edge");
    Check(xaml.find("AutomationProperties.Name=\"Switch app theme\"") != std::string::npos,
                 "Theme's accessible name matches its tooltip");
    const size_t themeButtonAt = xaml.find("<Button x:Name=\"DevToolsToolbarTheme\"");
    const size_t themeButtonEnd = xaml.find("</Button>", themeButtonAt);
    const std::string themeButton = themeButtonAt != std::string::npos && themeButtonEnd != std::string::npos
        ? xaml.substr(themeButtonAt, themeButtonEnd - themeButtonAt) : std::string();
    Check(themeButton.find("<PathIcon") != std::string::npos &&
                     themeButton.find("Data=\"F1 M8 2.4C11.0928 2.4 13.6 4.9072 13.6 8C13.6 11.0928 11.0928 13.6 8 13.6V2.4Z") != std::string::npos,
                 "Theme uses the half-filled circle Dark Theme icon");
    const size_t inspectPos = xaml.find("x:Name=\"DevToolsToolbarOpenWindow\"");
    const size_t morePos = xaml.find("x:Name=\"DevToolsToolbarMore\"");
    const size_t moreMenu = xaml.find("x:Name=\"DevToolsMenu\"");
    Check(inspectPos < morePos &&
                     CountOf(xaml.substr(inspectPos, morePos - inspectPos), "x:Name=\"DevToolsToolbar") == 1 &&
                     moreMenu < xaml.find("x:Name=\"DevToolsMenuKeepToolbarOpen\"") &&
                     moreMenu < xaml.find("x:Name=\"DevToolsMenuHideToolbar\"") &&
                     moreMenu < xaml.find("x:Name=\"DevToolsMenuSettings\""),
                 "the bar ends with Open DevTools and More, whose menu holds Hide, Keep open and Settings");
    for (const char* id : { "DevToolsStartEnabled", "DevToolsStartShown" })
        Check(xaml.find(std::string("x:Name=\"") + id + "\"") == std::string::npos &&
                     windowShell.find(std::string("<ToggleSwitch x:Name=\"") + id + "\"") != std::string::npos,
                     (std::string(id) + " is a Settings switch, not a toolbar menu item").c_str());
    Check(windowShell.find("IsSettingsVisible=\"True\"") != std::string::npos &&
                     windowShell.find("x:Name=\"SettingsPage\"") > windowShell.find("x:Name=\"InspectorCard\"") &&
                     window.find("args.IsSettingsSelected() ? InspectorView::Settings") != std::string::npos &&
                     window.find("card.Visibility(shown(view != InspectorView::Settings))") != std::string::npos,
                 "the navigation rail opens a full-width Settings page instead of the inspector split");
    for (const char* name : { "StartDevToolsCard", "StartToolbarPreference" }) {
        const auto card = tag(windowShell, name);
        Check(card.find("Padding=\"16\"") != std::string::npos &&
              card.find("MinHeight=\"68\"") != std::string::npos &&
              card.find("CornerRadius=\"{ThemeResource ControlCornerRadius}\"") != std::string::npos &&
              card.find("CardBackgroundFillColorDefaultBrush") != std::string::npos &&
              card.find("CardStrokeColorDefaultBrush") != std::string::npos,
            "launch preferences match the Toolkit SettingsCard padding, height, corners and theme brushes");
    }
    Check(windowShell.find("AutomationProperties.LabeledBy=\"{Binding ElementName=StartDevToolsHeader}\"") != std::string::npos &&
          windowShell.find("AutomationProperties.LabeledBy=\"{Binding ElementName=StartToolbarHeader}\"") != std::string::npos &&
          window.find("grid.ActualWidth() < 476") != std::string::npos &&
          window.find("grid.ActualWidth() < 286") != std::string::npos &&
          window.find("grid.RowSpacing(wrapped ? 8 : 0)") != std::string::npos,
        "Settings cards retain accessible switch labels and the Toolkit card-width wrapping breakpoints");
    Check(xaml.find("<ToggleMenuFlyoutItem x:Name=\"DevToolsCommentsMenuShowMarkers\"") != std::string::npos &&
                     xaml.find("AutomationProperties.Name=\"Show comment markers\"") != std::string::npos &&
                     overlay.find("DevToolsToggleMarkersText") == std::string::npos,
                 "Show comment markers is a checked toggle whose label never flips");
    // A deep row's label must end in an ellipsis, with the full text in a tooltip, rather than be cut mid-character:
    // a horizontally scrolling tree measures its rows at unlimited width, so their text is never trimmed.
    Check(window.find("ScrollViewer::SetHorizontalScrollMode(g_treeView, DevToolsXC::ScrollMode::Disabled)") != std::string::npos &&
                     window.find("ScrollViewer::SetHorizontalScrollBarVisibility(g_treeView, DevToolsXC::ScrollBarVisibility::Disabled)") != std::string::npos &&
                     windowShell.find("<ScrollViewer x:Name=\"TreeScroll\"") == std::string::npos,
                 "the visual tree does not scroll sideways, so its row labels are width-bound");
    Check(window.find("caption.TextTrimming(DevToolsX::TextTrimming::CharacterEllipsis)") != std::string::npos &&
                     window.find("ToolTipService::SetToolTip(container, winrt::box_value(full))") != std::string::npos,
                 "a tree row's label ends in an ellipsis and its tooltip holds the full label");
    Check(xaml.find("FontFamily=\"Segoe MDL2 Assets\"") == std::string::npos &&
                     selectionPanel.find("FontFamily=\"Segoe MDL2 Assets\"") == std::string::npos &&
                     windowShell.find("FontFamily=\"Segoe MDL2 Assets\"") == std::string::npos &&
                     overlay.find("FontFamily=\\\"Segoe MDL2 Assets\\\"") == std::string::npos,
                 "DevTools FontIcons inherit the platform icon font");

    Check(CountOf(xaml, "RequestedTheme=\"$TOOLBARTHEME$\"") == 2 &&
                     CountOf(xaml, "<Setter Property=\"RequestedTheme\" Value=\"$TOOLBARTHEME$\" />") == 2,
                 "the toolbar surfaces and its menus request the inverse app theme");
    Check(CountOf(xaml, "BackgroundSizing=\"InnerBorderEdge\"") == 2 &&
                     CountOf(xaml, "<Style TargetType=\"MenuFlyoutPresenter\">") == 2,
                 "toolbar borders clip Acrylic; menus use platform presenter chrome");
    Check(theme.find("inline const DevToolsPalette& DevToolsInverseAcrylicPalette()") != std::string::npos &&
                     theme.find("{ThemeResource AcrylicBackgroundFillColorDefaultBrush}") != std::string::npos &&
                     theme.find("{ThemeResource SurfaceStrokeColorFlyoutBrush}") != std::string::npos,
                 "the toolbar uses standard WinUI flyout Acrylic and stroke resources");
    Check(overlay.find("{ThemeResource AccentFillColorSecondaryBrush}") != std::string::npos,
                 "the toolbar snap target uses a theme-aware accent brush");
    Check(xaml.find("AutomationProperties.AutomationId=\"DevToolsSnapTC\"") != std::string::npos &&
                     xaml.find("AutomationProperties.AutomationId=\"DevToolsSnapBC\"") != std::string::npos &&
                     xaml.find("x:Name=\"DevToolsSnapNear5\"") != std::string::npos,
                 "the toolbar offers top-center and bottom-center docking targets");

    Check(selectionPanel.find("RequestedTheme=\"$PANELTHEME$\"") != std::string::npos,
                 "the comment flyout requests the inverse app theme");
    Check(selectionPanel.find("BackgroundSizing=\"InnerBorderEdge\"") != std::string::npos,
                 "the comment flyout clips Acrylic inside its border");
    Check(theme.find("{ThemeResource AcrylicBackgroundFillColorDefaultBrush}") != std::string::npos,
                 "the comment flyout uses the standard flyout Acrylic brush");
    Check(overlay.find("DevToolsSetSelectionPanelRequestedTheme(toolbarTheme);") != std::string::npos &&
                     overlay.find("DevToolsPutRequestedTheme(fe, requestedTheme);") != std::string::npos,
                 "an open comment flyout stays inverse when the app theme changes");
    Check(theme.find("{ThemeResource SurfaceStrokeColorFlyoutBrush}") != std::string::npos,
                 "the comment flyout uses the standard flyout stroke");
    Check(selectionPanel.find("x:Key=\"ButtonBackground\"") == std::string::npos &&
                     selectionPanel.find("x:Key=\"ButtonForeground\"") == std::string::npos,
                 "flyout controls inherit inverse-theme platform states");
    const auto commentLabel = selectionPanel.find("Text=\"Comment\"");
    const auto commentInput = selectionPanel.find("<TextBox x:Name=\"DevToolsSelComment\"");
    const auto commentInputEnd = selectionPanel.find("/>", commentInput);
    const auto sourceLine = selectionPanel.find("x:Name=\"DevToolsSelSource\"");
    const auto openDevTools = selectionPanel.find("<Button x:Name=\"DevToolsSelOpen\"");
    Check(commentLabel != std::string::npos && commentInput != std::string::npos &&
                     commentInputEnd != std::string::npos && commentLabel < commentInput &&
                     selectionPanel.substr(commentInput, commentInputEnd - commentInput).find(
                         "AutomationProperties.Name=\"Comment\"") != std::string::npos,
                 "the visible Comment label precedes a comment box with its own accessible name");
    Check(sourceLine != std::string::npos && openDevTools != std::string::npos &&
                     sourceLine < commentInput && commentInput < openDevTools &&
                     selectionPanel.find("DevToolsSelRows") == std::string::npos &&
                     selectionPanel.find("TabIndex=") == std::string::npos,
                 "the flyout reads source, then the comment, then Open in DevTools, with no property rows");    Check(windowShell.find("Background=\"Transparent\"") != std::string::npos,
                 "the DevTools window shell exposes its system backdrop");
    Check(windowShell.find("<TitleBar x:Name=\"InspectorTitleBar\" Grid.Row=\"0\" Title=\"WinApp DevTools\" Subtitle=\"$SUBTITLE$\"") != std::string::npos &&
                     windowShell.find("InspectorTitleBarHost") == std::string::npos &&
                     window.find("ReplaceToken(markup, L\"$SUBTITLE$\", DevToolsXmlEscape(PidText()))") != std::string::npos &&
                     window.find("ConfigureInspectorTitleBar(win, content, ") != std::string::npos &&
                     window.find("DevToolsAddLoaded(") != std::string::npos &&
                     window.find("ConfigureInspectorCaptionTheme(winInsp, content)") != std::string::npos &&
                     window.find("DevToolsAddActualThemeChanged(g_captionThemeRoot, sink, &g_captionThemeToken)") != std::string::npos,
                 "inspector shows the PID as the WinUI TitleBar subtitle, keeps the PID window title, and themes the caption buttons");
    Check(windowShell.find("Snapshot values") == std::string::npos &&
                     windowShell.find("RefreshInspectorSnapshot") == std::string::npos,
                 "the inspector has no snapshot banner or refresh button: the selected element is live");
    Check(window.find("ApplyMicaBackdrop(winInsp)") != std::string::npos &&
                     window.find("<MicaBackdrop xmlns=") != std::string::npos &&
                     window.find("DesktopAcrylicBackdrop") == std::string::npos,
                 "the DevTools window uses the native Mica backdrop");
    {
        const size_t detailsAt = windowShell.find("<Grid x:Name=\"DetailsPane\"");
        const size_t detailsEnd = detailsAt == std::string::npos ? std::string::npos : windowShell.find('>', detailsAt);
        const std::string detailsTag = detailsEnd == std::string::npos ? std::string()
                                                                       : windowShell.substr(detailsAt, detailsEnd - detailsAt);
        Check(windowShell.find("<NavigationView x:Name=\"InspectorNav\" Grid.Row=\"1\" PaneDisplayMode=\"LeftCompact\"") != std::string::npos &&
                         windowShell.find("IsPaneToggleButtonVisible=\"False\" IsBackButtonVisible=\"Collapsed\" IsSettingsVisible=\"True\"") !=
                             std::string::npos &&
                         windowShell.find("<Grid x:Name=\"InspectorCard\">") > windowShell.find("</NavigationView.MenuItems>") &&
                         !detailsTag.empty() &&
                         detailsTag.find("Background=") == std::string::npos &&
                         detailsTag.find("BorderBrush=") == std::string::npos &&
                         detailsTag.find("CornerRadius=") == std::string::npos,
                     "a compact side rail switches views, and its content area is the one card: the details pane draws no surface of its own");
    }
    // a value the runtime cannot hand back as a real one is stated by TYPE STYLE -- italic secondary --
    // rather than by colour alone, because a High Contrast theme replaces the pane's brushes wholesale and a
    // colour-only signal says nothing there. So this asserts BOTH halves: the secondary brush and the
    // italic. Asserting only the brush would stay green on a build that dropped the style, which is the half
    // that survives HC.
    //
    // AND IT IS THREE ABSENCES, NOT ONE. "unset" is the Double.NaN case the runtime renders
    // as the word "Auto"; "null" is a null reference; "unresolved" is an object -- a gradient or image brush --
    // whose display value is the type name, which is what was filed on: a row reading "{SolidColorBrush}"
    // as though that were a value. Pinning only the "Auto" case would leave the other two rendering their
    // tokens verbatim, which is the class generalises.
    Check(window.find("if (unset)                              shown = L\"Auto\";") != std::string::npos &&
                     window.find("else if (r.valueState == L\"null\")       shown = L\"(null)\";") != std::string::npos &&
                     window.find("else if (r.valueState == L\"unresolved\") shown = ShortType(") != std::string::npos &&
                     window.find("PutDonorForeground(tb, noValue ? g_palSecondary : g_palPrimary);") != std::string::npos &&
                     window.find("DevToolsPutFontStyle(tb, noValue ? 2 /*Italic*/ : 0 /*Normal*/)") != std::string::npos,
                 "a row with no real value renders the absence, in italic secondary, never the runtime's token");
    // And the EDITOR for such a row seeds EMPTY with a placeholder, so the box genuinely contains nothing and
    // clearing it returns to that state. One rule, shared by the emitter and the commit sink's baseline.
    Check(window.find("if (RowValueIsMissing(r)) return std::wstring();") != std::string::npos &&
                     window.find("SetPlaceholderOn(e, RowEditPlaceholder(r));") != std::string::npos,
                 "and its editor seeds empty with a placeholder rather than a value that cannot parse back");
    // An empty live String is a value, not missing authored text.
    Check(window.find("if (r.value.empty() && ShortType(r.type) != L\"String\") return RowAuthoredLiteral(r);") != std::string::npos &&
                     window.find("shown = RowAuthoredLiteral(r);") != std::string::npos &&
                     window.find("if (r.authoredKind != L\"literal\" || r.authored.empty()) return std::wstring();")
                         != std::string::npos,
                 "only missing non-String literals fall back to authored text");
    // The window pane edits a compound value field by field: `editKind` "fields" carries its own labels on the wire, so a
    // Thickness gets four boxes, a Point two and a Vector3 three from one editor shape.
    Check(windowShell.find("x:Name=\"PEdFields\"") != std::string::npos &&
                     windowShell.find("x:Name=\"PFieldBoxes\"") != std::string::npos &&
                     window.find("for (size_t i = 0; i < r.fields.size(); ++i)") != std::string::npos &&
                     window.find("ReadFieldBoxes(c.expFe, c.path, c.row->fields.size())") != std::string::npos,
                 "the window pane draws one labelled box per wire-carried field label, and commits them joined");
    // part 2. EVERY editor lives in ONE template and exactly one is Visible, so the "exactly one kind's
    // editor is present" invariant is a single loop rather than a rule spread over five templates -- and a
    // template chosen once from the row's value shape could not have held it at all, because staging a kind
    // swaps the editor inside an expansion that is already open.
    Check(windowShell.find("x:Name=\"TmplExpEdit\"") != std::string::npos &&
                     windowShell.find("x:Name=\"TmplExpText\"") == std::string::npos &&
                     windowShell.find("x:Name=\"TmplExpBool\"") == std::string::npos &&
                     windowShell.find("x:Name=\"TmplExpEnum\"") == std::string::npos &&
                     window.find("ShowEl(el, wcscmp(b, show) == 0);") != std::string::npos,
                 "one editable expansion template, and exactly one of its editors is shown");
    // THE LITERAL KIND'S EDITOR IS THE TAP'S editKind, not a taxonomy the window invented. DevToolsRead.h:78-88
    // derives it ONCE precisely so three surfaces cannot disagree about how a value renders, and the window
    // re-deriving "is this a bool" from the TYPE is what that comment exists to prevent.
    Check(window.find("const std::wstring ek = r.editKind;") != std::string::npos &&
                     window.find("if (ek == L\"bool\")        { show = L\"PEdBool\";") != std::string::npos &&
                     window.find("else if (ek == L\"enum\")   { show = L\"PEdEnum\";") != std::string::npos &&
                     window.find("else if (ek == L\"color\")  { show = L\"PEdColor\";") != std::string::npos &&
                     window.find("DevToolsIsBoolType(r.type)") == std::string::npos,
                 "a Literal's editor follows the tap's editKind, not a second taxonomy in the window");
    // An {x:Bind} expression stays read-only and keeps its exit action.
    // The window runtime tests check that expansion leaves focus on the header.
    Check(windowShell.find("<TextBlock x:Name=\"PXExpr\"") != std::string::npos &&
                     windowShell.find("<TextBox x:Name=\"PXExpr\"") == std::string::npos &&
                     windowShell.find("x:Name=\"PXBindExit\"") != std::string::npos,
                 "an {x:Bind} row's expression is a read-only TextBlock and carries an exit");
    // A KIND CHANGE STAGES. Selecting writes the pending kind and re-renders; only Apply/Enter commits. A
    // build that called CommitKind from the selection sink would destroy a binding on the way past it.
    Check(window.find("PendingKindSet(ctx.path, chosen);") != std::string::npos &&
                     window.find("RebuildExpansion(ctx.rowFe, *ctx.row, ctx.path, ctx.edit);") != std::string::npos &&
                     window.find("struct KindSelectSink") != std::string::npos &&
                     window.find("CommitKind") != std::string::npos,
                 "selecting a kind stages it; commit is a separate act");
    //, THE CONSTRAINT THAT IS NOT NEGOTIABLE. Every {ThemeResource}/{StaticResource} a XAML PARSE
    // resolves costs +0.003 ms more than the last one, permanently, for the life of the process. So the pane
    // holds a chosen key as TEXT and puts the reference on the APP's element through ResolveResource. The two
    // halves are asserted together: the assignment goes through resolveFn, and the ONE thing this editor
    // parses is a literal #AARRGGBB brush for the swatch -- a colour, not a reference. Anything that fed a
    // resource extension into the pane's own markup would have to break one of them.
    Check(window.find("g_ctx.resolveFn(g_selWire, path, key, asTheme)") != std::string::npos &&
                     window.find("LoadMarkupWin(L\"<SolidColorBrush") != std::string::npos,
                 "a chosen resource is applied through ResolveResource; the pane parses a colour, not a reference");
    // moved the editor out of the row's grid and into the expansion, so it no longer carries a
    // Grid.Column. The invariant this guards is unchanged and is the reason it is still here: BOTH property
    // editors are the same compact 12 DIP, so the pane and the in-app flyout do not disagree about how big a
    // property value is.
    Check(windowShell.find("<TextBox x:Name=\"PEdit\" MinHeight=\"30\" FontSize=\"12\"") != std::string::npos,
                 "inspector property TextBoxes match the flyout's compact 12-DIP text");
    // And the collapsed row's own type is the same size, so expanding a row does not resize its value.
    Check(windowShell.find("x:Name=\"PName\" FontFamily=\"Consolas\" FontSize=\"12\"") != std::string::npos &&
                     windowShell.find("x:Name=\"PValue\" Grid.Column=\"1\" FontFamily=\"Consolas\" FontSize=\"12\"") != std::string::npos,
                 "the collapsed row's name and value are the same compact 12 DIP as the editor");
    // Every property name uses the secondary text brush, so the value reads first.
    Check(window.find("PutDonorForeground(tb, g_palSecondary);") != std::string::npos,
                 "property names use the secondary text brush");
    Check(windowShell.find("<Grid x:Name=\"TreeRowsHost\" Grid.Row=\"1\">") != std::string::npos &&
                     window.find("g_treeView = DevToolsXC::TreeView{}") != std::string::npos &&
                     window.find("container.ContentTemplateRoot().try_as<DevToolsXC::Grid>()") != std::string::npos &&
                     window.find("ContainerContentChanging") != std::string::npos &&
                     windowShell.find("DevToolsChevronTransparent") == std::string::npos &&
                     window.find("DevToolsTreeRow") == std::string::npos &&
                     window.find("DevToolsTreeItemPeer") == std::string::npos,
                 "the visual tree uses native WinUI items and chevrons without custom peers or toggle templates");
    Check(window.find("Foreground=\"{ThemeResource AccentTextFillColorPrimaryBrush}\"") != std::string::npos &&
                     window.find("source.Inlines().GetAt(segment).as<DevToolsXDoc::Run>().Text()") != std::string::npos &&
                     window.find("caption.Inlines().GetAt(segment).as<DevToolsXDoc::Run>().Text(") != std::string::npos &&
                     window.find("FontStyle=\"Italic\"") != std::string::npos,
                 "native tree captions retain accent type names, normal element names and italic previews");
    Check(window.find("caption.FontSize(12)") != std::string::npos &&
                     window.find("caption.FontSize(13)") == std::string::npos,
                 "tree rows use the compact 12-DIP caption size");
    Check(windowShell.find("<x:Double x:Key=\"TreeViewItemMinHeight\">24</x:Double>") != std::string::npos &&
                     window.find("<TextBlock x:Name=\"Caption\" Grid.Column=\"1\" FontSize=\"12\" TextTrimming=\"CharacterEllipsis\" VerticalAlignment=\"Center\"") !=
                         std::string::npos,
                 "tree rows use WinUI's compact 24-DIP height with their text centered");
    Check(windowShell.find("<ToggleButton x:Name=\"JmxBtn\"") != std::string::npos &&
                     windowShell.find("Glyph=\"&#xE943;\"") != std::string::npos &&
                     windowShell.find("ToolTipService.ToolTip=\"{Binding Text, ElementName=JmxLbl}\"") != std::string::npos &&
                     windowShell.find("<TextBox x:Name=\"TreeFilter\"") < windowShell.find("<ToggleButton x:Name=\"JmxBtn\"") &&
                     tag(windowShell, "TreeControls").find("Grid.Row=\"0\"") != std::string::npos &&
                     tag(windowShell, "TreeControls").find("ColumnSpacing=\"8\"") != std::string::npos,
                 "Just my XAML is an icon toggle eight DIPs beside the tree filter with its status in the tooltip");
    Check(windowShell.find("x:Name=\"TreePanelHeader\"") == std::string::npos &&
          tag(windowShell, "TreePane").find("Grid.RowSpan=\"2\"") != std::string::npos &&
          tag(windowShell, "TreePane").find("Grid.Row=") == std::string::npos &&
          tag(windowShell, "TreeHeader").find("Grid.Row=\"3\"") != std::string::npos &&
          tag(windowShell, "TreeHeader").find("FontSize=\"12\"") != std::string::npos &&
          windowShell.find("<TextBlock x:Name=\"TreeHeader\"") > windowShell.find("</ScrollViewer>"),
        "the tree starts at the top of the card and its small node count stays below the scroll area");
    Check(tag(windowShell, "TreeHeader").find("Visibility=\"{Binding Visibility, ElementName=TreeScroll}\"") != std::string::npos &&
          tag(windowShell, "CommentsPanelHeader").find("Grid.Row=\"0\"") != std::string::npos &&
          windowShell.find("<Grid x:Name=\"CommentsPanelHeader\"") > windowShell.find("x:Name=\"TreePane\""),
        "comments replace the tree controls and hide the tree node count");
    Check(tag(windowShell, "TreeHeader").find("TextWrapping=\"Wrap\"") != std::string::npos &&
          tag(windowShell, "TreeHeader").find("TextAlignment=\"Right\"") != std::string::npos,
        "the node count is right-aligned and wraps within the splitter width");
    Check(windowShell.find("CommentsCountLbl") == std::string::npos &&
          window.find("g_shell.commentsCount") == std::string::npos,
        "the Comments header does not repeat the sidebar's open count");
    Check(tag(windowShell, "TreeFilter").find("VerticalAlignment=\"Center\"") != std::string::npos,
        "the tree filter centers beside the standard compact toggles");
    // JmxLbl is collapsed, so it is absent from the UIA tree by construction and the toggle's
    // AutomationProperties.Name is the ONLY thing that carries the unavailable reason to assistive tech.
    // Nothing guarded that binding, which is how the reason became a tooltip-only affordance once already.
    Check(windowShell.find("AutomationProperties.Name=\"{Binding Text, ElementName=JmxLbl}\"") != std::string::npos,
                 "the Just my XAML toggle's accessible name is bound to the live reason text");
    Check(window.find("DevToolsToggleButtonPutIsChecked(toggle, boxed)") != std::string::npos,
                 "the Just my XAML toggle reflects programmatic filter changes");

    // ---- the left pane's mode chrome -------------------------------------------------------------
    // The tabs are the ONLY mode row, and every tree-scoped control lives inside the tree tab. Two facts,
    // both of which the shipped build got wrong: the CommentsToggle icon button carried the mode in a name
    // that was byte-identical in both views, and SetCommentsView collapsed the filter TEXTBOX rather than
    // the row that also holds Just my XAML -- so the toggle floated alone over a pane it could not filter.
    Check(windowShell.find("AutomationProperties.AutomationId=\"ViewTabTree\"") != std::string::npos &&
                     windowShell.find("AutomationProperties.AutomationId=\"ViewTabComments\"") != std::string::npos &&
                     windowShell.find("AutomationProperties.AutomationId=\"CommentsToggle\"") == std::string::npos &&
                     windowShell.find("x:Name=\"CommentsBtn\"") == std::string::npos,
                 "the view tabs replace the Comments icon toggle rather than joining it");
    Check(windowShell.find("<NavigationViewItem x:Name=\"TreeTabBtn\"") != std::string::npos &&
                     windowShell.find("<NavigationViewItem x:Name=\"CommentsTabBtn\"") != std::string::npos &&
                     windowShell.find("<InfoBadge x:Name=\"CommentsBadge\"") > windowShell.find("<NavigationViewItem x:Name=\"CommentsTabBtn\""),
                 "native NavigationView items report the showing view through SelectionItemPattern, and Comments carries the open count");
    // Computed | Set sits beside the property filter. A view change refreshes the pane in place, so the selector,
    // and its keyboard focus, stay.
    Check(windowShell.find("PropViewSelector") == std::string::npos &&
                     window.find("<SelectorBar x:Name=\\\"PropViewSelector\\\"") != std::string::npos &&
                     window.find("g_propView = view;") != std::string::npos &&
                     window.find("ShowPropsForNode(g_selWire, g_selLabel, g_selBreadcrumb, /*force*/ true);") != std::string::npos &&
                     window.find("bar.Loaded(") == std::string::npos,
                 "the property view selector stays in place, with its focus, when the view changes");
    Check(windowShell.find("<ToggleButton x:Name=\"PickBtn\"") != std::string::npos &&
                     windowShell.find("<ToggleButton x:Name=\"FocusBtn\"") != std::string::npos,
                 "inspector pick and focus modes expose TogglePattern through standard ToggleButtons");
    Check(window.find("g_treeView.Expanding(") != std::string::npos &&
                     window.find("g_treeView.Collapsed(") != std::string::npos &&
                     window.find("ChevronSink") == std::string::npos,
                 "WinUI owns tree expansion and its keyboard affordances");
    Check(window.find("g_treeView.SelectionMode(DevToolsXC::TreeViewSelectionMode::Single)") != std::string::npos &&
                     window.find("g_treeView.SelectionChanged(") != std::string::npos &&
                     window.find("g_treeView.ItemInvoked(") != std::string::npos &&
                     window.find("HandleTreeRowKey") == std::string::npos,
                 "native tree selection and invocation drive the inspector without a custom keyboard control");
    // Inspector and overlay share an accessibility namespace; qualify the inspector Comments tab.
    Check(windowShell.find("AutomationProperties.Name=\"Comments (inspector)\"") != std::string::npos &&
                     windowShell.find("AutomationProperties.Name=\"Comments\"") == std::string::npos,
                 "the Comments tab's announced name is disambiguated from the overlay's own Comments action");
    // All four tree-scoped controls in ONE row, in the order the gate above still measures, and that
    // row is what SetCommentsView collapses.
    Check(windowShell.find("<Grid x:Name=\"TreeControls\"") != std::string::npos &&
                     windowShell.find("AutomationProperties.AutomationId=\"PickElementToggle\"") >
                         windowShell.find("<Grid x:Name=\"TreeControls\"") &&
                     windowShell.find("AutomationProperties.AutomationId=\"FocusTrackingToggle\"") >
                         windowShell.find("<Grid x:Name=\"TreeControls\"") &&
                     windowShell.find("<TextBox x:Name=\"TreeFilter\"") >
                         windowShell.find("<Grid x:Name=\"TreeControls\"") &&
                     windowShell.find("<ToggleButton x:Name=\"JmxBtn\"") >
                         windowShell.find("<Grid x:Name=\"TreeControls\""),
                 "Pick, Track focus, the filter and Just my XAML all live inside the one tree-scoped row");
    Check(windowShell.find("AutomationProperties.AutomationId=\"PickElementToggle\"") <
                     windowShell.find("<TextBox x:Name=\"TreeFilter\"") &&
                     windowShell.find("AutomationProperties.AutomationId=\"FocusTrackingToggle\"") <
                         windowShell.find("<TextBox x:Name=\"TreeFilter\""),
                 "the inspector's actions still lead that row (they used to lead a strip of their own)");
    Check(window.find("if (g_treeControlsUi)   DevToolsPutVisibility(g_treeControlsUi, on ? 1 : 0);") != std::string::npos &&
                     window.find("grabUi(L\"TreeControls\", &g_treeControlsUi);") != std::string::npos &&
                     window.find("g_treeFilterUi") == std::string::npos,
                 "SetCommentsView collapses the whole control ROW, not just the filter TextBox inside it");
    // The pick brings its own result forward -- wired at the app-originated entry point and NOWHERE else,
    // because a comment row click reaches SelectNodeByWire by the same road and must stay in the list.
    {
        const size_t pickedAt = window.find("bool DevToolsWindow_OnPicked(");
        const size_t pickedEnd = window.find("\n}", pickedAt);
        const std::string picked = (pickedAt == std::string::npos) ? std::string()
                                                                   : window.substr(pickedAt, pickedEnd - pickedAt);
        Check(picked.find("SetInspectorView(InspectorView::Tree);") != std::string::npos,
                     "a committed pick switches to the Visual tree tab");
        const size_t selectAt = window.find("static void SelectNodeByWire(InstanceHandle wire");
        const size_t selectEnd = window.find("\n}", selectAt);
        const std::string select = (selectAt == std::string::npos) ? std::string()
                                                                   : window.substr(selectAt, selectEnd - selectAt);
        Check(select.find("SetInspectorView") == std::string::npos,
                     "and SelectNodeByWire does NOT, so a live-comment click stays in the comments list");
        // The filter rule. A comment click must never write g_jmxActive: the toggle is not even on
        // screen in that mode, so the flip would be a state change with no visible cause. Enforced by an
        // explicit cause the way enforced the focus rule, not by anyone remembering.
        Check(select.find("cause == SelectCause::Explicit && RowHiddenByJmx(si)") != std::string::npos &&
                         select.find("cause == SelectCause::Comment && RowHiddenByJmx(si)") != std::string::npos,
                     "only an EXPLICIT selection may clear Just my XAML; a comment click reports instead");
        Check(window.find("enum class SelectCause { Explicit, Focus, Comment };") != std::string::npos &&
                         window.find("SelectNodeByWire(wire, SelectCause::Comment);") != std::string::npos,
                     "and the comments path is the thing that passes that cause");
    }
    // part 2: the row carries its own state, and the actions are not permanent chrome.
    Check(window.find("static std::wstring CommentRowAccessibleName(") != std::string::npos &&
                     window.find("AutomationProperties.Name=\\\"\" + DevToolsXmlEscape(CommentRowAccessibleName(c, live, done), true)") != std::string::npos &&
                     window.find("AutomationProperties.Name=\\\"\" + DevToolsXmlEscape(c.id)") == std::string::npos,
                 "a comment row's accessible name is the whole row, not the comment id");
    Check(window.find("DevToolsCommentText::AbsentLabel(!c.anchor.empty())") != std::string::npos &&
                     window.find("<Run Text=\\\"   not on this screen\\\"") == std::string::npos,
                 "the not-on-this-screen marker is a leading chip, not a trailing run the ellipsis eats first");
    // Every permanent comment action needs a comment-qualified accessible name.
    {
        const size_t rowAt = window.find("static std::wstring BuildCommentRowMarkup(");
        const size_t rowEnd = window.find("\n}", rowAt);
        const std::string row = window.substr(rowAt, rowEnd - rowAt);
        Check(row.find("<Grid ColumnSpacing=\\\"4\\\"") != std::string::npos &&
              row.find("Grid.Column=\\\"1\\\" Orientation=\\\"Vertical\\\"") != std::string::npos &&
              row.find("VerticalAlignment=\\\"Center\\\" Margin=\\\"2,0\\\" Spacing=\\\"0\\\"") != std::string::npos &&
              row.find("ToolTipService.ToolTip=\\\"Open source\\\"") != std::string::npos &&
              row.find("ToolTipService.ToolTip=\\\"Resolve comment\\\"") != std::string::npos &&
              row.find("<HyperlinkButton x:Name=\\\"O") != std::string::npos &&
              row.find("<HyperlinkButton x:Name=\\\"R") != std::string::npos,
            "compact comment cards put icon hyperlink actions beside the text in one vertical column");
        Check(row.find("CardBackgroundFillColorDefaultBrush") != std::string::npos &&
              row.find("CardStrokeColorDefaultBrush") != std::string::npos &&
              row.find("</Grid></Border><Border x:Name=\\\"S") != std::string::npos &&
              row.find("CornerRadius=\\\"8\\\" BorderThickness=\\\"2\\\"") != std::string::npos &&
              row.find("AutomationProperties.ItemStatus=") != std::string::npos &&
              window.find("outline.Visibility(selected ?") != std::string::npos,
            "the selected comment keeps its rounded outer outline around both text and actions");
        Check(row.find("<Ellipse") == std::string::npos &&
              row.find("AccentTextFillColorPrimaryBrush") == std::string::npos &&
              row.find("<TextBlock Grid.Column=\\\"1\\\" FontSize=\\\"11\\\"") != std::string::npos,
            "compact card metadata stays constrained beside the actions, without status dots or accent-colored source text");
    }
    Check(windowShell.find("Padding=\"14,8\" MinHeight=\"40\"") != std::string::npos &&
          windowShell.find("x:Name=\"CommentsHost\" Margin=\"8,0,8,8\"") != std::string::npos &&
          window.find("CharacterSpacing=\\\"60\\\" Margin=\\\"4,0,4,6\\\"") != std::string::npos,
        "the file caption sits directly below the compact Comments header");
    Check(window.find("else SetStatusText(r.outcome == DevToolsShellOpen::Outcome::Handed ? L\"\" : message);") != std::string::npos &&
          window.find("HandOffSource(c.uri, c.line, L\"\");") != std::string::npos,
        "opening comment source clears the success banner while keeping failure feedback");
    Check(window.find("x:Name=\\\"A\" + i + L\"\\\" Visibility=\\\"Collapsed\\\"") == std::string::npos &&
                     window.find("struct CommentHoverSink") == std::string::npos,
                 "the row's actions are always visible -- no Collapsed action bar, no hover reveal");
    Check(window.find("AutomationProperties.Name=\\\"Resolve: \" + subject") != std::string::npos &&
                     window.find("AutomationProperties.Name=\\\"Open source for: \" + subject") != std::string::npos &&
                     window.find("AutomationProperties.Name=\\\"Show in File Explorer: \" + subject") != std::string::npos &&
                     window.find("AutomationProperties.Name=\\\"Copy path for: \" + subject") != std::string::npos,
                 "every always-on action names the comment it acts on, so N rows are not N identical names");
    // Always-VISIBLE is not always-PRESENT (part 3): the SET of actions is still the association answer.
    Check(window.find("if (csharp ? g_csHandlerPresent : g_xamlHandlerPresent) {") != std::string::npos,
                 "which actions exist still depends on whether anything opens the file's type (.xaml, or .cs for a C# comment)");
    // One writer updates total-versus-placed text without reparsing the list.
    Check(window.find("return DevToolsCommentText::OffscreenNote(offscreen);") != std::string::npos &&
                     window.find("static std::wstring CommentsOffscreenNote(size_t offscreen)") != std::string::npos,
                 "the set-level off-screen footnote has exactly one writer");
    // Comment liveness updates subscribe to the coalesced tree signal, not per-node notifications,
    // and must not rebuild markup on every change.
    Check(window.find("static void OnAppTreeChanged()") != std::string::npos,
                 "the coalesced tree-change handler is still where a navigation lands");
    {
        const size_t treeAt = window.find("static void OnAppTreeChanged()");
        const size_t treeEnd = (treeAt == std::string::npos) ? std::string::npos : window.find("\n}", treeAt);
        const std::string onTree = (treeAt == std::string::npos) ? std::string()
                                                                 : window.substr(treeAt, treeEnd - treeAt);
        Check(onTree.find("RecomputeCommentLiveness();") != std::string::npos,
                     "a tree change recomputes comment liveness");
    }
    Check(window.find("DevToolsTreeWatch_Subscribe(&OnAppTreeChanged)") != std::string::npos,
                 "and it arrives on the COALESCED tree-watch signal, not on the per-element callback");
    {
        // rfind, not find: the forward declaration comes first, and anchoring on it would extract the WRONG
        // body and make both checks below vacuously green. (The file is CRLF, so "()\n{" matches nothing.)
        const size_t recomputeAt = window.rfind("static void RecomputeCommentLiveness()");
        const size_t recomputeEnd = (recomputeAt == std::string::npos) ? std::string::npos
                                                                      : window.find("\n}", recomputeAt);
        const std::string recompute = (recomputeAt == std::string::npos) ? std::string()
                                                                        : window.substr(recomputeAt, recomputeEnd - recomputeAt);
        Check(!recompute.empty() &&
                         recompute.find("BuildCommentRowMarkup") == std::string::npos &&
                         recompute.find("BuildCommentsFragment") == std::string::npos &&
                         recompute.find("LoadMarkupWin") == std::string::npos &&
                         recompute.find("RefreshCommentsPane") == std::string::npos,
                     "the recompute parses no markup -- it writes properties on rows that already exist");
        Check(recompute.find("DevToolsSetAutomationName(g_apStatics, body") != std::string::npos,
                     "and it moves the row's ACCESSIBLE name too, not just the dot and the chip");
    }
    // The Comments pane is a virtualizing list: rows are built by the list's factory, only while on screen.
    Check(window.find("<ItemsRepeater x:Name=\\\"CommentRepeater\\\"") != std::string::npos &&
                     window.find("DevToolsRepeaterPutItemTemplate(g_commentRepeater") != std::string::npos,
                 "the Comments pane builds rows on demand in a virtualizing list");
    {
        const size_t fragAt = window.find("static std::wstring BuildCommentsFragment(");
        const size_t fragEnd = (fragAt == std::string::npos) ? std::string::npos : window.find("\n}", fragAt);
        const std::string fragment = (fragAt == std::string::npos) ? std::string() : window.substr(fragAt, fragEnd - fragAt);
        Check(!fragment.empty() && fragment.find("BuildCommentRowMarkup") == std::string::npos,
                     "the pane's markup holds no rows, so its cost does not grow with the comment count");
    }    // part 3: ONE shell hand-off, and neither call site may keep its own ShellExecute.
    Check(window.find("DevToolsShellOpen::Decide(") != std::string::npos &&
                     CountOf(window, "static std::wstring HandOffSource(") == 1 &&
                     CountOf(window, "HandOffSource(") == 3,
                 "the comments row and the properties pane share one shell hand-off");
    Check(CountOf(window, "ShellExecuteW(nullptr, L\"open\", path.c_str()") == 0 &&
                     window.find("AssocQueryStringW") != std::string::npos,
                 "no call site launches the shell without asking for the association first");
    Check(window.find("static DevToolsXC::TextBlock g_sourceStatus") != std::string::npos &&
                     window.find("g_sourceStatus = status;") != std::string::npos &&
                     CountOf(window, "g_sourceStatus = nullptr;") == 2,
                 "source status keeps a strong wrapper until pane rebuild or close, so its click sinks stay usable");
    Check(window.find("peer.RaiseAutomationEvent(AutomationEvents::LiveRegionChanged)") != std::string::npos,
                 "source feedback updates explicitly announce the nearby live region");

    Check(windowShell.find("AutomationProperties.AutomationId=\"WinAppDevToolsAddComment\"") != std::string::npos &&
                     window.find("DevToolsOverlay_AddComment(element, value, saved->id") != std::string::npos,
                 "the inspector's Comment action saves through the in-app comment writer");
    Check(overlay.find("static EventSink g_protoSink[25];") != std::string::npos,
                 "toolbar owns independent pointer, click, resize and focus sinks");
    Check(overlay.find("wireNamedClick(L\"DevToolsToolbarHighlightUpdates\", g_protoSink[10], &ThenReturnFocus<&OnHighlightUpdatesClick>);") != std::string::npos &&
                     xaml.find("x:Name=\"DevToolsToolbarHighlightUpdates\" Visibility=\"Collapsed\"") != std::string::npos &&
                     xaml.find("x:Name=\"DevToolsChipErrors\" Visibility=\"Collapsed\"") != std::string::npos &&
                     xaml.find("x:Name=\"DevToolsBarErrors\" Visibility=\"Collapsed\"") != std::string::npos,
                 "Highlight updates and the Reactor error badge start hidden and are wired by name");
    // Binding a sink replaces its callback, so two controls on one sink both run the last handler bound: the pill
    // once ran Highlight updates instead of opening the bar.
    {
        const std::regex wired(R"(wire(?:NamedClick|UiEvent)\([^;]*?g_protoSink\[(\d+)\])");
        std::set<std::string> slots;
        bool unique = true;
        for (std::sregex_iterator it(overlay.begin(), overlay.end(), wired), end; it != end; ++it)
            unique = slots.insert((*it)[1].str()).second && unique;
        Check(unique && slots.size() >= 15, "each toolbar control has its own event sink");
    }
    Check(overlay.find("wireNamedClick(L\"DevToolsToolbarPick\", g_protoSink[2], &ThenReturnFocus<&OnPickClick>);") != std::string::npos,
                 "Pick is wired by namescope identity, and gives focus back to the app after a command run through UI Automation");
    Check(overlay.find("wireNamedClick(L\"DevToolsToolbarComments\", g_protoSink[3], &ThenReturnFocus<&OnCommentModeClick>);") != std::string::npos &&
                     overlay.find("WireToolbarMenu(L\"DevToolsCommentsMenu\", L\"DevToolsToolbarComments\");") != std::string::npos &&
                     overlay.find("split.IsCheckedChanged(") != std::string::npos &&
                     overlay.find("if (g_syncingCommentToggle) return;") != std::string::npos,
                 "the split primary action changes comment mode without a loop when domain state synchronizes it");
    Check(overlay.find("wireNamedClick(L\"DevToolsToolbarOpenWindow\", g_protoSink[4], &ThenReturnFocus<&OnInspectClick>);") != std::string::npos,
                 "Inspect is wired by namescope identity");
    Check(overlay.find("wireNamedClick(L\"DevToolsToolbarLayout\", g_protoSink[5], &ThenReturnFocus<&OnLayoutToggleClick>);") != std::string::npos,
                 "Layout is wired by namescope identity");
    Check(overlay.find("wireNamedClick(L\"DevToolsToolbarTheme\", g_protoSink[6], &ThenReturnFocus<&OnThemeToggleClick>);") != std::string::npos,
                 "Theme is wired by namescope identity");
    Check(overlay.find("wireNamedClick(L\"DevToolsMenuKeepToolbarOpen\", g_protoSink[7], &OnPinClick);") != std::string::npos,
                 "Pin is wired by namescope identity");
    Check(xaml.find("<ToggleSplitButton x:Name=\"DevToolsToolbarComments\"") != std::string::npos &&
                     xaml.find("<ToggleSplitButton.Flyout>") != std::string::npos &&
                     CountOf(xaml, "<MenuFlyout x:Name=") == 2 &&
                     xaml.find("DevToolsProtoCommentsMenu") == std::string::npos &&
                     xaml.find("DevToolsMenuRadio") == std::string::npos,
                 "comment mode and both command menus use standard WinUI controls, not adjacent buttons or custom menu templates");
    Check(overlay.find("menu.Opening(") != std::string::npos &&
                     overlay.find("menu.Opened(") != std::string::npos &&
                     overlay.find("menu.Closed(") != std::string::npos &&
                     overlay.find("ToolbarMenuLeaveProc") == std::string::npos &&
                     overlay.find("ToggleToolbarMenu") == std::string::npos &&
                     overlay.find("CornerIsTop(g_corner) ? DevToolsXCP::FlyoutPlacementMode::Bottom") != std::string::npos,
                 "platform menus own focus and light dismissal, and open away from all six docking positions");
    Check(overlay.find("SeedToolbarMenuObject(popup);") != std::string::npos &&
                     overlay.find("SeedToolbarMenuObject(presenter);") != std::string::npos &&
                     overlay.find("if (ToolbarMenuIsOpen()) covered.push_back(child);") != std::string::npos &&
                     overlay.find("if (auto presenter = g_toolbarMenuPresenter.get()) chrome.push_back(presenter);") != std::string::npos,
                 "standard menu popups remain excluded from inspection/capture and receive input above the diagnostics pick catcher");
    const auto prepareAt = overlay.find("static void PrepareToolbarMenu(");
    const auto prepareEnd = overlay.find("\n}", prepareAt);
    const auto prepare = overlay.substr(prepareAt, prepareEnd - prepareAt);
    Check(prepare.find("DevToolsSettingsSet") == std::string::npos &&
                     prepare.find("SetCommentsShown(") == std::string::npos &&
                     prepare.find("CommentCount()") != std::string::npos,
                 "opening menus reads settings and comment count without changing app or persisted state");
    const std::string tap = ReadUnit(tapDir / "DevToolsTap.cpp");
    const auto bodyOf = [&overlay](const std::string& signature) {
        for (size_t at = overlay.find(signature); at != std::string::npos; at = overlay.find(signature, at + 1)) {
            const size_t open = overlay.find_first_not_of(" \r\n", at + signature.size());
            if (open != std::string::npos && overlay[open] == '{')
                return overlay.substr(at, overlay.find("\n}", open) - at);
        }
        return std::string();
    };
    const auto switchBody = bodyOf("static void OnThemeToggleClick(void*, void*)");
    const auto restoreBody = bodyOf("static bool RestoreAppRequestedTheme(DevToolsX::FrameworkElement const& currentContent)");
    const auto targetsBody = bodyOf("static std::vector<DevToolsX::FrameworkElement> ThemeTargetsOf(DevToolsX::FrameworkElement const& panel)");
    const auto paintBody = bodyOf("static void PaintAppRootBackground(IInspectable* host, DevToolsX::FrameworkElement const& element, int theme)");
    const auto unpaintBody = bodyOf("static void RestoreAppRootBackground()");
    Check(targetsBody.find("targets.push_back(content);") != std::string::npos &&
          targetsBody.find("element.ReadLocalValue(DevToolsX::FrameworkElement::RequestedThemeProperty())") != std::string::npos &&
          switchBody.find("const auto targets = ThemeTargetsOf(panel);") != std::string::npos &&
          switchBody.find("const int actualBefore = static_cast<int>(panel.ActualTheme());") != std::string::npos,
                 "the theme goes on the window content and on every element above the host panel that sets its own theme, "
                 "and the switch flips what the host panel shows");
    Check(switchBody.find("PaintAppRootBackground(g_appPanel, targets.front(), target);") != std::string::npos &&
          switchBody.find("DevToolsSetToolbarRequestedTheme(target);") != std::string::npos &&
          restoreBody.find("RestoreAppRootBackground();") != std::string::npos &&
          overlay.find("if (!user || user.try_as<DevToolsXC::Page>()) break;") != std::string::npos,
                 "the theme switch paints the window content (a Page itself, since a Page draws its Background) and keeps the toolbar inverse");
    Check(paintBody.find("const bool followsTheme = localSet && !(SameObject(local, before) || (!local && !before));") != std::string::npos &&
          switchBody.find("NoteAppRootBackground(targets.front());") != std::string::npos,
                 "a local {ThemeResource} Background, which the switch re-resolves, is the app's own and keeps its reference");
    Check(paintBody.find("(painted ? painted : element).ActualThemeChanged(winrt::auto_revoke,") != std::string::npos &&
          unpaintBody.find("g_themeFollow = {};") != std::string::npos,
                 "DevTools' brush follows a theme the app sets itself while switched, and stops following on the switch back");
    Check(unpaintBody.find("ColorArgb(brush.Color()) != g_themeBrushArgb") != std::string::npos &&
          unpaintBody.find("!SameObject(target.GetValue(property), brush)") != std::string::npos &&
          restoreBody.find("if (element.RequestedTheme() != g_themeApplied)") != std::string::npos,
                 "the switch back leaves a Background, a brush change or a theme the app set while switched");
    Check(tap.find("DevToolsOverlay_SetHostBackdropReader(&HostHasSystemBackdrop);") != std::string::npos,
                 "the overlay reads the window's backdrop through the tap's census root");
    const auto captionRestoreBody = bodyOf("static void RestoreCaptionTheme()");
    const auto captionSwitchBody = bodyOf("static void SwitchCaptionTheme(DevToolsX::FrameworkElement const& element, int theme)");
    Check(switchBody.find("SwitchCaptionTheme(panel, target);") != std::string::npos &&
          restoreBody.find("RestoreCaptionTheme();") != std::string::npos &&
          captionRestoreBody.find("if (caption.PreferredTheme() != g_themeCaptionApplied) {") != std::string::npos &&
          captionRestoreBody.find("caption.PreferredTheme(SystemCaptionTheme());") != std::string::npos &&
          captionRestoreBody.find("caption.PreferredTheme(g_themeCaptionOriginal);") != std::string::npos,
                 "the theme switch sets the window's caption buttons to the switched theme, and the switch back puts back "
                 "the app's own caption theme unless the app changed it");
    Check(captionSwitchBody.find("g_themeCaptionOriginal == DevToolsW::TitleBarTheme::Light ||") != std::string::npos &&
          captionSwitchBody.find("g_themeCaptionOriginal == DevToolsW::TitleBarTheme::Dark) {") != std::string::npos,
                 "a Light or Dark caption theme the app chose itself is left as is");
    const auto captionFollowBody = bodyOf("static void FollowCaptionTheme(DevToolsX::FrameworkElement const& element)");
    const auto captionSyncBody = bodyOf("static void SyncCaptionTheme(DevToolsX::FrameworkElement const& element)");
    Check(captionSwitchBody.find("FollowCaptionTheme(element);") != std::string::npos &&
          captionFollowBody.find("g_themeCaptionFollow = element.ActualThemeChanged(winrt::auto_revoke,") != std::string::npos &&
          captionSyncBody.find("g_themeCaption.PreferredTheme() != g_themeCaptionApplied) return;") != std::string::npos &&
          captionRestoreBody.find("g_themeCaptionFollow = {};") != std::string::npos,
                 "while switched, the caption buttons follow a page theme the app sets itself, until the app sets a caption "
                 "theme of its own, and stop following on the switch back");
    Check(overlay.find("if (const auto element = panel.try_as<DevToolsX::FrameworkElement>()) FollowCaptionTheme(element);") !=
              std::string::npos &&
          captionFollowBody.find("if (!g_themeCaption || WindowIdOf(element) != g_themeCaptionWindow) return;") != std::string::npos,
                 "after the app navigates to another page in the same window, the caption buttons follow the new page, "
                 "but never a page in another window");
}

int RunToolbarTests()
{
    std::printf("DevTools toolbar action tests\n");
    TestThemeTarget();
    TestThemeSwitchPaintsRoot();
    TestToolbarContract();
    return g_testFailures;
}
