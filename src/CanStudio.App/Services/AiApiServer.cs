using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using CanStudio.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace CanStudio.Services;

public sealed record DbcLoadRequest(string Path, bool Enable = true);
public sealed record DbcToggleRequest(bool Enabled);
public sealed record DbcSendRequest(string? Message, uint? Id, bool? Extended, Dictionary<string, double>? Signals);

public sealed record DbcApiCallbacks(
    Func<(DbcDatabase? Database, bool Enabled)> GetState,
    Func<string, bool, (DbcDatabase Database, bool Enabled)> Load,
    Func<bool, (DbcDatabase? Database, bool Enabled)> SetEnabled,
    Action Clear);

public sealed class AiApiServer : IAsyncDisposable
{
    private readonly CanSessionService _session;
    private readonly DbcApiCallbacks? _dbcCallbacks;
    private WebApplication? _app;
    public int Port { get; }
    public string Token { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(18)).ToLowerInvariant();
    public string BaseUrl => $"http://127.0.0.1:{Port}";
    public string EndpointFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CanStudio", "endpoint.json");

    public AiApiServer(CanSessionService session, int port = 17888, DbcApiCallbacks? dbcCallbacks = null)
    {
        _session = session;
        _dbcCallbacks = dbcCallbacks;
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

        _app.MapGet("/", () => Results.Json(new { name = "CanStudio AI API", version = "1.1", openapi = "/openapi.json" }));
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
        _app.MapGet("/api/frames", (int? count) => _session.GetFrames(count ?? 200).Select(ToFrameDto));
        _app.MapGet("/api/frames/stream", StreamFramesAsync);

        // DBC endpoints
        _app.MapGet("/api/dbc", () =>
        {
            if (_dbcCallbacks is null) return Results.BadRequest(new { error = "DBC API is not enabled" });
            var (db, enabled) = _dbcCallbacks.GetState();
            return Results.Ok(BuildDbcPayload(db, enabled));
        });

        _app.MapPost("/api/dbc/load", (DbcLoadRequest request) =>
        {
            if (_dbcCallbacks is null) return Results.BadRequest(new { error = "DBC API is not enabled" });
            if (string.IsNullOrWhiteSpace(request.Path))
                return Results.BadRequest(new { error = "path is required" });
            var fullPath = Path.GetFullPath(request.Path);
            var (db, enabled) = _dbcCallbacks.Load(fullPath, request.Enable);
            return Results.Ok(BuildDbcPayload(db, enabled));
        });

        _app.MapPost("/api/dbc/toggle", (DbcToggleRequest request) =>
        {
            if (_dbcCallbacks is null) return Results.BadRequest(new { error = "DBC API is not enabled" });
            var (db, enabled) = _dbcCallbacks.SetEnabled(request.Enabled);
            return Results.Ok(BuildDbcPayload(db, enabled));
        });

        _app.MapPost("/api/dbc/clear", () =>
        {
            if (_dbcCallbacks is null) return Results.BadRequest(new { error = "DBC API is not enabled" });
            _dbcCallbacks.Clear();
            return Results.Ok(new { loaded = false, enabled = false });
        });

        _app.MapPost("/api/dbc/send", async (DbcSendRequest request, CancellationToken ct) =>
        {
            if (_dbcCallbacks is null) return Results.BadRequest(new { error = "DBC API is not enabled" });
            var (db, _) = _dbcCallbacks.GetState();
            if (db is null) return Results.BadRequest(new { error = "No DBC file loaded" });

            DbcMessage? msg = null;
            if (!string.IsNullOrWhiteSpace(request.Message))
                msg = db.Messages.FirstOrDefault(m => string.Equals(m.Name, request.Message, StringComparison.OrdinalIgnoreCase));
            if (msg is null && request.Id.HasValue)
            {
                msg = request.Extended.HasValue
                    ? db.FindMessage(request.Id.Value, request.Extended.Value)
                    : db.FindMessage(request.Id.Value, false) ?? db.FindMessage(request.Id.Value, true);
            }
            if (msg is null)
                return Results.NotFound(new { error = "Matching DBC message not found" });

            var values = request.Signals ?? new Dictionary<string, double>();
            var bytes = DbcService.EncodeMessage(msg, values);
            await _session.SendAsync(new SendFrameRequest(msg.Id, bytes, msg.Extended, false), ct);
            return Results.Ok(new
            {
                sent = true,
                message = msg.Name,
                id = msg.Id,
                idHex = msg.IdText,
                extended = msg.Extended,
                length = bytes.Length,
                dataHex = string.Join(" ", bytes.Select(b => b.ToString("X2")))
            });
        });

        await _app.StartAsync(cancellationToken);
        var directory = Path.GetDirectoryName(EndpointFile)!;
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(EndpointFile, JsonSerializer.Serialize(new { baseUrl = BaseUrl, token = Token }, new JsonSerializerOptions { WriteIndented = true }), cancellationToken);
    }

