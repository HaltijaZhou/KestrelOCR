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
}
