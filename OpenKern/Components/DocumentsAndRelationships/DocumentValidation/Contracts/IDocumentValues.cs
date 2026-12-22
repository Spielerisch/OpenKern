using System.Text.Json;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

namespace OpenKern.Components.DocumentsAndRelationships.DocumentValidation.Contracts;

internal interface IDocumentValues
{
    void AuthorizePatch(DocumentAuthority actor, string typeId, JsonElement patch, bool creating = false);
    void AuthorizeOwningFields(DocumentAuthority actor, string typeId, JsonElement patch);

    void ValidateConditionalRequirements(DocumentAuthority actor, string typeId, TransitionDefinition transition,
        JsonElement proposed);

    JsonElement Merge(DocumentAuthority actor, string typeId, DocumentTypeDefinition type, JsonElement previous,
        JsonElement patch, IReadOnlyList<string> requiredForTransition, DocumentAuthority? currentReader);
}