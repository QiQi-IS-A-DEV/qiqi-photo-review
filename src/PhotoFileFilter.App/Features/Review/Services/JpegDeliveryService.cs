using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PhotoFileFilter.Core;
using PhotoFileFilter.Shared.Services;

namespace PhotoFileFilter.Features.Review.Services;

public record DeliveryPhoto(string Path, long Size, DateTime LastWriteUtc, int Rotation);

public static class JpegDeliveryService
{
    public static CopyResult Export(IReadOnlyList<DeliveryPhoto> photos, string destination, int edge, int quality,
        IProgress<int>? progress, CancellationToken token)
    {
        if (edge is < 1 or > 8192 || quality is < 1 or > 100) throw new ArgumentOutOfRangeException();
        destination = PathSafety.Normalize(destination);
        PathSafety.RejectLinkedAncestors(destination);
        Directory.CreateDirectory(destination);
        var decoder = new PreviewService(cacheCapacity: 0);
        var errors = new List<CopyIssue>();
        var copied = 0;
        foreach (var photo in photos)
        {
            try
            {
                token.ThrowIfCancellationRequested();
                PathSafety.RejectLinkedAncestors(destination);
                PathSafety.RejectLinkedAncestors(Path.GetDirectoryName(photo.Path)!);
                var file = new FileInfo(photo.Path);
                if (!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint)
                    || file.Length != photo.Size || file.LastWriteTimeUtc != photo.LastWriteUtc)
                    throw new IOException(LanguageService.Text("Source changed. Import again."));
                var decoded = decoder.Load(photo.Path, token, edge);
                var image = decoded.Image ?? throw new InvalidDataException(decoded.Description);
                if (Math.Max(image.PixelWidth, image.PixelHeight) > edge)
                    image = PreviewService.CreateThumbnail(image, edge);
                if (photo.Rotation != 0)
                    image = new TransformedBitmap(image, new RotateTransform(photo.Rotation));
                var output = new JpegBitmapEncoder { QualityLevel = quality };
                output.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(image, PixelFormats.Bgr24, null, 0)));
                var temp = Path.Combine(destination, $".qiqi-{Guid.NewGuid():N}.tmp");
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    try { output.Save(stream); }
                    catch { stream.Dispose(); File.Delete(temp); throw; }
                }
                try
                {
                    var stem = Path.GetFileNameWithoutExtension(photo.Path);
                    for (int n = 0; ; n++)
                    {
                        token.ThrowIfCancellationRequested();
                        var target = Path.Combine(destination, n == 0 ? $"{stem}.jpg" : $"{stem} ({n}).jpg");
                        try { File.Move(temp, target); break; }
                        catch (IOException) when (File.Exists(target)) { }
                    }
                    copied++;
                }
                finally { File.Delete(temp); }
            }
            catch (OperationCanceledException) { return new(copied, 0, errors, true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
                or ArgumentException or NotSupportedException or InvalidOperationException or FormatException or System.Runtime.InteropServices.COMException)
            { errors.Add(new(photo.Path, error.Message)); }
            progress?.Report(copied + errors.Count);
        }
        return new(copied, 0, errors, false);
    }
}
