using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Kestrel.App.ViewModels;
using Kestrel.Core.Export;
using Kestrel.Core.Models;

namespace Kestrel.App.Views;

public partial class TableResultPanel : UserControl
{
    private TableWorkspaceViewModel? _workspace;
    private float _lowConfidenceThreshold = 0.85f;

    public TableResultPanel()
    {
        InitializeComponent();
    }

    public void Bind(TableWorkspaceViewModel workspace, float lowConfidenceThreshold)
    {
        _workspace = workspace;
        _lowConfidenceThreshold = lowConfidenceThreshold;

        _workspace.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TableWorkspaceViewModel.CurrentTableGrid))
            {
                Dispatcher.Invoke(RenderGrid);
            }
        };

        RenderGrid();
    }

    public void UpdateThreshold(float lowConfidenceThreshold)
    {
        _lowConfidenceThreshold = lowConfidenceThreshold;
        RenderGrid();
    }

    private void RenderGrid()
    {
        DynamicTableGrid.Children.Clear();
        DynamicTableGrid.RowDefinitions.Clear();
        DynamicTableGrid.ColumnDefinitions.Clear();

        var grid = _workspace?.CurrentTableGrid;
        if (grid is null || grid.TotalRows <= 0 || grid.TotalCols <= 0)
        {
            EmptyHintText.Visibility = Visibility.Visible;
            TableScroll.Visibility = Visibility.Collapsed;
            GridSummaryText.Text = "通用表格编辑区";
            return;
        }

        EmptyHintText.Visibility = Visibility.Collapsed;
        TableScroll.Visibility = Visibility.Visible;
        TableScroll.HorizontalScrollBarVisibility = grid.TotalCols <= 6
            ? ScrollBarVisibility.Disabled
            : ScrollBarVisibility.Auto;
        GridSummaryText.Text = $"表格结构：{grid.TotalRows} 行 × {grid.TotalCols} 列（点击单元格联动定位原图）";

        for (var r = 0; r < grid.TotalRows; r++)
        {
            DynamicTableGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        var colWidth = grid.TotalCols <= 6 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        var colMinWidth = grid.TotalCols <= 6 ? 80.0 : 100.0;
        for (var c = 0; c < grid.TotalCols; c++)
        {
            DynamicTableGrid.ColumnDefinitions.Add(new ColumnDefinition { MinWidth = colMinWidth, Width = colWidth });
        }

        var borderBrush = (Brush)FindResource("Brush.PanelBorder");
        var cellBg = (Brush)FindResource("Brush.SurfaceElevated");
        var textBrush = (Brush)FindResource("Brush.TextPrimary");
        var accentBrush = (Brush)FindResource("Brush.AccentBlue");
        var accentBg = (Brush)FindResource("Brush.AccentSoftBg");
        var amberBrush = (Brush)FindResource("Brush.StatusAmber");
        var amberBg = (Brush)FindResource("Brush.AlertAmberBg");

        foreach (var cell in grid.Cells)
        {
            if (cell.RowIndex < 0 || cell.ColIndex < 0 ||
                cell.RowIndex >= grid.TotalRows || cell.ColIndex >= grid.TotalCols)
            {
                continue;
            }

            var safeRowSpan = Math.Clamp(cell.RowSpan, 1, grid.TotalRows - cell.RowIndex);
            var safeColSpan = Math.Clamp(cell.ColSpan, 1, grid.TotalCols - cell.ColIndex);
            var isLowConf = cell.Confidence < _lowConfidenceThreshold;

            var baseBorder = isLowConf ? amberBrush : borderBrush;
            var baseBg = isLowConf ? amberBg : cellBg;

            var cellBorder = new Border
            {
                BorderBrush = baseBorder,
                BorderThickness = isLowConf ? new Thickness(1.5) : new Thickness(0.5),
                Background = baseBg,
                Padding = new Thickness(1)
            };

            var textBox = new TextBox
            {
                Text = cell.Text,
                Foreground = textBrush,
                CaretBrush = accentBrush,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                Padding = new Thickness(7, 5, 7, 5),
                FontSize = 13,
                VerticalContentAlignment = VerticalAlignment.Center
            };

            if (isLowConf)
            {
                cellBorder.ToolTip = $"识别置信度较低 ({cell.Confidence:P0})，请核对原图";
            }

            textBox.GotFocus += (_, _) =>
            {
                cellBorder.BorderBrush = accentBrush;
                cellBorder.BorderThickness = new Thickness(1.5);
                cellBorder.Background = accentBg;
                _workspace?.RequestCellHighlight(cell);
            };
            textBox.LostFocus += (_, _) =>
            {
                cellBorder.BorderBrush = baseBorder;
                cellBorder.BorderThickness = isLowConf ? new Thickness(1.5) : new Thickness(0.5);
                cellBorder.Background = baseBg;
            };
            textBox.TextChanged += (_, _) => cell.Text = textBox.Text;

            cellBorder.Child = textBox;
            Grid.SetRow(cellBorder, cell.RowIndex);
            Grid.SetColumn(cellBorder, cell.ColIndex);
            Grid.SetRowSpan(cellBorder, safeRowSpan);
            Grid.SetColumnSpan(cellBorder, safeColSpan);

            DynamicTableGrid.Children.Add(cellBorder);
        }
    }

    private void CopyTsv_Click(object sender, RoutedEventArgs e)
    {
        if (_workspace?.CurrentTableGrid is null) return;
        var tsv = CsvClipboardExporter.FormatTableAsTsv(_workspace.CurrentTableGrid);
        if (!string.IsNullOrEmpty(tsv))
        {
            Clipboard.SetText(tsv);
        }
    }
}
