using System.Text.Json;
using System.Text.Json.Serialization;
using OpenKern.Components.AccessAndAdministrativeHistory.RoleAssignments.Contracts;
using OpenKern.Components.DocumentsAndRelationships.DocumentValidation.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Contracts;

public sealed record ProposalPreview(
    Guid ProposalId,
    int? BaseVersion,
    JsonElement Definition,
    bool Ready,
    IReadOnlyList<string> MissingDestinations)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? AppliedVersion { get; init; }

    public IReadOnlyList<RetiringField> RetiringFields { get; init; } = [];
    public IReadOnlyList<RoleAssignment> AffectedAssignments { get; init; } = [];
    public string Revision { get; init; } = "";
    public int? ActiveVersion { get; init; }
    public bool CanApply { get; init; }
    public required bool HasAdminMapping { get; init; }
    public IReadOnlyList<BackfillPeople> BackfillPeople { get; init; } = [];
    public IReadOnlyList<FieldBackfill> Backfills { get; init; } = [];
    public IReadOnlyList<StateMapping> PreviousMappings { get; init; } = [];
    public IReadOnlyList<StateMapping> Mappings { get; init; } = [];
    public IReadOnlyList<DefinitionIssue> DefinitionIssues { get; init; } = [];
    public IReadOnlyList<MigrationDocumentDiagnostic> Diagnostics { get; init; } = [];
}

public sealed record BackfillPeople(string TypeId, string FieldId, IReadOnlyDictionary<string, string> Choices);

public sealed record RetiringField(string TypeId, string FieldId);

public sealed record PendingProposal(Guid ProposalId, int? BaseVersion);

public sealed record DefinitionChangePreview(
    int BaseVersion,
    bool Ready,
    bool HasAdminMapping,
    IReadOnlyList<string> MissingDestinations,
    IReadOnlyList<RetiringField> RetiringFields,
    IReadOnlyList<DefinitionIssue> DefinitionIssues,
    IReadOnlyList<MigrationDocumentDiagnostic> Diagnostics,
    int DiagnosticCount);
