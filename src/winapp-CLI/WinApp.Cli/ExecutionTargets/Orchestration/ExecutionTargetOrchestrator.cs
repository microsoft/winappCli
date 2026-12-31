// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using WinApp.Cli.ExecutionTargets.Abstractions;
using WinApp.Cli.ExecutionTargets.GuestAgent;
using Microsoft.Extensions.Logging;
using System.Diagnostics;

namespace WinApp.Cli.ExecutionTargets.Orchestration;

/// <summary>A prepared execution target: a live executor, its identity, epoch, and how it was obtained.</summary>
/// <param name="Reference">
/// Which target this is. Carried on the prepared target so shared orchestration names the selected
/// target rather than reaching for a hard-coded one, and so every result can report its own scope.
/// </param>
/// <param name="Operations">What this target can be asked to do, above the provider boundary.</param>
/// <param name="Epoch">Generation identity every request and result is fenced against.</param>
/// <param name="Capabilities">What the target reported it can do.</param>
/// <param name="Reused">True when an existing instance was reused.</param>
/// <param name="MutationLease">
/// Non-null when this target was prepared with <see cref="PrepareTargetOptions.RequiresMutation"/>
/// set. This is <em>not</em> released by <see cref="ExecutionTargetOrchestrator.PrepareAsync"/> --
/// it stays held across everything the caller still has to do to mutate the guest (runtime
/// provisioning, deployment reconciliation, package registration), and the caller must call
/// <see cref="ReleaseMutationLease"/> once that work is done and before anything that can run for a
/// long time, such as launching an application. <see cref="DisposeAsync"/> releases it too, as a
/// fail-safe for a caller that forgets or that fails before reaching its own release point -- never
/// as the primary release path, because that would hold the lock for the target's entire lifetime,
/// including a running application.
/// </param>
/// <remarks>
/// Deliberately owns no <em>connection</em> lock. The connection lock covers establishing a channel,
/// not using one, so a prepared target — which lives for as long as the command that holds it,
/// including a foreground application — never keeps another winapp process from connecting. The
/// mutation lock is a separate concern with a separate lifetime: it covers the window in which this
/// target changes guest state, and is released before the application runs.
/// </remarks>
internal sealed record PreparedTarget(
    ExecutionTargetRef Reference,
    ITargetOperationExecutor Operations,
    ExecutionTargetEpoch Epoch,
    ExecutionTargetCapabilities Capabilities,
    bool Reused,
    TargetMutationLease? MutationLease = null) : IAsyncDisposable
{
    /// <summary>Which target, and which incarnation of it, produced a result.</summary>
    public ExecutionTargetScope Scope => ExecutionTargetScope.For(Reference, Epoch);

    /// <summary>
    /// Releases the mutation lock now, before the channel itself is torn down.
    /// </summary>
    /// <remarks>
    /// Every mutating caller must call this once runtime provisioning, deployment reconciliation,
    /// and package registration have all finished, and before launching or otherwise running the
    /// deployed application -- the lock must never be held across a running app, which would block
    /// every other winapp workflow. Safe to call when this target was not prepared for mutation
    /// (a no-op) and safe to call more than once: <see cref="TargetMutationLease.Dispose"/> is
    /// idempotent, and <see cref="DisposeAsync"/> calling it again afterward is harmless.
    /// </remarks>
    public void ReleaseMutationLease() => MutationLease?.Dispose();

    /// <summary>
    /// Asserts that this target still holds its mutation lease, failing fast on the programming
    /// error of a guest mutation running without the lock rather than letting it run unprotected.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// This target was not prepared with <see cref="PrepareTargetOptions.RequiresMutation"/> set,
    /// or the lease was already released (via <see cref="ReleaseMutationLease"/> or
    /// <see cref="DisposeAsync"/>).
    /// </exception>
    internal void RequireMutationLease()
    {
        // Checked for release, not just presence: a reference to a disposed lease is not proof of
        // exclusive access, and asserting only non-null would let a mutation run unprotected the
        // instant it happened to execute after the caller's own ReleaseMutationLease() call.
        if (MutationLease is not { IsReleased: false })
        {
            throw new InvalidOperationException(
                "This operation mutates the guest and requires a target prepared with " +
                $"{nameof(PrepareTargetOptions)}.{nameof(PrepareTargetOptions.Mutating)}, whose " +
                "mutation lease has not already been released.");
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        try
        {
            // The executor is the target's own resource above the provider boundary, so tearing it
            // down is a provider concern expressed through IAsyncDisposable rather than something
            // this record knows how to do for a specific transport.
            if (Operations is IAsyncDisposable disposable)
            {
                await disposable.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            // A fail-safe, not the intended release path: a well-behaved caller has already called
            // ReleaseMutationLease() by the time the target itself is disposed. Dispose is
            // idempotent, so this is a no-op in that case.
            MutationLease?.Dispose();
        }
    }
}

/// <summary>What a command needs from the target before it will run.</summary>
/// <param name="RequireInteractiveDesktop">
/// True for real input or screen capture, which need a connected interactive client. False for
/// read-only work such as UI Automation inspection.
/// </param>
/// <param name="RequiresMutation">
/// True when the command will change guest state, which is what the mutation lock covers.
/// </param>
internal sealed record PrepareTargetOptions(bool RequireInteractiveDesktop, bool RequiresMutation)
{
    /// <summary>Deployment, registration, and runtime installation.</summary>
    public static PrepareTargetOptions Mutating { get; } = new(true, true);

    /// <summary>Foreground-sensitive commands that change nothing in the guest.</summary>
    public static PrepareTargetOptions Interactive { get; } = new(true, false);

    /// <summary>Read-only inspection, which needs neither the desktop nor the lock.</summary>
    public static PrepareTargetOptions ReadOnly { get; } = new(false, false);
}

/// <summary>What an inspect-only look at a target found.</summary>
/// <param name="Running">True when the target winapp manages is running right now.</param>
/// <param name="Epoch">
/// Which generation is running. <see cref="ExecutionTargetEpoch.None"/> when no managed generation is known.
/// </param>
/// <param name="Target">
/// A prepared channel to the running agent, or null when the target is not running or its agent
/// did not answer. The caller owns it and must dispose it.
/// </param>
internal sealed record TargetInspection(
    bool Running,
    ExecutionTargetEpoch Epoch,
    PreparedTarget? Target,
    string? Status = null,
    string? StatusDetail = null);

internal sealed class ExecutionTargetOrchestrator
{
    private readonly IExecutionTargetBackend backend;
    private readonly Func<ExecutionTargetRef, IExecutionTargetBackend>? backendFactory;
    private readonly ITargetMutationLock mutationLock;
    private readonly ITargetConnectionLock connectionLock;
    private readonly ILogger<ExecutionTargetOrchestrator>? logger;
    private bool _supportConfirmed;

    public ExecutionTargetOrchestrator(
        IExecutionTargetBackend backend,
        ITargetMutationLock mutationLock,
        ITargetConnectionLock connectionLock,
        ILogger<ExecutionTargetOrchestrator>? logger = null,
        Func<ExecutionTargetRef, IExecutionTargetBackend>? backendFactory = null)
    {
        ArgumentNullException.ThrowIfNull(backend);
        ArgumentNullException.ThrowIfNull(mutationLock);
        ArgumentNullException.ThrowIfNull(connectionLock);

        this.backend = backend;
        this.mutationLock = mutationLock;
        this.connectionLock = connectionLock;
        this.logger = logger;
        this.backendFactory = backendFactory;
    }

    /// <summary>
    /// Whether this target's guest desktop is rendered by a client window on this host
    /// (for example Windows Sandbox). Headless targets such as Hyper-V manage readiness in the guest.
    /// </summary>
    public bool IsHostRendered => backend is IHostRenderedTarget;

    /// <summary>
    /// Resolves <paramref name="parsed"/> to its canonical identity and returns an orchestrator bound
    /// to that target's backend.
    /// </summary>
    public ExecutionTargetOrchestrator ForTarget(ExecutionTargetRef parsed)
    {
        ArgumentNullException.ThrowIfNull(parsed);

        if (backendFactory is not null)
        {
            var resolvedBackend = backendFactory(parsed);
            return ReferenceEquals(resolvedBackend, backend)
                ? this
                : new ExecutionTargetOrchestrator(resolvedBackend, mutationLock, connectionLock, logger);
        }

        if (backend.Target.Matches(parsed.Kind, parsed.Id))
        {
            return this;
        }

        throw ExecutionTargetException.Create(
            ExecutionTargetErrorCodes.TargetInvalid,
            $"No provider in this build serves the '{parsed.Selector}' target.",
            userAction: $"Use '{backend.Target.Selector}'.",
            context: new Dictionary<string, string> { ["selector"] = parsed.Selector });
    }

    /// <summary>How long to wait for another winapp process to finish mutating this target.</summary>
    internal static readonly TimeSpan LockTimeout = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Resolves the window on this machine that the target's whole desktop is drawn into.
    /// </summary>
    /// <remarks>
    /// The only route from a command to a target's rendered desktop, and deliberately a thin one:
    /// which window belongs to which target is a fact only the backend can establish, and a backend
    /// that renders nothing here says so rather than being asked to invent an answer.
    /// </remarks>
    /// <exception cref="ExecutionTargetException">
    /// This target does not render on this machine, or its client window cannot be identified.
    /// </exception>
    public TargetDesktopSurface ResolveDesktopSurface(TargetDesktopUse use) =>
        HostRendered().ResolveDesktopSurface(use);

    /// <summary>
    /// Answers the same question as <see cref="ResolveDesktopSurface"/>, writing nothing.
    /// </summary>
    /// <remarks>
    /// What <c>winapp target snapshot</c> uses, so reporting where a desktop is rendered never
    /// becomes a change to the state being reported.
    /// </remarks>
    /// <exception cref="ExecutionTargetException">
    /// This target does not render on this machine, or its client window cannot be identified.
    /// </exception>
    public TargetDesktopSurface InspectDesktopSurface() =>
        HostRendered().InspectDesktopSurface();

    /// <summary>The backend as a host-rendered target, or a failure explaining that it is not one.</summary>
    private IHostRenderedTarget HostRendered()
    {
        if (backend is not IHostRenderedTarget rendered)
        {
            throw ExecutionTargetException.Create(
                ExecutionTargetErrorCodes.Unsupported,
                $"The '{Target.Selector}' target does not draw a desktop on this machine, so it cannot be captured.",
                userAction:
                    "Capture from inside the target instead, with 'winapp ui screenshot --on " +
                    $"{Target.Selector}' or 'winapp ui record --on {Target.Selector}'.",
                example: $"winapp ui screenshot -a MyApp --on {Target.Selector} -o .\\shot.png");
        }

        return rendered;
    }

    /// <summary>
    /// Reports whether this host meets the target's prerequisites, without changing anything.
    /// </summary>
    /// <returns>The readiness report, or null when this target does not describe its host.</returns>
    public Task<TargetHostReadiness?> DescribeHostAsync(CancellationToken cancellationToken) =>
        backend is IHostReadinessTarget host
            ? host.DescribeHostAsync(cancellationToken)
            : Task.FromResult<TargetHostReadiness?>(null);

    /// <summary>
    /// Reports what the target looks like right now, without creating or repairing anything.
    /// </summary>
    /// <remarks>
    /// The counterpart to <see cref="PrepareAsync"/> for commands that only report. It deliberately
    /// skips prerequisite validation, instance creation, client reconnect, agent repair, and locking.
    /// A target that is not running is a result, not an error.
    /// <para>
    /// The caller owns <see cref="TargetInspection.Target"/> and must dispose it when it is not null.
    /// </para>
    /// </remarks>
    /// <exception cref="ExecutionTargetException">
    /// This target cannot be inspected without preparing it, or the host could not be asked at all.
    /// </exception>
    public async Task<TargetInspection> InspectAsync(CancellationToken cancellationToken)
    {
        if (backend is not IInspectableTarget inspectable)
        {
            throw ExecutionTargetException.Create(
                ExecutionTargetErrorCodes.Unsupported,
                $"The '{Target.Selector}' target cannot be inspected without preparing it first.",
                userAction: $"Run a command that prepares the target, such as 'winapp run . --on {Target.Selector}'.");
        }

        var attachment = await inspectable.TryAttachAsync(cancellationToken).ConfigureAwait(false);

        if (attachment.Connection is not { } connection)
        {
            return new TargetInspection(
                attachment.Running,
                attachment.Epoch,
                null,
                attachment.Status,
                attachment.StatusDetail);
        }

        GuestCommandChannel? channel = null;

        try
        {
            channel = new GuestCommandChannel(connection.Transport, connection.Epoch);
            channel.Start();

            var capabilities = await channel.GetCapabilitiesAsync(cancellationToken).ConfigureAwait(false);

            var prepared = new PreparedTarget(
                backend.Target, channel, connection.Epoch, capabilities, Reused: true, MutationLease: null);

            channel = null;
            return new TargetInspection(
                true,
                connection.Epoch,
                prepared,
                attachment.Status,
                attachment.StatusDetail);
        }
        finally
        {
            if (channel is not null)
            {
                await channel.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Cheaply checks that this host can use the target at all, before any build or mutation.
    /// </summary>
    /// <exception cref="ExecutionTargetException">The target is not usable on this host.</exception>
    public async Task EnsureSupportedAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_supportConfirmed)
        {
            return;
        }

        var support = await backend.ProbeSupportAsync(cancellationToken).ConfigureAwait(false);

        if (!support.IsSupported)
        {
            throw new ExecutionTargetException(support.Error ?? new ExecutionTargetErrorInfo
            {
                Code = ExecutionTargetErrorCodes.Unsupported,
                Message = "This host cannot run commands in an execution target.",
            });
        }

        // A run preflights support before building, then prepares through this same invocation.
        // Connection and capability checks below still establish the target's current readiness.
        _supportConfirmed = true;
    }

    /// <summary>
    /// Ensures a running target with a compatible agent and returns a ready command channel.
    /// </summary>
    /// <remarks>
    /// The caller owns the returned <see cref="PreparedTarget"/> and must dispose it. When
    /// <paramref name="options"/> requires mutation, the caller also owns
    /// <see cref="PreparedTarget.MutationLease"/> and must release it explicitly, via
    /// <see cref="PreparedTarget.ReleaseMutationLease"/>, once every guest mutation it is about to
    /// perform (runtime provisioning, deployment reconciliation, package registration) has finished
    /// — never inside this method, which only probes, connects, and negotiates capabilities. Holding
    /// the lease for the life of a running application would mean one long-running app blocked every
    /// other workflow, which is exactly what the spec excludes from the lock's scope; but releasing
    /// it here, before the caller has done any of the mutating work the lock exists to protect, would
    /// leave that work completely unprotected.
    /// <para>
    /// The connection lock, unlike the mutation lock, never outlives this method. It is released the
    /// moment the channel exists, because its job is to make establishment safe, not use: it spans
    /// the reconnect attempt and the bootstrap that follows a failed one, so two hosts starting at
    /// once cannot both create an instance, rewrite connection material, or replace the agent.
    /// Whichever gets in first bootstraps; the second finds a healthy agent and reconnects to it.
    /// </para>
    /// </remarks>
    public async Task<PreparedTarget> PrepareAsync(
        PrepareTargetOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);

        var started = Stopwatch.GetTimestamp();

        GuestCommandChannel? channel = null;
        TargetMutationLease? mutationLease = null;

        try
        {
            TargetConnection connection;
            ExecutionTargetCapabilities? settled = null;

            using (AcquireConnection(cancellationToken))
            {
                var connectionStarted = Stopwatch.GetTimestamp();
                TargetConnection? reconnected = null;
                if (backend is IReconnectableTarget reconnectable)
                {
                    try
                    {
                        reconnected = await reconnectable.TryReconnectAsync(
                            new EnsureTargetOptions(options.RequireInteractiveDesktop),
                            cancellationToken).ConfigureAwait(false);
                    }
                    catch (ExecutionTargetException ex) when (ex.Error.Code is ExecutionTargetErrorCodes.Unsupported
                        or ExecutionTargetErrorCodes.StartFailed or ExecutionTargetErrorCodes.TransportFailed)
                    {
                        // Cold hosts may not have a working provider CLI. Report prerequisite
                        // guidance through the support check; do not hide busy or ownership errors.
                        logger?.LogDebug("Target {Target}: warm attachment unavailable ({Code}); checking setup.",
                            backend.Target.Selector, ex.Error.Code);
                    }
                }
                if (reconnected is { } existing)
                {
                    // An authenticated connection to the current running generation is stronger
                    // evidence than rechecking whether its host prerequisites are installed.
                    connection = existing;
                }
                else
                {
                    await EnsureSupportedAsync(cancellationToken).ConfigureAwait(false);
                    logger?.LogDebug("Target {Target}: support checked in {ElapsedMs:F0} ms.",
                        backend.Target.Selector, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                    connection = await backend.EnsureConnectedAsync(
                        new EnsureTargetOptions(options.RequireInteractiveDesktop),
                        cancellationToken).ConfigureAwait(false);
                }

                channel = new GuestCommandChannel(connection.Transport, connection.Epoch);
                channel.Start();
                logger?.LogDebug("Target {Target}: connected in {ElapsedMs:F0} ms (reused: {Reused}).",
                    backend.Target.Selector, Stopwatch.GetElapsedTime(connectionStarted).TotalMilliseconds, connection.Reused);

                // A viewer this preparation just opened is still taking the session over. Waiting
                // for it here, under the connection lock, keeps a second command from finding that
                // window, skipping the wait, and failing while the guest still has no input. One
                // deadline covers every request, so a guest that stops answering cannot hold the lock.
                if (options.RequireInteractiveDesktop && connection.ClientConnected)
                {
                    using var settle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    settle.CancelAfter(ClientSettleTimeout);
                    try
                    {
                        settled = await WaitForRealInputAsync(
                            channel,
                            await channel.GetCapabilitiesAsync(settle.Token).ConfigureAwait(false),
                            settle.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        // Out of time; the ordinary check below reports what the guest says now.
                    }
                }
            }

            // Negotiated before any lock is taken, not after. A guest that is refusing this channel
            // says so here, and waiting up to the lock timeout first would turn an immediate,
            // actionable "the agent is busy" into a stale channel and a confusing transport error.
            var capabilities = settled ?? await channel.GetCapabilitiesAsync(cancellationToken).ConfigureAwait(false);

            mutationLease = options.RequiresMutation ? AcquireLock(cancellationToken) : null;

            if (mutationLease?.WasAbandoned == true)
            {
                System.Diagnostics.Trace.TraceWarning(
                    "The previous winapp process did not release the {0} lock cleanly; reconciling.",
                    backend.Target.Id);
            }

            EnsureCompatibleVersion(capabilities);
            EnsureCapable(options, capabilities);
            logger?.LogDebug("Target {Target}: ready in {ElapsedMs:F0} ms.",
                backend.Target.Selector, Stopwatch.GetElapsedTime(started).TotalMilliseconds);

            var prepared = new PreparedTarget(
                backend.Target,
                channel,
                connection.Epoch,
                capabilities,
                connection.Reused,
                mutationLease);

            channel = null;
            mutationLease = null;
            return prepared;
        }
        catch
        {
            if (channel is not null)
            {
                await channel.DisposeAsync().ConfigureAwait(false);
            }

            throw;
        }
        finally
        {
            // Only the mutation lease needs cleaning up here: the connection lease is scoped to the
            // establishment block above. On the success path this is a no-op, because ownership of
            // the lease has already transferred to the PreparedTarget and the local was nulled.
            mutationLease?.Dispose();
        }
    }

    /// <summary>Provider diagnostics for a failure envelope.</summary>
    public IReadOnlyDictionary<string, string> DescribeForDiagnostics() => backend.DescribeForDiagnostics();

    /// <summary>Expected host CLI version used for persistent-guest compatibility checks (seamed for tests).</summary>
    internal Func<string> HostVersionProvider { get; set; } = Helpers.VersionHelper.GetVersionString;

    private void EnsureCompatibleVersion(ExecutionTargetCapabilities capabilities)
    {
        if (!capabilities.PersistentStorage || string.IsNullOrWhiteSpace(capabilities.AgentVersion))
        {
            return;
        }

        var hostVersion = HostVersionProvider();
        if (!string.Equals(capabilities.AgentVersion, hostVersion, StringComparison.OrdinalIgnoreCase))
        {
            throw ExecutionTargetException.Create(
                ExecutionTargetErrorCodes.AgentIncompatible,
                $"The guest agent on '{backend.Target.Selector}' is winapp {capabilities.AgentVersion}, which does not match this host's winapp {hostVersion}.",
                userAction: $"Update winapp inside the VM so it matches host version {hostVersion}, then retry.",
                context: new Dictionary<string, string>
                {
                    ["hostVersion"] = hostVersion,
                    ["guestVersion"] = capabilities.AgentVersion,
                });
        }
    }

    /// <summary>
    /// The one non-local target this build's registered provider serves.
    /// </summary>
    /// <remarks>
    /// Exposed so a command can prove the selector it was given names a target that actually exists
    /// before it prepares anything. It is the provider's own reference, not a constant, so nothing
    /// above the provider boundary has to know which kind is registered.
    /// </remarks>
    public ExecutionTargetRef Target => backend.Target;

    /// <summary>
    /// Acquires a fresh mutation lease against this target's own connection, without going through
    /// <see cref="PrepareAsync"/> again.
    /// </summary>
    /// <remarks>
    /// For a caller that already holds a live, still-connected <see cref="PreparedTarget"/> whose
    /// own mutation lease it already released (because the mutating work it was protecting has
    /// finished) but that later needs a second, independent mutating window against the very same
    /// target -- for example, a host-orchestrated cleanup phase that must run only after a launched
    /// application has fully exited, an unbounded time later. That target's channel is still live
    /// precisely because <see cref="PrepareAsync"/> released only the connection lock, never the
    /// channel, so the second window has an established connection to reuse and needs nothing from
    /// the connection lock at all -- re-preparing would merely re-establish a connection that
    /// already exists, and under a new epoch rather than the one this deployment's state is fenced
    /// on. Only the mutation lock is taken, which is exactly the lock a second mutating window
    /// needs to be exclusive against every other mutating command.
    /// </remarks>
    /// <exception cref="ExecutionTargetException">Another command is still mutating this target.</exception>
    public TargetMutationLease AcquireMutationLease(CancellationToken cancellationToken) =>
        AcquireLock(cancellationToken);

    private TargetMutationLease AcquireLock(CancellationToken cancellationToken)
    {
        var lease = mutationLock.TryAcquire(backend.Target, LockTimeout, cancellationToken);

        return lease ?? throw ExecutionTargetException.Create(
            ExecutionTargetErrorCodes.TargetAmbiguous,
            "Another winapp command is still changing this Windows Sandbox.",
            userAction: "Wait for the other command to finish, then retry.",
            context: new Dictionary<string, string> { ["targetId"] = backend.Target.Id });
    }

    private TargetConnectionLease AcquireConnection(CancellationToken cancellationToken)
    {
        return connectionLock.TryAcquire(backend.Target, LockTimeout, cancellationToken)
            ?? throw ExecutionTargetException.Create(
                ExecutionTargetErrorCodes.TargetAmbiguous,
                "Another winapp command is still starting or repairing this Windows Sandbox.",
                userAction: "Wait for the other command to finish, then retry.",
                context: new Dictionary<string, string> { ["targetId"] = backend.Target.Id });
    }

    /// <summary>How long a viewer that was just opened may take to give the guest real input.</summary>
    /// <remarks>Measured at 2-5 s on a live Sandbox; the bound leaves room for a busy host.</remarks>
    internal static readonly TimeSpan ClientSettleTimeout = TimeSpan.FromSeconds(20);

    /// <summary>How often to ask the guest again while a new viewer settles.</summary>
    internal static readonly TimeSpan ClientSettlePollInterval = TimeSpan.FromMilliseconds(500);

    /// <summary>Delay seam, so settling is exercised without real waiting.</summary>
    internal Func<TimeSpan, CancellationToken, Task> Delay { get; set; } = Task.Delay;

    /// <summary>
    /// Asks the guest again until real input is available, after this preparation opened a viewer.
    /// </summary>
    /// <remarks>
    /// When a new viewer takes over a running guest's session, the guest briefly reports no input
    /// desktop while the session moves. Asking once would fail a command that would succeed a few
    /// seconds later. Only the guest knows when it is ready, so this polls it rather than sleeping
    /// a fixed time. A guest that is still not ready at the deadline is reported as before.
    /// </remarks>
    private async Task<ExecutionTargetCapabilities> WaitForRealInputAsync(
        GuestCommandChannel channel,
        ExecutionTargetCapabilities capabilities,
        CancellationToken cancellationToken)
    {
        var deadline = Stopwatch.GetTimestamp() + (long)(ClientSettleTimeout.TotalSeconds * Stopwatch.Frequency);
        while (!capabilities.SupportsRealInput && Stopwatch.GetTimestamp() < deadline)
        {
            await Delay(ClientSettlePollInterval, cancellationToken).ConfigureAwait(false);
            capabilities = await channel.GetCapabilitiesAsync(cancellationToken).ConfigureAwait(false);
        }

        return capabilities;
    }

    /// <summary>
    /// Refuses a command whose required capability the guest does not have.
    /// </summary>
    /// <remarks>
    /// Checked against what the guest reports rather than inferred from the provider name, which is
    /// what lets a future backend reuse this unchanged.
    /// <para>
    /// The capability consulted is <see cref="ExecutionTargetCapabilities.SupportsRealInput"/>, not
    /// <see cref="ExecutionTargetCapabilities.SupportsInteractiveDesktop"/>. Those differ in exactly
    /// the case that matters: a closed Sandbox client leaves the guest session and UI Automation
    /// working — so an interactive desktop is still reported — while real input and Windows Graphics
    /// Capture stop. Gating on the wrong one would admit foreground commands that then report input
    /// they never delivered.
    /// </para>
    /// <para>
    /// This is still capability, not readiness. A command that delivers input re-verifies
    /// immediately beforehand, because the user can disconnect between this check and the keystroke.
    /// </para>
    /// </remarks>
    private static void EnsureCapable(PrepareTargetOptions options, ExecutionTargetCapabilities capabilities)
    {
        if (!options.RequireInteractiveDesktop)
        {
            return;
        }

        if (capabilities.SupportsRealInput)
        {
            return;
        }

        throw ExecutionTargetException.Create(
            capabilities.SupportsInteractiveDesktop
                ? ExecutionTargetErrorCodes.InputNotReady
                : ExecutionTargetErrorCodes.NoInteractiveSession,
            capabilities.SupportsInteractiveDesktop
                ? "The Windows Sandbox window is disconnected, so real input and screen capture are unavailable."
                : "The execution target has no interactive desktop, so this command cannot run there.",
            userAction: SandboxWindowRecovery.WaitAction);
    }
}
