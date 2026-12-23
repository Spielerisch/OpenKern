using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.CrossCutting.ErrorHandling;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.AccessAndAdministrativeHistory.Authorization.DataAccess;

internal sealed record WorkspaceMembershipRow(Guid WorkspaceId, JsonElement Definition, string[] Roles);

internal sealed record ActorGrantRow(JsonElement Definition, string[] AssignedRoles, Guid[] DirectReads);

internal sealed class WorkspaceMembershipReader(OpenKernDbContext db)
{
    public async Task<(WorkspaceDefinition Definition, string[] AssignedRoles, HashSet<Guid> DirectReads)>
        ReadGrantsAsync(Guid workspaceId, ActorIdentity actor, CancellationToken ct, bool probeOnly)
    {
        var row = await db.Database.SqlQuery<ActorGrantRow>($"""
            SELECT v.definition AS "Definition",
                   ARRAY(SELECT a.role_id FROM workspace_role_assignments a
                         WHERE a.workspace_id = v.workspace_id AND a.issuer = {actor.Issuer}
                           AND a.subject = {actor.Subject}) AS "AssignedRoles",
                   ARRAY(SELECT g.document_id FROM document_read_grants g
                         WHERE g.workspace_id = v.workspace_id AND g.issuer = {actor.Issuer}
                           AND g.subject = {actor.Subject} LIMIT {(probeOnly ? 1 : (int?)null)}) AS "DirectReads"
            FROM workspaces w
            JOIN active_definitions active ON w.id = active.workspace_id
            JOIN definition_versions v ON v.workspace_id = active.workspace_id AND v.version = active.version
            WHERE w.id = {workspaceId}
            """).SingleOrDefaultAsync(ct)
            ?? throw new WorkspaceProblemException(404, "workspace_not_found", "No active workspace was found.");
        return (row.Definition.Deserialize<WorkspaceDefinition>(JsonSerializerOptions.Web)!,
            row.AssignedRoles, row.DirectReads.ToHashSet());
    }

    public Task<List<WorkspaceMembershipRow>> ListAsync(ClaimsPrincipal caller, CancellationToken ct)
    {
        var issuer = caller.FindFirstValue("iss")!;
        var subject = caller.FindFirstValue("sub")!;
        var claims = JsonSerializer.Serialize(caller.Claims.Select(c => new { claim = c.Type, value = c.Value }));
        return db.Database.SqlQuery<WorkspaceMembershipRow>($"""
                                                             SELECT v.workspace_id AS "WorkspaceId", v.definition AS "Definition", roles.ids AS "Roles"
                                                             FROM active_definitions active
                                                             JOIN definition_versions v ON v.workspace_id = active.workspace_id AND v.version = active.version
                                                             CROSS JOIN LATERAL (
                                                                 SELECT ARRAY(
                                                                     SELECT mapping->>'role' FROM jsonb_array_elements(v.definition->'claimMappings') AS m(mapping)
                                                                     WHERE {claims}::jsonb @> jsonb_build_array(mapping - 'role')
                                                                     UNION
                                                                     SELECT a.role_id FROM workspace_role_assignments a WHERE a.workspace_id = v.workspace_id
                                                                         AND a.issuer = {issuer} AND a.subject = {subject} AND (v.definition->'roles') ? a.role_id
                                                                 ) AS ids
                                                             ) roles
                                                             WHERE cardinality(roles.ids) > 0 OR EXISTS (
                                                                 SELECT 1 FROM document_read_grants g WHERE g.workspace_id = v.workspace_id AND g.issuer = {issuer} AND g.subject = {subject}
                                                             )
                                                             """).ToListAsync(ct);
    }
}
