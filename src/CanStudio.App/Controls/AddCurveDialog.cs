using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CanStudio.Models;
using CanStudio.Services;

namespace CanStudio.Controls;

public sealed class AddCurveDialog : Window
{
    private readonly TextBox _nameBox;
    private readonly TextBox _idTextBox;
    private readonly ComboBox _recentIdCombo;
    private readonly TextBox[] _filterBoxes = new TextBox[8];
    private readonly TextBox _rangeBox;
    private readonly ComboBox _typeCombo;
    private readonly ComboBox _orderCombo;
    private readonly TextBox _scaleBox;
    private readonly ComboBox _colorCombo;
    private readonly TextBlock _errorText;

    public CurveSeriesConfig? ResultConfig { get; private set; }
    public CurveCompiledRule ResultRule { get; private set; }

    public AddCurveDialog(
        IEnumerable<string> recentIds,
        string defaultColorHex,
        bool darkMode,
        CurveSeriesConfig? editing = null)
    {
        Title = editing is null ? "添加曲线" : "编辑曲线";
        Width = 480;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var windowBg = new SolidColorBrush(darkMode ? Color.FromRgb(12, 16, 22) : Color.FromRgb(243, 245, 249));
        windowBg.Freeze();
        Background = windowBg;
        Foreground = FindBrush("TextBrush");

        var root = new StackPanel { Margin = new Thickness(20, 18, 20, 16) };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < 8; i++)
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        AddLabel(grid, 0, "曲线名称");
        _nameBox = new TextBox { Margin = new Thickness(0, 0, 0, 10), ToolTip = "例如：电机转速（留空则自动按 ID 和范围命名）" };
        Grid.SetRow(_nameBox, 0);
        Grid.SetColumn(_nameBox, 1);
        grid.Children.Add(_nameBox);

        AddLabel(grid, 1, "帧 ID (HEX)");
        var idPanel = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        idPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var idList = recentIds.Distinct(StringComparer.OrdinalIgnoreCase).Take(64).ToList();
        _idTextBox = new TextBox
        {
            ToolTip = "填写十六进制帧 ID（如 488 或 0x0CFF2711）"
        };
        Grid.SetColumn(_idTextBox, 0);
        idPanel.Children.Add(_idTextBox);

        _recentIdCombo = new ComboBox
        {
            Width = 108,
            Margin = new Thickness(6, 0, 0, 0),
            IsEnabled = idList.Count > 0,
            ToolTip = idList.Count > 0 ? "从已收到的帧 ID 中快速选择" : "暂无已收到的帧 ID，请直接左侧输入"
        };
        _recentIdCombo.Items.Add(new ComboBoxItem { Content = "选择 ID…", Tag = string.Empty });
        foreach (var id in idList)
            _recentIdCombo.Items.Add(new ComboBoxItem { Content = id, Tag = id });
        _recentIdCombo.SelectedIndex = 0;
        _recentIdCombo.SelectionChanged += (_, _) =>
        {
            if (_recentIdCombo.SelectedItem is ComboBoxItem { Tag: string tag } && tag.Length > 0)
                _idTextBox.Text = tag;
        };
        if (idList.Count > 0)
        {
            idPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(_recentIdCombo, 1);
            idPanel.Children.Add(_recentIdCombo);
        }
        Grid.SetRow(idPanel, 1);
        Grid.SetColumn(idPanel, 1);
        grid.Children.Add(idPanel);

