using OpenKern.Components.DocumentsAndRelationships.RetiredFieldPurges.Business;
using OpenKern.Components.DocumentsAndRelationships.RetiredFieldPurges.Contracts;
using OpenKern.Components.DocumentsAndRelationships.RetiredFieldPurges.DataAccess;

namespace OpenKern.Components.DocumentsAndRelationships.RetiredFieldPurges.Configuration;

internal static class FieldPurgeRegistration
{
    public static IServiceCollection AddRetiredFieldPurges(this IServiceCollection services)
    {
        services.AddScoped<IFieldPurges, FieldPurges>();
        services.AddScoped<FieldPurgeCommands>();
        services.AddScoped<IFieldPurgeRequests, FieldPurgeRequests>();
        return services;
    }
}