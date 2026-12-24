// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace WinApp.Accessibility.Fixture;

public partial class App
{
    private static FrameworkElement CreateTabScrollContent(bool fixedNames)
    {
        var tabs = new TabView { IsAddTabButtonVisible = false, CanDragTabs = false, CanReorderTabs = false };
        AutomationProperties.SetAutomationId(tabs, "A11yFixtureTabs");
        AutomationProperties.SetName(tabs, "Controlled page collection");
        StackPanel Page(string id, string heading)
        {
            var panel = new StackPanel { Margin = new Thickness(16), Spacing = 16 };
            var ready = new TextBlock { Text = heading, FontSize = 20 };
            AutomationProperties.SetAutomationId(ready, id);
            panel.Children.Add(ready);
            return panel;
        }
        Button Icon(string id, string name)
        {
            var button = new Button
            {
                Width = 64, Height = 48,
                Content = new Rectangle { Width = 16, Height = 16, Fill = new SolidColorBrush(Colors.Gray) },
            };
            AutomationProperties.SetAutomationId(button, id);
            if (fixedNames) { AutomationProperties.SetName(button, name); }
            return button;
        }
        var first = Page("FixturePageAReady", "Page A ready");
        first.Children.Add(Icon("FixturePageADefect", "Save page A"));
        var second = Page("FixturePageBReady", "Page B ready");
        var viewer = new ScrollViewer
        {
            Width = 360, Height = 240,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Disabled,
        };
        AutomationProperties.SetAutomationId(viewer, "A11yFixtureScrollContainer");
        AutomationProperties.SetName(viewer, "Page B controlled scroll region");
        var rows = new StackPanel();
        for (var index = 1; index <= 5; index++)
        {
            var row = new Button
            {
                Width = 300, Height = 120,
                Content = new TextBlock { Text = $"Page B caption {index:00}" },
            };
            AutomationProperties.SetName(row, $"Page B name {index:00}");
            rows.Children.Add(row);
        }
        var bottom = new Border { Width = 300, Height = 120 };
        rows.Children.Add(bottom);
        viewer.Content = rows;
        viewer.ViewChanged += (_, _) =>
        {
            // Real lazy content, with reserved space so loading does not change the scroll extent.
            if (bottom.Child is null && viewer.ScrollableHeight > 0
                && viewer.VerticalOffset >= viewer.ScrollableHeight - 1)
            {
                bottom.Child = Icon("FixturePageBDefect", "Save page B");
            }
        };
        second.Children.Add(viewer);
        var pageA = new TabViewItem { Header = "Page A", Content = first, IsClosable = false };
        var pageB = new TabViewItem { Header = "Page B", Content = second, IsClosable = false };
        AutomationProperties.SetAutomationId(pageA, "FixtureTabA");
        AutomationProperties.SetAutomationId(pageB, "FixtureTabB");
        tabs.TabItems.Add(pageA);
        tabs.TabItems.Add(pageB);
        tabs.SelectedItem = pageA;
        return tabs;
    }
}
