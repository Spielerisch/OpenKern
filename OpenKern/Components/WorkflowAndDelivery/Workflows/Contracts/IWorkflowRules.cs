using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;

namespace OpenKern.Components.WorkflowAndDelivery.Workflows.Contracts;

internal interface IWorkflowRules
{
    TransitionDefinition Resolve(DocumentTypeDefinition type, string? currentState, string transactionId);
}