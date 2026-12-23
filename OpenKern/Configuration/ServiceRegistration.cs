using System.Diagnostics;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using OpenKern.Components.AccessAndAdministrativeHistory.AdminRecovery.Business;
using OpenKern.Components.AccessAndAdministrativeHistory.AdminRecovery.Contracts;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Business;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.DataAccess;
using OpenKern.Components.AccessAndAdministrativeHistory.DocumentGrants.Business;
using OpenKern.Components.AccessAndAdministrativeHistory.DocumentGrants.Contracts;
using OpenKern.Components.AccessAndAdministrativeHistory.DocumentGrants.DataAccess;
using OpenKern.Components.AccessAndAdministrativeHistory.RoleAssignments.Business;
using OpenKern.Components.AccessAndAdministrativeHistory.RoleAssignments.Contracts;
using OpenKern.Components.AccessAndAdministrativeHistory.RoleAssignments.DataAccess;
using OpenKern.Components.DocumentsAndRelationships.ArchivedRecordErasure.Configuration;
using OpenKern.Components.DocumentsAndRelationships.Documents.Configuration;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.DataAccess;
using OpenKern.Components.DocumentsAndRelationships.RetiredFieldPurges.Configuration;
using OpenKern.Components.QueriesAndExport.Exports.Business;
using OpenKern.Components.QueriesAndExport.Exports.Contracts;
using OpenKern.Components.QueriesAndExport.Search.Business;
using OpenKern.Components.QueriesAndExport.Search.Contracts;
using OpenKern.Components.QueriesAndExport.Search.DataAccess;
using OpenKern.Components.QueriesAndExport.Views.Business;
using OpenKern.Components.QueriesAndExport.Views.Contracts;
using OpenKern.Components.QueriesAndExport.Views.DataAccess;
using OpenKern.Components.WorkflowAndDelivery.Destinations.Business;
using OpenKern.Components.WorkflowAndDelivery.Destinations.Contracts;
using OpenKern.Components.WorkflowAndDelivery.Workflows.Configuration;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Business;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Configuration;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Contracts;
using OpenKern.Components.WorkspacesAndDefinitions.Themes.Business;
using OpenKern.Components.WorkspacesAndDefinitions.Themes.DataAccess;
using OpenKern.CrossCutting.Authentication;
using OpenKern.CrossCutting.ErrorHandling;
using OpenKern.CrossCutting.Persistence;

namespace OpenKern.Configuration;

