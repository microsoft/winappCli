// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using WinApp.Cli.ConsoleTasks;
using WinApp.Cli.Helpers;
using WinApp.Cli.Models;
using WinApp.Cli.Services;

namespace WinApp.Cli.Tests;

/// <summary>
/// Fake MSIX service that returns predictable identity results without performing real operations.
/// </summary>
internal class FakeMsixService : IMsixService
{
    public MsixIdentityResult FakeIdentityResult { get; set; } = new("TestPackage", "CN=TestPublisher", "TestApp");
    public List<(string ManifestPath, bool Clean)> AddLooseLayoutCalls { get; } = [];
    public List<(string InputDirectory, string OutputDirectory)> AddLooseLayoutDirectoryCalls { get; } = [];
    public List<(string? RuntimeArch, string? ProjectFile, string? Framework, bool NoRestore)> AddLooseLayoutRuntimeCalls { get; } = [];

    /// <summary>Records the <c>selfContained</c> flag passed to each <see cref="AddLooseLayoutIdentityAsync"/> call.</summary>
    public List<bool> AddLooseLayoutSelfContainedCalls { get; } = [];

    /// <summary>Records the <c>executable</c> passed to each <see cref="AddLooseLayoutIdentityAsync"/> call.</summary>
    public List<string?> AddLooseLayoutExecutableCalls { get; } = [];

    /// <summary>Records the <c>projectAssetsFile</c> passed to each <see cref="AddLooseLayoutIdentityAsync"/> call.</summary>
    public List<string?> AddLooseLayoutAssetsFileCalls { get; } = [];

    /// <summary>Records the RID passed alongside the assets file to each <see cref="AddLooseLayoutIdentityAsync"/> call.</summary>
    public List<string?> AddLooseLayoutRuntimeIdentifierCalls { get; } = [];
    public List<string?> AddLooseLayoutRecipeCalls { get; } = [];

    /// <summary>Records the identity options passed to each layout call (local and target).</summary>
    public List<DevelopmentIdentityOptions?> DevelopmentIdentityCalls { get; } = [];

    /// <summary>Records the <c>projectAssetsFile</c> passed to each <see cref="EnsureWindowsAppRuntimeInstalledAsync"/> call.</summary>
    public List<string?> EnsureRuntimeInstalledAssetsFileCalls { get; } = [];

    /// <summary>Records the Windows App SDK package folder passed to each <see cref="EnsureWindowsAppRuntimeInstalledAsync"/> call.</summary>
    public List<string?> EnsureRuntimeInstalledPackageDirCalls { get; } = [];

    /// <summary>Records the <c>ensureExecutionAlias</c> flag passed to each <see cref="AddLooseLayoutIdentityAsync"/> call.</summary>
    public List<bool> AddLooseLayoutEnsureAliasCalls { get; } = [];
    public List<InspectorAliasRequest?> AddLooseLayoutInspectorRequests { get; } = [];
    public List<(string? ProjectFile, string? Architecture, string? Framework, bool NoRestore)> EnsureRuntimeInstalledCalls { get; } = [];
    public List<(string? EntryPoint, string? ManifestPath, bool NoInstall, bool KeepIdentity)> AddSparseIdentityCalls { get; } = [];
    public Exception? ExceptionToThrow { get; set; }

    /// <summary>When set, <see cref="AddSparseIdentityAsync"/> throws this exception.</summary>
    public Exception? SparseExceptionToThrow { get; set; }

    /// <summary>
    /// When set, <see cref="EnsureWindowsAppRuntimeInstalledAsync"/> throws this to exercise the
    /// unpackaged run's runtime-prep failure path (abort with a non-zero exit, no launch). Kept
    /// separate from <see cref="ExceptionToThrow"/> so identity vs runtime-prep failures are isolated.
    /// </summary>
    public Exception? EnsureRuntimeInstalledException { get; set; }

    /// <summary>Records the input folder passed to each <see cref="CreateMsixPackageAsync"/> call.</summary>
    public List<DirectoryInfo> CreatePackageCalls { get; } = [];

    /// <summary>Captured arguments of the most recent <see cref="CreateMsixPackageAsync"/> call, so
    /// project-mode tests can assert the build output + project-context parameters were threaded.</summary>
    public sealed record CreatePackageArgs(
        DirectoryInfo InputFolder,
        FileInfo? ProjectFile,
        string? Framework,
        bool NoRestore,
        string? TargetArch,
        bool SelfContained,
        bool RuntimeAlreadyBundled,
        FileInfo? ManifestPath,
        PackageGraphSource? PackageGraph = null,
        bool AutoSign = false,
        string? TimestampUrl = null,
        FileInfo? AppxRecipe = null,
        string? Executable = null,
        DirectoryInfo? WindowsAppSdkPackageDirectory = null);

