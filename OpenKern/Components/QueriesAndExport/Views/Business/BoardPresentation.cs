using System.Text.Json;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Business;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Data;
using OpenKern.Components.DocumentsAndRelationships.RelationshipRules.Contracts;
using OpenKern.Components.QueriesAndExport.Views.Contracts;
using OpenKern.Components.QueriesAndExport.Views.DataAccess;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

namespace OpenKern.Components.QueriesAndExport.Views.Business;

internal sealed class BoardPresentation(ViewDocuments documents)
{
    public async Task<ViewPresentation> DescribeAsync(Guid workspaceId, string viewId, DocumentAuthority reader,
        DefinitionLabels catalog, DocumentTypeLabels labels, IQueryable<BusinessDocument> matching,
        IReadOnlyList<DocumentView> page, CancellationToken ct, SharedViewDefinition? custom)
    {
        var view = custom ?? reader.Definition.Views[viewId];
        var type = reader.Definition.DocumentTypes[view.TypeId];
        var counts = type.Workflow is null
            ? new Dictionary<string, long>()
            : await ViewDocuments.StateCountsAsync(matching, ct);

        bool Visible(string field)
        {
            var states = reader.FieldReadStates(type.Fields[field]);
            return reader.CanSeeField(view.TypeId, field) && (states.Count == 0 || states.Any(counts.ContainsKey));
        }

        var columns = view.Columns.Where(Visible).Select(f => reader.DescribeField(view.TypeId, f, labels)).ToArray();
        var card = view.Card.Where(p => Visible(p.Value))
            .ToDictionary(p => p.Key, p => reader.DescribeField(view.TypeId, p.Value, labels));
        var lanes = new List<BoardLane>();
        if (type.Workflow is { } workflow)
        {
            var fromStates = workflow.Transitions.Values.Select(t => t.From).ToHashSet();
            var defaults = workflow.States.Keys.OrderBy(id => id != workflow.InitialState)
                .ThenBy(id => !fromStates.Contains(id))
                .ThenBy(id => id, StringComparer.Ordinal);
            var styles = reader.Definition.Appearance?.States.GetValueOrDefault(view.TypeId);
            var historical = counts.Keys.Except(workflow.States.Keys).Order(StringComparer.Ordinal);
            foreach (var state in workflow.StateOrder.Concat(defaults).Concat(historical)
                         .Distinct(StringComparer.Ordinal))
                if (reader.CanReadState(type, state))
                    lanes.Add(new BoardLane(state, labels.States.GetValueOrDefault(state, state),
                        counts.GetValueOrDefault(state), styles?.GetValueOrDefault(state)));
        }

        long? groupCount = card.TryGetValue("group", out var groupField)
            ? await documents.CountGroupsAsync(workspaceId, view.TypeId, groupField.FieldId, matching, reader, ct)
            : null;

        var references = new HashSet<Guid>();
        foreach (var row in page)
        {
            foreach (var field in row.Fields.EnumerateObject()) Collect(field.Name, field.Value);
            if (row.CardFields is not null)
                foreach (var (field, value) in row.CardFields)
                    Collect(field, value);
        }

        void Collect(string field, JsonElement value)
        {
            if (type.Fields[field].TargetType is { } target)
                references.UnionWith(ReferenceIds.Read(value).Where(id => reader.CanReadDocument(target, id)));
        }

        ViewFilterTerm DescribeTerm(ViewCondition condition)
        {
            JsonElement? value = condition.Actor is null && condition.Value.ValueKind != JsonValueKind.Undefined
                ? condition.Value : null;
            if (value is { } operand)
            {
                if (condition.Field is { } id && type.Fields[id].TargetType is { } target &&
                    reader.ReadableDocumentIds(target) is not null &&
                    (!Guid.TryParse(operand.GetString(), out var reference) || !reader.CanReadDocument(target, reference)))
                    value = null;
                if (condition.System == "state" && ViewComparisons.StateIds(operand).Any(state => !reader.CanReadState(type, state)))
                    value = null;
            }
            return new ViewFilterTerm(condition.Field, condition.System,
                condition.Field is { } field ? labels.Fields[field] : "State",
                condition.Operator, condition.Actor, value) { Measure = condition.Measure };
        }

        ViewFilterGroup DescribeGroup(ViewFilter group) => new(group.Match,
            group.Conditions.Select(DescribeTerm).ToArray(), (group.Groups ?? []).Select(DescribeGroup).ToArray());
        var filter = view.Filter is null ? null : DescribeGroup(view.Filter);

        return new ViewPresentation(custom is null ? catalog.ViewLabel(viewId) : labels.Label!, view.TypeId, labels.Label!, columns, card, lanes,
            view.Sort,
            labels.Fields.GetValueOrDefault(view.Sort.Field, "Document ID"), filter?.Match, filter?.Conditions ?? [], groupCount,
            await documents.ReferenceLabelsAsync(workspaceId, references, reader, ct)) { FilterGroups = filter?.Groups ?? [] };
    }
}
