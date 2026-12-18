// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using UwpMigration.Contracts;

namespace UwpMigration.Enforcement;

internal static class TodoCompletionContract
{
    internal static bool IsMechanicalCheck(MigrationCompletionCheck check) =>
        check.VerificationKind == "target-uwp-compatibility" ||
        check.VerificationKind == "report-field" &&
            check.Target == "mechanicalVerification.targetProjectGraph.status";
}
