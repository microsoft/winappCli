// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using UwpMigration.Contracts;

namespace UwpMigration.Mechanical;

internal static class MigrationReportPreparation
{
    internal static void Prepare(MigrationReport report)
    {
        report.SchemaVersion = MigrationReport.CurrentSchemaVersion;
        report.Summary ??= new MigrationSummary();
        report.Transforms ??= [];
        MigrationTodoValidator.ValidateAndNormalize(report.Todos);
        report.DependencyAnalysis ??= new MigrationDependencyAnalysis();
        report.ActivationAnalysis ??= new MigrationActivationAnalysis();
        report.ProjectItemDecisions ??= [];
        report.MechanicalVerification ??= new MigrationMechanicalVerification();
        report.MechanicalVerification.Inventory ??= new MigrationFileInventory();
        report.MechanicalVerification.ProjectItems ??= new MigrationProjectItemVerification();
        report.MechanicalVerification.ActivationContracts ??= new MigrationActivationVerification();
        report.MechanicalVerification.TargetProjectGraph ??= new MigrationTargetProjectGraphVerification();
        report.MechanicalVerification.ProjectItems.ReviewRequiredItems ??= [];
        report.MechanicalVerification.ProjectItems.DecisionRequiredItems ??= [];
        if (report.MechanicalVerification.ProjectItems.DecisionRequiredItems.Count == 0
            && report.MechanicalVerification.ProjectItems.ReviewRequiredItems.Count > 0)
        {
            report.MechanicalVerification.ProjectItems.DecisionRequiredItems =
                [.. report.MechanicalVerification.ProjectItems.ReviewRequiredItems];
        }
        if (report.MechanicalVerification.ProjectItems.ReviewRequiredItems.Count == 0
            && report.MechanicalVerification.ProjectItems.DecisionRequiredItems.Count > 0)
        {
            report.MechanicalVerification.ProjectItems.ReviewRequiredItems =
                [.. report.MechanicalVerification.ProjectItems.DecisionRequiredItems];
        }
        foreach (var item in report.MechanicalVerification.ProjectItems
            .DecisionRequiredItems
            .Concat(report.MechanicalVerification.ProjectItems.ReviewRequiredItems)
            .DistinctBy(item => item.Id, StringComparer.OrdinalIgnoreCase))
        {
            item.ItemOperation = string.IsNullOrWhiteSpace(item.ItemOperation)
                ? "Include"
                : item.ItemOperation;
            item.ItemSpec = string.IsNullOrWhiteSpace(item.ItemSpec)
                ? item.Include
                : item.ItemSpec;
        }
        report.MechanicalVerification.TargetProjectGraph.NestedProjects ??= [];
        report.MechanicalVerification.TargetProjectGraph.Issues ??= [];
        foreach (var issue in report.MechanicalVerification.TargetProjectGraph.Issues)
        {
            issue.ItemKinds ??= [];
            issue.SamplePaths ??= [];
            issue.GeneratedPaths ??= [];
        }
        foreach (var decision in report.ProjectItemDecisions)
        {
            decision.EvidenceFiles ??= [];
            decision.Verification ??= new MigrationProjectItemDecisionVerification();
            decision.Verification.ProjectEvidence ??= [];
        }
    }
}
