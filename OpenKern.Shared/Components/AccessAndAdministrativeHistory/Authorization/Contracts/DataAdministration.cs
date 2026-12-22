namespace OpenKern.Components.AccessAndAdministrativeHistory.Authorization.Contracts;

public static class DataAdministration
{
    public const string WorkspaceAction = "administerData";

    public static bool Covers(string documentAction) => documentAction is "read" or "edit" or "readHistory";
}
