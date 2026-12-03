// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using WinApp.Cli.ExecutionTargets.Abstractions;
using WinApp.Cli.ExecutionTargets.WindowsSandbox;

namespace WinApp.Cli.Tests;

/// <summary>
/// How winapp decides which Windows Sandbox client window is the one it manages.
/// </summary>
/// <remarks>
/// The rules matter because Windows routinely leaves earlier <c>WindowsSandboxRemoteSession</c>
/// processes behind, and the user may have opened a Sandbox of their own. Choosing wrongly moves a
/// stranger's window, or captures someone else's desktop and reports it as this
/// target's — both of which look exactly like success.
/// </remarks>
[TestClass]
public class WindowsSandboxWindowControllerTests
{
    private const int OurLauncher = 5100;
    private const int OtherLauncher = 5200;

    /// <summary>When winapp's own <c>wsb connect</c> started.</summary>
    private const long LauncherStartTicks = 1_000_000;

    /// <summary>When a client winapp's launcher created started: after it, as a child must.</summary>
    private const long ClientStartTicks = LauncherStartTicks + 10_000;

    /// <summary>
    /// A client stranded on no monitor (for example, parked off-screen by winapp 0.7.0) is brought
    /// back to the middle of the nearest work area, or to its top-left corner when it is larger.
    /// </summary>
    [TestMethod]
    [DataRow(0, 0, 1920, 1040, 1474, 982, 223, 29, DisplayName = "fits: centred")]
    [DataRow(-1920, 0, 0, 1040, 800, 600, -1360, 220, DisplayName = "monitor left of primary")]
    [DataRow(0, 40, 1280, 760, 1474, 982, 0, 40, DisplayName = "larger than the work area: top-left")]
    public void CenterInWorkArea_PlacesTheClientInsideTheWorkArea(
        int left, int top, int right, int bottom, int width, int height, int expectedX, int expectedY)
    {
        Assert.AreEqual(
            (expectedX, expectedY),
            WindowsSandboxWindowController.CenterInWorkArea(left, top, right, bottom, width, height));
    }

    [TestMethod]
    public void SelectOwnedClient_TakesTheClientTheLauncherCreated()
    {
        var (client, ambiguous) = WindowsSandboxWindowController.SelectOwnedClient(
            Ownership(),
            [
                Candidate(11, 100, OtherLauncher),
                Candidate(12, 200, OurLauncher),
            ]);

        Assert.IsFalse(ambiguous);
        Assert.IsNotNull(client);
        Assert.AreEqual((nint)200, client.Handle);
        Assert.AreEqual(12, client.ProcessId);
    }

    [TestMethod]
    public void SelectOwnedClient_IgnoresHandlelessProcesses()
    {
        var (client, ambiguous) = WindowsSandboxWindowController.SelectOwnedClient(
            Ownership(),
            [Candidate(12, nint.Zero, OurLauncher)]);

        Assert.IsNull(client, "A process with no window yet is not something that can be parked.");
        Assert.IsFalse(ambiguous);
    }

    [TestMethod]
    public void SelectOwnedClient_IgnoresClientsWhoseParentWindowsWouldNotReport()
    {
        var (client, ambiguous) = WindowsSandboxWindowController.SelectOwnedClient(
            Ownership(),
            [Candidate(12, 200, parentProcessId: null)]);

        Assert.IsNull(client, "No parentage is no proof, and a guess is what this class exists to avoid.");
        Assert.IsFalse(ambiguous);
    }

    /// <summary>
    /// The case a timing rule gets wrong: another caller's client is the only one on the desktop,
    /// so "the new window that appeared" and "my window" are the same window to anything counting
    /// windows instead of reading parentage.
    /// </summary>
    [TestMethod]
    public void SelectOwnedClient_NeverTakesAnotherLaunchersOnlyClient()
    {
        var (client, ambiguous) = WindowsSandboxWindowController.SelectOwnedClient(
            Ownership(),
            [Candidate(12, 200, OtherLauncher)]);

        Assert.IsNull(client);
        Assert.IsFalse(ambiguous, "Someone else's window is not an ambiguity, it is simply not a candidate.");
    }

    [TestMethod]
    public void SelectOwnedClient_RefusesToGuessBetweenTwoClientsOfOneLauncher()
    {
        var (client, ambiguous) = WindowsSandboxWindowController.SelectOwnedClient(
            Ownership(),
            [
                Candidate(12, 200, OurLauncher),
                Candidate(13, 300, OurLauncher),
            ]);

        Assert.IsNull(client);
        Assert.IsTrue(ambiguous);
    }

    /// <summary>
    /// The trap a bare parent ID walks into. Windows stamps a client's parent ID once, when the
    /// client is created, and never revises it: the client outlives its launcher, that launcher's
    /// process ID is eventually handed to something else, and one day that something else is
    /// winapp's own <c>wsb connect</c>. From then on a window that has been sitting on the user's
    /// desktop for an hour claims, truthfully as far as Windows is concerned, to be winapp's child.
    /// It cannot be: it is older than the launcher it names.
    /// </summary>
    [TestMethod]
    public void SelectOwnedClient_IgnoresAClientOlderThanTheLauncherItNames()
    {
        var (client, ambiguous) = WindowsSandboxWindowController.SelectOwnedClient(
            Ownership(),
            [Candidate(12, 200, OurLauncher, startTicksUtc: LauncherStartTicks - 1)]);

        Assert.IsNull(client, "A child cannot predate the parent that created it.");
        Assert.IsFalse(ambiguous, "A stale parent ID is not an ambiguity, it is a non-match.");
    }

