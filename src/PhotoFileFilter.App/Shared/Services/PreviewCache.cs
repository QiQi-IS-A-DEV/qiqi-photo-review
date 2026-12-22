using System.IO;
using PhotoFileFilter.Core;

namespace PhotoFileFilter.Shared.Services;

// Per-workspace cache; frozen bitmaps can safely cross dispatcher/worker threads.
internal sealed class PreviewCache(int capacity, long byteLimit)
{
    private readonly object _gate = new();
    private readonly LinkedList<(string Key, PreviewResult Result, long Bytes)> _items = new();
    private long _bytes;

    public PreviewResult? Get(string key)
    {
        lock (_gate)
        {
            for (var node = _items.First; node != null; node = node.Next)
                if (node.Value.Key == key)
                {
                    _items.Remove(node); _items.AddFirst(node);
                    return node.Value.Result;
                }
            return null;
        }
    }

    public void Add(string key, PreviewResult result)
    {
        if (result.Image is not { IsFrozen: true } image) return;
        var bytes = (long)image.PixelWidth * image.PixelHeight * Math.Max(4, (image.Format.BitsPerPixel + 7) / 8);
        if (bytes > byteLimit || capacity <= 0) return;
        lock (_gate)
        {
            if (Get(key) != null) return;
            while (_items.Count >= capacity || _bytes + bytes > byteLimit)
            {
                _bytes -= _items.Last!.Value.Bytes; _items.RemoveLast();
            }
            _items.AddFirst((key, result, bytes)); _bytes += bytes;
        }
    }
}

// Lightweight LRU cache of parsed RAW embedded-JPEG byte offsets so switching from Grid to Loupe/Zoom
// seeks straight to the target JPEG slice without re-parsing CR3 moov or TIFF IFD headers.
internal sealed class RawIndexCache(int capacity = 2048)
{
    private readonly object _gate = new();
    private readonly Dictionary<string, LinkedListNode<(string Key, RawPreviewIndex Index)>> _map = new(StringComparer.Ordinal);
    private readonly LinkedList<(string Key, RawPreviewIndex Index)> _order = new();

    public bool TryGet(string stamp, out RawPreviewIndex index)
    {
        lock (_gate)
        {
            if (_map.TryGetValue(stamp, out var node))
            {
                _order.Remove(node);
                _order.AddFirst(node);
                index = node.Value.Index;
                return true;
            }
            index = null!;
            return false;
        }
    }

    public void Set(string stamp, RawPreviewIndex index)
    {
        if (capacity <= 0) return;
        lock (_gate)
        {
            if (_map.TryGetValue(stamp, out var existing))
            {
                _order.Remove(existing);
                existing.Value = (stamp, index);
                _order.AddFirst(existing);
                return;
            }
            while (_order.Count >= capacity)
            {
                var last = _order.Last!;
                _map.Remove(last.Value.Key);
                _order.RemoveLast();
            }
            var node = _order.AddFirst((stamp, index));
            _map[stamp] = node;
        }
    }
}

internal sealed class JpegCompanionIndex
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _directories = new(StringComparer.OrdinalIgnoreCase);
    private sealed record Entry(DateTime Stamp, DateTime Built, Dictionary<string, string[]> Files);

    public bool TryFindIfFresh(string path, out string[] companions)
    {
        try
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
            lock (_gate)
            {
                if (_directories.TryGetValue(directory, out var entry) &&
                    Directory.GetLastWriteTimeUtc(directory) == entry.Stamp)
                {
                    companions = entry.Files.GetValueOrDefault(Path.GetFileNameWithoutExtension(path)) ?? [];
                    return true;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        companions = [];
        return false;
    }

    public string[] Find(string path, CancellationToken token)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        lock (_gate)
        {
            token.ThrowIfCancellationRequested();
            var stamp = Directory.GetLastWriteTimeUtc(directory);
            // TTL also covers filesystems with coarse directory timestamps.
            if (!_directories.TryGetValue(directory, out var entry) || entry.Stamp != stamp || DateTime.UtcNow - entry.Built > TimeSpan.FromSeconds(2))
            {
                var files = new List<string>();
                foreach (var file in Directory.EnumerateFiles(directory))
                {
                    token.ThrowIfCancellationRequested();
                    if (Path.GetExtension(file).Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
                        Path.GetExtension(file).Equals(".jpeg", StringComparison.OrdinalIgnoreCase)) files.Add(file);
                }
                entry = new(stamp, DateTime.UtcNow, files.Order(StringComparer.OrdinalIgnoreCase)
                    .GroupBy(file => Path.GetFileNameWithoutExtension(file), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.OrdinalIgnoreCase));
                if (_directories.Count >= 16) _directories.Remove(_directories.MinBy(pair => pair.Value.Built).Key);
                _directories[directory] = entry;
            }
            return entry.Files.GetValueOrDefault(Path.GetFileNameWithoutExtension(path)) ?? [];
        }
    }
}
