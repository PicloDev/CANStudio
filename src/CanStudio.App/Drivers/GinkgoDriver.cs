using System.Runtime.InteropServices;
using System.IO;
using CanStudio.Models;

namespace CanStudio.Drivers;

public sealed class GinkgoDriver : IBatchedCanDriver
{
    private const uint UsbCan1 = 3;
    private const uint UsbCan2 = 4;
    private readonly object _nativeLock = new();
    private IntPtr _library;
    private NativeApi? _api;
    private CanConnectionSettings? _settings;
    private CancellationTokenSource? _receiveCts;
    private Task? _receiveTask;
    private long _sequence;

    public string Name => "Ginkgo USB-CAN";
    public bool IsOpen { get; private set; }

    public Task<IReadOnlyList<CanDevice>> ScanAsync(CancellationToken cancellationToken = default)
    {
        EnsureApi();
        var count = _api!.ScanDevice(1);
        var devices = Enumerable.Range(0, checked((int)count))
            .Select(index => new CanDevice(Name, index, $"Ginkgo USB-CAN #{index}", "读取于连接时", 2))
            .ToArray();
        return Task.FromResult<IReadOnlyList<CanDevice>>(devices);
    }

    public Task OpenAsync(CanConnectionSettings settings, CancellationToken cancellationToken = default)
    {
        EnsureApi();
        var deviceType = UsbCan2;
        if (_api!.OpenDevice(deviceType, (uint)settings.DeviceIndex, 0) != 1)
        {
            deviceType = UsbCan1;
            if (_api.OpenDevice(deviceType, (uint)settings.DeviceIndex, 0) != 1)
                throw new InvalidOperationException("无法打开 Ginkgo 设备，请确认驱动、USB 连接和设备索引。");
        }

        try
        {
            var timing = GetTiming(settings.Bitrate);
            var config = new VciInitConfig
            {
                AccCode = settings.AcceptanceCode,
                AccMask = settings.AcceptanceMask,
                Filter = 1,
                Timing0 = timing.Timing0,
                Timing1 = timing.Timing1,
                Mode = settings.ListenOnly ? (byte)1 : (byte)0
            };
            if (_api.InitCan(deviceType, (uint)settings.DeviceIndex, (uint)settings.Channel, ref config) != 1)
                throw new InvalidOperationException("Ginkgo CAN 通道初始化失败，请检查波特率和通道。");
            _settings = settings with { Driver = deviceType.ToString() };
            IsOpen = true;
        }
        catch
        {
            _api.CloseDevice(deviceType, (uint)settings.DeviceIndex);
            throw;
        }
        return Task.CompletedTask;
    }

    public Task StartAsync(Func<CanFrame, ValueTask> onFrame, Func<Exception, ValueTask> onError, CancellationToken cancellationToken = default) =>
        StartCoreAsync(onFrame, null, onError, cancellationToken);

    public Task StartBatchedAsync(Func<IReadOnlyList<CanFrame>, ValueTask> onFrames, Func<Exception, ValueTask> onError, CancellationToken cancellationToken = default) =>
        StartCoreAsync(null, onFrames, onError, cancellationToken);

    private Task StartCoreAsync(Func<CanFrame, ValueTask>? onFrame, Func<IReadOnlyList<CanFrame>, ValueTask>? onFrames, Func<Exception, ValueTask> onError, CancellationToken cancellationToken)
    {
        if (_receiveTask is { IsCompleted: false }) return Task.CompletedTask;
        _receiveCts?.Dispose();
        _receiveCts = null;
        _receiveTask = null;
        var (deviceType, deviceIndex, channel) = NativeAddress();
        if (_api!.StartCan(deviceType, deviceIndex, channel) != 1)
            throw new InvalidOperationException("Ginkgo CAN 通道启动失败。");
        _receiveCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _receiveTask = Task.Run(() => RunReceiveLoopSafeAsync(onFrame, onFrames, onError, _receiveCts.Token), CancellationToken.None);
        return Task.CompletedTask;
    }

