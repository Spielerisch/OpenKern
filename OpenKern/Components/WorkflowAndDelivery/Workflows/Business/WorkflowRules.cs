using OpenKern.Components.WorkflowAndDelivery.Workflows.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.CrossCutting.ErrorHandling;

namespace OpenKern.Components.WorkflowAndDelivery.Workflows.Business;

internal sealed class WorkflowRules : IWorkflowRules
{
    public TransitionDefinition Resolve(DocumentTypeDefinition type, string? currentState, string transactionId)
    {
        if (type.Workflow is null || !type.Workflow.Transitions.TryGetValue(transactionId, out var transition))
            throw new WorkspaceProblemException(422, "unknown_transition", "The document type has no such transition.");
        if (currentState != transition.From)
            throw new WorkspaceProblemException(409, "invalid_transition_state",
                "The transition is unavailable in the current state.");
        return transition;
    }
}