    /// <summary>
    /// Windows records process creation coarsely enough that a client started immediately can share
    /// its launcher's timestamp, so the test is "not older", not "strictly newer" — otherwise the
    /// rule would reject the very windows it exists to identify.
    /// </summary>
    [TestMethod]
    public void SelectOwnedClient_TakesAClientThatStartedInTheSameTickAsItsLauncher()
    {
        var (client, ambiguous) = WindowsSandboxWindowController.SelectOwnedClient(
            Ownership(),
            [Candidate(12, 200, OurLauncher, startTicksUtc: LauncherStartTicks)]);

        Assert.IsNotNull(client);
        Assert.AreEqual((nint)200, client.Handle);
        Assert.IsFalse(ambiguous);
    }

    [TestMethod]
    public void SelectOwnedClient_IgnoresClientsWhoseStartTimeWindowsWouldNotReport()
    {
        var (client, ambiguous) = WindowsSandboxWindowController.SelectOwnedClient(
            Ownership(),
            [Candidate(12, 200, OurLauncher, startTicksUtc: 0)]);

        Assert.IsNull(client, "An age that cannot be read cannot rule out a recycled parent ID.");
        Assert.IsFalse(ambiguous);
    }

    /// <summary>
    /// When winapp opens a new Sandbox it launches the client itself, so the launcher is the window's
    /// own process, identified by its ID and exact start time rather than by a parent.
    /// </summary>
    [TestMethod]
    public void SelectOwnedClient_TakesTheClientWinappLaunchedDirectly()
    {
        var (client, ambiguous) = WindowsSandboxWindowController.SelectOwnedClient(
            Ownership(),
            [
                Candidate(OtherLauncher, 100, parentProcessId: 1),
                Candidate(OurLauncher, 200, parentProcessId: 1, startTicksUtc: LauncherStartTicks),
            ]);

        Assert.IsFalse(ambiguous);
        Assert.IsNotNull(client);
        Assert.AreEqual((nint)200, client.Handle);
        Assert.AreEqual(OurLauncher, client.ProcessId);
    }

    /// <summary>
    /// A process ID is a reusable number. A window whose process now has winapp's launcher ID but
    /// started at a different moment is some other process that inherited the number.
    /// </summary>
    [TestMethod]
    public void SelectOwnedClient_IgnoresAWindowWhoseProcessOnlySharesTheLaunchersId()
    {
        var (client, ambiguous) = WindowsSandboxWindowController.SelectOwnedClient(
            Ownership(),
            [Candidate(OurLauncher, 200, parentProcessId: 1, startTicksUtc: LauncherStartTicks - 1)]);

        Assert.IsNull(client);
        Assert.IsFalse(ambiguous);
    }

    [TestMethod]
    public void ResolveClient_PrefersTheRecordedWindowWhileItIsStillOpen()
    {
        var recorded = Client(13, 300);

        var resolved = WindowsSandboxWindowController.ResolveClient(
            recorded,
            [Client(12, 200), recorded]);

        Assert.AreEqual(recorded, resolved);
    }

    [TestMethod]
    public void ResolveClient_IgnoresARecordedWindowThatIsNoLongerOpen()
    {
        // Windows recycles both handles and process IDs, so the recorded window is only the same
        // window while its start time matches too.
        var resolved = WindowsSandboxWindowController.ResolveClient(
            Client(13, 300, startTicksUtc: 1000),
            [Client(13, 300, startTicksUtc: 5000)]);

        Assert.AreEqual(5000, resolved.StartTicksUtc);
    }

    [TestMethod]
    public void ResolveClient_AdoptsTheOnlyOpenWindowWhenNothingWasRecorded()
    {
        var resolved = WindowsSandboxWindowController.ResolveClient(remembered: null, [Client(13, 300)]);

        Assert.AreEqual((nint)300, resolved.Handle);
    }

    [TestMethod]
    public void ResolveClient_FailsWhenNoClientWindowIsOpen()
    {
        var ex = Assert.ThrowsExactly<ExecutionTargetException>(
            () => WindowsSandboxWindowController.ResolveClient(remembered: null, []));

        Assert.AreEqual(ExecutionTargetErrorCodes.NoInteractiveSession, ex.Error.Code);
        // A winapp retry reopens the window on the user's desktop even when an agent tool runs
        // winapp on a hidden one; no extra command, and no file written to reach that state.
        Assert.AreEqual(SandboxWindowRecovery.UserAction, ex.Error.UserAction);
        Assert.IsNull(ex.Error.NextCommand);
    }

    [TestMethod]
    public void HasUsableClient_CountsSessionsAndConnectingWindowsButNotDeadOnes()
    {
        var session = Candidate(13, 300, OurLauncher);
        var connecting = Candidate(14, 400, OurLauncher) with { Surface = SandboxClientSurface.Unknown };
        var dead = Candidate(12, 200, OtherLauncher) with { Surface = SandboxClientSurface.TerminalError };

        Assert.IsTrue(new WindowsSandboxWindowController(() => [dead, session]).HasUsableClient());

        // Counting a window that is still connecting keeps a second command from opening another,
        // which would take the session away from the first.
        Assert.IsTrue(new WindowsSandboxWindowController(() => [connecting]).HasUsableClient());
        Assert.IsFalse(new WindowsSandboxWindowController(() => [dead]).HasUsableClient());
        Assert.IsFalse(new WindowsSandboxWindowController(() => []).HasUsableClient());
    }

