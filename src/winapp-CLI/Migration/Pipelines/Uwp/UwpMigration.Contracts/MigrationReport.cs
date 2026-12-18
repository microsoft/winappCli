// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

namespace UwpMigration.Contracts;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class MigrationReport
{
    public const string CurrentSchemaVersion = MigrationContractVersions.MechanicalReport;

    [JsonRequired, JsonPropertyName("schemaVersion")]
    public string SchemaVersion { get; set; } = CurrentSchemaVersion;

    [JsonPropertyName("status")]
    public string Status { get; set; } = "mechanical-migration-complete";

    [JsonPropertyName("source")]
    public required MigrationProject Source { get; set; }

    [JsonPropertyName("target")]
    public required MigrationProject Target { get; set; }

    [JsonPropertyName("summary")]
    public MigrationSummary Summary { get; set; } = new();

    [JsonPropertyName("transforms")]
    public List<MigrationTransform> Transforms { get; set; } = [];

    [JsonPropertyName("todos")]
    public List<MigrationTodo> Todos { get; set; } = [];

    [JsonPropertyName("dependencyAnalysis")]
    public MigrationDependencyAnalysis DependencyAnalysis { get; set; } = new();

    [JsonPropertyName("activationAnalysis")]
    public MigrationActivationAnalysis ActivationAnalysis { get; set; } = new();

    [JsonPropertyName("projectItemDecisions")]
    public List<MigrationProjectItemDecision> ProjectItemDecisions { get; set; } = [];

    [JsonPropertyName("mechanicalVerification")]
    public MigrationMechanicalVerification MechanicalVerification { get; set; } = new();
}

public sealed class MigrationActivationAnalysis
{
    [JsonPropertyName("status")]
    public string Status { get; set; } = "not-run";

