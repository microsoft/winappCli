// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

namespace WinApp.Cli.Models;

/// <summary>
/// Root model for the JSON output of `dotnet list package --format json`.
/// </summary>
public record DotNetPackageListJson(List<DotNetProject> Projects)
{
    /// <summary>
    /// True when the Windows App SDK version was read from the app itself, so only that exact version's
    /// runtime may be used, never another version that happens to be in the NuGet cache.
    /// </summary>
    [JsonIgnore]
    public bool RequireExactRuntime { get; init; }
}

public record DotNetProject(List<DotNetFramework> Frameworks);

public record DotNetFramework(string Framework, List<DotNetPackage> TopLevelPackages, List<DotNetPackage> TransitivePackages);

public record DotNetPackage(string Id, string RequestedVersion, string ResolvedVersion);
