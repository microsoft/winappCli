// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Text;
using Microsoft.Extensions.Logging;
using WinApp.Cli.Tools;

namespace WinApp.Cli.Tests;

[TestClass]
public sealed class MakePriToolTests
{
    [TestMethod]
    public void ExecutableName_ReturnsMakePriExe()
    {
        Assert.AreEqual("makepri.exe", new MakePriTool().ExecutableName);
    }

    [TestMethod]
    public void OutputEncoding_IsUtf16Le()
    {
        Assert.AreEqual(Encoding.Unicode, new MakePriTool().OutputEncoding);
        Assert.IsNull(new GenericTool("signtool.exe").OutputEncoding);
    }

    [TestMethod]
    public void PrintErrorText_LogsStderrWhenPresent()
    {
        var logger = new CapturingLogger<MakePriTool>();

        new MakePriTool().PrintErrorText("stdout details", "makepri stderr failure", logger);

        Assert.AreEqual(1, logger.Entries.Count);
        Assert.IsTrue(logger.Has(LogLevel.Error, "makepri stderr failure"));
        Assert.IsFalse(logger.Entries.Any(e => e.Message.Contains("stdout details", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void PrintErrorText_FallsBackToBaseWhenStderrIsBlank()
    {
        var logger = new CapturingLogger<MakePriTool>();

        new MakePriTool().PrintErrorText("makepri stdout failure", " ", logger);

        Assert.IsTrue(logger.Entries.Count > 0, "Base Tool.PrintErrorText should surface stdout when makepri.exe produced no stderr.");
        Assert.IsTrue(logger.Entries.Any(e => e.Message.Contains("makepri stdout failure", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void FormatFailureMessage_ExtractsPriErrorCodeFromStderr()
    {
        var message = new MakePriTool().FormatFailureMessage(
            -2147009777,
            stdout: "Index Pass Completed.",
            stderr: "ERROR: PRI277: 0x80073b0f - Conflicting values for resource 'Resources/AppName'\r\n");

        Assert.AreEqual("makepri.exe execution failed with PRI277", message);
    }

    [TestMethod]
    public void FormatFailureMessage_PrefersErrorOverPrecedingWarning()
    {
        var message = new MakePriTool().FormatFailureMessage(
            -2147009777,
            stdout: "",
            stderr: "WARNING: PRI249: 0xdef00520 - Invalid qualifier\r\nERROR: PRI277: 0x80073b0f - Conflicting values");

        Assert.AreEqual("makepri.exe execution failed with PRI277", message);
    }

    [TestMethod]
    public void FormatFailureMessage_PrefersSpecificErrorOverGenericPri175()
    {
        var message = new MakePriTool().FormatFailureMessage(
            -2147009777,
            stdout: "",
            stderr: "ERROR: PRI175: 0x80073b0f - Processing Resources failed with error: Duplicate Entry.\r\n\r\nERROR: PRI277: 0x80073b0f - Conflicting values for resource 'Resources/AppName'");

        Assert.AreEqual("makepri.exe execution failed with PRI277", message);
    }

    [TestMethod]
    public void FormatFailureMessage_FallsBackToStdoutWhenStderrHasNoPriCode()
    {
        var message = new MakePriTool().FormatFailureMessage(
            -2147009777,
            stdout: "ERROR: PRI175: 0x80073b0f - Processing Resources failed",
            stderr: "");

        Assert.AreEqual("makepri.exe execution failed with PRI175", message);
    }

    [TestMethod]
    public void FormatFailureMessage_FallsBackToExitCodeWhenNoPriCodePresent()
    {
        var message = new MakePriTool().FormatFailureMessage(
            -2147009777,
            stdout: "unexpected output",
            stderr: "generic failure");

        Assert.AreEqual("makepri.exe execution failed with exit code -2147009777", message);
    }

    [TestMethod]
    public void FormatFailureMessage_IgnoresWarningOnlyPriCodes()
    {
        var message = new MakePriTool().FormatFailureMessage(
            -2147009777,
            stdout: "",
            stderr: "WARNING: PRI249: 0xdef00520 - Invalid qualifier");

        Assert.AreEqual("makepri.exe execution failed with exit code -2147009777", message);
    }
}

