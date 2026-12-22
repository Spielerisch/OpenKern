using System.Text.Json;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;

namespace OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;

internal interface ISubjectDirectory
{
    ReadableField Describe(Guid workspace, string type, ReadableField field, JsonElement values, bool editable);
}
