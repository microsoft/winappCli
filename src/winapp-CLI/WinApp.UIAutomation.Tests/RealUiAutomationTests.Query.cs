// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;
using Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation.TestSupport;
using Windows.Win32.UI.Accessibility;

namespace Microsoft.Windows.SDK.BuildTools.WinApp.UIAutomation.Tests;

public partial class RealUiAutomationTests
{
    [TestMethod]
    public async Task FindScrollableContainersAsync_ReportsScrollableContainersAndRespectsRootScope()
    {
        using var fx = new UiaTestFixture();
        var svc = NewService();
        var target = SessionFor(fx);

        var all = await svc.FindScrollableContainersAsync(target, rootSelector: null, CancellationToken.None);
        Assert.IsTrue(all.Length > 0, "Expected at least one scrollable container on the fixture form.");
        Assert.IsTrue(all.Any(c => c.Selector == "pnlScroll" && c.ScrollDir.Contains('v')),
            $"Expected pnlScroll among scrollable containers; got: {string.Join(", ", all.Select(c => $"{c.Selector}:{c.ScrollDir}"))}");
        Assert.IsFalse(all.Any(c => c.Type == "Edit"),
            "Edit controls should not be reported as scrollable item containers.");

        var scoped = await svc.FindScrollableContainersAsync(
            target, new UiSelector { Query = "pnlScroll" }, CancellationToken.None);
        Assert.IsTrue(scoped.Any(c => c.Selector == "pnlScroll"),
            "Scoping --root to a scrollable container must include the root itself.");
        Assert.IsFalse(scoped.Any(c => c.Selector == "pnlHScroll"),
            "Scoping --root to pnlScroll must not include sibling scrollable containers.");

        var leaf = await svc.FindScrollableContainersAsync(
            target, new UiSelector { Query = "btnInvoke" }, CancellationToken.None);
        Assert.IsEmpty(leaf, "Scoping --root to a non-scrollable leaf must report no scrollable containers.");

        // When WindowHandle is 0 (PID-only target), windowRoot must not be added twice and break unique AutomationId promotion.
        var pidOnlyTarget = new UiTarget { ProcessId = target.ProcessId, WindowHandle = 0 };
        var fromPidOnly = await svc.FindScrollableContainersAsync(pidOnlyTarget, rootSelector: null, CancellationToken.None);
        Assert.IsTrue(fromPidOnly.Any(c => c.Selector == "pnlScroll"),
            $"Expected unique AutomationId pnlScroll with WindowHandle=0; got: {string.Join(", ", fromPidOnly.Select(c => c.Selector))}");
    }

