using Microsoft.AspNetCore.Authorization;
using OpenKern.Components.AccessAndAdministrativeHistory.Authorization.DataAccess;
using OpenKern.Configuration;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOpenKernServices(builder.Configuration);

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseHttpsRedirection();
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi("/openapi/{documentName:regex(^(v1|external)$)}.json").AllowAnonymous();
    app.UseSwaggerUI(options =>
    {
        options.RoutePrefix = "swagger/workspaces";
        options.IndexStream = () => typeof(Program).Assembly.GetManifestResourceStream("OpenKern.WorkspaceSwagger.html")!;
    });
    app.UseSwaggerUI(options =>
    {
        options.DocumentTitle = "OpenKern API";
        options.SwaggerEndpoint("../openapi/external.json", "External delivery");
        options.SwaggerEndpoint("../openapi/v1.json", "Full OpenKern API");
    });
}
app.UseAuthentication();
app.Use(async (context, next) =>
{
    var endpoint = context.GetEndpoint();
    if (endpoint is not null && endpoint.Metadata.GetMetadata<IAllowAnonymous>() is null)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        if (context.User.Identity?.IsAuthenticated == true)
        {
            var evidence = context.RequestServices.GetRequiredService<ActorEvidenceStore>();
            Guid? workspace = Guid.TryParse(context.Request.RouteValues["workspaceId"]?.ToString(), out var id)
                ? id
                : null;
            await evidence.ObserveAsync(context.User, workspace, context.RequestAborted);
        }
    }

    await next();
});
app.UseAuthorization();

app.MapStaticAssets().AllowAnonymous();
app.MapControllers();
app.Run();
