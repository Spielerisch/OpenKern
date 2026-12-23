using System.Text.Json;
using OpenKern.Components.DocumentsAndRelationships.RelationshipRules.Contracts;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Data;
using OpenKern.Components.DocumentsAndRelationships.Relationships.Contracts;
using OpenKern.Components.QueriesAndExport.Views.Contracts;
using OpenKern.Components.QueriesAndExport.Views.DataAccess;
using OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.CrossCutting.ErrorHandling;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Components.QueriesAndExport.Views.Business;

internal sealed class SharedViews(SerializableWrite transaction) : ISharedViews
{
    public Task<WorkspaceCatalog> ListWorkspacesAsync(string? language, CancellationToken ct)
    {
        return transaction.RunAsync<SharedViewQuery, WorkspaceCatalog>(
            (query, token) => query.WorkspacesAsync(language, token), ct);
    }

    public Task<IReadOnlyList<SharedViewEntry>> ListViewsAsync(Guid workspaceId, string? language, CancellationToken ct)
    {
        return transaction.RunAsync<SharedViewQuery, IReadOnlyList<SharedViewEntry>>((query, token) =>
            query.ViewsAsync(workspaceId, language, token), ct);
    }

    public Task<ViewPage> RunAsync(Guid workspaceId, string viewId, string scope, int offset, int limit,
        CancellationToken ct)
    {
        return RunAsync(workspaceId, viewId, scope, offset, limit, ct, null);
    }

    public Task<ViewPage> RunAsync(Guid workspaceId, string viewId, string scope, int offset, int limit,
        CancellationToken ct, string? language)
    {
        return RunAsync(workspaceId,
            new SharedViewRequest
                { ViewId = viewId, Scope = scope, Offset = offset, Limit = limit, Language = language }, ct);
    }

    public Task<ViewPage> RunAsync(Guid workspaceId, SharedViewRequest request, CancellationToken ct)
    {
        if (request.Scope is not ("active" or "archived" or "both"))
            throw new WorkspaceProblemException(400, "invalid_scope", "Choose active, archived or both.");
        if (request.Offset < 0 || request.Limit is < 1 or > 100)
            throw new WorkspaceProblemException(400, "invalid_page",
                "Use a nonnegative offset and a limit between 1 and 100.");
        if (request.SortDirection is not (null or "asc" or "desc"))
            throw new WorkspaceProblemException(400, "invalid_sort",
                "Choose asc or desc for the published sort field.");
        RequestedLanguage.RequireValid(request.Language);
        return transaction.RunAsync<SharedViewQuery, ViewPage>(async (query, token) =>
            (await query.RunAsync(workspaceId, request.ViewId, request.Scope, request.Offset, request.Limit, token,
                null, request.Language, request.SortDirection, text: request.Text)).Page, ct);
    }

    public Task<ViewPage> TableAsync(Guid workspaceId, DocumentTableQuery table, int offset, int limit,
        string? language, CancellationToken ct, string? text = null)
    {
        if (offset < 0 || limit is < 1 or > 100)
            throw new WorkspaceProblemException(400, "invalid_page", "Use a nonnegative offset and a limit of 1–100.");
        RequestedLanguage.RequireValid(language);
        return transaction.RunAsync<SharedViewQuery, ViewPage>(async (query, token) =>
            (await query.RunAsync(workspaceId, "", "active", offset, limit, token, null, language, custom: table, text: text)).Page, ct);
    }
}

