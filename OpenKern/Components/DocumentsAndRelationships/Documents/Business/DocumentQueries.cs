using System.Text.Json;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.DocumentsAndRelationships.DocumentArchives.Contracts;
using OpenKern.Components.DocumentsAndRelationships.DocumentHistory.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Data;
using OpenKern.Components.DocumentsAndRelationships.Documents.DataAccess;
using OpenKern.Components.DocumentsAndRelationships.RelationshipRules.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Relationships.Contracts;
using OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.CrossCutting.ErrorHandling;

namespace OpenKern.Components.DocumentsAndRelationships.Documents.Business;

internal sealed class DocumentQueries(
    IDocumentAccess access,
    DocumentRepository documents,
    SubjectDirectory subjects,
    IDocumentHistory history,
    IDocumentArchives archives,
    IRetiredFields retiredFields,
    IDeletedReferenceReads deletedReferences,
    ITransitionAttempts attempts,
    DocumentBrowsing browsing)
{
    public async Task<DocumentView> ReadLocalizedAsync(Guid workspaceId, Guid id, string? language,
        CancellationToken ct)
    {
        RequestedLanguage.RequireValid(language);
        var (doc, actor) = await ForReadAsync(workspaceId, id, ct);
        var snapshot = doc.Archived ? await archives.GetAsync(workspaceId, id, doc.Revision, ct) : null;
        var fields = snapshot?.Fields ?? doc.Fields;
        if (snapshot is not null)
            actor = actor.WithHistoricalPolicies(await retiredFields.ForTypeAsync(workspaceId, doc.TypeId, ct));
        var visible = actor.ProjectFields(doc.TypeId, fields, snapshot is not null);
        var pending = await attempts.PendingDocumentsAsync(workspaceId, [id], ct);
        var labels = new DefinitionLabels(actor.Definition, language).TypeLabels(doc.TypeId);
        var display = actor.Definition.DocumentTypes[doc.TypeId].DisplayField;
        var capabilities = actor.Capabilities(doc.TypeId, doc.Archived, pending.Contains(id), labels);
        var view = View(doc) with
        {
            Fields = JsonSerializer.SerializeToElement(visible), State = snapshot is null ? doc.State : snapshot.State,
            DisplayField = display is not null && visible.TryGetValue(display, out var name) &&
                           name.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(name.GetString())
                ? display
                : null,
            Capabilities = capabilities,
            FieldSchema = doc.Archived
                ? null
                : labels.Fields.Keys.Where(field => actor.CanSeeField(doc.TypeId, field))
                    .Select(field => subjects.Describe(workspaceId, doc.TypeId, actor.DescribeField(doc.TypeId, field, labels),
                        fields, capabilities.EditableFields.Contains(field))).ToArray(),
            StateLabel = snapshot is null && doc.State is { } state
                ? labels.States.GetValueOrDefault(state)
                : snapshot?.Labels.StateLabel,
            FieldLabels = snapshot?.Labels.VisibleFields(doc.TypeId, fields, actor)
        };
        var references = visible.Keys.Where(key => actor.VisibleReferenceTargetType(doc.TypeId, key) is not null)
            .ToArray();
        var refs = references.SelectMany(key => ReferenceIds.Read(visible[key])).Distinct().ToArray();
        return await deletedReferences.MarkDocumentAsync(workspaceId, actor, view with
        {
            TypeLabel = labels.Label, ArchivedReferenceFields = doc.Archived ? references : null,
            ReferenceLabels = await documents.ReferenceLabelsAsync(workspaceId, refs, actor, ct)
        }, ct);
    }

    public async Task<DocumentRestoreForm> RestoreFormAsync(Guid workspace, Guid id, string? state, string? language,
        CancellationToken ct)
    {
        RequestedLanguage.RequireValid(language);
        var (doc, source) = await ForReadAsync(workspace, id, ct);
        var typeId = doc.TypeId;
        DocumentWriter.Require(source.CanAct(typeId, "restore"));
        if (!doc.Archived)
            throw new WorkspaceProblemException(409, "document_active", "The document is already active.");
        var snapshot = await archives.GetAsync(workspace, id, doc.Revision, ct);
        var type = source.Definition.DocumentTypes[typeId];
        var labels = new DefinitionLabels(source.Definition, language).TypeLabels(typeId);
        if (state is not null && !labels.States.ContainsKey(state))
            throw new WorkspaceProblemException(422, "invalid_restore_state",
                "Select a valid state for the current document type.");
        var selected = state ?? (snapshot.State is { } prior && labels.States.ContainsKey(prior) ? prior : null);
        var restoreValues = DocumentFieldSnapshot.RestoreFields(type, snapshot.Fields, doc.Fields);
        var destination = source.ForRecord(selected, restoreValues);
        // Only describe inputs here. Initial values come from the separately permission-filtered archived record.
        var fields = (selected is not null || type.Workflow is null) && destination.CanAct(typeId, "edit")
            ? type.Fields.Keys.Where(f => destination.CanSeeField(typeId, f) && destination.CanEditField(typeId, f))
                .Select(f => subjects.Describe(workspace, typeId, destination.DescribeField(typeId, f, labels),
                    restoreValues, true)).Where(f => f.CanReplaceSet).ToArray()
            : [];
        return new DocumentRestoreForm(doc.Revision, labels.States, selected, fields);
    }

    public async Task<IReadOnlyList<DocumentRevision>> HistoryAsync(Guid workspaceId, Guid id, long? revision,
        CancellationToken ct)
    {
        var (doc, actor, _) = await ForHistoryAsync(workspaceId, id, ct);
        var result = await history.ReadAsync(workspaceId, View(doc), actor, revision, ct);
        if (revision.HasValue && result.Count == 0)
            throw new WorkspaceProblemException(404, "revision_not_found",
                "The requested document revision was not found.");
        return await deletedReferences.MarkHistoryAsync(workspaceId, doc.TypeId, actor, result, ct);
    }

    public async Task<DocumentHistoryPage> HistoryPageAsync(Guid workspaceId, Guid id, long? before, int limit,
        long? revision, string? language, CancellationToken ct)
    {
        RequestedLanguage.RequireValid(language);
        if (limit is < 1 or > 100 || before is <= 0 || revision is <= 0 || (before.HasValue && revision.HasValue))
            throw new WorkspaceProblemException(400, "invalid_history_page",
                "Use a positive revision or cursor and a limit between 1 and 100.");
        var (doc, actor, retired) = await ForHistoryAsync(workspaceId, id, ct);
        var rows = revision.HasValue
            ? await history.ReadAsync(workspaceId, View(doc), actor, revision, ct)
            : await history.ReadBeforeAsync(workspaceId, View(doc), actor, before, limit + 1, ct);
        if (revision.HasValue && rows.Count == 0)
            throw new WorkspaceProblemException(404, "revision_not_found",
                "The requested document revision was not found.");
        long? next = rows.Count > limit ? rows[limit - 1].Revision : null;
        var page = await deletedReferences.MarkHistoryAsync(workspaceId, doc.TypeId, actor, rows.Take(limit).ToArray(),
            ct);
        var labels = new DefinitionLabels(actor.Definition, language).TypeLabels(doc.TypeId);
        var fieldIds = page.SelectMany(r => r.Fields.EnumerateObject().Select(f => f.Name).Concat(r.Changes.Keys))
            .Distinct(StringComparer.Ordinal).ToArray();
        var retiredLabels = retired.ToDictionary(f => f.FieldId, f => f.Label);
        var fieldLabels = fieldIds.ToDictionary(f => f,
            f => labels.Fields.GetValueOrDefault(f) ?? retiredLabels.GetValueOrDefault(f) ?? f);
        var referenceTypes = fieldIds.Where(f => actor.VisibleReferenceTargetType(doc.TypeId, f) is not null)
            .ToDictionary(f => f, f => actor.VisibleReferenceTargetType(doc.TypeId, f)!);

        // A previous parent may appear only on the old side of a change. Treat UUID-shaped text as text.
        var ids = new HashSet<Guid>();

        void Collect(string field, JsonElement? value)
        {
            if (referenceTypes.TryGetValue(field, out var type))
                foreach (var target in ReferenceIds.Read(value))
                    if (actor.CanReadDocument(type, target))
                        ids.Add(target);
        }

        foreach (var entry in page)
        {
            foreach (var field in entry.Fields.EnumerateObject()) Collect(field.Name, field.Value);
            foreach (var (field, change) in entry.Changes)
            {
                Collect(field, change.OldValue);
                Collect(field, change.NewValue);
            }
        }

        var stateIds = page.SelectMany(r => new[] { r.FromState, r.ToState }).OfType<string>().ToHashSet();
        var transitions = page.Select(r => r.TransactionId).OfType<string>().ToHashSet();
        var recordLabel = doc.Archived
            ? doc.Number ?? id.ToString("D")
            : (await browsing.ActiveLabelsAsync(workspaceId, doc.TypeId, actor, [doc], ct))[id];
        if (doc.Number is not null && recordLabel != doc.Number) recordLabel = $"{doc.Number} · {recordLabel}";
        else if (doc.Number is null) recordLabel = $"{labels.Label} · {recordLabel}";
        return new DocumentHistoryPage(recordLabel, page, next, fieldLabels, referenceTypes.Keys.ToArray(),
            await documents.ReferenceLabelsAsync(workspaceId, ids.ToArray(), actor, ct),
            labels.States.Where(p => stateIds.Contains(p.Key)).ToDictionary(),
            labels.Transitions.Where(p => transitions.Contains(p.Key)).ToDictionary());
    }

    private async Task<(BusinessDocument, DocumentAuthority, IReadOnlyList<RetiredFieldInfo>)> ForHistoryAsync(
        Guid workspaceId, Guid id, CancellationToken ct)
    {
        var (doc, actor) = await ForReadAsync(workspaceId, id, ct);
        DocumentWriter.Require(actor.CanAct(doc.TypeId, "readHistory"));
        var retired = await retiredFields.ForTypeAsync(workspaceId, doc.TypeId, ct);
        return (doc, actor.WithHistoricalPolicies(retired), retired);
    }

    private async Task<(BusinessDocument, DocumentAuthority)> ForReadAsync(Guid workspaceId, Guid id,
        CancellationToken ct)
    {
        var actor = await access.ForCallerAsync(workspaceId, ct);
        DocumentWriter.Require(actor.HasWorkspaceAccess);
        var doc = await documents.GetAsync(workspaceId, id, false, ct);
        DocumentWriter.Require(actor.CanReadDocument(doc.TypeId, id));
        return (doc, actor.ForRecord(doc.State, doc.Fields));
    }

    internal static DocumentView View(BusinessDocument doc)
    {
        return new DocumentView(doc.DocumentId, doc.TypeId, doc.Number, doc.State, doc.Revision, doc.Fields)
            { Archived = doc.Archived };
    }
}
