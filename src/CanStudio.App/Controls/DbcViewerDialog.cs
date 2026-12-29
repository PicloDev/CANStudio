using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CanStudio.Models;

namespace CanStudio.Controls;

public sealed class DbcViewerDialog : Window
{
    private readonly DbcDatabase _database;
    private readonly TextBox _searchBox;
    private readonly ListBox _messageList;
    private readonly DataGrid _signalGrid;
    private readonly TextBlock _messageInfoText;
    private readonly TextBlock _summaryText;
    private readonly ObservableCollection<DbcMessage> _filteredMessages = [];

    public DbcViewerDialog(DbcDatabase database, bool darkMode)
    {
        _database = database;
        Title = $"DBC 字典 — {database.FileName}";
        Width = 980;
        Height = 620;
        MinWidth = 760;
        MinHeight = 460;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(darkMode ? Color.FromRgb(12, 16, 22) : Color.FromRgb(243, 245, 249));
        Foreground = FindBrush("TextBrush");

        var root = new Grid { Margin = new Thickness(16) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // 顶部栏
        var topGrid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });

        var titleStack = new StackPanel();
        titleStack.Children.Add(new TextBlock
        {
            Text = $"{database.FileName}",
            FontSize = 16,
            FontWeight = FontWeights.SemiBold
        });
        _summaryText = new TextBlock
        {
            Text = $"{database.Messages.Count} 条报文 · {database.SignalCount} 个信号" +
                   (database.Nodes.Count > 0 ? $" · {database.Nodes.Count} 个节点" : string.Empty) +
                   (!string.IsNullOrWhiteSpace(database.Version) ? $" · 版本 {database.Version}" : string.Empty),
            Foreground = FindBrush("TextMutedBrush"),
            FontSize = 11.5,
            Margin = new Thickness(0, 2, 0, 0)
        };
        titleStack.Children.Add(_summaryText);
        topGrid.Children.Add(titleStack);

        _searchBox = new TextBox
        {
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "按报文 ID、报文名、信号名或注释搜索"
        };
        _searchBox.TextChanged += (_, _) => ApplyFilter();
        Grid.SetColumn(_searchBox, 1);
        topGrid.Children.Add(_searchBox);
        Grid.SetRow(topGrid, 0);
        root.Children.Add(topGrid);

