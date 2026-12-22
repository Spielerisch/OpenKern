using System.Text.Json;
using OpenKern.Components.DocumentsAndRelationships.Documents.Data;
using OpenKern.Components.QueriesAndExport.Search.Contracts;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.Components.DocumentsAndRelationships.RelationshipRules.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Relationships.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Relationships.DataAccess;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.CrossCutting.ErrorHandling;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.DocumentsAndRelationships.Relationships.Business;

internal sealed class IncomingRelationships(SerializableWrite transaction) : IIncomingRelationships
{
    public Task<IncomingRelationship[]> DiscoverAsync(Guid workspaceId, Guid targetId, string? language,
        CancellationToken ct)
    {
        return transaction.RunAsync<IncomingRelationshipOperations, IncomingRelationship[]>((op, token) =>
            op.DiscoverAsync(workspaceId, targetId, language, token), ct);
    }

    public Task<IncomingDocumentPage> ListAsync(Guid workspaceId, Guid targetId, string ownerType, string field,
        int offset, int limit, CancellationToken ct, bool candidates = false, string? text = null)
    {
        return transaction.RunAsync<IncomingRelationshipOperations, IncomingDocumentPage>((op, token) =>
            op.ListAsync(workspaceId, targetId, ownerType, field, offset, limit, token, candidates, text), ct);
    }

    public Task<DocumentWriteResult> MoveAsync(Guid workspaceId, Guid targetId, MoveReferenceRequest request,
        Guid? requestId, CancellationToken ct)
    {
        return transaction.RunAsync<IncomingRelationshipOperations, DocumentWriteResult>((op, token) =>
            op.ChangeAsync(workspaceId, targetId, new LinkMembershipRequest(request.OwnerType, request.Field,
                request.DocumentId,
                request.ExpectedRevision), "moveReference", request.NewTargetId, requestId, token), ct);
    }

    public Task<DocumentWriteResult> SetMembershipAsync(Guid workspaceId, Guid targetId, LinkMembershipRequest request,
        bool add, Guid? requestId, CancellationToken ct)
    {
        return transaction.RunAsync<IncomingRelationshipOperations, DocumentWriteResult>((op, token) =>
            op.ChangeAsync(workspaceId, targetId, request, add ? "addReference" : "removeReference", null, requestId,
                token), ct);
    }
}

