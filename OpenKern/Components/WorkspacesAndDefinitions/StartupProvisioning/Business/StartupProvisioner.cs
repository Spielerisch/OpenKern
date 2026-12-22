using System.Text.Json;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.AccessAndAdministrativeHistory.WorkspaceHistory.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionMigrations.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.StartupProvisioning.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.StartupProvisioning.DataAccess;
using OpenKern.Components.WorkspacesAndDefinitions.Workspaces.Contracts;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.WorkspacesAndDefinitions.StartupProvisioning.Business;

internal sealed class StartupProvisioner(
    IStartupInputs inputs,
    IStartupWorkspaces workspaces,
    IInitialWorkspaceActivation activation,
    IProposalStore proposals,
    IDocumentDefinitionSource definitions,
    IWorkspaceHistoryWriter history)
{
    private static readonly ActorIdentity Installation = new("urn:openkern:installation", "startup-provisioning");

    public async Task<StartupProposal> ProcessAsync(Guid workspaceId, ValidatedDefinition candidate,
        CancellationToken ct)
    {
        var input = await inputs.LockAsync(workspaceId, ct);
        if (input.LastInput is { } previous && JsonElement.DeepEquals(candidate.Original, previous))
            return new StartupProposal(workspaceId, input.ProposalId!.Value);

        Guid proposal;
        if (await workspaces.ExistsAsync(workspaceId, ct))
        {
            var version = await definitions.GetActiveVersionAsync(workspaceId, ct);
            proposal = proposals.Stage(workspaceId, version, candidate.Original);
            history.RecordProvisioning(workspaceId, proposal, version, Installation, false);
        }
        else
        {
            proposal = workspaces.StageInitial(workspaceId, candidate, Installation).ProposalId;
            // The existing activation contract locks the staged pointer and proposal. Flush them within this transaction.
            await inputs.FlushStagedWorkspaceAsync(ct);
            await activation.ActivateInitialAsync(workspaceId, proposal, candidate.Original, Installation, ct);
        }

        input.LastInput = candidate.Original;
        input.ProposalId = proposal;
        return new StartupProposal(workspaceId, proposal);
    }
}

internal sealed class StartupProvisioningService(
    IConfiguration configuration,
    IHostEnvironment environment,
    IDefinitionValidator validator,
    IServiceScopeFactory scopes,
    ILogger<StartupProvisioningService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken ct)
    {
        foreach (var entry in configuration.GetSection("StartupProvisioning:Workspaces").GetChildren())
        {
            if (!Guid.TryParseExact(entry.Key, "D", out var workspaceId) || workspaceId == Guid.Empty ||
                string.IsNullOrWhiteSpace(entry["DefinitionFile"]))
                throw new InvalidOperationException(
                    "Each startup workspace requires a nonempty UUID key and a DefinitionFile.");
            var path = Path.GetFullPath(entry["DefinitionFile"]!, environment.ContentRootPath);
            await using var file = File.OpenRead(path);
            using var json = await JsonDocument.ParseAsync(file, cancellationToken: ct);
            var validation = validator.Validate(json.RootElement);
            if (validation.Definition is null)
                throw new InvalidOperationException($"Invalid startup definition for {workspaceId}. " +
                                                    string.Join(", ",
                                                        validation.Issues.Select(issue =>
                                                            $"{issue.Path} ({issue.Code})")));
            await using var scope = scopes.CreateAsyncScope();
            var transaction = scope.ServiceProvider.GetRequiredService<SerializableWrite>();
            var status = await transaction.RunAsync<StartupProvisioner, StartupProposal>(
                (provisioner, token) => provisioner.ProcessAsync(workspaceId, validation.Definition, token), ct);
            logger.LogInformation("Startup workspace {WorkspaceId} uses proposal {ProposalId}", status.WorkspaceId,
                status.ProposalId);
        }
    }

    public Task StopAsync(CancellationToken ct)
    {
        return Task.CompletedTask;
    }
}