internal sealed class SharedViewQuery(
    IDocumentAccess access,
    ViewDocuments documents,
    IExportCursor cursor,
    IDeletedReferenceReads deletedReferences,
    ITransitionAttempts attempts,
    IWorkspaceAccess workspaceAccess,
    BoardPresentation presentation)
{
    public async Task<WorkspaceCatalog> WorkspacesAsync(string? language, CancellationToken ct)
    {
        RequestedLanguage.RequireValid(language);
        var workspaces = new List<WorkspaceEntry>();
        foreach (var workspace in await access.CallerWorkspacesAsync(ct))
        {
            var labels = new DefinitionLabels(workspace.Definition, language);
            workspaces.Add(new WorkspaceEntry(workspace.WorkspaceId, labels.WorkspaceLabel,
                workspace.Definition.Appearance?.Workspace, workspace.Actions) { Theme = workspace.Definition.Appearance?.Theme });
        }

        return new WorkspaceCatalog(workspaceAccess.CanCreate,
                workspaces.OrderBy(w => w.Label, StringComparer.Ordinal).ThenBy(w => w.WorkspaceId).ToArray())
            {
                CanManageTheme = workspaceAccess.CanManageTheme, CanManageConnections = workspaceAccess.CanManageConnections,
                Issuer = workspaceAccess.Issuer, Subject = workspaceAccess.Subject
            };
    }

    public async Task<IReadOnlyList<SharedViewEntry>> ViewsAsync(Guid workspaceId, string? language,
        CancellationToken ct)
    {
        RequestedLanguage.RequireValid(language);
        var reader = await access.ForQueryAsync(workspaceId, ct);
        if (!await access.CanDiscoverAsync(workspaceId, reader, ct)) throw Forbidden();
        var labels = new DefinitionLabels(reader.Definition, language);
        var views = new List<SharedViewEntry>();
        foreach (var (id, view) in reader.Definition.Views)
        {
            if (await ReadableViewRowsAsync(workspaceId, ct, null, view, reader,
                    reader.Definition.DocumentTypes[view.TypeId]) is null) continue;
            views.Add(new SharedViewEntry(id, labels.ViewLabel(id), view.TypeId,
                reader.Definition.Appearance?.Navigation.GetValueOrDefault(id)));
        }

        return views.OrderBy(v => v.Label, StringComparer.Ordinal).ThenBy(v => v.ViewId, StringComparer.Ordinal)
            .ToArray();
    }

    public async Task<ViewQueryResult> RunAsync(Guid workspaceId, string viewId, string scope, int offset, int limit,
        CancellationToken ct, Guid[]? batchIds, string? language = null, string? sortDirection = null,
        DocumentTableQuery? custom = null, string? text = null)
    {
        var reader = await access.ForQueryAsync(workspaceId, ct);
        if (!reader.HasWorkspaceAccess) throw Forbidden();
        SharedViewDefinition? view;
        if (custom is not null)
        {
            if (!reader.Definition.DocumentTypes.TryGetValue(custom.TypeId, out var model) ||
                await documents.ReadableTypeAsync(workspaceId, custom.TypeId, reader, ct) is null) throw Forbidden();
            view = DocumentTableDefinition.Resolve(custom, model, reader);
        }
        else if (!reader.Definition.Views.TryGetValue(viewId, out view))
            throw new WorkspaceProblemException(404, "view_not_found", "The workspace has no such active view.");
        if (sortDirection is not null) view = view with { Sort = view.Sort with { Direction = sortDirection } };
        if (view.Filter is { } filter && filter.AllConditions().Any(c => c.Actor is not null))
            view = view with
            {
                Filter = filter.MapConditions(c => c.Actor is null
                    ? c : c with { Value = JsonSerializer.SerializeToElement(reader.Actor.Subject) })
            };

        var type = reader.Definition.DocumentTypes[view.TypeId];
        var owners = await ReadableViewRowsAsync(workspaceId, ct, batchIds, view, reader, type) ?? throw Forbidden();

        owners = documents.Search(owners, reader, view.TypeId, text);

        var executionView = ViewDateRanges.Resolve(view, DateOnly.FromDateTime(DateTime.UtcNow));
        if (batchIds is { Length: 0 })
        {
            await cursor.DeclareAsync(ViewDocuments.Ordered(ViewDocuments.Matching(owners, type, executionView, scope),
                type, executionView), ct);
            var columns = view.Columns.Where(c => reader.CanSeeField(view.TypeId, c)).ToArray();
            if (columns.Any(c => reader.FieldReadStates(type.Fields[c]).Count > 0))
            {
                var visibleStates = await ViewDocuments.StatesAsync(ViewDocuments.InScope(owners, scope), ct);
                columns = columns.Where(c => reader.FieldReadStates(type.Fields[c]).Count == 0 ||
                                             reader.FieldReadStates(type.Fields[c]).Any(visibleStates.Contains)).ToArray();
            }
            return new ViewQueryResult(new ViewPage([], 0), columns);
        }

        var (page, total) = await documents.PageAsync(owners, type, executionView, scope, offset, limit, ct, batchIds is null);
        var references = new HashSet<Guid>();
        foreach (var row in page)
            foreach (var field in row.Fields.EnumerateObject())
                if (type.Fields.GetValueOrDefault(field.Name)?.TargetType is { } target && reader.ReadQueries.ContainsKey(target))
                    references.UnionWith(ReferenceIds.Read(field.Value));
        if (batchIds is null && view.Filter is { } referenceFilter)
            foreach (var term in referenceFilter.AllConditions())
                if (term.Field is { } id && type.Fields[id].TargetType is not null &&
                    term.Value.ValueKind == JsonValueKind.String && Guid.TryParse(term.Value.GetString(), out var targetId))
                    references.Add(targetId);
        reader = await access.ResolveReferencesAsync(reader, references, ct);

        var pending = batchIds is null && page.Count != 0
            ? await attempts.PendingDocumentsAsync(workspaceId, page.Select(row => row.DocumentId).ToArray(), ct)
            : [];
        var catalog = new DefinitionLabels(reader.Definition, language);
        var typeLabels = catalog.TypeLabels(view.TypeId);
        var items = new List<DocumentView>(page.Count);
        foreach (var row in page)
        {
            var cells = new Dictionary<string, JsonElement>();
            var rowReader = reader.ForRecord(row.State, row.Fields);
            foreach (var column in view.Columns)
                if (row.Fields.TryGetProperty(column, out var value) &&
                    rowReader.TryProjectValue(view.TypeId, column, value, out var projected))
                    cells[column] = projected;
            Dictionary<string, JsonElement>? card = null;
            if (batchIds is null && view.Card.Count > 0)
            {
                card = [];
                foreach (var field in view.Card.Values.Distinct())
                    if (row.Fields.TryGetProperty(field, out var value) &&
                        rowReader.CanReadValue(view.TypeId, field, value))
                        card[field] = value;
            }

            items.Add(row with
            {
                Fields = JsonSerializer.SerializeToElement(cells), CardFields = card, Capabilities = batchIds is null
                    ? rowReader.Capabilities(view.TypeId, row.Archived, pending.Contains(row.DocumentId), typeLabels)
                    : null
            });
        }

        if (batchIds is not null) return new ViewQueryResult(new ViewPage(items, 0), []);
        var result = new ViewPage(await deletedReferences.MarkPageAsync(workspaceId, view.TypeId, reader, items, ct),
            total);
        var display = await presentation.DescribeAsync(workspaceId, viewId, reader, catalog, typeLabels,
            ViewDocuments.Matching(owners, type, executionView, scope), result.Items, ct, custom is null ? null : view);
        result = result with { Presentation = display with
            { Sort = view.Sort, CanExport = custom is null && reader.CanAct(view.TypeId, "export") } };
        if (custom is null && reader.Definition.Appearance is { } appearance)
            result = result with
            {
                Appearance = ViewAppearance.Project(appearance, reader, viewId, view.TypeId, result.Items)
            };
        if (custom is null && language is not null)
            result = result with { Labels = PageLabels(reader, viewId, view.TypeId, result.Items, language) };
        return new ViewQueryResult(result, []);
    }

    private async Task<IQueryable<BusinessDocument>?> ReadableViewRowsAsync(Guid workspaceId, CancellationToken ct,
        Guid[]? batchIds,
        SharedViewDefinition view, DocumentAuthority reader, DocumentTypeDefinition type)
    {
        var owners = await documents.ReadableTypeAsync(workspaceId, view.TypeId, reader, ct);
        if (owners is null) return null;
        var readableOwners = owners;
        if (batchIds is not null)
        {
            if (!reader.CanAct(view.TypeId, "export")) return null;
            owners = ViewDocuments.Exportable(owners, batchIds, reader.ActionStates(type, "export"));
        }

        var fields = view.Filter?.AllConditions().Select(c => c.Field).OfType<string>() ?? [];
        foreach (var field in fields.Append(view.Sort.Field).Where(id => id.Length > 0).Distinct(StringComparer.Ordinal))
        {
            if (!reader.CanSeeField(view.TypeId, field)) return null;
            var fieldRule = type.Fields[field];
            var states = reader.FieldReadStates(fieldRule).ToArray();
            if (states.Length > 0)
            {
                if (!await ViewDocuments.HasReadableStateAsync(readableOwners, states, ct)) return null;
                owners = owners.Where(d => states.Contains(d.State!));
            }

            if (fieldRule.ShowRestrictedIds || fieldRule.TargetType is not { } targetType ||
                !reader.ReadQueries.TryGetValue(targetType, out var targets)) continue;
            if (await documents.ReadableTypeAsync(workspaceId, targetType, reader, ct) is null) return null;
            owners = ViewDocuments.WithReadableReference(owners, field, targets);
        }

        return owners;
    }

    private static SharedViewLabels PageLabels(DocumentAuthority reader, string viewId, string typeId,
        IReadOnlyList<DocumentView> items, string language)
    {
        var catalog = new DefinitionLabels(reader.Definition, language);
        var labels = catalog.TypeLabels(typeId);
        var fields = items.SelectMany(row => row.Fields.EnumerateObject().Select(field => field.Name)).ToHashSet();
        var states = items.Select(row => row.State).OfType<string>().ToHashSet();
        var transitions = items.SelectMany(row => row.Capabilities!.Transitions.Keys).ToHashSet();
        return new SharedViewLabels(catalog.ViewLabel(viewId), labels with
        {
            Fields = labels.Fields.Where(p => fields.Contains(p.Key)).ToDictionary(),
            States = labels.States.Where(p => states.Contains(p.Key)).ToDictionary(),
            Transitions = labels.Transitions.Where(p => transitions.Contains(p.Key)).ToDictionary()
        });
    }

    private static WorkspaceProblemException Forbidden()
    {
        return new WorkspaceProblemException(403, "forbidden", "The view requires read permission.");
    }
}
