using Microsoft.Extensions.DependencyInjection.Extensions;
using OpenKern.Components.WorkflowAndDelivery.CheckDelivery.Business;
using OpenKern.Components.WorkflowAndDelivery.CheckDelivery.Contracts;
using OpenKern.Components.WorkflowAndDelivery.CheckDelivery.DataAccess;
using OpenKern.Components.WorkflowAndDelivery.Destinations.Business;
using OpenKern.Components.WorkflowAndDelivery.Destinations.Contracts;
using OpenKern.Components.WorkflowAndDelivery.Destinations.DataAccess;
using OpenKern.Components.WorkflowAndDelivery.NotificationDelivery.Business;
using OpenKern.Components.WorkflowAndDelivery.NotificationDelivery.Contracts;
using OpenKern.Components.WorkflowAndDelivery.NotificationDelivery.DataAccess;
using OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Business;
using OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Contracts;
using OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.DataAccess;
using OpenKern.Components.WorkflowAndDelivery.Workflows.Business;
using OpenKern.Components.WorkflowAndDelivery.Workflows.Contracts;
using OpenKern.Components.WorkflowAndDelivery.Workflows.DataAccess;

namespace OpenKern.Components.WorkflowAndDelivery.Workflows.Configuration;

internal static class WorkflowDeliveryRegistration
{
    public static IServiceCollection AddWorkflowDelivery(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IWorkflowRules, WorkflowRules>();
        services.AddDataProtection();
        services.AddSingleton<DestinationCatalog>();
        services.AddSingleton<IDeliveryWakeups, DeliveryWakeups>();
        services.AddScoped<IDestinationStore, DestinationStore>();
        services.AddScoped<ICheckStore, CheckStore>();
        services.AddScoped<INotificationStore, NotificationStore>();
        services.AddScoped<IAttemptReader, AttemptReader>();
        services.AddScoped<IAttemptStore, AttemptStore>();
        services.AddScoped<IDestinationAdministration, DestinationAdministration>();
        services.AddScoped<DestinationCommands>();
        services.AddScoped<IDeliveryOperations, DeliveryOperations>();
        services.AddScoped<DeliveryCommands>();
        services.AddScoped<IDeliveryDestinations, DeliveryDestinations>();
        services.AddScoped<ITransitionAttempts, TransitionAttempts.Business.TransitionAttempts>();
        services.AddScoped<ICheckOutbox, CheckOutbox>();
        services.AddScoped<INotificationOutbox, NotificationOutbox>();
        services.AddScoped<ICheckDeliveryQueue, CheckDeliveryQueue>();
        services.AddScoped<INotificationDeliveryQueue, NotificationQueue>();
        services.AddScoped<CheckDecision>();
        services.AddScoped<ReceiverApprovalKeys>();
        services.AddScoped<IAttemptOutcomes, AttemptOutcomes>();
        services.AddScoped<IAttemptQueries, AttemptQueries>();
        services.AddScoped<AttemptCancellation>();
        services.AddScoped<ICheckReader, CheckReader>();
        services.AddHttpClient("OpenKern.Delivery")
            .RemoveAllLoggers() // A receiver URL path can itself be a secret.
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
                { AllowAutoRedirect = false, UseCookies = false });
        services.AddHostedService<DeliveryWorker>();
        return services;
    }
}