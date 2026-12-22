using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Data;
using OpenKern.Components.AccessAndAdministrativeHistory.RoleAssignments.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.Data;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Contracts;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.AccessAndAdministrativeHistory.Authorization.DataAccess;

internal sealed record ClaimFact(string Type, string Value);

internal sealed class ActorEvidenceStore(
    OpenKernDbContext db,
    IConfiguration configuration,
    IRoleAssignmentStore assignments,
    IProposalStore proposals)
{
    private ClaimFact? HumanMarker =>
        configuration["Administration:HumanClaim"] is { Length: > 0 } claim &&
        configuration["Administration:HumanValue"] is { Length: > 0 } value
            ? new ClaimFact(claim, value)
            : null;

    public async Task<Dictionary<ActorIdentity, HashSet<ClaimFact>>> VerifiedHumansAsync(Guid workspaceId,
        CancellationToken ct)
    {
        if (HumanMarker is not { } human) return [];
        var rows = await db.Read<ActorEvidence>().Where(row => row.WorkspaceId == workspaceId)
            .Select(row => new { row.Issuer, row.Subject, row.MatchedClaims }).ToListAsync(ct);
        return rows.Select(row => (Actor: new ActorIdentity(row.Issuer, row.Subject),
                Facts: row.MatchedClaims.Deserialize<HashSet<ClaimFact>>()!))
            .Where(h => h.Facts.Contains(human)).ToDictionary(h => h.Actor, h => h.Facts);
    }

    public async Task<HashSet<ClaimFact>> ReadAsync(Guid workspaceId, ActorIdentity actor, CancellationToken ct)
    {
        var facts = await db.Read<ActorEvidence>().Where(row => row.WorkspaceId == workspaceId &&
                                                                row.Issuer == actor.Issuer &&
                                                                row.Subject == actor.Subject)
            .Select(row => (JsonElement?)row.MatchedClaims).SingleOrDefaultAsync(ct);
        return facts?.Deserialize<HashSet<ClaimFact>>() ?? [];
    }

    public async Task TrackAsync(Guid workspaceId, DocumentAuthority authority, ClaimsPrincipal principal,
        CancellationToken ct)
    {
        var watched = await WatchedClaimsAsync(workspaceId, authority.Definition, principal, ct);
        await TrackWorkspaceAsync(workspaceId, watched, authority.Actor, principal, ct);
    }

    private async Task<HashSet<ClaimFact>> WatchedClaimsAsync(Guid workspaceId, WorkspaceDefinition definition,
        ClaimsPrincipal principal, CancellationToken ct)
    {
        var watched = definition.ClaimMappings.Select(m => new ClaimFact(m.Claim, m.Value)).ToHashSet();
        if (HumanMarker is { } marker && principal.HasClaim(marker.Type, marker.Value))
        {
            var liveAdminRoles = definition.Roles
                .Where(r => r.Value.WorkspaceActions.Any(a => a is "manageRoles" or "assignRoles"))
                .Select(r => r.Key).ToArray();
            var candidates = await proposals.PendingAdminMappingsAsync(workspaceId, liveAdminRoles, ct);
            watched.UnionWith(candidates.Select(m => new ClaimFact(m.Claim, m.Value)));
        }

        return watched;
    }

    private Task TrackWorkspaceAsync(Guid workspaceId, HashSet<ClaimFact> watched, ActorIdentity actor,
        ClaimsPrincipal principal, CancellationToken ct)
    {
        if (HumanMarker is { } marker) watched.Add(marker);
        return StoreAsync(workspaceId, actor, JsonSerializer.Serialize(watched), MatchingClaims(watched, principal),
            IssuedAt(principal), ct);
    }

    // Issuers commonly use whole seconds. Equally fresh signed tokens may narrow
    // observed rights. Only a newer issuance can restore an observed lost claim.
    private Task StoreAsync(Guid workspaceId, ActorIdentity actor, string watched, JsonElement matched,
        long issuedAt, CancellationToken ct)
    {
        return db.Database.ExecuteSqlInterpolatedAsync($"""
                                                        INSERT INTO actor_evidence (issuer, subject, workspace_id, watched_claims, matched_claims, issued_at)
                                                        VALUES ({actor.Issuer}, {actor.Subject}, {workspaceId}, {watched}::jsonb, {matched.GetRawText()}::jsonb, {issuedAt})
                                                        ON CONFLICT (issuer, subject, workspace_id) DO UPDATE SET
                                                            watched_claims = EXCLUDED.watched_claims,
                                                            matched_claims = CASE WHEN actor_evidence.issued_at = EXCLUDED.issued_at THEN
                                                                (SELECT COALESCE(jsonb_agg(fact), '[]'::jsonb)
                                                                 FROM jsonb_array_elements(EXCLUDED.matched_claims) AS facts(fact)
                                                                 WHERE actor_evidence.matched_claims @> jsonb_build_array(fact))
                                                                ELSE EXCLUDED.matched_claims END,
                                                            issued_at = EXCLUDED.issued_at WHERE actor_evidence.issued_at <= EXCLUDED.issued_at
                                                        """, ct);
    }

    // An authenticated request can carry newer grants even when its own action is denied.
    public async Task ObserveAsync(ClaimsPrincipal principal, Guid? workspaceId, CancellationToken ct)
    {
        var issuer = principal.FindFirstValue("iss")!;
        var subject = principal.FindFirstValue("sub")!;
        var issuedAt = IssuedAt(principal);
        if (workspaceId is { } workspace && HumanMarker is { } marker && principal.HasClaim(marker.Type, marker.Value))
        {
            var json = await (from pointer in db.Read<ActiveDefinitionPointer>()
                join version in db.Read<DefinitionVersion>() on new { pointer.WorkspaceId, pointer.Version }
                    equals new { version.WorkspaceId, Version = (int?)version.Version }
                where pointer.WorkspaceId == workspace
                select (JsonElement?)version.Definition).SingleOrDefaultAsync(ct);
            if (json is { } payload)
            {
                var definition = payload.Deserialize<WorkspaceDefinition>(JsonSerializerOptions.Web)!;
                var actor = new ActorIdentity(issuer, subject);
                var watched = await WatchedClaimsAsync(workspace, definition, principal, ct);
                if (watched.Any(fact => principal.HasClaim(fact.Type, fact.Value)) ||
                    (await assignments.ForActorAsync(workspace, actor, ct)).Length > 0)
                    await TrackWorkspaceAsync(workspace, watched, actor, principal, ct);
            }
        }

        var rows = db.Read<ActorEvidence>()
            .Where(row => row.Issuer == issuer && row.Subject == subject && row.IssuedAt <= issuedAt);
        foreach (var row in await rows.ToListAsync(ct))
        {
            var matched = MatchingClaims(row.WatchedClaims.Deserialize<ClaimFact[]>()!, principal);
            if (row.IssuedAt == issuedAt && JsonElement.DeepEquals(row.MatchedClaims, matched)) continue;
            await StoreAsync(row.WorkspaceId, new ActorIdentity(issuer, subject), row.WatchedClaims.GetRawText(),
                matched, issuedAt, ct);
        }
    }

    private static JsonElement MatchingClaims(IEnumerable<ClaimFact> watched, ClaimsPrincipal principal)
    {
        return JsonSerializer.SerializeToElement(watched.Where(fact =>
            principal.Claims.Any(claim => claim.Type == fact.Type && claim.Value == fact.Value)));
    }

    private static long IssuedAt(ClaimsPrincipal principal)
    {
        return long.TryParse(principal.FindFirstValue("iat"), out var time) ? time : 0;
    }
}