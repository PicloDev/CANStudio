using CanStudio.Models;

namespace CanStudio.Drivers;

public sealed class SimulationDriver : ICanDriver
{
    private CancellationTokenSource? _receiveCts;
    private Task? _receiveTask;
    private Func<CanFrame, ValueTask>? _onFrame;
    private long _sequence;
    public string Name => "仿真设备";
    public bool IsOpen { get; private set; }

    public Task<IReadOnlyList<CanDevice>> ScanAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<CanDevice>>([new(Name, 0, "Virtual CAN Bus", "SIM-0001", 2)]);

    public Task OpenAsync(CanConnectionSettings settings, CancellationToken cancellationToken = default)
    {
        IsOpen = true;
        return Task.CompletedTask;
    }

    public Task StartAsync(Func<CanFrame, ValueTask> onFrame, Func<Exception, ValueTask> onError, CancellationToken cancellationToken = default)
    {
        if (!IsOpen) throw new InvalidOperationException("设备尚未打开。");
        if (_receiveTask is { IsCompleted: false }) return Task.CompletedTask;
        _receiveCts?.Dispose();
        _onFrame = onFrame;
        _receiveCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _receiveTask = Task.Run(async () =>
        {
            try { await ReceiveLoopAsync(_receiveCts.Token); }
            catch (OperationCanceledException) when (_receiveCts.IsCancellationRequested) { }
            catch (Exception ex) { try { await onError(ex); } catch { } }
        }, CancellationToken.None);
        return Task.CompletedTask;
    }

    private async Task ReceiveLoopAsync(CancellationToken cancellationToken)
    {
        var random = new Random();
        var ids = new uint[] { 0x100, 0x180, 0x288, 0x588, 0x788 };
        while (!cancellationToken.IsCancellationRequested)
        {
            await Task.Delay(180, cancellationToken);
            var data = new byte[8];
            random.NextBytes(data);
            if (_onFrame is not null)
            {
                await _onFrame(new CanFrame { Sequence = Interlocked.Increment(ref _sequence), Direction = FrameDirection.Rx, Id = ids[random.Next(ids.Length)], Data = data });
            }
        }
    }

    public async Task SendAsync(SendFrameRequest frame, CancellationToken cancellationToken = default)
    {
        if (!IsOpen) throw new InvalidOperationException("设备尚未打开。");
        if (_onFrame is not null)
        {
            await _onFrame(new CanFrame { Sequence = Interlocked.Increment(ref _sequence), Direction = FrameDirection.Tx, Id = frame.Id, Data = frame.Data, Extended = frame.Extended, Remote = frame.Remote });
        }
    }

    public Task ClearAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (_receiveCts is null) return;
        _receiveCts.Cancel();
        try { if (_receiveTask is not null) await _receiveTask; } catch (OperationCanceledException) { }
        _receiveCts.Dispose();
        _receiveCts = null;
        _receiveTask = null;
    }

    public async Task CloseAsync(CancellationToken cancellationToken = default)
    {
        await StopAsync(cancellationToken);
        IsOpen = false;
    }

    public async ValueTask DisposeAsync() => await CloseAsync();
}
