using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

namespace OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;

internal sealed partial record DocumentAuthority
{
    // Call on a record-bound authority before projecting its fields for display.
    public DocumentCapabilities Capabilities(string typeId, bool archived, bool pending)
    {
        return Capabilities(typeId, archived, pending, new DefinitionLabels(Definition, null).TypeLabels(typeId));
    }

    public bool CanReplaceSet(FieldDefinition field) =>
        !field.Multiple || field.TargetType is null || ReadableDocumentIds(field.TargetType) is null;

    public ReadableField DescribeField(string typeId, string fieldId, DocumentTypeLabels labels)
    {
        var field = Definition.DocumentTypes[typeId].Fields[fieldId];
        return new ReadableField(fieldId, labels.Fields[fieldId], field.Type, field.Multiple, field.TargetType)
        {
            Required = field.Required,
            EligibleStates = field.EligibleStates,
            CanReplaceSet = CanReplaceSet(field)
        };
    }

    public DocumentCapabilities Capabilities(string typeId, bool archived, bool pending, DocumentTypeLabels labels)
    {
        var transitions = new Dictionary<string, TransitionCapability>();
        var canReadHistory = CanAct(typeId, "readHistory");
        if (archived || pending)
            return new DocumentCapabilities(pending, [], transitions)
            {
                CanReadHistory = canReadHistory, CanRestore = archived && !pending && CanAct(typeId, "restore")
            };
        var type = Definition.DocumentTypes[typeId];
        if (type.Workflow is { } workflow)
            foreach (var (id, action) in workflow.Transitions)
            {
                if (action.From != State || !CanTransition(typeId, id)) continue;
                var visibleConditions = action.RequiredFieldsWhen.Where(pair => CanSeeField(typeId, pair.Key) &&
                    CanReadField(typeId, type.Conditions[pair.Value].Field)).ToArray();
                var required = action.RequiredFields.Concat(visibleConditions.Where(pair => Matches(typeId, pair.Value))
                    .Select(pair => pair.Key));
                transitions[id] =
                    new TransitionCapability(required.Where(field => CanSeeField(typeId, field)).Distinct().ToArray())
                    {
                        Label = labels.Transitions[id], TargetState = action.To, TargetLabel = labels.States[action.To],
                        RequiresCheck = action.Checks.Count > 0,
                        InputFields = action.RequiredFields.Where(field => CanSeeField(typeId, field))
                            .Concat(visibleConditions.Select(pair => pair.Key)).Distinct().ToArray()
                    };
            }

        var editable = CanAct(typeId, "edit")
            ? type.Fields.Keys.Where(field => CanSeeField(typeId, field) && CanEditField(typeId, field)).ToArray()
            : [];
        return new DocumentCapabilities(false, editable, transitions)
            { CanReadHistory = canReadHistory, CanArchive = CanAct(typeId, "archive") };
    }
}