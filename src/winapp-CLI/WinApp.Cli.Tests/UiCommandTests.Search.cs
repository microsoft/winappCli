// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using WinApp.Cli.Commands;
using WinApp.Cli.Models;

namespace WinApp.Cli.Tests;

/// <summary>
/// Covers <c>winapp ui search</c>: missing-app, the non-JSON render path (value/toggle/expand/scroll/
/// bounds decorations, invoke-via ancestor hint, truncation), the no-match exit code, and the
/// COMException / generic error branches. Exercised through the command layer with fakes.
/// </summary>
public partial class UiCommandTests
{
    [TestMethod]
    public async Task Search_MissingApp_ReturnsError()
    {
        var command = GetRequiredService<UiSearchCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["button"]);
        Assert.AreEqual(1, exitCode);
    }

    [TestMethod]
    public async Task Search_NonJson_RendersMatchesWithDecorationsAndTruncation()
    {
        _fakeUia.SearchResult =
        [
            new UiElement
            {
                Id = "e0",
                Type = "Text",
                Name = "Label",
                Selector = "txt-label-1",
                InvokableAncestor = new UiElement { Id = "e9", Type = "Button", Name = "Submit", Selector = "btn-submit-9" },
            },
            new UiElement
            {
                Id = "e1",
                Type = "CheckBox",
                Name = "Enabled",
                Selector = "chk-enabled-2",
                Value = "checked",
                ToggleState = "on",
                ExpandState = "expanded",
                ScrollDir = "vh",
                X = 5,
                Y = 6,
                Width = 120,
                Height = 24,
            },
            new UiElement { Id = "e2", Type = "Button", Name = "Extra", Selector = "btn-extra-3" },
        ];

        var command = GetRequiredService<UiSearchCommand>();
        // --max 2 with 3 available matches trips the "hasMore" truncation branch.
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["e", "-a", "TestApp", "--max", "2"]);

        Assert.AreEqual(0, exitCode);
        Assert.Contains("txt-label-1", TestAnsiConsole.Output);
        Assert.Contains("invoke via", TestAnsiConsole.Output);
        Assert.Contains("btn-submit-9", TestAnsiConsole.Output);
        Assert.Contains("chk-enabled-2", TestAnsiConsole.Output);
        Assert.Contains("checked", TestAnsiConsole.Output);
        // The third match is truncated away.
        Assert.IsFalse(TestAnsiConsole.Output.Contains("btn-extra-3"));
    }

    [TestMethod]
    public async Task Search_NonJson_NoMatches_ReturnsError()
    {
        _fakeUia.SearchResult = [];
        var command = GetRequiredService<UiSearchCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["nothing", "-a", "TestApp"]);
        Assert.AreEqual(1, exitCode);
    }

    [TestMethod]
    public async Task Search_Com_ReturnsError()
    {
        _fakeUia.SearchThrow = FakeComException;
        var command = GetRequiredService<UiSearchCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["button", "-a", "TestApp"]);
        Assert.AreEqual(1, exitCode);
    }

    [TestMethod]
    public async Task Search_Generic_ReturnsError()
    {
        _fakeUia.SearchThrow = FakeGenericException;
        var command = GetRequiredService<UiSearchCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["button", "-a", "TestApp"]);
        Assert.AreEqual(1, exitCode);
    }

    [TestMethod]
    public async Task Search_Json_IncludesScrollableContainersWhenPresent()
    {
        _fakeUia.SearchResult =
        [
            new UiElement { Id = "e0", Type = "DataItem", Name = "Order #1", Selector = "itm-order-1-a1b2" },
        ];
        _fakeUia.ScrollableContainersResult =
        [
            new UiScrollableContainer
            {
                Selector = "OrdersList",
                Type = "List",
                Name = "Orders",
                ScrollDir = "v",
                VerticalScrollPercent = 0,
                VerticalViewSize = 12.6,
            },
        ];

        var command = GetRequiredService<UiSearchCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["--type", "DataItem", "-a", "TestApp", "--json"]);

        Assert.AreEqual(0, exitCode);
        using var doc = System.Text.Json.JsonDocument.Parse(TestAnsiConsole.Output);
        var root = doc.RootElement;
        Assert.AreEqual(1, root.GetProperty("matchCount").GetInt32());
        Assert.IsFalse(root.GetProperty("hasMore").GetBoolean());
        var containers = root.GetProperty("scrollableContainers");
        Assert.AreEqual(1, containers.GetArrayLength());
        Assert.AreEqual("OrdersList", containers[0].GetProperty("selector").GetString());
        Assert.AreEqual("List", containers[0].GetProperty("type").GetString());
        Assert.AreEqual("v", containers[0].GetProperty("scrollDir").GetString());
        Assert.AreEqual(0, containers[0].GetProperty("verticalScrollPercent").GetDouble());
        Assert.AreEqual(12.6, containers[0].GetProperty("verticalViewSize").GetDouble());
    }

    [TestMethod]
    public async Task Search_Json_OmitsScrollableContainersWhenNone()
    {
        _fakeUia.SearchResult =
        [
            new UiElement { Id = "e0", Type = "Button", Name = "Save", Selector = "btn-save-1" },
        ];
        _fakeUia.ScrollableContainersResult = [];

        var command = GetRequiredService<UiSearchCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["Save", "-a", "TestApp", "--json"]);

        Assert.AreEqual(0, exitCode);
        using var doc = System.Text.Json.JsonDocument.Parse(TestAnsiConsole.Output);
        Assert.IsFalse(doc.RootElement.TryGetProperty("scrollableContainers", out _));
    }

    [TestMethod]
    public async Task Search_Json_ZeroMatchesStillReportsScrollableContainers()
    {
        _fakeUia.SearchResult = [];
        _fakeUia.ScrollableContainersResult =
        [
            new UiScrollableContainer
            {
                Selector = "OrdersList",
                Type = "List",
                ScrollDir = "v",
                VerticalScrollPercent = 0,
                VerticalViewSize = 12.6,
            },
        ];

        var command = GetRequiredService<UiSearchCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["On hold", "-a", "TestApp", "--json"]);

        Assert.AreEqual(1, exitCode);
        using var doc = System.Text.Json.JsonDocument.Parse(TestAnsiConsole.Output);
        Assert.AreEqual(0, doc.RootElement.GetProperty("matchCount").GetInt32());
        Assert.AreEqual(1, doc.RootElement.GetProperty("scrollableContainers").GetArrayLength());
    }

    [TestMethod]
    public async Task Search_Json_MatchedSlugSkipsScrollableContainers()
    {
        _fakeUia.SearchResult =
        [
            new UiElement { Id = "e0", Type = "Button", Name = "Save", Selector = "btn-save-a1b2" },
        ];
        _fakeUia.ScrollableContainersResult =
        [
            new UiScrollableContainer { Selector = "OrdersList", Type = "List", ScrollDir = "v" },
        ];

        var command = GetRequiredService<UiSearchCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["btn-save-a1b2", "-a", "TestApp", "--json"]);

        Assert.AreEqual(0, exitCode);
        using var doc = System.Text.Json.JsonDocument.Parse(TestAnsiConsole.Output);
        Assert.IsFalse(doc.RootElement.TryGetProperty("scrollableContainers", out _));
    }

    [TestMethod]
    public async Task Search_NonJson_PrintsScrollableContainerNoteWithDirection()
    {
        _fakeUia.SearchResult =
        [
            new UiElement { Id = "e0", Type = "DataItem", Name = "Order #1", Selector = "itm-order-1-a1b2" },
        ];
        _fakeUia.ScrollableContainersResult =
        [
            new UiScrollableContainer
            {
                Selector = "OrdersList",
                Type = "List",
                ScrollDir = "v",
                VerticalScrollPercent = 0,
                VerticalViewSize = 12.6,
            },
            new UiScrollableContainer
            {
                Selector = "BottomList",
                Type = "List",
                ScrollDir = "v",
                VerticalScrollPercent = 100,
                VerticalViewSize = 20,
            },
        ];

        var command = GetRequiredService<UiSearchCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["--type", "DataItem", "-a", "TestApp"]);

        Assert.AreEqual(0, exitCode);
        // TestAnsiConsole wraps at 80 columns, so normalize line wraps before substring checks.
        var normalized = System.Text.RegularExpressions.Regex.Replace(TestAnsiConsole.Output, @"\s+", " ");
        Assert.Contains("Results may be incomplete", normalized);
        Assert.Contains("OrdersList", normalized);
        Assert.Contains("0% scrolled, ~13% visible", normalized);
        Assert.Contains("scroll OrdersList --direction down -a TestApp", normalized);
        Assert.Contains("BottomList", normalized);
        Assert.Contains("scroll BottomList --direction up -a TestApp", normalized);
    }

    [TestMethod]
    public async Task Search_NonJson_QuotesSelectorsWithSpaces_AndSuggestsHorizontalDirections()
    {
        _fakeUia.SearchResult =
        [
            new UiElement { Id = "e0", Type = "DataItem", Name = "Col 1", Selector = "itm-col1-a1b2" },
        ];
        _fakeUia.ScrollableContainersResult =
        [
            new UiScrollableContainer
            {
                Selector = "Orders List",
                Type = "List",
                ScrollDir = "h",
                HorizontalScrollPercent = 0,
                HorizontalViewSize = 25,
            },
            new UiScrollableContainer
            {
                Selector = "EndGrid",
                Type = "DataGrid",
                ScrollDir = "h",
                HorizontalScrollPercent = 100,
                HorizontalViewSize = 50,
            },
        ];

        var command = GetRequiredService<UiSearchCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["--type", "DataItem", "-a", "My App"]);

        Assert.AreEqual(0, exitCode);
        var normalized = System.Text.RegularExpressions.Regex.Replace(TestAnsiConsole.Output, @"\s+", " ");
        Assert.Contains("scroll 'Orders List' --direction right -a 'My App'", normalized);
        Assert.Contains("scroll EndGrid --direction left -a 'My App'", normalized);
    }

    [TestMethod]
    public async Task Search_NonJson_UsesWindowTargetInScrollHintWhenSpecified()
    {
        _fakeUia.SearchResult =
        [
            new UiElement { Id = "e0", Type = "DataItem", Name = "Row 1", Selector = "itm-row1-a1b2" },
        ];
        _fakeUia.ScrollableContainersResult =
        [
            new UiScrollableContainer
            {
                Selector = "Orders List",
                Type = "List",
                ScrollDir = "v",
                VerticalScrollPercent = 0,
                VerticalViewSize = 25,
            },
        ];

        var command = GetRequiredService<UiSearchCommand>();
        var exitCode = await ParseAndInvokeWithCaptureAsync(command, ["--type", "DataItem", "-w", "12345"]);

        Assert.AreEqual(0, exitCode);
        var normalized = System.Text.RegularExpressions.Regex.Replace(TestAnsiConsole.Output, @"\s+", " ");
        Assert.Contains("scroll 'Orders List' --direction down -w 12345", normalized);
    }
}
