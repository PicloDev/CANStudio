using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace CanStudio.Controls;

public enum ExportDataMode
{
    RawCanFrames,
    CurveSamples
}

public enum ExportTimeScope
{
    AllRetained,
    CurrentCurveRange
}

public enum ExportFileFormat
{
    Xlsx,
    Csv
}

public sealed record ExportDataOptions(
    ExportDataMode Mode,
    ExportTimeScope Scope,
    ExportFileFormat Format,
    bool UsePointAxis = false);

public sealed class ExportDataDialog : Window
{
    private readonly RadioButton _rawModeRadio;
    private readonly RadioButton _curveModeRadio;
    private readonly RadioButton _allScopeRadio;
    private readonly RadioButton _rangeScopeRadio;
    private readonly RadioButton _timeAxisRadio;
    private readonly RadioButton _pointAxisRadio;
    private readonly RadioButton _xlsxFormatRadio;
    private readonly RadioButton _csvFormatRadio;

    public ExportDataOptions? ResultOptions { get; private set; }

    public ExportDataDialog(
        bool defaultToCurves,
        bool hasCurves,
        double viewStartSeconds,
        double viewEndSeconds,
        int rawFrameCount,
        int curvePointCount,
        bool defaultUsePointAxis = false)
    {
        Title = "导出数据";
        Width = 430;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = FindBrush("WindowBrush");
        Foreground = FindBrush("TextBrush");

        var root = new StackPanel { Margin = new Thickness(20, 18, 20, 16) };

        root.Children.Add(SectionTitle("导出模式"));
        _rawModeRadio = new RadioButton
        {
            Content = $"原始 CAN 数据（当前 {rawFrameCount:N0} 帧）",
            Foreground = FindBrush("TextBrush"),
            Margin = new Thickness(6, 4, 0, 6),
            IsChecked = !defaultToCurves || !hasCurves
        };
        _curveModeRadio = new RadioButton
        {
            Content = hasCurves ? $"曲线解析数据（当前 {curvePointCount:N0} 点）" : "曲线解析数据（尚未添加曲线）",
            Foreground = FindBrush("TextBrush"),
            Margin = new Thickness(6, 0, 0, 12),
            IsEnabled = hasCurves,
            IsChecked = defaultToCurves && hasCurves
        };
        root.Children.Add(_rawModeRadio);
        root.Children.Add(_curveModeRadio);

        root.Children.Add(SectionTitle("时间范围（参考 JLinkWatch）"));
        _allScopeRadio = new RadioButton
        {
            Content = "全部保留数据",
            Foreground = FindBrush("TextBrush"),
            Margin = new Thickness(6, 4, 0, 6),
            IsChecked = true
        };
        _rangeScopeRadio = new RadioButton
        {
            Content = defaultUsePointAxis
                ? $"当前曲线范围（{viewStartSeconds:F0} ~ {viewEndSeconds:F0} 点）"
                : $"当前曲线时间范围（{viewStartSeconds:F2}s ~ {viewEndSeconds:F2}s）",
            Foreground = FindBrush("TextBrush"),
            Margin = new Thickness(6, 0, 0, 12),
            IsEnabled = curvePointCount > 0 || defaultToCurves
        };
        root.Children.Add(_allScopeRadio);
        root.Children.Add(_rangeScopeRadio);

        root.Children.Add(SectionTitle("曲线横轴（导出折线图与 X 列）"));
        var axisPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 4, 0, 12) };
        _timeAxisRadio = new RadioButton
        {
            Content = "采样时间 (s)",
            Foreground = FindBrush("TextBrush"),
            Margin = new Thickness(0, 0, 20, 0),
            IsChecked = !defaultUsePointAxis,
            IsEnabled = hasCurves
        };
        _pointAxisRadio = new RadioButton
        {
            Content = "采样点数",
            Foreground = FindBrush("TextBrush"),
            IsChecked = defaultUsePointAxis,
            IsEnabled = hasCurves
        };
        axisPanel.Children.Add(_timeAxisRadio);
        axisPanel.Children.Add(_pointAxisRadio);
        root.Children.Add(axisPanel);

        void UpdateCurveAxisEnabled()
        {
            var enable = _curveModeRadio.IsChecked == true && hasCurves;
            _timeAxisRadio.IsEnabled = enable;
            _pointAxisRadio.IsEnabled = enable;
        }
        _rawModeRadio.Checked += (_, _) => UpdateCurveAxisEnabled();
        _curveModeRadio.Checked += (_, _) => UpdateCurveAxisEnabled();
        UpdateCurveAxisEnabled();

        root.Children.Add(SectionTitle("文件格式"));
        var formatPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 4, 0, 14) };
        _xlsxFormatRadio = new RadioButton
        {
            Content = "Excel 工作簿 (*.xlsx)",
            Foreground = FindBrush("TextBrush"),
            Margin = new Thickness(0, 0, 20, 0),
            IsChecked = true
        };
        _csvFormatRadio = new RadioButton
        {
            Content = "CSV 表格 (*.csv)",
            Foreground = FindBrush("TextBrush")
        };
        formatPanel.Children.Add(_xlsxFormatRadio);
        formatPanel.Children.Add(_csvFormatRadio);
        root.Children.Add(formatPanel);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancelBtn = new Button { Content = "取消", Width = 84, Margin = new Thickness(0, 0, 10, 0), IsCancel = true };
        var exportBtn = new Button { Content = "选择保存路径…", Width = 122, Style = (Style)FindResource("PrimaryButton"), IsDefault = true };
        exportBtn.Click += (_, _) =>
        {
            var mode = _curveModeRadio.IsChecked == true ? ExportDataMode.CurveSamples : ExportDataMode.RawCanFrames;
            var scope = _rangeScopeRadio.IsChecked == true ? ExportTimeScope.CurrentCurveRange : ExportTimeScope.AllRetained;
            var format = _csvFormatRadio.IsChecked == true ? ExportFileFormat.Csv : ExportFileFormat.Xlsx;
            var usePointAxis = _pointAxisRadio.IsChecked == true;
            ResultOptions = new ExportDataOptions(mode, scope, format, usePointAxis);
            DialogResult = true;
        };
        buttons.Children.Add(cancelBtn);
        buttons.Children.Add(exportBtn);
        root.Children.Add(buttons);

        Content = new Border
        {
            Background = FindBrush("WindowBrush"),
            Child = root
        };
    }

    private TextBlock SectionTitle(string text) => new()
    {
        Text = text,
        FontWeight = FontWeights.SemiBold,
        FontSize = 13,
        Margin = new Thickness(0, 2, 0, 4)
    };

    private Brush FindBrush(string key) => (Brush)FindResource(key);
}
