using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PhotoFileFilter.Core;

namespace PhotoFileFilter.Shared.Services;

public enum RawPreviewMode
{
    FastEmbedded = 0,
    SmartZoomRaw = 1,
    FullWindowsCodec = 2
}

public record PreviewResult(BitmapSource? Image, string Description);

public sealed class PreviewService
{
    private static readonly HashSet<string> Raster = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".tif", ".tiff", ".heic" };
    private static readonly HashSet<string> JpegExtensions = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg" };
    private const int SmartZoomRawThreshold = 2400;
    private const int MinLoupeEmbeddedEdge = 480;

    private PreviewCache _cache;
    private RawIndexCache _rawIndexCache = new();
    private readonly int _cacheCapacity;
    private readonly long _cacheByteLimit;
    private readonly JpegCompanionIndex _companions = new();

    public PreviewService(int cacheCapacity = 16, long cacheByteLimit = 320L * 1024 * 1024)
    {
        _cacheCapacity = cacheCapacity;
        _cacheByteLimit = Math.Max(0, cacheByteLimit);
        _cache = new(_cacheCapacity, _cacheByteLimit);
    }

    public void ClearCache()
    {
        Interlocked.Exchange(ref _cache, new PreviewCache(_cacheCapacity, _cacheByteLimit));
        Interlocked.Exchange(ref _rawIndexCache, new RawIndexCache());
    }

    public bool TryGetCached(string path, int maxEdge, RawPreviewMode rawMode, bool isZoom, out PreviewResult result)
    {
        result = null!;
        if (maxEdge is > 0 and <= 320) return false;
        var cache = Volatile.Read(ref _cache);
        string[] companions = [];
        if (!Raster.Contains(Path.GetExtension(path)))
        {
            if (!_companions.TryFindIfFresh(path, out companions)) return false;
        }
        var key = CacheKey(path, companions, maxEdge, rawMode, isZoom);
        if (key == null || cache.Get(key) is not { Image: not null } cached) return false;
        result = cached;
        return true;
    }

    public void Prefetch(string path, CancellationToken token, int maxEdge = 1400, RawPreviewMode rawMode = RawPreviewMode.FastEmbedded)
    {
        if (maxEdge is > 0 and <= 320) return;
        token.ThrowIfCancellationRequested();
        var cache = Volatile.Read(ref _cache);
        string[] companions = [];
        if (!Raster.Contains(Path.GetExtension(path)))
        {
            try { companions = _companions.Find(path, token); }
            catch (Exception e) when (IsImageError(e)) { }
        }
        var key = CacheKey(path, companions, maxEdge, rawMode, isZoom: false);
        if (key == null || cache.Get(key) != null) return;
        var result = LoadUncached(path, companions, token, maxEdge, rawMode, isZoom: false);
        token.ThrowIfCancellationRequested();
        if (result.Image != null && key == CacheKey(path, companions, maxEdge, rawMode, isZoom: false))
            cache.Add(key, result);
    }

    public PreviewResult Load(string path, CancellationToken token, int maxEdge = 1400, RawPreviewMode rawMode = RawPreviewMode.FastEmbedded, bool isZoom = false)
    {
        token.ThrowIfCancellationRequested();
        var cache = Volatile.Read(ref _cache);
        string[] companions = [];
        if (!Raster.Contains(Path.GetExtension(path)))
        {
            try { companions = _companions.Find(path, token); }
            catch (Exception e) when (IsImageError(e)) { }
        }
        // Thumbnail loading must not evict the recent Loupe images.
        var key = maxEdge is > 0 and <= 320 ? null : CacheKey(path, companions, maxEdge, rawMode, isZoom);
        if (key != null && cache.Get(key) is { } cached) return cached;
        var result = LoadUncached(path, companions, token, maxEdge, rawMode, isZoom);
        token.ThrowIfCancellationRequested();
        if (key != null && key == CacheKey(path, companions, maxEdge, rawMode, isZoom)) cache.Add(key, result);
        return result;
    }

    private static string? CacheKey(string path, string[] companions, int maxEdge, RawPreviewMode rawMode, bool isZoom)
    {
        try
        {
            var zoomFlag = rawMode == RawPreviewMode.SmartZoomRaw && isZoom ? 1 : 0;
            return $"{maxEdge}|{(int)rawMode}|{zoomFlag}|{LanguageService.CurrentLanguage}|{Stamp(path)}\n{string.Join("\n", companions.Select(Stamp))}";
        }
        catch (Exception e) when (IsImageError(e)) { return null; }
    }

    private static string Stamp(string file)
    {
        var info = new FileInfo(file);
        return $"{info.FullName.ToUpperInvariant()}|{(info.Exists ? info.Length : -1)}|{info.LastWriteTimeUtc.Ticks}";
    }

    private PreviewResult LoadUncached(string path, string[] companions, CancellationToken token, int maxEdge, RawPreviewMode rawMode, bool isZoom)
    {
        token.ThrowIfCancellationRequested();
        var extension = Path.GetExtension(path);
        var isRaw = !Raster.Contains(extension);

        if (!isRaw)
        {
            try
            {
                var image = DecodeRaster(path, extension, token, maxEdge);
                if (image != null) return new(image, Describe(image, path, "Preview"));
            }
            catch (Exception e) when (IsImageError(e)) { }
            return UnavailableResult();
        }

        var isThumbnail = maxEdge is > 0 and <= 320;
        if (isThumbnail)
            return LoadRawThumbnail(path, companions, token, maxEdge);

        return rawMode == RawPreviewMode.FullWindowsCodec
            ? LoadRawFullCodecFirst(path, companions, token, maxEdge)
            : LoadRawEmbeddedFirst(path, companions, token, maxEdge, rawMode, isZoom);
    }

    private PreviewResult LoadRawThumbnail(string path, string[] companions, CancellationToken token, int maxEdge)
    {
        // 1. Direct embedded JPEG slice (instant, skips slow Windows RAW WIC initialization).
        try
        {
            var embedded = DecodeEmbeddedFromRaw(path, maxEdge, minAcceptableEdge: 0, token);
            if (embedded.Image != null)
                return new(embedded.Image, Describe(embedded.Image, path, LanguageService.Text("Embedded RAW preview")));
        }
        catch (Exception e) when (IsImageError(e)) { }

        // 2. Companion JPG (if RAW+JPG and RAW has no embedded JPEG).
        if (TryDecodeCompanion(companions, token, maxEdge) is { } companion)
            return companion;

        // 3. Fallback to Windows WIC codec embedded preview / full decode.
        try
        {
            var wicEmbedded = DecodeViaWic(path, true, token, maxEdge);
            if (wicEmbedded != null)
                return new(wicEmbedded, Describe(wicEmbedded, path, LanguageService.Text("Embedded RAW preview")));
            var wicFull = DecodeViaWic(path, false, token, maxEdge);
            if (wicFull != null)
                return new(wicFull, Describe(wicFull, path, LanguageService.Text("RAW via Windows codec")));
        }
        catch (Exception e) when (IsImageError(e)) { }

        return UnavailableResult();
    }

    private PreviewResult LoadRawEmbeddedFirst(string path, string[] companions, CancellationToken token, int maxEdge, RawPreviewMode rawMode, bool isZoom)
    {
        EmbeddedJpegInfo? bestEmbedded = null;
        try
        {
            var index = GetRawPreviewIndex(path);
            bestEmbedded = RawPreviewExtractor.SelectBestPreview(index, maxEdge, MinLoupeEmbeddedEdge);
        }
        catch (Exception e) when (IsImageError(e)) { }

        var embeddedLongEdge = bestEmbedded == null ? 0 : Math.Max(bestEmbedded.Width, bestEmbedded.Height);

        // Smart mode: when zooming to original resolution on a camera with a small embedded preview
        // (e.g. Sony ARW 1616x1080), prefer a larger companion JPG or fall back to Windows RAW codec.
        if (rawMode == RawPreviewMode.SmartZoomRaw && isZoom && maxEdge == 0 && embeddedLongEdge < SmartZoomRawThreshold)
        {
            if (TryDecodeLargerCompanion(companions, embeddedLongEdge, token, maxEdge) is { } largeCompanion)
                return largeCompanion;

            try
            {
                var wicRaw = DecodeViaWic(path, false, token, 0);
                if (wicRaw != null)
                    return new(wicRaw, Describe(wicRaw, path, LanguageService.Text("RAW via Windows codec")));
            }
            catch (Exception e) when (IsImageError(e)) { }
        }

        // If a matching JPG has higher resolution than a small embedded preview (e.g. Sony RAW+JPG), prefer the JPG.
        var desiredEdge = maxEdge == 0 ? SmartZoomRawThreshold : maxEdge;
        if (companions.Length > 0 && embeddedLongEdge < desiredEdge)
        {
            if (TryDecodeLargerCompanion(companions, embeddedLongEdge, token, maxEdge) is { } betterCompanion)
                return betterCompanion;
        }

        // Primary fast path: decode the camera's embedded JPEG directly (e.g. Canon R6 CR3 full-res or PRVW).
        if (bestEmbedded != null)
        {
            try
            {
                var image = DecodeEmbeddedSlice(path, bestEmbedded, maxEdge, token);
                if (image != null)
                    return new(image, Describe(image, path, LanguageService.Text("Embedded RAW preview")));
            }
            catch (Exception e) when (IsImageError(e)) { }
        }

        // Fallback 1: any matching companion JPG.
        if (TryDecodeCompanion(companions, token, maxEdge) is { } companion)
            return companion;

        // Fallback 2: Windows RAW codec (for RAWs without embedded previews, e.g. HEVC-only or stripped DNG).
        try
        {
            var wicFull = DecodeViaWic(path, false, token, maxEdge);
            if (wicFull != null)
                return new(wicFull, Describe(wicFull, path, LanguageService.Text("RAW via Windows codec")));
        }
        catch (Exception e) when (IsImageError(e)) { }

        // Fallback 3: small embedded JPEG (< 480px) or WIC embedded thumbnail.
        try
        {
            var smallEmbedded = DecodeEmbeddedFromRaw(path, maxEdge, minAcceptableEdge: 0, token);
            if (smallEmbedded.Image != null)
                return new(smallEmbedded.Image, Describe(smallEmbedded.Image, path, LanguageService.Text("Embedded RAW preview")) +
                    (LanguageService.IsVietnamese ? " · Chi tiết phụ thuộc preview nhúng; hãy dùng JPG cùng tên hoặc codec RAW phù hợp để soi nét." : " · Detail is limited by the embedded preview; use a matching JPG or a compatible RAW codec for close inspection."));
        }
        catch (Exception e) when (IsImageError(e)) { }

        try
        {
            var wicThumb = DecodeViaWic(path, true, token, maxEdge);
            if (wicThumb != null)
                return new(wicThumb, Describe(wicThumb, path, LanguageService.Text("Embedded RAW preview")) +
                    (LanguageService.IsVietnamese ? " · Chi tiết phụ thuộc preview nhúng; hãy dùng JPG cùng tên hoặc codec RAW phù hợp để soi nét." : " · Detail is limited by the embedded preview; use a matching JPG or a compatible RAW codec for close inspection."));
        }
        catch (Exception e) when (IsImageError(e)) { }

        return UnavailableResult();
    }

    private PreviewResult LoadRawFullCodecFirst(string path, string[] companions, CancellationToken token, int maxEdge)
    {
        try
        {
            var direct = DecodeViaWic(path, false, token, maxEdge);
            if (direct != null)
                return new(direct, Describe(direct, path, LanguageService.Text("RAW via Windows codec")));
        }
        catch (Exception e) when (IsImageError(e)) { }

        if (TryDecodeCompanion(companions, token, maxEdge) is { } companion)
            return companion;

        try
        {
            var embedded = DecodeEmbeddedFromRaw(path, maxEdge, minAcceptableEdge: 0, token);
            if (embedded.Image != null)
                return new(embedded.Image, Describe(embedded.Image, path, LanguageService.Text("Embedded RAW preview")));
        }
        catch (Exception e) when (IsImageError(e)) { }

        try
        {
            var wicEmbedded = DecodeViaWic(path, true, token, maxEdge);
            if (wicEmbedded != null)
                return new(wicEmbedded, Describe(wicEmbedded, path, LanguageService.Text("Embedded RAW preview")) +
                    (LanguageService.IsVietnamese ? " · Chi tiết phụ thuộc preview nhúng; hãy dùng JPG cùng tên hoặc codec RAW phù hợp để soi nét." : " · Detail is limited by the embedded preview; use a matching JPG or a compatible RAW codec for close inspection."));
        }
        catch (Exception e) when (IsImageError(e)) { }

        return UnavailableResult();
    }

    private PreviewResult? TryDecodeCompanion(string[] companions, CancellationToken token, int maxEdge)
    {
        foreach (var candidate in companions)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var image = DecodeRaster(candidate, Path.GetExtension(candidate), token, maxEdge);
                if (image != null)
                    return new(image, Describe(image, candidate, LanguageService.IsVietnamese ? "Dùng preview JPG cùng tên" : "Using matching JPG preview") +
                        (LanguageService.IsVietnamese ? " · Không phải RAW đã giải mã." : " · Not a decoded RAW image."));
            }
            catch (Exception e) when (IsImageError(e)) { }
        }
        return null;
    }

    private PreviewResult? TryDecodeLargerCompanion(string[] companions, int minLongEdgeExclusive, CancellationToken token, int maxEdge)
    {
        foreach (var candidate in companions)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var stream = new FileStream(candidate, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (!RawPreviewExtractor.TryInspectJpegHeader(stream, 0, stream.Length, out var header)) continue;
                if (Math.Max(header.Width, header.Height) <= minLongEdgeExclusive) continue;
                var image = DecodeJpegStream(stream, header.Width, header.Height, header.Orientation, maxEdge, token);
                if (image != null)
                    return new(image, Describe(image, candidate, LanguageService.IsVietnamese ? "Dùng preview JPG cùng tên" : "Using matching JPG preview") +
                        (LanguageService.IsVietnamese ? " · Không phải RAW đã giải mã." : " · Not a decoded RAW image."));
            }
            catch (Exception e) when (IsImageError(e)) { }
        }
        return null;
    }

    private RawPreviewIndex GetRawPreviewIndex(string path)
    {
        var stamp = Stamp(path);
        var indexCache = Volatile.Read(ref _rawIndexCache);
        if (indexCache.TryGet(stamp, out var cached)) return cached;

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var extracted = RawPreviewExtractor.Extract(stream);
        indexCache.Set(stamp, extracted);
        return extracted;
    }

    private (BitmapSource? Image, EmbeddedJpegInfo? Info) DecodeEmbeddedFromRaw(string path, int maxEdge, int minAcceptableEdge, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var index = GetRawPreviewIndex(path);
        var selected = RawPreviewExtractor.SelectBestPreview(index, maxEdge, minAcceptableEdge);
        if (selected == null) return (null, null);
        var image = DecodeEmbeddedSlice(path, selected, maxEdge, token);
        return (image, selected);
    }

    private static BitmapSource? DecodeEmbeddedSlice(string path, EmbeddedJpegInfo selected, int maxEdge, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        byte[] jpegBytes;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            jpegBytes = RawPreviewExtractor.ReadEmbeddedJpeg(stream, selected);
        }
        token.ThrowIfCancellationRequested();
        using var memory = new MemoryStream(jpegBytes, writable: false);
        return DecodeJpegStream(memory, selected.Width, selected.Height, selected.Orientation, maxEdge, token);
    }

    private static BitmapSource? DecodeRaster(string path, string extension, CancellationToken token, int maxEdge)
    {
        if (JpegExtensions.Contains(extension))
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (RawPreviewExtractor.TryInspectJpegHeader(stream, 0, stream.Length, out var header))
                return DecodeJpegStream(stream, header.Width, header.Height, header.Orientation, maxEdge, token);
        }
        return DecodeViaWic(path, false, token, maxEdge);
    }

    private static BitmapSource? DecodeJpegStream(Stream stream, int width, int height, int orientation, int maxEdge, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        stream.Seek(0, SeekOrigin.Begin);
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        if (maxEdge != 0)
        {
            maxEdge = Math.Clamp(maxEdge, 96, 8192);
            if (width >= height)
            {
                if (maxEdge < width) bitmap.DecodePixelWidth = maxEdge;
            }
            else
            {
                if (maxEdge < height) bitmap.DecodePixelHeight = maxEdge;
            }
        }
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        token.ThrowIfCancellationRequested();
        return ApplyOrientation(bitmap, orientation);
    }

    private static PreviewResult UnavailableResult() => new(null, LanguageService.IsVietnamese
        ? "Không thể xem preview file này. Windows có thể chưa có codec phù hợp, hoặc file bị hỏng/không còn tồn tại. Bạn vẫn có thể mở vị trí file trong File Explorer."
        : "This file could not be previewed. Its format may not be supported by the installed Windows codec, or the file may be damaged or missing. You can still show it in File Explorer.");

    private static string Describe(BitmapSource image, string path, string source)
        => $"{source} · {image.PixelWidth:N0} × {image.PixelHeight:N0} px · {Path.GetFileName(path)}";

    // Return an independent, small bitmap so a catalog thumbnail cannot retain a full-resolution image.
    public static BitmapSource CreateThumbnail(BitmapSource source, int maxEdge = 240)
    {
        var scale = Math.Min(1d, Math.Max(1, maxEdge) / (double)Math.Max(source.PixelWidth, source.PixelHeight));
        BitmapSource resized = scale < 1 ? new TransformedBitmap(source, new ScaleTransform(scale, scale)) : source;
        var thumbnail = new WriteableBitmap(resized);
        thumbnail.Freeze();
        return thumbnail;
    }

    private static BitmapSource? DecodeViaWic(string path, bool thumbnailOnly, CancellationToken token, int maxEdge)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnDemand);
        var frame = decoder.Frames[0];
        var orientation = 1;
        if (!thumbnailOnly)
        {
            try
            {
                if (frame.Metadata is BitmapMetadata metadata)
                    orientation = Convert.ToInt32(metadata.GetQuery("/app1/ifd/{ushort=274}") ?? metadata.GetQuery("/ifd/{ushort=274}") ?? 1);
            }
            catch (Exception e) when (IsImageError(e)) { }
        }
        BitmapSource? image = null;
        if (!thumbnailOnly)
        {
            stream.Position = 0;
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            // Zero means original pixel dimensions. Never enlarge a source during decoding.
            if (maxEdge != 0)
            {
                maxEdge = Math.Clamp(maxEdge, 96, 8192);
                if (frame.PixelWidth >= frame.PixelHeight) bitmap.DecodePixelWidth = Math.Min(maxEdge, frame.PixelWidth);
                else bitmap.DecodePixelHeight = Math.Min(maxEdge, frame.PixelHeight);
            }
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            image = bitmap;
        }
        if (image == null)
        {
            try { image = decoder.Preview; } catch (Exception e) when (IsImageError(e)) { }
            try
            {
                var thumbnail = frame.Thumbnail;
                if (thumbnail != null && (image == null || (long)thumbnail.PixelWidth * thumbnail.PixelHeight > (long)image.PixelWidth * image.PixelHeight)) image = thumbnail;
            }
            catch (Exception e) when (IsImageError(e)) { }
        }
        if (image == null) return null;
        token.ThrowIfCancellationRequested();
        // Embedded previews depend on the open decoder stream and must be detached.
        // BitmapImage with OnLoad already owns its pixels; avoid a second full-size allocation.
        var copy = thumbnailOnly ? CreateThumbnail(image, maxEdge == 0 ? Math.Max(image.PixelWidth, image.PixelHeight) : maxEdge) : image;
        copy.Freeze();
        return ApplyOrientation(copy, orientation);
    }

    private static BitmapSource ApplyOrientation(BitmapSource copy, int orientation)
    {
        var matrix = orientation switch
        {
            2 => new Matrix(-1, 0, 0, 1, 0, 0),
            3 => new Matrix(-1, 0, 0, -1, 0, 0),
            4 => new Matrix(1, 0, 0, -1, 0, 0),
            5 => new Matrix(0, 1, 1, 0, 0, 0),
            6 => new Matrix(0, 1, -1, 0, 0, 0),
            7 => new Matrix(0, -1, -1, 0, 0, 0),
            8 => new Matrix(0, -1, 1, 0, 0, 0),
            _ => Matrix.Identity
        };
        if (matrix.IsIdentity) return copy;
        var rotated = new TransformedBitmap(copy, new MatrixTransform(matrix));
        rotated.Freeze();
        return rotated;
    }

    private static bool IsImageError(Exception e) => e is IOException or InvalidDataException or FormatException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException;
}
