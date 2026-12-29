using System.Globalization;
using System.Text.Json.Serialization;

namespace CanStudio.Models;

public enum FrameDirection { Rx, Tx }

public sealed record CanFrame
{
    private string? _timeText;
    private string? _idText;
    private string? _dataText;

    public long Sequence { get; init; }
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.Now;
    public FrameDirection Direction { get; init; }
    public uint Id { get; init; }
    public bool Extended { get; init; }
    public bool Remote { get; init; }
    public byte[] Data { get; init; } = [];

    [JsonIgnore] public int DataLength => Data.Length;
    [JsonIgnore] public string TimeText => _timeText ??= Timestamp.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
    [JsonIgnore] public string DirectionText => Direction == FrameDirection.Rx ? "接收" : "发送";
    [JsonIgnore] public string IdText => _idText ??= Extended ? $"0x{Id:X8}" : $"0x{Id:X3}";
    [JsonIgnore] public string FrameTypeText => Remote ? "远程帧" : "数据帧";
    [JsonIgnore] public string FormatText => Extended ? "扩展帧" : "标准帧";
    [JsonIgnore] public string DataText => _dataText ??= Remote ? "—" : FormatHexBytes(Data);
    [JsonIgnore] public string DbcText { get; set; } = string.Empty;

    public bool Equals(CanFrame? other) =>
        other is not null &&
        Sequence == other.Sequence &&
        Timestamp.Equals(other.Timestamp) &&
        Direction == other.Direction &&
        Id == other.Id &&
        Extended == other.Extended &&
        Remote == other.Remote &&
        ReferenceEquals(Data, other.Data);

    public override int GetHashCode() => HashCode.Combine(Sequence, Timestamp, Direction, Id, Extended, Remote, Data);

    private static string FormatHexBytes(byte[] data)
    {
        if (data.Length == 0) return string.Empty;
        return string.Create(data.Length * 3 - 1, data, static (span, bytes) =>
        {
            const string hex = "0123456789ABCDEF";
            var pos = 0;
            for (var i = 0; i < bytes.Length; i++)
            {
                if (i > 0) span[pos++] = ' ';
                var b = bytes[i];
                span[pos++] = hex[b >> 4];
                span[pos++] = hex[b & 0x0F];
            }
        });
    }
}

public sealed record CanDevice(string Driver, int Index, string Name, string SerialNumber, int ChannelCount);

public sealed record CanConnectionSettings(
    string Driver,
    int DeviceIndex,
    int Channel,
    int Bitrate,
    bool ListenOnly = false,
    uint AcceptanceCode = 0,
    uint AcceptanceMask = uint.MaxValue);

public sealed record SendFrameRequest(uint Id, byte[] Data, bool Extended = false, bool Remote = false);
public sealed record ExportRequest(string Path, int Count = 5000);

public sealed record CanFrameDto(
    long Sequence,
    string Timestamp,
    string Direction,
    uint Id,
    string IdHex,
    bool Extended,
    bool Remote,
    int Length,
    string DataHex,
    string? DbcText = null)
{
    public static CanFrameDto FromFrame(CanFrame frame, string? dbcText = null) => new(
        frame.Sequence,
        frame.Timestamp.ToString("O"),
        frame.Direction == FrameDirection.Rx ? "rx" : "tx",
        frame.Id,
        frame.IdText,
        frame.Extended,
        frame.Remote,
        frame.Data.Length,
        frame.DataText,
        dbcText ?? (string.IsNullOrEmpty(frame.DbcText) ? null : frame.DbcText));
}

public sealed record SessionStatus(
    bool Connected,
    bool Running,
    string Driver,
    int DeviceIndex,
    int Channel,
    int Bitrate,
    long Received,
    long Sent,
    string? Error);
