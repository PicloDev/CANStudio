using System.Globalization;

namespace CanStudio.Models;

public sealed class DbcDatabase
{
    private readonly Dictionary<(bool Extended, uint Id), DbcMessage> _messageMap = new();

    public string FilePath { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public List<string> Nodes { get; } = [];
    public List<DbcMessage> Messages { get; } = [];
    public Dictionary<string, Dictionary<long, string>> GlobalValueTables { get; } = new(StringComparer.Ordinal);

    public int SignalCount => Messages.Sum(m => m.Signals.Count);

    public void RebuildIndex()
    {
        _messageMap.Clear();
        foreach (var message in Messages)
        {
            _messageMap[(message.Extended, message.Id)] = message;
        }
    }

    public DbcMessage? FindMessage(uint id, bool extended)
    {
        if (_messageMap.TryGetValue((extended, id), out var exact))
            return exact;
        return null;
    }
}

public sealed class DbcMessage
{
    public uint Id { get; init; }
    public bool Extended { get; init; }
    public string Name { get; set; } = string.Empty;
    public int Dlc { get; set; } = 8;
    public string Transmitter { get; set; } = string.Empty;
    public string Comment { get; set; } = string.Empty;
    public int? CycleTimeMs { get; set; }
    public List<DbcSignal> Signals { get; } = [];

    public string IdText => Extended ? $"0x{Id:X8}" : $"0x{Id:X3}";
    public string DisplayText => $"{IdText}  {Name}  [{Dlc}]";
    public string FormatText => Extended ? "扩展帧" : "标准帧";
}

public sealed class DbcSignal
{
    public string Name { get; set; } = string.Empty;
    public int StartBit { get; set; }
    public int Length { get; set; }
    public bool IsLittleEndian { get; set; } = true;
    public bool IsSigned { get; set; }
    public bool IsFloat { get; set; }
    public bool IsDouble { get; set; }
    public double Factor { get; set; } = 1.0;
    public double Offset { get; set; }
    public double Minimum { get; set; }
    public double Maximum { get; set; }
    public string Unit { get; set; } = string.Empty;
    public List<string> Receivers { get; } = [];
    public bool IsMultiplexer { get; set; }
    public long? MultiplexValue { get; set; }
    public string Comment { get; set; } = string.Empty;
    public Dictionary<long, string> ValueTable { get; } = new();

    public string ByteOrderText => IsLittleEndian ? "Intel(小端)" : "Motorola(大端)";
    public string DataTypeText => IsDouble ? "double" : IsFloat ? "float" : IsSigned ? "有符号" : "无符号";
    public string MultiplexText => IsMultiplexer ? "M" : MultiplexValue.HasValue ? $"m{MultiplexValue.Value}" : string.Empty;
    public string RangeText => $"{FormatNumber(Minimum)} ~ {FormatNumber(Maximum)}";
    public string ValueTableSummary => ValueTable.Count == 0
        ? string.Empty
        : string.Join("; ", ValueTable.OrderBy(p => p.Key).Select(p => $"{p.Key}={p.Value}"));

    private static string FormatNumber(double value) =>
        double.IsFinite(value) ? value.ToString("G6", CultureInfo.InvariantCulture) : "—";
}

public sealed record DbcDecodedSignal(
    DbcSignal Signal,
    double RawValue,
    double PhysicalValue,
    string ValueText,
    string DisplayText);

public sealed record DbcDecodedMessage(
    DbcMessage Message,
    IReadOnlyList<DbcDecodedSignal> Signals,
    string SummaryText);
