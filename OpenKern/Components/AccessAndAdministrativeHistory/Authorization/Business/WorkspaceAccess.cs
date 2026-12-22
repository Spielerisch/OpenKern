using System.Security.Claims;
using System.Text.Json;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.DataAccess;
using OpenKern.Components.AccessAndAdministrativeHistory.RoleAssignments.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.CrossCutting.ErrorHandling;

namespace OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Business;

internal sealed class WorkspaceAccess(
    IHttpContextAccessor http,
    IConfiguration configuration,
    ActorEvidenceStore evidence,
    IRoleAssignmentStore assignments) : IWorkspaceAccess
{
    private ClaimsPrincipal User => http.HttpContext?.User
                                    ?? throw new WorkspaceProblemException(401, "unauthenticated",
                                        "An authenticated caller is required.");

    public string Issuer => User.FindFirstValue("iss")!;
    public string Subject => User.FindFirstValue("sub")!;

    public bool CanCreate =>
        HasClaim(configuration["WorkspaceCreation:Claim"], configuration["WorkspaceCreation:Value"]);

    public bool CanManageConnections => HasClaim(configuration["ConnectionManagement:Claim"], configuration["ConnectionManagement:Value"]);

    public bool CanManageTheme => HasClaim(configuration["ThemeManagement:Claim"], configuration["ThemeManagement:Value"]);

    public bool CanRecover => HasClaim(configuration["AdminRecovery:Claim"], configuration["AdminRecovery:Value"]);

    public async Task<bool> HasWorkspaceActionAsync(Guid workspaceId, JsonElement activeDefinition, string action,
        CancellationToken ct)
    {
        var definition = activeDefinition.Deserialize<WorkspaceDefinition>(JsonSerializerOptions.Web)!;
        var roles = definition.ClaimMappings.Where(mapping => HasClaim(mapping.Claim, mapping.Value))
            .Select(mapping => mapping.Role);
        if (roles.Any(role => definition.Roles[role].WorkspaceActions.Contains(action))) return true;
        var direct = await assignments.ForActorAsync(workspaceId, new ActorIdentity(Issuer, Subject), ct);
        return direct.Any(role =>
            definition.Roles.TryGetValue(role, out var grant) && grant.WorkspaceActions.Contains(action));
    }

    public bool HasBootstrapAdmin(JsonElement candidate)
    {
        return AdminRights(candidate).Values.Any(rights => rights.Count == 2);
    }

    public async Task<bool> CanPreserveAdminAsync(Guid workspaceId, JsonElement live, JsonElement candidate,
        CancellationToken ct)
    {
        return await PreservesAdminAsync(workspaceId, live, candidate, null, ct);
    }

    public async Task<bool> CanRevokeAssignmentAsync(Guid workspaceId, JsonElement live, RoleAssignment assignment,
        CancellationToken ct)
    {
        return await PreservesAdminAsync(workspaceId, live, live, assignment, ct);
    }

    private async Task<bool> PreservesAdminAsync(Guid workspaceId, JsonElement live, JsonElement candidate,
        RoleAssignment? revoked, CancellationToken ct)
    {
        var current = live.Deserialize<WorkspaceDefinition>(JsonSerializerOptions.Web)!;
        var next = candidate.Deserialize<WorkspaceDefinition>(JsonSerializerOptions.Web)!;
        var adminRoles = current.Roles.Concat(next.Roles).Where(r => r.Value.WorkspaceActions.Any(IsAdminAction))
            .Select(r => r.Key).Distinct().ToArray();
        var direct = await assignments.ForRolesAsync(workspaceId, adminRoles, ct);
        var humans = await evidence.VerifiedHumansAsync(workspaceId, ct);
        var hadHuman = false;
        foreach (var (actor, facts) in humans)
        {
            if (actor.Issuer != Issuer) continue;
            var assigned = direct.Where(a => a.Issuer == actor.Issuer && a.Subject == actor.Subject).ToArray();
            if (Qualifies(next, facts, assigned.Where(a => a != revoked))) return true;
            hadHuman |= Qualifies(current, facts, assigned);
        }

        if (hadHuman) return false;

        // Before a human administrator is known, preserve every working bootstrap binding.
        var bootstrap = AdminRights(live).Where(pair => pair.Value.Count == 2).Select(pair => pair.Key).ToArray();
        var after = AdminRights(candidate);
        return bootstrap.Length > 0 &&
               bootstrap.All(key => after.TryGetValue(key, out var rights) && rights.Count == 2);
    }

    private static bool Qualifies(WorkspaceDefinition definition, HashSet<ClaimFact> facts,
        IEnumerable<RoleAssignment> assigned)
    {
        return definition.ClaimMappings.Where(m => facts.Contains(new ClaimFact(m.Claim, m.Value))).Select(m => m.Role)
            .Concat(assigned.Select(a => a.RoleId)).Where(definition.Roles.ContainsKey)
            .SelectMany(role => definition.Roles[role].WorkspaceActions).Where(IsAdminAction).Distinct().Count() == 2;
    }

    private static bool IsAdminAction(string action)
    {
        return action is "assignRoles" or "manageRoles";
    }

    private static Dictionary<ClaimFact, HashSet<string>> AdminRights(JsonElement json)
    {
        var definition = json.Deserialize<WorkspaceDefinition>(JsonSerializerOptions.Web)!;
        return definition.ClaimMappings.GroupBy(mapping => new ClaimFact(mapping.Claim, mapping.Value))
            .ToDictionary(group => group.Key, group => group
                .SelectMany(mapping => definition.Roles[mapping.Role].WorkspaceActions)
                .Where(action => action is "assignRoles" or "manageRoles").ToHashSet(StringComparer.Ordinal))
            .Where(pair => pair.Value.Count > 0).ToDictionary();
    }

    private bool HasClaim(string? type, string? value)
    {
        return !string.IsNullOrEmpty(type) && !string.IsNullOrEmpty(value) &&
               User.Claims.Any(claim => claim.Type == type && claim.Value == value);
    }
}