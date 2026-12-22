using System.Text.Json;
using OpenKern.Components.QueriesAndExport.Search.Contracts;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.DocumentsAndRelationships.DocumentArchives.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Data;
using OpenKern.Components.DocumentsAndRelationships.Documents.DataAccess;
using OpenKern.Components.DocumentsAndRelationships.RelationshipRules.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Relationships.Contracts;
using OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.CrossCutting.ErrorHandling;

namespace OpenKern.Components.DocumentsAndRelationships.Documents.Business;

internal sealed class DocumentBrowsing(
    IDocumentAccess access,
    DocumentRepository documents,
    ICollectionSearch search,
    SubjectDirectory subjects,
    ITransitionAttempts attempts,
    IDocumentArchives archives) : IRelatedDocumentRows
{
    public async Task<IReadOnlyList<LinkedDocument>> DescribeAsync(Guid workspace, string type, string field,
        DocumentAuthority actor,
        IReadOnlyList<LinkedDocument> members, CancellationToken ct)
    {
        if (members.Count == 0) return [];
        var ids = members.Select(item => item.DocumentId).ToArray();
        var rows = await documents.ActiveByIdsAsync(workspace, type, ids, ct);
        var names = await ActiveLabelsAsync(workspace, type, actor, rows, ct, field);
        var pending = await attempts.PendingDocumentsAsync(workspace, ids, ct);
        var multiple = actor.Definition.DocumentTypes[type].Fields[field].Multiple;
        var editable = rows.Where(row =>
        {
            var owner = actor.ForRecord(row.State, row.Fields);
            return !pending.Contains(row.DocumentId) &&
                   owner.CanAct(type, "edit") && owner.CanSeeField(type, field) && owner.CanEditField(type, field);
        }).Select(row => row.DocumentId).ToHashSet();
        return members.Select(item =>
            item with
            {
                Label = names[item.DocumentId],
                CanMove = !multiple && editable.Contains(item.DocumentId),
                CanChangeMembership = multiple && editable.Contains(item.DocumentId)
            }).ToArray();
    }

    public async Task<DocumentTypeEntry[]> TypesAsync(Guid workspace, string? language, CancellationToken ct)
    {
        RequestedLanguage.RequireValid(language);
        var actor = await access.ForCallerAsync(workspace, ct);
        DocumentWriter.Require(actor.HasWorkspaceAccess);
        var labels = new DefinitionLabels(actor.Definition, language);
        var result = new List<DocumentTypeEntry>();
        foreach (var type in actor.Definition.DocumentTypes.Keys)
        {
            var browse = await CanBrowseAsync(actor, workspace, type, ct);
            var create = actor.CanAct(type, "create");
            if (browse || create)
                result.Add(new DocumentTypeEntry(type, labels.TypeLabels(type).Label!, browse, create));
        }

        return result.OrderBy(t => t.Label, StringComparer.Ordinal).ThenBy(t => t.TypeId, StringComparer.Ordinal)
            .ToArray();
    }

    private async Task<bool> CanBrowseAsync(DocumentAuthority actor, Guid workspace, string type, CancellationToken ct)
    {
        if (!actor.Definition.DocumentTypes.ContainsKey(type)) return false;
        if (actor.HasTypeGrant(type, "read") || actor.ConditionalReads(type).Any()) return true;
        var ids = actor.ReadableDocumentIds(type);
        return ids is { Count: > 0 } && await documents.HasRecordsAsync(workspace, type, ids, ct);
    }

    public async Task<DocumentCollection> ListAsync(Guid workspace, string type, string[] states, int offset, int limit,
        string? language, CancellationToken ct, string? text = null, string? referenceText = null)
    {
        RequestedLanguage.RequireValid(language);
        if (referenceText?.Contains('\0') == true)
            throw new WorkspaceProblemException(400, "invalid_search", "Supply valid search text.");
        if (offset < 0 || limit is < 1 or > 100)
            throw new WorkspaceProblemException(400, "invalid_page", "Use a nonnegative offset and a limit of 1–100.");
        var actor = await access.ForCallerAsync(workspace, ct);
        DocumentWriter.Require(actor.HasWorkspaceAccess && await CanBrowseAsync(actor, workspace, type, ct));
        var (rows, total) = await documents.ActivePageAsync(workspace, type, actor, states,
            offset, limit, ct, search.MatchingIds(workspace, actor, type, text), referenceText);
        var labels = new DefinitionLabels(actor.Definition, language).TypeLabels(type);
        var names = await ActiveLabelsAsync(workspace, type, actor, rows, ct);
        return new DocumentCollection(rows.Select(row => new DocumentSummary(row.DocumentId, names[row.DocumentId],
            row.Number,
            row.State is { } state ? labels.States.GetValueOrDefault(state) : null, row.Revision)).ToArray(), total);
    }

    public async Task<ArchivePage> ArchivePageAsync(Guid workspace, string? typeId, int offset, int limit,
        string? language, CancellationToken ct, string? text = null)
    {
        RequestedLanguage.RequireValid(language);
        if (offset < 0 || limit is < 1 or > 100)
            throw new WorkspaceProblemException(400, "invalid_page", "Use a nonnegative offset and a limit of 1–100.");
        var actor = await access.ForCallerAsync(workspace, ct);
        DocumentWriter.Require(actor.HasWorkspaceAccess &&
                               (typeId is null || await CanBrowseAsync(actor, workspace, typeId, ct)));
        var (rows, total) = await documents.ArchivePageAsync(workspace, actor,
            typeId is null ? actor.Definition.DocumentTypes.Keys : [typeId], offset, limit, ct,
            search.MatchingIds(workspace, actor, typeId, text));
        if (rows.Count == 0) return new ArchivePage([], total);

        var snapshots = await archives.LatestAsync(workspace, rows.Select(row => row.DocumentId).ToArray(), ct);
        var labels = new DefinitionLabels(actor.Definition, language);
        var typeLabels = rows.Select(row => row.TypeId).Distinct()
            .ToDictionary(type => type, type => labels.TypeLabels(type).Label!);
        var identities = rows.Select(row =>
        {
            var snapshot = snapshots[row.DocumentId];
            var type = actor.Definition.DocumentTypes[row.TypeId];
            var reader = actor.ForRecord(row.State, row.Fields);
            var name = type.DisplayField is { } display && reader.CanReadField(row.TypeId, display) &&
                       snapshot.Fields.TryGetProperty(display, out var value) && value.ValueKind == JsonValueKind.String
                       && !string.IsNullOrWhiteSpace(value.GetString())
                ? value.GetString()
                : row.Number;
            var links = name is null
                ? type.Fields.Where(f => f.Value.TargetType is not null && !f.Value.Multiple &&
                                         snapshot.Fields.TryGetProperty(f.Key, out var link) &&
                                         reader.CanReadValue(row.TypeId, f.Key, link))
                    .SelectMany(f => ReferenceIds.Read(snapshot.Fields.GetProperty(f.Key))).ToArray()
                : [];
            return (Row: row, Name: name, Links: links, snapshot.Labels.StateLabel);
        }).ToArray();
        var referenceLabels = await documents.ReferenceLabelsAsync(workspace,
            identities.SelectMany(item => item.Links).Distinct().ToArray(), actor, ct);
        var items = identities.Select(item =>
        {
            var names = item.Links.Where(referenceLabels.ContainsKey).Select(id => referenceLabels[id]).ToArray();
            var name = item.Name ?? (names.Length > 0 ? string.Join(" · ", names) : item.Row.DocumentId.ToString("D"));
            return new ArchivedDocumentSummary(item.Row.DocumentId, typeLabels[item.Row.TypeId], name, item.Row.Number,
                item.StateLabel, item.Row.Revision);
        }).ToArray();
        return new ArchivePage(items, total);
    }

    internal async Task<Dictionary<Guid, string>> ActiveLabelsAsync(Guid workspace, string type,
        DocumentAuthority actor,
        IReadOnlyList<BusinessDocument> rows, CancellationToken ct, string? omitReference = null)
    {
        var model = actor.Definition.DocumentTypes[type];
        var references = model.Fields
            .Where(f => f.Key != omitReference && f.Value.TargetType is not null && !f.Value.Multiple)
            .Select(f => f.Key).ToArray();
        // A stock number identifies the row, but the readable references tell the user which item it represents.
        var identities = rows.Select(row =>
        {
            var name = DocumentRepository.DisplayName(row, actor);
            var reader = actor.ForRecord(row.State, row.Fields);
            var links = name == row.DocumentId.ToString("D") || model.DisplayField is null && name == row.Number
                ? references.Where(field => row.Fields.TryGetProperty(field, out _))
                    .Where(field => reader.CanReadValue(type, field, row.Fields.GetProperty(field)))
                    .SelectMany(field => ReferenceIds.Read(row.Fields.GetProperty(field))).ToArray()
                : [];
            return (Row: row, Name: name, Links: links);
        }).ToArray();
        var referenceLabels = await documents.ReferenceLabelsAsync(workspace,
            identities.SelectMany(r => r.Links).Distinct().ToArray(), actor, ct);
        return identities.ToDictionary(item => item.Row.DocumentId, item =>
        {
            var names = item.Links.Where(referenceLabels.ContainsKey).Select(id => referenceLabels[id]).ToArray();
            return names.Length > 0 ? string.Join(" · ", names) : item.Name;
        });
    }

    public async Task<DocumentCreateForm> CreateFormAsync(Guid workspace, CreateDocument proposed, string? language,
        CancellationToken ct)
    {
        RequestedLanguage.RequireValid(language);
        var actor = await access.ForCallerAsync(workspace, ct);
        var id = proposed.TypeId;
        DocumentWriter.Require(actor.HasWorkspaceAccess && actor.CanAct(id, "create"));
        var type = actor.Definition.DocumentTypes[id];
        var state = type.Workflow?.InitialState;
        if (proposed.Fields.ValueKind != JsonValueKind.Object)
            throw new WorkspaceProblemException(422, "invalid_fields", "Supply proposed fields as an object.");
        actor = actor.ForRecord(state, proposed.Fields);
        foreach (var field in proposed.Fields.EnumerateObject())
            DocumentWriter.Require(actor.CanSeeField(id, field.Name) && (field.Value.ValueKind == JsonValueKind.Null ||
                                                                         actor.CanReadValue(id, field.Name,
                                                                             field.Value)));
        var labels = new DefinitionLabels(actor.Definition, language).TypeLabels(id);
        var fields = type.Fields.Keys.Where(key => actor.CanSeeField(id, key))
            .Select(key => subjects.Describe(workspace, id, actor.DescribeField(id, key, labels), proposed.Fields,
                actor.CanEditField(id, key))).ToArray();
        return new DocumentCreateForm(labels.Label!, state is null ? null : labels.States[state], fields,
            fields.Where(f => actor.CanEditField(id, f.FieldId)).Select(f => f.FieldId).ToArray(),
            fields.Any(f => type.Fields[f.FieldId].EditWhen is not null));
    }
}