    [TestMethod]
    public void HasUsableClient_RereadsAWindowTheFirstReadCouldNotClassify()
    {
        // The first UI Automation call in a process can run out of time and read a dead window as
        // unknown. A second, warm read tells the user's dead window from one still connecting.
        var dead = Candidate(12, 200, OtherLauncher) with { Surface = SandboxClientSurface.TerminalError };
        var reads = 0;
        var controller = new WindowsSandboxWindowController(() =>
            reads++ == 0 ? [dead with { Surface = SandboxClientSurface.Unknown }] : [dead]);

        Assert.IsFalse(controller.HasUsableClient());
        Assert.AreEqual(2, reads);
    }

    [TestMethod]
    public void ResolveClient_FailsWhenSeveralWindowsAreOpenAndNoneWasRecorded()
    {
        var ex = Assert.ThrowsExactly<ExecutionTargetException>(
            () => WindowsSandboxWindowController.ResolveClient(
                remembered: null,
                [Client(12, 200), Client(13, 300)]));

        Assert.AreEqual(ExecutionTargetErrorCodes.TargetAmbiguous, ex.Error.Code);
        Assert.IsNotNull(ex.Error.Context);
        Assert.AreEqual("12,13", ex.Error.Context["clientProcessIds"]);
    }

    [TestMethod]
    public void ResolveClient_FailsWhenTheRecordedWindowIsGoneAndOthersRemain()
    {
        var ex = Assert.ThrowsExactly<ExecutionTargetException>(
            () => WindowsSandboxWindowController.ResolveClient(
                Client(11, 100),
                [Client(12, 200), Client(13, 300)]));

        Assert.AreEqual(ExecutionTargetErrorCodes.TargetAmbiguous, ex.Error.Code);
    }

    [TestMethod]
    public void InspectClient_Minimized_ReadsStateWithoutMovingTheWindow()
    {
        var parked = 0;
        var controller = new WindowsSandboxWindowController(
            () => [Candidate(12, 200, OurLauncher)],
            (_, _) => parked++,
            _ => true,
            () => Snapshot(900).ForegroundWindow);

        var status = controller.InspectClient(Client(12, 200, ClientStartTicks));

        Assert.IsTrue(status.IsMinimized);
        Assert.AreEqual(0, parked, "Read-only inspection must not restore or reposition the client.");
    }

    [TestMethod]
    public void InspectClient_ErrorAlongsideSession_DoesNotCauseAmbiguityOrMoveWindows()
    {
        var error = Candidate(12, 200, OtherLauncher) with { Surface = SandboxClientSurface.TerminalError };
        var session = Candidate(13, 300, OurLauncher);
        var moves = 0;
        var controller = new WindowsSandboxWindowController(
            () => [error, session], (_, _) => moves++, _ => false);

        Assert.AreEqual(session.Window, controller.InspectClient(null).Window);
        Assert.AreEqual(0, moves);
    }

    [TestMethod]
    public void InspectClient_RememberedErrorOnly_FailsInsteadOfClaimingRenderedDesktop()
    {
        var error = Candidate(12, 200, OurLauncher) with { Surface = SandboxClientSurface.TerminalError };
        var controller = new WindowsSandboxWindowController(() => [error], isIconic: _ => false);

        var failure = Assert.ThrowsExactly<ExecutionTargetException>(
            () => controller.InspectClient(error.Window));
        Assert.AreEqual(ExecutionTargetErrorCodes.NoInteractiveSession, failure.Error.Code);
    }

    [TestMethod]
    public void InspectClient_UnknownAlongsideSession_StillFailsAmbiguous()
    {
        var unknown = Candidate(12, 200, OtherLauncher) with { Surface = SandboxClientSurface.Unknown };
        var controller = new WindowsSandboxWindowController(
            () => [unknown, Candidate(13, 300, OurLauncher)], isIconic: _ => false);

        var failure = Assert.ThrowsExactly<ExecutionTargetException>(() => controller.InspectClient(null));
        Assert.AreEqual(ExecutionTargetErrorCodes.TargetAmbiguous, failure.Error.Code);
    }

    [TestMethod]
    public void InspectClient_RememberedSessionAlongsideUnknown_StillFailsAmbiguous()
    {
        var session = Candidate(13, 300, OurLauncher);
        var unknown = Candidate(12, 200, OtherLauncher) with { Surface = SandboxClientSurface.Unknown };
        var controller = new WindowsSandboxWindowController(
            () => [session, unknown], isIconic: _ => false);

        var failure = Assert.ThrowsExactly<ExecutionTargetException>(
            () => controller.InspectClient(session.Window));
        Assert.AreEqual(ExecutionTargetErrorCodes.TargetAmbiguous, failure.Error.Code);
    }

