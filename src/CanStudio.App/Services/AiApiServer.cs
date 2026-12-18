using System.Security.Cryptography;
using System.IO;
using System.Text.Json;
using CanStudio.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace CanStudio.Services;

public sealed class AiApiServer : IAsyncDisposable
{
    private readonly CanSessionService _session;
    private WebApplication? _app;
    public int Port { get; }
    public string Token { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(18)).ToLowerInvariant();
    public string BaseUrl => $"http://127.0.0.1:{Port}";
    public string EndpointFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CanStudio", "endpoint.json");

    public AiApiServer(CanSessionService session, int port = 17888)
    {
        _session = session;
        Port = port;
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [] });
        builder.WebHost.UseUrls(BaseUrl);
        builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase);
        _app = builder.Build();
        _app.Use(async (context, next) =>
        {
            try
            {
                if (context.Request.Path.StartsWithSegments("/api") && context.Request.Headers["X-CanStudio-Token"] != Token)
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    await context.Response.WriteAsJsonAsync(new { error = "missing or invalid X-CanStudio-Token" });
                    return;
                }
                await next();
            }
            catch (Exception ex)
            {
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                await context.Response.WriteAsJsonAsync(new { error = ex.Message });
            }
        });

        _app.MapGet("/", () => Results.Json(new { name = "CanStudio AI API", version = "1.0", openapi = "/openapi.json" }));
        _app.MapGet("/openapi.json", () => Results.Json(OpenApiDocument()));
        _app.MapGet("/api/status", () => _session.Status);
        _app.MapGet("/api/devices", async (string? driver, CancellationToken ct) => await _session.ScanAsync(driver ?? "Ginkgo", ct));
        _app.MapPost("/api/connect", async (CanConnectionSettings settings, CancellationToken ct) => { await _session.ConnectAsync(settings, ct); return Results.Ok(_session.Status); });
        _app.MapPost("/api/start", async (CancellationToken ct) => { await _session.StartAsync(ct); return Results.Ok(_session.Status); });
        _app.MapPost("/api/stop", async (CancellationToken ct) => { await _session.StopAsync(ct); return Results.Ok(_session.Status); });
        _app.MapPost("/api/disconnect", async (CancellationToken ct) => { await _session.DisconnectAsync(ct); return Results.Ok(_session.Status); });
        _app.MapPost("/api/send", async (SendFrameRequest frame, CancellationToken ct) => { await _session.SendAsync(frame, ct); return Results.Ok(new { sent = true }); });
        _app.MapPost("/api/clear", async (CancellationToken ct) => { await _session.ClearAsync(ct); return Results.Ok(new { cleared = true }); });
        _app.MapPost("/api/export", async (ExportRequest request, CancellationToken ct) =>
        {
            var fullPath = Path.GetFullPath(request.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            var frames = _session.GetFrames(request.Count);
            await CsvLogService.SaveAsync(fullPath, frames, ct);
            return Results.Ok(new { path = fullPath, count = frames.Count });
        });
        _app.MapGet("/api/frames", (int? count) => _session.GetFrames(count ?? 200).Select(CanFrameDto.FromFrame));
        _app.MapGet("/api/frames/stream", StreamFramesAsync);

        await _app.StartAsync(cancellationToken);
        var directory = Path.GetDirectoryName(EndpointFile)!;
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(EndpointFile, JsonSerializer.Serialize(new { baseUrl = BaseUrl, token = Token }, new JsonSerializerOptions { WriteIndented = true }), cancellationToken);
    }

    private async Task StreamFramesAsync(HttpContext context, CancellationToken cancellationToken)
    {
        context.Response.Headers.ContentType = "text/event-stream";
        context.Response.Headers.CacheControl = "no-cache";
        context.Response.Headers.Connection = "keep-alive";
        await context.Response.WriteAsync(": CanStudio real-time CAN stream\n\n", cancellationToken);
        await context.Response.Body.FlushAsync(cancellationToken);
        await foreach (var frame in _session.StreamFramesAsync(cancellationToken))
        {
            await context.Response.WriteAsync($"event: frame\ndata: {JsonSerializer.Serialize(CanFrameDto.FromFrame(frame), JsonOptions)}\n\n", cancellationToken);
            await context.Response.Body.FlushAsync(cancellationToken);
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static object OpenApiDocument() => new
    {
        openapi = "3.0.3",
        info = new { title = "CanStudio AI API", version = "1.0.0", description = "Loopback-only API for CAN control and real-time frame access." },
        servers = new[] { new { url = "http://127.0.0.1:17888" } },
        security = new[] { new Dictionary<string, string[]> { ["token"] = [] } },
        paths = new Dictionary<string, object>
        {
            ["/api/status"] = new { get = new { summary = "Read connection and counters" } },
            ["/api/devices"] = new { get = new { summary = "Scan devices", parameters = new[] { new { name = "driver", @in = "query", schema = new { type = "string", @default = "Ginkgo" } } } } },
            ["/api/connect"] = new { post = new { summary = "Connect a CAN channel" } },
            ["/api/start"] = new { post = new { summary = "Start receiving" } },
            ["/api/stop"] = new { post = new { summary = "Stop receiving" } },
            ["/api/disconnect"] = new { post = new { summary = "Close the adapter" } },
            ["/api/send"] = new { post = new { summary = "Send one CAN frame" } },
            ["/api/frames"] = new { get = new { summary = "Read recent CAN frames" } },
            ["/api/frames/stream"] = new { get = new { summary = "Real-time Server-Sent Events stream" } },
            ["/api/clear"] = new { post = new { summary = "Clear frames and counters" } }
            , ["/api/export"] = new { post = new { summary = "Export recent frames to CSV" } }
        },
        components = new { securitySchemes = new { token = new { type = "apiKey", @in = "header", name = "X-CanStudio-Token" } } }
    };

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
        try { if (File.Exists(EndpointFile)) File.Delete(EndpointFile); } catch { }
    }
}
