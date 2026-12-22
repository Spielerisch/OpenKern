using System.Text.Json;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

namespace OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;

public sealed record ActiveDefinition(int Version, JsonElement Definition);

public sealed record ActiveWorkspaceLabels(
    int Version,
    string? RequestedLanguage,
    string? DefaultLanguage,
    WorkspaceLabels Labels);