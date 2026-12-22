using OpenKern.Components.AccessAndAdministrativeHistory.WorkspaceHistory.Contracts;
using OpenKern.Components.WorkflowAndDelivery.Destinations.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;
using OpenKern.CrossCutting.ErrorHandling;

namespace OpenKern.Components.WorkflowAndDelivery.Destinations.Business;

internal sealed partial class DestinationCommands
{
    private async Task<ActiveDefinition> AuthorizeConnectionsAsync(Guid workspaceId, CancellationToken ct)
    {
        var live = await AuthorizeAsync(workspaceId, ct);
        if (!access.CanManageConnections) throw ConnectionPermissionRequired();
        return live;
    }

    private static WorkspaceProblemException ConnectionPermissionRequired() =>
        new(403, "connection_management_forbidden", "Installation permission is required to manage service connections.");

    public async Task<IReadOnlyList<DestinationConnection>> ConnectionsAsync(Guid workspaceId, CancellationToken ct)
    {
        await AuthorizeConnectionsAsync(workspaceId, ct);
        var rows = await store.ListAsync(workspaceId, ct);
        return catalog.DirectNames(workspaceId).Union(rows.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Select(name =>
            {
                var row = rows.GetValueOrDefault(name);
                return Describe(name, catalog.Effective(workspaceId, name, row), row?.ProtectedConnection is not null, row?.Revision);
            }).ToArray();
    }

    private static DestinationConnection Describe(string name, DeliveryDestination? value, bool customized, Guid? revision) =>
        new(name, value?.Endpoint.AbsoluteUri, value?.ReceiverSubject, value?.ReceiverIssuer,
            !string.IsNullOrEmpty(value?.BearerToken), customized, revision);

    private static void CheckRevision(Guid? actual, Guid? expected)
    {
        if (actual != expected)
            throw new WorkspaceProblemException(409, "connection_changed", "Reload the connection before saving changes.");
    }

    private async Task RebindAsync(Guid workspaceId, string name, CancellationToken ct)
    {
        await checks.RebindAsync(workspaceId, name, ct);
        await notifications.RebindAsync(workspaceId, name, ct);
    }

    public async Task<DestinationConnection> SaveAsync(Guid workspaceId, SaveConnection input, CancellationToken ct)
    {
        var live = await AuthorizeConnectionsAsync(workspaceId, ct);
        if (string.IsNullOrWhiteSpace(input.Name) || input.Name != input.Name.Trim() || input.Name.Any(char.IsControl) ||
            DestinationCatalog.ParseEndpoint(input.Endpoint) is not { Fragment.Length: 0 } endpoint ||
            input.ReceiverSubject?.Any(char.IsControl) == true || input.ReceiverIssuer?.Any(char.IsControl) == true ||
            (!string.IsNullOrWhiteSpace(input.ReceiverIssuer) && string.IsNullOrWhiteSpace(input.ReceiverSubject)))
            throw new WorkspaceProblemException(422, "invalid_connection", "Supply a destination name, valid service URL and receiver identity.");

        var row = await store.FindAsync(workspaceId, input.Name, ct);
        CheckRevision(row?.Revision, input.ExpectedRevision);
        var previous = catalog.Effective(workspaceId, input.Name, row);
        var token = input.TokenAction switch
        {
            "remove" when input.Token is null => null,
            "replace" when !string.IsNullOrWhiteSpace(input.Token) && input.Token.All(c => c > ' ' && c < 127) => input.Token,
            "keep" when input.Token is null && (previous is not null || row?.ProtectedConnection is null) &&
                (string.IsNullOrEmpty(previous?.BearerToken) || endpoint.AbsoluteUri == previous.Endpoint.AbsoluteUri) => previous?.BearerToken,
            _ => throw new WorkspaceProblemException(422, "invalid_token_action",
                "Replace or remove the webhook token when changing a protected URL. A replacement must be a non-empty bearer token.")
        };
        var connection = new DeliveryDestination(endpoint, Optional(input.ReceiverSubject), Optional(input.ReceiverIssuer), token);
        if (connection.Matches(previous))
            return Describe(input.Name, previous, row?.ProtectedConnection is not null, row?.Revision);

        var revision = Guid.NewGuid();
        var encrypted = catalog.Protect(workspaceId, input.Name, connection);
        await store.SaveConnectionAsync(workspaceId, input.Name, encrypted, revision, ct);
        await RebindAsync(workspaceId, input.Name, ct);
        history.RecordDeliveryOperation(workspaceId, live.Version, "destination_connection_saved", null,
            new DeliveryAudit(input.Name));
        return Describe(input.Name, connection, true, revision);
    }

    private static string? Optional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public async Task<bool> ResetAsync(Guid workspaceId, ResetConnection input, CancellationToken ct)
    {
        var live = await AuthorizeConnectionsAsync(workspaceId, ct);
        if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Any(char.IsControl))
            throw new WorkspaceProblemException(422, "invalid_connection", "Supply a destination name.");
        var row = await store.FindAsync(workspaceId, input.Name, ct);
        CheckRevision(row?.Revision, input.ExpectedRevision);
        if (row?.ProtectedConnection is null) return false;
        await store.ResetConnectionAsync(row, ct);
        await RebindAsync(workspaceId, input.Name, ct);
        history.RecordDeliveryOperation(workspaceId, live.Version, "destination_connection_reset", null,
            new DeliveryAudit(input.Name));
        return true;
    }
}
