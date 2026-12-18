using System.Text.Json;
using CanStudio.Drivers;
using CanStudio.Models;

var outputLock = new SemaphoreSlim(1, 1);
var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
await using var driver = new GinkgoDriver();

async ValueTask WriteAsync(DriverHostMessage message)
{
    await outputLock.WaitAsync();
    try
    {
        await Console.Out.WriteLineAsync(JsonSerializer.Serialize(message, jsonOptions));
        await Console.Out.FlushAsync();
    }
    finally { outputLock.Release(); }
}

async ValueTask OnFramesAsync(IReadOnlyList<CanFrame> frames) => await WriteAsync(new DriverHostMessage("frames", null, true, null, null, frames));
async ValueTask OnErrorAsync(Exception exception) => await WriteAsync(new DriverHostMessage("error", null, false, null, exception.Message));

while (await Console.In.ReadLineAsync() is { } line)
{
    DriverHostCommand? request = null;
    try
    {
        request = JsonSerializer.Deserialize<DriverHostCommand>(line, jsonOptions) ?? throw new InvalidDataException("驱动命令为空。");
        object? result = request.Command switch
        {
            "scan" => await driver.ScanAsync(),
            "open" => await OpenAsync(request.Payload),
            "start" => await StartAsync(),
            "send" => await SendAsync(request.Payload),
            "clear" => await ClearAsync(),
            "stop" => await StopAsync(),
            "close" => await CloseAsync(),
            "exit" => null,
            _ => throw new ArgumentException($"未知驱动命令：{request.Command}")
        };
        await WriteAsync(new DriverHostMessage("response", request.Id, true, result is null ? null : JsonSerializer.SerializeToElement(result, jsonOptions), null));
        if (request.Command == "exit") break;
    }
    catch (Exception ex)
    {
        await WriteAsync(new DriverHostMessage("response", request?.Id, false, null, ex.Message));
    }
}

async Task<object?> OpenAsync(JsonElement payload) { await driver.OpenAsync(payload.Deserialize<CanConnectionSettings>(jsonOptions) ?? throw new InvalidDataException("连接参数无效。")); return null; }
async Task<object?> StartAsync() { await driver.StartBatchedAsync(OnFramesAsync, OnErrorAsync); return null; }
async Task<object?> SendAsync(JsonElement payload) { await driver.SendAsync(payload.Deserialize<SendFrameRequest>(jsonOptions) ?? throw new InvalidDataException("发送帧无效。")); return null; }
async Task<object?> ClearAsync() { await driver.ClearAsync(); return null; }
async Task<object?> StopAsync() { await driver.StopAsync(); return null; }
async Task<object?> CloseAsync() { await driver.CloseAsync(); return null; }