internal static class ServiceRegistration
{
    internal static void AddOpenKernServices(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddControllers().AddJsonOptions(options =>
            options.JsonSerializerOptions.AllowDuplicateProperties = false);
        services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
        {
            var details = context.ProblemDetails;
            details.Extensions.TryAdd("traceId", Activity.Current?.Id ?? context.HttpContext.TraceIdentifier);
            details.Extensions.TryAdd("code", details.Status switch
            {
                400 => "invalid_request",
                401 => "unauthenticated",
                403 => "forbidden",
                404 => "not_found",
                _ => "request_failed"
            });
        });
        services.AddExceptionHandler<WorkspaceExceptionHandler>();
        services.AddInstallationAuthentication(configuration);
        services.AddHttpContextAccessor();
        services.AddScoped<IWorkspaceAccess, WorkspaceAccess>();
        services.AddScoped<ActorEvidenceStore>();
        services.AddScoped<WorkspaceMembershipReader>();
        services.AddScoped<IRoleAssignmentStore, RoleAssignmentStore>();
        services.AddScoped<IRoleAssignments, RoleAssignmentAdministration>();
        services.AddScoped<RoleAssignmentCommands>();
        services.AddScoped<IAdminRecovery, AdminRecovery>();
        services.AddScoped<AdminMappingRepair>();
        services.AddScoped<IDocumentAccessStore, DocumentAccessStore>();
        services.AddScoped<IDocumentAccess, DocumentAccess>();
        services.AddScoped<IDocumentGrantStore, DocumentGrantStore>();
        services.AddScoped<IDocumentReadGrants, DocumentReadGrants>();
        services.AddScoped<DocumentReadGrantWriter>();
        services.AddScoped<IDocumentGrantErasure, DocumentReadGrantWriter>();
        services.AddScoped<IDocumentReceipts, DocumentReceipts>();
        services.AddDocumentOperations();
        services.AddScoped<ISharedViews, SharedViews>();
        services.AddScoped<IViewExportRows, ViewExportRows>();
        services.AddScoped<IExportCursor, ExportCursor>();
        services.AddScoped<ICsvExports, CsvExports>();
        services.AddScoped<SharedViewQuery>();
        services.AddScoped<ViewDocuments>();
        services.AddScoped<BoardPresentation>();
        services.AddScoped<IDocumentSearch, DocumentSearch>();
        services.AddScoped<SearchQueries>();
        services.AddScoped<SearchStore>();
        services.AddScoped<ICollectionSearch>(sp => sp.GetRequiredService<SearchStore>());
        services.AddArchivedRecordErasure();
        services.AddRetiredFieldPurges();
        services.AddWorkflowDelivery();
        services.AddScoped<IWorkspaceOpenApi, WorkspaceDocumentSchema>();
        services.AddSingleton<IDefinitionValidator, DefinitionValidator>();
        services.Configure<TranslationServiceSettings>(configuration.GetSection("TranslationService"));
        services.AddHttpClient<TranslationProvider>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(10);
            client.MaxResponseContentBufferSize = 64 * 1024;
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            { AllowAutoRedirect = false, UseCookies = false });
        services.AddScoped<ITranslationSuggestions, TranslationSuggestions>();
        services.AddScoped<IDestinationBindings, DestinationBindings>();
        services.AddScoped<IInstallationThemeStore, InstallationThemeStore>();
        services.AddScoped<IInstallationThemes, InstallationThemes>();
        services.AddWorkspacePersistence(configuration);
        services.AddOpenApi("documents", options => options.ShouldInclude = endpoint => endpoint.GroupName == "documents");
        services.AddOpenApi("external", options =>
        {
            options.OpenApiVersion = OpenApiSpecVersion.OpenApi3_1;
            options.ShouldInclude = endpoint => endpoint.GroupName == "external";
            options.AddDocumentTransformer(ExternalDeliveryDocumentation.DescribeAsync);
        });
        services.AddOpenApi(options =>
        {
            options.ShouldInclude = endpoint => endpoint.GroupName is null or "v1" or "external" or "documents";
            options.AddOperationTransformer((operation, context, _) =>
            {
                if (context.Description.HttpMethod is "PUT" or "POST" && operation.Parameters is { } parameters &&
                    parameters.Any(p => p.In == ParameterLocation.Path && p.Name == "proposalId"))
                    parameters.Add(new OpenApiParameter
                    {
                        Name = "If-Match", In = ParameterLocation.Header, Required = true,
                        Description = "Quoted revision from the proposal preview. Save and review any mapping changes before applying.",
                        Schema = new OpenApiSchema { Type = JsonSchemaType.String }
                    });
                return Task.CompletedTask;
            });
        });
        services.ConfigureAll<OpenApiOptions>(options => options.AddDocumentTransformer((document, context, _) =>
        {
            if (context.DocumentName != "documents")
                document.Info.Description = (document.Info.Description + "\n\n[Browse workspace document schemas](./workspaces/index.html)").TrimStart();
            document.Servers = [new OpenApiServer { Url = "../" }];
            document.Components ??= new OpenApiComponents();
            document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
            document.Components.SecuritySchemes["Bearer"] = new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "JWT"
            };
            document.Security =
                [new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference("Bearer", document)] = [] }];
            return Task.CompletedTask;
        }));
    }
}
