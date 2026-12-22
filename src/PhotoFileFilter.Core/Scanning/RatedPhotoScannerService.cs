namespace PhotoFileFilter.Core;

/// <summary>
/// Scans a source photo folder for images that have been star-rated in-camera (or via XMP/EXIF),
/// optionally matching same-name RAW/JPG pairs so photographers can extract keepers directly.
/// </summary>
public sealed class RatedPhotoScannerService
{
    public static readonly HashSet<string> SupportedPhotoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".tif", ".tiff", ".heic",
        ".arw", ".cr2", ".cr3", ".nef", ".raf", ".orf", ".rw2", ".dng"
    };

    public ScanResult Scan(RatedScanOptions options, IProgress<OperationProgress>? progress, CancellationToken token)
    {
        if (!Directory.Exists(options.SourceFolder))
            throw new DirectoryNotFoundException("The source folder does not exist.");
        if (options.Extensions.Count == 0)
            throw new ArgumentException("At least one file type is required.");

        var minRating = Math.Clamp(options.MinimumRating, 1, 5);
        var source = PathSafety.Normalize(options.SourceFolder);
        PathSafety.RejectLinkedAncestors(source);

        var selectedExtensions = options.Extensions
            .Select(e => "." + e.TrimStart('.'))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var warnings = new List<string>();
        var targetFiles = new List<(string Path, string Stem)>();
        var ratedStems = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var ratingByPath = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        var pending = new Stack<string>();
        pending.Push(source);
        var examined = 0;

        while (pending.TryPop(out var folder))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                foreach (var path in Directory.EnumerateFileSystemEntries(folder))
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        var attributes = File.GetAttributes(path);
                        if ((attributes & FileAttributes.ReparsePoint) != 0)
                        {
                            warnings.Add($"Skipped link: {path}");
                            continue;
                        }
                        if ((attributes & FileAttributes.Directory) != 0)
                        {
                            if (options.Recursive && (options.ExcludedFolder == null || !PathSafety.IsWithin(path, options.ExcludedFolder)))
                                pending.Push(path);
                            continue;
                        }

                        examined++;
                        if (examined % 100 == 0) progress?.Report(new(examined, 0, path));

                        var ext = Path.GetExtension(path);
                        var isSelected = selectedExtensions.Contains(ext);
                        var shouldInspect = isSelected || (options.MatchSameNamePairs && SupportedPhotoExtensions.Contains(ext));
                        if (!shouldInspect) continue;

                        var stem = Path.GetFileNameWithoutExtension(path);
                        if (isSelected)
                            targetFiles.Add((path, stem));

                        var rating = PhotoRatingReader.ReadRating(path);
                        if (isSelected)
                            ratingByPath[path] = rating;

                        if (rating >= minRating)
                        {
                            if (!ratedStems.TryGetValue(stem, out var existing) || rating > existing)
                                ratedStems[stem] = rating;
                        }
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        warnings.Add($"{path}: {e.Message}");
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                warnings.Add($"{folder}: {e.Message}");
            }
        }

        var files = new List<PhotoFile>();
        foreach (var (path, stem) in targetFiles)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var ownRating = ratingByPath.TryGetValue(path, out var r) ? r : 0;
                var effectiveRating = ownRating >= minRating
                    ? ownRating
                    : options.MatchSameNamePairs && ratedStems.TryGetValue(stem, out var pairRating) && pairRating >= minRating
                        ? pairRating
                        : 0;

                if (effectiveRating < minRating) continue;

                var info = new FileInfo(path);
                files.Add(new(path, Path.GetRelativePath(source, path), info.Name, info.Length, info.LastWriteTimeUtc, effectiveRating));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                warnings.Add($"{path}: {e.Message}");
            }
        }

        files.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.RelativePath, b.RelativePath));
        var requestedNames = ratedStems.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray();
        progress?.Report(new(examined, examined, "Scan complete"));
        return new(source, requestedNames, files, [], warnings, examined);
    }
}
