using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.AccessAndAdministrativeHistory.WorkspaceHistory.Contracts;
using OpenKern.Components.WorkflowAndDelivery.CheckDelivery.Contracts;
using OpenKern.Components.WorkflowAndDelivery.Destinations.Contracts;
using OpenKern.Components.WorkflowAndDelivery.Destinations.DataAccess;
using OpenKern.Components.WorkflowAndDelivery.NotificationDelivery.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;
using OpenKern.CrossCutting.ErrorHandling;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.WorkflowAndDelivery.Destinations.Business;

internal sealed class DestinationAdministration(SerializableWrite transaction) : IDestinationAdministration
{
    public Task<IReadOnlyList<BoundDestination>> ListAsync(Guid workspaceId, CancellationToken ct)
    {
        return transaction.RunAsync<DestinationCommands, IReadOnlyList<BoundDestination>>(
            (op, token) => op.ListAsync(workspaceId, token), ct);
    }

    public Task<IReadOnlyList<DestinationConnection>> ConnectionsAsync(Guid workspaceId, CancellationToken ct) =>
        transaction.RunAsync<DestinationCommands, IReadOnlyList<DestinationConnection>>(
            (op, token) => op.ConnectionsAsync(workspaceId, token), ct);

    public Task<DestinationConnection> SaveAsync(Guid workspaceId, SaveConnection input, CancellationToken ct) =>
        transaction.RunAsync<DestinationCommands, DestinationConnection>(
            (op, token) => op.SaveAsync(workspaceId, input, token), ct);

    public Task ResetAsync(Guid workspaceId, ResetConnection input, CancellationToken ct) =>
        transaction.RunAsync<DestinationCommands, bool>((op, token) => op.ResetAsync(workspaceId, input, token), ct);

    public Task<BoundDestination> BindAsync(Guid workspaceId, BindDestination binding, CancellationToken ct)
    {
        return transaction.RunAsync<DestinationCommands, BoundDestination>(
            (op, token) => op.BindAsync(workspaceId, binding, token), ct);
    }
}

internal sealed partial class DestinationCommands(
    IDestinationStore store,
    IDefinitionVersions versions,
    IWorkspaceAccess access,
    DestinationCatalog catalog,
    ICheckOutbox checks,
    INotificationOutbox notifications,
    IWorkspaceHistoryWriter history)
{
    private async Task<ActiveDefinition> AuthorizeAsync(Guid workspaceId, CancellationToken ct)
    {
        return await versions.GetAuthorizedAsync(workspaceId, "manageDestinations", ct)
               ?? throw new WorkspaceProblemException(409, "definition_inactive",
                   "Activate the workspace before managing application bindings.");
    }

    public async Task<IReadOnlyList<BoundDestination>> ListAsync(Guid workspaceId, CancellationToken ct)
    {
        await AuthorizeAsync(workspaceId, ct);
        var bindings = await store.ListAsync(workspaceId, ct);
        return catalog.DirectNames(workspaceId).Union(bindings.Keys, StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Select(name =>
            {
                var row = bindings.GetValueOrDefault(name);
                return new BoundDestination(name, row?.ProtectedConnection is null ? row?.TargetProfile : null,
                    catalog.Effective(workspaceId, name, row) is not null);
            }).ToArray();
    }

    public async Task<BoundDestination> BindAsync(Guid workspaceId, BindDestination binding, CancellationToken ct)
    {
        var live = await AuthorizeAsync(workspaceId, ct);
        if (string.IsNullOrWhiteSpace(binding.Name) || string.IsNullOrWhiteSpace(binding.TargetProfile) ||
            binding.Name.Contains('\0') || catalog.Resolve(workspaceId, binding.Name, binding.TargetProfile) is null)
            throw new WorkspaceProblemException(422, "invalid_binding",
                "Supply a destination name and a configured target profile in this workspace.");
        if (!access.CanManageConnections && (await store.FindAsync(workspaceId, binding.Name, ct))?.ProtectedConnection is not null)
            throw ConnectionPermissionRequired();

        if (await store.BindProfileAsync(workspaceId, binding.Name, binding.TargetProfile, ct))
        {
            await RebindAsync(workspaceId, binding.Name, ct);
            history.RecordDeliveryOperation(workspaceId, live.Version, "destination_bound", null,
                new DeliveryAudit(binding.Name, TargetProfile: binding.TargetProfile));
        }

        return new BoundDestination(binding.Name, binding.TargetProfile, true);
    }
}