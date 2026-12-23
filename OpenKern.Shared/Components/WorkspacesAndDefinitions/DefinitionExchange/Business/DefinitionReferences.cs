using System.Text.Json;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Business;

public sealed class DefinitionReferences
{
    private readonly WorkspaceDefinition _definition;
    private readonly List<DefinitionIssue> _issues = [];

    private DefinitionReferences(WorkspaceDefinition definition)
    {
        _definition = definition;
    }

    public static IReadOnlyList<DefinitionIssue> Validate(WorkspaceDefinition definition)
    {
        return new DefinitionReferences(definition).Check();
    }

    private IReadOnlyList<DefinitionIssue> Check()
    {
        CheckTranslations();
        if (_definition.Appearance is { } appearance)
        {
            var path = DefinitionPath.Create("appearance");
            if (appearance.Theme is { } theme)
                foreach (var (mode, token) in theme.InvalidTokens())
                    _issues.Add(new DefinitionIssue("invalid_theme", path.Combine("theme", mode, token).ToString(),
                        "Unsupported theme token or value."));
            foreach (var id in appearance.DocumentTypes.Keys)
                Check(id, _definition.DocumentTypes, "document type", path.Combine("documentTypes", id));
            foreach (var (id, states) in appearance.States)
                if (_definition.DocumentTypes.TryGetValue(id, out var type))
                    foreach (var state in states.Keys)
                        Check(state, type.Workflow?.States, "state", path.Combine("states", id, state));
                else Unknown("document type", id, path.Combine("states", id));
            foreach (var id in appearance.Records.Keys)
                if (!Guid.TryParseExact(id, "D", out var record) || record.ToString("D") != id)
                    _issues.Add(new DefinitionIssue("invalid_document_id", path.Combine("records", id).ToString(),
                        "Use the canonical document UUID."));
        }

        foreach (var (id, type) in _definition.DocumentTypes)
            CheckDocumentType(type, DefinitionPath.Create("documentTypes", id));

        foreach (var (id, view) in _definition.Views)
            CheckView(view, DefinitionPath.Create("views", id));

        foreach (var (role, grants) in _definition.Roles)
        foreach (var (type, grant) in grants.Documents)
        {
            var path = DefinitionPath.Create("roles", role, "documents", type);
            if (_definition.DocumentTypes.TryGetValue(type, out var documentType))
            {
                CheckNames(grant.Transitions, documentType.Workflow?.Transitions, "transaction",
                    path.Combine("transitions"));
                foreach (var (transition, condition) in grant.ConditionalTransitions)
                {
                    var at = path.Combine("conditionalTransitions", transition);
                    Check(transition, documentType.Workflow?.Transitions, "transition", at);
                    Check(condition, documentType.Conditions, "condition", at);
                    if (grant.Transitions.Contains(transition))
                        _issues.Add(new DefinitionIssue("duplicate_grant", at.ToString(),
                            "Choose either an unconditional or a conditional grant for this role and transition."));
                }

                for (var i = 0; i < grant.ReadWhen.Count; i++)
                {
                    var at = path.Combine("readWhen", i);
                    var condition = grant.ReadWhen[i];
                    if (condition.Condition is { } saved)
                        Check(saved, documentType.Conditions, "condition", at.Combine("condition"));
                    if (condition.AssigneeField is { } field &&
                        documentType.Fields.GetValueOrDefault(field)?.Type != "text")
                        _issues.Add(new DefinitionIssue("invalid_assignee", at.Combine("assigneeField").ToString(),
                            "Choose a text field holding an OIDC subject."));
                    if (condition.States is { } states)
                        CheckArchiveStates(states, documentType, at.Combine("states"));
                }
            }
            else
            {
                Unknown("document type", type, path);
            }
        }

        for (var i = 0; i < _definition.ClaimMappings.Count; i++)
            Check(_definition.ClaimMappings[i].Role, _definition.Roles, "role",
                DefinitionPath.Create("claimMappings", i, "role"));

        return _issues;
    }

