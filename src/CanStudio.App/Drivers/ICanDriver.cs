using CanStudio.Models;

namespace CanStudio.Drivers;

public interface ICanDriver : IAsyncDisposable
{
    string Name { get; }
    bool IsOpen { get; }
    Task<IReadOnlyList<CanDevice>> ScanAsync(CancellationToken cancellationToken = default);
    Task OpenAsync(CanConnectionSettings settings, CancellationToken cancellationToken = default);
    Task StartAsync(Func<CanFrame, ValueTask> onFrame, Func<Exception, ValueTask> onError, CancellationToken cancellationToken = default);
    Task SendAsync(SendFrameRequest frame, CancellationToken cancellationToken = default);
    Task ClearAsync(CancellationToken cancellationToken = default);
    Task StopAsync(CancellationToken cancellationToken = default);
    Task CloseAsync(CancellationToken cancellationToken = default);
}

public interface IBatchedCanDriver : ICanDriver
{
    Task StartBatchedAsync(Func<IReadOnlyList<CanFrame>, ValueTask> onFrames, Func<Exception, ValueTask> onError, CancellationToken cancellationToken = default);
}