    /// <summary>The most recent <see cref="CreateMsixPackageAsync"/> call's captured arguments, or null.</summary>
    public CreatePackageArgs? LastCreatePackageArgs { get; private set; }

    /// <summary>Controls the <c>Signed</c> flag returned by <see cref="CreateMsixPackageAsync"/>.</summary>
    public bool PackageSigned { get; set; }

    /// <summary>When set, <see cref="CreateMsixPackageAsync"/> throws this exception.</summary>
    public Exception? PackageExceptionToThrow { get; set; }

    /// <summary>Records the input folders passed to each <see cref="CreateMsixBundleAsync"/> call.</summary>
    public List<DirectoryInfo[]> CreateBundleCalls { get; } = [];

    /// <summary>The <c>version</c> passed to every package, bundle, sparse, and native-delivery call, in call order.</summary>
    public List<MsixVersion?> VersionCalls { get; } = [];

    /// <summary>Controls the <c>Signed</c> flag returned by <see cref="CreateMsixBundleAsync"/>.</summary>
    public bool BundleSigned { get; set; }

    /// <summary>When set, <see cref="CreateMsixBundleAsync"/> throws this exception.</summary>
    public Exception? BundleExceptionToThrow { get; set; }

    /// <summary>
    /// Invoked inside <see cref="AddLooseLayoutIdentityAsync"/>, before it returns. Lets a test simulate
    /// the side effect real registration has — the package becoming visible to
    /// <c>IPackageRegistrationService.FindDevPackages</c> — so code that must observe state BEFORE
    /// registration can be told apart from code that reads it afterwards.
    /// </summary>
    public Action? OnAddLooseLayout { get; set; }

    public Task<MsixIdentityResult> AddLooseLayoutIdentityAsync(
        FileInfo appxManifestPath,
        DirectoryInfo inputDirectory,
        DirectoryInfo outputAppXDirectory,
        TaskContext taskContext,
        LayoutReconciliation reconciliation,
        bool clean = false,
        string? executable = null,
        string? runtimeArch = null,
        FileInfo? projectFile = null,
        string? framework = null,
        bool noRestore = false,
        bool selfContained = false,
        bool ensureExecutionAlias = false,
        PackageGraphSource? packageGraph = null,
        InspectorAliasRequest? inspectorAlias = null,
        FileInfo? appxRecipe = null,
        DevelopmentIdentityOptions? developmentIdentity = null,
        CancellationToken cancellationToken = default)
    {
        DevelopmentIdentityCalls.Add(developmentIdentity);
        AddLooseLayoutCalls.Add((appxManifestPath.FullName, clean));
        AddLooseLayoutDirectoryCalls.Add((inputDirectory.FullName, outputAppXDirectory.FullName));
        LayoutReconciliations.Add(reconciliation);
        AddLooseLayoutRuntimeCalls.Add((runtimeArch, projectFile?.FullName, framework, noRestore));
        AddLooseLayoutSelfContainedCalls.Add(selfContained);
        AddLooseLayoutExecutableCalls.Add(executable);
        AddLooseLayoutEnsureAliasCalls.Add(ensureExecutionAlias);
        AddLooseLayoutInspectorRequests.Add(inspectorAlias);
        AddLooseLayoutAssetsFileCalls.Add(packageGraph?.AssetsFile.FullName);
        AddLooseLayoutRuntimeIdentifierCalls.Add(packageGraph?.RuntimeIdentifier);
        AddLooseLayoutRecipeCalls.Add(appxRecipe?.FullName);
        if (ExceptionToThrow != null)
        {
            throw ExceptionToThrow;
        }
        OnAddLooseLayout?.Invoke();
        return Task.FromResult(FakeIdentityResult);
    }

    /// <summary>
    /// The ownership each loose-layout call was made with, in order. This is how a caller says
    /// whether the directory is winapp's to prune, so it is worth asserting on.
    /// </summary>
    public List<LayoutReconciliation> LayoutReconciliations { get; } = [];

    public bool EnsureRuntimeInstalledResult { get; set; } = true;

    /// <summary>Records each <see cref="MaterializeLooseLayoutAsync"/> call's manifest and output folder.</summary>
    public List<(string Manifest, string OutputDirectory)> MaterializeLooseLayoutCalls { get; } = [];

