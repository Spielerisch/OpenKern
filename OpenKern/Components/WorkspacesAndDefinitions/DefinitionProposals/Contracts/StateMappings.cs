using System.Text.Json;
using OpenKern.CrossCutting.ErrorHandling;

namespace OpenKern.Components.WorkspacesAndDefinitions.DefinitionProposals.Contracts;

internal static class StateMappings
{
    public static StateMapping[] Parse(JsonElement[] input)
    {
        var result = new List<StateMapping>(input.Length);
        foreach (var item in input)
        {
            if (item.ValueKind != JsonValueKind.Object) throw Invalid();
            StateMapping? mapping;
            try
            {
                mapping = item.Deserialize<StateMapping>(JsonSerializerOptions.Web);
            }
            catch (JsonException)
            {
                throw Invalid();
            }
            catch (InvalidOperationException)
            {
                throw Invalid();
            }

            if (mapping is null || string.IsNullOrEmpty(mapping.TypeId) || mapping.From == "" ||
                string.IsNullOrEmpty(mapping.To)) throw Invalid();
            result.Add(mapping);
        }

        return result.ToArray();
    }

    private static WorkspaceProblemException Invalid()
    {
        return new WorkspaceProblemException(422, "invalid_mappings",
            "Each mapping requires typeId, from and to. Use an explicit null source for a first workflow.");
    }
}
