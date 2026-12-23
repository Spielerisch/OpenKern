using System.Text.Json;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.DocumentsAndRelationships.DocumentHistory.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Relationships.Contracts;
using OpenKern.Components.QueriesAndExport.Views.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Contracts;
using static System.Uri;

namespace OpenKern.Mcp;

internal sealed record WorkspaceList(WorkspaceSummary[] Workspaces);
internal sealed record WorkspaceSummary(Guid WorkspaceId, string Label, string[] WorkspaceActions);
internal sealed record WorkspaceDescription(DocumentTypeEntry[] Types, ViewSummary[] Views);
internal sealed record ViewSummary(string ViewId, string TypeId, string Label);
internal sealed record State(string StateId, string Label);
internal sealed record TypeDescription(string Label, IReadOnlyList<ReadableField> Fields, State[] States,
    IReadOnlyList<string>? EditableFields = null, string? InitialStateLabel = null, bool? HasConditionalInputs = null);
internal sealed record Results(Row[] Items, long Total, IReadOnlyDictionary<Guid, string> ReferenceLabels);
internal sealed record Row(Guid DocumentId, string TypeId, string? Number, string? State, long Revision, JsonElement Fields);
internal sealed record Links(IncomingRelationship[]? Relationships = null, IReadOnlyList<LinkedDocument>? Items = null,
    long? Total = null);

internal sealed class WorkspaceTools(OpenKernApi api)
{
    internal async Task<WorkspaceList> List(NoArguments _, CancellationToken ct)
    {
        var catalog = await api.Get<WorkspaceCatalog>("", ct);
        return new(catalog.Workspaces.Select(w => new WorkspaceSummary(w.WorkspaceId, w.Label, w.WorkspaceActions)).ToArray());
    }

    internal async Task<WorkspaceDescription> Describe(Workspace input, CancellationToken ct)
    {
        var types = await api.Get<DocumentTypeEntry[]>($"{input.WorkspaceId}/documents/types", ct);
        var views = await api.Get<SharedViewEntry[]>($"{input.WorkspaceId}/views", ct);
        return new(types, views.Select(v => new ViewSummary(v.ViewId, v.TypeId, v.Label)).ToArray());
    }

    internal async Task<TypeDescription> DescribeType(DescribeType input, CancellationToken ct)
    {
        if (input.ForCreate)
        {
            var form = await api.Post<DocumentCreateForm>($"{input.WorkspaceId}/documents/create-form",
                new CreateDocument(input.TypeId, JsonSerializer.SerializeToElement(input.Fields ?? [])), ct);
            return new(form.Label, form.Fields, [], form.EditableFields, form.InitialStateLabel, form.HasConditionalInputs);
        }
        if (input.Fields is not null) throw ToolException.Invalid("Supply fields only with forCreate=true.");

        // Use the table's permission-projected metadata even when the selection is empty.
        var page = await api.Post<ViewPage>($"{input.WorkspaceId}/views/query?limit=1",
            new DocumentTableQuery(input.TypeId), ct);
        var model = page.Presentation ?? throw new JsonException();
        return new(model.TypeLabel, model.Columns, model.Lanes.Select(l => new State(l.StateId, l.Label)).ToArray());
    }

    internal async Task<Results> Query(Query input, CancellationToken ct)
    {
        var page = Page(input.Offset, input.Limit);
        if (input.Text is { Length: > 1024 }) throw ToolException.Invalid("Limit search text to 1024 characters.");
        if (input.Text is not null) page += $"&text={EscapeDataString(input.Text)}";
        var path = $"{input.WorkspaceId}/views";
        ViewPage result;
        if (input.ViewId is not null)
        {
            if (input.TypeId is not null || input.Columns is not null || input.Filter is not null || input.Sort is not null)
                throw ToolException.Invalid("Use a saved viewId alone with optional text, offset and limit.");
            result = await api.Get<ViewPage>($"{path}/run?viewId={EscapeDataString(input.ViewId)}&{page}", ct);
        }
        else
        {
            if (input.TypeId is null) throw ToolException.Invalid("Supply typeId or viewId.");
            var table = new DocumentTableQuery(input.TypeId)
                { Columns = input.Columns, Sort = input.Sort, Filter = input.Filter };
            try
            {
                result = await api.Post<ViewPage>($"{path}/query?{page}", table, ct);
            }
            catch (ToolException ex) when (ex.Failure.Code is "forbidden" or "invalid_query")
            {
                // A guessed filter/sort must not distinguish hidden fields from unknown ones.
                throw new ToolException(new Failure("invalid_query",
                    "Selection unavailable. Check the visible type, fields, operators and values.", 422));
            }
        }
        return new(result.Items.Select(d => new Row(d.DocumentId, d.TypeId, d.Number, d.State, d.Revision, d.Fields))
            .ToArray(), result.Total, result.Presentation?.ReferenceLabels ?? throw new JsonException());
    }

