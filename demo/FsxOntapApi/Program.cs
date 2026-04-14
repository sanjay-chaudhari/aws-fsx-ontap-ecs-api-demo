using FsxOntapApi;

var builder = WebApplication.CreateBuilder(args);
var mountPath = builder.Configuration["FSX_MOUNT_PATH"] ?? "/mnt/fsx";

builder.Services.AddSingleton<IFileService>(new FileService(mountPath));

var app = builder.Build();

app.MapGet("/health", () => Results.Ok(new { status = "healthy", mountPath }));

app.MapGet("/files", (IFileService svc) =>
    Results.Ok(svc.List()));

app.MapGet("/files/{name}", async (string name, IFileService svc) =>
{
    var content = await svc.ReadAsync(name);
    return content is null ? Results.NotFound() : Results.Ok(content);
});

app.MapPost("/files/{name}", async (string name, HttpRequest req, IFileService svc) =>
{
    var content = await new StreamReader(req.Body).ReadToEndAsync();
    await svc.WriteAsync(name, content);
    return Results.Created($"/files/{name}", null);
});

app.MapDelete("/files/{name}", (string name, IFileService svc) =>
    svc.Delete(name) ? Results.NoContent() : Results.NotFound());

app.Run();

public partial class Program;
