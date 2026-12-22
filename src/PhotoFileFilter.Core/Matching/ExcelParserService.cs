using System.Globalization;
using System.IO;
using System.Text;
using ExcelDataReader;

namespace PhotoFileFilter.Core;

public sealed record ExcelColumnInfo(int Index, string Letter, string Header, string SampleValue, bool IsRecommended);

public sealed record ExcelSheetInfo(string Name, int Index, IReadOnlyList<ExcelColumnInfo> Columns, int? RecommendedColumnIndex, bool HasHeaderRow);

public sealed record ExcelWorkbookInfo(IReadOnlyList<ExcelSheetInfo> Sheets)
{
    public ExcelSheetInfo? DefaultSheet => Sheets.FirstOrDefault();
}

public sealed class ExcelParserService
{
    static ExcelParserService()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    private static readonly HashSet<string> NegativeHeaderKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "stt", "no", "no.", "#", "id", "index", "ghi chú", "ghi chu", "note", "notes",
        "nhận xét", "nhan xet", "yêu cầu", "yeu cau", "số lượng", "so luong", "size",
        "kích thước", "kich thuoc", "status", "trạng thái", "trang thai", "date", "ngày",
        "ngay", "time", "giờ", "gio", "giá", "gia", "tiền", "tien", "price", "cost", "total"
    };

    private static readonly HashSet<string> PositiveHeaderKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "tên", "ten", "file", "filename", "file name", "tên file", "ten file", "tên ảnh",
        "ten anh", "tên hình", "ten hinh", "photo", "photos", "photo name", "ảnh", "anh",
        "hình", "hinh", "image", "images", "code", "mã", "ma", "mã ảnh", "ma anh",
        "picture", "pictures", "ảnh chọn", "anh chon", "chọn", "chon", "selected"
    };

    private static readonly string[] CommonPhotoPrefixes =
    [
        "IMG_", "DSC_", "_DSC", "FILE", "PIC_", "SAM_", "DJI_", "MOV_", "PXL_", "CANON", "NIKON", "SONY"
    ];

    private static readonly HashSet<string> PhotoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".tif", ".tiff", ".heic", ".arw", ".cr2", ".cr3", ".nef",
        ".raf", ".orf", ".rw2", ".dng", ".raw"
    };

    public static bool IsExcelFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var ext = Path.GetExtension(path);
        return string.Equals(ext, ".xlsx", StringComparison.OrdinalIgnoreCase)
            || string.Equals(ext, ".xls", StringComparison.OrdinalIgnoreCase)
            || string.Equals(ext, ".xlsb", StringComparison.OrdinalIgnoreCase);
    }

    public static string GetColumnLetter(int columnIndex)
    {
        var dividend = columnIndex + 1;
        var columnLetter = string.Empty;
        while (dividend > 0)
        {
            var modulo = (dividend - 1) % 26;
            columnLetter = (char)('A' + modulo) + columnLetter;
            dividend = (dividend - modulo) / 26;
        }
        return columnLetter;
    }

    public ExcelWorkbookInfo Inspect(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("File not found", path);

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = ExcelReaderFactory.CreateReader(stream);

        var sheets = new List<ExcelSheetInfo>();
        var sheetIndex = 0;

        do
        {
            var sheetName = string.IsNullOrWhiteSpace(reader.Name) ? $"Sheet{sheetIndex + 1}" : reader.Name;
            var sampleRows = new List<List<string>>();

            while (reader.Read() && sampleRows.Count < 30)
            {
                var row = new List<string>();
                for (var i = 0; i < reader.FieldCount; i++)
                {
                    row.Add(FormatRawValue(reader.GetValue(i)));
                }
                if (row.Any(cell => !string.IsNullOrWhiteSpace(cell)))
                {
                    sampleRows.Add(row);
                }
            }

            var fieldCount = sampleRows.Count > 0 ? sampleRows.Max(r => r.Count) : reader.FieldCount;
            if (fieldCount == 0 && sampleRows.Count == 0)
            {
                sheets.Add(new ExcelSheetInfo(sheetName, sheetIndex++, [], null, false));
                continue;
            }

            var firstRow = sampleRows.FirstOrDefault();
            var hasHeaderRow = false;
            if (firstRow != null)
            {
                hasHeaderRow = firstRow.Any(cell =>
                    PositiveHeaderKeywords.Contains(cell.Trim()) || NegativeHeaderKeywords.Contains(cell.Trim()));

                if (!hasHeaderRow && sampleRows.Count > 1)
                {
                    var row0HasPhoto = firstRow.Any(IsLikelyPhotoName);
                    var row1HasPhoto = sampleRows[1].Any(IsLikelyPhotoName);
                    if (!row0HasPhoto && row1HasPhoto)
                    {
                        hasHeaderRow = true;
                    }
                }
            }

            var columnScores = new int[fieldCount];
            var columnHeaders = new string[fieldCount];
            var sampleValues = new string[fieldCount];

            for (var c = 0; c < fieldCount; c++)
            {
                var letter = GetColumnLetter(c);
                var header = "";
                if (hasHeaderRow && firstRow != null && c < firstRow.Count)
                {
                    header = firstRow[c].Trim();
                }
                columnHeaders[c] = header;

                var dataRowsStart = hasHeaderRow ? 1 : 0;
                for (var r = dataRowsStart; r < sampleRows.Count; r++)
                {
                    if (c >= sampleRows[r].Count) continue;
                    var cell = sampleRows[r][c].Trim();
                    if (string.IsNullOrWhiteSpace(cell)) continue;

                    if (string.IsNullOrWhiteSpace(sampleValues[c]))
                    {
                        sampleValues[c] = cell;
                    }

                    if (PhotoExtensions.Contains(Path.GetExtension(cell)))
                    {
                        columnScores[c] += 25;
                    }
                    else if (CommonPhotoPrefixes.Any(p => cell.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
                    {
                        columnScores[c] += 20;
                    }
                    else if (cell.Length is >= 3 and <= 25 && !cell.Contains(' ') && cell.Any(char.IsDigit))
                    {
                        columnScores[c] += 8;
                    }
                    else if (cell.Contains(' ') && cell.Length > 30)
                    {
                        columnScores[c] -= 15;
                    }
                }

                if (!string.IsNullOrWhiteSpace(header))
                {
                    if (PositiveHeaderKeywords.Contains(header) || PositiveHeaderKeywords.Any(k => header.Contains(k, StringComparison.OrdinalIgnoreCase)))
                    {
                        columnScores[c] += 100;
                    }
                    else if (NegativeHeaderKeywords.Contains(header) || NegativeHeaderKeywords.Any(k => header.Contains(k, StringComparison.OrdinalIgnoreCase)))
                    {
                        columnScores[c] -= 100;
                    }
                }
            }

            int? recommendedCol = null;
            var maxScore = 0;
            for (var c = 0; c < fieldCount; c++)
            {
                if (columnScores[c] > maxScore)
                {
                    maxScore = columnScores[c];
                    recommendedCol = c;
                }
            }

            var columns = new List<ExcelColumnInfo>();
            for (var c = 0; c < fieldCount; c++)
            {
                var letter = GetColumnLetter(c);
                var isRec = recommendedCol.HasValue && recommendedCol.Value == c;
                columns.Add(new ExcelColumnInfo(c, letter, columnHeaders[c], sampleValues[c] ?? "", isRec));
            }

            sheets.Add(new ExcelSheetInfo(sheetName, sheetIndex++, columns, recommendedCol, hasHeaderRow));
        } while (reader.NextResult());

        return new ExcelWorkbookInfo(sheets);
    }

    public async Task<ExcelWorkbookInfo> InspectAsync(string path, CancellationToken token = default)
    {
        return await Task.Run(() => Inspect(path), token);
    }

    public async Task<ParseResult> ReadAsync(string path, ParseOptions options, CancellationToken token = default)
    {
        return await Task.Run(() => Read(path, options), token);
    }

    public ParseResult Read(string path, ParseOptions options)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("File not found", path);

        var separators = new List<char>();
        if (options.Comma) separators.Add(',');
        if (options.Space) separators.AddRange([' ', '\t']);
        if (options.NewLine) separators.AddRange(['\r', '\n']);
        var sepArray = separators.ToArray();

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new List<string>();
        var duplicates = 0;

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = ExcelReaderFactory.CreateReader(stream);

        do
        {
            var sheetName = reader.Name;
            if (!string.IsNullOrWhiteSpace(options.SheetName) &&
                !string.Equals(options.SheetName, "all", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(options.SheetName, sheetName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var rowIndex = 0;
            while (reader.Read())
            {
                if (rowIndex == 0 && options.SkipHeaderRow)
                {
                    rowIndex++;
                    continue;
                }
                rowIndex++;

                if (options.ColumnIndex.HasValue)
                {
                    var col = options.ColumnIndex.Value;
                    if (col >= 0 && col < reader.FieldCount)
                    {
                        ExtractFromCell(reader.GetValue(col), sepArray, options.IgnoreExtension, names, seen, ref duplicates, isTargetColumn: true);
                    }
                }
                else
                {
                    for (var c = 0; c < reader.FieldCount; c++)
                    {
                        ExtractFromCell(reader.GetValue(c), sepArray, options.IgnoreExtension, names, seen, ref duplicates, isTargetColumn: false);
                    }
                }
            }
        } while (reader.NextResult());

        if (names.Count == 0)
        {
            throw new ArgumentException("The Excel file does not contain any valid filenames.");
        }

        return new ParseResult(names, duplicates);
    }

    private static void ExtractFromCell(
        object? rawValue,
        char[] separators,
        bool ignoreExtension,
        List<string> names,
        HashSet<string> seen,
        ref int duplicates,
        bool isTargetColumn)
    {
        if (rawValue == null || rawValue is DBNull) return;
        if (rawValue is bool || rawValue is DateTime) return;

        var text = FormatRawValue(rawValue).Trim();
        if (text.Length == 0) return;

        string[] parts;
        if (separators.Length > 0 && text.IndexOfAny(separators) >= 0)
        {
            parts = text.Split(separators, StringSplitOptions.RemoveEmptyEntries);
        }
        else
        {
            parts = [text];
        }

        foreach (var part in parts)
        {
            var name = part.Trim().Trim('"', '\'').Trim();
            if (name.Length == 0) continue;
            if (name.Length > 255) continue;

            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name is "." or "..")
            {
                if (isTargetColumn)
                {
                    throw new ArgumentException($"Invalid name: {name}. The list must contain filenames, not paths or invalid characters.");
                }
                continue;
            }

            if (ignoreExtension)
            {
                name = Path.GetFileNameWithoutExtension(name);
            }

            if (string.IsNullOrWhiteSpace(name))
            {
                if (isTargetColumn)
                {
                    throw new ArgumentException("The list contains an empty filename after removing its extension.");
                }
                continue;
            }

            if (seen.Add(name))
            {
                names.Add(name);
            }
            else
            {
                duplicates++;
            }
        }
    }

    private static string FormatRawValue(object? rawValue)
    {
        if (rawValue == null || rawValue is DBNull) return "";
        if (rawValue is bool || rawValue is DateTime) return "";

        if (rawValue is double d)
        {
            if (double.IsNaN(d) || double.IsInfinity(d)) return "";
            return Math.Abs(d - Math.Round(d)) < 1e-9
                ? ((long)Math.Round(d)).ToString(CultureInfo.InvariantCulture)
                : d.ToString(CultureInfo.InvariantCulture);
        }

        if (rawValue is float f)
        {
            if (float.IsNaN(f) || float.IsInfinity(f)) return "";
            return Math.Abs(f - Math.Round(f)) < 1e-9
                ? ((long)Math.Round(f)).ToString(CultureInfo.InvariantCulture)
                : f.ToString(CultureInfo.InvariantCulture);
        }

        return rawValue.ToString() ?? "";
    }

    private static bool IsLikelyPhotoName(string value)
    {
        var trimmed = value.Trim();
        if (trimmed.Length == 0) return false;
        if (PhotoExtensions.Contains(Path.GetExtension(trimmed))) return true;
        if (CommonPhotoPrefixes.Any(p => trimmed.StartsWith(p, StringComparison.OrdinalIgnoreCase))) return true;
        return false;
    }
}
