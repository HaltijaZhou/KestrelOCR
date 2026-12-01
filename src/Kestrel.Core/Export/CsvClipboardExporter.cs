using System.Globalization;
using System.Text;
using Kestrel.Core.Models;

namespace Kestrel.Core.Export;

public static class CsvClipboardExporter
{
    public static Encoding Utf8BomEncoding { get; } = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    public static string FormatInvoicesAsCsv(IReadOnlyList<InvoiceRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);

        var sb = new StringBuilder();
        sb.AppendLine(JoinCsvRow([
            "序号", "发票类型", "发票代码", "发票号码", "开票日期",
            "购买方名称", "购买方税号", "销售方名称", "销售方税号",
            "合计金额", "合计税额", "价税合计", "校验状态", "备注"
        ]));

        for (var i = 0; i < records.Count; i++)
        {
            var r = records[i];
            var status = r.HasErrors ? "校验失败" : (r.HasWarnings ? "需核对" : "正常");
            sb.AppendLine(JoinCsvRow([
                (i + 1).ToString(CultureInfo.InvariantCulture),
                r.InvoiceType,
                r.InvoiceCode,
                r.InvoiceNumber,
                r.IssueDate,
                r.BuyerName,
                r.BuyerTaxId,
                r.SellerName,
                r.SellerTaxId,
                FormatDecimal(r.TotalAmount),
                FormatDecimal(r.TotalTax),
                FormatDecimal(r.TotalWithTax),
                status,
                r.Remarks
            ]));
        }

        return sb.ToString();
    }

    public static string FormatInvoiceForClipboard(InvoiceRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);

        var sb = new StringBuilder();
        sb.AppendLine($"发票类型: {record.InvoiceType}");
        sb.AppendLine($"发票代码: {record.InvoiceCode}");
        sb.AppendLine($"发票号码: {record.InvoiceNumber}");
        sb.AppendLine($"开票日期: {record.IssueDate}");
        sb.AppendLine($"购买方: {record.BuyerName} ({record.BuyerTaxId})");
        sb.AppendLine($"销售方: {record.SellerName} ({record.SellerTaxId})");
        sb.AppendLine($"合计金额: {FormatDecimal(record.TotalAmount)}");
        sb.AppendLine($"合计税额: {FormatDecimal(record.TotalTax)}");
        sb.AppendLine($"价税合计: {FormatDecimal(record.TotalWithTax)}");
        if (!string.IsNullOrWhiteSpace(record.Remarks))
        {
            sb.AppendLine($"备注: {record.Remarks}");
        }
        return sb.ToString();
    }

    public static string FormatTableAsCsv(TableGrid grid) =>
        FormatTableDelimited(grid, ",", escapeCsv: true);

    public static string FormatTableAsTsv(TableGrid grid) =>
        FormatTableDelimited(grid, "\t", escapeCsv: false);

    public static void WriteUtf8BomFile(string content, string outputPath)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        var dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        File.WriteAllText(outputPath, content, Utf8BomEncoding);
    }

    private static string FormatTableDelimited(TableGrid grid, string separator, bool escapeCsv)
    {
        ArgumentNullException.ThrowIfNull(grid);
        if (grid.TotalRows <= 0 || grid.TotalCols <= 0)
        {
            return string.Empty;
        }

        var matrix = new string[grid.TotalRows, grid.TotalCols];
        for (var r = 0; r < grid.TotalRows; r++)
        {
            for (var c = 0; c < grid.TotalCols; c++)
            {
                matrix[r, c] = string.Empty;
            }
        }

        foreach (var cell in grid.Cells)
        {
            if (cell.RowIndex < 0 || cell.ColIndex < 0 ||
                cell.RowIndex >= grid.TotalRows || cell.ColIndex >= grid.TotalCols)
            {
                continue;
            }

            matrix[cell.RowIndex, cell.ColIndex] = cell.Text ?? string.Empty;
        }

        var sb = new StringBuilder();
        for (var r = 0; r < grid.TotalRows; r++)
        {
            var rowValues = new string[grid.TotalCols];
            for (var c = 0; c < grid.TotalCols; c++)
            {
                var val = matrix[r, c];
                rowValues[c] = escapeCsv
                    ? EscapeCsvField(val)
                    : val.Replace('\t', ' ').Replace("\r\n", " ").Replace('\n', ' ');
            }

            sb.AppendLine(string.Join(separator, rowValues));
        }

        return sb.ToString();
    }

    private static string JoinCsvRow(IEnumerable<string> fields) =>
        string.Join(",", fields.Select(EscapeCsvField));

    private static string EscapeCsvField(string? value)
    {
        var text = value ?? string.Empty;
        if (text.Contains(',') || text.Contains('"') || text.Contains('\n') || text.Contains('\r'))
        {
            return $"\"{text.Replace("\"", "\"\"")}\"";
        }

        return text;
    }

    private static string FormatDecimal(decimal? value) =>
        value.HasValue ? value.Value.ToString("0.00", CultureInfo.InvariantCulture) : string.Empty;
}