    /// <inheritdoc/>
    public Task<MsixIdentityResult> MaterializeLooseLayoutAsync(
        FileInfo appxManifestPath,
        DirectoryInfo inputDirectory,
        DirectoryInfo outputAppXDirectory,
        TaskContext taskContext,
        LayoutReconciliation reconciliation,
        string? executable = null,
        FileInfo? projectFile = null,
        string? framework = null,
        bool noRestore = false,
        bool selfContained = false,
        bool ensureExecutionAlias = false,
        PackageGraphSource? packageGraph = null,
        FileInfo? appxRecipe = null,
        DevelopmentIdentityOptions? developmentIdentity = null,
        CancellationToken cancellationToken = default)
    {
        DevelopmentIdentityCalls.Add(developmentIdentity);
        MaterializeLooseLayoutCalls.Add((appxManifestPath.FullName, outputAppXDirectory.FullName));
        LayoutReconciliations.Add(reconciliation);
        AddLooseLayoutRecipeCalls.Add(appxRecipe?.FullName);
        if (ExceptionToThrow != null)
        {
            throw ExceptionToThrow;
        }
        return Task.FromResult(FakeIdentityResult);
    }

    public Task<bool> EnsureWindowsAppRuntimeInstalledAsync(
        FileInfo? projectFile,
        string? architecture,
        string? framework,
        bool noRestore,
        TaskContext taskContext,
        PackageGraphSource? packageGraph = null,
        DirectoryInfo? windowsAppSdkPackageDirectory = null,
        CancellationToken cancellationToken = default)
    {
        EnsureRuntimeInstalledAssetsFileCalls.Add(packageGraph?.AssetsFile.FullName);
        EnsureRuntimeInstalledPackageDirCalls.Add(windowsAppSdkPackageDirectory?.FullName);
        EnsureRuntimeInstalledCalls.Add((projectFile?.FullName, architecture, framework, noRestore));
        if (EnsureRuntimeInstalledException != null)
        {
            throw EnsureRuntimeInstalledException;
        }
        return Task.FromResult(EnsureRuntimeInstalledResult);
    }

    public Task<MsixIdentityResult> AddSparseIdentityAsync(
        string? entryPointPath,
        FileInfo appxManifestPath,
        bool noInstall,
        bool keepIdentity,
        TaskContext taskContext,
        CancellationToken cancellationToken = default)
    {
        AddSparseIdentityCalls.Add((entryPointPath, appxManifestPath?.FullName, noInstall, keepIdentity));
        if (SparseExceptionToThrow != null)
        {
            throw SparseExceptionToThrow;
        }
        return Task.FromResult(FakeIdentityResult);
    }

    public List<(string ManifestPath, bool AutoSign)> CreateSparseIdentityCalls { get; } = [];
    public List<(string Target, string ManifestPath)> EmbedIdentityCalls { get; } = [];

    public Task<CreateMsixPackageResult> CreateSparseIdentityPackageAsync(
        FileInfo manifestPath,
        FileSystemInfo? outputPath,
        TaskContext taskContext,
        bool autoSign = false,
        FileInfo? certificatePath = null,
        string certificatePassword = "password",
        bool generateDevCert = false,
        bool installDevCert = false,
        string? publisher = null,
        IfExists certIfExists = IfExists.Overwrite,
        MsixVersion? version = null,
        CancellationToken cancellationToken = default)
    {
        CreateSparseIdentityCalls.Add((manifestPath.FullName, autoSign));
        VersionCalls.Add(version);
        if (ExceptionToThrow != null)
        {
            throw ExceptionToThrow;
        }
        return Task.FromResult(new CreateMsixPackageResult(new FileInfo("fake.identity.msix"), autoSign));
    }

    public Task<MsixIdentityResult> EmbedIdentityAsync(
        FileInfo target,
        FileInfo manifestPath,
        TaskContext taskContext,
        CancellationToken cancellationToken = default)
    {
        EmbedIdentityCalls.Add((target.FullName, manifestPath.FullName));
        if (ExceptionToThrow != null)
        {
            throw ExceptionToThrow;
        }
        return Task.FromResult(FakeIdentityResult);
    }

    public Task<CreateMsixPackageResult> CreateMsixPackageAsync(
        DirectoryInfo inputFolder,
        FileSystemInfo? outputPath,
        TaskContext taskContext,
        string? packageName = null,
        bool skipPri = false,
        bool autoSign = false,
        FileInfo? certificatePath = null,
        string certificatePassword = "password",
        bool generateDevCert = false,
        bool installDevCert = false,
        string? publisher = null,
        FileInfo? manifestPath = null,
        bool selfContained = false,
        string? executable = null,
        FileInfo? projectFile = null,
        string? framework = null,
        bool noRestore = false,
        PackageGraphSource? packageGraph = null,
        string? targetArch = null,
        bool runtimeAlreadyBundled = false,
        string? timestampUrl = null,
        FileInfo? appxRecipe = null,
        DirectoryInfo? windowsAppSdkPackageDirectory = null,
        IfExists certIfExists = IfExists.Overwrite,
        MsixVersion? version = null,
        CancellationToken cancellationToken = default)
    {
        CreatePackageCalls.Add(inputFolder);
        VersionCalls.Add(version);
        LastCreatePackageArgs = new CreatePackageArgs(
            inputFolder, projectFile, framework, noRestore, targetArch, selfContained, runtimeAlreadyBundled, manifestPath, packageGraph, autoSign, timestampUrl, appxRecipe, executable, windowsAppSdkPackageDirectory);
        if (PackageExceptionToThrow != null)
        {
            throw PackageExceptionToThrow;
        }
        return Task.FromResult(new CreateMsixPackageResult(new FileInfo("fake.msix"), PackageSigned));
    }

