using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Contracts;

public interface IAttemptQueries
{
    Task<PendingMove?> CurrentAsync(Guid workspaceId, Guid documentId, string? language, CancellationToken ct);
    Task<IReadOnlyList<AttemptDetails>> ListAsync(Guid workspaceId, Guid documentId, CancellationToken ct);
    Task<AttemptDetails> GetAsync(Guid workspaceId, Guid documentId, Guid attemptId, CancellationToken ct);

    Task<AttemptCancellationResult>
        CancelAsync(Guid workspaceId, Guid documentId, Guid attemptId, CancellationToken ct);
}

public sealed record ProposedCheck(
    Guid CheckId,
    Guid AttemptId,
    Guid DocumentId,
    string TransactionId,
    string SourceState,
    string TargetState,
    IReadOnlyDictionary<string, JsonElement> Fields)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, Guid[]>? RestrictedReferences { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, Guid[]>? DeletedReferenceIds { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? DeletedReferences { get; init; }
}

public interface ICheckReader
{
    Task<ProposedCheck> GetAsync(Guid workspaceId, Guid checkId, CancellationToken ct);
}