    private async Task RunReceiveLoopSafeAsync(Func<CanFrame, ValueTask>? onFrame, Func<IReadOnlyList<CanFrame>, ValueTask>? onFrames, Func<Exception, ValueTask> onError, CancellationToken cancellationToken)
    {
        try { await ReceiveLoopAsync(onFrame, onFrames, cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            try { await onError(ex); } catch { }
        }
    }

    private async Task ReceiveLoopAsync(Func<CanFrame, ValueTask>? onFrame, Func<IReadOnlyList<CanFrame>, ValueTask>? onFrames, CancellationToken cancellationToken)
    {
        var buffer = Enumerable.Range(0, 256).Select(_ => VciCanObj.Create()).ToArray();
        var (deviceType, deviceIndex, channel) = NativeAddress();
        while (!cancellationToken.IsCancellationRequested)
        {
            uint count;
            lock (_nativeLock) count = _api!.Receive(deviceType, deviceIndex, channel, buffer, (uint)buffer.Length, 20);
            if (count == uint.MaxValue) throw new IOException("Ginkgo 设备接收失败，设备可能已被其他 CAN 软件占用或重新初始化。");
            if (count > buffer.Length) throw new IOException($"Ginkgo 驱动返回了无效帧数：{count}。");
            if (count == 0)
            {
                await Task.Delay(2, cancellationToken);
                continue;
            }
            var batchTimestamp = DateTimeOffset.Now;
            if (onFrames is not null)
            {
                var batch = new CanFrame[count];
                for (var i = 0; i < count; i++) batch[i] = ToCanFrame(in buffer[i], batchTimestamp);
                await onFrames(batch);
            }
            else if (onFrame is not null)
            {
                for (var i = 0; i < count; i++) await onFrame(ToCanFrame(in buffer[i], batchTimestamp));
            }
        }
    }

    private CanFrame ToCanFrame(in VciCanObj native, DateTimeOffset timestamp)
    {
        if (native.DataLen > 8) throw new IOException($"Ginkgo 驱动返回了无效数据长度：{native.DataLen}。");
        return new CanFrame
        {
            Sequence = Interlocked.Increment(ref _sequence),
            Timestamp = timestamp,
            Direction = FrameDirection.Rx,
            Id = native.Id,
            Extended = native.ExternFlag != 0,
            Remote = native.RemoteFlag != 0,
            Data = native.DataLen == 0 ? [] : native.Data.AsSpan(0, native.DataLen).ToArray()
        };
    }

    public Task SendAsync(SendFrameRequest frame, CancellationToken cancellationToken = default)
    {
        if (frame.Data.Length > 8) throw new ArgumentOutOfRangeException(nameof(frame), "经典 CAN 数据长度不能超过 8 字节。");
        var native = VciCanObj.Create();
        native.Id = frame.Id;
        native.SendType = 0;
        native.RemoteFlag = frame.Remote ? (byte)1 : (byte)0;
        native.ExternFlag = frame.Extended ? (byte)1 : (byte)0;
        native.DataLen = (byte)frame.Data.Length;
        Array.Copy(frame.Data, native.Data, frame.Data.Length);
        var frames = new[] { native };
        var (deviceType, deviceIndex, channel) = NativeAddress();
        uint sent;
        lock (_nativeLock) sent = _api!.Transmit(deviceType, deviceIndex, channel, frames, 1);
        if (sent != 1) throw new InvalidOperationException("Ginkgo 发送失败，请检查总线连接和终端电阻。");
        return Task.CompletedTask;
    }

    public Task ClearAsync(CancellationToken cancellationToken = default)
    {
        var (deviceType, deviceIndex, channel) = NativeAddress();
        lock (_nativeLock) _api!.ClearBuffer(deviceType, deviceIndex, channel);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (_receiveCts is not null)
        {
            _receiveCts.Cancel();
            try { if (_receiveTask is not null) await _receiveTask; } catch (OperationCanceledException) { }
            _receiveCts.Dispose();
            _receiveCts = null;
            _receiveTask = null;
        }
        if (IsOpen)
        {
            var (deviceType, deviceIndex, channel) = NativeAddress();
            _api!.ResetCan(deviceType, deviceIndex, channel);
        }
    }

    public async Task CloseAsync(CancellationToken cancellationToken = default)
    {
        await StopAsync(cancellationToken);
        if (IsOpen && _settings is not null)
        {
            var deviceType = uint.Parse(_settings.Driver);
            _api!.CloseDevice(deviceType, (uint)_settings.DeviceIndex);
        }
        IsOpen = false;
        _settings = null;
    }

    public async ValueTask DisposeAsync()
    {
        await CloseAsync();
        if (_library != IntPtr.Zero) NativeLibrary.Free(_library);
        _library = IntPtr.Zero;
    }

    private (uint DeviceType, uint DeviceIndex, uint Channel) NativeAddress()
    {
        if (!IsOpen || _settings is null) throw new InvalidOperationException("Ginkgo 设备尚未打开。");
        return (uint.Parse(_settings.Driver), (uint)_settings.DeviceIndex, (uint)_settings.Channel);
    }

    private void EnsureApi()
    {
        if (_api is not null) return;
        var candidates = new[]
        {
            Environment.GetEnvironmentVariable("GINKGO_DRIVER_PATH"),
            Path.Combine(AppContext.BaseDirectory, "drivers", "Ginkgo_Driver.dll"),
            Path.Combine(AppContext.BaseDirectory, "Ginkgo_Driver.dll"),
            "Ginkgo_Driver.dll"
        }.Where(path => !string.IsNullOrWhiteSpace(path));
        foreach (var candidate in candidates)
        {
            if (NativeLibrary.TryLoad(candidate!, out _library)) break;
        }
        if (_library == IntPtr.Zero)
            throw new DllNotFoundException("未找到 Ginkgo_Driver.dll。请将与程序架构匹配的官方 DLL 放入程序 drivers 目录，或设置 GINKGO_DRIVER_PATH。");
        _api = new NativeApi(_library);
    }

    private static (byte Timing0, byte Timing1) GetTiming(int bitrate) => bitrate switch
    {
        5_000 => (0xBF, 0xFF), 10_000 => (0x31, 0x1C), 20_000 => (0x18, 0x1C),
        40_000 => (0x87, 0xFF), 50_000 => (0x09, 0x1C), 80_000 => (0x83, 0xFF),
        100_000 => (0x04, 0x1C), 125_000 => (0x03, 0x1C), 200_000 => (0x81, 0xFA),
        250_000 => (0x01, 0x1C), 400_000 => (0x80, 0xFA), 500_000 => (0x00, 0x1C),
        666_000 => (0x80, 0xB6), 800_000 => (0x00, 0x16), 1_000_000 => (0x00, 0x14),
        _ => throw new NotSupportedException($"Ginkgo 经典 CAN 暂不支持波特率 {bitrate}。")
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct VciInitConfig
    {
        public uint AccCode; public uint AccMask; public uint Reserved;
        public byte Filter; public byte Timing0; public byte Timing1; public byte Mode;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct VciCanObj
    {
        public uint Id; public uint TimeStamp;
        public byte TimeFlag; public byte SendType; public byte RemoteFlag; public byte ExternFlag; public byte DataLen;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public byte[] Data;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)] public byte[] Reserved;
        public static VciCanObj Create() => new() { Data = new byte[8], Reserved = new byte[3] };
    }

    private sealed class NativeApi
    {
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate uint ScanDeviceDelegate(byte needInit);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate uint OpenDeviceDelegate(uint type, uint index, uint reserved);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate uint CloseDeviceDelegate(uint type, uint index);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate uint InitCanDelegate(uint type, uint index, uint channel, ref VciInitConfig config);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate uint StartCanDelegate(uint type, uint index, uint channel);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate uint ResetCanDelegate(uint type, uint index, uint channel);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate uint ClearBufferDelegate(uint type, uint index, uint channel);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate uint TransmitDelegate(uint type, uint index, uint channel, [In] VciCanObj[] frames, uint count);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate uint ReceiveDelegate(uint type, uint index, uint channel, [In, Out] VciCanObj[] frames, uint count, int waitTime);

        public ScanDeviceDelegate ScanDevice { get; }
        public OpenDeviceDelegate OpenDevice { get; }
        public CloseDeviceDelegate CloseDevice { get; }
        public InitCanDelegate InitCan { get; }
        public StartCanDelegate StartCan { get; }
        public ResetCanDelegate ResetCan { get; }
        public ClearBufferDelegate ClearBuffer { get; }
        public TransmitDelegate Transmit { get; }
        public ReceiveDelegate Receive { get; }

        public NativeApi(IntPtr library)
        {
            ScanDevice = Get<ScanDeviceDelegate>(library, "VCI_ScanDevice");
            OpenDevice = Get<OpenDeviceDelegate>(library, "VCI_OpenDevice");
            CloseDevice = Get<CloseDeviceDelegate>(library, "VCI_CloseDevice");
            InitCan = Get<InitCanDelegate>(library, "VCI_InitCAN");
            StartCan = Get<StartCanDelegate>(library, "VCI_StartCAN");
            ResetCan = Get<ResetCanDelegate>(library, "VCI_ResetCAN");
            ClearBuffer = Get<ClearBufferDelegate>(library, "VCI_ClearBuffer");
            Transmit = Get<TransmitDelegate>(library, "VCI_Transmit");
            Receive = Get<ReceiveDelegate>(library, "VCI_Receive");
        }

        private static T Get<T>(IntPtr library, string export) where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, export));
    }
}