    internal Task<DocumentView> Read(Document input, CancellationToken ct) =>
        api.Get<DocumentView>($"{input.WorkspaceId}/documents/{input.DocumentId}", ct);

    internal Task<DocumentHistoryPage> History(History input, CancellationToken ct)
    {
        if (input.Limit is < 1 or > 20 || input.Before is <= 0)
            throw ToolException.Invalid("Use limit 1–20 and a positive before cursor.");
        var path = $"{input.WorkspaceId}/documents/{input.DocumentId}/history/page?limit={input.Limit}";
        return api.Get<DocumentHistoryPage>(input.Before is null ? path : $"{path}&before={input.Before}", ct);
    }

    internal async Task<Links> Incoming(Incoming input, CancellationToken ct)
    {
        var page = Page(input.Offset, input.Limit);
        if ((input.OwnerType is null) != (input.Field is null))
            throw ToolException.Invalid("Supply both ownerType and field, or omit both to discover relationships.");
        var path = $"{input.WorkspaceId}/documents/{input.DocumentId}/incoming";
        var visible = await api.Get<IncomingRelationship[]>($"{path}/relationships", ct);
        if (input.OwnerType is null) return new(visible);
        if (!visible.Any(r => r.OwnerType == input.OwnerType && r.Field.FieldId == input.Field))
            throw new ToolException(new Failure("forbidden", "Choose a visible incoming relationship.", 403));

        var selector = $"ownerType={EscapeDataString(input.OwnerType)}&field={EscapeDataString(input.Field!)}";
        var result = await api.Get<IncomingDocumentPage>($"{path}?{selector}&{page}", ct);
        return new(Items: result.Items, Total: result.Total);
    }

    internal Task<ActiveDefinition> Definition(Workspace input, CancellationToken ct) =>
        api.Get<ActiveDefinition>($"{input.WorkspaceId}/definition", ct);

    internal Task<DefinitionChangePreview> Preview(Change input, CancellationToken ct) =>
        api.Post<DefinitionChangePreview>($"{input.WorkspaceId}/proposals/preview?baseVersion={input.BaseVersion}",
            input.Definition, ct);

    internal Task<ProposalStaged> Propose(Change input, CancellationToken ct) =>
        api.Post<ProposalStaged>($"{input.WorkspaceId}/proposals/strict?baseVersion={input.BaseVersion}",
            input.Definition, ct);

    internal Task<DocumentWriteResult> Create(Create input, CancellationToken ct) =>
        api.Post<DocumentWriteResult>($"{input.WorkspaceId}/documents",
            new CreateDocument(input.TypeId, JsonSerializer.SerializeToElement(input.Fields)), ct, input.RequestId);

    internal Task<DocumentWriteResult> Update(Update input, CancellationToken ct) =>
        api.Send<DocumentWriteResult>(HttpMethod.Patch, $"{input.WorkspaceId}/documents/{input.DocumentId}",
            new EditDocument(JsonSerializer.SerializeToElement(input.Fields), input.ExpectedRevision), input.RequestId, ct);

    internal Task<DocumentWriteResult> Transition(TransitionRequest input, CancellationToken ct) =>
        api.Post<DocumentWriteResult>($"{input.WorkspaceId}/documents/{input.DocumentId}/transitions" +
            $"?transition={EscapeDataString(input.Transition)}",
            new RunTransition(JsonSerializer.SerializeToElement(input.Fields ?? []), input.ExpectedRevision),
            ct, input.RequestId);

    private static string Page(int offset, int limit) =>
        offset >= 0 && limit is >= 1 and <= 50 ? $"offset={offset}&limit={limit}" :
            throw ToolException.Invalid("Use a nonnegative offset and limit 1–50.");
}
