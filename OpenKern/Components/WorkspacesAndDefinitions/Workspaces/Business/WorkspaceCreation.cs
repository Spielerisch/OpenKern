using System.Text.Json;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.Workspaces.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.Workspaces.DataAccess;
using OpenKern.CrossCutting.ErrorHandling;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.WorkspacesAndDefinitions.Workspaces.Business;

internal sealed class WorkspaceCreation(SerializableWrite transaction) : IWorkspaceCreation
{
    public Task<WorkspaceStaged> CreateAsync(ValidatedDefinition candidate, CancellationToken ct)
    {
        return transaction.RunAsync<InitialWorkspaceWriter, WorkspaceStaged>(
            (writer, _) => Task.FromResult(writer.Stage(candidate.Original)), ct);
    }
}

internal sealed class InitialWorkspaceWriter(
    IWorkspaceRepository workspaces,
    IWorkspaceAccess access,
    IProposalStore proposals,
    IDefinitionVersions versions) : IStartupWorkspaces
{
    public Task<bool> ExistsAsync(Guid workspaceId, CancellationToken ct)
    {
        return workspaces.ExistsAsync(workspaceId, ct);
    }

    public WorkspaceStaged StageInitial(Guid workspaceId, ValidatedDefinition candidate, ActorIdentity actor)
    {
        return Stage(workspaceId, candidate.Original, actor);
    }

    public WorkspaceStaged Stage(JsonElement definition)
    {
        if (!access.CanCreate)
            throw new WorkspaceProblemException(403, "forbidden",
                "Workspace creation requires the installation creation right.");

        return Stage(Guid.NewGuid(), definition, new ActorIdentity(access.Issuer, access.Subject));
    }

    private WorkspaceStaged Stage(Guid workspaceId, JsonElement definition, ActorIdentity actor)
    {
        workspaces.Add(workspaceId, actor.Issuer, actor.Subject);
        versions.Initialize(workspaceId);
        var proposalId = proposals.StageInitial(workspaceId, definition);
        return new WorkspaceStaged(workspaceId, proposalId, null);
    }
}