        // 中部左右分栏
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(290) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var leftCard = CreateCard();
        var leftGrid = new Grid();
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        leftGrid.Children.Add(new TextBlock
        {
            Text = "报文列表",
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 8)
        });

        _messageList = new ListBox
        {
            ItemsSource = _filteredMessages,
            DisplayMemberPath = nameof(DbcMessage.DisplayText),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Foreground = FindBrush("TextBrush")
        };
        _messageList.SelectionChanged += (_, _) => UpdateSelectedMessage();
        Grid.SetRow(_messageList, 1);
        leftGrid.Children.Add(_messageList);
        leftCard.Child = leftGrid;
        body.Children.Add(leftCard);

        var rightCard = CreateCard();
        var rightGrid = new Grid();
        rightGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rightGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _messageInfoText = new TextBlock
        {
            Text = "请选择左侧报文查看信号定义",
            Foreground = FindBrush("TextMutedBrush"),
            FontSize = 12,
            Margin = new Thickness(0, 0, 0, 8),
            TextWrapping = TextWrapping.Wrap
        };
        rightGrid.Children.Add(_messageInfoText);

        _signalGrid = new DataGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            CanUserAddRows = false,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            Background = FindBrush("SurfaceBrush"),
            Foreground = FindBrush("TextBrush"),
            RowBackground = FindBrush("GridRowBrush"),
            AlternatingRowBackground = FindBrush("GridAltRowBrush"),
            HorizontalGridLinesBrush = FindBrush("GridLineBrush"),
            BorderBrush = FindBrush("BorderBrush")
        };
        _signalGrid.Columns.Add(new DataGridTextColumn { Header = "信号名", Binding = new System.Windows.Data.Binding(nameof(DbcSignal.Name)), Width = 140 });
        _signalGrid.Columns.Add(new DataGridTextColumn { Header = "复用", Binding = new System.Windows.Data.Binding(nameof(DbcSignal.MultiplexText)), Width = 44 });
        _signalGrid.Columns.Add(new DataGridTextColumn { Header = "起始位", Binding = new System.Windows.Data.Binding(nameof(DbcSignal.StartBit)), Width = 54 });
        _signalGrid.Columns.Add(new DataGridTextColumn { Header = "长度", Binding = new System.Windows.Data.Binding(nameof(DbcSignal.Length)), Width = 46 });
        _signalGrid.Columns.Add(new DataGridTextColumn { Header = "字节序", Binding = new System.Windows.Data.Binding(nameof(DbcSignal.ByteOrderText)), Width = 96 });
        _signalGrid.Columns.Add(new DataGridTextColumn { Header = "类型", Binding = new System.Windows.Data.Binding(nameof(DbcSignal.DataTypeText)), Width = 56 });
        _signalGrid.Columns.Add(new DataGridTextColumn { Header = "系数", Binding = new System.Windows.Data.Binding(nameof(DbcSignal.Factor)), Width = 56 });
        _signalGrid.Columns.Add(new DataGridTextColumn { Header = "偏移", Binding = new System.Windows.Data.Binding(nameof(DbcSignal.Offset)), Width = 56 });
        _signalGrid.Columns.Add(new DataGridTextColumn { Header = "单位", Binding = new System.Windows.Data.Binding(nameof(DbcSignal.Unit)), Width = 56 });
        _signalGrid.Columns.Add(new DataGridTextColumn { Header = "范围", Binding = new System.Windows.Data.Binding(nameof(DbcSignal.RangeText)), Width = 100 });
        _signalGrid.Columns.Add(new DataGridTextColumn { Header = "值表", Binding = new System.Windows.Data.Binding(nameof(DbcSignal.ValueTableSummary)), Width = 160 });
        _signalGrid.Columns.Add(new DataGridTextColumn { Header = "备注", Binding = new System.Windows.Data.Binding(nameof(DbcSignal.Comment)), Width = new DataGridLength(1, DataGridLengthUnitType.Star), MinWidth = 120 });

        Grid.SetRow(_signalGrid, 1);
        rightGrid.Children.Add(_signalGrid);
        rightCard.Child = rightGrid;
        Grid.SetColumn(rightCard, 2);
        body.Children.Add(rightCard);

        Grid.SetRow(body, 1);
        root.Children.Add(body);

        // 底部关闭按钮
        var closeBtn = new Button
        {
            Content = "关闭",
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0),
            Padding = new Thickness(20, 7, 20, 7),
            IsCancel = true
        };
        Grid.SetRow(closeBtn, 2);
        root.Children.Add(closeBtn);

        Content = root;
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var query = _searchBox.Text.Trim();
        _filteredMessages.Clear();
        foreach (var msg in _database.Messages)
        {
            if (query.Length == 0 ||
                msg.IdText.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                msg.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                msg.Comment.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                msg.Signals.Any(s => s.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                                     s.Comment.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                                     s.ValueTableSummary.Contains(query, StringComparison.OrdinalIgnoreCase)))
            {
                _filteredMessages.Add(msg);
            }
        }
        if (_filteredMessages.Count > 0)
            _messageList.SelectedIndex = 0;
        else
            UpdateSelectedMessage();
    }

    private void UpdateSelectedMessage()
    {
        if (_messageList.SelectedItem is not DbcMessage msg)
        {
            _messageInfoText.Text = "无匹配报文";
            _signalGrid.ItemsSource = null;
            return;
        }
        var cycle = msg.CycleTimeMs.HasValue ? $" · 周期 {msg.CycleTimeMs.Value} ms" : string.Empty;
        var comment = string.IsNullOrWhiteSpace(msg.Comment) ? string.Empty : $"\n备注：{msg.Comment}";
        _messageInfoText.Text = $"{msg.IdText}  {msg.Name} · {msg.FormatText} · DLC {msg.Dlc} · 发送节点 {msg.Transmitter}{cycle} · {msg.Signals.Count} 个信号{comment}";
        _signalGrid.ItemsSource = msg.Signals;
    }

    private Border CreateCard() => new()
    {
        Background = FindBrush("SurfaceBrush"),
        BorderBrush = FindBrush("BorderBrush"),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(10),
        Padding = new Thickness(12)
    };

    private Brush FindBrush(string key) => (Brush)Application.Current.FindResource(key);
}
