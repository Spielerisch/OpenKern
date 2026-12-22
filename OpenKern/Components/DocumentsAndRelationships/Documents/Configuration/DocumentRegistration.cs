using OpenKern.Components.DocumentsAndRelationships.DocumentArchives.Contracts;
using OpenKern.Components.DocumentsAndRelationships.DocumentArchives.DataAccess;
using OpenKern.Components.DocumentsAndRelationships.DocumentHistory.Contracts;
using OpenKern.Components.DocumentsAndRelationships.DocumentHistory.DataAccess;
using OpenKern.Components.DocumentsAndRelationships.DocumentNumbers.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.Business;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Documents.DataAccess;
using OpenKern.Components.DocumentsAndRelationships.DocumentValidation.Business;
using OpenKern.Components.DocumentsAndRelationships.DocumentValidation.Contracts;
using OpenKern.Components.DocumentsAndRelationships.RelationshipRules.Contracts;
using OpenKern.Components.DocumentsAndRelationships.RelationshipRules.DataAccess;
using OpenKern.Components.DocumentsAndRelationships.Relationships.Business;
using OpenKern.Components.DocumentsAndRelationships.Relationships.Contracts;
using OpenKern.Components.DocumentsAndRelationships.Relationships.DataAccess;
using OpenKern.Components.WorkflowAndDelivery.TransitionAttempts.Contracts;

namespace OpenKern.Components.DocumentsAndRelationships.Documents.Configuration;

internal static class DocumentRegistration
{
    public static IServiceCollection AddDocumentOperations(this IServiceCollection services)
    {
        services.AddScoped<DocumentWriter>();
        services.AddScoped<ITransactionalDocumentEdits>(provider => provider.GetRequiredService<DocumentWriter>());
        services.AddScoped<IIncomingRelationships, IncomingRelationships>();
        services.AddScoped<IncomingRelationshipOperations>();
        services.AddScoped<IncomingLinkStore>();
        services.AddScoped<DocumentArchiveWriter>();
        services.AddScoped<IDocumentArchives, DocumentArchivesStore>();
        services.AddScoped<ICheckedTransitionCommit>(provider => provider.GetRequiredService<DocumentWriter>());
        services.AddScoped<DocumentQueries>();
        services.AddSingleton<SubjectDirectory>();
        services.AddSingleton<ISubjectDirectory>(sp => sp.GetRequiredService<SubjectDirectory>());
        services.AddScoped<DocumentBrowsing>();
        services.AddScoped<IRelatedDocumentRows>(provider => provider.GetRequiredService<DocumentBrowsing>());
        services.AddScoped<DocumentRepository>();
        services.AddScoped<IArchivedDocumentStore, ArchivedDocumentStore>();
        services.AddScoped<IDocumentFieldErasure>(provider => provider.GetRequiredService<DocumentRepository>());
        services.AddScoped<IDocuments, DocumentOperations>();
        services.AddScoped<IDocumentHistory, DocumentHistoryStore>();
        services.AddScoped<IDocumentNumbers, DocumentNumbers.DataAccess.DocumentNumbers>();
        services.AddSingleton<IDocumentValues, DocumentValues>();
        services.AddScoped<IMigrationDocumentStore, MigrationDocumentStore>();
        services.AddScoped<IMigrationDocuments, MigrationDocuments>();
        services.AddScoped<ReferenceTargets>();
        services.AddScoped<IDeletedReferenceReads, DeletedReferenceReads>();
        services.AddScoped<IRelationshipRules, RelationshipRules.Business.RelationshipRules>();
        return services;
    }
}
