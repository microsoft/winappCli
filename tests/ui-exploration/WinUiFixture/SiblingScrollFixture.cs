// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using System.Text.Json.Serialization;

namespace WinApp.Accessibility.Fixture;

public partial class App
{
    private static FrameworkElement CreateSiblingScrollContent()
    {
        ScrollViewer Region(string id)
        {
            var viewer = new ScrollViewer
            {
                Width = 360, Height = 180,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                HorizontalScrollMode = ScrollMode.Disabled,
            };
            AutomationProperties.SetAutomationId(viewer, id);
            var rows = new StackPanel();
            for (var index = 1; index <= 6; index++)
            {
                var row = new TextBlock { Text = $"{id} row {index}", Height = 90 };
                AutomationProperties.SetAutomationId(row, $"{id}Row{index}");
                rows.Children.Add(row);
            }
            viewer.Content = rows;
            return viewer;
        }
        var panel = new StackPanel { Margin = new Thickness(16), Spacing = 12 };
        panel.Children.Add(new TextBlock { Text = "Sibling scroll discovery", FontSize = 20 });
        var first = Region("SiblingFirst");
        var second = Region("SiblingSecond");
        var delayed = new Border { Width = 360, Height = 180 };
        second.Loaded += (_, _) => second.ChangeView(null, second.ScrollableHeight / 2, null, disableAnimation: true);
        first.ViewChanged += (_, _) =>
        {
            if (delayed.Child is null && first.ScrollableHeight > 0
                && first.VerticalOffset >= first.ScrollableHeight - 1)
            {
                delayed.Child = Region("SiblingDiscovered");
            }
        };
        panel.Children.Add(first);
        panel.Children.Add(second);
        panel.Children.Add(delayed);
        return panel;
    }
}

internal sealed record FixtureWindowIdentity(int ProcessId, long WindowHandle, long OtherWindowHandle);

[JsonSerializable(typeof(FixtureWindowIdentity))]
internal partial class FixtureJsonContext : JsonSerializerContext
{
}
