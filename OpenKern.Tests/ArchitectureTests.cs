using Mono.Cecil;
using OpenKern.Components.WorkspacesAndDefinitions.DefinitionExchange.Business;
using OpenKern.CrossCutting.Persistence;
using Xunit;

namespace OpenKern.Tests;

public sealed class ArchitectureTests
{
    [Fact]
    public void BusinessMustNotCallTheDatabaseDirectly()
    {
        var host = typeof(OpenKernDbContext).Assembly;
        var shared = typeof(DefinitionReferences).Assembly;
        Assert.NotSame(host, shared);
        var violations = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var assembly in new[] { host, shared })
        {
            using var module = ModuleDefinition.ReadModule(assembly.Location, new ReaderParameters
            {
                ReadSymbols = File.Exists(Path.ChangeExtension(assembly.Location, ".pdb"))
            });
            var business = module.GetTypes().Where(IsBusiness).ToArray();
            Assert.NotEmpty(business);
            foreach (var type in business)
            {
                if (type.BaseType is { } parent && IsDatabaseApi(parent))
                    violations.Add($"{type.FullName} derives from {parent.FullName}");
                foreach (var field in type.Fields.Where(f => IsDatabaseApi(f.FieldType)))
                    violations.Add(field.FullName);
                foreach (var method in type.Methods)
                {
                    if (UsesDatabaseTypes(method)) violations.Add(method.FullName);
                    if (!method.HasBody) continue;
                    CheckInstructions(method, violations);
                }
            }
        }

        Assert.True(violations.Count == 0,
            "Move direct database dependencies from Business into DataAccess.\n" + string.Join('\n', violations));
    }

    private static void CheckInstructions(MethodDefinition method, SortedSet<string> violations)
    {
        foreach (var instruction in method.Body.Instructions)
        {
            var dependency = instruction.Operand switch
            {
                MethodReference call when IsDatabaseApi(call.DeclaringType) || UsesDatabaseTypes(call)
                    => call.FullName,
                FieldReference member when IsDatabaseApi(member.DeclaringType) || IsDatabaseApi(member.FieldType)
                    => member.FullName,
                TypeReference operand when IsDatabaseApi(operand) => operand.FullName,
                _ => null
            };
            if (dependency is null) continue;

            var point = method.DebugInformation.SequencePoints.LastOrDefault(p =>
                !p.IsHidden && p.Offset <= instruction.Offset);
            var source = point is null
                ? $"{method.DeclaringType.FullName}.{method.Name}"
                : $"{Path.GetFileName(point.Document.Url)}({point.StartLine})";
            violations.Add($"{source} uses {dependency}");
        }
    }

    // Nested types, including async state machines, iterators and closures, inherit the outer namespace.
    private static bool IsBusiness(TypeDefinition type)
    {
        while (type.IsNested) type = type.DeclaringType;
        return type.Namespace.Split('.').Contains("Business");
    }

    // Constructor injection and GetRequiredService<T>() need not call any member on T.
    private static bool UsesDatabaseTypes(MethodReference method) =>
        IsDatabaseApi(method.ReturnType) || method.Parameters.Any(p => IsDatabaseApi(p.ParameterType)) ||
        method is GenericInstanceMethod generic && generic.GenericArguments.Any(IsDatabaseApi);

    private static bool IsDatabaseApi(TypeReference type) => type switch
    {
        GenericParameter => false,
        GenericInstanceType generic when generic.GenericArguments.Any(IsDatabaseApi) => true,
        TypeSpecification wrapper => IsDatabaseApi(wrapper.ElementType),
        _ => type.FullName == typeof(OpenKernDbContext).FullName ||
             type.Scope.Name.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal) ||
             type.Scope.Name is "Npgsql" or "Npgsql.EntityFrameworkCore.PostgreSQL" ||
             type.Namespace == "System.Data.Common" ||
             type.Namespace == "System.Data" && type.Name is "IDbConnection" or "IDbCommand" or "IDbTransaction"
                 or "IDataReader" or "IDataRecord" or "IDbDataAdapter" or "IDbDataParameter" or "IDataParameter"
    };
}
