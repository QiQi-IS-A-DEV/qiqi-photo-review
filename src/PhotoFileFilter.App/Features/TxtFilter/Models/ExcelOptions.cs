namespace PhotoFileFilter.Features.TxtFilter.Models;

public sealed record ExcelSheetItem(string? Name, string DisplayName);
public sealed record ExcelColumnItem(int? Index, string DisplayName);
