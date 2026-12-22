using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.QueriesAndExport.Views.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Business;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.CrossCutting.ErrorHandling;

namespace OpenKern.Components.QueriesAndExport.Views.Business;

internal static class DocumentTableDefinition
{
    internal static SharedViewDefinition Resolve(DocumentTableQuery query, DocumentTypeDefinition type,
        DocumentAuthority reader)
    {
        if (query.Sort is { } sort &&
            (sort.Direction is not ("asc" or "desc") || !Scalar(sort.Field))) throw Invalid();
        if (query.Filter is { } filter)
        {
            if (!ValidGroup(filter, 0) || filter.AllConditions().Take(101).Count() > 100)
                throw Invalid();
            foreach (var term in filter.AllConditions())
            {
                if (term is null) throw Invalid();
                if (term.Field is { } field)
                {
                    if (term.System is not null || !Scalar(field) ||
                        !ViewComparisons.Valid(type.Fields[field].Type, term)) throw Invalid();
                }
                else if (term.System != "state" || type.Workflow is null || !ViewComparisons.Valid("state", term) ||
                         ViewComparisons.StateIds(term.Value).Any(state => !type.Workflow.States.ContainsKey(state) ||
                             !reader.CanReadState(type, state)))
                    throw Invalid();
            }
        }

        // Stale or restricted display columns are omitted, just as on a published view.
        var columns = (query.Columns ?? type.Fields.Keys.ToArray())
            .Where(id => !string.IsNullOrEmpty(id) && reader.CanSeeField(query.TypeId, id)).Distinct().ToArray();
        var card = new Dictionary<string, string>();
        if (query.Card is { } slots)
        {
            foreach (var (slot, field) in slots)
            {
                var requiredType = slot switch
                {
                    "title" or "assignee" => "text", "group" => "reference", "flagged" => "boolean", _ => null
                };
                if (requiredType is not null && Scalar(field) && type.Fields[field].Type == requiredType)
                    card[slot] = field;
            }
        }
        else if (type.DisplayField is { } title && Scalar(title) && type.Fields[title].Type == "text")
            card["title"] = title;

        return new SharedViewDefinition(type.Label, query.TypeId, query.Sort ?? new ViewSort("", "asc"))
            { Columns = columns, Card = card, Filter = query.Filter };

        bool Scalar(string field) => !string.IsNullOrEmpty(field) && reader.CanSeeField(query.TypeId, field) &&
                                    !type.Fields[field].Multiple;
    }

    private static bool ValidGroup(ViewFilter? group, int depth) =>
        group is { Match: "all" or "any", Conditions.Count: <= 100 } && depth <= 3 &&
        (group.Conditions.Count > 0 || group.Groups is { Count: > 0 }) &&
        (group.Groups is null || group.Groups.Count <= 100 && group.Groups.All(g => ValidGroup(g, depth + 1)));

    private static WorkspaceProblemException Invalid() =>
        new(422, "invalid_query", "Choose available fields, operators and values for this document type.");
}
