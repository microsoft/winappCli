// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using Microsoft.Extensions.Logging;
using WinApp.Cli.Services;

namespace WinApp.Cli.Tests;

[TestClass]
public class PackageRegistrationServiceTests
{
    private const int ERROR_INSTALL_PACKAGE_ALREADY_EXISTS = unchecked((int)0x80073CFB);
    private const int ERROR_ACCESS_DISABLED_BY_POLICY = unchecked((int)0x800704EC);
    private const int ERROR_INSTALL_FAILED = unchecked((int)0x80073CF9);
    private const int ERROR_DEPLOYMENT_BLOCKED_BY_USER_LOG_OFF = unchecked((int)0x80073D19);

    [TestMethod]
    [DataRow(false, DisplayName = "Operation succeeds")]
    [DataRow(true, DisplayName = "Operation faults")]
    public async Task OffDeploymentCallback_ContinuationDoesNotRunOnCompletingThread(bool fault)
    {
        // Mirrors the WinRT task bridge: a plain TaskCompletionSource completed from a foreign
        // thread runs awaiting continuations inline on that thread unless the awaiter yields.
        var operation = new TaskCompletionSource<int>();
        using var callerResumed = new ManualResetEventSlim();
        var resumedThread = 0;

        async Task<bool> CallerAsync()
        {
            var faulted = false;
            try
            {
                await PackageRegistrationService.OffDeploymentCallbackAsync(operation.Task);
            }
            catch (InvalidOperationException)
            {
                faulted = true;
            }

            resumedThread = Environment.CurrentManagedThreadId;
            callerResumed.Wait(TimeSpan.FromSeconds(10));
            return faulted;
        }

        var caller = CallerAsync();
        var completingThread = 0;
        var callbackReturned = false;
        var callback = new Thread(() =>
        {
            completingThread = Environment.CurrentManagedThreadId;
            if (fault)
            {
                operation.SetException(new InvalidOperationException("deployment failed"));
            }
            else
            {
                operation.SetResult(1);
            }
            callbackReturned = true;
        });
        callback.Start();

        Assert.IsTrue(callback.Join(TimeSpan.FromSeconds(10)), "The completing callback must return without waiting for the caller.");
        Assert.IsTrue(callbackReturned);
        callerResumed.Set();
        Assert.AreEqual(fault, await caller, "The original exception must reach the caller.");
        Assert.AreNotEqual(completingThread, resumedThread);
    }

    [TestMethod]
    public void BuildRegistrationException_InstallFailed_HintsAtMaxPath()
    {
        // 0x80073CF9 arrives with no error text, so without a hint the caller sees only
        // "Unknown error (0x80073CF9)". MAX_PATH is a common enough cause to surface.
        var ex = PackageRegistrationService.BuildRegistrationException(
            "Failed to register package",
            errorText: null,
            ERROR_INSTALL_FAILED);

        Assert.Contains("(0x80073CF9)", ex.Message);
        Assert.Contains("MAX_PATH", ex.Message);
        Assert.Contains("--output-appx-directory", ex.Message);
    }

    [TestMethod]
    public void BuildRegistrationException_InstallFailed_HintIsFlowAgnostic()
    {
        // This builder is shared with RegisterSparseAsync, reached from
        // winapp create-debug-identity — which has no --output-appx-directory and stages no
        // layout. The hint must never hand that caller a winapp run command to paste.
        var ex = PackageRegistrationService.BuildRegistrationException(
            "Failed to register sparse package",
            errorText: null,
            ERROR_INSTALL_FAILED);

        Assert.Contains("MAX_PATH", ex.Message);
        Assert.IsFalse(
            ex.Message.Contains("  winapp run"),
            "sparse callers cannot act on a 'winapp run --output-appx-directory' remediation");
    }

    [TestMethod]
    public void BuildRegistrationException_OtherHResults_NoMaxPathHint()
    {
        var ex = PackageRegistrationService.BuildRegistrationException(
            "Failed to register package",
            "boom",
            unchecked((int)0x8007000B));

        Assert.IsFalse(ex.Message.Contains("MAX_PATH"));
    }

    [TestMethod]
    public void IsSideloadPolicyError_TrueForGroupPolicyHResult()
    {
        var ex = new InvalidOperationException("blocked") { HResult = ERROR_ACCESS_DISABLED_BY_POLICY };
        Assert.IsTrue(PackageRegistrationService.IsSideloadPolicyError(ex));
    }

    [TestMethod]
    public void IsSideloadPolicyError_FalseForOtherHResults()
    {
        Assert.IsFalse(PackageRegistrationService.IsSideloadPolicyError(
            new InvalidOperationException("conflict") { HResult = ERROR_INSTALL_PACKAGE_ALREADY_EXISTS }));
        Assert.IsFalse(PackageRegistrationService.IsSideloadPolicyError(
            new Exception("misc")));
    }

    [TestMethod]
    public void BuildRegistrationException_AppendsHResult()
    {
        var ex = PackageRegistrationService.BuildRegistrationException(
            "Failed to register package",
            "boom",
            unchecked((int)0x8007000B));

        Assert.Contains("Failed to register package: boom", ex.Message);
        Assert.Contains("(0x8007000B)", ex.Message);
    }

    [TestMethod]
    public void BuildRegistrationException_FallsBackWhenErrorTextEmpty()
    {
        var ex = PackageRegistrationService.BuildRegistrationException(
            "Failed to register package",
            errorText: null,
            hresult: null);

        Assert.Contains("Unknown error", ex.Message);
    }

    [TestMethod]
    public void BuildRegistrationException_AddsConflictHintWithGenericPlaceholder_WhenIdentityUnknown()
    {
        var ex = PackageRegistrationService.BuildRegistrationException(
            "Failed to register package",
            "duplicate",
            ERROR_INSTALL_PACKAGE_ALREADY_EXISTS,
            packageIdentityName: null);

        Assert.Contains("Get-AppxPackage <PackageName> | Remove-AppxPackage", ex.Message);
    }

    [TestMethod]
    public void BuildRegistrationException_SubstitutesIdentityIntoConflictHint()
    {
        var ex = PackageRegistrationService.BuildRegistrationException(
            "Failed to register package",
            "duplicate",
            ERROR_INSTALL_PACKAGE_ALREADY_EXISTS,
            packageIdentityName: "Contoso.MyApp");

        Assert.Contains("Get-AppxPackage Contoso.MyApp | Remove-AppxPackage", ex.Message);
        Assert.IsFalse(ex.Message.Contains("<PackageName>"),
            "Hint must use the actual identity, not the literal placeholder");
    }

    [TestMethod]
    public void BuildRegistrationException_DoesNotAddConflictHint_ForUnrelatedHResult()
    {
        var ex = PackageRegistrationService.BuildRegistrationException(
            "Failed to register package",
            "transient",
            unchecked((int)0x80004005));

        Assert.IsFalse(ex.Message.Contains("Get-AppxPackage"),
            "Conflict hint must only appear for 0x80073CFB");
    }

