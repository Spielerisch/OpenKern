using System.Text.Json;

namespace OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Data;

internal sealed class ActorEvidence
{
    public Guid WorkspaceId { get; set; }
    public required string Issuer { get; set; }
    public required string Subject { get; set; }
    public JsonElement WatchedClaims { get; set; }
    public JsonElement MatchedClaims { get; set; }
    public long IssuedAt { get; set; }
}
