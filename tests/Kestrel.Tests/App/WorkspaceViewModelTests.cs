using Kestrel.App.ViewModels;
using Kestrel.Core.ModelManagement;
using Kestrel.Core.Models;
using Kestrel.Core.Settings;

namespace Kestrel.Tests.App;

public class WorkspaceViewModelTests
{
    [Fact]
    public void SwitchingMode_PreservesIndependentQueues_AndUpdatesDefaultExportLabel()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "KestrelWorkspace_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            var invImg = Path.Combine(tempDir, "invoice.png");
            var tblImg = Path.Combine(tempDir, "table.png");
            File.WriteAllBytes(invImg, [1, 2, 3]);
            File.WriteAllBytes(tblImg, [4, 5, 6]);

            var vm = new MainWindowViewModel(
                new AppSettings(),
                new ModelManifest(),
                new SettingsStore(Path.Combine(tempDir, "settings.json")));

            Assert.Equal(WorkspaceMode.Invoice, vm.ActiveMode);
            Assert.Contains("发票", vm.DefaultExportButtonText);

            vm.ImportFiles([invImg]);
            Assert.Single(vm.InvoiceWorkspace.Pages);
            Assert.Empty(vm.TableWorkspace.Pages);

            vm.ActiveMode = WorkspaceMode.Table;
            Assert.Contains("表格", vm.DefaultExportButtonText);
            vm.ImportFiles([tblImg]);

            Assert.Single(vm.InvoiceWorkspace.Pages);
            Assert.Single(vm.TableWorkspace.Pages);
            Assert.Equal("invoice.png", vm.InvoiceWorkspace.Pages[0].DisplayName);
            Assert.Equal("table.png", vm.TableWorkspace.Pages[0].DisplayName);

            vm.ActiveMode = WorkspaceMode.Invoice;
            Assert.Single(vm.InvoiceWorkspace.Pages);
            Assert.Single(vm.TableWorkspace.Pages);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void RequestFieldHighlight_EmitsTargetBounds_AndJumpToNextAlertNavigates()
    {
        var page = new DocumentPage { FilePath = "inv.png", PageIndex = 0, PageCount = 1 };
        var expectedBox = new BoundingBox(120, 340, 200, 30);

        var record = new InvoiceRecord
        {
            InvoiceNumber = "12345678",
            TotalWithTax = 200.00m,
            SourceRefs = [new InvoiceSourceRef(page.Id, Guid.NewGuid(), "inv.png", 0, new BoundingBox(0, 0, 800, 600))],
            FieldBounds = new Dictionary<string, BoundingBox>
            {
                [nameof(InvoiceRecord.TotalWithTax)] = expectedBox
            },
            ValidationIssues =
            [
                new ValidationIssue(nameof(InvoiceRecord.TotalWithTax), "金额不一致", ValidationSeverity.Error, expectedBox)
            ]
        };

        var ws = new InvoiceWorkspaceViewModel();
        ws.Pages.Add(new PageQueueItemViewModel(page));
        ws.SelectedPage = ws.Pages[0];
        ws.RefreshAfterBatch([record]);

        BoundingBox? requested = null;
        ws.HighlightRequested += b => requested = b;

        ws.RequestFieldHighlight(nameof(InvoiceRecord.TotalWithTax));
        Assert.Equal(expectedBox, requested);

        requested = null;
        Assert.True(ws.JumpToNextAlert());
        Assert.Equal(expectedBox, requested);
    }

    [Fact]
    public void RequestItemHighlight_PrefersColumnBounds_FallsBackToRowBounds_AndSwitchesContinuationPage()
    {
        var page1 = new DocumentPage { FilePath = "inv_p1.pdf", PageIndex = 0, PageCount = 2 };
        var page2 = new DocumentPage { FilePath = "inv_p1.pdf", PageIndex = 1, PageCount = 2 };

        var nameBox = new BoundingBox(40, 300, 220, 22);
        var amountBox = new BoundingBox(1060, 300, 110, 22);
        var rowBox = new BoundingBox(40, 300, 1500, 22);
        var contRowBox = new BoundingBox(50, 220, 1400, 24);

        var itemOnPage1 = new InvoiceItem
        {
            Name = "*塑料制品*电链锯外壳",
            Amount = 15044.25m,
            TaxRate = "13%",
            SourcePageId = page1.Id,
            SourceBounds = rowBox,
            FieldBounds = new Dictionary<string, BoundingBox>(StringComparer.OrdinalIgnoreCase)
            {
                [nameof(InvoiceItem.Name)] = nameBox,
                [nameof(InvoiceItem.Amount)] = amountBox
            }
        };

        var itemOnPage2 = new InvoiceItem
        {
            Name = "*塑料制品*电钻外壳",
            Amount = 9911.50m,
            SourcePageId = page2.Id,
            SourceBounds = contRowBox
        };

        var record = new InvoiceRecord
        {
            InvoiceNumber = "00000000000000000001",
            Items = [itemOnPage1, itemOnPage2],
            SourceRefs =
            [
                new InvoiceSourceRef(page1.Id, Guid.NewGuid(), "inv_p1.pdf", 0, new BoundingBox(0, 0, 1653, 1417)),
                new InvoiceSourceRef(page2.Id, Guid.NewGuid(), "inv_p1.pdf", 1, new BoundingBox(0, 0, 1653, 1417))
            ]
        };

        var ws = new InvoiceWorkspaceViewModel();
        ws.Pages.Add(new PageQueueItemViewModel(page1));
        ws.Pages.Add(new PageQueueItemViewModel(page2));
        ws.SelectedPage = ws.Pages[0];
        ws.RefreshAfterBatch([record]);

        BoundingBox? requested = null;
        ws.HighlightRequested += b => requested = b;

        // Column with explicit FieldBounds highlights exact cell box
        ws.RequestItemHighlight(itemOnPage1, nameof(InvoiceItem.Amount));
        Assert.Equal(amountBox, requested);
        Assert.Equal(page1.Id, ws.SelectedPage?.Id);

        // Column without explicit FieldBounds falls back to full row SourceBounds
        ws.RequestItemHighlight(itemOnPage1, nameof(InvoiceItem.TaxRate));
        Assert.Equal(rowBox, requested);

        // Item from continuation page switches SelectedPage and highlights its bounds
        ws.RequestItemHighlight(itemOnPage2, nameof(InvoiceItem.Name));
        Assert.Equal(page2.Id, ws.SelectedPage?.Id);
        Assert.Equal(record, ws.SelectedRecord);
        Assert.Equal(contRowBox, requested);

        // Manually added empty item without bounds does not trigger highlight
        requested = null;
        ws.RequestItemHighlight(new InvoiceItem { Name = "手动新增" }, nameof(InvoiceItem.Name));
        Assert.Null(requested);
    }
}