internal sealed class IncomingRelationshipOperations(
    IDocumentAccess access,
    IncomingLinkStore links,
    ICollectionSearch search,
    ITransactionalDocumentEdits edits,
    IDocumentReceipts receipts,
    IRelatedDocumentRows rows)
{
    private static readonly JsonElement EmptyFields =
        JsonSerializer.SerializeToElement(new Dictionary<string, string>());

    public async Task<IncomingRelationship[]> DiscoverAsync(Guid workspace, Guid targetId, string? language,
        CancellationToken ct)
    {
        RequestedLanguage.RequireValid(language);
        var actor = await access.ForCallerAsync(workspace, ct);
        if (!actor.HasWorkspaceAccess) throw Forbidden();
        var target = await links.TargetAsync(workspace, targetId, ct);
        if (target is null || !actor.CanReadDocument(target.TypeId, targetId)) throw Forbidden();
        var labels = new DefinitionLabels(actor.Definition, language);
        var result = new List<IncomingRelationship>();
        foreach (var (owner, type) in actor.Definition.DocumentTypes)
        {
            var readable = actor.ReadableDocumentIds(owner);
            foreach (var (id, field) in type.Fields)
            {
                if (field.TargetType != target.TypeId || !actor.CanSeeField(owner, id)) continue;
                var initial = actor.ForRecord(type.Workflow?.InitialState, EmptyFields);
                var create = !target.Archived && actor.CanAct(owner, "create") && initial.CanSeeField(owner, id) &&
                             initial.CanEditField(owner, id) && (field.EligibleStates.Count == 0 ||
                                                                 field.EligibleStates.Contains(target.State));
                // A direct grant on the parent alone must not disclose the owner type or field.
                var readStates = actor.FieldReadStates(field);
                var typeVisible = readable is null || (readStates.Count == 0 && actor.ConditionalReads(owner).Any());
                var add = CanAdd(actor, target, owner, id);
                if (!typeVisible && readable is not null)
                {
                    if (readable.Count == 0 && !create) continue;
                    var existing = await links.ListAsync(workspace, targetId, owner, id, readable, readStates, 0, 1, ct);
                    if (existing.Total == 0 && add)
                        add = (await links.ListAsync(workspace, targetId, owner, id, readable, readStates, 0, 1, ct,
                            candidates: true)).Total > 0;
                    if (!create && !add && existing.Total == 0) continue;
                }
                var ownerLabels = labels.TypeLabels(owner);
                result.Add(new IncomingRelationship(owner, ownerLabels.Label!,
                    actor.DescribeField(owner, id, ownerLabels), create)
                    { CanAdd = add });
            }
        }

        return result.OrderBy(r => r.OwnerLabel, StringComparer.Ordinal)
            .ThenBy(r => r.Field.Label, StringComparer.Ordinal)
            .ThenBy(r => r.OwnerType, StringComparer.Ordinal).ThenBy(r => r.Field.FieldId, StringComparer.Ordinal)
            .ToArray();
    }

    private static bool CanAdd(DocumentAuthority reader, BusinessDocument target, string owner, string id)
    {
        var field = reader.Definition.DocumentTypes[owner].Fields[id];
        return field.Multiple && !target.Archived && reader.CanAct(owner, "edit") &&
               reader.HasFieldEditRole(field) &&
               (field.EligibleStates.Count == 0 || field.EligibleStates.Contains(target.State));
    }

    public async Task<IncomingDocumentPage> ListAsync(Guid workspaceId, Guid targetId, string ownerType, string field,
        int offset, int limit, CancellationToken ct, bool candidates = false, string? text = null)
    {
        if (offset < 0 || limit is < 1 or > 100)
            throw new WorkspaceProblemException(400, "invalid_page",
                "Use a nonnegative offset and a limit between 1 and 100.");
        var reader = await access.ForCallerAsync(workspaceId, ct);
        await RequireTargetAsync(workspaceId, targetId, ownerType, field, reader, ct);
        if (candidates && (await links.TargetAsync(workspaceId, targetId, ct) is not { } target ||
                           !CanAdd(reader, target, ownerType, field))) throw Forbidden();
        var page = await links.ListAsync(workspaceId, targetId, ownerType, field, reader.ReadableDocumentIds(ownerType),
            reader.FieldReadStates(reader.Definition.DocumentTypes[ownerType].Fields[field]), offset, limit, ct,
            candidates, search.MatchingIds(workspaceId, reader, ownerType, text));
        return page with { Items = await rows.DescribeAsync(workspaceId, ownerType, field, reader, page.Items, ct) };
    }

    public async Task<DocumentWriteResult> ChangeAsync(Guid workspaceId, Guid targetId, LinkMembershipRequest request,
        string operation, Guid? newTarget, Guid? requestId, CancellationToken ct)
    {
        var actor = await access.ForCallerAsync(workspaceId, ct);
        if (!actor.HasWorkspaceAccess) throw Forbidden();
        if (requestId is { } key)
        {
            // Bind the receipt to the source list as well as the owning field, document and destination.
            // Keep the original move receipt format for requests issued by older builds.
            var payload = JsonSerializer.SerializeToElement(new
                { request.OwnerType, request.Field, request.DocumentId, NewTargetId = newTarget });
            var replay = await receipts.ReplayAsync(workspaceId, actor.Actor, key, operation, targetId.ToString("D"),
                request.ExpectedRevision, payload, ct);
            if (replay is not null) return replay;
        }

        var targetType = await RequireTargetAsync(workspaceId, targetId, request.OwnerType, request.Field, actor, ct);
        if (!actor.CanReadDocument(request.OwnerType, request.DocumentId) || !actor.CanAct(request.OwnerType, "edit")
                                                                          || (newTarget is { } target &&
                                                                              !actor.CanReadDocument(targetType,
                                                                                  target))) throw Forbidden();
        if (targetId == newTarget)
            throw new WorkspaceProblemException(422, "invalid_reference", "Choose a different destination document.");

        var owner = await links.OwnerAsync(workspaceId, request.OwnerType, request.DocumentId, ct);
        var row = actor.ForRecord(owner.State, owner.Fields);
        if (!row.CanAct(request.OwnerType, "edit") || !row.CanSeeField(request.OwnerType, request.Field)
                                                   || !row.CanEditField(request.OwnerType, request.Field))
            throw Forbidden();
        if (request.ExpectedRevision is { } expected && owner.Revision != expected)
            throw new WorkspaceProblemException(409, "stale_revision", "The document revision has changed.");
        if (owner.Archived)
            throw new WorkspaceProblemException(409, "document_archived", "Restore the document before changing it.");
        var multiple = actor.Definition.DocumentTypes[request.OwnerType].Fields[request.Field].Multiple;
        owner.Fields.TryGetProperty(request.Field, out var stored);
        var ids = ReferenceIds.Read(stored).ToHashSet();
        if (operation == "addReference")
        {
            if ((!multiple && ids.Count > 0) || !ids.Add(targetId)) throw MembershipChanged();
        }
        else
        {
            if (!ids.Remove(targetId)) throw MembershipChanged();
            if (newTarget.HasValue) ids.Add(newTarget.Value);
        }

        object? value = multiple ? ids.ToArray() : ids.Count > 0 ? ids.Single() : null;
        var patch = JsonSerializer.SerializeToElement(new Dictionary<string, object?> { [request.Field] = value });
        var result =
            await edits.EditMembershipAsync(workspaceId, request.DocumentId, patch, request.ExpectedRevision, ct);
        if (requestId.HasValue) receipts.Record(result);
        return result;
    }

    private async Task<string> RequireTargetAsync(Guid workspaceId, Guid targetId, string ownerType, string field,
        DocumentAuthority actor, CancellationToken ct)
    {
        if (!actor.HasWorkspaceAccess || actor.VisibleReferenceTargetType(ownerType, field) is not { } targetType ||
            !actor.CanReadDocument(targetType, targetId)) throw Forbidden();
        if (!await links.TargetExistsAsync(workspaceId, targetType, targetId, ct))
            throw new WorkspaceProblemException(404, "document_not_found", "The target document was not found.");
        return targetType;
    }

    private static WorkspaceProblemException Forbidden()
    {
        return new WorkspaceProblemException(403, "forbidden", "The relationship operation requires permission.");
    }

    private static WorkspaceProblemException MembershipChanged()
    {
        return new WorkspaceProblemException(409, "relationship_changed",
            "The owning field has a different relationship membership.");
    }
}
