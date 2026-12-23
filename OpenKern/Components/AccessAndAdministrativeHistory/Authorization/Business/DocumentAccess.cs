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
        if (reader.ReadQueries.Count > 0)
        {
            foreach (var rows in reader.ReadQueries.Values)
                if (await store.AnyAsync(rows, ct)) return true;
            return false;
        }
        var targets = await store.GrantedDocumentsAsync(workspaceId, reader.Actor, ct);
        return targets.Any(d => reader.CanReadDocument(d.TypeId, d.DocumentId));
    }

    public Task<DocumentAuthority> ForCallerAsync(Guid workspaceId, CancellationToken ct) =>
        ResolveCallerAsync(workspaceId, false, ct);

    public Task<DocumentAuthority> ForQueryAsync(Guid workspaceId, CancellationToken ct) =>
        ResolveCallerAsync(workspaceId, true, ct);

    public Task<DocumentAuthority> ResolveReferencesAsync(DocumentAuthority reader, IReadOnlySet<Guid> candidates,
        CancellationToken ct) => store.ResolveReferencesAsync(reader, candidates, ct);

    private async Task<DocumentAuthority> ResolveCallerAsync(Guid workspaceId, bool query, CancellationToken ct)
    {
        var caller = Caller;
        var actor = new ActorIdentity(caller.FindFirstValue("iss")!, caller.FindFirstValue("sub")!);
        var (definition, assigned, direct) = await memberships.ReadGrantsAsync(workspaceId, actor, ct, query);
        var roles = definition.ClaimMappings.Where(m => caller.Claims.Any(c => c.Type == m.Claim && c.Value == m.Value))
            .Select(m => m.Role).ToHashSet(StringComparer.Ordinal);
        roles.UnionWith(assigned.Where(definition.Roles.ContainsKey));
        if (!query) return await ResolveReadScopesAsync(workspaceId, actor, definition, roles, direct, ct);

        var reader = new DocumentAuthority(actor, definition, roles, direct);
        return reader with
        {
            ReadQueries = definition.DocumentTypes.Where(pair =>
                    !reader.HasTypeGrant(pair.Key, "read") || reader.ActionStates(pair.Value, "read") is not null)
                .ToDictionary(pair => pair.Key, pair => store.Readable(workspaceId, pair.Key, reader))
        };
    }

    public async Task<DocumentAuthority> ForActorAsync(Guid workspaceId, ActorIdentity actor, CancellationToken ct)
    {
        var (definition, assigned, direct) = await memberships.ReadGrantsAsync(workspaceId, actor, ct, false);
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
            if (!type.ActionStates.ContainsKey("read") &&
                (authority.HasTypeGrant(typeId, "read") || !authority.ConditionalReads(typeId).Any())) continue;
            scopes[typeId] = await store.MatchingIdsAsync(workspaceId, typeId, authority, ct);
        }

        return authority with { ReadScopes = scopes };
    }
}