    [TestMethod]
    [DataRow(false, 0)]
    [DataRow(false, 1)]
    [DataRow(true, 0)]
    [DataRow(true, 1)]
    public async Task Query_InvalidControlType_ThrowsBeforeTargetResolution(bool root, int maxResults)
    {
        var svc = NewService();
        var target = new UiTarget { ProcessId = 0x7FFFFFFE, WindowHandle = 0, IsExplicitWindow = true };
        var invalid = new UiSelector { Query = "MailRow", ControlType = "Buton" };
        var selector = root ? new UiSelector { Root = invalid } : invalid;
        var targetResolutions = 0;
        UiAutomationService.s_getRootElement = (_, _, _) => { targetResolutions++; return null; };

        var error = await Assert.ThrowsExactlyAsync<ArgumentException>(() =>
            svc.SearchAsync(target, selector, maxResults, CancellationToken.None));
        Assert.AreEqual("selector", error.ParamName);
        Assert.Contains("Buton", error.Message);
        await Assert.ThrowsExactlyAsync<ArgumentException>(() =>
            svc.FindSingleElementAsync(target, selector, CancellationToken.None));
        Assert.AreEqual(0, targetResolutions);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Query_ValidControlTypes_AcceptOfficialNamesAndAliases(bool root)
    {
        var svc = NewService();
        var target = new UiTarget { ProcessId = 0x7FFFFFFE, WindowHandle = 0, IsExplicitWindow = true };
        UiAutomationService.s_getRootElement = (_, _, _) => null;
        var types = Enumerable.Range(50000, 41).Select(UiControlTypes.GetName)
            .Concat(["TextBox", "TextBlock"]);
        foreach (var type in types)
        {
            var typed = new UiSelector { Query = "MailRow", ControlType = type.ToLowerInvariant() };
            var selector = root ? new UiSelector { Root = typed } : typed;
            Assert.IsEmpty(await svc.SearchAsync(target, selector, 1, CancellationToken.None), type);
            Assert.IsNull(await svc.FindSingleElementAsync(target, selector, CancellationToken.None), type);
        }
    }

    [TestMethod]
    [DataRow(false, unchecked((int)0x80040201))]
    [DataRow(true, unchecked((int)0x80040201))]
    [DataRow(true, unchecked((int)0x80004005))]
    public async Task Query_ResultIdentityReadFailureIsNotDiscarded(bool constrained, int hresult)
    {
        using var fx = new UiaTestFixture();
        var svc = NewService();
        var target = SessionFor(fx);
        await ResolveAsync(svc, target, "btnInvoke");
        var field = typeof(UiAutomationService).GetField("_automation", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var automation = (IUIAutomation)field.GetValue(svc)!;
        var realElement = automation.ElementFromHandle(new(fx.OnUiThread(() => fx.InvokeButton.Handle)));
        var failure = new COMException("Result identity read interrupted.", hresult);
        var identityReads = 0;
        var element = ComProxy<IUIAutomationElement>((method, args) =>
        {
            if (method.Name == "GetRuntimeId") { identityReads++; throw failure; }
            return method.Invoke(realElement, args);
        });
        UiAutomationService.s_findAllDescendants = (_, _) =>
            ComProxy<IUIAutomationElementArray>((method, _) => method.Name switch
            {
                "get_Length" => 1,
                "GetElement" => element,
                _ => throw new NotSupportedException(method.Name),
            });
        var query = new UiSelector { Query = "btnInvoke", ControlType = constrained ? "Button" : null };

        if (constrained)
        {
            var actual = await Assert.ThrowsExactlyAsync<COMException>(() =>
                svc.SearchAsync(target, query, 1, CancellationToken.None));
            Assert.AreSame(failure, actual);
        }
        else
        {
            var matches = await svc.SearchAsync(target, query, 1, CancellationToken.None);
            Assert.HasCount(1, matches);
            Assert.AreEqual("btnInvoke", matches[0].AutomationId, "Unconstrained discovery remains best effort.");
        }
        Assert.IsTrue(identityReads > 0, "Exercise a failed runtime-ID read during result conversion.");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Query_LiveReadsReuseContext_SerializedReadsResolveStrictIdentity(bool property)
    {
        using var fx = new UiaTestFixture();
        var svc = NewService();
        var target = SessionFor(fx);
        var query = new UiSelector { Root = new() { Query = "fixtureForm" }, Query = "txtValue", ControlType = "Edit" };
        var element = await svc.FindSingleElementAsync(target, query, CancellationToken.None);
        Assert.IsNotNull(element);
        Assert.IsNotNull(element.Context);
        Assert.IsTrue(element.RequiresCurrentIdentity);
        fx.OnUiThread(() => fx.ValueBox.Text = "live value");

        async Task<string?> Read() => property
            ? (string?)(await svc.GetPropertiesAsync(target, element, "Value", CancellationToken.None))["Value"]
            : await svc.GetTextAsync(target, element, CancellationToken.None);

        Assert.AreEqual("live value", await Read());
        Assert.AreEqual(0, svc.SerializedElementResolutionCount);
        element.Context = null;
        Assert.AreEqual("live value", await Read());
        Assert.AreEqual(1, svc.SerializedElementResolutionCount);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Query_JsonRoundTripCannotReadAnotherRoot(bool property)
    {
        using var fx = new UiaTestFixture();
        TextBox inboxValue = null!;
        fx.OnUiThread(() =>
        {
            fx.ValueBox.Name = "archiveUnused";
            fx.Form.Controls.Add(new ComboBox { Name = "txtValue", Text = "ARCHIVE-ONLY", Top = 350 });
            var inbox = new Panel { Name = "Inbox", Top = 250, Width = 200, Height = 100 };
            inboxValue = new TextBox { Name = "txtValue", Text = "INBOX-ONLY" };
            inbox.Controls.Add(inboxValue);
            fx.Form.Controls.Add(inbox);
        });
        var svc = NewService();
        var target = SessionFor(fx);
        var element = await svc.FindSingleElementAsync(target,
            new UiSelector { Root = new() { Query = "Inbox" }, Query = "txtValue", ControlType = "Edit" }, default);
        Assert.IsNotNull(element);
        var json = JsonSerializer.Serialize(element, QueryElementJsonContext.Default.UiElement);
        Assert.DoesNotContain("Context", json);
        Assert.DoesNotContain("RequiresCurrentIdentity", json);
        element = JsonSerializer.Deserialize(json, QueryElementJsonContext.Default.UiElement)!;
        Assert.IsNull(element.Context);

        async Task<string?> Read() => property
            ? (string?)(await svc.GetPropertiesAsync(target, element, "Value", default))["Value"]
            : await svc.GetTextAsync(target, element, default);

        Assert.AreEqual("INBOX-ONLY", await Read());
        fx.OnUiThread(() => inboxValue.Dispose());
        await Assert.ThrowsExactlyAsync<UiElementNotFoundException>(Read);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task Query_AcquiredValueGetterFailureCannotReturnCachedRead(bool property, bool constrained)
    {
        using var fx = new UiaTestFixture();
        var svc = NewService();
        var target = SessionFor(fx);
        var element = await svc.FindSingleElementAsync(target,
            new UiSelector { Query = "txtValue", ControlType = constrained ? "Edit" : null }, default);
        Assert.IsNotNull(element);
        var context = element.Context;
        Assert.IsNotNull(context);
        fx.OnUiThread(() => fx.ValueBox.Text = "NOT-READY");
        var provider = context.AutomationElement;
        var failure = new COMException("Value getter failed.", unchecked((int)0x80004005));
        var getterCalls = 0;
        element.Context = new UiElementContext(ComProxy<IUIAutomationElement>((method, args) =>
        {
            if (method.Name == "GetCurrentPattern" && (UIA_PATTERN_ID)args![0]! == UIA_PATTERN_ID.UIA_ValuePatternId)
            {
                var value = (IUIAutomationValuePattern)method.Invoke(provider, args)!;
                return ComProxy<IUIAutomationValuePattern>((getter, parameters) =>
                {
                    if (getter.Name == "get_CurrentValue") { getterCalls++; throw failure; }
                    return getter.Invoke(value, parameters);
                });
            }
            // Exercise normal unsupported TextPattern -> ValuePattern fallback.
            if (method.Name == "GetCurrentPattern" && (UIA_PATTERN_ID)args![0]! == UIA_PATTERN_ID.UIA_TextPatternId)
            {
                throw new COMException("Pattern unsupported.", unchecked((int)0x80040204));
            }
            return method.Invoke(provider, args);
        }));

        async Task<string?> Read() => property
            ? (string?)(await svc.GetPropertiesAsync(target, element, "Value", default))["Value"]
            : await svc.GetTextAsync(target, element, default);

        if (constrained)
        {
            Assert.AreSame(failure, await Assert.ThrowsExactlyAsync<COMException>(Read));
        }
        else
        {
            Assert.AreEqual(property ? element.Value : element.Name, await Read());
        }
        Assert.AreEqual(1, getterCalls);
        Assert.AreEqual(0, svc.SerializedElementResolutionCount);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task Query_StaleRetainedContextSignalsRetryWithoutResolvingReplacement(bool property, bool patternRace)
    {
        using var fx = new UiaTestFixture();
        var svc = NewService();
        var target = SessionFor(fx);
        var query = new UiSelector { Root = new() { Query = "fixtureForm" }, Query = "txtValue", ControlType = "Edit" };
        var element = await svc.FindSingleElementAsync(target, query, CancellationToken.None);
        Assert.IsNotNull(element);
        var context = element.Context;
        Assert.IsNotNull(context);
        var failure = new COMException("Retained provider disappeared.", unchecked((int)0x80040201));
        if (patternRace)
        {
            var provider = context.AutomationElement;
            element.Context = new UiElementContext(ComProxy<IUIAutomationElement>((method, args) =>
                method.Name == "GetCurrentPattern" ? throw failure : method.Invoke(provider, args)));
        }
        else
        {
            UiAutomationService.s_getElementProcessId = _ => throw failure;
        }
        var retainedContext = element.Context;
        Assert.IsNotNull(retainedContext);
        var retained = retainedContext.AutomationElement;

        var actual = await Assert.ThrowsExactlyAsync<COMException>(async () =>
        {
            if (property) { await svc.GetPropertiesAsync(target, element, "Value", CancellationToken.None); }
            else { await svc.GetTextAsync(target, element, CancellationToken.None); }
        });

        Assert.AreSame(failure, actual);
        Assert.IsNotNull(element.Context);
        Assert.AreSame(retained, element.Context.AutomationElement);
        Assert.AreEqual(0, svc.SerializedElementResolutionCount);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task Query_PatternAcquisitionFailureCannotReturnCachedRead(bool property, bool constrained)
    {
        using var fx = new UiaTestFixture();
        var svc = NewService();
        var target = SessionFor(fx);
        var element = await svc.FindSingleElementAsync(target,
            new UiSelector { Query = "txtValue", ControlType = constrained ? "Edit" : null }, default);
        Assert.IsNotNull(element);
        var context = element.Context;
        Assert.IsNotNull(context);
        var failure = new COMException("Pattern acquisition failed.", unchecked((int)0x80004005));
        element.Context = new UiElementContext(ComProxy<IUIAutomationElement>((method, args) =>
            method.Name == "GetCurrentPattern" ? throw failure : method.Invoke(context.AutomationElement, args)));

        async Task<string?> Read() => property
            ? (string?)(await svc.GetPropertiesAsync(target, element, "Value", default))["Value"]
            : await svc.GetTextAsync(target, element, default);

        if (constrained)
        {
            Assert.AreSame(failure, await Assert.ThrowsExactlyAsync<COMException>(Read));
        }
        else
        {
            Assert.AreEqual(property ? element.Value : element.Name, await Read());
        }
        Assert.AreEqual(0, svc.SerializedElementResolutionCount);
    }

    [TestMethod]
    [DataRow(false, "unsupported")]
    [DataRow(true, "unsupported")]
    [DataRow(false, "null")]
    [DataRow(true, "null")]
    [DataRow(false, "cast")]
    [DataRow(true, "cast")]
    public async Task Query_AbsentPatternsRetainFallback(bool property, string absence)
    {
        using var fx = new UiaTestFixture();
        var svc = NewService();
        var target = SessionFor(fx);
        var element = await svc.FindSingleElementAsync(target,
            new UiSelector { Query = "txtValue", ControlType = "Edit" }, default);
        Assert.IsNotNull(element);
        var context = element.Context;
        Assert.IsNotNull(context);
        element.Context = new UiElementContext(ComProxy<IUIAutomationElement>((method, args) =>
            method.Name != "GetCurrentPattern" ? method.Invoke(context.AutomationElement, args) : absence switch
            {
                "unsupported" => throw new COMException("Pattern unsupported.", unchecked((int)0x80040204)),
                "cast" => new object(),
                _ => null,
            }));

        var actual = property
            ? (string?)(await svc.GetPropertiesAsync(target, element, "Value", default))["Value"]
            : await svc.GetTextAsync(target, element, default);
        Assert.AreEqual(property ? element.Value : element.Name, actual);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Query_TypedWindowSlugIncludesWindowUnlessExplicitlyRooted(bool explicitWindow)
    {
        using var fx = new UiaTestFixture();
        var svc = NewService();
        var target = SessionFor(fx, explicitWindow);
        var window = (await svc.InspectAsync(target, null, 0, default))[0];
        var query = new UiSelector { Slug = window.Selector, ControlType = "Window" };

        Assert.HasCount(1, await svc.SearchAsync(target, query, 2, default));
        var element = await svc.FindSingleElementAsync(target, query, default);
        Assert.IsNotNull(element, "A typed window slug must not signal absence to wait-for --gone.");
        Assert.AreEqual(window.Selector, element.Selector);
        Assert.AreEqual(fx.Title, await svc.GetTextAsync(target, element, default));
        Assert.AreEqual(fx.Title, (await svc.GetPropertiesAsync(target, element, "Name", default))["Name"]);
        Assert.IsEmpty(await svc.SearchAsync(target,
            query with { Root = new() { Slug = window.Selector } }, 2, default),
            "An explicit root still searches descendants only.");
        Assert.IsEmpty(await svc.SearchAsync(target,
            new UiSelector { Query = "fixtureForm", ControlType = "Window" }, 2, default),
            "General string queries must not start including the window.");
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task Query_ReadWithoutIdentityCannotFallBack(bool property, bool constrained)
    {
        using var fx = new UiaTestFixture();
        var svc = NewService();
        var target = SessionFor(fx);
        var element = await ResolveAsync(svc, target, "txtValue");
        element.Context = null; // Model restored without an in-process provider context.
        element.Selector = null;
        element.RequiresCurrentIdentity = constrained;

        async Task Read()
        {
            if (property) { await svc.GetPropertiesAsync(target, element, "Value", CancellationToken.None); }
            else { await svc.GetTextAsync(target, element, CancellationToken.None); }
        }
        if (constrained)
        {
            await Assert.ThrowsExactlyAsync<UiElementNotFoundException>(Read);
        }
        else
        {
            await Read();
        }
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(1000)]
    public async Task Query_BulkAndWalkerUseTheSameControlView(int maxResults)
    {
        using var fx = new UiaTestFixture();
        fx.OnUiThread(() =>
        {
            fx.InvokeButton.AccessibleName = "viewMatch";
            fx.Form.Controls.Add(new Button { Name = "controlButton", Text = "viewMatch" });
        });
        var svc = NewService();
        var target = SessionFor(fx);
        await ResolveAsync(svc, target, "btnInvoke");
        await ResolveAsync(svc, target, "controlButton");
        var field = typeof(UiAutomationService).GetField("_automation", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var automation = (IUIAutomation)field.GetValue(svc)!;
        // Model a provider whose raw tree includes btnInvoke, but whose Control View excludes it.
        var controlCondition = automation.CreateAndCondition(automation.get_ControlViewCondition(),
            automation.CreateNotCondition(automation.CreatePropertyCondition(
                UIA_PROPERTY_ID.UIA_AutomationIdPropertyId,
                System.Runtime.InteropServices.Marshalling.ComVariant.Create("btnInvoke"))));
        var walker = automation.CreateTreeWalker(controlCondition);
        field.SetValue(svc, ComProxy<IUIAutomation>((method, args) => method.Name switch
        {
            "get_ControlViewCondition" => controlCondition,
            "get_ControlViewWalker" => walker,
            _ => method.Invoke(automation, args),
        }));

        var rawMatches = await svc.SearchAsync(target, new UiSelector { Query = "btnInvoke" }, 1, CancellationToken.None);
        Assert.HasCount(1, rawMatches, "Unconstrained bulk discovery retains its existing raw-view behavior.");
        var matches = await svc.SearchAsync(target, new UiSelector { Query = "viewMatch", ControlType = "Button" }, maxResults, CancellationToken.None);
        Assert.IsFalse(matches.Any(m => m.AutomationId == "btnInvoke"),
            "A raw-only match must not enter the constrained results, including at the result cap.");
        Assert.IsTrue(matches.Any(m => m.AutomationId == "controlButton"), "Control View matches must remain discoverable.");
    }

    [TestMethod]
    [DataRow(false, unchecked((int)0x80040201))]
    [DataRow(true, unchecked((int)0x80040201))]
    [DataRow(false, unchecked((int)0x80004005))]
    [DataRow(true, unchecked((int)0x80004005))]
    public async Task Query_InterruptedSlugHashCannotReportAbsence(bool nameless, int hresult)
    {
        using var fx = new UiaTestFixture();
        var svc = NewService();
        var target = SessionFor(fx);
        var slug = (await svc.InspectAsync(target, null, 0, CancellationToken.None))[0].Selector!;
        if (nameless)
        {
            var parsed = SlugGenerator.ParseSlug(slug)!.Value;
            slug = $"{parsed.Prefix}-{parsed.Hash}";
        }
        var field = typeof(UiAutomationService).GetField("_automation", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var automation = (IUIAutomation)field.GetValue(svc)!;
        var realRoot = automation.ElementFromHandle(new((nint)fx.Hwnd));
        var failure = new COMException("Identity read interrupted.", hresult);
        var root = ComProxy<IUIAutomationElement>((method, args) =>
            method.Name == "GetRuntimeId" ? throw failure : method.Invoke(realRoot, args));
        var realWalker = automation.get_ControlViewWalker();
        var walker = ComProxy<IUIAutomationTreeWalker>((method, args) =>
            method.Invoke(realWalker, args?.Select(arg => ReferenceEquals(arg, root) ? realRoot : arg).ToArray()));
        field.SetValue(svc, ComProxy<IUIAutomation>((method, args) =>
            method.Name == "get_ControlViewWalker" ? walker : method.Invoke(automation, args)));
        UiAutomationService.s_getRootElement = (_, _, _) => root;

        var actual = await Assert.ThrowsExactlyAsync<COMException>(() => svc.FindSingleElementAsync(target,
            new UiSelector { Root = new() { Slug = slug }, ControlType = "Button" }, CancellationToken.None));

        Assert.AreSame(failure, actual);
    }

    [TestMethod]
    [DataRow("GetFirstChildElement", false, unchecked((int)0x80040201))]
    [DataRow("GetNextSiblingElement", false, unchecked((int)0x80040201))]
    [DataRow("GetFirstChildElement", true, unchecked((int)0x80040201))]
    [DataRow("GetNextSiblingElement", true, unchecked((int)0x80040201))]
    [DataRow("GetFirstChildElement", false, unchecked((int)0x80004005))]
    [DataRow("GetNextSiblingElement", false, unchecked((int)0x80004005))]
    [DataRow("GetFirstChildElement", true, unchecked((int)0x80004005))]
    [DataRow("GetNextSiblingElement", true, unchecked((int)0x80004005))]
    public async Task Query_InterruptedWalkCannotReportAbsence(string operation, bool slug, int hresult)
    {
        using var fx = new UiaTestFixture();
        var svc = NewService();
        var field = typeof(UiAutomationService).GetField("_automation", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var automation = (IUIAutomation)field.GetValue(svc)!;
        var realWalker = automation.get_ControlViewWalker();
        var failure = new COMException("Traversal interrupted.", hresult);
        var walker = ComProxy<IUIAutomationTreeWalker>((method, args) =>
            method.Name == operation ? throw failure : method.Invoke(realWalker, args));
        field.SetValue(svc, ComProxy<IUIAutomation>((method, args) =>
            method.Name == "get_ControlViewWalker" ? walker : method.Invoke(automation, args)));
        var query = slug
            ? new UiSelector { Slug = "btn-missing-a123", ControlType = "Button" }
            : new UiSelector { Query = "missing", ControlType = "Button" };

        var actual = await Assert.ThrowsExactlyAsync<COMException>(() =>
            svc.FindSingleElementAsync(SessionFor(fx), query, CancellationToken.None));

        Assert.AreSame(failure, actual);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task Query_ReadReplacedIdentitySignalsRetry(bool property, bool replace)
    {
        using var fx = new UiaTestFixture();
        var svc = NewService();
        var target = SessionFor(fx);
        var root = fx.OnUiThread(() =>
        {
            var panel = new Panel { Name = "readRoot", Width = 300, Height = 100 };
            panel.Controls.Add(new TextBox { Name = "readValue", Text = "old" });
            fx.Form.Controls.Add(panel);
            return panel;
        });
        var query = new UiSelector { Root = new() { Query = "readRoot" }, Query = "readValue", ControlType = "Edit" };
        var old = await svc.FindSingleElementAsync(target, query, CancellationToken.None);
        Assert.IsNotNull(old);
        old.Context = null; // Exercise strict serialized identity resolution, not a retained provider.
        fx.OnUiThread(() =>
        {
            if (replace)
            {
                var panel = new Panel { Name = "readRoot", Width = 300, Height = 100 };
                panel.Controls.Add(new TextBox { Name = "readValue", Text = "ready" });
                fx.Form.Controls.Add(panel);
                _ = panel.Controls[0].Handle;
            }
            root.Dispose();
        });

        var failure = await Assert.ThrowsExactlyAsync<UiElementNotFoundException>(async () =>
        {
            if (property) { await svc.GetPropertiesAsync(target, old, "Value", CancellationToken.None); }
            else { await svc.GetTextAsync(target, old, CancellationToken.None); }
        });
        Assert.AreEqual(old.Selector, failure.Selector);
        var current = await svc.FindSingleElementAsync(target, query, CancellationToken.None);
        if (replace)
        {
            Assert.IsNotNull(current);
            Assert.AreNotEqual(old.Selector, current.Selector);
            Assert.AreEqual("ready", await svc.GetTextAsync(target, current, CancellationToken.None));
        }
        else { Assert.IsNull(current); }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Query_PartialNonzeroBulkResults_CannotHideDuplicateRoots(bool exactId)
    {
        using var fx = new UiaTestFixture();
        fx.OnUiThread(() =>
        {
            for (var i = 0; i < 2; i++)
            {
                var panel = new Panel { Name = exactId ? "duplicateRoot" : $"root{i}", AccessibleName = "duplicateRoot" };
                fx.Form.Controls.Add(panel);
            }
        });
        var bulkCounts = new List<int>();
        var svc = ServiceWithPartialQueryProvider(fx, onBulkResult: bulkCounts.Add);
        await Assert.ThrowsAsync<UiAmbiguousSelectorException>(() => svc.SearchAsync(SessionFor(fx),
            new UiSelector { Root = new() { Query = "duplicateRoot" }, ControlType = "Button" },
            1, CancellationToken.None));
        Assert.Contains(1, bulkCounts, "Uniqueness must complete a nonempty partial bulk result.");
    }

    [TestMethod]
    [DataRow("GetFirstChildElement", false)]
    [DataRow("GetNextSiblingElement", false)]
    [DataRow("GetFirstChildElement", true)]
    [DataRow("GetNextSiblingElement", true)]
    public async Task Query_PartialNonzeroBulkResults_InterruptedCompletionCannotProveUniqueRoot(
        string operation, bool invalidCast)
    {
        using var fx = new UiaTestFixture();
        fx.OnUiThread(() =>
        {
            fx.Form.Controls.Add(new Panel { Name = "duplicateRoot" });
            fx.Form.Controls.Add(new Panel { Name = "duplicateRoot" });
        });
        var bulkCounts = new List<int>();
        var svc = ServiceWithPartialQueryProvider(fx, onBulkResult: bulkCounts.Add);
        var realWalker = UiAutomationService.s_getControlViewWalker(svc);
        Exception failure = invalidCast
            ? new InvalidCastException("Provider interrupted completion.")
            : new COMException("Provider interrupted completion.", unchecked((int)0x80040201));
        UiAutomationService.s_getControlViewWalker = _ => ComProxy<IUIAutomationTreeWalker>((method, args) =>
            method.Name == operation ? throw failure : method.Invoke(realWalker, args));

        var actual = await Assert.ThrowsAsync<Exception>(() => svc.SearchAsync(SessionFor(fx),
            new UiSelector { Root = new() { Query = "duplicateRoot" }, ControlType = "Button" },
            1, CancellationToken.None));

        Assert.AreSame(failure, actual);
        Assert.Contains(1, bulkCounts, "A partial root match must not establish uniqueness.");
    }

    [TestMethod]
    public async Task Query_PartialNonzeroBulkResults_CannotHidePredicateMatches()
    {
        using var fx = new UiaTestFixture();
        fx.OnUiThread(() => fx.Form.Controls.Add(new Button { Name = "secondButton", Text = "Second" }));
        var bulkCounts = new List<int>();
        var svc = ServiceWithPartialQueryProvider(fx, onBulkResult: bulkCounts.Add);
        var matches = await svc.SearchAsync(SessionFor(fx), new UiSelector { ControlType = "Button" },
            1000, CancellationToken.None);
        Assert.IsTrue(matches.Any(m => m.AutomationId == "btnInvoke"));
        Assert.IsTrue(matches.Any(m => m.AutomationId == "secondButton"),
            $"Actual matches: {string.Join(", ", matches.Select(m => m.AutomationId))}");
        Assert.IsTrue(matches.Length < 1000, "Exercise completion below the requested cap, not capped ordering.");
        Assert.Contains(1, bulkCounts, "The shared completion path must receive a nonempty partial result.");
        await Assert.ThrowsAsync<UiAmbiguousSelectorException>(() => svc.FindSingleElementAsync(SessionFor(fx),
            new UiSelector { ControlType = "Button" }, CancellationToken.None));
    }

    [TestMethod]
    public async Task Query_PartialNonzeroBulkResults_ExactIdWinsOverEarlierNameAtResultCap()
    {
        using var fx = new UiaTestFixture();
        fx.OnUiThread(() =>
        {
            fx.InvokeButton.AccessibleName = "lateExact";
            fx.Form.Controls.Add(new Button { Name = "lateExact", Text = "Exact" });
        });
        var svc = ServiceWithPartialQueryProvider(fx, hiddenId: "lateExact");
        var matches = await svc.SearchAsync(SessionFor(fx),
            new UiSelector { Query = "lateExact", ControlType = "Button" }, 1, CancellationToken.None);
        Assert.HasCount(1, matches);
        Assert.AreEqual("lateExact", matches[0].AutomationId,
            "A capped Name match cannot stop the search for an exact AutomationId.");
    }

    private static UiAutomationService ServiceWithPartialQueryProvider(UiaTestFixture fx, string? hiddenId = null,
        Action<int>? onBulkResult = null)
    {
        var svc = NewService();
        var field = typeof(UiAutomationService).GetField("_automation", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var automation = (IUIAutomation)field.GetValue(svc)!;
        var realRoot = automation.ElementFromHandle(new((nint)fx.Hwnd));
        var root = ComProxy<IUIAutomationElement>((method, args) =>
        {
            if (method.Name != "FindAll") { return method.Invoke(realRoot, args); }
            var all = (IUIAutomationElementArray)method.Invoke(realRoot, args)!;
            var visible = new List<IUIAutomationElement>();
            for (var i = 0; i < all.get_Length(); i++)
            {
                var element = all.GetElement(i);
                var value = element.get_CurrentAutomationId().ToString();
                if (value != hiddenId) { visible.Add(element); }
            }
            // Model a provider stopping early, not one returning no matches at all.
            onBulkResult?.Invoke(Math.Min(1, visible.Count));
            return ComProxy<IUIAutomationElementArray>((arrayMethod, _) => arrayMethod.Name switch
            {
                "get_Length" => Math.Min(1, visible.Count),
                "GetElement" => visible[0],
                _ => throw new NotSupportedException(arrayMethod.Name),
            });
        });
        var realWalker = automation.get_ControlViewWalker();
        var walker = ComProxy<IUIAutomationTreeWalker>((method, args) =>
        {
            var translated = args?.Select(arg => ReferenceEquals(arg, root) ? realRoot : arg).ToArray();
            return method.Invoke(realWalker, translated);
        });
        field.SetValue(svc, ComProxy<IUIAutomation>((method, args) =>
            method.Name == "get_ControlViewWalker" ? walker : method.Invoke(automation, args)));
        UiAutomationService.s_getRootElement = (_, _, _) => root;
        return svc;
    }

    [TestMethod]
    public async Task Query_DuplicateNames_TypeAndLiteralClassAreAnded()
    {
        using var fx = new UiaTestFixture();
        var svc = NewService();
        var target = SessionFor(fx);
        var button = await ResolveAsync(svc, target, "btnInvoke");
        fx.OnUiThread(() =>
        {
            fx.ValueBox.AccessibleName = "Click Me";
            fx.TextLabel.AccessibleName = "Click Me";
        });
        var query = new UiSelector { Query = "Click Me", ControlType = "bUtToN", ClassName = button.ClassName!.ToUpperInvariant() };
        var matches = await svc.SearchAsync(target, query, 50, CancellationToken.None);
        Assert.HasCount(1, matches);
        Assert.AreEqual("btnInvoke", matches[0].AutomationId);
        Assert.IsEmpty(await svc.SearchAsync(target, query with { ControlType = "Text" }, 50, CancellationToken.None));
        Assert.IsEmpty(await svc.SearchAsync(target, query with { ClassName = button.ClassName[..^1] }, 50, CancellationToken.None));
        Assert.IsEmpty(await svc.SearchAsync(target, query with { ClassName = "*" }, 50, CancellationToken.None));
        var edit = await svc.FindSingleElementAsync(target, query with { ControlType = "TextBox", ClassName = null }, CancellationToken.None);
        Assert.AreEqual("txtValue", edit?.AutomationId);
        var text = await svc.FindSingleElementAsync(target, query with { ControlType = "TextBlock", ClassName = null }, CancellationToken.None);
        Assert.AreEqual("lblText", text?.AutomationId);
    }

    [TestMethod]
    public async Task Query_ExactAutomationIdPrecedence_AppliesAfterPredicates()
    {
        using var fx = new UiaTestFixture();
        fx.OnUiThread(() => fx.ValueBox.AccessibleName = "btnInvoke");
        var svc = NewService();
        var target = SessionFor(fx);
        var button = await svc.FindSingleElementAsync(target,
            new UiSelector { Query = "btnInvoke", ControlType = "Button" }, CancellationToken.None);
        Assert.AreEqual("btnInvoke", button?.AutomationId);
        var edit = await svc.FindSingleElementAsync(target,
            new UiSelector { Query = "btnInvoke", ControlType = "Edit" }, CancellationToken.None);
        Assert.AreEqual("txtValue", edit?.AutomationId,
            "An exact ID on an excluded type must not suppress a matching Name on the requested type.");
    }

    [TestMethod]
    public async Task Query_RootExcludesItselfAndSiblings_AndRequiresUniqueRoot()
    {
        using var fx = new UiaTestFixture();
        var svc = NewService();
        var target = SessionFor(fx);
        await ResolveAsync(svc, target, "lblInsideInvoke");
        var query = new UiSelector { Query = "Inside", Root = new UiSelector { Query = "pnlInsideInvoke" } };
        var matches = await svc.SearchAsync(target, query, 50, CancellationToken.None);
        Assert.HasCount(1, matches);
        Assert.AreEqual("lblInsideInvoke", matches[0].AutomationId);
        Assert.IsEmpty(await svc.SearchAsync(target, query with { Query = "pnlInsideInvoke" }, 50, CancellationToken.None));
        Assert.IsEmpty(await svc.SearchAsync(target, query with { Query = "txtValue" }, 50, CancellationToken.None));
        Assert.IsEmpty(await svc.SearchAsync(target,
            query with { Root = new UiSelector { Query = "missingRoot" } }, 50, CancellationToken.None));
        var root = await ResolveAsync(svc, target, "pnlInsideInvoke");
        var byRootSlug = await svc.SearchAsync(target,
            query with { Root = new UiSelector { Slug = root.Selector } }, 50, CancellationToken.None);
        Assert.HasCount(1, byRootSlug);
        Assert.AreEqual("lblInsideInvoke", byRootSlug[0].AutomationId);
        Assert.IsEmpty(await svc.SearchAsync(target, query with { Query = null, Slug = root.Selector }, 50, CancellationToken.None));
        fx.OnUiThread(() =>
        {
            fx.ValueBox.AccessibleName = "DuplicateRoot";
            fx.InvokeButton.AccessibleName = "DuplicateRoot";
        });
        await Assert.ThrowsAsync<UiAmbiguousSelectorException>(() => svc.SearchAsync(target,
            query with { Root = new UiSelector { Query = "DuplicateRoot" } }, 50, CancellationToken.None));
    }

    [TestMethod]
    public async Task Query_ReplacedRootSlugDoesNotBindReplacement_ButNamedRootResolvesAgain()
    {
        using var fx = new UiaTestFixture();
        var svc = NewService();
        var target = SessionFor(fx);
        var root = await ResolveAsync(svc, target, "pnlInsideInvoke");
        var query = new UiSelector
        {
            Query = "Inside",
            Root = new UiSelector { Slug = root.Selector },
            ControlType = "Text",
        };
        Assert.HasCount(1, await svc.SearchAsync(target, query, 50, CancellationToken.None));
        fx.OnUiThread(() =>
        {
            var parent = fx.InvokableMiddlePanel.Parent!;
            parent.Controls.Remove(fx.InvokableMiddlePanel);
            var replacement = new System.Windows.Forms.Panel
            {
                Name = "pnlInsideInvoke", Width = 200, Height = 50,
            };
            replacement.Controls.Add(new System.Windows.Forms.Label
            {
                Name = "lblInsideInvoke", Text = "Inside replacement",
            });
            parent.Controls.Add(replacement);
            fx.InvokableMiddlePanel.Dispose();
        });

        Assert.IsEmpty(await svc.SearchAsync(target, query, 50, CancellationToken.None));
        Assert.IsNull(await svc.FindSingleElementAsync(target, query, CancellationToken.None));
        var replaced = await svc.SearchAsync(target,
            query with { Root = new UiSelector { Query = "pnlInsideInvoke" } }, 50, CancellationToken.None);
        Assert.HasCount(1, replaced);
        Assert.AreEqual("Inside replacement", replaced[0].Name);
        await Assert.ThrowsAsync<InvalidOperationException>(() => svc.FindSingleElementAsync(target,
            new UiSelector { Slug = root.Selector }, CancellationToken.None));
    }

    [TestMethod]
    public async Task Query_DeepDescendantAndSlug_ReadSameDuplicateId()
    {
        using var fx = new UiaTestFixture();
        fx.OnUiThread(() =>
        {
            Control parent = fx.Form;
            // Windows limits nested HWNDs; 35 still exceeds both inspect and the old
            // manual query fallback's 25-level cap.
            for (var i = 0; i < 35; i++)
            {
                var panel = new Panel { Name = $"deep{i}", Width = 200, Height = 100 };
                parent.Controls.Add(panel);
                parent = panel;
            }
            parent.Controls.Add(new TextBox { Name = "txtValue", Text = "deep-value", Width = 100 });
        });
        var svc = NewService();
        var target = SessionFor(fx);
        var query = new UiSelector { Query = "txtValue", Root = new UiSelector { Query = "deep0" }, ControlType = "Edit" };
        var found = await svc.FindSingleElementAsync(target, query, CancellationToken.None);
        Assert.IsNotNull(found);
        Assert.AreEqual("deep-value", await svc.GetTextAsync(target, found, CancellationToken.None));
        var bySlug = await svc.SearchAsync(target, query with { Query = null, Slug = found.Selector }, 5, CancellationToken.None);
        Assert.HasCount(1, bySlug);
        Assert.AreEqual(found.Selector, bySlug[0].Selector);
    }

    [TestMethod]
    public async Task Query_PopupBoundaryAndExplicitWindow()
    {
        using var fx = new UiaTestFixture();
        Form popup = null!;
        fx.OnUiThread(() =>
        {
            popup = new NonActivatingTestForm { Name = "queryPopup", Text = "Query Popup" };
            popup.Controls.Add(new TextBox { Name = "popupValue", Text = "popup" });
            // A separate top-level UIA tree, not an owned Form embedded by the provider.
            popup.Show();
        });
        try
        {
            var svc = NewService();
            var target = SessionFor(fx, explicitWindow: false);
            var query = new UiSelector { Query = "popupValue", Root = new UiSelector { Query = "pnlInsideInvoke" }, ControlType = "Edit" };
            Assert.IsEmpty(await svc.SearchAsync(target, query, 10, CancellationToken.None));
            Assert.IsEmpty(await svc.SearchAsync(SessionFor(fx), query with { Root = null }, 10, CancellationToken.None));
            var matches = await svc.SearchAsync(target, query with { Root = new UiSelector { Query = "queryPopup" } }, 10, CancellationToken.None);
            Assert.HasCount(1, matches);
            Assert.AreEqual("popup", await svc.GetTextAsync(target, matches[0], CancellationToken.None));
        }
        finally { fx.OnUiThread(() => popup.Dispose()); }
    }

    [TestMethod]
    [DataRow(1, false)]
    [DataRow(3, true)]
    public async Task Query_RootExactIdInLaterWindowWinsOverEarlierSubstringMatches(int mainMatches, bool earlierPopup)
    {
        using var fx = new UiaTestFixture();
        Form popup = null!;
        Form? firstPopup = null;
        var windows = new List<(nint Hwnd, int Pid, string Title)>();
        fx.OnUiThread(() =>
        {
            for (var i = 0; i < mainMatches; i++)
            {
                fx.Form.Controls.Add(new Panel { Name = $"mainContainer{i}", AccessibleName = "ScopeRoot" });
            }
            windows.Add(((nint)fx.Hwnd, fx.ProcessId, fx.Title));
            if (earlierPopup)
            {
                firstPopup = new NonActivatingTestForm { Name = "earlierPopup", Text = "Earlier Popup" };
                for (var i = 0; i < 3; i++)
                {
                    firstPopup.Controls.Add(new Panel { Name = $"popupContainer{i}", AccessibleName = "ScopeRoot" });
                }
                firstPopup.Show();
                windows.Add((firstPopup.Handle, fx.ProcessId, firstPopup.Text));
            }
            popup = new NonActivatingTestForm { Name = "ScopeRoot", Text = "Exact Root Popup" };
            popup.Controls.Add(new TextBox { Name = "popupValue", Text = "exact-root-value" });
            popup.Show();
            windows.Add((popup.Handle, fx.ProcessId, popup.Text));
        });
        try
        {
            // Fix window order for the capped case; all elements still use live UIA providers.
            if (earlierPopup) { UiAutomationService.s_getAllAppWindows = (_, _) => windows; }
            var svc = NewService();
            var target = SessionFor(fx, explicitWindow: false);
            var selector = new UiSelector { Root = new() { Query = "ScopeRoot" }, ControlType = "Edit" };
            var matches = await svc.SearchAsync(target, selector, 1, CancellationToken.None);
            Assert.HasCount(1, matches);
            Assert.AreEqual("popupValue", matches[0].AutomationId);
            Assert.AreEqual((long)windows[^1].Hwnd, matches[0].WindowHandle);
            Assert.AreEqual("exact-root-value", await svc.GetTextAsync(target, matches[0], CancellationToken.None));
            if (mainMatches == 1)
            {
                Assert.IsEmpty(await svc.SearchAsync(SessionFor(fx), selector, 1, CancellationToken.None));
            }
            else
            {
                await Assert.ThrowsAsync<UiAmbiguousSelectorException>(() =>
                    svc.SearchAsync(SessionFor(fx), selector, 1, CancellationToken.None));
            }
        }
        finally
        {
            fx.OnUiThread(() =>
            {
                popup.Dispose();
                firstPopup?.Dispose();
            });
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Query_ExactRootsAcrossWindowsRemainAmbiguous(bool mainExact)
    {
        using var fx = new UiaTestFixture();
        Form popup = null!;
        Form? secondPopup = null;
        fx.OnUiThread(() =>
        {
            fx.Form.Controls.Add(new Panel { Name = mainExact ? "ScopeRoot" : "mainContainer", AccessibleName = "ScopeRoot" });
            popup = new NonActivatingTestForm { Name = "ScopeRoot", Text = "Exact Root Popup" };
            popup.Controls.Add(new TextBox { Name = "popupValue", Text = "popup" });
            popup.Show();
            if (!mainExact)
            {
                secondPopup = new NonActivatingTestForm { Name = "ScopeRoot", Text = "Second Exact Root Popup" };
                secondPopup.Show();
            }
        });
        try
        {
            var svc = NewService();
            await Assert.ThrowsAsync<UiAmbiguousSelectorException>(() => svc.SearchAsync(
                SessionFor(fx, explicitWindow: false),
                new UiSelector { Root = new() { Query = "ScopeRoot" }, ControlType = "Edit" },
                1, CancellationToken.None));
        }
        finally
        {
            fx.OnUiThread(() =>
            {
                popup.Dispose();
                secondPopup?.Dispose();
            });
        }
    }

    [TestMethod]
    public async Task Query_Performance_RealProviderBaselineAndPredicates()
    {
        using var fx = new UiaTestFixture();
        var svc = NewService();
        var target = SessionFor(fx);
        var value = await ResolveAsync(svc, target, "lblInsideInvoke");
        var cases = new (string Name, UiSelector Selector)[]
        {
            ("baseline", new() { Query = "lblInsideInvoke" }),
            ("type", new() { Query = "lblInsideInvoke", ControlType = "Text" }),
            ("class", new() { Query = "lblInsideInvoke", ClassName = value.ClassName }),
            ("root+type+class", new() { Query = "lblInsideInvoke", Root = new() { Query = "pnlInsideInvoke" }, ControlType = "Text", ClassName = value.ClassName }),
        };
        foreach (var (name, selector) in cases)
        {
            for (var i = 0; i < 3; i++) { await svc.SearchAsync(target, selector, 50, CancellationToken.None); }
            var times = new List<double>();
            for (var i = 0; i < 20; i++)
            {
                var sw = Stopwatch.StartNew();
                var results = await svc.SearchAsync(target, selector, 50, CancellationToken.None);
                sw.Stop();
                Assert.HasCount(1, results);
                times.Add(sw.Elapsed.TotalMilliseconds);
            }
            times.Sort();
            Console.WriteLine($"QUERY PERF {name}: n=20 warmup=3 median={times[10]:F3}ms p95={times[18]:F3}ms mean={times.Average():F3}ms");
        }
    }
}
