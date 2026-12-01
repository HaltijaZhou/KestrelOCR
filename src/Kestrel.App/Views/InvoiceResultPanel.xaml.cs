using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using Kestrel.App.ViewModels;
using Kestrel.Core.Invoices;
using Kestrel.Core.Models;

namespace Kestrel.App.Views;

public partial class InvoiceResultPanel : UserControl
{
    private InvoiceWorkspaceViewModel? _workspace;
    private float _lowConfidenceThreshold = 0.85f;
    private bool _isBinding;

    public InvoiceResultPanel()
    {
        InitializeComponent();
        WireTextChangedHandlers();
    }

    public void Bind(InvoiceWorkspaceViewModel workspace, float lowConfidenceThreshold)
    {
        _workspace = workspace;
        _lowConfidenceThreshold = lowConfidenceThreshold;

        _workspace.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(InvoiceWorkspaceViewModel.SelectedRecord) or
                nameof(InvoiceWorkspaceViewModel.SelectedRecordIndexInPage))
            {
                Dispatcher.Invoke(RenderCurrentRecord);
            }
        };

        _workspace.CurrentPageRecords.CollectionChanged += (_, _) => Dispatcher.Invoke(RenderPageTabs);

        RenderPageTabs();
        RenderCurrentRecord();
    }

    public void UpdateThreshold(float lowConfidenceThreshold)
    {
        _lowConfidenceThreshold = lowConfidenceThreshold;
    }

    private void RenderPageTabs()
    {
        PageInvoiceTabs.Items.Clear();
        if (_workspace is null) return;

        for (var i = 0; i < _workspace.CurrentPageRecords.Count; i++)
        {
            var idx = i;
            var btn = new Button
            {
                Content = $"第 {i + 1} 张",
                Style = (Style)FindResource(idx == _workspace.SelectedRecordIndexInPage ? "TabSegmentActiveButton" : "TabSegmentButton"),
                Margin = new Thickness(0, 0, 5, 0)
            };
            btn.Click += (_, _) =>
            {
                _workspace.SelectRecordInCurrentPage(idx);
                RenderPageTabs();
            };
            PageInvoiceTabs.Items.Add(btn);
        }
    }

    private void RenderCurrentRecord()
    {
        RenderPageTabs();
        var record = _workspace?.SelectedRecord;
        if (record is null)
        {
            EmptyHintText.Visibility = Visibility.Visible;
            RecordFormScroll.Visibility = Visibility.Collapsed;
            return;
        }

        EmptyHintText.Visibility = Visibility.Collapsed;
        RecordFormScroll.Visibility = Visibility.Visible;

        _isBinding = true;
        try
        {
            TypeBox.Text = record.InvoiceType;
            CodeBox.Text = record.InvoiceCode;
            NumberBox.Text = record.InvoiceNumber;
            DateBox.Text = record.IssueDate;
            BuyerNameBox.Text = record.BuyerName;
            BuyerTaxBox.Text = record.BuyerTaxId;
            SellerNameBox.Text = record.SellerName;
            SellerTaxBox.Text = record.SellerTaxId;
            TotalAmountBox.Text = record.TotalAmount?.ToString("0.00", CultureInfo.InvariantCulture) ?? string.Empty;
            TotalTaxBox.Text = record.TotalTax?.ToString("0.00", CultureInfo.InvariantCulture) ?? string.Empty;
            TotalWithTaxBox.Text = record.TotalWithTax?.ToString("0.00", CultureInfo.InvariantCulture) ?? string.Empty;
            RemarksBox.Text = record.Remarks;

            ItemsGrid.ItemsSource = record.Items;

            ContinuationBanner.Visibility = record.NeedsContinuationMergeConfirm
                ? Visibility.Visible
                : Visibility.Collapsed;

            if (record.ValidationIssues.Count > 0)
            {
                IssuesList.ItemsSource = record.ValidationIssues;
                IssuesCard.Visibility = Visibility.Visible;
            }
            else
            {
                IssuesList.ItemsSource = null;
                IssuesCard.Visibility = Visibility.Collapsed;
            }
        }
        finally
        {
            _isBinding = false;
        }
    }

    private void WireTextChangedHandlers()
    {
        TypeBox.LostFocus += (_, _) => CommitTextField(r => r.InvoiceType = TypeBox.Text.Trim());
        CodeBox.LostFocus += (_, _) => CommitTextField(r => r.InvoiceCode = CodeBox.Text.Trim());
        NumberBox.LostFocus += (_, _) => CommitTextField(r => r.InvoiceNumber = NumberBox.Text.Trim());
        DateBox.LostFocus += (_, _) => CommitTextField(r => r.IssueDate = DateBox.Text.Trim());
        BuyerNameBox.LostFocus += (_, _) => CommitTextField(r => r.BuyerName = BuyerNameBox.Text.Trim());
        BuyerTaxBox.LostFocus += (_, _) => CommitTextField(r => r.BuyerTaxId = BuyerTaxBox.Text.Trim());
        SellerNameBox.LostFocus += (_, _) => CommitTextField(r => r.SellerName = SellerNameBox.Text.Trim());
        SellerTaxBox.LostFocus += (_, _) => CommitTextField(r => r.SellerTaxId = SellerTaxBox.Text.Trim());
        TotalAmountBox.LostFocus += (_, _) => CommitTextField(r => r.TotalAmount = ParseNullableDecimal(TotalAmountBox.Text));
        TotalTaxBox.LostFocus += (_, _) => CommitTextField(r => r.TotalTax = ParseNullableDecimal(TotalTaxBox.Text));
        TotalWithTaxBox.LostFocus += (_, _) => CommitTextField(r => r.TotalWithTax = ParseNullableDecimal(TotalWithTaxBox.Text));
        RemarksBox.LostFocus += (_, _) => CommitTextField(r => r.Remarks = RemarksBox.Text.Trim());
    }

    private void CommitTextField(Action<InvoiceRecord> apply)
    {
        if (_isBinding || _workspace?.SelectedRecord is null) return;
        apply(_workspace.SelectedRecord);
        InvoiceValidator.ValidateBatch(_workspace.Records.ToList(), _lowConfidenceThreshold);
        foreach (var p in _workspace.Pages) p.RefreshFromModel();
        RenderCurrentRecord();
    }

    private static decimal? ParseNullableDecimal(string text) =>
        decimal.TryParse(text.Replace(",", "").Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var d)
            ? d
            : null;

    private void FieldBox_GotFocus(object sender, RoutedEventArgs e)
    {
        if (_workspace is not null && sender is FrameworkElement { Tag: string fieldName })
        {
            _workspace.RequestFieldHighlight(fieldName);
        }
    }

    private void ItemsGrid_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_isBinding || _workspace is null || e.OriginalSource is not DependencyObject source)
        {
            return;
        }

        var cell = FindAncestor<DataGridCell>(source);
        if (cell is not null)
        {
            if (cell.DataContext is InvoiceItem item)
            {
                _workspace.RequestItemHighlight(item, GetColumnFieldName(cell.Column));
            }

            return;
        }

        var row = FindAncestor<DataGridRow>(source);
        if (row?.Item is InvoiceItem rowItem)
        {
            _workspace.RequestItemHighlight(rowItem);
        }
    }

    private void ItemsGrid_CurrentCellChanged(object? sender, EventArgs e)
    {
        if (_isBinding || _workspace is null || Mouse.LeftButton == MouseButtonState.Pressed)
        {
            return;
        }

        var currentCell = ItemsGrid.CurrentCell;
        if (currentCell.Item is InvoiceItem item)
        {
            _workspace.RequestItemHighlight(item, GetColumnFieldName(currentCell.Column));
        }
    }

    private static string? GetColumnFieldName(DataGridColumn? column) =>
        column is DataGridBoundColumn { Binding: Binding { Path.Path: string path } } && !string.IsNullOrWhiteSpace(path)
            ? path
            : null;

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T match)
            {
                return match;
            }

            current = current is Visual or Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }

        return null;
    }

    private void IssueItem_Click(object sender, RoutedEventArgs e)
    {
        if (_workspace is not null && sender is FrameworkElement { Tag: ValidationIssue issue })
        {
            if (issue.HighlightBounds is not null)
            {
                _workspace.RequestBoundsHighlight(issue.HighlightBounds);
            }
            else
            {
                _workspace.RequestFieldHighlight(issue.FieldName);
            }
        }
    }

    private void NextAlert_Click(object sender, RoutedEventArgs e)
    {
        _workspace?.JumpToNextAlert();
    }

    private void MergeContinuation_Click(object sender, RoutedEventArgs e)
    {
        _workspace?.MergeSelectedContinuationIntoParent(_lowConfidenceThreshold);
    }

    private void SplitContinuation_Click(object sender, RoutedEventArgs e)
    {
        _workspace?.SplitSelectedContinuationAsStandalone(_lowConfidenceThreshold);
    }
}