    [TestMethod]
    public void BuildRegistrationException_PreservesInnerException()
    {
        var inner = new InvalidOperationException("root cause");
        var ex = PackageRegistrationService.BuildRegistrationException(
            "Failed",
            "x",
            null,
            inner: inner);

        Assert.AreSame(inner, ex.InnerException);
    }

    // ---- RegisterLooseLayoutAsync ------------------------------------------

    [TestMethod]
    public async Task RegisterLooseLayoutAsync_Success_LogsDebug()
    {
        var (svc, logger) = NewService();
        Uri? capturedUri = null;
        svc.RegisterLooseImpl = (uri, _) =>
        {
            capturedUri = uri;
            return Task.FromResult(new PackageRegistrationService.DeploymentOutcome(true, null, null));
        };

        await svc.RegisterLooseLayoutAsync(Path.Combine(Path.GetTempPath(), "winapp-reg", "AppxManifest.xml"));

        Assert.IsNotNull(capturedUri);
        Assert.IsTrue(logger.Has(LogLevel.Debug, "Package registered from loose layout"));
    }

    [TestMethod]
    public async Task RegisterLooseLayoutAsync_NotRegistered_ThrowsWithIdentityHint()
    {
        var (svc, _) = NewService();
        var manifest = CreateTempManifest("Contoso.MyApp");
        try
        {
            svc.RegisterLooseImpl = (_, _) => Task.FromResult(
                new PackageRegistrationService.DeploymentOutcome(false, "denied", ERROR_INSTALL_PACKAGE_ALREADY_EXISTS));

            var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                () => svc.RegisterLooseLayoutAsync(manifest));

            Assert.Contains("Failed to register package: denied", ex.Message);
            // TryReadIdentityName read the real manifest, so the hint uses the true identity.
            Assert.Contains("Get-AppxPackage Contoso.MyApp | Remove-AppxPackage", ex.Message);
        }
        finally
        {
            TryDeleteManifest(manifest);
        }
    }

    [TestMethod]
    public async Task RegisterLooseLayoutAsync_SideloadPolicyError_ThrowsFriendlyMessage()
    {
        var (svc, _) = NewService();
        svc.RegisterLooseImpl = (_, _) => throw new Exception("blocked") { HResult = ERROR_ACCESS_DISABLED_BY_POLICY };

        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => svc.RegisterLooseLayoutAsync("relative-manifest.xml"));

        Assert.Contains("Sideloading is blocked by Group Policy", ex.Message);
        Assert.AreEqual(ERROR_ACCESS_DISABLED_BY_POLICY, ex.InnerException!.HResult);
    }

    [TestMethod]
    public async Task RegisterLooseLayoutAsync_GenericError_WrapsAndReadsIdentityNullWhenNoManifest()
    {
        var (svc, _) = NewService();
        var inner = new Exception("winrt boom") { HResult = unchecked((int)0x80004005) };
        svc.RegisterLooseImpl = (_, _) => throw inner;

        // Manifest path does not exist → TryReadIdentityName catch returns null → generic placeholder path.
        var missing = Path.Combine(Path.GetTempPath(), $"winapp-missing-{Guid.NewGuid():N}", "AppxManifest.xml");
        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => svc.RegisterLooseLayoutAsync(missing));

        Assert.Contains("Failed to register package: winrt boom", ex.Message);
        Assert.AreSame(inner, ex.InnerException);
    }

    [TestMethod]
    public async Task RegisterLooseLayoutAsync_OperationCanceled_Propagates()
    {
        var (svc, _) = NewService();
        svc.RegisterLooseImpl = (_, _) => throw new OperationCanceledException();

        await Assert.ThrowsExactlyAsync<OperationCanceledException>(
            () => svc.RegisterLooseLayoutAsync("relative-manifest.xml"));
    }

    // ---- RegisterSparseAsync -----------------------------------------------

    [TestMethod]
    public async Task RegisterSparseAsync_Success_LogsDebug()
    {
        var (svc, logger) = NewService();
        Uri? capturedManifest = null;
        Uri? capturedExternal = null;
        svc.RegisterSparseImpl = (manifestUri, externalUri, _) =>
        {
            capturedManifest = manifestUri;
            capturedExternal = externalUri;
            return Task.FromResult(new PackageRegistrationService.DeploymentOutcome(true, null, null));
        };

        var dir = Path.Combine(Path.GetTempPath(), $"winapp-sparse-{Guid.NewGuid():N}");
        await svc.RegisterSparseAsync(Path.Combine(dir, "AppxManifest.xml"), dir);

        Assert.IsNotNull(capturedManifest);
        Assert.IsNotNull(capturedExternal);
        Assert.IsTrue(logger.Has(LogLevel.Debug, "Sparse package registered"));
    }

    [TestMethod]
    public async Task RegisterSparseAsync_NotRegistered_Throws()
    {
        var (svc, _) = NewService();
        svc.RegisterSparseImpl = (_, _, _) => Task.FromResult(
            new PackageRegistrationService.DeploymentOutcome(false, "sparse-fail", null));

        var dir = Path.Combine(Path.GetTempPath(), $"winapp-sparse-{Guid.NewGuid():N}");
        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => svc.RegisterSparseAsync(Path.Combine(dir, "AppxManifest.xml"), dir));

        Assert.Contains("Failed to register sparse package: sparse-fail", ex.Message);
    }

    [TestMethod]
    public async Task RegisterSparseAsync_SideloadPolicyError_ThrowsFriendlyMessage()
    {
        var (svc, _) = NewService();
        svc.RegisterSparseImpl = (_, _, _) => throw new Exception("blocked") { HResult = ERROR_ACCESS_DISABLED_BY_POLICY };

        var dir = Path.Combine(Path.GetTempPath(), $"winapp-sparse-{Guid.NewGuid():N}");
        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => svc.RegisterSparseAsync(Path.Combine(dir, "AppxManifest.xml"), dir));

        Assert.Contains("Sideloading is blocked by Group Policy", ex.Message);
    }

    [TestMethod]
    public async Task RegisterSparseAsync_GenericError_Wraps()
    {
        var (svc, _) = NewService();
        var inner = new Exception("sparse boom") { HResult = unchecked((int)0x80004005) };
        svc.RegisterSparseImpl = (_, _, _) => throw inner;

        var dir = Path.Combine(Path.GetTempPath(), $"winapp-sparse-{Guid.NewGuid():N}");
        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => svc.RegisterSparseAsync(Path.Combine(dir, "AppxManifest.xml"), dir));

        Assert.Contains("Failed to register sparse package: sparse boom", ex.Message);
        Assert.AreSame(inner, ex.InnerException);
    }

    [TestMethod]
    public async Task RegisterSparseAsync_OperationCanceled_Propagates()
    {
        var (svc, _) = NewService();
        svc.RegisterSparseImpl = (_, _, _) => throw new OperationCanceledException();

        var dir = Path.Combine(Path.GetTempPath(), $"winapp-sparse-{Guid.NewGuid():N}");
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(
            () => svc.RegisterSparseAsync(Path.Combine(dir, "AppxManifest.xml"), dir));
    }

    // ---- UnregisterAsync ----------------------------------------------------

    [TestMethod]
    public async Task UnregisterAsync_NoMatch_ReturnsFalse()
    {
        var (svc, _) = NewService();
        svc.EnumerateUserPackagesImpl = () => [View("Other.App")];

        var removed = await svc.UnregisterAsync("Contoso.App");

        Assert.IsFalse(removed);
    }

    [TestMethod]
    public async Task UnregisterAsync_Match_RemovesAndReturnsTrue()
    {
        var (svc, logger) = NewService();
        svc.EnumerateUserPackagesImpl = () => [View("Contoso.App", fullName: "Contoso.App_1.0.0.0_x64__abc")];
        string? removedFullName = null;
        bool? preserveForwarded = null;
        svc.RemovePackageImpl = (fullName, preserve, _) =>
        {
            removedFullName = fullName;
            preserveForwarded = preserve;
            return Task.FromResult(new PackageRegistrationService.RemovalOutcome(null));
        };

        var removed = await svc.UnregisterAsync("contoso.app", preserveAppData: false);

        Assert.IsTrue(removed);
        Assert.AreEqual("Contoso.App_1.0.0.0_x64__abc", removedFullName);
        Assert.AreEqual(false, preserveForwarded);
        Assert.IsTrue(logger.Has(LogLevel.Debug, "Removing package"));
    }

    [TestMethod]
    public async Task UnregisterAsync_RemovalReportsError_LogsWarning()
    {
        var (svc, logger) = NewService();
        svc.EnumerateUserPackagesImpl = () => [View("Contoso.App", fullName: "Contoso.App_1.0.0.0_x64__abc")];
        svc.RemovePackageImpl = (_, _, _) => Task.FromResult(
            new PackageRegistrationService.RemovalOutcome("could not remove"));

        var removed = await svc.UnregisterAsync("Contoso.App");

        Assert.IsTrue(removed);
        Assert.IsTrue(logger.Has(LogLevel.Warning, "Warning removing package"));
    }

    // ---- UnregisterByFullNameAsync -----------------------------------------

    [TestMethod]
    public async Task UnregisterByFullNameAsync_NoError_LogsDebugOnly()
    {
        var (svc, logger) = NewService();
        svc.RemovePackageImpl = (_, _, _) => Task.FromResult(new PackageRegistrationService.RemovalOutcome(null));

        await svc.UnregisterByFullNameAsync("Contoso.App_1.0.0.0_x64__abc");

        Assert.IsTrue(logger.Has(LogLevel.Debug, "Removing package"));
        Assert.IsFalse(logger.Has(LogLevel.Warning, "Warning removing package"));
    }

    [TestMethod]
    public async Task UnregisterByFullNameAsync_Error_LogsWarning()
    {
        var (svc, logger) = NewService();
        svc.RemovePackageImpl = (_, _, _) => Task.FromResult(new PackageRegistrationService.RemovalOutcome("boom"));

        await svc.UnregisterByFullNameAsync("Contoso.App_1.0.0.0_x64__abc");

        Assert.IsTrue(logger.Has(LogLevel.Warning, "Warning removing package"));
    }

    // ---- InstallPackageAsync -----------------------------------------------

    [TestMethod]
    public async Task InstallPackageAsync_Success_LogsDebug()
    {
        var (svc, logger) = NewService();
        Uri? capturedUri = null;
        svc.AddPackageImpl = (uri, _, _) =>
        {
            capturedUri = uri;
            return Task.FromResult(new PackageRegistrationService.InstallOutcome(null, null));
        };

        await svc.InstallPackageAsync(Path.Combine(Path.GetTempPath(), "winapp-pkg", "app.msix"));

        Assert.IsNotNull(capturedUri);
        Assert.IsTrue(logger.Has(LogLevel.Debug, "Installed package"));
    }

    [TestMethod]
    public async Task InstallPackageAsync_WithoutForcedShutdown_PreservesThatPolicyAtTheOsBoundary()
    {
        var (svc, _) = NewService();
        bool? capturedForceShutdown = null;
        svc.AddPackageImpl = (_, forceApplicationShutdown, _) =>
        {
            capturedForceShutdown = forceApplicationShutdown;
            return Task.FromResult(new PackageRegistrationService.InstallOutcome(null, null));
        };

        await svc.InstallPackageAsync(
            TestPaths.Under(Path.GetTempPath(), "winapp-pkg", "runtime.msix"),
            forceApplicationShutdown: false);

        Assert.IsFalse(capturedForceShutdown);
    }

    [TestMethod]
    public async Task InstallPackageAsync_Error_ThrowsWithHResult()
    {
        var (svc, _) = NewService();
        svc.AddPackageImpl = (_, _, _) => Task.FromResult(
            new PackageRegistrationService.InstallOutcome("install failed", unchecked((int)0x80073CFB)));

        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => svc.InstallPackageAsync(Path.Combine(Path.GetTempPath(), "winapp-pkg", "app.msix")));

        Assert.Contains("Failed to install package 'app.msix': install failed", ex.Message);
        Assert.Contains("0x80073CFB", ex.Message);
    }

    // ---- GetInstalledVersion -----------------------------------------------

    [TestMethod]
    public void GetInstalledVersion_Found_ReturnsFormattedVersion()
    {
        var (svc, _) = NewService();
        svc.EnumerateUserPackagesImpl = () =>
        [
            View("Other.App", maj: 9, min: 9, bld: 9, rev: 9),
            View("Contoso.App", maj: 1, min: 2, bld: 3, rev: 4),
        ];

        Assert.AreEqual("1.2.3.4", svc.GetInstalledVersion("contoso.app"));
    }

    [TestMethod]
    public void GetInstalledVersion_NotFound_ReturnsNull()
    {
        var (svc, _) = NewService();
        svc.EnumerateUserPackagesImpl = () => [View("Other.App")];

        Assert.IsNull(svc.GetInstalledVersion("Contoso.App"));
    }

    [TestMethod]
    public void GetInstalledVersion_MultipleVersions_ReturnsHighest()
    {
        // Multiple servicing versions of the same package can be registered at once and enumeration
        // order is not newest-first. GetInstalledVersion must return the HIGHEST so the runtime gate
        // doesn't reinstall/fail when a newer sufficient version is already present (Copilot review C2).
        var (svc, _) = NewService();
        svc.EnumerateUserPackagesImpl = () =>
        [
            View("Contoso.App", maj: 1, min: 2, bld: 0, rev: 5),
            View("Contoso.App", maj: 1, min: 10, bld: 0, rev: 0),  // highest — but not last
            View("Contoso.App", maj: 1, min: 2, bld: 9, rev: 9),
        ];

        Assert.AreEqual("1.10.0.0", svc.GetInstalledVersion("Contoso.App"));
    }

    [TestMethod]
    public void GetInstalledVersion_WrongArchitecture_ReturnsNull()
    {
        // The package IS installed, but only for x64. A run targeting arm64 must NOT treat the
        // x64 package as satisfying the gate — otherwise the arch-specific Framework/DDLM for
        // arm64 is never installed and the app fails to bootstrap. The arch filter (C35) is the
        // only thing preventing this false positive.
        var (svc, _) = NewService();
        svc.EnumerateUserPackagesImpl = () =>
        [
            View("Contoso.App", maj: 5, min: 0, bld: 0, rev: 0, arch: Windows.System.ProcessorArchitecture.X64),
        ];

        Assert.IsNull(svc.GetInstalledVersion("Contoso.App", "arm64"));
    }

    [TestMethod]
    public void GetInstalledVersion_MixedArchitectures_ReturnsHighestWithinRequestedArch()
    {
        // Same package name registered for multiple arches. The absolute highest version is x64,
        // but a request for arm64 must return the highest version WITHIN arm64 — never the higher
        // x64 build. This proves the filter runs before the max-version selection, not after.
        var (svc, _) = NewService();
        svc.EnumerateUserPackagesImpl = () =>
        [
            View("Contoso.App", maj: 9, min: 9, bld: 9, rev: 9, arch: Windows.System.ProcessorArchitecture.X64),
            View("Contoso.App", maj: 1, min: 2, bld: 0, rev: 0, arch: Windows.System.ProcessorArchitecture.Arm64),
            View("Contoso.App", maj: 1, min: 5, bld: 0, rev: 0, arch: Windows.System.ProcessorArchitecture.Arm64),
            View("Contoso.App", maj: 1, min: 3, bld: 0, rev: 0, arch: Windows.System.ProcessorArchitecture.Arm64),
        ];

        Assert.AreEqual("1.5.0.0", svc.GetInstalledVersion("Contoso.App", "arm64"));
    }

    // ---- IsPackageInstalled (separate filtering loop) ----------------------

    [TestMethod]
    public void IsPackageInstalled_MatchingArchitecture_ReturnsTrue()
    {
        var (svc, _) = NewService();
        svc.EnumerateUserPackagesImpl = () =>
        [
            View("Contoso.Runtime.1.0", arch: Windows.System.ProcessorArchitecture.Arm64),
        ];

        Assert.IsTrue(svc.IsPackageInstalled("Contoso.Runtime", "arm64"));
    }

    [TestMethod]
    public void IsPackageInstalled_WrongArchitecture_ReturnsFalse()
    {
        // Only an x64 build is present; an arm64 request must report "not installed" so the caller
        // installs the arm64 runtime. IsPackageInstalled has its own filtering loop, distinct from
        // GetInstalledVersion, so it needs its own arch-gate coverage (C35).
        var (svc, _) = NewService();
        svc.EnumerateUserPackagesImpl = () =>
        [
            View("Contoso.Runtime.1.0", arch: Windows.System.ProcessorArchitecture.X64),
        ];

        Assert.IsFalse(svc.IsPackageInstalled("Contoso.Runtime", "arm64"));
    }

    [TestMethod]
    public void IsPackageInstalled_MixedArchitectures_MatchesOnlyRequestedArch()
    {
        // Both arches present. A request for arm64 must find the arm64 one and ignore the x64 one;
        // a request for x86 (absent) must return false even though the same-named package exists.
        var (svc, _) = NewService();
        svc.EnumerateUserPackagesImpl = () =>
        [
            View("Contoso.Runtime.1.0", arch: Windows.System.ProcessorArchitecture.X64),
            View("Contoso.Runtime.1.0", arch: Windows.System.ProcessorArchitecture.Arm64),
        ];

        Assert.IsTrue(svc.IsPackageInstalled("Contoso.Runtime", "arm64"));
        Assert.IsTrue(svc.IsPackageInstalled("Contoso.Runtime", "x64"));
        Assert.IsFalse(svc.IsPackageInstalled("Contoso.Runtime", "x86"));
    }



    [TestMethod]
    public void FindDevPackages_MapsMatchingPackages()
    {
        var (svc, _) = NewService();
        svc.EnumerateUserPackagesImpl = () =>
        [
            View("Other.App"),
            View("Contoso.App", fullName: "Contoso.App_1.2.3.4_x64__abc", maj: 1, min: 2, bld: 3, rev: 4,
                dev: true, loc: () => @"C:\dev\contoso") with { Publisher = "CN=Contoso" },
        ];

        var results = svc.FindDevPackages("Contoso.App");

        Assert.AreEqual(1, results.Count);
        Assert.AreEqual("Contoso.App_1.2.3.4_x64__abc", results[0].FullName);
        Assert.AreEqual("Contoso.App", results[0].Name);
        Assert.AreEqual("1.2.3.4", results[0].Version);
        Assert.AreEqual(@"C:\dev\contoso", results[0].InstallLocation);
        Assert.IsTrue(results[0].IsDevelopmentMode);
        Assert.AreEqual("CN=Contoso", results[0].Publisher);
    }

    [TestMethod]
    public void FindDevPackages_InstalledLocationThrows_YieldsNullLocation()
    {
        var (svc, _) = NewService();
        svc.EnumerateUserPackagesImpl = () =>
        [
            View("Contoso.App", loc: () => throw new InvalidOperationException("gone")),
        ];

        var results = svc.FindDevPackages("Contoso.App");

        Assert.AreEqual(1, results.Count);
        Assert.IsNull(results[0].InstallLocation);
    }

    [TestMethod]
    public void FindDevPackages_NoMatch_ReturnsEmpty()
    {
        var (svc, _) = NewService();
        svc.EnumerateUserPackagesImpl = () => [View("Other.App")];

        Assert.AreEqual(0, svc.FindDevPackages("Contoso.App").Count);
    }

    // ---- real WinRT default impls (OS boundary, deterministic failure paths) ----
    // These exercise the real PackageManager default seams with bogus inputs that fail
    // deterministically and have no side effects (nothing is installed/removed). They
    // cover the thin WinRT-wrapper default implementations that the injected-seam tests
    // above bypass.

    [TestMethod]
    public void BuildRegistrationException_UserLoggedOff_HintsAtUnpackagedRun()
    {
        var ex = PackageRegistrationService.BuildRegistrationException(
            "Failed to register package",
            "An error occurred because a user was logged off.",
            ERROR_DEPLOYMENT_BLOCKED_BY_USER_LOG_OFF);

        Assert.Contains("(0x80073D19)", ex.Message);
        Assert.Contains("runas", ex.Message);
        Assert.Contains("--property WindowsPackageType=None", ex.Message);
        Assert.IsFalse(
            ex.Message.Contains("  winapp run"),
            "hint is shared with sparse and install flows and must stay flow-agnostic");
    }

    [TestMethod]
    public async Task RegisterLooseLayoutAsync_UserLoggedOffException_FallsBackToPowerShell()
    {
        var (svc, logger) = NewService();
        var manifest = Path.Combine(Path.GetTempPath(), "winapp-reg", "AppxManifest.xml");
        PackageRegistrationService.PowerShellFallbackRequest? captured = null;

        svc.RegisterLooseImpl = (_, _) => throw new Exception("An error occurred because a user was logged off.")
        {
            HResult = ERROR_DEPLOYMENT_BLOCKED_BY_USER_LOG_OFF,
        };
        svc.RunAddAppxPackageFallbackImpl = (req, _) =>
        {
            captured = req;
            return Task.FromResult(new PackageRegistrationService.PowerShellFallbackOutcome(true, null));
        };

        await svc.RegisterLooseLayoutAsync(manifest);

        Assert.IsNotNull(captured);
        Assert.AreEqual(PackageRegistrationService.PowerShellFallbackKind.RegisterLoose, captured.Value.Kind);
        Assert.AreEqual(Path.GetFullPath(manifest), captured.Value.Path);
        Assert.IsNull(captured.Value.ExternalLocation);
        Assert.IsTrue(logger.Has(LogLevel.Debug, "PowerShell fallback"));
    }

    [TestMethod]
    public async Task RegisterLooseLayoutAsync_UserLoggedOffOutcome_FallbackFails_ThrowsWithHint()
    {
        var (svc, _) = NewService();
        var manifest = Path.Combine(Path.GetTempPath(), "winapp-reg", "AppxManifest.xml");

        svc.RegisterLooseImpl = (_, _) => Task.FromResult(
            new PackageRegistrationService.DeploymentOutcome(
                false,
                "An error occurred because a user was logged off.",
                ERROR_DEPLOYMENT_BLOCKED_BY_USER_LOG_OFF));
        svc.RunAddAppxPackageFallbackImpl = (_, _) => Task.FromResult(
            new PackageRegistrationService.PowerShellFallbackOutcome(false, "Add-AppxPackage failed"));

        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => svc.RegisterLooseLayoutAsync(manifest));

        Assert.Contains("0x80073D19", ex.Message);
        Assert.Contains("Add-AppxPackage failed", ex.Message);
        Assert.Contains("--property WindowsPackageType=None", ex.Message);
    }

    [TestMethod]
    public async Task RegisterSparseAsync_UserLoggedOffException_FallsBackToPowerShellWithExternalLocation()
    {
        var (svc, _) = NewService();
        var dir = Path.Combine(Path.GetTempPath(), $"winapp-sparse-{Guid.NewGuid():N}");
        var manifest = Path.Combine(dir, "AppxManifest.xml");
        PackageRegistrationService.PowerShellFallbackRequest? captured = null;

        svc.RegisterSparseImpl = (_, _, _) => throw new Exception("An error occurred because a user was logged off.")
        {
            HResult = ERROR_DEPLOYMENT_BLOCKED_BY_USER_LOG_OFF,
        };
        svc.RunAddAppxPackageFallbackImpl = (req, _) =>
        {
            captured = req;
            return Task.FromResult(new PackageRegistrationService.PowerShellFallbackOutcome(true, null));
        };

        await svc.RegisterSparseAsync(manifest, dir);

        Assert.IsNotNull(captured);
        Assert.AreEqual(PackageRegistrationService.PowerShellFallbackKind.RegisterSparse, captured.Value.Kind);
        Assert.AreEqual(Path.GetFullPath(manifest), captured.Value.Path);
        Assert.AreEqual(Path.GetFullPath(dir) + Path.DirectorySeparatorChar, captured.Value.ExternalLocation);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task InstallPackageAsync_UserLoggedOffException_FallsBackToPowerShellPreservingForceShutdown(bool forceShutdown)
    {
        var (svc, _) = NewService();
        var pkg = Path.Combine(Path.GetTempPath(), "winapp-pkg", "runtime.msix");
        PackageRegistrationService.PowerShellFallbackRequest? captured = null;

        svc.AddPackageImpl = (_, _, _) => throw new Exception("An error occurred because a user was logged off.")
        {
            HResult = ERROR_DEPLOYMENT_BLOCKED_BY_USER_LOG_OFF,
        };
        svc.RunAddAppxPackageFallbackImpl = (req, _) =>
        {
            captured = req;
            return Task.FromResult(new PackageRegistrationService.PowerShellFallbackOutcome(true, null));
        };

        await svc.InstallPackageAsync(pkg, forceApplicationShutdown: forceShutdown);

        Assert.IsNotNull(captured);
        Assert.AreEqual(PackageRegistrationService.PowerShellFallbackKind.InstallPackage, captured.Value.Kind);
        Assert.AreEqual(Path.GetFullPath(pkg), captured.Value.Path);
        Assert.AreEqual(forceShutdown, captured.Value.ForceApplicationShutdown);
    }

    [TestMethod]
    public async Task InstallPackageAsync_UserLoggedOffOutcome_FallbackFails_ThrowsWithHint()
    {
        var (svc, _) = NewService();
        var pkg = Path.Combine(Path.GetTempPath(), "winapp-pkg", "runtime.msix");

        svc.AddPackageImpl = (_, _, _) => Task.FromResult(
            new PackageRegistrationService.InstallOutcome(
                "An error occurred because a user was logged off.",
                ERROR_DEPLOYMENT_BLOCKED_BY_USER_LOG_OFF));
        svc.RunAddAppxPackageFallbackImpl = (_, _) => Task.FromResult(
            new PackageRegistrationService.PowerShellFallbackOutcome(false, "ps error"));

        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => svc.InstallPackageAsync(pkg));

        Assert.Contains("Failed to install package 'runtime.msix'", ex.Message);
        Assert.Contains("0x80073D19", ex.Message);
        Assert.Contains("ps error", ex.Message);
        Assert.Contains("--property WindowsPackageType=None", ex.Message);
    }

    [TestMethod]
    public async Task InstallPackageAsync_GenericException_WrapsInInvalidOperationException()
    {
        var (svc, _) = NewService();
        var inner = new Exception("winrt add failed") { HResult = unchecked((int)0x80004005) };
        svc.AddPackageImpl = (_, _, _) => throw inner;

        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => svc.InstallPackageAsync(Path.Combine(Path.GetTempPath(), "winapp-pkg", "runtime.msix")));

        Assert.Contains("Failed to install package 'runtime.msix': winrt add failed", ex.Message);
        Assert.Contains("0x80004005", ex.Message);
        Assert.AreSame(inner, ex.InnerException);
    }

    [TestMethod]
    public async Task InstallPackageAsync_EmptyErrorTextWithNonZeroHResult_TriggersFallbackOrThrows()
    {
        var (svc, _) = NewService();
        var pkg = Path.Combine(Path.GetTempPath(), "winapp-pkg", "runtime.msix");
        var fallbackCalled = false;

        svc.AddPackageImpl = (_, _, _) => Task.FromResult(
            new PackageRegistrationService.InstallOutcome(null, ERROR_DEPLOYMENT_BLOCKED_BY_USER_LOG_OFF));
        svc.RunAddAppxPackageFallbackImpl = (_, _) =>
        {
            fallbackCalled = true;
            return Task.FromResult(new PackageRegistrationService.PowerShellFallbackOutcome(true, null));
        };

        await svc.InstallPackageAsync(pkg);
        Assert.IsTrue(fallbackCalled);

        svc.AddPackageImpl = (_, _, _) => Task.FromResult(
            new PackageRegistrationService.InstallOutcome(string.Empty, unchecked((int)0x80004005)));

        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => svc.InstallPackageAsync(pkg));
        Assert.Contains("0x80004005", ex.Message);
    }

    [TestMethod]
    public async Task InstallPackageAsync_InstallFailed_DoesNotEmitLooseLayoutMaxPathHint()
    {
        var (svc, _) = NewService();
        var pkg = Path.Combine(Path.GetTempPath(), "winapp-pkg", "runtime.msix");
        svc.AddPackageImpl = (_, _, _) => Task.FromResult(
            new PackageRegistrationService.InstallOutcome(null, ERROR_INSTALL_FAILED));

        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => svc.InstallPackageAsync(pkg));

        Assert.Contains("0x80073CF9", ex.Message);
        Assert.IsFalse(
            ex.Message.Contains("--output-appx-directory"),
            ".msix runtime installs must not emit loose-layout --output-appx-directory hints");
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task UnregisterByFullNameAsync_UserLoggedOffOutcome_FallsBackToRemoveAppxPackage(bool preserveAppData)
    {
        var (svc, logger) = NewService();
        PackageRegistrationService.PowerShellFallbackRequest? captured = null;

        svc.RemovePackageImpl = (_, _, _) => Task.FromResult(
            new PackageRegistrationService.RemovalOutcome(
                "An error occurred because a user was logged off.",
                ERROR_DEPLOYMENT_BLOCKED_BY_USER_LOG_OFF));
        svc.RunAddAppxPackageFallbackImpl = (req, _) =>
        {
            captured = req;
            return Task.FromResult(new PackageRegistrationService.PowerShellFallbackOutcome(true, null));
        };

        var removed = await svc.UnregisterByFullNameAsync("Contoso.App_1.0.0.0_x64__abc", preserveAppData);

        Assert.IsTrue(removed);
        Assert.IsNotNull(captured);
        Assert.AreEqual(PackageRegistrationService.PowerShellFallbackKind.RemovePackage, captured.Value.Kind);
        Assert.AreEqual("Contoso.App_1.0.0.0_x64__abc", captured.Value.Path);
        Assert.AreEqual(preserveAppData, captured.Value.PreserveApplicationData);
        Assert.IsFalse(logger.Has(LogLevel.Warning, "Warning removing package"));
    }

    [TestMethod]
    public async Task UnregisterByFullNameAsync_UserLoggedOffException_FallbackFails_LogsWarningAndReturnsFalse()
    {
        var (svc, logger) = NewService();
        svc.RemovePackageImpl = (_, _, _) => throw new Exception("An error occurred because a user was logged off.")
        {
            HResult = ERROR_DEPLOYMENT_BLOCKED_BY_USER_LOG_OFF,
        };
        svc.RunAddAppxPackageFallbackImpl = (_, _) => Task.FromResult(
            new PackageRegistrationService.PowerShellFallbackOutcome(false, "Remove-AppxPackage failed"));

        var removed = await svc.UnregisterByFullNameAsync("Contoso.App_1.0.0.0_x64__abc");

        Assert.IsFalse(removed);
        Assert.IsTrue(logger.Has(LogLevel.Warning, "Remove-AppxPackage failed"));
    }

    [TestMethod]
    public async Task UnregisterByFullNameAsync_EmptyErrorTextWithNonZeroHResult_TriggersFallbackOrLogsHexHResult()
    {
        var (svc, logger) = NewService();
        var fallbackCalled = false;

        svc.RemovePackageImpl = (_, _, _) => Task.FromResult(
            new PackageRegistrationService.RemovalOutcome(null, ERROR_DEPLOYMENT_BLOCKED_BY_USER_LOG_OFF));
        svc.RunAddAppxPackageFallbackImpl = (_, _) =>
        {
            fallbackCalled = true;
            return Task.FromResult(new PackageRegistrationService.PowerShellFallbackOutcome(true, null));
        };

        var removedOnFallback = await svc.UnregisterByFullNameAsync("Contoso.App_1.0.0.0_x64__abc");
        Assert.IsTrue(removedOnFallback);
        Assert.IsTrue(fallbackCalled);

        svc.RemovePackageImpl = (_, _, _) => Task.FromResult(
            new PackageRegistrationService.RemovalOutcome(string.Empty, unchecked((int)0x80004005)));

        var removedOnOtherError = await svc.UnregisterByFullNameAsync("Contoso.App_1.0.0.0_x64__abc");
        Assert.IsFalse(removedOnOtherError);
        Assert.IsTrue(logger.Has(LogLevel.Warning, "0x80004005"));
    }

    [TestMethod]
    public async Task UnregisterAsync_UserLoggedOff_FallsBackToRemoveAppxPackage()
    {
        var (svc, _) = NewService();
        svc.EnumerateUserPackagesImpl = () => [View("Contoso.App", fullName: "Contoso.App_1.0.0.0_x64__abc")];
        PackageRegistrationService.PowerShellFallbackRequest? captured = null;

        svc.RemovePackageImpl = (_, _, _) => throw new Exception("An error occurred because a user was logged off.")
        {
            HResult = ERROR_DEPLOYMENT_BLOCKED_BY_USER_LOG_OFF,
        };
        svc.RunAddAppxPackageFallbackImpl = (req, _) =>
        {
            captured = req;
            return Task.FromResult(new PackageRegistrationService.PowerShellFallbackOutcome(true, null));
        };

        var removed = await svc.UnregisterAsync("Contoso.App", preserveAppData: false);

        Assert.IsTrue(removed);
        Assert.IsNotNull(captured);
        Assert.AreEqual(PackageRegistrationService.PowerShellFallbackKind.RemovePackage, captured.Value.Kind);
        Assert.AreEqual("Contoso.App_1.0.0.0_x64__abc", captured.Value.Path);
        Assert.IsFalse(captured.Value.PreserveApplicationData);
    }

    [TestMethod]
    public void BuildAddAppxPackageFallbackScript_UsesEnvVarsWithExpectedFlags()
    {
        var loose = PackageRegistrationService.BuildAddAppxPackageFallbackScript(
            new PackageRegistrationService.PowerShellFallbackRequest(
                PackageRegistrationService.PowerShellFallbackKind.RegisterLoose,
                @"C:\path with 'quotes' & $env\AppxManifest.xml"));
        Assert.Contains("-Register -Path ([System.Management.Automation.WildcardPattern]::Escape($env:WINAPP_APPX_PATH)) -ForceApplicationShutdown", loose);
        Assert.IsFalse(loose.Contains("quotes"), "paths must never be interpolated into the PowerShell script");

        var sparse = PackageRegistrationService.BuildAddAppxPackageFallbackScript(
            new PackageRegistrationService.PowerShellFallbackRequest(
                PackageRegistrationService.PowerShellFallbackKind.RegisterSparse,
                @"C:\a\AppxManifest.xml",
                ExternalLocation: @"C:\a"));
        Assert.Contains("-Register -Path ([System.Management.Automation.WildcardPattern]::Escape($env:WINAPP_APPX_PATH)) -ExternalLocation $env:WINAPP_APPX_EXTERNAL_LOCATION -ForceUpdateFromAnyVersion", sparse);

        var installForce = PackageRegistrationService.BuildAddAppxPackageFallbackScript(
            new PackageRegistrationService.PowerShellFallbackRequest(
                PackageRegistrationService.PowerShellFallbackKind.InstallPackage,
                @"C:\a\pkg.msix",
                ForceApplicationShutdown: true));
        Assert.Contains("-Path ([System.Management.Automation.WildcardPattern]::Escape($env:WINAPP_APPX_PATH)) -ForceApplicationShutdown", installForce);

        var installNoForce = PackageRegistrationService.BuildAddAppxPackageFallbackScript(
            new PackageRegistrationService.PowerShellFallbackRequest(
                PackageRegistrationService.PowerShellFallbackKind.InstallPackage,
                @"C:\a\pkg.msix",
                ForceApplicationShutdown: false));
        Assert.Contains("-Path ([System.Management.Automation.WildcardPattern]::Escape($env:WINAPP_APPX_PATH)) -ErrorAction Stop", installNoForce);
        Assert.IsFalse(installNoForce.Contains("-ForceApplicationShutdown"));

        var removePreserve = PackageRegistrationService.BuildAddAppxPackageFallbackScript(
            new PackageRegistrationService.PowerShellFallbackRequest(
                PackageRegistrationService.PowerShellFallbackKind.RemovePackage,
                "Contoso.App_1.0.0.0_x64__abc",
                PreserveApplicationData: true));
        Assert.Contains("Remove-AppxPackage -Package $env:WINAPP_APPX_PACKAGE -PreserveApplicationData -ErrorAction Stop", removePreserve);
        Assert.IsFalse(removePreserve.Contains("Contoso.App"), "package names must never be interpolated into the PowerShell script");

        var removeNoPreserve = PackageRegistrationService.BuildAddAppxPackageFallbackScript(
            new PackageRegistrationService.PowerShellFallbackRequest(
                PackageRegistrationService.PowerShellFallbackKind.RemovePackage,
                "Contoso.App_1.0.0.0_x64__abc",
                PreserveApplicationData: false));
        Assert.Contains("Remove-AppxPackage -Package $env:WINAPP_APPX_PACKAGE -ErrorAction Stop", removeNoPreserve);
        Assert.IsFalse(removeNoPreserve.Contains("-PreserveApplicationData"));
    }

    [TestMethod]
    public async Task RegisterLooseLayoutAsync_UserLoggedOff_RealPowerShellFallback_BracketPathDoesNotSilentlySucceed()
    {
        // Regression test: Add-AppxPackage -Path expands PowerShell wildcards, so without
        // WildcardPattern.Escape a path containing '[' and ']' matches zero files and exits 0.
        var dir = Path.Combine(Path.GetTempPath(), $"winapp-psfallback-[bracket]-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var manifest = Path.Combine(dir, "AppxManifest.xml");
        File.WriteAllText(manifest, "<invalid/>");
        try
        {
            var (svc, _) = NewService();
            svc.RegisterLooseImpl = (_, _) => throw new Exception("An error occurred because a user was logged off.")
            {
                HResult = ERROR_DEPLOYMENT_BLOCKED_BY_USER_LOG_OFF,
            };

            var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                () => svc.RegisterLooseLayoutAsync(manifest));

            Assert.Contains("0x80073D19", ex.Message);
            Assert.Contains("PowerShell Add-AppxPackage fallback also failed", ex.Message);
        }
        finally
        {
            TryDeleteManifest(manifest);
        }
    }

    [TestMethod]
    public async Task RegisterLooseLayoutAsync_UserLoggedOff_RealPowerShellFallback_MissingManifest_FailsWithHint()
    {
        var (svc, _) = NewService();
        var missing = Path.Combine(Path.GetTempPath(), $"winapp-psfallback-{Guid.NewGuid():N}", "AppxManifest.xml");

        svc.RegisterLooseImpl = (_, _) => throw new Exception("An error occurred because a user was logged off.")
        {
            HResult = ERROR_DEPLOYMENT_BLOCKED_BY_USER_LOG_OFF,
        };

        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => svc.RegisterLooseLayoutAsync(missing));

        Assert.Contains("0x80073D19", ex.Message);
        Assert.Contains("PowerShell Add-AppxPackage fallback also failed", ex.Message);
        Assert.Contains("--property WindowsPackageType=None", ex.Message);
    }

    [TestMethod]
    public async Task RegisterLooseLayoutAsync_RealDefault_NonExistentManifest_Throws()
    {
        var (svc, _) = NewService();
        var missing = Path.Combine(Path.GetTempPath(), $"winapp-nodef-{Guid.NewGuid():N}", "AppxManifest.xml");

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => svc.RegisterLooseLayoutAsync(missing));
    }

    [TestMethod]
    public async Task RegisterSparseAsync_RealDefault_NonExistentManifest_Throws()
    {
        var (svc, _) = NewService();
        var dir = Path.Combine(Path.GetTempPath(), $"winapp-nodef-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                () => svc.RegisterSparseAsync(Path.Combine(dir, "AppxManifest.xml"), dir));
        }
        finally
        {
            TryDeleteManifest(Path.Combine(dir, "AppxManifest.xml"));
        }
    }

    [TestMethod]
    public async Task InstallPackageAsync_RealDefault_NonExistentPackage_Fails()
    {
        var (svc, _) = NewService();
        var missing = Path.Combine(Path.GetTempPath(), $"winapp-nodef-{Guid.NewGuid():N}", "app.msix");

        var threw = false;
        try
        {
            await svc.InstallPackageAsync(missing);
        }
        catch (Exception)
        {
            // WinRT AddPackageAsync surfaces a bad path either by throwing (COMException)
            // or by returning an error result (→ InvalidOperationException). Both exercise
            // the real DefaultAddPackage seam.
            threw = true;
        }

        Assert.IsTrue(threw, "Installing a non-existent package must fail at the WinRT boundary.");
    }

    // NOTE: The "Warning removing package" path for UnregisterByFullNameAsync is covered
    // deterministically by UnregisterByFullNameAsync_Error_LogsWarning / _NoError_LogsDebugOnly
    // (via the RemovePackageImpl seam). The real DefaultRemovePackage (a live WinRT
    // PackageManager.RemovePackageAsync) is the documented OS-boundary ceiling — it can't be
    // exercised without a real installed package / deployment side effects.

    [TestMethod]
    public void GetInstalledVersion_RealDefault_UnknownPackage_ReturnsNull()
    {
        var (svc, _) = NewService();

        // Enumerates the current user's real packages (none named this) → null,
        // covering the real DefaultEnumerateUserPackages mapping.
        Assert.IsNull(svc.GetInstalledVersion("WinAppCliTestNoSuchPackage.Contoso"));
    }

    // NOTE: FindDevPackages projection — including invoking the InstalledLocation accessor lambda
    // (path result AND throwing result) and skipping non-matching packages — is covered
    // deterministically by FindDevPackages_MapsMatchingPackages / _InstalledLocationThrows /
    // _NoMatch (via the EnumerateUserPackagesImpl seam). The real DefaultEnumerateUserPackages
    // accessor lambda (() => p.InstalledLocation?.Path over a live WinRT Package) is the documented
    // OS-boundary ceiling — invoking it requires a real installed package on the host.

    // ---- helpers ------------------------------------------------------------

    private static (PackageRegistrationService Service, CapturingLogger<PackageRegistrationService> Logger) NewService()
    {
        var logger = new CapturingLogger<PackageRegistrationService>();
        return (new PackageRegistrationService(logger), logger);
    }

    #region FindOrphanedDevPackages

    [TestMethod]
    public void FindOrphanedDevPackages_ExcludesNonDevelopmentPackages()
    {
        // The single most important boundary: --force prune removes everything this returns, so a
        // Store/MSIX-installed package must never appear here even if its location looks missing.
        var (svc, _) = NewService();
        svc.EnumerateUserPackagesImpl = () =>
        [
            View("Store.App", fullName: "Store.App_1.0.0.0_x64__abc", dev: false, loc: () => null),
            View("Store.Throwing", fullName: "Store.Throwing_1.0.0.0_x64__abc", dev: false,
                loc: () => throw new InvalidOperationException("gone")),
        ];

        Assert.AreEqual(0, svc.FindOrphanedDevPackages().Count);
    }

    [TestMethod]
    public void FindOrphanedDevPackages_ExcludesDevPackagesWhoseFilesStillExist()
    {
        // A live registration must survive the sweep — misclassifying one would delete a working app.
        var live = Directory.CreateTempSubdirectory("winapp_live_");
        try
        {
            var (svc, _) = NewService();
            svc.EnumerateUserPackagesImpl = () =>
            [
                View("Contoso.Live", fullName: "Contoso.Live_1.0.0.0_x64__abc", loc: () => live.FullName),
            ];

            Assert.AreEqual(0, svc.FindOrphanedDevPackages().Count);
        }
        finally
        {
            live.Delete(true);
        }
    }

    [TestMethod]
    public void FindOrphanedDevPackages_IncludesDevPackageWhoseDirectoryIsGone()
    {
        var (svc, _) = NewService();
        var missing = Path.Join(Path.GetTempPath(), $"winapp_missing_{Guid.NewGuid():N}");
        svc.EnumerateUserPackagesImpl = () =>
        [
            View("Contoso.Dead", fullName: "Contoso.Dead_1.0.0.0_x64__abc", loc: () => missing),
        ];

        var results = svc.FindOrphanedDevPackages();

        Assert.AreEqual(1, results.Count);
        Assert.AreEqual("Contoso.Dead_1.0.0.0_x64__abc", results[0].FullName);
    }

    [TestMethod]
    public void FindOrphanedDevPackages_IncludesDevPackageWhoseLocationAccessorThrows()
    {
        // Windows throws from InstalledLocation for a registration whose files were removed — the exact
        // state prune exists to clear.
        var (svc, _) = NewService();
        svc.EnumerateUserPackagesImpl = () =>
        [
            View("Contoso.Throwing", fullName: "Contoso.Throwing_1.0.0.0_x64__abc",
                loc: () => throw new InvalidOperationException("gone")),
        ];

        var results = svc.FindOrphanedDevPackages();

        Assert.AreEqual(1, results.Count);
        Assert.IsNull(results[0].InstallLocation);
    }

    [TestMethod]
    public void FindOrphanedDevPackages_MixedSet_SelectsOnlyTheDeadDevPackages()
    {
        // The whole boundary in one pass, since prune acts on the entire returned set at once.
        var live = Directory.CreateTempSubdirectory("winapp_live_");
        try
        {
            var missing = Path.Join(Path.GetTempPath(), $"winapp_missing_{Guid.NewGuid():N}");
            var (svc, _) = NewService();
            svc.EnumerateUserPackagesImpl = () =>
            [
                View("A.Live", fullName: "A.Live_1.0.0.0_x64__abc", loc: () => live.FullName),
                View("B.Dead", fullName: "B.Dead_1.0.0.0_x64__abc", loc: () => missing),
                View("C.StoreDead", fullName: "C.StoreDead_1.0.0.0_x64__abc", dev: false, loc: () => missing),
                View("D.DeadThrowing", fullName: "D.DeadThrowing_1.0.0.0_x64__abc",
                    loc: () => throw new InvalidOperationException("gone")),
            ];

            var names = svc.FindOrphanedDevPackages().Select(p => p.FullName).OrderBy(n => n, StringComparer.Ordinal).ToList();

            Assert.AreEqual(2, names.Count);
            Assert.AreEqual("B.Dead_1.0.0.0_x64__abc", names[0]);
            Assert.AreEqual("D.DeadThrowing_1.0.0.0_x64__abc", names[1]);
        }
        finally
        {
            live.Delete(true);
        }
    }

    #endregion

    private static PackageRegistrationService.InstalledPackageView View(
        string name,
        string fullName = "Pkg_1.0.0.0_x64__abcdefgh",
        ushort maj = 1,
        ushort min = 0,
        ushort bld = 0,
        ushort rev = 0,
        bool dev = true,
        Func<string?>? loc = null,
        Windows.System.ProcessorArchitecture arch = Windows.System.ProcessorArchitecture.Unknown)
        => new(name, fullName, maj, min, bld, rev, dev, loc ?? (() => null), arch);

    private static string CreateTempManifest(string identityName)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"winapp-manifest-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "AppxManifest.xml");
        File.WriteAllText(path,
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
            "<Package xmlns=\"http://schemas.microsoft.com/appx/manifest/foundation/windows10\">\n" +
            $"  <Identity Name=\"{identityName}\" Publisher=\"CN=Test\" Version=\"1.0.0.0\" />\n" +
            "</Package>\n");
        return path;
    }

    private static void TryDeleteManifest(string manifestPath)
    {
        try
        {
            var dir = Path.GetDirectoryName(manifestPath);
            if (dir is not null && Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    // --- MapArchitecture: the kernel that decides whether GetInstalledVersion/IsPackageInstalled
    // apply an arch filter. null => no filtering (folder-mode / L2 behavior); a concrete value =>
    // only matching-arch packages count as installed (project-mode arch-correctness).

    [TestMethod]
    [DataRow("x64", Windows.System.ProcessorArchitecture.X64)]
    [DataRow("X64", Windows.System.ProcessorArchitecture.X64)]
    [DataRow(" arm64 ", Windows.System.ProcessorArchitecture.Arm64)]
    [DataRow("x86", Windows.System.ProcessorArchitecture.X86)]
    public void MapArchitecture_KnownArch_MapsToWinRtArchitecture(string arch, Windows.System.ProcessorArchitecture expected)
    {
        Assert.AreEqual(expected, PackageRegistrationService.MapArchitecture(arch));
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("   ")]
    public void MapArchitecture_NullOrEmpty_ReturnsNull_SoNoArchFilterIsApplied(string? arch)
    {
        // Folder-mode run passes architecture == null. MapArchitecture must return null so the
        // filter `wantedArch is not null && ...` is skipped and any installed package (including
        // a Neutral-arch one) still counts as installed — byte-for-byte the pre-project-mode
        // behavior required by the #1 hard constraint.
        Assert.IsNull(PackageRegistrationService.MapArchitecture(arch));
    }

    [TestMethod]
    public void MapArchitecture_UnrecognizedArch_ReturnsNull()
    {
        Assert.IsNull(PackageRegistrationService.MapArchitecture("sparc"));
    }
}