        AddLabel(grid, 2, "字节筛选");
        var filterGrid = new Grid { Margin = new Thickness(0, 0, 0, 10), ToolTip = "按十六进制填写需要匹配的字节（00~FF），留空表示不筛选" };
        for (var i = 0; i < 8; i++)
        {
            filterGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var cell = new StackPanel { Margin = new Thickness(i == 0 ? 0 : 2, 0, i == 7 ? 0 : 2, 0) };
            cell.Children.Add(new TextBlock
            {
                Text = $"B{i}",
                FontSize = 9.5,
                Foreground = FindBrush("TextMutedBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 2)
            });
            var tb = new TextBox
            {
                Padding = new Thickness(2, 4, 2, 4),
                MaxLength = 4,
                TextAlignment = TextAlignment.Center,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                ToolTip = $"第 {i} 字节（HEX，留空为不限）"
            };
            _filterBoxes[i] = tb;
            cell.Children.Add(tb);
            Grid.SetColumn(cell, i);
            filterGrid.Children.Add(cell);
        }
        Grid.SetRow(filterGrid, 2);
        Grid.SetColumn(filterGrid, 1);
        grid.Children.Add(filterGrid);

        AddLabel(grid, 3, "字节范围");
        var rangePanel = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var rangeHint = new TextBlock
        {
            Text = "0 基，如 0 或 2-3 或 4-7",
            Foreground = FindBrush("TextMutedBrush"),
            FontSize = 11,
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(rangeHint, Dock.Right);
        rangePanel.Children.Add(rangeHint);
        _rangeBox = new TextBox { Text = "0-1", ToolTip = "经典 CAN 字节索引 0~7，支持 0、2-3、0..3、4:7" };
        rangePanel.Children.Add(_rangeBox);
        Grid.SetRow(rangePanel, 3);
        Grid.SetColumn(rangePanel, 1);
        grid.Children.Add(rangePanel);

        AddLabel(grid, 4, "数据类型");
        _typeCombo = new ComboBox { ItemsSource = CurveParserService.DataTypeOptions, SelectedIndex = 0, Margin = new Thickness(0, 0, 0, 10) };
        _typeCombo.SelectionChanged += (_, _) =>
        {
            if (Equals(_typeCombo.SelectedItem, "浮点型") &&
                CurveParserService.TryParseByteRange(_rangeBox.Text, out var s, out var e, out _) &&
                e - s + 1 is not (4 or 8))
            {
                _rangeBox.Text = "0-3";
            }
        };
        Grid.SetRow(_typeCombo, 4);
        Grid.SetColumn(_typeCombo, 1);
        grid.Children.Add(_typeCombo);

        AddLabel(grid, 5, "字节端序");
        _orderCombo = new ComboBox { ItemsSource = CurveParserService.ByteOrderOptions, SelectedIndex = 0, Margin = new Thickness(0, 0, 0, 10) };
        Grid.SetRow(_orderCombo, 5);
        Grid.SetColumn(_orderCombo, 1);
        grid.Children.Add(_orderCombo);

        AddLabel(grid, 6, "缩放倍数");
        var scalePanel = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var scaleHint = new TextBlock
        {
            Text = "例：0.1 / 0.01 / 10 / -1",
            Foreground = FindBrush("TextMutedBrush"),
            FontSize = 11,
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(scaleHint, Dock.Right);
        scalePanel.Children.Add(scaleHint);
        _scaleBox = new TextBox { Text = "1", ToolTip = "解析值乘以此倍数后显示在曲线上" };
        scalePanel.Children.Add(_scaleBox);
        Grid.SetRow(scalePanel, 6);
        Grid.SetColumn(scalePanel, 1);
        grid.Children.Add(scalePanel);

        AddLabel(grid, 7, "曲线颜色");
        _colorCombo = new ComboBox { Margin = new Thickness(0, 0, 0, 8) };
        var selectedIdx = 0;
        for (var i = 0; i < CurveSeriesConfig.Palette.Length; i++)
        {
            var hex = CurveSeriesConfig.Palette[i];
            if (string.Equals(hex, defaultColorHex, StringComparison.OrdinalIgnoreCase))
                selectedIdx = i;
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new Border
            {
                Width = 18,
                Height = 10,
                CornerRadius = new CornerRadius(2),
                Background = new SolidColorBrush(CurvePlotSurface.ParseColor(hex)),
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            sp.Children.Add(new TextBlock { Text = hex, VerticalAlignment = VerticalAlignment.Center });
            _colorCombo.Items.Add(new ComboBoxItem { Content = sp, Tag = hex });
        }
        _colorCombo.SelectedIndex = selectedIdx;
        Grid.SetRow(_colorCombo, 7);
        Grid.SetColumn(_colorCombo, 1);
        grid.Children.Add(_colorCombo);

        root.Children.Add(grid);

        _errorText = new TextBlock
        {
            Foreground = FindBrush("DangerBrush"),
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 10),
            Visibility = Visibility.Collapsed
        };
        root.Children.Add(_errorText);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 4, 0, 0) };
        var cancelBtn = new Button { Content = "取消", Width = 84, Margin = new Thickness(0, 0, 10, 0), IsCancel = true };
        var okBtn = new Button { Content = editing is null ? "确定添加" : "保存修改", Width = 96, Style = (Style)FindResource("PrimaryButton"), IsDefault = true };
        okBtn.Click += OkBtn_Click;
        buttons.Children.Add(cancelBtn);
        buttons.Children.Add(okBtn);
        root.Children.Add(buttons);

        if (editing is not null)
        {
            _nameBox.Text = editing.Name;
            _idTextBox.Text = editing.IdHex;
            if (!string.IsNullOrWhiteSpace(editing.ByteFilter))
            {
                var tokens = editing.ByteFilter.Split([' ', ',', ';', '|'], StringSplitOptions.RemoveEmptyEntries);
                for (var i = 0; i < Math.Min(8, tokens.Length); i++)
                {
                    var t = tokens[i].Trim();
                    if (t is not ("*" or "-" or "?" or "**" or "--" or "??"))
                        _filterBoxes[i].Text = t;
                }
            }
            _rangeBox.Text = editing.ByteRange;
            _typeCombo.SelectedItem = editing.DataType;
            _orderCombo.SelectedItem = editing.ByteOrder;
            _scaleBox.Text = editing.Scale.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);
            for (var i = 0; i < _colorCombo.Items.Count; i++)
            {
                if (_colorCombo.Items[i] is ComboBoxItem { Tag: string hex } &&
                    string.Equals(hex, editing.ColorHex, StringComparison.OrdinalIgnoreCase))
                {
                    _colorCombo.SelectedIndex = i;
                    break;
                }
            }
        }

