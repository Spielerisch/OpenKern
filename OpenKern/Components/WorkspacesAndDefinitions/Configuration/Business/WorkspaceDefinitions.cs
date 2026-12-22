using System.Text.Json;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.DataAccess;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.CrossCutting.ErrorHandling;

namespace OpenKern.Components.WorkspacesAndDefinitions.Configuration.Business;

internal sealed class WorkspaceDefinitions(IDefinitionRepository definitions, IWorkspaceAccess access)
    : IDefinitionVersions, IDefinitionReader, IDocumentDefinitionSource, IRecoveryDefinition
{
    public async Task<ActiveDefinition> ReadAsync(Guid workspaceId, CancellationToken ct)
    {
        return await GetAuthorizedAsync(workspaceId, "readDefinition", ct)
               ?? throw new WorkspaceProblemException(409, "definition_inactive",
                   "The workspace has no active definition.");
    }

    public async Task<ActiveWorkspaceLabels> ReadLabelsAsync(Guid workspaceId, string? language, CancellationToken ct)
    {
        var active = await ReadAsync(workspaceId, ct);
        if (language is not null && !LanguageTag.IsValid(language))
            throw new WorkspaceProblemException(400, "invalid_language", "Use a well-formed BCP 47 language tag.");
        var definition = active.Definition.Deserialize<WorkspaceDefinition>(JsonSerializerOptions.Web)!;
        return new ActiveWorkspaceLabels(active.Version, language, definition.DefaultLanguage,
            DefinitionLabels.Resolve(definition, language));
    }

    public async Task<ActiveDefinition?> GetAuthorizedAsync(Guid workspaceId, string action, CancellationToken ct)
    {
        var state = await definitions.GetAsync(workspaceId, ct)
                    ?? throw new WorkspaceProblemException(404, "workspace_not_found", "The workspace was not found.");

        if (state.Version is null)
        {
            if (access.CanCreate && access.Issuer == state.CreatorIssuer && access.Subject == state.CreatorSubject)
                return null;
        }
        else if (await access.HasWorkspaceActionAsync(workspaceId, state.Definition!.Value, action, ct))
        {
            return new ActiveDefinition(state.Version.Value, state.Definition.Value);
        }

        throw new WorkspaceProblemException(403, "forbidden", "The workspace action requires permission.");
    }

    public void Initialize(Guid workspaceId)
    {
        definitions.Initialize(workspaceId);
    }

    public Task ActivateInitialAsync(Guid workspaceId, JsonElement definition, CancellationToken ct)
    {
        return definitions.ActivateInitialAsync(workspaceId, definition, ct);
    }

    public Task<JsonElement> GetVersionAsync(Guid workspaceId, int version, CancellationToken ct)
    {
        return definitions.GetVersionAsync(workspaceId, version, ct);
    }

    public Task<int> ActivateNextAsync(Guid workspaceId, int currentVersion, JsonElement definition,
        CancellationToken ct)
    {
        return definitions.ActivateNextAsync(workspaceId, currentVersion, definition, ct);
    }

    public async Task<int> GetActiveVersionAsync(Guid workspaceId, CancellationToken ct)
    {
        return (await definitions.GetAsync(workspaceId, ct))?.Version
               ?? throw new WorkspaceProblemException(404, "workspace_not_found", "No active workspace was found.");
    }

    public async Task<WorkspaceDefinition> GetActiveRulesAsync(Guid workspaceId, CancellationToken ct)
    {
        var state = await definitions.GetAsync(workspaceId, ct);
        if (state?.Definition is not { } definition)
            throw new WorkspaceProblemException(404, "workspace_not_found", "No active workspace was found.");
        return definition.Deserialize<WorkspaceDefinition>(JsonSerializerOptions.Web)!;
    }

    public async Task<ActiveDefinition> ForInstallationOperatorAsync(Guid workspaceId, CancellationToken ct)
    {
        if (!access.CanRecover)
            throw new WorkspaceProblemException(403, "forbidden", "Installation recovery permission is required.");
        var state = await definitions.GetAsync(workspaceId, ct);
        if (state?.Version is not { } version || state.Definition is not { } payload)
            throw new WorkspaceProblemException(404, "workspace_not_found", "No active workspace was found.");
        return new ActiveDefinition(version, payload);
    }
}