    /// <summary>Captured arguments of the most recent <see cref="DeliverNativeMsixAsync"/> call.</summary>
    public sealed record DeliverNativeArgs(FileInfo ProducedMsix, FileInfo? Output, string? Name, bool AutoSign, FileInfo? CertPath, string? Publisher);

    public List<DeliverNativeArgs> DeliverNativeMsixCalls { get; } = [];

    public Task<CreateMsixPackageResult> DeliverNativeMsixAsync(
        FileInfo producedMsix,
        FileInfo? output,
        string? name,
        TaskContext taskContext,
        bool autoSign = false,
        FileInfo? certPath = null,
        string certPassword = "password",
        bool generateDevCert = false,
        bool installDevCert = false,
        string? publisher = null,
        string? timestampUrl = null,
        IfExists certIfExists = IfExists.Overwrite,
        MsixVersion? version = null,
        CancellationToken cancellationToken = default)
    {
        DeliverNativeMsixCalls.Add(new DeliverNativeArgs(producedMsix, output, name, autoSign, certPath, publisher));
        VersionCalls.Add(version);
        if (PackageExceptionToThrow != null)
        {
            throw PackageExceptionToThrow;
        }
        var delivered = output is { } o && string.Equals(o.Extension, ".msix", StringComparison.OrdinalIgnoreCase)
            ? o
            : new FileInfo(Path.Combine(output?.FullName ?? Directory.GetCurrentDirectory(), name is { Length: > 0 } ? $"{name}.msix" : producedMsix.Name));
        return Task.FromResult(new CreateMsixPackageResult(delivered, autoSign && PackageSigned));
    }

    /// <summary>Captured arguments of the most recent <see cref="CreateBundleFromPackagesAsync"/> call.</summary>
    public sealed record BundleFromPackagesArgs(IReadOnlyList<FileInfo> Slices, FileInfo? Output, string? Name, bool AutoSign);

    public List<BundleFromPackagesArgs> CreateBundleFromPackagesCalls { get; } = [];

    public Task<CreateMsixBundleResult> CreateBundleFromPackagesAsync(
        IReadOnlyList<FileInfo> sliceMsixFiles,
        FileInfo? output,
        string? name,
        TaskContext taskContext,
        bool autoSign = false,
        FileInfo? certPath = null,
        string certPassword = "password",
        bool generateDevCert = false,
        bool installDevCert = false,
        string? publisher = null,
        string? timestampUrl = null,
        IfExists certIfExists = IfExists.Overwrite,
        MsixVersion? version = null,
        CancellationToken cancellationToken = default)
    {
        CreateBundleFromPackagesCalls.Add(new BundleFromPackagesArgs(sliceMsixFiles, output, name, autoSign));
        VersionCalls.Add(version);
        if (PackageExceptionToThrow != null)
        {
            throw PackageExceptionToThrow;
        }
        var bundle = output is { } o && string.Equals(o.Extension, ".msixbundle", StringComparison.OrdinalIgnoreCase)
            ? o
            : new FileInfo(Path.Combine(output?.FullName ?? Directory.GetCurrentDirectory(), $"{name ?? "App"}.msixbundle"));
        return Task.FromResult(new CreateMsixBundleResult(bundle, autoSign && PackageSigned, []));
    }

    public Task<CreateMsixBundleResult> CreateMsixBundleAsync(
        DirectoryInfo[] inputFolders,
        FileSystemInfo? outputPath,
        TaskContext taskContext,
        string? packageName = null,
        bool skipPri = false,
        bool autoSign = false,
        FileInfo? certificatePath = null,
        string certificatePassword = "password",
        bool generateDevCert = false,
        bool installDevCert = false,
        string? publisher = null,
        FileInfo? manifestPath = null,
        bool selfContained = false,
        string? executable = null,
        IfExists certIfExists = IfExists.Overwrite,
        MsixVersion? version = null,
        CancellationToken cancellationToken = default)
    {
        CreateBundleCalls.Add(inputFolders);
        VersionCalls.Add(version);
        if (BundleExceptionToThrow != null)
        {
            throw BundleExceptionToThrow;
        }
        return Task.FromResult(new CreateMsixBundleResult(new FileInfo("fake.msixbundle"), BundleSigned, []));
    }
}
