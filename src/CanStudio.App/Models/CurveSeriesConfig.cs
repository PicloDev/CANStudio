using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace CanStudio.Models;

public sealed class CurveSeriesConfig : INotifyPropertyChanged
{
    public static readonly string[] Palette =
    [
        "#2563EB",
        "#E87919",
        "#16A085",
        "#A855F7",
        "#E14B6A",
        "#7B8B23",
        "#0F9FCA",
        "#8A5C40"
    ];

    private bool _enabled = true;
    private string _name = string.Empty;
    private string _idHex = string.Empty;
    private string _byteFilter = string.Empty;
    private string _byteRange = "0-1";
    private string _dataType = "无符号整型";
    private string _byteOrder = "小端";
    private double _scale = 1.0;
    private string _colorHex = Palette[0];
    private string _latestValueText = "—";

    public string Key { get; set; } = Guid.NewGuid().ToString("N");

    public bool Enabled
    {
        get => _enabled;
        set { if (_enabled != value) { _enabled = value; OnPropertyChanged(); } }
    }

    public string Name
    {
        get => _name;
        set { if (_name != value) { _name = value; OnPropertyChanged(); } }
    }

    public string IdHex
    {
        get => _idHex;
        set { if (_idHex != value) { _idHex = value; OnPropertyChanged(); } }
    }

    public string ByteFilter
    {
        get => _byteFilter;
        set { if (_byteFilter != value) { _byteFilter = value; OnPropertyChanged(); } }
    }

    public string ByteRange
    {
        get => _byteRange;
        set { if (_byteRange != value) { _byteRange = value; OnPropertyChanged(); } }
    }

    public string DataType
    {
        get => _dataType;
        set { if (_dataType != value) { _dataType = value; OnPropertyChanged(); } }
    }

    public string ByteOrder
    {
        get => _byteOrder;
        set { if (_byteOrder != value) { _byteOrder = value; OnPropertyChanged(); } }
    }

    public double Scale
    {
        get => _scale;
        set { if (Math.Abs(_scale - value) > double.Epsilon) { _scale = value; OnPropertyChanged(); } }
    }

    public string ColorHex
    {
        get => _colorHex;
        set { if (_colorHex != value) { _colorHex = value; OnPropertyChanged(); } }
    }

    [JsonIgnore]
    public string LatestValueText
    {
        get => _latestValueText;
        set { if (_latestValueText != value) { _latestValueText = value; OnPropertyChanged(); } }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public readonly record struct CurveCompiledRule(
    uint Id,
    int StartByte,
    int EndByte,
    bool IsSigned,
    bool IsFloat,
    bool IsLittleEndian,
    byte FilterMask = 0,
    ulong FilterValues = 0,
    double Scale = 1.0)
{
    public int ByteCount => EndByte - StartByte + 1;
}

public sealed class CurveSeriesData(CurveSeriesConfig config, int maxPoints = 10_002)
{
    private readonly List<double> _times = new(256);
    private readonly List<double> _indices = new(256);
    private readonly List<double> _values = new(256);
    private readonly int _maxPoints = Math.Max(64, maxPoints);
    private long _nextIndex;

    public CurveSeriesConfig Config { get; } = config;
    public CurveCompiledRule Rule { get; set; }
    public bool IsValid { get; set; }
    public string? ErrorMessage { get; set; }
    public IReadOnlyList<double> Times => _times;
    public IReadOnlyList<double> Indices => _indices;
    public IReadOnlyList<double> Values => _values;
    public int Count => _times.Count;
    public double LatestTime => _times.Count > 0 ? _times[^1] : 0;
    public double LatestIndex => _indices.Count > 0 ? _indices[^1] : 0;
    public double LatestValue => _values.Count > 0 ? _values[^1] : 0;

    public IReadOnlyList<double> GetXAxis(bool byPoints) => byPoints ? _indices : _times;

    public void AddSample(double timeSeconds, double value)
    {
        if (!double.IsFinite(timeSeconds) || !double.IsFinite(value)) return;
        if (_times.Count >= _maxPoints)
        {
            var trim = Math.Max(1, _maxPoints / 10);
            _times.RemoveRange(0, trim);
            _indices.RemoveRange(0, trim);
            _values.RemoveRange(0, trim);
        }
        _times.Add(timeSeconds);
        _indices.Add(_nextIndex++);
        _values.Add(value);
    }

    public void ClearSamples()
    {
        _times.Clear();
        _indices.Clear();
        _values.Clear();
        _nextIndex = 0;
        Config.LatestValueText = "—";
    }
}
