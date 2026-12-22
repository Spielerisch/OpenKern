using Microsoft.EntityFrameworkCore;
using OpenKern.Components.AccessAndAdministrativeHistory.WorkspaceHistory.Contracts;
using OpenKern.Components.AccessAndAdministrativeHistory.WorkspaceHistory.DataAccess;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.Business;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.Configuration.DataAccess;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionMigrations.Business;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionMigrations.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Business;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.DataAccess;
using OpenKern.Components.WorkspacesAndDefinitions.StartupProvisioning.Business;
using OpenKern.Components.WorkspacesAndDefinitions.StartupProvisioning.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.StartupProvisioning.DataAccess;
using OpenKern.Components.WorkspacesAndDefinitions.Workspaces.Business;
using OpenKern.Components.WorkspacesAndDefinitions.Workspaces.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.Workspaces.DataAccess;

namespace OpenKern.CrossCutting.Persistence;

internal static class WorkspacePersistenceRegistration
{
    internal static IServiceCollection AddWorkspacePersistence(this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddDbContext<OpenKernDbContext>(options =>
            options.UseNpgsql(configuration.GetConnectionString("OpenKern")));

        services.AddScoped<SerializableWrite>();
        services.AddScoped<RepeatableRead>();
        services.AddScoped<IWorkspaceCreation, WorkspaceCreation>();
        services.AddScoped<IWorkspaceRepository, WorkspaceRepository>();
        services.AddScoped<InitialWorkspaceWriter>();
        services.AddScoped<IStartupWorkspaces>(provider => provider.GetRequiredService<InitialWorkspaceWriter>());
        services.AddScoped<StartupInputs>();
        services.AddScoped<IStartupInputs>(provider => provider.GetRequiredService<StartupInputs>());
        services.AddScoped<IStartupStatus>(provider => provider.GetRequiredService<StartupInputs>());
        services.AddScoped<StartupProvisioner>();
        services.AddHostedService<StartupProvisioningService>();
        services.AddScoped<IProposalStore, ProposalStore>();
        services.AddScoped<IProposalReview, ProposalReview>();
        services.AddScoped<IProposalEdits, ProposalReview>();
        services.AddScoped<ProposalCommands>();
        services.AddScoped<IProposalAssessment, ProposalAssessment>();
        services.AddScoped<IDefinitionRepository, DefinitionRepository>();
        services.AddScoped<IRetiredFields, RetiredFields>();
        services.AddScoped<IRetiredFieldAdministration, RetiredFieldAdministration>();
        services.AddScoped<RetiredFieldPolicyChanges>();
        services.AddScoped<IDefinitionVersions, WorkspaceDefinitions>();
        services.AddScoped<IDefinitionReader, WorkspaceDefinitions>();
        services.AddScoped<IRecoveryDefinition, WorkspaceDefinitions>();
        services.AddScoped<IDocumentDefinitionSource, WorkspaceDefinitions>();
        services.AddScoped<IMigrationApplication, MigrationApplication>();
        services.AddScoped<InitialDefinitionActivation>();
        services.AddScoped<IInitialWorkspaceActivation>(provider =>
            provider.GetRequiredService<InitialDefinitionActivation>());
        services.AddScoped<IWorkspaceHistoryWriter, WorkspaceHistoryWriter>();
        services.AddScoped<IWorkspaceHistory, WorkspaceHistoryReader>();
        services.AddScoped<WorkspaceHistoryQuery>();
        return services;
    }
}