using System.IO;
using PhotoFileFilter.Core;
using PhotoFileFilter.Features.Review.Models;
using PhotoFileFilter.Features.Review.Services;
using PhotoFileFilter.Shared.Services;

namespace PhotoFileFilter.Features.Review.ViewModels;

public sealed partial class ReviewViewModel
{
    private sealed class PhotoResults : System.Collections.ObjectModel.ObservableCollection<ReviewPhoto>
    {
        public void Replace(IEnumerable<ReviewPhoto> values)
        {
            CheckReentrancy();
            Items.Clear();
            foreach (var photo in values) Items.Add(photo);
            OnPropertyChanged(new(nameof(Count)));
            OnPropertyChanged(new("Item[]"));
            OnCollectionChanged(new(System.Collections.Specialized.NotifyCollectionChangedAction.Reset));
        }
    }

    private string _search = "", _numberInput = "";
    private int _kind, _order;
    private HashSet<int>? _numbers;
    private int[] _missing = [];
    private bool _invalidNumbers;
    private readonly HashSet<ReviewPhoto> _hiddenPartners = [];

    public string[] FileKinds => LanguageService.Texts("All formats", "Group RAW + JPEG", "RAW only", "JPEG only", "Other formats");
    public string[] SortOrders => LanguageService.Texts("Folder / name", "Filename A–Z", "Highest rating", "Last modified", "Largest first", "File number");
    public string SearchText
    {
        get => _search;
        set { if (_search != value) { _search = value; Notify(); ApplyFilter(); } }
    }
    public int FileKind
    {
        get => _kind;
        set
        {
            if (value < 0 || !Set(ref _kind, value)) return;
            var focus = CurrentPhoto;
            RebuildPairs();
            ApplyFilter(focus != null && _hiddenPartners.Contains(focus) ? focus.Partner : focus);
        }
    }
    public int SortOrder
    {
        get => _order;
        set { if (value >= 0 && Set(ref _order, value)) ApplyFilter(); }
    }

    public string NumberInput
    {
        get => _numberInput;
        set
        {
            if (_numberInput == value) return;
            _numberInput = value;
            Notify();
            _numbers = null;
            _invalidNumbers = false;
            if (!string.IsNullOrWhiteSpace(value))
            {
                _invalidNumbers = !CustomerNumbers.TryParse(value, out var parsed);
                _numbers = parsed;
            }
            ApplyFilter();
        }
    }

    public bool CanCopyMissing => _missing.Length > 0;
    public void CopyMissing() => Guard(() => _dialogs.CopyText(string.Join(", ", _missing)));
    public string NumberSummary => _invalidNumbers ? LanguageService.Text("Use numbers or ranges, up to 20,000 entries.")
        : _numbers == null ? "" : LanguageService.IsVietnamese
        ? $"Khớp {_numbers.Count - _missing.Length}/{_numbers.Count} số · thiếu {_missing.Length}"
        : $"{_numbers.Count - _missing.Length}/{_numbers.Count} numbers found · {_missing.Length} missing";

    private void RebuildPairs()
    {
        foreach (var raw in _hiddenPartners)
        {
            raw.Partner!.Partner = null;
            raw.Partner = null;
        }
        _hiddenPartners.Clear();
        if (FileKind != 1) return;
        // Only group an unambiguous one-to-one pair within the same directory.
        foreach (var group in Photos.Where(p => p.IsJpeg || p.IsRaw)
                     .GroupBy(p => Path.ChangeExtension(p.FullPath, null), StringComparer.OrdinalIgnoreCase))
        {
            if (group.Count() != 2 || group.First().IsRaw == group.Last().IsRaw) continue;
            var raw = group.First(p => p.IsRaw);
            var jpeg = group.First(p => p.IsJpeg);
            raw.Partner = jpeg;
            jpeg.Partner = raw;
            _hiddenPartners.Add(raw);
        }
    }

    private static IEnumerable<ReviewPhoto> ExpandPairs(IEnumerable<ReviewPhoto> photos)
    {
        foreach (var photo in photos)
        {
            yield return photo;
            if (photo.Partner != null) yield return photo.Partner;
        }
    }

    private bool MatchesFilter(ReviewPhoto p)
    {
        if (_hiddenPartners.Contains(p)) return false;
        if (FileKind switch { 2 => !p.IsRaw, 3 => !p.IsJpeg, 4 => p.IsRaw || p.IsJpeg, _ => false }) return false;
        if (_numbers != null && (p.Number is not int id || !_numbers.Contains(id))) return false;
        bool Matches(ReviewPhoto file) => MatchesMark(file) && file.Name.Contains(_search.Trim(), StringComparison.OrdinalIgnoreCase);
        return Matches(p) || (p.Partner != null && Matches(p.Partner));
    }

    private IEnumerable<ReviewPhoto> Query()
    {
        var matches = Photos.Where(MatchesFilter);
        return SortOrder switch
        {
            1 => matches.OrderBy(p => p.Name, NaturalNameComparer.Instance),
            2 => matches.OrderByDescending(p => Math.Max(p.Rating, p.Partner?.Rating ?? 0)),
            3 => matches.OrderByDescending(p => p.LastWriteUtc),
            4 => matches.OrderByDescending(p => p.Size),
            5 => matches.OrderBy(p => p.Number ?? int.MaxValue),
            _ => matches
        };
    }

    private void ResetQuery()
    {
        _filterIndex = _kind = _order = 0;
        _search = _numberInput = "";
        _numbers = null;
        _invalidNumbers = false;
        RebuildPairs();
        Notify(nameof(FilterIndex)); Notify(nameof(SearchText)); Notify(nameof(NumberInput));
        Notify(nameof(FileKind)); Notify(nameof(SortOrder));
    }

    private void UpdateNumberSummary()
    {
        _missing = _numbers?.Except(FilteredPhotos.Select(p => p.Number.GetValueOrDefault())).Order().ToArray() ?? [];
        Notify(nameof(NumberSummary));
        Notify(nameof(CanCopyMissing));
    }
}
