// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

namespace UwpMigration.Mechanical;

public sealed record MigrationRequest(
    DirectoryInfo Source,
    DirectoryInfo Output,
    string? Name = null,
    Guid? PackageIdentity = null,
    bool PortableReport = false)
{
    public DirectoryInfo? SourceWorkspace { get; init; }
}
