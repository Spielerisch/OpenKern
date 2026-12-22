using System.Text.Json;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.Components.DocumentsAndRelationships.RelationshipRules.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

namespace OpenKern.Components.QueriesAndExport.Views.Business;

internal static class ViewAppearance
{
    public static WorkspaceAppearance Project(WorkspaceAppearance appearance, DocumentAuthority reader, string viewId,
        string typeId, IReadOnlyList<DocumentView> items)
    {
        var type = reader.Definition.DocumentTypes[typeId];
        var subjects = type.Conditions.Values.Where(c => c.Actor is not null).Select(c => c.Field)
            .Concat(reader.Definition.Roles.Values.Where(r => r.Documents.ContainsKey(typeId))
                .SelectMany(r => r.Documents[typeId].ReadWhen).Select(c => c.AssigneeField).OfType<string>())
            .ToHashSet();
        if (reader.Definition.Views[viewId].Card.TryGetValue("assignee", out var assignee)) subjects.Add(assignee);
        var people = new HashSet<string> { reader.Actor.Subject };
        var records = new HashSet<string>();
        var states = new HashSet<string>();
        foreach (var row in items)
        {
            records.Add(row.DocumentId.ToString("D"));
            if (row.State is { } state) states.Add(state);
            foreach (var field in row.Fields.EnumerateObject()) Collect(field.Name, field.Value);
            if (row.CardFields is not null)
                foreach (var (field, value) in row.CardFields)
                    Collect(field, value);
        }

        void Collect(string field, JsonElement value)
        {
            if (subjects.Contains(field) && value.ValueKind == JsonValueKind.String) people.Add(value.GetString()!);
            if (type.Fields[field].TargetType is not { } target) return;
            foreach (var id in ReferenceIds.Read(value))
                if (reader.CanReadDocument(target, id))
                    records.Add(id.ToString("D"));
        }

        var result = new WorkspaceAppearance
        {
            Workspace = appearance.Workspace,
            People = appearance.People.Where(p => people.Contains(p.Key)).ToDictionary(),
            Records = appearance.Records.Where(p => records.Contains(p.Key)).ToDictionary(),
            Layouts = appearance.Layouts,
            Badges = appearance.Badges
        };
        if (appearance.DocumentTypes.TryGetValue(typeId, out var symbol)) result.DocumentTypes[typeId] = symbol;
        if (appearance.Navigation.TryGetValue(viewId, out var link)) result.Navigation[viewId] = link;
        if (appearance.States.TryGetValue(typeId, out var styles))
            result.States[typeId] = styles.Where(p => states.Contains(p.Key)).ToDictionary();
        return result;
    }
}