using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionMigrations.Contracts;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record InitialActivation(JsonElement[]? Mappings = null);