using ClosedXML.Excel;
using Kestrel.Core.Models;

namespace Kestrel.Core.Export;

public static class InvoiceExcelExporter
{
    private static readonly XLColor HeaderFill = XLColor.FromHtml("#1E2228");
    private static readonly XLColor ErrorRowFill = XLColor.FromHtml("#FCE4E4");
    private static readonly XLColor WarningRowFill = XLColor.FromHtml("#FFF4DB");

    public static void Export(IReadOnlyList<InvoiceRecord> records, string outputPath)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        var dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        using var workbook = new XLWorkbook();
        WriteSummarySheet(workbook.Worksheets.Add("发票汇总"), records);
        WriteItemsSheet(workbook.Worksheets.Add("货物明细"), records);
        workbook.SaveAs(outputPath);
    }

    private static void WriteSummarySheet(IXLWorksheet ws, IReadOnlyList<InvoiceRecord> records)
    {
        string[] headers =
        [
            "序号", "发票类型", "发票代码", "发票号码", "开票日期",
            "购买方名称", "购买方税号", "销售方名称", "销售方税号",
            "合计金额", "合计税额", "价税合计", "校验状态", "告警详情", "来源文件", "备注"
        ];

        WriteHeaderRow(ws, headers);

        for (var i = 0; i < records.Count; i++)
        {
            var r = records[i];
            var row = i + 2;

            ws.Cell(row, 1).Value = i + 1;
            ws.Cell(row, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            ws.Cell(row, 2).Value = r.InvoiceType;
            SetTextCell(ws.Cell(row, 3), r.InvoiceCode);
            SetTextCell(ws.Cell(row, 4), r.InvoiceNumber);
            SetTextCell(ws.Cell(row, 5), r.IssueDate);
            ws.Cell(row, 5).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            ws.Cell(row, 6).Value = r.BuyerName;
            SetTextCell(ws.Cell(row, 7), r.BuyerTaxId);
            ws.Cell(row, 8).Value = r.SellerName;
            SetTextCell(ws.Cell(row, 9), r.SellerTaxId);

            SetCurrencyCell(ws.Cell(row, 10), r.TotalAmount);
            SetCurrencyCell(ws.Cell(row, 11), r.TotalTax);
            SetCurrencyCell(ws.Cell(row, 12), r.TotalWithTax);

            var statusText = BuildStatusLabel(r);
            var issueText = BuildIssuesSummary(r);
            var sourcesText = string.Join("; ", r.SourceRefs
                .Select(s => $"{Path.GetFileName(s.FilePath)}#P{s.PageIndex + 1}")
                .Distinct());

            ws.Cell(row, 13).Value = statusText;
            ws.Cell(row, 13).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            ws.Cell(row, 14).Value = issueText;
            ws.Cell(row, 14).Style.Alignment.WrapText = true;
            ws.Cell(row, 15).Value = sourcesText;
            ws.Cell(row, 16).Value = r.Remarks;
            ws.Cell(row, 16).Style.Alignment.WrapText = true;

            var rowRange = ws.Range(row, 1, row, headers.Length);
            rowRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            rowRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            rowRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
            ws.Row(row).Height = 20;

            if (r.HasErrors)
            {
                rowRange.Style.Fill.BackgroundColor = ErrorRowFill;
            }
            else if (r.HasWarnings)
            {
                rowRange.Style.Fill.BackgroundColor = WarningRowFill;
            }
        }

        ws.SheetView.FreezeRows(1);
        ExcelLayoutHelper.AutoFitColumnsCjkAware(
            ws,
            headers.Length,
            minWidth: 8,
            maxWidth: 65,
            minColumnWidths: new Dictionary<int, double>
            {
                [4] = 24, // 发票号码（20位）
                [5] = 14, // 开票日期
                [10] = 15, // 合计金额
                [11] = 14, // 合计税额
                [12] = 15  // 价税合计
            });
    }

    private static void WriteItemsSheet(IXLWorksheet ws, IReadOnlyList<InvoiceRecord> records)
    {
        string[] headers =
        [
            "发票代码", "发票号码", "行号", "货物或应税劳务名称",
            "规格型号", "单位", "数量", "单价", "金额", "税率", "税额"
        ];

        WriteHeaderRow(ws, headers);

        var row = 2;
        foreach (var r in records)
        {
            for (var idx = 0; idx < r.Items.Count; idx++)
            {
                var item = r.Items[idx];
                SetTextCell(ws.Cell(row, 1), r.InvoiceCode);
                SetTextCell(ws.Cell(row, 2), r.InvoiceNumber);
                ws.Cell(row, 3).Value = idx + 1;
                ws.Cell(row, 3).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                ws.Cell(row, 4).Value = item.Name;
                ws.Cell(row, 4).Style.Alignment.WrapText = true;
                SetTextCell(ws.Cell(row, 5), item.Specification);
                ws.Cell(row, 6).Value = item.Unit;
                ws.Cell(row, 6).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                SetDecimalCell(ws.Cell(row, 7), item.Quantity, "0.######");
                SetDecimalCell(ws.Cell(row, 8), item.UnitPrice, "0.00##########");
                SetCurrencyCell(ws.Cell(row, 9), item.Amount);
                SetTextCell(ws.Cell(row, 10), item.TaxRate);
                ws.Cell(row, 10).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                SetCurrencyCell(ws.Cell(row, 11), item.TaxAmount);

                var rowRange = ws.Range(row, 1, row, headers.Length);
                rowRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                rowRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                rowRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
                ws.Row(row).Height = 20;
                row++;
            }
        }

        ws.SheetView.FreezeRows(1);
        ExcelLayoutHelper.AutoFitColumnsCjkAware(
            ws,
            headers.Length,
            minWidth: 8,
            maxWidth: 65,
            minColumnWidths: new Dictionary<int, double>
            {
                [2] = 24, // 发票号码
                [5] = 12, // 规格型号
                [7] = 12, // 数量
                [8] = 20, // 单价（支持高精度不含税单价）
                [9] = 15, // 金额
                [11] = 14 // 税额
            });
    }

    private static void WriteHeaderRow(IXLWorksheet ws, string[] headers)
    {
        for (var col = 0; col < headers.Length; col++)
        {
            var cell = ws.Cell(1, col + 1);
            cell.Value = headers[col];
        }

        var headerRange = ws.Range(1, 1, 1, headers.Length);
        headerRange.Style.Font.Bold = true;
        headerRange.Style.Font.FontColor = XLColor.White;
        headerRange.Style.Fill.BackgroundColor = HeaderFill;
        headerRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        headerRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        headerRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        headerRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        ws.Row(1).Height = 24;
    }

    private static void SetTextCell(IXLCell cell, string? value)
    {
        cell.Style.NumberFormat.Format = "@";
        cell.Value = value ?? string.Empty;
    }

    private static void SetCurrencyCell(IXLCell cell, decimal? value) =>
        SetDecimalCell(cell, value, "0.00");

    private static void SetDecimalCell(IXLCell cell, decimal? value, string numberFormat)
    {
        if (value.HasValue)
        {
            cell.Value = value.Value;
            cell.Style.NumberFormat.Format = numberFormat;
            cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
        }
        else
        {
            cell.Value = string.Empty;
        }
    }

    private static string BuildStatusLabel(InvoiceRecord record)
    {
        if (record.HasErrors) return "校验失败";
        if (record.IsDuplicate) return "疑似重复";
        if (record.NeedsContinuationMergeConfirm) return "待确认续页";
        if (record.HasWarnings) return "需人工核对";
        return "正常";
    }

    private static string BuildIssuesSummary(InvoiceRecord record)
    {
        var messages = new List<string>();
        if (record.IsDuplicate) messages.Add("批次内发票号重复");
        if (record.NeedsContinuationMergeConfirm) messages.Add("疑似上一张发票《销货清单》续页，请确认合并");
        messages.AddRange(record.ValidationIssues.Select(i => i.Message));
        return string.Join("；", messages.Distinct());
    }
}
