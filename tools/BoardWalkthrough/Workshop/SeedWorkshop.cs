using System.Text.Json;
using OpenKern.Components.DocumentsAndRelationships.Documents.Contracts;
using OpenKern.Tests;

namespace OpenKern.BoardWalkthrough.Workshop;

internal static class SeedWorkshop
{
    internal static async Task<Guid> CreateAsync(WalkthroughApi api, Uri booking, Uri calendar)
    {
        using var creator = await api.ServiceClientAsync("bootstrap");
        var path = Path.Combine(AppContext.BaseDirectory, "Workshop", "reservations.json");
        using var definition = JsonDocument.Parse(await File.ReadAllTextAsync(path));
        using var staged = await creator.PostAsJsonAsync("/api/workspaces", definition.RootElement);
        staged.EnsureSuccessStatusCode();
        var ids = await staged.Content.ReadFromJsonAsync<JsonElement>();
        var workspace = ids.GetProperty("workspaceId").GetGuid();
        api.SeedSubjectDirectory(workspace, "reservation", "requester");
        var proposal = ids.GetProperty("proposalId").GetGuid();
        var root = $"/api/workspaces/{workspace}";
        var config = api.Services.GetRequiredService<IConfiguration>();
        var destination = $"Destinations:{workspace}:booking:";
        config[destination + "Endpoint"] = new Uri(booking, $"{workspace}/check").AbsoluteUri;
        config[destination + "BearerToken"] = api.BookingToken;
        config[destination + "ReceiverSubject"] = "workshop-booking";
        var calendarDestination = $"Destinations:{workspace}:calendar:";
        config[calendarDestination + "Endpoint"] = new Uri(calendar, $"{workspace}/notify").AbsoluteUri;
        config[calendarDestination + "BearerToken"] = api.CalendarToken;
        using var applied = await creator.ApplyReviewedAsync($"{root}/proposals/{proposal}");
        applied.EnsureSuccessStatusCode();

        await SeedReservationsAsync(creator, root);
        return workspace;
    }

    private static async Task SeedReservationsAsync(HttpClient creator, string root)
    {
        async Task<DocumentWriteResult> Create(string typeId, object fields)
        {
            using var response = await creator.PostAsJsonAsync($"{root}/documents", new { typeId, fields });
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<DocumentWriteResult>())!;
        }

        var drill = await Create("equipment", new { name = "Drill A", assetTag = "DR-01" });
        await Create("equipment", new { name = "Drill B", assetTag = "DR-02" });

        Task<DocumentWriteResult> CreateDraft(string purpose, string requester, string start, string end) =>
            Create("reservation", new { purpose, requester, equipment = drill.DocumentId, start, end });

        await CreateDraft("Install bench vise", "admin", "2027-06-10", "2027-06-12");
        await CreateDraft("Fit cabinet hinges", "editor", "2027-06-11", "2027-06-12");
        await CreateDraft("Mount shelf brackets", "editor", "2027-06-12", "2027-06-14");
    }
}
