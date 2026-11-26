using System.Globalization;
using System.Text;
using System.Xml;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace PrintMerkez.Web.Services;

public sealed record ExportTable(string Name, string[] Headers, IEnumerable<object?[]> Rows, int[]? MoneyColumns = null);

public static class TabularExport
{
    public const string XlsxContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    public static byte[] Csv(ExportTable table)
    {
        static string Cell(object? value)
        {
            var text = value is IFormattable number ? number.ToString(null, Turkish) : value?.ToString() ?? "";
            if ("=+-@\t\r\n".Contains(text.TrimStart().FirstOrDefault()) && value is string)
                text = "'" + text;
            return "\"" + text.Replace("\"", "\"\"") + "\"";
        }
        var csv = new StringBuilder();
        csv.AppendLine(string.Join(';', table.Headers.Select(h => Cell(h))));
        foreach (var row in table.Rows) csv.AppendLine(string.Join(';', row.Select(Cell)));
        return Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv.ToString())).ToArray();
    }

    public static byte[] Xlsx(params ExportTable[] tables)
    {
        using var stream = new MemoryStream();
        using (var document = SpreadsheetDocument.Create(stream, SpreadsheetDocumentType.Workbook))
        {
            var workbook = document.AddWorkbookPart();
            workbook.Workbook = new Workbook();
            var styles = workbook.AddNewPart<WorkbookStylesPart>();
            styles.Stylesheet = new Stylesheet(
                new Fonts(new Font(), new Font(new Bold())),
                new Fills(new Fill(new PatternFill { PatternType = PatternValues.None }),
                    new Fill(new PatternFill { PatternType = PatternValues.Gray125 })),
                new Borders(new Border()),
                new CellStyleFormats(new CellFormat()),
                new CellFormats(new CellFormat(), new CellFormat { FontId = 1, ApplyFont = true },
                    new CellFormat { NumberFormatId = 4, ApplyNumberFormat = true }));
            var sheets = workbook.Workbook.AppendChild(new Sheets());
            for (var i = 0; i < tables.Length; i++)
            {
                var table = tables[i];
                var part = workbook.AddNewPart<WorksheetPart>();
                var data = new SheetData();
                var views = new SheetViews(new SheetView(new Pane
                {
                    VerticalSplit = 1, TopLeftCell = "A2", ActivePane = PaneValues.BottomLeft,
                    State = PaneStateValues.Frozen
                }) { WorkbookViewId = 0 });
                var columns = new Columns();
                for (var c = 0; c < table.Headers.Length; c++)
                    columns.Append(new Column { Min = (uint)c + 1, Max = (uint)c + 1,
                        Width = Math.Clamp(table.Headers[c].Length + 4, 18, 42), CustomWidth = true });
                part.Worksheet = new Worksheet(views, columns, data);
                void AddRow(object?[] values, bool header = false)
                {
                    var row = new Row { RowIndex = (uint)data.ChildElements.Count + 1 };
                    for (var c = 0; c < values.Length; c++)
                    {
                        var value = values[c];
                        var cell = new Cell { CellReference = ColumnName(c) + row.RowIndex,
                            StyleIndex = header ? 1U : table.MoneyColumns?.Contains(c) == true ? 2U : 0U };
                        if (value is int or long or decimal)
                        {
                            cell.DataType = CellValues.Number;
                            cell.CellValue = new CellValue(((IFormattable)value).ToString(null, CultureInfo.InvariantCulture));
                        }
                        else if (value is not null)
                        {
                            // Inline text is never interpreted as a formula, even when it starts with '='.
                            cell.DataType = CellValues.InlineString;
                            var safe = new string(value.ToString()!.Where(XmlConvert.IsXmlChar).ToArray());
                            cell.InlineString = new InlineString(new Text(safe) { Space = SpaceProcessingModeValues.Preserve });
                        }
                        row.Append(cell);
                    }
                    data.Append(row);
                }
                AddRow(table.Headers.Cast<object?>().ToArray(), true);
                foreach (var row in table.Rows) AddRow(row);
                part.Worksheet.Append(new AutoFilter { Reference = $"A1:{ColumnName(table.Headers.Length - 1)}{data.ChildElements.Count}" });
                sheets.Append(new Sheet { Id = workbook.GetIdOfPart(part), SheetId = (uint)i + 1, Name = table.Name });
            }
        }
        return stream.ToArray();
    }

    private static string ColumnName(int index)
    {
        var name = "";
        for (index++; index > 0; index = (index - 1) / 26) name = (char)('A' + (index - 1) % 26) + name;
        return name;
    }
}
