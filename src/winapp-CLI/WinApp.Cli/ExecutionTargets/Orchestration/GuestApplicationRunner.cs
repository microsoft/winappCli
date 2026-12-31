// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using WinApp.Cli.ExecutionTargets.Abstractions;

namespace WinApp.Cli.ExecutionTargets.Orchestration;

/// <summary>A deployment that is in place in the guest and ready to be launched.</summary>
/// <param name="State">Committed, clean deployment state.</param>
/// <param name="PayloadPath">Absolute guest path holding the deployed application files.</param>
/// <param name="LayoutPath">Absolute guest path the guest registers the package from.</param>
internal sealed record GuestDeployment(DeploymentState State, string PayloadPath, string LayoutPath);

/// <summary>The authoritative package registration and the managed deployment that owns it.</summary>
internal sealed record PackageOwnershipReconciliation(
    GuestPackageRegistration? Actual,
    DeploymentState? Owner,
    IReadOnlyList<DeploymentState> Claims);

/// <summary>
/// Deploys applications, records their ownership, and executes guest requests.
/// </summary>
internal sealed class GuestApplicationRunner(TargetDeploymentService deployments)
{
    /// <summary>
    /// Recipes contain host-only paths and must not override the materialized guest payload.
    /// </summary>
    internal static bool IsExcludedFromDeployment(string relativePath) =>
        relativePath.EndsWith(".appxrecipe", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Reconciles <paramref name="sourceRoot"/> into the guest and returns where it landed.
    /// </summary>
    /// <param name="target">
    /// Prepared target, whose channel and epoch the deployment is fenced on, and whose mutation
    /// lease (already held by the caller) this reconciliation relies on.
    /// </param>
    /// <param name="deploymentId">Internal deployment identity.</param>
    /// <param name="sourceRoot">Host folder to deploy — a materialized layout or a build output.</param>
    /// <param name="clean">True to discard the guest copy and its registration layout first.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="target"/> was not prepared for mutation.
    /// </exception>
    public async Task<GuestDeployment> DeployAsync(
        PreparedTarget target,
        string deploymentId,
        DirectoryInfo sourceRoot,
        bool clean,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(sourceRoot);

        target.RequireMutationLease();

        var payloadScope = GuestPaths.PayloadScope(deploymentId);
        var layoutScope = GuestPaths.LayoutScope(deploymentId);

        var payloadPath = GuestPaths.Resolve(target.Capabilities, payloadScope);
        var layoutPath = GuestPaths.Resolve(target.Capabilities, layoutScope);

        var snapshot = await DeploymentPlanner
            .CreateSnapshotAsync(sourceRoot, deploymentId, cancellationToken, IsExcludedFromDeployment)
            .ConfigureAwait(false);

        var existing = deployments.ReadCurrent(target.Reference, target.Epoch, deploymentId);
        if (existing is null && target.Capabilities.PersistentStorage)
        {
            // Persistent targets retain package registrations across serve restarts; recover only
            // the package identity so running package processes are stopped before mutating files.
            existing = deployments.List(target.Reference)
                .FirstOrDefault(state => string.Equals(state.DeploymentId, deploymentId, StringComparison.Ordinal));
        }

        // Stop the verified prior instance before changing files it could still have open.
        await StopPreviousInstanceAsync(target, existing, cancellationToken).ConfigureAwait(false);

        var result = await deployments.ReconcileAsync(
            target.Reference,
            target.Epoch,
            target.Operations,
            deploymentId,
            snapshot,
            sourceRoot,
            clean,
            cancellationToken,

            // Layout deletion shares the payload's dirty window: failure must not commit clean state.
            clean ? ct => target.Operations.DeleteScopeAsync(layoutScope, ct) : null).ConfigureAwait(false);

        TargetDeploymentService.EnsureLaunchable(result.State, target.Epoch);

        return new GuestDeployment(result.State, payloadPath, layoutPath);
    }

    /// <summary>
    /// Stops the previous run's tracked instance for this deployment, if any, before its layout is
    /// mutated.
    /// </summary>
    /// <remarks>
    /// The guest verifies package family plus registered location, or PID plus start time for an
    /// unpackaged app. Neither a shared package identity nor a reused PID alone proves ownership.
    /// </remarks>
    private static async Task StopPreviousInstanceAsync(
        PreparedTarget target,
        DeploymentState? existing,
        CancellationToken cancellationToken)
    {
        if (existing is null)
        {
            return;
        }

        if (existing.Package is { PackageFamilyName: { } familyName, RegisteredLocation: { } registeredLocation })
        {
            await target.Operations
                .StopPackageProcessesAsync(familyName, registeredLocation, cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (existing.IsForEpoch(target.Epoch) &&
            existing.TrackedOperationProcessId is { } processId &&
            existing.TrackedOperationProcessStartTicksUtc is { } startTicksUtc)
        {
            await target.Operations.StopTrackedProcessAsync(processId, startTicksUtc, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Runs one guest winapp command for a deployment and relays its streams and exit code.
    /// </summary>
    /// <remarks>
    /// Process-start publication advances the deployment revision. Notify the caller immediately so
    /// exit cleanup retains that revision even when waiting is cancelled.
    /// </remarks>
    /// <returns>The command's exit code and the deployment record as it now stands.</returns>
    public async Task<GuestRunOutcome> RunAsync(
        PreparedTarget target,
        DeploymentState state,
        GuestExecRequest request,
        GuestExecCallbacks callbacks,
        CancellationToken cancellationToken,
        Action<DeploymentState>? onStateChanged = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(state);

        var started = false;
        GuestProcessStart? detachedStart = null;
        var current = state;

        var result = await target.Operations.ExecuteAsync(
            request,
            callbacks with
            {
                OnStarted = process =>
                {
                    if (started)
                    {
                        return;
                    }

                    started = true;
                    if (request.Detach)
                    {
                        // Commit detached process PID after ExecuteAsync completes, outside the
                        // receive-pump callback, so redeploy stops the prior unpackaged process cleanly.
                        detachedStart = process;
                    }
                    else
                    {
                        current = TryCommitProcess(target, current, process);
                        onStateChanged?.Invoke(current);
                    }
                    callbacks.OnStarted?.Invoke(process);
                },
            },
            cancellationToken).ConfigureAwait(false);

        if (detachedStart is { } detached)
        {
            current = TryCommitProcess(target, current, detached);
            onStateChanged?.Invoke(current);
        }

        return new GuestRunOutcome(result.ExitCode, current);
    }

    /// <summary>Records which guest package this deployment owns.</summary>
    public DeploymentState CommitPackage(ExecutionTargetRef target, DeploymentState state, PackageOwnership package) =>
        deployments.CommitPackage(target, state, package);

    /// <summary>
    /// Reconciles host ownership claims with the package Windows actually has registered.
    /// </summary>
    /// <remarks>
    /// Windows has one current registration for a package family. Multiple current-generation host
    /// records for that identity are therefore claims about that one registration, not evidence that
    /// several registrations coexist. A confirmed absence clears all stale claims. A present package
    /// is returned only when it is a development registration rooted at a location one or more
    /// current-generation records prove winapp managed; otherwise the operation fails closed without
    /// changing either the package or the records.
    /// </remarks>
    public async Task<PackageOwnershipReconciliation> ReconcilePackageForUnregisterAsync(
        PreparedTarget target,
        string packageName,
        string publisher,
        string packageFamilyName,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        target.RequireMutationLease();

        var claims = FindPackageClaims(target.Reference, target.Epoch, packageName, publisher, packageFamilyName);
        var actual = await target.Operations.GetRegisteredPackageAsync(
            packageName,
            publisher,
            packageFamilyName,
            cancellationToken).ConfigureAwait(false);

        if (actual is null)
        {
            ClearPackageClaims(target.Reference, claims);
            return new PackageOwnershipReconciliation(null, null, claims);
        }

        var matching = FindMatchingClaims(target, claims, actual);
        if (actual.IsDevelopmentMode && matching.Count > 0)
        {
            return new PackageOwnershipReconciliation(
                actual,
                matching.OrderBy(state => state.DeploymentId, StringComparer.Ordinal).First(),
                claims);
        }

        // Persistent targets (Hyper-V VMs) treat an exact development-mode layout path produced
        // by GuestPaths.LayoutScope(<16-hex-deployment-id>) as the durable ownership boundary, so
        // ownership survives serve restarts and VM reboots without an extra guest JSON store.
        if (target.Capabilities.PersistentStorage &&
            actual.IsDevelopmentMode &&
            TryParseManagedLayoutDeploymentId(target.Capabilities, actual.RegisteredLocation, out var ownerDeploymentId))
        {
            var persistedOwner = new DeploymentState
            {
                SchemaVersion = DeploymentStateStore.CurrentSchemaVersion,
                Revision = 0,
                DeploymentId = ownerDeploymentId,
                TargetEpoch = target.Epoch.Value,
                Dirty = false,
                WasPackaged = true,
                Package = new PackageOwnership
                {
                    PackageName = packageName,
                    Publisher = publisher,
                    PackageFamilyName = packageFamilyName,
                    PackageFullName = actual.FullName,
                    RegisteredLocation = actual.RegisteredLocation!,
                },
            };

            return new PackageOwnershipReconciliation(actual, persistedOwner, claims);
        }

        throw UnownedRegistration(target.Reference, packageName, packageFamilyName, actual);
    }

    /// <summary>Repairs a stale pre-registration journal before redeploying its files.</summary>
    public async Task ReconcilePackageBeforeRegistrationAsync(
        PreparedTarget target,
        string packageName,
        string publisher,
        string packageFamilyName,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        target.RequireMutationLease();

        var reconciliation = await ReconcilePackageForUnregisterAsync(
            target,
            packageName,
            publisher,
            packageFamilyName,
            cancellationToken).ConfigureAwait(false);

        if (reconciliation is { Actual: { } actual, Owner: { } owner })
        {
            // Only transfer host state claims when an actual host claim exists; persistent-target
            // registrations proven solely via InstallLocation need no synthetic host commit here.
            if (reconciliation.Claims.Any(c => string.Equals(c.DeploymentId, owner.DeploymentId, StringComparison.Ordinal)))
            {
                TransferPackageOwnership(target.Reference, owner, reconciliation.Claims, actual);
            }
            else if (target.Capabilities.PersistentStorage && actual.RegisteredLocation is { Length: > 0 } loc)
            {
                await target.Operations
                    .StopPackageProcessesAsync(packageFamilyName, loc, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Unregisters one proven winapp-owned package and clears its claims only after Windows confirms
    /// that no registration remains.
    /// </summary>
    public async Task<GuestPackageRegistration?> UnregisterOwnedPackageAsync(
        PreparedTarget target,
        string packageName,
        string publisher,
        string packageFamilyName,
        string? requiredDeploymentId,
        long? requiredRevision,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        target.RequireMutationLease();

        var reconciliation = await ReconcilePackageForUnregisterAsync(
            target,
            packageName,
            publisher,
            packageFamilyName,
            cancellationToken).ConfigureAwait(false);

        if (reconciliation is not { Actual: { } actual, Owner: { } owner })
        {
            return null;
        }

        if (requiredDeploymentId is not null &&
            !string.Equals(owner.DeploymentId, requiredDeploymentId, StringComparison.Ordinal))
        {
            throw ExecutionTargetException.Create(
                ExecutionTargetErrorCodes.PackageConflict,
                $"Package ownership moved from deployment '{requiredDeploymentId}' to '{owner.DeploymentId}'.",
                userAction: "Retry the command.");
        }

        if (requiredRevision is not null && owner.Revision != requiredRevision)
        {
            throw ExecutionTargetException.Create(
                ExecutionTargetErrorCodes.PackageConflict,
                "A newer run replaced this deployment's package registration.",
                userAction: "Leave the newer registration in place, or unregister it explicitly.");
        }

        await target.Operations
            .UnregisterPackageAsync(
                packageFamilyName,
                actual.FullName,
                actual.RegisteredLocation!,
                cancellationToken)
            .ConfigureAwait(false);

        var remaining = await target.Operations.GetRegisteredPackageAsync(
            packageName,
            publisher,
            packageFamilyName,
            cancellationToken).ConfigureAwait(false);
        if (remaining is not null)
        {
            throw ExecutionTargetException.Create(
                ExecutionTargetErrorCodes.PackageConflict,
                $"Windows still reports package '{remaining.FullName}' as registered after the removal attempt.",
                userAction: $"Close the application {TargetLocationPhrase(target.Reference)}, then retry.",
                context: new Dictionary<string, string>
                {
                    ["packageFamilyName"] = packageFamilyName,
                    ["packageFullName"] = remaining.FullName,
                    ["registeredLocation"] = remaining.RegisteredLocation ?? "(unknown)",
                });
        }

        ClearPackageClaims(target.Reference, reconciliation.Claims);
        return actual;
    }

    /// <summary>
    /// Resolves the optimistic registration journal entry after the guest registration attempt.
    /// </summary>
    /// <remarks>
    /// The attempted deployment is journaled before the guest mutation so a host crash can never
    /// leave a winapp-created package with no ownership evidence. After the call, the guest OS is
    /// authoritative: success transfers the one live registration to the matching deployment and
    /// clears every stale same-identity claim; failure clears a disproven attempted claim or restores
    /// ownership to the deployment whose registration actually survived. A contradictory success
    /// response followed by confirmed absence preserves the optimistic journal rather than discarding
    /// the only recovery evidence. Commits are intentionally ordered owner-first, stale-second. A
    /// crash can therefore leave duplicate evidence, which this same deterministic reconciliation
    /// repairs, but never leave a live winapp registration with no evidence.
    /// </remarks>
    public async Task<DeploymentState?> ReconcileRegistrationAttemptAsync(
        PreparedTarget target,
        string attemptedDeploymentId,
        string packageName,
        string publisher,
        string packageFamilyName,
        bool registrationSucceeded,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        target.RequireMutationLease();

        var claims = FindPackageClaims(target.Reference, target.Epoch, packageName, publisher, packageFamilyName);
        var actual = await target.Operations.GetRegisteredPackageAsync(
            packageName,
            publisher,
            packageFamilyName,
            cancellationToken).ConfigureAwait(false);

        if (actual is null)
        {
            if (registrationSucceeded)
            {
                throw ExecutionTargetException.Create(
                    ExecutionTargetErrorCodes.PackageConflict,
                    $"The guest reported that '{packageName}' registered successfully, but Windows reports no current registration.",
                    userAction: "Retry the command.");
            }

            ClearPackageClaims(target.Reference, claims);
            return null;
        }

        var matching = actual.IsDevelopmentMode ? FindMatchingClaims(target, claims, actual) : [];
        var attempted = matching.FirstOrDefault(state =>
            string.Equals(state.DeploymentId, attemptedDeploymentId, StringComparison.Ordinal));

        if (registrationSucceeded)
        {
            if (attempted is null)
            {
                throw UnownedRegistration(target.Reference, packageName, packageFamilyName, actual);
            }

            return TransferPackageOwnership(target.Reference, attempted, claims, actual);
        }

        if (matching.Count > 0)
        {
            var survivingOwner = matching
                .OrderBy(state => state.DeploymentId, StringComparer.Ordinal)
                .First();
            return TransferPackageOwnership(target.Reference, survivingOwner, claims, actual);
        }

        // The failed attempt demonstrably did not create the registration Windows reports. Remove
        // only that false claim; unrelated historical evidence remains available for diagnosis.
        var falseAttempt = claims.FirstOrDefault(state =>
            string.Equals(state.DeploymentId, attemptedDeploymentId, StringComparison.Ordinal));
        if (falseAttempt is not null)
        {
            deployments.CommitPackage(target.Reference, falseAttempt, package: null);
        }

        return null;
    }

    /// <summary>Forgets the package a deployment owned, after it has been unregistered.</summary>
    public DeploymentState ClearPackage(ExecutionTargetRef target, DeploymentState state) =>
        ClearRegistrationClaim(target, state);

    /// <summary>Clears every current-generation claim for one identity after confirmed removal.</summary>
    public void ClearPackageClaims(ExecutionTargetRef target, IReadOnlyList<DeploymentState> claims)
    {
        foreach (var claim in claims)
        {
            ClearRegistrationClaim(target, claim);
        }
    }

    private DeploymentState ClearRegistrationClaim(ExecutionTargetRef target, DeploymentState state) =>
        deployments.ClearRegistration(target, state);

    private List<DeploymentState> FindPackageClaims(
        ExecutionTargetRef target,
        ExecutionTargetEpoch epoch,
        string packageName,
        string publisher,
        string packageFamilyName) =>
        [
            .. deployments.List(target)
                .Where(state => state.IsForEpoch(epoch)
                    && state.Package is { } package
                    && string.Equals(package.PackageName, packageName, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(package.Publisher, publisher, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(
                        package.PackageFamilyName,
                        packageFamilyName,
                        StringComparison.OrdinalIgnoreCase)),
        ];

    private static List<DeploymentState> FindMatchingClaims(
        PreparedTarget target,
        IReadOnlyList<DeploymentState> claims,
        GuestPackageRegistration actual)
    {
        if (string.IsNullOrWhiteSpace(actual.RegisteredLocation))
        {
            return [];
        }

        return
        [
            .. claims.Where(state =>
                state.Package!.Owns(actual.FullName, actual.RegisteredLocation) &&
                TargetPathSafety.PathsEqual(
                    state.Package.RegisteredLocation,
                    GuestPaths.Resolve(target.Capabilities, GuestPaths.LayoutScope(state.DeploymentId)))),
        ];
    }

    private DeploymentState TransferPackageOwnership(
        ExecutionTargetRef target,
        DeploymentState owner,
        IReadOnlyList<DeploymentState> claims,
        GuestPackageRegistration actual)
    {
        var committedOwner = deployments.CommitPackage(
            target,
            owner,
            owner.Package! with
            {
                PackageFullName = actual.FullName,
                RegisteredLocation = actual.RegisteredLocation!,
            });

        foreach (var stale in claims)
        {
            if (!string.Equals(stale.DeploymentId, owner.DeploymentId, StringComparison.Ordinal))
            {
                deployments.CommitPackage(target, stale, package: null);
            }
        }

        return committedOwner;
    }

    private static bool TryParseManagedLayoutDeploymentId(
        ExecutionTargetCapabilities capabilities,
        string? registeredLocation,
        out string deploymentId)
    {
        deploymentId = string.Empty;
        if (string.IsNullOrWhiteSpace(registeredLocation) || string.IsNullOrWhiteSpace(capabilities.ManagedRoot))
        {
            return false;
        }

        const string LayoutSuffix = "-layout";
        var folder = Path.GetFileName(Path.TrimEndingDirectorySeparator(registeredLocation));
        if (!folder.EndsWith(LayoutSuffix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var candidateId = folder[..^LayoutSuffix.Length];
        // DeploymentPlanner.CreateDeploymentId produces a 16-char lowercase hex SHA-256 prefix.
        if (candidateId.Length != 16 || !candidateId.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f')))
        {
            return false;
        }

        // Exact layout path match prevents matching arbitrary payload folders or nested subdirectories.
        var expectedLayout = GuestPaths.Resolve(capabilities, GuestPaths.LayoutScope(candidateId));
        if (!TargetPathSafety.PathsEqual(registeredLocation, expectedLayout))
        {
            return false;
        }

        deploymentId = candidateId;
        return true;
    }

    private static string TargetLocationPhrase(ExecutionTargetRef target) =>
        string.Equals(target.Kind, ExecutionTargetRef.SandboxKind, StringComparison.OrdinalIgnoreCase)
            ? "in Windows Sandbox"
            : $"on {target.Selector}";

    private static ExecutionTargetException UnownedRegistration(
        ExecutionTargetRef target,
        string packageName,
        string packageFamilyName,
        GuestPackageRegistration actual) =>
        ExecutionTargetException.Create(
            actual.IsDevelopmentMode
                ? ExecutionTargetErrorCodes.PackageConflict
                : ExecutionTargetErrorCodes.ProvisionedPackageConflict,
            actual.IsDevelopmentMode
                ? $"The package currently registered as '{packageName}' is not rooted in a deployment winapp owns."
                : $"The package currently registered as '{packageName}' is not a development package.",
            userAction: $"Remove or unregister that package {TargetLocationPhrase(target)}, then retry.",
            context: new Dictionary<string, string>
            {
                ["packageFamilyName"] = packageFamilyName,
                ["packageFullName"] = actual.FullName,
                ["registeredLocation"] = actual.RegisteredLocation ?? "(unknown)",
                ["isDevelopmentMode"] = actual.IsDevelopmentMode.ToString(),
            });

    /// <summary>
    /// Commits the launched process without letting a state race fail a running application.
    /// </summary>
    /// <remarks>
    /// The process is already running by this point. A concurrent commit from another host process
    /// means the record is stale, which is a diagnostics loss, not a reason to report a successful
    /// launch as a failure — so the caller gets its previous record back and carries on.
    /// </remarks>
    /// <returns>The committed record, or the one passed in when the commit was refused.</returns>
    private DeploymentState TryCommitProcess(
        PreparedTarget target,
        DeploymentState state,
        GuestProcessStart process)
    {
        try
        {
            return deployments.CommitProcess(
                target.Reference,
                state,
                process.ProcessId,
                process.StartTicksUtc);
        }
        catch (ExecutionTargetException ex)
        {
            System.Diagnostics.Trace.TraceWarning(
                "Could not record the launched guest process for deployment {0}: {1}",
                state.DeploymentId,
                ex.Message);

            return state;
        }
    }
}

/// <summary>What a guest run produced: the application's exit code, and the record it left behind.</summary>
/// <param name="ExitCode">The guest application's own exit code.</param>
/// <param name="State">
/// The deployment record as it now stands. Committing anything later — clearing package ownership
/// after an unregister, for example — must use this rather than the record the caller started with,
/// because launching the process advanced the stored revision.
/// </param>
internal sealed record GuestRunOutcome(int ExitCode, DeploymentState State);
