using BlazorBlueprint.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using OpenKern.Client;
using OpenKern.Client.Configuration;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");
builder.Services.AddBlazorBlueprintComponents(configureTheme: options =>
{
    options.DefaultBaseColor = BaseColor.Stone;
    options.DefaultPrimaryColor = PrimaryColor.Emerald;
    options.DetectSystemPreference = true;
});
builder.AddWorkspaceApi();
await builder.Build().RunAsync();
