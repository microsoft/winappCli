// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using WinApp.Cli.Helpers;

namespace WinApp.Cli.Tests;

[TestClass]
public class DesktopForegroundServiceTests
{
    [TestMethod]
    [DataRow(true, true, true, "request", DisplayName = "Accepted: no mouse input is sent")]
    [DataRow(false, true, true, "request,input,request,sleep,sleep", DisplayName = "Refused, then accepted: waits for the switch")]
    [DataRow(false, true, false, "request,input,request", DisplayName = "Refused twice: gives up without waiting")]
    [DataRow(false, false, true, "request", DisplayName = "Refused, retry not allowed: no mouse input is sent")]
    public void RequestWithRetry_SendsInputOnlyAfterARefusal(bool first, bool canRetry, bool second, string expected)
    {
        var calls = new List<string>();
        bool Request()
        {
            calls.Add("request");
            return calls.Count == 1 ? first : second;
        }

        var accepted = DesktopForegroundService.RequestWithRetry(
            Request,
            () => canRetry,
            () => calls.Add("input"),
            () => calls.Count(c => c == "sleep") == 2,
            _ => calls.Add("sleep"));

        Assert.AreEqual(first || (canRetry && second), accepted);
        Assert.AreEqual(expected, string.Join(',', calls));
    }

    [TestMethod]
    public void RequestWithRetry_StopsWaitingWhenTheForegroundNeverCatchesUp()
    {
        var requests = 0;
        var waited = 0;

        Assert.IsTrue(DesktopForegroundService.RequestWithRetry(
            () => ++requests == 2, () => true, () => { }, () => false, ms => waited += ms));

        Assert.AreEqual(300, waited);
    }
}
