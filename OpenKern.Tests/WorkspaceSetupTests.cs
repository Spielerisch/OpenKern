using System.Text.Json.Nodes;
using OpenKern.Client.Components.WorkspacesAndDefinitions.DefinitionProposals.DataAccess;
using OpenKern.Client.Layout;
using Xunit;

namespace OpenKern.Tests;

public sealed class WorkspaceSetupTests
{
    [Fact]
    public void AdministratorTaskRequiresBothGrantsOnTheSameSignInClaim()
    {
        var draft = DraftDefinition.Blank("Support desk");
        draft["roles"] =
            JsonNode.Parse(
                """{"manager":{"workspaceActions":["manageRoles"]},"assigner":{"workspaceActions":["assignRoles"]}}""");
        draft["claimMappings"] =
            JsonNode.Parse(
                """[{"claim":"sub","value":"lukas","role":"manager"},{"claim":"sub","value":"maya","role":"assigner"}]""");

        Assert.False(DraftDefinition.HasAdministratorMapping(draft));
        draft["claimMappings"]![1]!["value"] = "lukas";
        Assert.True(DraftDefinition.HasAdministratorMapping(draft));
    }

    [Fact]
    public void ClearingAnAutosavedNameRequiresACorrectionBeforeStaging()
    {
        var draft = DraftDefinition.Blank(" ");
        Assert.Contains(DraftDefinition.Validate(draft), issue => issue.Path == "/label");
        draft["label"] = "Support desk";
        Assert.DoesNotContain(DraftDefinition.Validate(draft), issue => issue.Path == "/label");
    }

    [Fact]
    public void EachSettingsDestinationCanBeReopenedFromItsUrl()
    {
        var sections = WorkspaceSettingsNav.Destinations.Select(d => d.Label)
            .Concat(WorkspaceSettingsNav.TypePages).Append("Review");
        foreach (var section in sections)
            Assert.Equal(section, WorkspaceSettingsNav.Section(WorkspaceSettingsNav.Key(section)));
        Assert.Equal("Appearance", WorkspaceSettingsNav.Section("appearance"));
        Assert.Null(WorkspaceSettingsNav.Section("unknown"));
    }
}