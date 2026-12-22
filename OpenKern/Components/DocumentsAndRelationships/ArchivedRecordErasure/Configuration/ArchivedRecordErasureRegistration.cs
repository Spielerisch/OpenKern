using OpenKern.Components.DocumentsAndRelationships.ArchivedRecordErasure.Business;
using OpenKern.Components.DocumentsAndRelationships.ArchivedRecordErasure.Contracts;

namespace OpenKern.Components.DocumentsAndRelationships.ArchivedRecordErasure.Configuration;

internal static class ArchivedRecordErasureRegistration
{
    public static IServiceCollection AddArchivedRecordErasure(this IServiceCollection services)
    {
        services.AddScoped<IArchivedRecordErasure, ArchivedRecordOperations>();
        services.AddScoped<ArchivedRecordErasureCommand>();
        return services;
    }
}