        Content = new Border
        {
            Background = windowBg,
            Child = root
        };
        Loaded += (_, _) => _nameBox.Focus();
    }

    private void AddLabel(Grid grid, int row, string text)
    {
        var label = new TextBlock
        {
            Text = text,
            Foreground = FindBrush("TextMutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 10)
        };
        Grid.SetRow(label, row);
        Grid.SetColumn(label, 0);
        grid.Children.Add(label);
    }

    private void OkBtn_Click(object sender, RoutedEventArgs e)
    {
        var idText = (_idTextBox.Text ?? string.Empty).Trim();
        var rangeText = _rangeBox.Text.Trim();
        var dataType = _typeCombo.SelectedItem?.ToString() ?? "无符号整型";
        var byteOrder = _orderCombo.SelectedItem?.ToString() ?? "小端";

        var filterTokens = new string[8];
        var hasFilter = false;
        for (var i = 0; i < 8; i++)
        {
            var raw = _filterBoxes[i].Text.Trim();
            if (raw.Length == 0)
            {
                filterTokens[i] = "*";
            }
            else
            {
                if (raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) raw = raw[2..];
                if (!byte.TryParse(raw, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var b))
                {
                    _errorText.Text = $"字节 B{i} 筛选值 “{_filterBoxes[i].Text}” 不是有效的十六进制字节（00~FF）。";
                    _errorText.Visibility = Visibility.Visible;
                    return;
                }
                filterTokens[i] = b.ToString("X2");
                hasFilter = true;
            }
        }
        var byteFilter = hasFilter ? string.Join(" ", filterTokens) : string.Empty;

        var scaleText = _scaleBox.Text.Trim();
        if (scaleText.Length == 0) scaleText = "1";
        if (!double.TryParse(scaleText, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var scale) || !double.IsFinite(scale))
        {
            _errorText.Text = "缩放倍数必须是有效数值（如 1、0.1、10）。";
            _errorText.Visibility = Visibility.Visible;
            return;
        }

        if (!CurveParserService.TryCompile(idText, rangeText, dataType, byteOrder, out var rule, out var error, byteFilter, scale))
        {
            _errorText.Text = error;
            _errorText.Visibility = Visibility.Visible;
            return;
        }

        var normalizedId = rule.Id > 0x7FF ? $"0x{rule.Id:X8}" : $"0x{rule.Id:X3}";
        var normalizedRange = rule.StartByte == rule.EndByte ? $"{rule.StartByte}" : $"{rule.StartByte}-{rule.EndByte}";
        var name = _nameBox.Text.Trim();
        if (name.Length == 0) name = $"{normalizedId}[{normalizedRange}]";
        var colorHex = (_colorCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? CurveSeriesConfig.Palette[0];

        ResultRule = rule;
        ResultConfig = new CurveSeriesConfig
        {
            Enabled = true,
            Name = name,
            IdHex = normalizedId,
            ByteFilter = byteFilter,
            ByteRange = normalizedRange,
            DataType = dataType,
            ByteOrder = byteOrder,
            Scale = scale,
            ColorHex = colorHex
        };
        DialogResult = true;
    }

    private Brush FindBrush(string key) => (Brush)FindResource(key);
}
