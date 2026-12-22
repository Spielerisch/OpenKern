using System.Text.Json.Serialization;

namespace OpenKern.Components.AccessAndAdministrativeHistory.RoleAssignments.Contracts;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RoleAssignment(string Issuer, string Subject, string RoleId);