    private void CheckTranslations()
    {
        if (_definition.DefaultLanguage is { } language && !LanguageTag.IsValid(language))
            _issues.Add(new DefinitionIssue("invalid_language", "/defaultLanguage",
                "Use a well-formed BCP 47 language tag."));
        var languages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (tag, labels) in _definition.Translations)
        {
            var path = DefinitionPath.Create("translations", tag);
            if (!LanguageTag.IsValid(tag))
                _issues.Add(new DefinitionIssue("invalid_language", path.ToString(),
                    "Use a well-formed BCP 47 language tag."));
            else if (!languages.Add(tag))
                _issues.Add(new DefinitionIssue("duplicate_language", path.ToString(),
                    "Language tags are case-insensitive."));
            foreach (var id in labels.Views.Keys) Check(id, _definition.Views, "view", path.Combine("views", id));
            foreach (var id in labels.Roles.Keys) Check(id, _definition.Roles, "role", path.Combine("roles", id));
            foreach (var (id, typeLabels) in labels.DocumentTypes)
            {
                var typePath = path.Combine("documentTypes", id);
                if (!_definition.DocumentTypes.TryGetValue(id, out var type))
                {
                    Unknown("document type", id, typePath);
                    continue;
                }

                foreach (var field in typeLabels.Fields.Keys)
                    Check(field, type.Fields, "field", typePath.Combine("fields", field));
                foreach (var state in typeLabels.States.Keys)
                    Check(state, type.Workflow?.States, "state", typePath.Combine("states", state));
                foreach (var action in typeLabels.Transitions.Keys)
                    Check(action, type.Workflow?.Transitions, "transition", typePath.Combine("transitions", action));
            }
        }
    }

    private void CheckView(SharedViewDefinition view, DefinitionPath path)
    {
        if (!_definition.DocumentTypes.TryGetValue(view.TypeId, out var type))
        {
            Unknown("document type", view.TypeId, path.Combine("typeId"));
            return;
        }

        foreach (var (slot, fieldId) in view.Card)
        {
            var at = path.Combine("card", slot);
            if (!type.Fields.TryGetValue(fieldId, out var field)) Unknown("field", fieldId, at);
            else if (field.Multiple ||
                     field.Type != slot switch { "group" => "reference", "flagged" => "boolean", _ => "text" })
                _issues.Add(new DefinitionIssue("invalid_card_field", at.ToString(),
                    $"Choose a compatible scalar field for {slot}."));
        }

        CheckNames(view.Columns, type.Fields, "field", path.Combine("columns"));
        Check(view.Sort.Field, type.Fields, "field", path.Combine("sort", "field"));
        if (type.Fields.GetValueOrDefault(view.Sort.Field)?.Multiple == true)
            _issues.Add(new DefinitionIssue("invalid_sort", path.Combine("sort", "field").ToString(),
                "Sort by a scalar field."));
        if (view.Filter is { } filter) CheckFilter(filter, type, path.Combine("filter"));
    }

    private void CheckFilter(ViewFilter filter, DocumentTypeDefinition type, DefinitionPath path)
    {
        if (filter.Groups is { } groups)
            for (var i = 0; i < groups.Count; i++)
                CheckFilter(groups[i], type, path.Combine("groups", i));
        for (var i = 0; i < filter.Conditions.Count; i++)
        {
            var condition = filter.Conditions[i];
            var at = path.Combine("conditions", i);
            if (condition.Field is null)
            {
                if (!ViewComparisons.Valid("state", condition) || type.Workflow is null && condition.Value.ValueKind == JsonValueKind.Undefined)
                    _issues.Add(new DefinitionIssue("invalid_condition", at.ToString(),
                        "Choose a valid workflow state condition."));
                else
                    foreach (var state in ViewComparisons.StateIds(condition.Value))
                        Check(state, type.Workflow?.States, "state", at.Combine("value"));
            }
            else if (!type.Fields.TryGetValue(condition.Field, out var field))
            {
                Unknown("field", condition.Field, at.Combine("field"));
            }
            else if (field.Multiple || !ValidComparison(field.Type, condition))
            {
                _issues.Add(new DefinitionIssue("invalid_condition", at.ToString(),
                    $"The comparison is invalid for a {field.Type} field."));
            }
        }
    }

    public static bool ValidComparison(string fieldType, ViewCondition condition) => ViewComparisons.Valid(fieldType, condition);

    private void CheckDocumentType(DocumentTypeDefinition type, DefinitionPath path)
    {
        if (type.DisplayField is { } display && type.Fields.GetValueOrDefault(display)?.Type != "text")
            _issues.Add(new DefinitionIssue("invalid_display_field", path.Combine("displayField").ToString(),
                "Choose a text field on this document type."));
        foreach (var (id, condition) in type.Conditions)
        {
            var at = path.Combine("conditions", id);
            if (!type.Fields.TryGetValue(condition.Field, out var source))
                Unknown("field", condition.Field, at.Combine("field"));
            else if (source.Type switch
                     {
                         "text" => condition.Actor is null && condition.Value.ValueKind != JsonValueKind.String,
                         "boolean" => condition.Actor is not null ||
                                      condition.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False),
                         _ => true
                     })
                _issues.Add(new DefinitionIssue("invalid_condition", at.ToString(),
                    "Choose a text or Boolean field and a matching operand. Current user compares a text field with the caller’s subject."));
        }

        for (var i = 0; i < type.SearchFields.Count; i++)
            if (type.Fields.GetValueOrDefault(type.SearchFields[i])?.Type != "text")
                _issues.Add(new DefinitionIssue("invalid_search_field", path.Combine("searchFields", i).ToString(),
                    "Choose a text field to search."));
        foreach (var (id, field) in type.Fields)
        {
            var fieldPath = path.Combine("fields", id);
            if (field.EditWhen is { } condition)
                Check(condition, type.Conditions, "condition", fieldPath.Combine("editWhen"));
            if (field.TargetType is { } target)
            {
                Check(target, _definition.DocumentTypes, "document type", fieldPath.Combine("targetType"));
                if (_definition.DocumentTypes.TryGetValue(target, out var targetType))
                    CheckNames(field.EligibleStates, targetType.Workflow?.States, "target state",
                        fieldPath.Combine("eligibleStates"));
            }

            CheckNames(field.ReadRoles, _definition.Roles, "role", fieldPath.Combine("readRoles"));
            CheckNames(field.EditRoles, _definition.Roles, "role", fieldPath.Combine("editRoles"));
            CheckArchiveStates(field.ReadStates, type, fieldPath.Combine("readStates"));
            CheckNames(field.EditStates, type.Workflow?.States, "state", fieldPath.Combine("editStates"));
        }

        for (var i = 0; i < type.Unique.Count; i++)
            CheckNames(type.Unique[i], type.Fields, "field", path.Combine("unique", i));
        for (var i = 0; i < type.HistoricalStates.Count; i++)
            if (type.Workflow?.States.ContainsKey(type.HistoricalStates[i]) == true)
                _issues.Add(new DefinitionIssue("active_historical_state", path.Combine("historicalStates", i).ToString(),
                    "A historical state cannot also be an active workflow state."));
        foreach (var (action, states) in type.ActionStates)
            if (DocumentTypeDefinition.UsesArchiveState(action))
                CheckArchiveStates(states, type, path.Combine("actionStates", action));
            else
                CheckNames(states, type.Workflow?.States, "state", path.Combine("actionStates", action));
        for (var i = 0; i < type.FieldRules.Count; i++)
        {
            var rule = type.FieldRules[i];
            var at = path.Combine("fieldRules", i);
            Check(rule.Field, type.Fields, "field", at.Combine("field"));
            Check(rule.OtherField, type.Fields, "field", at.Combine("otherField"));
            if (type.Fields.TryGetValue(rule.Field, out var left) && type.Fields.TryGetValue(rule.OtherField,
                                                                      out var right)
                                                                  && (rule.Field == rule.OtherField ||
                                                                      left.Type != right.Type ||
                                                                      left.Type is not ("date" or "quantity")))
                _issues.Add(new DefinitionIssue("invalid_field_rule", at.ToString(),
                    "Compare two distinct dates or two distinct quantities on this document type."));
        }

        if (type.Workflow is not { } workflow) return;
        var workflowPath = path.Combine("workflow");
        CheckNames(workflow.StateOrder, workflow.States, "state", workflowPath.Combine("stateOrder"));
        Check(workflow.InitialState, workflow.States, "state", workflowPath.Combine("initialState"));
        foreach (var (id, transition) in workflow.Transitions)
        {
            var transactionPath = workflowPath.Combine("transitions", id);
            Check(transition.From, workflow.States, "state", transactionPath.Combine("from"));
            Check(transition.To, workflow.States, "state", transactionPath.Combine("to"));
            CheckNames(transition.RequiredFields, type.Fields, "field", transactionPath.Combine("requiredFields"));
            if (transition.RunWhen is { } condition)
                Check(condition, type.Conditions, "condition", transactionPath.Combine("runWhen"));
            foreach (var (field, predicate) in transition.RequiredFieldsWhen)
            {
                var at = transactionPath.Combine("requiredFieldsWhen", field);
                Check(field, type.Fields, "field", at);
                Check(predicate, type.Conditions, "condition", at);
            }
        }
    }

    private void CheckArchiveStates(IReadOnlyList<string> states, DocumentTypeDefinition type, DefinitionPath path)
    {
        for (var i = 0; i < states.Count; i++)
            if (!type.HistoricalStates.Contains(states[i]))
                Check(states[i], type.Workflow?.States, "state", path.Combine(i));
    }

    private void CheckNames<T>(IReadOnlyList<string> names, IReadOnlyDictionary<string, T>? targets, string kind,
        DefinitionPath path)
    {
        for (var i = 0; i < names.Count; i++)
            Check(names[i], targets, kind, path.Combine(i));
    }

    private void Check<T>(string name, IReadOnlyDictionary<string, T>? targets, string kind, DefinitionPath path)
    {
        if (targets is null || !targets.ContainsKey(name))
            Unknown(kind, name, path);
    }

    private void Unknown(string kind, string name, DefinitionPath path)
    {
        _issues.Add(new DefinitionIssue("unknown_reference", path.ToString(), $"Unknown {kind} '{name}'."));
    }
}
