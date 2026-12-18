using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using CanStudio.Models;

namespace CanStudio.Drivers;

public sealed record DriverHostCommand(Guid Id, string Command, JsonElement Payload);
public sealed record DriverHostMessage(
    string Type,
    Guid? Id,
    bool Success,
    JsonElement? Payload,
    string? Error,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<CanFrame>? Frames = null);

public sealed class GinkgoProcessDriver : IBatchedCanDriver
{
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource<JsonElement?>> _pending = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private Process? _process;
    private StreamWriter? _input;
    private Task? _readerTask;
    private Func<CanFrame, ValueTask>? _onFrame;
    private Func<IReadOnlyList<CanFrame>, ValueTask>? _onFrames;
    private Func<Exception, ValueTask>? _onError;
    private bool _running;
    private bool _disposing;

    public string Name => "Ginkgo USB-CAN";
    public bool IsOpen { get; private set; }

    public async Task<IReadOnlyList<CanDevice>> ScanAsync(CancellationToken cancellationToken = default) =>
        await SendCommandAsync<CanDevice[]>("scan", null, cancellationToken) ?? [];

    public async Task OpenAsync(CanConnectionSettings settings, CancellationToken cancellationToken = default)
    {
        await SendCommandAsync<object>("open", settings, cancellationToken);
        IsOpen = true;
    }

    public async Task StartAsync(Func<CanFrame, ValueTask> onFrame, Func<Exception, ValueTask> onError, CancellationToken cancellationToken = default)
    {
        _onFrames = null;
        _onFrame = onFrame;
        _onError = onError;
        await SendCommandAsync<object>("start", null, cancellationToken);
        _running = true;
    }

    public async Task StartBatchedAsync(Func<IReadOnlyList<CanFrame>, ValueTask> onFrames, Func<Exception, ValueTask> onError, CancellationToken cancellationToken = default)
    {
        _onFrame = null;
        _onFrames = onFrames;
        _onError = onError;
        await SendCommandAsync<object>("start", null, cancellationToken);
        _running = true;
    }

    public async Task SendAsync(SendFrameRequest frame, CancellationToken cancellationToken = default) => await SendCommandAsync<object>("send", frame, cancellationToken);
    public async Task ClearAsync(CancellationToken cancellationToken = default) => await SendCommandAsync<object>("clear", null, cancellationToken);

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (_process is { HasExited: false } && _running)
            await SendCommandAsync<object>("stop", null, cancellationToken);
        _running = false;
    }

    public async Task CloseAsync(CancellationToken cancellationToken = default)
    {
        if (_process is { HasExited: false } && IsOpen)
            await SendCommandAsync<object>("close", null, cancellationToken);
        _running = false;
        IsOpen = false;
    }

    private async Task<T?> SendCommandAsync<T>(string command, object? payload, CancellationToken cancellationToken)
    {
        EnsureHost();
        var id = Guid.NewGuid();
        var completion = new TaskCompletionSource<JsonElement?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = completion;
        var request = new DriverHostCommand(id, command, JsonSerializer.SerializeToElement(payload, JsonOptions));
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await _input!.WriteLineAsync(JsonSerializer.Serialize(request, JsonOptions));
            await _input.FlushAsync(cancellationToken);
        }
        catch
        {
            _pending.TryRemove(id, out _);
            throw;
        }
        finally { _writeLock.Release(); }

        using var registration = cancellationToken.Register(() => completion.TrySetCanceled(cancellationToken));
        var result = await completion.Task;
        if (typeof(T) == typeof(object) || result is null) return default;
        return result.Value.Deserialize<T>(JsonOptions);
    }

    private void EnsureHost()
    {
        if (_process is { HasExited: false }) return;
        var hostPath = Path.Combine(AppContext.BaseDirectory, "driver-host", "CanStudio.DriverHost.exe");
        if (!File.Exists(hostPath)) throw new FileNotFoundException("未找到 Ginkgo 隔离驱动宿主。请重新运行 build.ps1 发布完整程序。", hostPath);
        _disposing = false;
        _process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = hostPath,
                WorkingDirectory = Path.GetDirectoryName(hostPath)!,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            },
            EnableRaisingEvents = true
        };
        if (!_process.Start()) throw new InvalidOperationException("无法启动 Ginkgo 隔离驱动宿主。");
        _input = _process.StandardInput;
        var startedProcess = _process;
        _readerTask = Task.Run(() => ReadLoopAsync(startedProcess));
    }

    private async Task ReadLoopAsync(Process process)
    {
        Exception? failure = null;
        try
        {
            while (await process.StandardOutput.ReadLineAsync() is { } line)
            {
                var message = JsonSerializer.Deserialize<DriverHostMessage>(line, JsonOptions);
                if (message is null) continue;
                if (message.Type == "response" && message.Id is { } id && _pending.TryRemove(id, out var completion))
                {
                    if (message.Success) completion.TrySetResult(message.Payload);
                    else completion.TrySetException(new IOException(message.Error ?? "Ginkgo 驱动命令失败。"));
                }
                else if (message.Type == "frames" && message.Frames is { Count: > 0 } frames)
                {
                    if (_onFrames is not null) await _onFrames(frames);
                    else if (_onFrame is not null)
                    {
                        foreach (var frame in frames) await _onFrame(frame);
                    }
                }
                else if (message.Type == "frame" && message.Payload is { } framePayload)
                {
                    var frame = framePayload.Deserialize<CanFrame>(JsonOptions);
                    if (frame is not null)
                    {
                        if (_onFrames is not null) await _onFrames([frame]);
                        else if (_onFrame is not null) await _onFrame(frame);
                    }
                }
                else if (message.Type == "error")
                {
                    _running = false;
                    if (_onError is not null)
                    {
                        try { await _onError(new IOException(message.Error ?? "Ginkgo 接收失败。")); } catch { }
                    }
                }
            }
        }
        catch (Exception ex) { failure = ex; }
        finally
        {
            var exception = failure ?? new IOException("Ginkgo 隔离驱动宿主已退出；CAN 接收已停止。");
            foreach (var pending in _pending.Values) pending.TrySetException(exception);
            _pending.Clear();
            _running = false;
            IsOpen = false;
            if (!_disposing && _onError is not null)
            {
                try { await _onError(exception); } catch { }
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _disposing = true;
        try
        {
            if (_process is { HasExited: false }) await SendCommandAsync<object>("exit", null, CancellationToken.None);
        }
        catch { }
        if (_readerTask is not null) { try { await _readerTask; } catch { } }
        _input?.Dispose();
        _process?.Dispose();
        _writeLock.Dispose();
        _process = null;
        IsOpen = false;
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
}
