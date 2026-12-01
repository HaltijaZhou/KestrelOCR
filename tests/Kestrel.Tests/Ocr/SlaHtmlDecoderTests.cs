using Kestrel.Ocr.Tables;

namespace Kestrel.Tests.Ocr;

public class SlaHtmlDecoderTests
{
    [Fact]
    public void Decode_ParsesRowSpanAndColSpan_FromTokenSequence()
    {
        // Vocab matching table_structure_dict_ch.txt structure (with sos/eos)
        var vocab = new[]
        {
            "sos",
            "<thead>",
            "</thead>",
            "<tbody>",
            "</tbody>",
            "<tr>",
            "</tr>",
            "<td>",
            "<td",
            ">",
            "</td>",
            " colspan=\"2\"",
            " rowspan=\"2\"",
            "eos"
        };

        // Table:
        // Row 0: [ColSpan=2 at (0,0)] [RowSpan=2 at (0,2)]
        // Row 1: [Cell (1,0)] [Cell (1,1)] (col 2 occupied by rowspan)
        int[] tokenIds =
        [
            0,  // sos
            3,  // <tbody>
            5,  // <tr>
            8, 11, 9, 10, // <td colspan="2"></td>
            8, 12, 9, 10, // <td rowspan="2"></td>
            6,  // </tr>
            5,  // <tr>
            7, 10, // <td></td>
            7, 10, // <td></td>
            6,  // </tr>
            4,  // </tbody>
            13  // eos
        ];

        var bboxPreds = new float[tokenIds.Length * 4];
        // Box for cell 0 (token index 5 = ">")
        SetBox4(bboxPreds, step: 5, 0.0f, 0.0f, 0.6f, 0.5f);
        // Box for cell 1 (token index 9 = ">")
        SetBox4(bboxPreds, step: 9, 0.6f, 0.0f, 1.0f, 1.0f);
        // Box for cell 2 (token index 13 = "<td>")
        SetBox4(bboxPreds, step: 13, 0.0f, 0.5f, 0.3f, 1.0f);
        // Box for cell 3 (token index 15 = "<td>")
        SetBox4(bboxPreds, step: 15, 0.3f, 0.5f, 0.6f, 1.0f);

        var table = SlaHtmlDecoder.Decode(tokenIds, bboxPreds, imgWidth: 1000, imgHeight: 400, vocab, bboxStride: 4);

        Assert.Equal(2, table.TotalRows);
        Assert.Equal(3, table.TotalCols);
        Assert.Equal(4, table.Cells.Count);

        var c0 = table.Cells[0];
        Assert.Equal((0, 0, 1, 2), (c0.RowIndex, c0.ColIndex, c0.RowSpan, c0.ColSpan));
        Assert.Equal(600f, c0.Bounds.Width, 1f);

        var c1 = table.Cells[1];
        Assert.Equal((0, 2, 2, 1), (c1.RowIndex, c1.ColIndex, c1.RowSpan, c1.ColSpan));
        Assert.Equal(400f, c1.Bounds.Height, 1f);

        var c2 = table.Cells[2];
        Assert.Equal((1, 0, 1, 1), (c2.RowIndex, c2.ColIndex, c2.RowSpan, c2.ColSpan));

        var c3 = table.Cells[3];
        Assert.Equal((1, 1, 1, 1), (c3.RowIndex, c3.ColIndex, c3.RowSpan, c3.ColSpan));
    }

    [Fact]
    public void Decode_HandlesMergedTdPairToken_AndPrefersTdOpenStepBBoxForSpannedCells()
    {
        // Vocab matching slanet-plus.onnx embedded character metadata (merge_no_span_structure=True)
        var vocab = new[]
        {
            "sos",
            "<thead>",
            "</thead>",
            "<tbody>",
            "</tbody>",
            "<tr>",
            "</tr>",
            "<td",
            ">",
            "</td>",
            " colspan=\"2\"",
            " rowspan=\"2\"",
            "<td></td>",
            "eos"
        };

        int[] tokenIds =
        [
            0,  // sos
            3,  // <tbody>
            5,  // <tr>
            7, 11, 8, 9, // <td rowspan="2"></td>  (step 3 = <td, step 5 = >)
            12,          // <td></td>              (step 7)
            12,          // <td></td>              (step 8)
            6,  // </tr>
            5,  // <tr>
            12,          // <td></td>              (step 11)
            12,          // <td></td>              (step 12)
            6,  // </tr>
            4,  // </tbody>
            13  // eos
        ];

        var bboxPreds = new float[tokenIds.Length * 4];
        // Real SLANet puts the valid bbox at "<td" (step 3) and noise at ">" (step 5)
        SetBox4(bboxPreds, step: 3, 0.0f, 0.0f, 0.3f, 1.0f);
        SetBox4(bboxPreds, step: 5, 0.2f, 0.0f, 0.1f, 0.1f);
        SetBox4(bboxPreds, step: 7, 0.3f, 0.0f, 0.65f, 0.5f);
        SetBox4(bboxPreds, step: 8, 0.65f, 0.0f, 1.0f, 0.5f);
        SetBox4(bboxPreds, step: 11, 0.3f, 0.5f, 0.65f, 1.0f);
        SetBox4(bboxPreds, step: 12, 0.65f, 0.5f, 1.0f, 1.0f);

        var table = SlaHtmlDecoder.Decode(tokenIds, bboxPreds, imgWidth: 1000, imgHeight: 400, vocab, bboxStride: 4);

        Assert.Equal(2, table.TotalRows);
        Assert.Equal(3, table.TotalCols);
        Assert.Equal(5, table.Cells.Count);

        var spanned = table.Cells[0];
        Assert.Equal((0, 0, 2, 1), (spanned.RowIndex, spanned.ColIndex, spanned.RowSpan, spanned.ColSpan));
        Assert.Equal(0f, spanned.Bounds.X, 1f);
        Assert.Equal(300f, spanned.Bounds.Width, 1f);
        Assert.Equal(400f, spanned.Bounds.Height, 1f);

        Assert.Equal((0, 1, 1, 1), (table.Cells[1].RowIndex, table.Cells[1].ColIndex, table.Cells[1].RowSpan, table.Cells[1].ColSpan));
        Assert.Equal((0, 2, 1, 1), (table.Cells[2].RowIndex, table.Cells[2].ColIndex, table.Cells[2].RowSpan, table.Cells[2].ColSpan));
        Assert.Equal((1, 1, 1, 1), (table.Cells[3].RowIndex, table.Cells[3].ColIndex, table.Cells[3].RowSpan, table.Cells[3].ColSpan));
        Assert.Equal((1, 2, 1, 1), (table.Cells[4].RowIndex, table.Cells[4].ColIndex, table.Cells[4].RowSpan, table.Cells[4].ColSpan));
    }

    private static void SetBox4(float[] buffer, int step, float x1, float y1, float x2, float y2)
    {
        var idx = step * 4;
        buffer[idx] = x1;
        buffer[idx + 1] = y1;
        buffer[idx + 2] = x2;
        buffer[idx + 3] = y2;
    }
}