    [TestMethod]
    public void EnsureClientReady_RememberedSessionAlongsideUnknown_DoesNotMoveWindows()
    {
        var session = Candidate(13, 300, OurLauncher);
        var unknown = Candidate(12, 200, OtherLauncher) with { Surface = SandboxClientSurface.Unknown };
        var moves = 0;
        var controller = new WindowsSandboxWindowController(
            () => [session, unknown], (_, _) => moves++, _ => true,
            () => Snapshot(900).ForegroundWindow);

        var failure = Assert.ThrowsExactly<ExecutionTargetException>(
            () => controller.EnsureClientReady(session.Window, TargetDesktopUse.RealInput));
        Assert.AreEqual(ExecutionTargetErrorCodes.TargetAmbiguous, failure.Error.Code);
        Assert.AreEqual(0, moves);
    }

    [TestMethod]
    public void InspectClient_TwoVerifiedSessions_PreservesRememberedPreference()
    {
        var remembered = Candidate(13, 300, OurLauncher);
        var controller = new WindowsSandboxWindowController(
            () => [Candidate(12, 200, OtherLauncher), remembered], isIconic: _ => false);

        Assert.AreEqual(remembered.Window, controller.InspectClient(remembered.Window).Window);
    }

    [TestMethod]
    public void InspectClient_UnknownRememberedClient_DoesNotClaimReadiness()
    {
        var unknown = Candidate(12, 200, OurLauncher) with { Surface = SandboxClientSurface.Unknown };
        var controller = new WindowsSandboxWindowController(() => [unknown], isIconic: _ => false);

        var failure = Assert.ThrowsExactly<ExecutionTargetException>(
            () => controller.InspectClient(unknown.Window));
        Assert.AreEqual(ExecutionTargetErrorCodes.NoInteractiveSession, failure.Error.Code);
    }

    [TestMethod]
    public void InspectClient_RememberedTerminalError_DoesNotOverrideWorkingSession()
    {
        var error = Candidate(12, 200, OurLauncher) with { Surface = SandboxClientSurface.TerminalError };
        var session = Candidate(13, 300, OtherLauncher);
        var controller = new WindowsSandboxWindowController(() => [error, session], isIconic: _ => false);

        Assert.AreEqual(session.Window, controller.InspectClient(error.Window).Window);
    }

    [TestMethod]
    public void SelectOwnedClient_ErrorOrUnknown_IsNeverParkedAsConnected()
    {
        foreach (var surface in new[] { SandboxClientSurface.TerminalError, SandboxClientSurface.Unknown })
        {
            var candidate = Candidate(12, 200, OurLauncher) with { Surface = surface };
            var (client, ambiguous) = WindowsSandboxWindowController.SelectOwnedClient(Ownership(), [candidate]);
            Assert.IsNull(client);
            Assert.IsFalse(ambiguous);
        }
    }

    [TestMethod]
    public void SelectOwnedClient_TerminalErrorDoesNotDisplaceItsLaunchersSession()
    {
        var error = Candidate(12, 200, OurLauncher) with { Surface = SandboxClientSurface.TerminalError };
        var session = Candidate(13, 300, OurLauncher);
        var (client, ambiguous) = WindowsSandboxWindowController.SelectOwnedClient(Ownership(), [error, session]);

        Assert.AreEqual(session.Window, client);
        Assert.IsFalse(ambiguous);
    }

    [TestMethod]
    public void RevalidateCandidate_VanishedWindow_DoesNotCauseFalseAmbiguity()
    {
        var original = Candidate(12, 200, OtherLauncher);
        var session = Candidate(13, 300, OurLauncher);
        var afterProbe = WindowsSandboxWindowController.RevalidateCandidate(original, current: null);
        Assert.IsNull(afterProbe, "A vanished window is not an unknown live viewer.");
        var controller = new WindowsSandboxWindowController(
            () => afterProbe is null ? [session] : [afterProbe, session], isIconic: _ => false);
        Assert.AreEqual(session.Window, controller.InspectClient(null).Window);
    }

    [TestMethod]
    [DataRow(400, ClientStartTicks)]
    [DataRow(200, ClientStartTicks + 1)]
    public void RevalidateCandidate_ReplacedWindow_KeepsFreshUnknownIdentity(int handle, long startTicks)
    {
        var original = Candidate(12, 200, OurLauncher) with { Surface = SandboxClientSurface.TerminalError };
        var replacement = Client(12, handle, startTicks);
        var afterProbe = WindowsSandboxWindowController.RevalidateCandidate(original, replacement);
        Assert.IsNotNull(afterProbe);
        Assert.AreEqual(replacement, afterProbe.Window);
        Assert.AreEqual(SandboxClientSurface.Unknown, afterProbe.Surface);
        Assert.IsNull(afterProbe.ParentProcessId, "Replacement identity must not inherit launcher proof.");
        var controller = new WindowsSandboxWindowController(
            () => [afterProbe, Candidate(13, 300, OtherLauncher)], isIconic: _ => false);
        var failure = Assert.ThrowsExactly<ExecutionTargetException>(() => controller.InspectClient(null));
        Assert.AreEqual(ExecutionTargetErrorCodes.TargetAmbiguous, failure.Error.Code);
    }

    [TestMethod]
    public void RevalidateCandidate_UnchangedUnknown_RemainsConservative()
    {
        var original = Candidate(12, 200, OurLauncher) with { Surface = SandboxClientSurface.Unknown };
        Assert.AreEqual(original, WindowsSandboxWindowController.RevalidateCandidate(original, original.Window));
    }

