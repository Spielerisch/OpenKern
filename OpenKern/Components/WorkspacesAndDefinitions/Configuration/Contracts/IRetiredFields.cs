namespace OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;

public interface IRetiredFieldAdministration
{
    Task<IReadOnlyList<RetiredFieldInfo>> ListAsync(Guid workspaceId, CancellationToken ct);

    Task<RetiredFieldInfo> ChangeAccessAsync(Guid workspaceId, string typeId, string fieldId, RetiredFieldAccess policy,
        CancellationToken ct);
}

internal interface IRetiredFields
{
    Task<IReadOnlyList<string>> KnownWorkflowStatesAsync(Guid workspaceId, string typeId, CancellationToken ct);
    Task<IReadOnlyList<RetiredFieldInfo>> ListAsync(Guid workspaceId, CancellationToken ct);
    Task<IReadOnlyList<RetiredFieldInfo>> ForTypeAsync(Guid workspaceId, string typeId, CancellationToken ct);
    Task<RetiredFieldInfo?> FindAsync(Guid workspaceId, string typeId, string fieldId, CancellationToken ct);
    void Add(Guid workspaceId, RetiredFieldInfo field);

    Task SetAccessAsync(Guid workspaceId, string typeId, string fieldId, string[] roles, string[] states,
        bool showRestrictedIds, CancellationToken ct);

    Task MarkPurgedAsync(Guid workspaceId, string typeId, string fieldId, DateTimeOffset at, CancellationToken ct);
}