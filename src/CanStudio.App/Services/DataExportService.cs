using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using CanStudio.Models;

namespace CanStudio.Services;

public sealed record CurveExportSeries(
    string Name,
    IReadOnlyList<(double ElapsedSeconds, double Value)> Points,
    double Scale = 1.0,
    string ColorHex = "#E87919",
    bool UsePointAxis = false);

/// <summary>
/// 参考 JLinkWatch 数据导出逻辑：支持原始 CAN 帧导出与曲线解析数据导出（CSV / 多工作表 XLSX）。
/// </summary>
public static partial class DataExportService
{
    public static async Task<int> ExportCurvesCsvAsync(
        string path,
        IReadOnlyList<CurveExportSeries> seriesList,
        CancellationToken cancellationToken = default)
    {
        var count = 0;
        var tempPath = path + ".tmp";
        try
        {
            await using (var writer = new StreamWriter(tempPath, false, new UTF8Encoding(true), 65_536))
            {
                var usePointAxis = seriesList.Count > 0 && seriesList[0].UsePointAxis;
                var xHeader = usePointAxis ? "采样点数" : "采样时间 (s)";
                var anyScaled = seriesList.Any(s => IsScaled(s.Scale));
                var yHeader = anyScaled ? "数值（已含缩放）" : "原始值";
                await writer.WriteLineAsync($"曲线名,{xHeader},{yHeader}");
                foreach (var series in seriesList)
                {
                    var escapedName = EscapeCsv(series.Name);
                    foreach (var (elapsed, value) in series.Points)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        await writer.WriteLineAsync($"{escapedName},{elapsed.ToString("G10", CultureInfo.InvariantCulture)},{value.ToString("G15", CultureInfo.InvariantCulture)}");
                        count++;
                    }
                }
            }
            if (count == 0)
                throw new InvalidOperationException("所选范围内没有曲线采样数据。");
            File.Move(tempPath, path, true);
            return count;
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    public static Task<int> ExportCurvesXlsxAsync(
        string path,
        IReadOnlyList<CurveExportSeries> seriesList,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var sheets = new List<SheetSpec>();
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var totalRows = 0;

            foreach (var series in seriesList)
            {
                if (series.Points.Count == 0) continue;
                var title = MakeUniqueSheetName(series.Name, usedNames);
                sheets.Add(new SheetSpec(title, series.Name, series.Points, series.Scale, series.ColorHex, series.UsePointAxis));
                totalRows += series.Points.Count;
            }

            if (totalRows == 0)
                throw new InvalidOperationException("所选范围内没有曲线采样数据。");

            var tempPath = path + ".tmp";
            try
            {
                WriteXlsxWorkbook(tempPath, sheets, cancellationToken);
                File.Move(tempPath, path, true);
                return totalRows;
            }
            finally
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
        }, cancellationToken);
    }

    public static Task<int> ExportRawFramesXlsxAsync(
        string path,
        IReadOnlyList<CanFrame> frames,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            if (frames.Count == 0)
                throw new InvalidOperationException("所选范围内没有 CAN 帧数据。");

            var tempPath = path + ".tmp";
            try
            {
                using (var fs = File.Create(tempPath))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
                {
                    WriteRawPackageMeta(zip);
                    var entry = zip.CreateEntry("xl/worksheets/sheet1.xml", CompressionLevel.Fastest);
                    using var sw = new StreamWriter(entry.Open(), new UTF8Encoding(false), 65_536);
                    sw.Write("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
                    sw.Write("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">");
                    sw.Write("<sheetViews><sheetView workbookViewId=\"0\"><pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/></sheetView></sheetViews>");
                    sw.Write("<cols><col min=\"1\" max=\"1\" width=\"12\" customWidth=\"1\"/><col min=\"2\" max=\"2\" width=\"28\" customWidth=\"1\"/><col min=\"3\" max=\"3\" width=\"10\" customWidth=\"1\"/><col min=\"4\" max=\"4\" width=\"14\" customWidth=\"1\"/><col min=\"5\" max=\"5\" width=\"12\" customWidth=\"1\"/><col min=\"6\" max=\"6\" width=\"10\" customWidth=\"1\"/><col min=\"7\" max=\"7\" width=\"8\" customWidth=\"1\"/><col min=\"8\" max=\"8\" width=\"28\" customWidth=\"1\"/></cols>");
                    sw.Write("<sheetData>");
                    sw.Write("<row r=\"1\">");
                    WriteInlineStringCell(sw, "A1", "序号", 1);
                    WriteInlineStringCell(sw, "B1", "时间戳", 1);
                    WriteInlineStringCell(sw, "C1", "方向", 1);
                    WriteInlineStringCell(sw, "D1", "帧 ID", 1);
                    WriteInlineStringCell(sw, "E1", "格式", 1);
                    WriteInlineStringCell(sw, "F1", "类型", 1);
                    WriteInlineStringCell(sw, "G1", "长度", 1);
                    WriteInlineStringCell(sw, "H1", "数据 (HEX)", 1);
                    sw.Write("</row>");

                    var maxRows = Math.Min(frames.Count, 1_048_575);
                    for (var i = 0; i < maxRows; i++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var f = frames[i];
                        var r = i + 2;
                        sw.Write($"<row r=\"{r}\">");
                        WriteNumberCell(sw, $"A{r}", f.Sequence);
                        WriteInlineStringCell(sw, $"B{r}", f.Timestamp.ToString("O", CultureInfo.InvariantCulture));
                        WriteInlineStringCell(sw, $"C{r}", f.DirectionText);
                        WriteInlineStringCell(sw, $"D{r}", f.IdText);
                        WriteInlineStringCell(sw, $"E{r}", f.FormatText);
                        WriteInlineStringCell(sw, $"F{r}", f.FrameTypeText);
                        WriteNumberCell(sw, $"G{r}", f.DataLength);
                        WriteInlineStringCell(sw, $"H{r}", f.DataText);
                        sw.Write("</row>");
                    }
                    sw.Write("</sheetData></worksheet>");
                }
                File.Move(tempPath, path, true);
                return frames.Count;
            }
            finally
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
        }, cancellationToken);
    }

    private sealed record SheetSpec(
        string Title,
        string VariableName,
        IReadOnlyList<(double Elapsed, double Value)> Points,
        double Scale,
        string ColorHex,
        bool UsePointAxis);

    private static bool IsScaled(double scale) => double.IsFinite(scale) && Math.Abs(scale - 1.0) > 1e-12;

    private static string GetValueHeader(double scale) =>
        IsScaled(scale)
            ? $"缩放值 (×{scale.ToString("G6", CultureInfo.InvariantCulture)})"
            : "原始值";

    private static string NormalizeChartColorHex(string? colorHex)
    {
        var hex = (colorHex ?? string.Empty).Trim().TrimStart('#');
        if (hex.Length == 8) hex = hex[2..];
        if (hex.Length == 6 && hex.All(Uri.IsHexDigit))
            return hex.ToUpperInvariant();
        return "E87919";
    }

    private static string QuoteSheetName(string title) =>
        "'" + title.Replace("'", "''", StringComparison.Ordinal) + "'";

    private static void WriteXlsxWorkbook(string tempPath, List<SheetSpec> sheets, CancellationToken cancellationToken)
    {
        using var fs = File.Create(tempPath);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);

        WriteTextEntry(zip, "[Content_Types].xml", BuildContentTypesXml(sheets.Count, includeCharts: true));
        WriteTextEntry(zip, "_rels/.rels",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
            "</Relationships>");
        WriteTextEntry(zip, "xl/styles.xml", BuildStylesXml());

        var wb = new StringBuilder();
        wb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        wb.Append("<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets>");
        for (var i = 0; i < sheets.Count; i++)
            wb.Append($"<sheet name=\"{EscapeXml(sheets[i].Title)}\" sheetId=\"{i + 1}\" r:id=\"rId{i + 1}\"/>");
        wb.Append("</sheets></workbook>");
        WriteTextEntry(zip, "xl/workbook.xml", wb.ToString());

        var rels = new StringBuilder();
        rels.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        rels.Append("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
        for (var i = 0; i < sheets.Count; i++)
            rels.Append($"<Relationship Id=\"rId{i + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet{i + 1}.xml\"/>");
        rels.Append($"<Relationship Id=\"rId{sheets.Count + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>");
        rels.Append("</Relationships>");
        WriteTextEntry(zip, "xl/_rels/workbook.xml.rels", rels.ToString());

        for (var i = 0; i < sheets.Count; i++)
        {
            var sheetNumber = i + 1;
            var spec = sheets[i];
            var xHeader = spec.UsePointAxis ? "采样点数" : "采样时间 (s)";
            var yHeader = GetValueHeader(spec.Scale);
            var maxRows = Math.Min(spec.Points.Count, 1_048_574);
            var lastRow = maxRows + 2;

            var entry = zip.CreateEntry($"xl/worksheets/sheet{sheetNumber}.xml", CompressionLevel.Fastest);
            using (var sw = new StreamWriter(entry.Open(), new UTF8Encoding(false), 65_536))
            {
                sw.Write("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
                sw.Write("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">");
                sw.Write("<sheetViews><sheetView workbookViewId=\"0\"><pane ySplit=\"2\" topLeftCell=\"A3\" activePane=\"bottomLeft\" state=\"frozen\"/></sheetView></sheetViews>");
                sw.Write("<cols><col min=\"1\" max=\"1\" width=\"18\" customWidth=\"1\"/><col min=\"2\" max=\"2\" width=\"24\" customWidth=\"1\"/></cols>");
                sw.Write("<sheetData>");
                sw.Write("<row r=\"1\">");
                WriteInlineStringCell(sw, "A1", "变量", 1);
                WriteInlineStringCell(sw, "B1", spec.VariableName, 1);
                sw.Write("</row>");
                sw.Write("<row r=\"2\">");
                WriteInlineStringCell(sw, "A2", xHeader, 1);
                WriteInlineStringCell(sw, "B2", yHeader, 1);
                sw.Write("</row>");

                for (var p = 0; p < maxRows; p++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var (elapsed, value) = spec.Points[p];
                    var r = p + 3;
                    sw.Write($"<row r=\"{r}\">");
                    WriteNumberCell(sw, $"A{r}", elapsed);
                    if (Math.Abs(value) >= 1e15)
                        WriteInlineStringCell(sw, $"B{r}", value.ToString("G17", CultureInfo.InvariantCulture));
                    else
                        WriteNumberCell(sw, $"B{r}", value);
                    sw.Write("</row>");
                }
                sw.Write("</sheetData>");
                sw.Write("<drawing r:id=\"rId1\"/>");
                sw.Write("</worksheet>");
            }

            WriteTextEntry(zip, $"xl/worksheets/_rels/sheet{sheetNumber}.xml.rels",
                "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                $"<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/drawing\" Target=\"../drawings/drawing{sheetNumber}.xml\"/>" +
                "</Relationships>");

            WriteTextEntry(zip, $"xl/drawings/drawing{sheetNumber}.xml", BuildChartDrawingXml(spec.VariableName, sheetNumber));
            WriteTextEntry(zip, $"xl/drawings/_rels/drawing{sheetNumber}.xml.rels",
                "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                $"<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/chart\" Target=\"../charts/chart{sheetNumber}.xml\"/>" +
                "</Relationships>");

            WriteTextEntry(zip, $"xl/charts/chart{sheetNumber}.xml", BuildLineChartXml(spec, xHeader, yHeader, lastRow));
        }
    }

    private static string BuildChartDrawingXml(string variableName, int chartIndex) =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<xdr:wsDr xmlns:xdr=\"http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\">" +
        "<xdr:twoCellAnchor>" +
        "<xdr:from><xdr:col>4</xdr:col><xdr:colOff>0</xdr:colOff><xdr:row>2</xdr:row><xdr:rowOff>0</xdr:rowOff></xdr:from>" +
        "<xdr:to><xdr:col>16</xdr:col><xdr:colOff>0</xdr:colOff><xdr:row>26</xdr:row><xdr:rowOff>0</xdr:rowOff></xdr:to>" +
        "<xdr:graphicFrame macro=\"\">" +
        "<xdr:nvGraphicFramePr>" +
        $"<xdr:cNvPr id=\"{chartIndex + 1}\" name=\"图表 {EscapeXml(variableName)}\"/>" +
        "<xdr:cNvGraphicFramePr/>" +
        "</xdr:nvGraphicFramePr>" +
        "<xdr:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"0\" cy=\"0\"/></xdr:xfrm>" +
        "<a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/chart\">" +
        "<c:chart xmlns:c=\"http://schemas.openxmlformats.org/drawingml/2006/chart\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" r:id=\"rId1\"/>" +
        "</a:graphicData></a:graphic>" +
        "</xdr:graphicFrame>" +
        "<xdr:clientData/>" +
        "</xdr:twoCellAnchor>" +
        "</xdr:wsDr>";

    private static string BuildLineChartXml(SheetSpec spec, string xHeader, string yHeader, int lastRow)
    {
        var sheetRef = QuoteSheetName(spec.Title);
        var colorHex = NormalizeChartColorHex(spec.ColorHex);
        var escapedTitle = EscapeXml(spec.VariableName);
        var escapedXHeader = EscapeXml(xHeader);
        var escapedYHeader = EscapeXml(yHeader);
        var escapedSheetRef = EscapeXml(sheetRef);

        return
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<c:chartSpace xmlns:c=\"http://schemas.openxmlformats.org/drawingml/2006/chart\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">" +
            "<c:lang val=\"zh-CN\"/>" +
            "<c:roundedCorners val=\"0\"/>" +
            "<c:chart>" +
            "<c:title>" +
            "<c:tx><c:rich><a:bodyPr/><a:lstStyle/><a:p><a:pPr><a:defRPr sz=\"1400\" b=\"1\"/></a:pPr><a:r><a:rPr lang=\"zh-CN\" sz=\"1400\" b=\"1\"/><a:t>" +
            escapedTitle +
            "</a:t></a:r></a:p></c:rich></c:tx>" +
            "<c:layout/><c:overlay val=\"0\"/>" +
            "</c:title>" +
            "<c:autoTitleDeleted val=\"0\"/>" +
            "<c:plotArea>" +
            "<c:layout/>" +
            "<c:lineChart>" +
            "<c:grouping val=\"standard\"/>" +
            "<c:varyColors val=\"0\"/>" +
            "<c:ser>" +
            "<c:idx val=\"0\"/><c:order val=\"0\"/>" +
            $"<c:tx><c:strRef><c:f>{escapedSheetRef}!$B$1</c:f></c:strRef></c:tx>" +
            $"<c:spPr><a:ln w=\"22225\"><a:solidFill><a:srgbClr val=\"{colorHex}\"/></a:solidFill></a:ln></c:spPr>" +
            "<c:marker><c:symbol val=\"none\"/></c:marker>" +
            $"<c:cat><c:numRef><c:f>{escapedSheetRef}!$A$3:$A${lastRow}</c:f></c:numRef></c:cat>" +
            $"<c:val><c:numRef><c:f>{escapedSheetRef}!$B$3:$B${lastRow}</c:f></c:numRef></c:val>" +
            "<c:smooth val=\"0\"/>" +
            "</c:ser>" +
            "<c:axId val=\"1\"/><c:axId val=\"2\"/>" +
            "</c:lineChart>" +
            "<c:catAx>" +
            "<c:axId val=\"1\"/><c:scaling><c:orientation val=\"minMax\"/></c:scaling>" +
            "<c:delete val=\"0\"/><c:axPos val=\"b\"/>" +
            "<c:title><c:tx><c:rich><a:bodyPr/><a:lstStyle/><a:p><a:pPr><a:defRPr sz=\"1000\"/></a:pPr><a:r><a:rPr lang=\"zh-CN\" sz=\"1000\"/><a:t>" +
            escapedXHeader +
            "</a:t></a:r></a:p></c:rich></c:tx><c:layout/><c:overlay val=\"0\"/></c:title>" +
            "<c:majorTickMark val=\"none\"/><c:minorTickMark val=\"none\"/><c:tickLblPos val=\"low\"/>" +
            "<c:spPr><a:noFill/><a:ln w=\"9525\" cap=\"flat\" cmpd=\"sng\" algn=\"ctr\"><a:solidFill><a:srgbClr val=\"D9D9D9\"/></a:solidFill></a:ln></c:spPr>" +
            "<c:crossAx val=\"2\"/><c:crosses val=\"autoZero\"/><c:auto val=\"1\"/><c:lblAlgn val=\"ctr\"/><c:lblOffset val=\"100\"/>" +
            "</c:catAx>" +
            "<c:valAx>" +
            "<c:axId val=\"2\"/><c:scaling><c:orientation val=\"minMax\"/></c:scaling>" +
            "<c:delete val=\"0\"/><c:axPos val=\"l\"/><c:majorGridlines><c:spPr><a:ln w=\"9525\"><a:solidFill><a:srgbClr val=\"D9D9D9\"/></a:solidFill><a:prstDash val=\"dash\"/></a:ln></c:spPr></c:majorGridlines>" +
            "<c:title><c:tx><c:rich><a:bodyPr/><a:lstStyle/><a:p><a:pPr><a:defRPr sz=\"1000\"/></a:pPr><a:r><a:rPr lang=\"zh-CN\" sz=\"1000\"/><a:t>" +
            escapedYHeader +
            "</a:t></a:r></a:p></c:rich></c:tx><c:layout/><c:overlay val=\"0\"/></c:title>" +
            "<c:majorTickMark val=\"none\"/><c:minorTickMark val=\"none\"/><c:tickLblPos val=\"nextTo\"/>" +
            "<c:spPr><a:noFill/><a:ln w=\"9525\" cap=\"flat\" cmpd=\"sng\" algn=\"ctr\"><a:solidFill><a:srgbClr val=\"D9D9D9\"/></a:solidFill></a:ln></c:spPr>" +
            "<c:crossAx val=\"1\"/><c:crosses val=\"autoZero\"/><c:crossBetween val=\"between\"/>" +
            "</c:valAx>" +
            "<c:spPr><a:noFill/><a:ln><a:noFill/></a:ln></c:spPr>" +
            "</c:plotArea>" +
            "<c:plotVisOnly val=\"1\"/><c:dispBlanksAs val=\"gap\"/>" +
            "</c:chart>" +
            "<c:spPr><a:solidFill><a:srgbClr val=\"FFFFFF\"/></a:solidFill><a:ln w=\"9525\" cap=\"flat\" cmpd=\"sng\" algn=\"ctr\"><a:solidFill><a:srgbClr val=\"D9D9D9\"/></a:solidFill></a:ln></c:spPr>" +
            "</c:chartSpace>";
    }

    private static void WriteRawPackageMeta(ZipArchive zip)
    {
        WriteTextEntry(zip, "[Content_Types].xml", BuildContentTypesXml(1));
        WriteTextEntry(zip, "_rels/.rels",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
            "</Relationships>");
        WriteTextEntry(zip, "xl/styles.xml", BuildStylesXml());
        WriteTextEntry(zip, "xl/workbook.xml",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">" +
            "<sheets><sheet name=\"CAN原始数据\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
        WriteTextEntry(zip, "xl/_rels/workbook.xml.rels",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/>" +
            "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>" +
            "</Relationships>");
    }

    private static string BuildContentTypesXml(int sheetCount, bool includeCharts = false)
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        sb.Append("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">");
        sb.Append("<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>");
        sb.Append("<Default Extension=\"xml\" ContentType=\"application/xml\"/>");
        sb.Append("<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>");
        sb.Append("<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>");
        for (var i = 0; i < sheetCount; i++)
        {
            sb.Append($"<Override PartName=\"/xl/worksheets/sheet{i + 1}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>");
            if (includeCharts)
            {
                sb.Append($"<Override PartName=\"/xl/drawings/drawing{i + 1}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.drawing+xml\"/>");
                sb.Append($"<Override PartName=\"/xl/charts/chart{i + 1}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.drawingml.chart+xml\"/>");
            }
        }
        sb.Append("</Types>");
        return sb.ToString();
    }

    private static string BuildStylesXml() =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">" +
        "<fonts count=\"2\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font><font><b/><sz val=\"11\"/><name val=\"Calibri\"/></font></fonts>" +
        "<fills count=\"3\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill><fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFDDEBFA\"/></patternFill></fill></fills>" +
        "<borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders>" +
        "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
        "<cellXfs count=\"2\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/><xf numFmtId=\"0\" fontId=\"1\" fillId=\"2\" borderId=\"0\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\"/></cellXfs>" +
        "</styleSheet>";

    private static void WriteTextEntry(ZipArchive zip, string entryName, string content)
    {
        var entry = zip.CreateEntry(entryName, CompressionLevel.Fastest);
        using var sw = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        sw.Write(content);
    }

    private static void WriteInlineStringCell(StreamWriter sw, string cellRef, string text, int styleIndex = 0)
    {
        var styleAttr = styleIndex > 0 ? $" s=\"{styleIndex}\"" : string.Empty;
        sw.Write($"<c r=\"{cellRef}\" t=\"inlineStr\"{styleAttr}><is><t>{EscapeXml(text)}</t></is></c>");
    }

    private static void WriteNumberCell(StreamWriter sw, string cellRef, double value)
    {
        if (!double.IsFinite(value)) return;
        sw.Write($"<c r=\"{cellRef}\"><v>{value.ToString("G15", CultureInfo.InvariantCulture)}</v></c>");
    }

    private static string EscapeXml(string value) =>
        value.Replace("&", "&amp;", StringComparison.Ordinal)
             .Replace("<", "&lt;", StringComparison.Ordinal)
             .Replace(">", "&gt;", StringComparison.Ordinal)
             .Replace("\"", "&quot;", StringComparison.Ordinal)
             .Replace("'", "&apos;", StringComparison.Ordinal);

    private static string EscapeCsv(string value) =>
        value.IndexOfAny([',', '"', '\r', '\n']) >= 0
            ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
            : value;

    private static string MakeUniqueSheetName(string name, HashSet<string> usedNames)
    {
        var cleaned = InvalidSheetCharsRegex().Replace(name, "_").Trim(' ', '\'');
        if (cleaned.Length == 0) cleaned = "曲线";
        var title = cleaned.Length > 31 ? cleaned[..31].TrimEnd('\'') : cleaned;
        var suffix = 2;
        while (!usedNames.Add(title))
        {
            var tag = $" ({suffix++})";
            var maxBase = Math.Max(1, 31 - tag.Length);
            title = (cleaned.Length > maxBase ? cleaned[..maxBase] : cleaned) + tag;
        }
        return title;
    }

    [GeneratedRegex(@"[\[\]:*?/\\\x00-\x1f]")]
    private static partial Regex InvalidSheetCharsRegex();
}
