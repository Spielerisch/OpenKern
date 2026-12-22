using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.DataAccess;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.CrossCutting.Authentication;
using OpenKern.CrossCutting.ErrorHandling;

namespace OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Business;

internal sealed class DocumentAccess(
    IHttpContextAccessor http,
    ActorEvidenceStore evidence,
    WorkspaceMembershipReader memberships,
    IDocumentAccessStore store,
    IOptionsMonitor<JwtBearerOptions> authentication) : IDocumentAccess
{
    private ClaimsPrincipal Caller => http.HttpContext?.User
                                      ?? throw new WorkspaceProblemException(401, "unauthenticated",
                                          "An authenticated caller is required.");

    public async Task<List<CallerWorkspace>> CallerWorkspacesAsync(CancellationToken ct)
    {
        var result = new List<CallerWorkspace>();
        foreach (var row in await memberships.ListAsync(Caller, ct))
        {
            var definition = row.Definition.Deserialize<WorkspaceDefinition>(JsonSerializerOptions.Web)!;
            if (row.Roles.Length == 0)
            {
                var actor = new ActorIdentity(Caller.FindFirstValue("iss")!, Caller.FindFirstValue("sub")!);
                var direct = await store.DirectReadsAsync(row.WorkspaceId, actor, ct);
                var reader = await ResolveReadScopesAsync(row.WorkspaceId, actor, definition, new HashSet<string>(), direct, ct);
                if (!await CanDiscoverAsync(row.WorkspaceId, reader, ct)) continue;
            }

            var actions = row.Roles.SelectMany(id => definition.Roles[id].WorkspaceActions)
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            result.Add(new CallerWorkspace(row.WorkspaceId, definition, actions));
        }

        return result;
    }

    public async Task<bool> CanDiscoverAsync(Guid workspaceId, DocumentAuthority reader, CancellationToken ct)
    {
        if (reader.HasWorkspaceRole) return true;
        if (!reader.HasWorkspaceAccess) return false;
        var targets = await store.GrantedDocumentsAsync(workspaceId, reader.Actor, ct);
        return targets.Any(d => reader.CanReadDocument(d.TypeId, d.DocumentId));
    }

    public async Task<DocumentAuthority> ForCallerAsync(Guid workspaceId, CancellationToken ct)
    {
        var caller = Caller;
        var actor = new ActorIdentity(caller.FindFirstValue("iss")!, caller.FindFirstValue("sub")!);
        var (definition, assigned, direct) = await memberships.ReadGrantsAsync(workspaceId, actor, ct);
        var roles = definition.ClaimMappings.Where(m => caller.Claims.Any(c => c.Type == m.Claim && c.Value == m.Value))
            .Select(m => m.Role).ToHashSet(StringComparer.Ordinal);
        roles.UnionWith(assigned.Where(definition.Roles.ContainsKey));
        return await ResolveReadScopesAsync(workspaceId, actor, definition, roles, direct, ct);
    }

    public async Task<DocumentAuthority> ForActorAsync(Guid workspaceId, ActorIdentity actor, CancellationToken ct)
    {
        var (definition, assigned, direct) = await memberships.ReadGrantsAsync(workspaceId, actor, ct);
        if (actor.Issuer !=
            await TrustedIssuer.ReadAsync(authentication.Get(JwtBearerDefaults.AuthenticationScheme), ct))
            return new DocumentAuthority(actor, definition, new HashSet<string>(), new HashSet<Guid>());
        var facts = await evidence.ReadAsync(workspaceId, actor, ct);
        var roles = definition.ClaimMappings.Where(m => facts.Contains(new ClaimFact(m.Claim, m.Value)))
            .Select(m => m.Role).ToHashSet(StringComparer.Ordinal);
        roles.UnionWith(assigned.Where(definition.Roles.ContainsKey));
        return await ResolveReadScopesAsync(workspaceId, actor, definition, roles, direct, ct);
    }

    public Task TrackCallerAsync(Guid workspaceId, DocumentAuthority authority, CancellationToken ct)
    {
        return evidence.TrackAsync(workspaceId, authority, Caller, ct);
    }

    private async Task<DocumentAuthority> ResolveReadScopesAsync(Guid workspaceId, ActorIdentity actor,
        WorkspaceDefinition definition, IReadOnlySet<string> roles, IReadOnlySet<Guid> directGrants,
        CancellationToken ct)
    {
        var authority = new DocumentAuthority(actor, definition, roles, directGrants);
        if (authority.AdministersData) return authority;
        var scopes = new Dictionary<string, IReadOnlySet<Guid>>();
        foreach (var (typeId, type) in definition.DocumentTypes)
        {
            var rules = authority.ConditionalReads(typeId).ToArray();
            var fullRead = authority.HasTypeGrant(typeId, "read");
            var restricted = type.ActionStates.TryGetValue("read", out var allowedStates);
            if (!restricted && (fullRead || rules.Length == 0)) continue;
            var filter = new DocumentReadFilter(allowedStates, fullRead ? null : directGrants.ToArray(),
                rules, type.Conditions);
            scopes[typeId] = await store.MatchingIdsAsync(workspaceId, typeId, actor, filter, ct);
        }

        return authority with { ReadScopes = scopes };
    }
}