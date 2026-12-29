// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Graphics;

namespace WinApp.Accessibility.Fixture;

public partial class App : Application
{
    private Window? _main;
    private Window? _other;

    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var arguments = Environment.GetCommandLineArgs();
        var readyIndex = Array.IndexOf(arguments, "--ready-file");
        if (readyIndex < 0 || readyIndex + 1 >= arguments.Length)
        {
            Exit();
            return;
        }
        var modeIndex = Array.IndexOf(arguments, "--mode");
        var mode = modeIndex < 0 ? "defect" : arguments[modeIndex + 1];
        FrameworkElement mainContent;
        if (mode is "scroll" or "scroll-long" or "scroll-started" or "scroll-changing" or "scroll-stalled" or "scroll-hang")
        {
            mainContent = CreateScrollContent(mode);
        }
        else if (mode is "tab-scroll" or "tab-scroll-fixed")
        {
            mainContent = CreateTabScrollContent(mode == "tab-scroll-fixed");
        }
        else if (mode == "sibling-scroll")
        {
            mainContent = CreateSiblingScrollContent();
        }
        else if (mode == "control-evidence")
        {
            mainContent = CreateControlEvidence();
        }
        else
        {
            var content = CreateContent(mode is "fixed" or "two-windows" or "evidence-defect" or "evidence-fixed", mode == "hang");
            if (mode is "evidence-defect" or "evidence-fixed")
            {
                AddEvidenceControls(content, mode == "evidence-fixed");
            }
            mainContent = content;
        }
        _main = new Window { Title = "Private fixture workspace", Content = mainContent };
        _main.AppWindow.Resize(new SizeInt32(520, 700));
        if (mode == "two-windows")
        {
            _other = new Window { Title = "Other fixture workspace", Content = CreateContent(false, false) };
            _other.AppWindow.Resize(new SizeInt32(420, 300));
            _other.AppWindow.Show(activateWindow: false);
        }
        mainContent.Loaded += (_, _) =>
        {
            if (mode is "evidence-defect" or "evidence-fixed" or "tab-scroll" or "tab-scroll-fixed" or "sibling-scroll")
            {
                var scale = mainContent.XamlRoot.RasterizationScale;
                _main.AppWindow.ResizeClient(new SizeInt32(
                    (int)Math.Ceiling(520 * scale), (int)Math.Ceiling(700 * scale)));
            }
            if (mode == "minimized")
            {
                ((OverlappedPresenter)_main.AppWindow.Presenter).Minimize();
            }
            var readyFile = arguments[readyIndex + 1];
            File.WriteAllText(readyFile + ".tmp", JsonSerializer.Serialize(new FixtureWindowIdentity(
                Environment.ProcessId,
                Win32Interop.GetWindowFromWindowId(_main.AppWindow.Id).ToInt64(),
                _other is null ? 0 : Win32Interop.GetWindowFromWindowId(_other.AppWindow.Id).ToInt64()),
                FixtureJsonContext.Default.FixtureWindowIdentity));
            File.Move(readyFile + ".tmp", readyFile);
        };
        _main.AppWindow.Show(activateWindow: false);
    }

    private static FrameworkElement CreateScrollContent(string mode)
    {
        var viewer = new ScrollViewer
        {
            Width = 360,
            Height = 240,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Disabled,
        };
        AutomationProperties.SetAutomationId(viewer, "A11yFixtureScrollContainer");
        AutomationProperties.SetName(viewer, "Controlled scroll region");
        var rows = new StackPanel();
        var rowCount = mode == "scroll-long" ? 24 : 6;
        for (var index = 1; index <= rowCount; index++)
        {
            Button button = mode == "scroll-hang" && index == 6
                ? new BlockingButton(() => viewer.VerticalOffset > 0) : new Button();
            button.Height = 120;
            button.Width = 300;
            button.Content = new TextBlock { Text = $"Scroll caption {index:00}" };
            AutomationProperties.SetName(button, $"Scroll name {index:00}");
            rows.Children.Add(button);
        }
        viewer.Content = rows;
        if (mode == "scroll-started")
        {
            viewer.Loaded += (_, _) => viewer.ChangeView(null, 240, null, disableAnimation: true);
        }
        if (mode == "scroll-changing")
        {
            var changed = false;
            viewer.ViewChanged += (_, _) =>
            {
                if (!changed && viewer.VerticalOffset > 0)
                {
                    changed = true;
                    var added = new Button { Height = 120, Width = 300, Content = "Added after scroll" };
                    AutomationProperties.SetName(added, "Added row");
                    rows.Children.Add(added);
                }
            };
        }
        if (mode == "scroll-stalled")
        {
            viewer.ViewChanged += (_, _) =>
            {
                if (viewer.VerticalOffset > 0) { viewer.ChangeView(null, 0, null, disableAnimation: true); }
            };
        }
        var panel = new StackPanel { Margin = new Thickness(24), Spacing = 16 };
        panel.Children.Add(new TextBlock { Text = "Controlled scrolling evidence", FontSize = 20 });
        panel.Children.Add(viewer);
        return panel;
    }

    private static StackPanel CreateContent(bool fixedNames, bool hang)
    {
        var panel = new StackPanel { Margin = new Thickness(24), Spacing = 16 };
        for (var index = 0; index < 2; index++)
        {
            Button button = hang ? new BlockingButton() : new Button();
            button.Content = new Rectangle { Width = 16, Height = 16, Fill = new SolidColorBrush(Colors.Gray) };
            button.MinWidth = 44;
            button.MinHeight = 44;
            AutomationProperties.SetAutomationId(button, "PrivateControlId" + index);
            if (fixedNames)
            {
                AutomationProperties.SetName(button, index == 0 ? "Save document" : "Export document");
            }
            panel.Children.Add(button);
        }
        var password = new PasswordBox { Password = "fixture-secret-password", Header = "Account password" };
        AutomationProperties.SetName(password, "Account password");
        panel.Children.Add(password);
        return panel;
    }

    private static StackPanel CreateControlEvidence()
    {
        var panel = new StackPanel { Margin = new Thickness(24), Spacing = 12 };
        panel.Children.Add(new TextBlock { Text = "Control text evidence", FontSize = 20 });
        var list = new ListView();
        AutomationProperties.SetName(list, "Evidence list");
        var fragments = new StackPanel();
        fragments.Children.Add(new TextBlock { Text = "Card title..." });
        fragments.Children.Add(new TextBlock { Text = "Card description" });
        var card = new ListViewItem { Content = fragments };
        AutomationProperties.SetName(card, "Card accessible name");
        list.Items.Add(card);
        var nestedLink = new HyperlinkButton { Content = new TextBlock { Text = "Nested link caption" } };
        AutomationProperties.SetName(nestedLink, "Nested link accessible name");
        var nested = new ListViewItem { Content = nestedLink };
        AutomationProperties.SetName(nested, "Parent card accessible name");
        list.Items.Add(nested);
        var input = new TextBox { Text = "fixture-private-list-editor-value" };
        AutomationProperties.SetName(input, "List editor");
        var editor = new ListViewItem { Content = input };
        AutomationProperties.SetName(editor, "PrivateListEditorWrapperName");
        list.Items.Add(editor);
        var sensitive = new SensitivePanel();
        sensitive.Children.Add(new TextBlock { Text = "PrivateCardProtectedText" });
        var protectedCard = new ListViewItem { Content = sensitive };
        AutomationProperties.SetName(protectedCard, "PrivateCardProtectedName");
        list.Items.Add(protectedCard);
        panel.Children.Add(list);
        var disabledLink = new HyperlinkButton
        {
            Content = new TextBlock { Text = "Disabled link caption" },
            IsEnabled = false,
        };
        AutomationProperties.SetName(disabledLink, "Disabled link accessible name");
        panel.Children.Add(disabledLink);
        var privateLinks = new SensitivePanel();
        var protectedLink = new HyperlinkButton { Content = new TextBlock { Text = "PrivateLinkProtectedText" } };
        AutomationProperties.SetName(protectedLink, "PrivateLinkProtectedName");
        privateLinks.Children.Add(protectedLink);
        panel.Children.Add(privateLinks);
        var editorLink = new HyperlinkButton();
        var linkInput = new TextBox { Text = "fixture-private-link-editor-value" };
        AutomationProperties.SetName(linkInput, "Link editor");
        editorLink.Content = linkInput;
        AutomationProperties.SetName(editorLink, "PrivateLinkEditorWrapperName");
        panel.Children.Add(editorLink);
        var longLink = new HyperlinkButton { Content = new TextBlock { Text = new string('T', 257) }, Width = 350 };
        AutomationProperties.SetName(longLink, new string('L', 257));
        panel.Children.Add(longLink);
        return panel;
    }

    private static void AddEvidenceControls(StackPanel panel, bool fixedEvidence)
    {
        var label = new Button { Content = new TextBlock { Text = "PrivateVisibleLabel..." } };
        AutomationProperties.SetName(label, fixedEvidence ? "PrivateVisibleLabel..." : "PrivateAccessibleLabel");
        panel.Children.Add(label);
        var tiny = new Button
        {
            Width = fixedEvidence ? 44 : 12, Height = fixedEvidence ? 44 : 12,
            MinWidth = 0, MinHeight = 0, Padding = new Thickness(0),
            Content = new Rectangle { Width = 4, Height = 4, Fill = new SolidColorBrush(Colors.Gray) },
        };
        AutomationProperties.SetName(tiny, "PrivateTinyTarget");
        panel.Children.Add(tiny);
        var disabled = new Button { Content = "PrivateDisabledLabel", IsEnabled = false, Width = 180, Height = 36 };
        AutomationProperties.SetName(disabled, "PrivateOtherLabel");
        panel.Children.Add(disabled);
        var complex = new StackPanel { Orientation = Orientation.Horizontal };
        complex.Children.Add(new TextBlock { Text = "PrivateFirstPart" });
        complex.Children.Add(new TextBlock { Text = "PrivateSecondPart" });
        complex.Children.Add(new SymbolIcon { Symbol = Symbol.Save });
        var composite = new Button { Content = complex };
        AutomationProperties.SetName(composite, "PrivateCompositeName");
        panel.Children.Add(composite);
        var sensitive = new SensitivePanel();
        var protectedButton = new Button { Content = new TextBlock { Text = "PrivateProtectedLabel" } };
        AutomationProperties.SetName(protectedButton, "PrivateProtectedName");
        sensitive.Children.Add(protectedButton);
        panel.Children.Add(sensitive);
        var input = new TextBox { Text = "fixture-private-editor-value" };
        AutomationProperties.SetName(input, "Editor input");
        var editor = new Button { Content = input };
        AutomationProperties.SetName(editor, "PrivateEditorWrapperName");
        panel.Children.Add(editor);
    }
}

internal sealed class SensitivePanel : StackPanel
{
    protected override AutomationPeer OnCreateAutomationPeer() => new SensitivePeer(this);

    private sealed class SensitivePeer(SensitivePanel owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override bool IsPasswordCore() => true;
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;
    }
}

internal sealed class BlockingButton(Func<bool>? shouldBlock = null) : Button
{
    protected override AutomationPeer OnCreateAutomationPeer() => new BlockingPeer(this);

    private sealed class BlockingPeer(Button owner) : ButtonAutomationPeer(owner)
    {
        protected override string GetNameCore()
        {
            // Deliberately block the provider, not the scanner, to exercise process isolation.
            if (((BlockingButton)Owner).ShouldBlock) { Thread.Sleep(TimeSpan.FromSeconds(60)); }
            return base.GetNameCore();
        }
    }

    private bool ShouldBlock => shouldBlock?.Invoke() ?? true;
}