    private CanFrameDto ToFrameDto(CanFrame frame)
    {
        string? dbcText = null;
        if (_dbcCallbacks is not null)
        {
            var (db, enabled) = _dbcCallbacks.GetState();
            if (db is not null && enabled)
                dbcText = DbcService.DecodeFrame(db, frame)?.SummaryText;
        }
        return CanFrameDto.FromFrame(frame, dbcText);
    }

    private static object BuildDbcPayload(DbcDatabase? db, bool enabled)
    {
        if (db is null)
            return new { loaded = false, enabled = false, messageCount = 0, signalCount = 0, messages = Array.Empty<object>() };

        return new
        {
            loaded = true,
            enabled,
            filePath = db.FilePath,
            fileName = db.FileName,
            version = db.Version,
            nodes = db.Nodes,
            messageCount = db.Messages.Count,
            signalCount = db.SignalCount,
            messages = db.Messages.Select(m => new
            {
                id = m.Id,
                idHex = m.IdText,
                extended = m.Extended,
                name = m.Name,
                dlc = m.Dlc,
                transmitter = m.Transmitter,
                cycleTimeMs = m.CycleTimeMs,
                comment = m.Comment,
                signals = m.Signals.Select(s => new
                {
                    name = s.Name,
                    startBit = s.StartBit,
                    length = s.Length,
                    isLittleEndian = s.IsLittleEndian,
                    isSigned = s.IsSigned,
                    isFloat = s.IsFloat,
                    isDouble = s.IsDouble,
                    factor = s.Factor,
                    offset = s.Offset,
                    minimum = s.Minimum,
                    maximum = s.Maximum,
                    unit = s.Unit,
                    isMultiplexer = s.IsMultiplexer,
                    multiplexValue = s.MultiplexValue,
                    valueTable = s.ValueTable,
                    comment = s.Comment
                })
            })
        };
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
            await context.Response.WriteAsync($"event: frame\ndata: {JsonSerializer.Serialize(ToFrameDto(frame), JsonOptions)}\n\n", cancellationToken);
            await context.Response.Body.FlushAsync(cancellationToken);
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static object OpenApiDocument() => new
    {
        openapi = "3.0.3",
        info = new { title = "CanStudio AI API", version = "1.1.0", description = "Loopback-only API for CAN control, DBC decoding/encoding, and real-time frame access." },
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
            ["/api/frames"] = new { get = new { summary = "Read recent CAN frames (includes dbcText when DBC is enabled)" } },
            ["/api/frames/stream"] = new { get = new { summary = "Real-time Server-Sent Events stream" } },
            ["/api/clear"] = new { post = new { summary = "Clear frames and counters" } },
            ["/api/export"] = new { post = new { summary = "Export recent frames to CSV" } },
            ["/api/dbc"] = new { get = new { summary = "Read loaded DBC database, messages, and signals" } },
            ["/api/dbc/load"] = new { post = new { summary = "Load a .dbc file from disk and enable decoding" } },
            ["/api/dbc/toggle"] = new { post = new { summary = "Enable or disable DBC decoding on frames" } },
            ["/api/dbc/clear"] = new { post = new { summary = "Unload the current DBC database" } },
            ["/api/dbc/send"] = new { post = new { summary = "Encode a DBC message from physical signal values and send it" } }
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
