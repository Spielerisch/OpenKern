using System.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using OpenKern.CrossCutting.ErrorHandling;

namespace OpenKern.CrossCutting.Persistence;

internal sealed class SerializableWrite(IServiceScopeFactory scopeFactory)
{
    // All owners resolved in an attempt share its scoped context. A retry discards
    // the old change tracker and re-evaluates authorization and readiness.
    public async Task<TResult> RunAsync<TCommand, TResult>(
        Func<TCommand, CancellationToken, Task<TResult>> execute, CancellationToken ct,
        bool revalidateUniqueValues = false)
        where TCommand : notnull
    {
        for (var attempt = 1;; attempt++)
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<OpenKernDbContext>();
                await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                var command = scope.ServiceProvider.GetRequiredService<TCommand>();
                var result = await execute(command, ct);
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                return result;
            }
            // During migration an edit can race a rebuilt reservation. Reassess
            // the documents before returning any caller-visible conflict details.
            catch (Exception ex) when (IsSerializationFailure(ex) ||
                                       (revalidateUniqueValues && IsDocumentUniquenessConflict(ex)))
            {
                if (attempt == 3)
                    throw new WorkspaceProblemException(503, "serialization_failure",
                        "Please retry the workspace change.");
            }
            catch (Exception ex) when (IsDocumentUniquenessConflict(ex))
            {
                throw new WorkspaceProblemException(409, "unique_conflict",
                    "A unique field or field combination is already in use.");
            }
    }

    private static bool IsDocumentUniquenessConflict(Exception ex)
    {
        return ex.GetBaseException() is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "pk_document_unique_values"
        };
    }

    private static bool IsSerializationFailure(Exception failure)
    {
        return failure.GetBaseException() is PostgresException
            {
                SqlState: PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected
            }
            or PostgresException
            {
                SqlState: PostgresErrorCodes.UniqueViolation,
                ConstraintName: "pk_document_receipts" or "pk_document_numbers" or "ix_document_number_sequence"
            };
    }
}