    [JsonPropertyName("sourceManifest")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceManifest { get; set; }

    [JsonPropertyName("targetManifest")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TargetManifest { get; set; }

    [JsonPropertyName("contracts")]
    public List<MigrationActivationContract> Contracts { get; set; } = [];

    [JsonPropertyName("issues")]
    public List<MigrationActivationIssue> Issues { get; set; } = [];
}

public sealed class MigrationActivationContract
{
    [JsonPropertyName("id")]
    public required string Id { get; set; }

    [JsonPropertyName("category")]
    public required string Category { get; set; }

    [JsonPropertyName("sourceLocation")]
    public required MigrationLocation SourceLocation { get; set; }

    [JsonPropertyName("sourceSchema")]
    public required string SourceSchema { get; set; }

    [JsonPropertyName("protocolName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ProtocolName { get; set; }

    [JsonPropertyName("associationName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AssociationName { get; set; }

    [JsonPropertyName("supportedFileTypes")]
    public List<MigrationActivationFileType> SupportedFileTypes { get; set; } = [];

    [JsonPropertyName("displayName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DisplayName { get; set; }

    [JsonPropertyName("logo")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Logo { get; set; }

    [JsonPropertyName("desiredView")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DesiredView { get; set; }

    [JsonPropertyName("returnResults")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ReturnResults { get; set; }

    [JsonPropertyName("multiSelectModel")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MultiSelectModel { get; set; }

    [JsonPropertyName("migrationStatus")]
    public string MigrationStatus { get; set; } = "review-required";

    [JsonPropertyName("targetSchema")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TargetSchema { get; set; }

    [JsonPropertyName("targetLocation")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MigrationLocation? TargetLocation { get; set; }

    [JsonPropertyName("verificationStatus")]
    public string VerificationStatus { get; set; } = "not-run";

    [JsonPropertyName("verificationReason")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? VerificationReason { get; set; }
}

public sealed class MigrationActivationFileType
{
    [JsonPropertyName("extension")]
    public required string Extension { get; set; }

    [JsonPropertyName("contentType")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ContentType { get; set; }
}

public sealed class MigrationActivationIssue
{
    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "preparation";

    [JsonPropertyName("reason")]
    public required string Reason { get; set; }

    [JsonPropertyName("severity")]
    public string Severity { get; set; } = "review-required";

    [JsonPropertyName("location")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MigrationLocation? Location { get; set; }

    [JsonPropertyName("contractId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ContractId { get; set; }
}

public sealed class MigrationDependencyAnalysis
{
    [JsonPropertyName("sourceWorkspace")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceWorkspace { get; set; }

    [JsonPropertyName("scope")]
    public string Scope { get; set; } = "static-candidate-declarations";

    [JsonPropertyName("status")]
    public string Status { get; set; } = "not-run";

    [JsonPropertyName("projects")]
    public List<MigrationDependencyProject> Projects { get; set; } = [];

    [JsonPropertyName("packageReferences")]
    public List<MigrationPackageReference> PackageReferences { get; set; } = [];

    [JsonPropertyName("projectReferences")]
    public List<MigrationProjectReference> ProjectReferences { get; set; } = [];

    [JsonPropertyName("issues")]
    public List<MigrationDependencyIssue> Issues { get; set; } = [];
}

public sealed class MigrationDependencyIssue
{
    [JsonPropertyName("kind")]
    public required string Kind { get; set; }

    [JsonPropertyName("sourceProject")]
    public required string SourceProject { get; set; }

    [JsonPropertyName("reason")]
    public required string Reason { get; set; }
}

public sealed class MigrationDependencyProject
{
    [JsonPropertyName("path")]
    public required string Path { get; set; }

    [JsonPropertyName("targetProject")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TargetProject { get; set; }

    [JsonPropertyName("migrationStatus")]
    public string MigrationStatus { get; set; } = "not-migrated";

    [JsonPropertyName("remainingWork")]
    public List<string> RemainingWork { get; set; } = [];

    [JsonPropertyName("inventory")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MigrationFileInventory? Inventory { get; set; }

    [JsonPropertyName("copiedPaths")]
    public List<string> CopiedPaths { get; set; } = [];

    [JsonPropertyName("sharedFileItems")]
    public List<MigrationSharedFileItem> SharedFileItems { get; set; } = [];

    [JsonPropertyName("targetFrameworks")]
    public List<string> TargetFrameworks { get; set; } = [];

    [JsonPropertyName("targetPlatformIdentifier")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TargetPlatformIdentifier { get; set; }

    [JsonPropertyName("targetPlatformVersion")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TargetPlatformVersion { get; set; }

    [JsonPropertyName("targetPlatformMinVersion")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TargetPlatformMinVersion { get; set; }
}

public sealed class MigrationSharedFileItem
{
    [JsonPropertyName("id")]
    public required string Id { get; set; }

    [JsonPropertyName("kind")]
    public required string Kind { get; set; }

    [JsonPropertyName("sourcePath")]
    public required string SourcePath { get; set; }

    [JsonPropertyName("targetPath")]
    public required string TargetPath { get; set; }
}

public sealed class MigrationPackageReference
{
    [JsonPropertyName("id")]
    public required string Id { get; set; }

    [JsonPropertyName("version")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Version { get; set; }

    [JsonPropertyName("sourceProject")]
    public required string SourceProject { get; set; }

    [JsonPropertyName("line")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Line { get; set; }

    [JsonPropertyName("condition")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Condition { get; set; }

    [JsonPropertyName("resolutionStatus")]
    public string ResolutionStatus { get; set; } = "declared";

    [JsonPropertyName("compatibilityStatus")]
    public string CompatibilityStatus { get; set; } = "review-required";
}

public sealed class MigrationProjectReference
{
    [JsonPropertyName("sourceDeclaration")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceDeclaration { get; set; }

    [JsonPropertyName("sourceContext")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceContext { get; set; }

    [JsonPropertyName("include")]
    public required string Include { get; set; }

    [JsonPropertyName("resolvedPath")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ResolvedPath { get; set; }

    [JsonPropertyName("sourceProject")]
    public required string SourceProject { get; set; }

    [JsonPropertyName("line")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Line { get; set; }

    [JsonPropertyName("condition")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Condition { get; set; }

    [JsonPropertyName("resolutionStatus")]
    public string ResolutionStatus { get; set; } = "unresolved";

    [JsonPropertyName("outsideSourceRoot")]
    public bool OutsideSourceRoot { get; set; }

    [JsonPropertyName("compatibilityStatus")]
    public string CompatibilityStatus { get; set; } = "review-required";
}

public sealed class MigrationMechanicalVerification
{
    [JsonPropertyName("status")]
    public string Status { get; set; } = "not-run";

    [JsonPropertyName("inventory")]
    public MigrationFileInventory Inventory { get; set; } = new();

    [JsonPropertyName("legacyNamespaceResiduals")]
    public List<MigrationLocation> LegacyNamespaceResiduals { get; set; } = [];

    [JsonPropertyName("incompatibleUwpResiduals")]
    public List<MigrationUwpResidual> IncompatibleUwpResiduals { get; set; } = [];

    [JsonPropertyName("uninspectedFiles")]
    public int UninspectedFiles { get; set; }

    [JsonPropertyName("projectItems")]
    public MigrationProjectItemVerification ProjectItems { get; set; } = new();

    [JsonPropertyName("activationContracts")]
    public MigrationActivationVerification ActivationContracts { get; set; } = new();

    [JsonPropertyName("targetProjectGraph")]
    public MigrationTargetProjectGraphVerification TargetProjectGraph { get; set; } = new();
}

public sealed class MigrationUwpResidual
{
    [JsonPropertyName("ruleId")]
    public required string RuleId { get; set; }

    [JsonPropertyName("location")]
    public required MigrationLocation Location { get; set; }

    [JsonPropertyName("reason")]
    public required string Reason { get; set; }

    [JsonPropertyName("requiredResolution")]
    public required string RequiredResolution { get; set; }
}

public sealed class MigrationTargetProjectGraphVerification
{
    [JsonPropertyName("scope")]
    public string Scope { get; set; } = "evaluated-context-and-candidate-ownership; not-all-configurations";

    [JsonPropertyName("evaluations")]
    public List<MigrationProjectEvaluation> Evaluations { get; set; } = [];

    [JsonPropertyName("status")]
    public string Status { get; set; } = "not-run";

    [JsonPropertyName("entryProject")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? EntryProject { get; set; }

    [JsonPropertyName("nestedProjects")]
    public List<string> NestedProjects { get; set; } = [];

    [JsonPropertyName("issues")]
    public List<MigrationTargetProjectGraphIssue> Issues { get; set; } = [];
}

public sealed class MigrationProjectEvaluation
{
    [JsonPropertyName("project")]
    public required string Project { get; set; }

    [JsonPropertyName("role")]
    public required string Role { get; set; }

    [JsonPropertyName("properties")]
    public Dictionary<string, string> Properties { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonPropertyName("succeeded")]
    public bool Succeeded { get; set; }
}

public sealed class MigrationTargetProjectGraphIssue
{
    [JsonPropertyName("kind")]
    public required string Kind { get; set; }

    [JsonPropertyName("severity")]
    public string Severity { get; set; } = "error";

    [JsonPropertyName("entryProject")]
    public required string EntryProject { get; set; }

    [JsonPropertyName("nestedProject")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NestedProject { get; set; }

    [JsonPropertyName("nestedDirectory")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NestedDirectory { get; set; }

    [JsonPropertyName("itemKinds")]
    public List<string> ItemKinds { get; set; } = [];

    [JsonPropertyName("samplePaths")]
    public List<string> SamplePaths { get; set; } = [];

    [JsonPropertyName("generatedPaths")]
    public List<string> GeneratedPaths { get; set; } = [];

    [JsonPropertyName("reason")]
    public required string Reason { get; set; }

    [JsonPropertyName("requiredResolution")]
    public required string RequiredResolution { get; set; }
}

public sealed class MigrationActivationVerification
{
    [JsonPropertyName("sourceContracts")]
    public int SourceContracts { get; set; }

    [JsonPropertyName("migratedContracts")]
    public int MigratedContracts { get; set; }

    [JsonPropertyName("verifiedContracts")]
    public int VerifiedContracts { get; set; }

    [JsonPropertyName("reviewRequiredContracts")]
    public int ReviewRequiredContracts { get; set; }

    [JsonPropertyName("missingContracts")]
    public int MissingContracts { get; set; }

    [JsonPropertyName("driftedContracts")]
    public int DriftedContracts { get; set; }

    [JsonPropertyName("issues")]
    public int Issues { get; set; }
}

public sealed class MigrationFileInventory
{
    [JsonPropertyName("coverageStatus")]
    public string CoverageStatus { get; set; } = "complete";

    [JsonPropertyName("uninspectedSourcePaths")]
    public List<string> UninspectedSourcePaths { get; set; } = [];

    [JsonPropertyName("sourceFiles")]
    public int SourceFiles { get; set; }

    [JsonPropertyName("classifiedFiles")]
    public int ClassifiedFiles { get; set; }

    [JsonPropertyName("copiedFiles")]
    public int CopiedFiles { get; set; }

    [JsonPropertyName("preservedReferenceFiles")]
    public int PreservedReferenceFiles { get; set; }

    [JsonPropertyName("intentionallyExcludedFiles")]
    public int IntentionallyExcludedFiles { get; set; }

    [JsonPropertyName("unclassifiedFiles")]
    public List<string> UnclassifiedFiles { get; set; } = [];
}

public sealed class MigrationProjectItemVerification
{
    [JsonPropertyName("sourceItems")]
    public int SourceItems { get; set; }

    [JsonPropertyName("migratedItems")]
    public int MigratedItems { get; set; }

    [JsonPropertyName("accountedItems")]
    public List<MigrationProjectItem> AccountedItems { get; set; } = [];

    [JsonPropertyName("unresolvedItems")]
    public List<MigrationLocation> UnresolvedItems { get; set; } = [];

    [JsonPropertyName("missingTargetItems")]
    public List<MigrationLocation> MissingTargetItems { get; set; } = [];

    [JsonPropertyName("reviewRequiredItems")]
    public List<MigrationReviewRequiredProjectItem> ReviewRequiredItems { get; set; } = [];

    [JsonPropertyName("decisionRequiredItems")]
    public List<MigrationReviewRequiredProjectItem> DecisionRequiredItems { get; set; } = [];

    [JsonPropertyName("verifiedDecisionItems")]
    public int VerifiedDecisionItems { get; set; }

    [JsonPropertyName("acceptedDecisionItems")]
    public int AcceptedDecisionItems { get; set; }

    [JsonPropertyName("accountedDecisionItems")]
    public int AccountedDecisionItems { get; set; }
}

public sealed class MigrationProjectItem
{
    [JsonPropertyName("kind")]
    public required string Kind { get; set; }

    [JsonPropertyName("path")]
    public required string Path { get; set; }

    [JsonPropertyName("requiresProjectEntry")]
    public bool RequiresProjectEntry { get; set; }
}

public sealed class MigrationReviewRequiredProjectItem
{
    [JsonPropertyName("sourceDeclaration")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceDeclaration { get; set; }

    [JsonPropertyName("sourceContext")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceContext { get; set; }

    [JsonPropertyName("id")]
    public required string Id { get; set; }

    [JsonPropertyName("sourceProject")]
    public required string SourceProject { get; set; }

    [JsonPropertyName("sourceLocation")]
    public required MigrationLocation SourceLocation { get; set; }

    [JsonPropertyName("itemType")]
    public required string ItemType { get; set; }

    [JsonPropertyName("include")]
    public required string Include { get; set; }

    [JsonPropertyName("itemOperation")]
    public string ItemOperation { get; set; } = "Include";

    [JsonPropertyName("itemSpec")]
    public string ItemSpec { get; set; } = string.Empty;

    [JsonPropertyName("link")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Link { get; set; }

    [JsonPropertyName("condition")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Condition { get; set; }

    [JsonPropertyName("parentCondition")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ParentCondition { get; set; }

    [JsonPropertyName("metadata")]
    public List<MigrationProjectItemMetadata> Metadata { get; set; } = [];

    [JsonPropertyName("reviewReason")]
    public required string ReviewReason { get; set; }

    [JsonPropertyName("expectedTargetPath")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ExpectedTargetPath { get; set; }
}

public sealed class MigrationProjectItemMetadata
{
    [JsonPropertyName("name")]
    public required string Name { get; set; }

    [JsonPropertyName("value")]
    public required string Value { get; set; }
}

public sealed class MigrationProjectItemDecision
{
    [JsonPropertyName("itemId")]
    public required string ItemId { get; set; }

    [JsonPropertyName("strategy")]
    public required string Strategy { get; set; }

    [JsonPropertyName("targetPath")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TargetPath { get; set; }

    [JsonPropertyName("targetItemType")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TargetItemType { get; set; }

    [JsonPropertyName("evidenceFiles")]
    public List<string> EvidenceFiles { get; set; } = [];

    [JsonPropertyName("rationale")]
    public required string Rationale { get; set; }

    [JsonPropertyName("reasonCode")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ReasonCode { get; set; }

    [JsonPropertyName("verification")]
    public MigrationProjectItemDecisionVerification Verification { get; set; } = new();
}

public sealed class MigrationProjectItemDecisionVerification
{
    [JsonPropertyName("status")]
    public string Status { get; set; } = "not-run";

    [JsonPropertyName("reason")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Reason { get; set; }

    [JsonPropertyName("projectEvidence")]
    public List<MigrationLocation> ProjectEvidence { get; set; } = [];

    [JsonPropertyName("sourceSha256")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceSha256 { get; set; }

    [JsonPropertyName("targetSha256")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TargetSha256 { get; set; }

    [JsonPropertyName("contentMatches")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ContentMatches { get; set; }
}

public sealed class MigrationProject
{
    [JsonPropertyName("root")]
    public required string Root { get; set; }

    [JsonPropertyName("projectFile")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ProjectFile { get; set; }
}

public sealed class MigrationSummary
{
    [JsonPropertyName("copiedFiles")]
    public int CopiedFiles { get; set; }

    [JsonPropertyName("transformOperations")]
    public int TransformOperations { get; set; }

    [JsonPropertyName("todoCategories")]
    public int TodoCategories { get; set; }
}

public sealed class MigrationTransform
{
    [JsonPropertyName("id")]
    public required string Id { get; set; }

    [JsonPropertyName("summary")]
    public required string Summary { get; set; }

    [JsonPropertyName("changedFiles")]
    public int ChangedFiles { get; set; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class MigrationTodo
{
    [JsonPropertyName("id")]
    public required string Id { get; set; }

    [JsonPropertyName("category")]
    public required string Category { get; set; }

    [JsonPropertyName("priority")]
    public required string Priority { get; set; }

    [JsonPropertyName("status")]
    public string Status { get; set; } = "pending";

    [JsonPropertyName("origin")]
    public string Origin { get; set; } = "mechanical";

    [JsonPropertyName("summary")]
    public required string Summary { get; set; }

    [JsonPropertyName("reason")]
    public required string Reason { get; set; }

    [JsonPropertyName("locations")]
    public List<MigrationLocation> Locations { get; set; } = [];

    [JsonPropertyName("affectedStates")]
    public List<string> AffectedStates { get; set; } = [];

    [JsonPropertyName("affectedFeatures")]
    public List<string> AffectedFeatures { get; set; } = [];

    [JsonPropertyName("touchSet")]
    public MigrationTodoTouchSet TouchSet { get; set; } = new();

    [JsonPropertyName("discovery")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MigrationTodoDiscovery? Discovery { get; set; }

    [JsonPropertyName("guidance")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MigrationRepairGuidance? Guidance { get; set; }
}

public sealed class MigrationTodoDiscovery
{
    [JsonPropertyName("phase")]
    public required string Phase { get; set; }

    [JsonPropertyName("signature")]
    public required string Signature { get; set; }

    [JsonPropertyName("evidence")]
    public List<string> Evidence { get; set; } = [];
}

public sealed class MigrationRepairGuidance
{
    [JsonPropertyName("reasonCode")]
    public required string ReasonCode { get; set; }

    [JsonPropertyName("facts")]
    public List<MigrationGuidanceFact> Facts { get; set; } = [];

    [JsonPropertyName("classification")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MigrationGuidanceClassification? Classification { get; set; }

    [JsonPropertyName("mechanicallyAppliedTransforms")]
    public List<MigrationGuidanceTransform> MechanicallyAppliedTransforms { get; set; } = [];

    [JsonPropertyName("candidateStrategiesExhaustive")]
    public bool CandidateStrategiesExhaustive { get; set; }

    [JsonPropertyName("candidateStrategies")]
    public List<MigrationGuidanceStrategy> CandidateStrategies { get; set; } = [];

    [JsonPropertyName("forbiddenShortcuts")]
    public List<string> ForbiddenShortcuts { get; set; } = [];

    [JsonPropertyName("completionConditions")]
    public List<string> CompletionConditions { get; set; } = [];

    [JsonPropertyName("completionChecks")]
    public List<MigrationCompletionCheck> CompletionChecks { get; set; } = [];
}

public sealed class MigrationGuidanceFact
{
    [JsonPropertyName("id")]
    public required string Id { get; set; }

    [JsonPropertyName("summary")]
    public required string Summary { get; set; }

    [JsonPropertyName("authority")]
    public string Authority { get; set; } = "authoritative-detection";

    [JsonPropertyName("locations")]
    public List<MigrationLocation> Locations { get; set; } = [];
}

public sealed class MigrationGuidanceClassification
{
    [JsonPropertyName("status")]
    public required string Status { get; set; }

    [JsonPropertyName("summary")]
    public required string Summary { get; set; }

    [JsonPropertyName("candidates")]
    public List<MigrationClassificationCandidate> Candidates { get; set; } = [];

    [JsonPropertyName("discriminatingTests")]
    public List<string> DiscriminatingTests { get; set; } = [];
}

public sealed class MigrationClassificationCandidate
{
    [JsonPropertyName("type")]
    public required string Type { get; set; }

    [JsonPropertyName("confidence")]
    public required string Confidence { get; set; }

    [JsonPropertyName("reason")]
    public required string Reason { get; set; }
}

public sealed class MigrationGuidanceTransform
{
    [JsonPropertyName("id")]
    public required string Id { get; set; }

    [JsonPropertyName("summary")]
    public required string Summary { get; set; }
}

public sealed class MigrationGuidanceStrategy
{
    [JsonPropertyName("id")]
    public required string Id { get; set; }

    [JsonPropertyName("summary")]
    public required string Summary { get; set; }

    [JsonPropertyName("actions")]
    public List<string> Actions { get; set; } = [];

    [JsonPropertyName("preconditions")]
    public List<string> Preconditions { get; set; } = [];

    [JsonPropertyName("risks")]
    public List<string> Risks { get; set; } = [];
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class MigrationCompletionCheck
{
    [JsonPropertyName("id")]
    public required string Id { get; set; }

    [JsonPropertyName("summary")]
    public required string Summary { get; set; }

    [JsonPropertyName("verificationKind")]
    public required string VerificationKind { get; set; }

    [JsonPropertyName("target")]
    public required string Target { get; set; }

    [JsonPropertyName("expected")]
    public required string Expected { get; set; }
}

public sealed class MigrationTodoTouchSet
{
    [JsonPropertyName("paths")]
    public List<string> Paths { get; set; } = [];

    [JsonPropertyName("projectItems")]
    public List<string> ProjectItems { get; set; } = [];

    [JsonPropertyName("conflictKeys")]
    public List<string> ConflictKeys { get; set; } = [];
}

public sealed class MigrationLocation
{
    [JsonPropertyName("path")]
    public required string Path { get; set; }

    [JsonPropertyName("line")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Line { get; set; }
}