    [TestMethod]
    public void RevalidateCandidate_ZeroHandle_IsNotALiveCandidate()
    {
        var original = Candidate(12, 200, OurLauncher);
        Assert.IsNull(WindowsSandboxWindowController.RevalidateCandidate(
            original, original.Window with { Handle = 0 }));
    }

    [TestMethod]
    public void EnsureClientReady_ClientBecomesErrorDuringRestore_FailsCapture()
    {
        var restored = false;
        var session = Candidate(12, 200, OurLauncher);
        var controller = new WindowsSandboxWindowController(
            () => [session with { Surface = restored ? SandboxClientSurface.TerminalError : SandboxClientSurface.Session }],
            (_, _) => restored = true,
            _ => !restored,
            () => Snapshot(900).ForegroundWindow);

        var failure = Assert.ThrowsExactly<ExecutionTargetException>(() =>
            controller.EnsureClientReady(session.Window, TargetDesktopUse.PixelCapture));
        Assert.AreEqual(ExecutionTargetErrorCodes.ArtifactFailed, failure.Error.Code);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void EnsureClientReady_UnknownAppearsDuringRestore_FailsReadiness(bool realInput)
    {
        var restored = false;
        var session = Candidate(12, 200, OurLauncher);
        var unknown = Candidate(13, 300, OtherLauncher) with { Surface = SandboxClientSurface.Unknown };
        var controller = new WindowsSandboxWindowController(
            () => restored ? [session, unknown] : [session],
            (_, _) => restored = true,
            _ => !restored,
            () => Snapshot(900).ForegroundWindow);

        var failure = Assert.ThrowsExactly<ExecutionTargetException>(
            () => controller.EnsureClientReady(session.Window,
                realInput ? TargetDesktopUse.RealInput : TargetDesktopUse.PixelCapture));
        Assert.AreEqual(ExecutionTargetErrorCodes.TargetAmbiguous, failure.Error.Code);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void EnsureClientReady_KnownViewerAppearsDuringRestore_PreservesOwnedSession(
        bool terminalError)
    {
        var restored = false;
        var session = Candidate(12, 200, OurLauncher);
        var other = Candidate(13, 300, OtherLauncher) with
        {
            Surface = terminalError ? SandboxClientSurface.TerminalError : SandboxClientSurface.Session,
        };
        var controller = new WindowsSandboxWindowController(
            () => restored ? [session, other] : [session],
            (_, _) => restored = true,
            _ => !restored,
            () => Snapshot(900).ForegroundWindow);

        var status = controller.EnsureClientReady(session.Window, TargetDesktopUse.RealInput);
        Assert.AreEqual(session.Window, status.Window);
        Assert.IsFalse(status.IsMinimized);
    }

    [TestMethod]
    public void EnsureClientReady_Minimized_RestoresWithoutChangingForeground()
    {
        var minimized = true;
        var foreground = Snapshot(900).ForegroundWindow;
        var controller = new WindowsSandboxWindowController(
            () => [Candidate(12, 200, OurLauncher)],
            (_, _) => minimized = false,
            _ => minimized,
            () => foreground);

        var status = controller.EnsureClientReady(
            Client(12, 200, ClientStartTicks),
            TargetDesktopUse.RealInput);

        Assert.IsFalse(status.IsMinimized);
        Assert.AreEqual(Snapshot(900).ForegroundWindow, foreground);
    }

    /// <summary>
    /// The minimized client is restored even though it cannot be verified while minimized.
    /// </summary>
    /// <remarks>
    /// Reproduced live: a real minimized client's remote-desktop renderer is not in the UI tree, so
    /// it reads as unverifiable. Verifying before restoring made <c>winapp ui hover --on sandbox</c>
    /// fail with "its remote desktop could not be verified" and leave the window minimized.
    /// </remarks>
    [TestMethod]
    public void EnsureClientReady_MinimizedClient_IsRestoredBeforeItIsVerified()
    {
        var minimized = true;
        var parked = 0;
        var foreground = Snapshot(900).ForegroundWindow;
        var controller = new WindowsSandboxWindowController(
            () => [Candidate(12, 200, OurLauncher) with
            {
                Surface = minimized ? SandboxClientSurface.Unknown : SandboxClientSurface.Session,
            }],
            (_, _) =>
            {
                parked++;
                minimized = false;
            },
            _ => minimized,
            () => foreground);

        var status = controller.EnsureClientReady(
            Client(12, 200, ClientStartTicks),
            TargetDesktopUse.RealInput);

        Assert.IsFalse(status.IsMinimized);
        Assert.AreEqual(1, parked);
    }

    /// <summary>
    /// The only open client is restored even when winapp did not record opening it, so a window
    /// opened by an earlier winapp, or by the user, works the same way.
    /// </summary>
    [TestMethod]
    public void EnsureClientReady_MinimizedClientWinappDidNotRecord_IsRestored()
    {
        var minimized = true;
        var parked = 0;
        var controller = new WindowsSandboxWindowController(
            () => [Candidate(12, 200, OtherLauncher) with
            {
                Surface = minimized ? SandboxClientSurface.Unknown : SandboxClientSurface.Session,
            }],
            (_, _) =>
            {
                parked++;
                minimized = false;
            },
            _ => minimized,
            () => Snapshot(900).ForegroundWindow);

        var status = controller.EnsureClientReady(remembered: null, TargetDesktopUse.PixelCapture);

        Assert.IsFalse(status.IsMinimized);
        Assert.AreEqual(1, parked);
    }

    /// <summary>
    /// Nothing is moved while another window that cannot be verified makes the target unclear.
    /// </summary>
    [TestMethod]
    public void EnsureClientReady_MinimizedClientBesideAnUnverifiedWindow_IsNotMoved()
    {
        var parked = 0;
        var controller = new WindowsSandboxWindowController(
            () =>
            [
                Candidate(12, 200, OurLauncher),
                Candidate(13, 300, OtherLauncher) with { Surface = SandboxClientSurface.Unknown },
            ],
            (_, _) => parked++,
            _ => true,
            () => Snapshot(900).ForegroundWindow);

        Assert.ThrowsExactly<ExecutionTargetException>(() =>
            controller.EnsureClientReady(remembered: null, TargetDesktopUse.RealInput));
        Assert.AreEqual(0, parked);
    }

    /// <summary>A client on no monitor, as winapp 0.7.0 left it, is brought back on screen.</summary>
    [TestMethod]
    public void EnsureClientReady_ClientOnNoMonitor_IsBroughtBack()    {
        var onScreen = false;
        var controller = new WindowsSandboxWindowController(
            () => [Candidate(12, 200, OurLauncher)],
            (_, _) => onScreen = true,
            _ => false,
            () => Snapshot(900).ForegroundWindow,
            _ => onScreen);

        controller.EnsureClientReady(Client(12, 200, ClientStartTicks), TargetDesktopUse.RealInput);

        Assert.IsTrue(onScreen);
    }

    [TestMethod]
    public void EnsureClientReady_RestoreRefused_FailsInsteadOfClaimingInputReadiness()
    {
        var controller = new WindowsSandboxWindowController(
            () => [Candidate(12, 200, OurLauncher)],
            (_, _) => { },
            _ => true,
            () => Snapshot(900).ForegroundWindow);

        var failure = Assert.ThrowsExactly<ExecutionTargetException>(() =>
            controller.EnsureClientReady(
                Client(12, 200, ClientStartTicks),
                TargetDesktopUse.RealInput));

        Assert.AreEqual(ExecutionTargetErrorCodes.InputNotReady, failure.Error.Code);
    }

    [TestMethod]
    public void EnsureClientReady_WindowReplacedDuringRestore_FailsCapture()
    {
        var replaced = false;
        var controller = new WindowsSandboxWindowController(
            () => replaced
                ? [Candidate(12, 200, OurLauncher, ClientStartTicks + 1)]
                : [Candidate(12, 200, OurLauncher)],
            (_, _) => replaced = true,
            _ => !replaced,
            () => Snapshot(900).ForegroundWindow);

        var failure = Assert.ThrowsExactly<ExecutionTargetException>(() =>
            controller.EnsureClientReady(
                Client(12, 200, ClientStartTicks),
                TargetDesktopUse.PixelCapture));

        Assert.AreEqual(ExecutionTargetErrorCodes.ArtifactFailed, failure.Error.Code);
        Assert.AreEqual("False", failure.Error.Context!["restored"]);
    }

    [TestMethod]
    public void EnsureClientReady_ForegroundChangedDuringRestore_FailsClosed()
    {
        var minimized = true;
        var foreground = Snapshot(900).ForegroundWindow;
        var controller = new WindowsSandboxWindowController(
            () => [Candidate(12, 200, OurLauncher)],
            (_, _) =>
            {
                minimized = false;
                foreground = Snapshot(200).ForegroundWindow;
            },
            _ => minimized,
            () => foreground);

        var failure = Assert.ThrowsExactly<ExecutionTargetException>(() =>
            controller.EnsureClientReady(
                Client(12, 200, ClientStartTicks),
                TargetDesktopUse.RealInput));

        Assert.AreEqual("False", failure.Error.Context!["foregroundPreserved"]);
    }

    // ---- claiming the window a connect created ---------------------------------------

    [TestMethod]
    public async Task PlaceConnectedClient_ParksTheClientItsOwnLauncherCreated()
    {
        var scripted = new ScriptedDesktop([]);
        scripted.Add([Candidate(12, 200, OurLauncher)]);
        var controller = scripted.CreateController();

        var placed = await controller.PlaceConnectedClientAsync(
            Snapshot(), Attempt(), TestContext.CancellationToken);

        Assert.IsNotNull(placed);
        Assert.AreEqual((nint)200, placed.Handle);
        Assert.AreSequenceEqual(new nint[] { 200 }, scripted.Parked);
    }

    [TestMethod]
    public async Task ObserveConnect_StartsExactOwnerPlacementBeforeConnectReturns()
    {
        var scripted = new ScriptedDesktop([Candidate(12, 200, OurLauncher)]);
        var controller = scripted.CreateController();
        var snapshot = Snapshot();

        var attempt = Attempt();
        controller.ObserveConnect(snapshot, attempt, TestContext.CancellationToken);

        Assert.IsNotNull(attempt.Placement);
        var placed = await attempt.Placement;
        Assert.AreEqual((nint)200, placed!.Handle);
        Assert.AreSequenceEqual(new nint[] { 200 }, scripted.Parked);
    }

    /// <summary>
    /// Two <c>wsb connect</c> calls milliseconds apart. The other caller's client is the one that
    /// appears first and, for several polls, the only window on the desktop. Anything that claims
    /// "the new window" — with or without a settling delay — parks and persists a stranger's client
    /// here; parentage does not, because it never considered that window a candidate.
    /// </summary>
    [TestMethod]
    public async Task PlaceConnectedClient_AnotherConnectsClientArrivesFirstAndAlone_IsNeverClaimed()
    {
        var scripted = new ScriptedDesktop([]);
        scripted.Add([Candidate(12, 200, OtherLauncher)]);
        scripted.Add([Candidate(12, 200, OtherLauncher)]);
        scripted.Add([Candidate(12, 200, OtherLauncher)]);
        scripted.Add([Candidate(12, 200, OtherLauncher), Candidate(13, 300, OurLauncher)]);
        var controller = scripted.CreateController();

        var placed = await controller.PlaceConnectedClientAsync(
            Snapshot(), Attempt(), TestContext.CancellationToken);

        Assert.IsNotNull(placed, "winapp's own client did arrive, and parentage identifies it.");
        Assert.AreEqual((nint)300, placed.Handle);
        Assert.AreSequenceEqual(
            new nint[] { 300 },
            scripted.Parked,
            "Another caller's window must never be moved.");
    }

    /// <summary>
    /// The same race, except winapp's own connect never produces a window. Waiting longer cannot
    /// make the stranger's client winapp's, so the run ends having claimed nothing.
    /// </summary>
    [TestMethod]
    public async Task PlaceConnectedClient_OnlyAnotherLaunchersClientEverAppears_ClaimsNothing()
    {
        var scripted = new ScriptedDesktop([Candidate(12, 200, OtherLauncher)]);
        var controller = scripted.CreateController();

        var placed = await controller.PlaceConnectedClientAsync(
            Snapshot(), Attempt(), TestContext.CancellationToken);

        Assert.IsNull(placed);
        Assert.AreEqual(0, scripted.Parked.Count);
    }

    [TestMethod]
    public async Task PlaceConnectedClient_LauncherCouldNotBeIdentified_ClaimsNothingWithoutLooking()
    {
        var scripted = new ScriptedDesktop([Candidate(12, 200, OurLauncher)]);
        var controller = scripted.CreateController();

        var placed = await controller.PlaceConnectedClientAsync(
            Snapshot(), SandboxConnectAttempt.Unidentified, TestContext.CancellationToken);

        Assert.IsNull(placed, "With no launcher there is no evidence, and winapp does not guess.");
        Assert.AreEqual(0, scripted.Parked.Count);
        Assert.AreEqual(0, scripted.Looks);
    }

    [TestMethod]
    public async Task PlaceConnectedClient_OneLauncherSomehowOwnsTwoWindows_ClaimsNothingImmediately()
    {
        var scripted = new ScriptedDesktop(
            [Candidate(12, 200, OurLauncher), Candidate(13, 300, OurLauncher)]);
        var controller = scripted.CreateController();

        Assert.IsNull(await controller.PlaceConnectedClientAsync(
            Snapshot(), Attempt(), TestContext.CancellationToken));
        Assert.AreEqual(0, scripted.Parked.Count);
        Assert.AreEqual(1, scripted.Looks, "The evidence is already lost, so there is nothing to wait for.");
    }

    /// <summary>
    /// The recycled-parent-ID case as it reaches the desktop: a Sandbox window the user opened long
    /// ago is sitting there when winapp connects, and Windows reports its parent as the very process
    /// ID winapp's launcher now has. Nothing about it may be touched.
    /// </summary>
    [TestMethod]
    public async Task PlaceConnectedClient_PreExistingClientWithARecycledParentId_IsNeverClaimed()
    {
        var scripted = new ScriptedDesktop(
            [Candidate(12, 200, OurLauncher, startTicksUtc: LauncherStartTicks - 60_000_000)]);
        var controller = scripted.CreateController();

        var placed = await controller.PlaceConnectedClientAsync(
            Snapshot(), Attempt(), TestContext.CancellationToken);

        Assert.IsNull(placed, "An older window cannot be the one this connect just created.");
        Assert.AreEqual(0, scripted.Parked.Count, "The user's own Sandbox window must not be moved.");
    }

    /// <summary>
    /// The same stale window, with winapp's real client arriving a few polls later. The stale one is
    /// never claimed even while it is the only window on the desktop, and the genuine one still is.
    /// </summary>
    [TestMethod]
    public async Task PlaceConnectedClient_StaleParentIdWindowIsSkippedAndTheRealClientIsStillFound()
    {
        var stale = Candidate(12, 200, OurLauncher, startTicksUtc: LauncherStartTicks - 60_000_000);
        var scripted = new ScriptedDesktop([stale]);
        scripted.Add([stale]);
        scripted.Add([stale, Candidate(13, 300, OurLauncher)]);
        var controller = scripted.CreateController();

        var placed = await controller.PlaceConnectedClientAsync(
            Snapshot(), Attempt(), TestContext.CancellationToken);

        Assert.IsNotNull(placed);
        Assert.AreEqual((nint)300, placed.Handle);
        Assert.AreSequenceEqual(new nint[] { 300 }, scripted.Parked);
    }

    [TestMethod]
    public async Task PlaceConnectedClient_NoWindowEverAppears_GivesUpWithoutClaimingAnything()
    {
        var scripted = new ScriptedDesktop([]);
        var controller = scripted.CreateController();

        Assert.IsNull(await controller.PlaceConnectedClientAsync(
            Snapshot(), Attempt(), TestContext.CancellationToken));
        Assert.AreEqual(0, scripted.Parked.Count);
        Assert.IsTrue(scripted.Looks > 1, "Waiting for a client that is still starting is expected.");
    }

    /// <summary>
    /// A client winapp launched itself that shows Windows Sandbox's error page, such as "Only one
    /// running instance of Windows Sandbox is allowed", will never show a session. With no other
    /// Sandbox window open, the Sandbox that won has no window at all.
    /// </summary>
    [TestMethod]
    public async Task PlaceConnectedClient_LaunchedClientLosesToAWindowlessSandbox_ReportsItWithoutWaiting()
    {
        var scripted = new ScriptedDesktop([LaunchedClientShowingTheErrorPage()]);
        var controller = scripted.CreateController();
        var attempt = Attempt();

        Assert.IsNull(await controller.PlaceConnectedClientAsync(
            Snapshot(), attempt, TestContext.CancellationToken));
        Assert.IsTrue(attempt.LostToWindowlessSandbox);
        Assert.AreEqual(0, scripted.Parked.Count);
        Assert.AreEqual(1, scripted.Looks);
    }

    /// <summary>
    /// Losing to someone who opened Windows Sandbox from Start at the same moment: their window owns
    /// the Sandbox, so winapp must not treat it as windowless and connect a second one.
    /// </summary>
    [TestMethod]
    public async Task PlaceConnectedClient_LaunchedClientLosesToAnotherSandboxWindow_IsNotWindowless()
    {
        var startWindow = Candidate(OtherLauncher, 300, parentProcessId: 1) with { Surface = SandboxClientSurface.Unknown };
        var scripted = new ScriptedDesktop([LaunchedClientShowingTheErrorPage(), startWindow]);
        var controller = scripted.CreateController();
        var attempt = Attempt();

        Assert.IsNull(await controller.PlaceConnectedClientAsync(
            Snapshot(), attempt, TestContext.CancellationToken));
        Assert.IsFalse(attempt.LostToWindowlessSandbox);
        Assert.AreEqual(0, scripted.Parked.Count, "The other window is never moved.");
        Assert.AreEqual(1, scripted.Looks);
    }

    private static SandboxClientCandidate LaunchedClientShowingTheErrorPage() =>
        Candidate(OurLauncher, 200, parentProcessId: 1, startTicksUtc: LauncherStartTicks)
            with { Surface = SandboxClientSurface.TerminalError };

    /// <summary>
    /// A <c>wsb connect</c> child that shows an error does not end the wait: the same launcher can
    /// still produce the session window.
    /// </summary>
    [TestMethod]
    public async Task PlaceConnectedClient_ConnectChildShowsTheErrorPage_IsNotReportedAsTheLaunchFailing()
    {
        var error = Candidate(12, 200, OurLauncher) with { Surface = SandboxClientSurface.TerminalError };
        var scripted = new ScriptedDesktop([error]);
        var controller = scripted.CreateController();
        var attempt = Attempt();

        Assert.IsNull(await controller.PlaceConnectedClientAsync(
            Snapshot(), attempt, TestContext.CancellationToken));
        Assert.IsFalse(attempt.LostToWindowlessSandbox);
        Assert.IsTrue(scripted.Looks > 1);
    }

    public TestContext TestContext { get; set; } = null!;

    private static WindowsSandboxWindowSnapshot Snapshot(nint foreground = 0) => new(new(foreground));

    private static SandboxConnectOwnership Ownership() => new(OurLauncher, LauncherStartTicks);

    private static SandboxConnectAttempt Attempt() =>
        SandboxConnectAttempt.ForLauncher(OurLauncher, LauncherStartTicks);

    private static SandboxClientWindow Client(int processId, nint handle, long startTicksUtc = 1000) =>
        new(handle, processId, startTicksUtc);

    private static SandboxClientCandidate Candidate(
        int processId,
        nint handle,
        int? parentProcessId,
        long startTicksUtc = ClientStartTicks) =>
        new(Client(processId, handle, startTicksUtc), parentProcessId, SandboxClientSurface.Session);

    /// <summary>
    /// A desktop whose client windows change on a script, with time advancing only when the
    /// controller waits, so a race that lasts milliseconds in production is reproducible here.
    /// </summary>
    private sealed class ScriptedDesktop
    {
        private readonly List<IReadOnlyList<SandboxClientCandidate>> _looks = [];
        private DateTimeOffset _now = new(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public ScriptedDesktop(IReadOnlyList<SandboxClientCandidate> initial) => _looks.Add(initial);

        /// <summary>What the next look at the desktop returns; the last entry then repeats.</summary>
        public void Add(IReadOnlyList<SandboxClientCandidate> clients) => _looks.Add(clients);

        public List<nint> Parked { get; } = [];

        public int Looks { get; private set; }

        public WindowsSandboxWindowController CreateController()
        {
            var controller = new WindowsSandboxWindowController(
                Look,
                (client, _) => Parked.Add(client.Handle))
            {
                UtcNow = () => _now,
            };

            controller.Delay = (delay, _) =>
            {
                _now += delay;
                return Task.CompletedTask;
            };

            return controller;
        }

        private IReadOnlyList<SandboxClientCandidate> Look()
        {
            var index = Math.Min(Looks, _looks.Count - 1);
            Looks++;
            return _looks[index];
        }
    }
}
