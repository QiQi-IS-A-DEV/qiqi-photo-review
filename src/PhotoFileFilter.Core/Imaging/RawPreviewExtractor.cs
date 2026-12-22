using System.Buffers.Binary;
using System.Text;

namespace PhotoFileFilter.Core;

public sealed record EmbeddedJpegInfo(
    long Offset,
    int Length,
    int Width,
    int Height,
    int Orientation,
    string SourceTag);

public sealed record JpegHeaderInfo(
    int Width,
    int Height,
    int Orientation);

public sealed record RawPreviewIndex(
    IReadOnlyList<EmbeddedJpegInfo> Previews,
    int ContainerOrientation);

/// <summary>
/// Fast, pure-managed embedded JPEG preview extractor for common camera RAW containers
/// (Canon CR3/CR2, Nikon NEF, Sony ARW, Fujifilm RAF, Olympus ORF, Panasonic RW2, DNG)
/// plus single-pass JPEG header probing. Uses direct seeks and never loads full sensor payloads.
/// </summary>
public static class RawPreviewExtractor
{
    public const int MaxEmbeddedJpegBytes = 64 * 1024 * 1024;
    private static readonly RawPreviewIndex Empty = new([], 1);

    private static readonly byte[] RafMagic = Encoding.ASCII.GetBytes("FUJIFILMCCD-RAW ");
    private static readonly byte[] CanonMetadataUuid =
    [
        0x85, 0xC0, 0xB6, 0x87, 0x82, 0x0F, 0x11, 0xE0,
        0x81, 0x11, 0xF4, 0xCE, 0x46, 0x2B, 0x6A, 0x48
    ];
    private static readonly byte[] CanonPreviewUuid =
    [
        0xEA, 0xF4, 0x2B, 0x5E, 0x1C, 0x98, 0x4B, 0x88,
        0xB9, 0xFB, 0xB7, 0xDC, 0x40, 0x6E, 0x4D, 0x16
    ];

    public static RawPreviewIndex Extract(Stream stream)
    {
        if (!stream.CanSeek || stream.Length < 16) return Empty;
        Span<byte> header = stackalloc byte[16];
        if (ReadAt(stream, 0, header) < 16) return Empty;

        var rawCandidates = new List<RawCandidate>();
        var containerOrientation = 0;

        if (header.SequenceEqual(RafMagic))
        {
            ExtractRaf(stream, rawCandidates);
        }
        else if (IsFourCC(header.Slice(4, 4), 'f', 't', 'y', 'p'))
        {
            ExtractCr3(stream, rawCandidates, ref containerOrientation);
        }
        else if (IsTiffHeader(header))
        {
            ExtractTiffBased(stream, rawCandidates, ref containerOrientation);
        }

        if (rawCandidates.Count == 0)
            return new([], NormalizeOrientation(containerOrientation));

        var resolvedOrientation = NormalizeOrientation(containerOrientation);
        var seenOffsets = new HashSet<long>();
        var resolved = new List<EmbeddedJpegInfo>(rawCandidates.Count);
        foreach (var candidate in rawCandidates)
        {
            if (!seenOffsets.Add(candidate.Offset)) continue;
            var effectiveOrientation = ResolveOrientation(
                candidate.JpegOrientation,
                resolvedOrientation,
                candidate.Width,
                candidate.Height);
            resolved.Add(new(
                candidate.Offset,
                candidate.Length,
                candidate.Width,
                candidate.Height,
                effectiveOrientation,
                candidate.SourceTag));
        }

        resolved.Sort((a, b) =>
        {
            var area = ((long)a.Width * a.Height).CompareTo((long)b.Width * b.Height);
            return area != 0 ? area : a.Length.CompareTo(b.Length);
        });

        return new(resolved, resolvedOrientation);
    }

    public static EmbeddedJpegInfo? SelectBestPreview(RawPreviewIndex index, int targetMaxEdge, int minAcceptableEdge = 0)
    {
        if (index.Previews.Count == 0) return null;

        if (targetMaxEdge <= 0)
        {
            var largest = index.Previews[^1];
            return Math.Max(largest.Width, largest.Height) >= minAcceptableEdge ? largest : null;
        }

        // Previews are sorted by pixel area ascending.
        // Pick the smallest preview whose long edge satisfies targetMaxEdge (e.g. Canon CR3 PRVW 1620x1080
        // for thumbnails and Fast 1200px, and full-res 5472x3648 for 1800px+ Loupe).
        for (var i = 0; i < index.Previews.Count; i++)
        {
            var preview = index.Previews[i];
            var longEdge = Math.Max(preview.Width, preview.Height);
            if (longEdge >= targetMaxEdge && longEdge >= minAcceptableEdge) return preview;
        }

        var fallback = index.Previews[^1];
        return Math.Max(fallback.Width, fallback.Height) >= minAcceptableEdge ? fallback : null;
    }

    public static byte[] ReadEmbeddedJpeg(Stream stream, EmbeddedJpegInfo preview)
    {
        if (preview.Offset < 0 || preview.Length <= 0 || preview.Length > MaxEmbeddedJpegBytes || preview.Offset + preview.Length > stream.Length)
            throw new InvalidDataException("Embedded JPEG preview bounds are outside the file.");
        var data = new byte[preview.Length];
        stream.Seek(preview.Offset, SeekOrigin.Begin);
        stream.ReadExactly(data);
        return data;
    }

    public static bool TryInspectJpegHeader(Stream stream, long offset, long length, out JpegHeaderInfo info)
    {
        info = new(0, 0, 1);
        if (!stream.CanSeek || offset < 0 || length < 16 || offset + length > stream.Length) return false;
        var end = offset + length;

        Span<byte> soi = stackalloc byte[2];
        if (ReadAt(stream, offset, soi) < 2 || soi[0] != 0xFF || soi[1] != 0xD8) return false;

        var pos = offset + 2;
        var width = 0;
        var height = 0;
        var orientation = 0;
        Span<byte> markerBuf = stackalloc byte[4];
        Span<byte> sofBuf = stackalloc byte[6];
        Span<byte> exifSig = stackalloc byte[6];

        for (var scanned = 0; scanned < 128 && pos + 2 <= end; scanned++)
        {
            stream.Seek(pos, SeekOrigin.Begin);
            var b = stream.ReadByte();
            if (b != 0xFF)
            {
                // Resync only if first byte wasn't padding; otherwise invalid JPEG structure.
                return false;
            }
            pos++;

            int marker;
            do
            {
                if (pos >= end) return false;
                marker = stream.ReadByte();
                pos++;
            } while (marker == 0xFF);

            if (marker < 0 || marker == 0x00 || marker == 0xD9 || marker == 0xDA) break;
            if (marker == 0x01 || marker is >= 0xD0 and <= 0xD7) continue;

            if (pos + 2 > end) break;
            if (ReadAt(stream, pos, markerBuf.Slice(0, 2)) < 2) break;
            var segLen = BinaryPrimitives.ReadUInt16BigEndian(markerBuf.Slice(0, 2));
            if (segLen < 2 || pos + segLen > end) break;

            var payloadPos = pos + 2;
            var payloadLen = segLen - 2;
            var nextPos = pos + segLen;

            // Reject lossless / differential / arithmetic SOF markers (e.g., CR2/DNG lossless RAW sensor strips).
            if (marker is 0xC3 or 0xC5 or 0xC6 or 0xC7 or 0xC9 or 0xCA or 0xCB or 0xCD or 0xCE or 0xCF)
                return false;

            if (marker is 0xC0 or 0xC1 or 0xC2)
            {
                if (payloadLen < 6 || ReadAt(stream, payloadPos, sofBuf) < 6) return false;
                height = BinaryPrimitives.ReadUInt16BigEndian(sofBuf.Slice(1, 2));
                width = BinaryPrimitives.ReadUInt16BigEndian(sofBuf.Slice(3, 2));
                var components = sofBuf[5];
                if (width <= 0 || height <= 0 || components is not (1 or 3)) return false;
                info = new(width, height, NormalizeOrientation(orientation));
                return true;
            }

            if (marker == 0xE1 && orientation == 0 && payloadLen >= 14)
            {
                if (ReadAt(stream, payloadPos, exifSig) == 6 &&
                    exifSig[0] == 'E' && exifSig[1] == 'x' && exifSig[2] == 'i' && exifSig[3] == 'f' &&
                    exifSig[4] == 0 && exifSig[5] == 0)
                {
                    var tiffLen = Math.Min(payloadLen - 6, 65536);
                    var tiffBytes = new byte[tiffLen];
                    if (ReadAt(stream, payloadPos + 6, tiffBytes) == tiffLen)
                        orientation = ReadTiffOrientationFromMemory(tiffBytes);
                }
            }

            pos = nextPos;
        }

        return false;
    }

    private sealed record RawCandidate(long Offset, int Length, int Width, int Height, int JpegOrientation, string SourceTag);

    private static void ExtractRaf(Stream stream, List<RawCandidate> candidates)
    {
        if (stream.Length < 92) return;
        Span<byte> buf = stackalloc byte[8];
        if (ReadAt(stream, 84, buf) < 8) return;
        long offset = BinaryPrimitives.ReadUInt32BigEndian(buf.Slice(0, 4));
        long length = BinaryPrimitives.ReadUInt32BigEndian(buf.Slice(4, 4));
        TryAddJpegCandidate(stream, offset, length, "RAF-JPEG", candidates);
    }

    private static void ExtractCr3(Stream stream, List<RawCandidate> candidates, ref int containerOrientation)
    {
        if (!ReadBoxHeader(stream, 0, stream.Length, out var ftypHeader, out var ftypEnd, out var ftypType))
            return;
        if (ftypType != FourCC('f', 't', 'y', 'p')) return;

        // Verify CR3 brand ('crx ') in major brand or compatible brands.
        var brandLen = (int)Math.Min(64, ftypEnd - ftypHeader);
        if (brandLen < 4) return;
        Span<byte> brandBuf = stackalloc byte[brandLen];
        if (ReadAt(stream, ftypHeader, brandBuf) < 4) return;
        var isCr3 = IsFourCC(brandBuf.Slice(0, 4), 'c', 'r', 'x', ' ');
        for (var i = 8; !isCr3 && i + 4 <= brandLen; i += 4)
            isCr3 = IsFourCC(brandBuf.Slice(i, 4), 'c', 'r', 'x', ' ');
        if (!isCr3) return;

        var pos = ftypEnd;
        Span<byte> uuid = stackalloc byte[16];
        for (var boxCount = 0; boxCount < 64 && pos + 8 <= stream.Length; boxCount++)
        {
            if (!ReadBoxHeader(stream, pos, stream.Length, out var payloadStart, out var boxEnd, out var boxType))
                break;

            if (boxType == FourCC('m', 'o', 'o', 'v'))
            {
                ParseCr3Moov(stream, payloadStart, boxEnd, candidates, ref containerOrientation);
            }
            else if (boxType == FourCC('u', 'u', 'i', 'd') && payloadStart + 16 <= boxEnd)
            {
                if (ReadAt(stream, payloadStart, uuid) == 16)
                {
                    if (uuid.SequenceEqual(CanonPreviewUuid))
                        ParseCr3PreviewUuid(stream, payloadStart + 16, boxEnd, candidates);
                    else if (uuid.SequenceEqual(CanonMetadataUuid))
                        ParseCr3MetadataUuid(stream, payloadStart + 16, boxEnd, candidates, ref containerOrientation);
                }
            }
            // Top-level 'mdat', 'free', 'skip' are skipped in O(1) via seek without reading sensor data.
            pos = boxEnd;
        }
    }

    private static void ParseCr3Moov(Stream stream, long start, long end, List<RawCandidate> candidates, ref int containerOrientation)
    {
        var pos = start;
        Span<byte> uuid = stackalloc byte[16];
        for (var i = 0; i < 64 && pos + 8 <= end; i++)
        {
            if (!ReadBoxHeader(stream, pos, end, out var payloadStart, out var boxEnd, out var boxType))
                break;

            if (boxType == FourCC('u', 'u', 'i', 'd') && payloadStart + 16 <= boxEnd)
            {
                if (ReadAt(stream, payloadStart, uuid) == 16)
                {
                    if (uuid.SequenceEqual(CanonMetadataUuid))
                        ParseCr3MetadataUuid(stream, payloadStart + 16, boxEnd, candidates, ref containerOrientation);
                    else if (uuid.SequenceEqual(CanonPreviewUuid))
                        ParseCr3PreviewUuid(stream, payloadStart + 16, boxEnd, candidates);
                }
            }
            else if (boxType == FourCC('t', 'r', 'a', 'k'))
            {
                ParseCr3Track(stream, payloadStart, boxEnd, candidates);
            }

            pos = boxEnd;
        }
    }

    private static void ParseCr3MetadataUuid(Stream stream, long start, long end, List<RawCandidate> candidates, ref int containerOrientation)
    {
        var pos = start;
        for (var i = 0; i < 64 && pos + 8 <= end; i++)
        {
            if (!ReadBoxHeader(stream, pos, end, out var payloadStart, out var boxEnd, out var boxType))
                break;

            if (boxType == FourCC('C', 'M', 'T', '1') && containerOrientation == 0)
            {
                var cmtLen = (int)Math.Min(boxEnd - payloadStart, 65536);
                if (cmtLen >= 16)
                {
                    var tiff = new byte[cmtLen];
                    if (ReadAt(stream, payloadStart, tiff) == cmtLen)
                        containerOrientation = ReadTiffOrientationFromMemory(tiff);
                }
            }
            else if (boxType == FourCC('T', 'H', 'M', 'B'))
            {
                TryExtractBoxJpeg(stream, payloadStart, boxEnd, "CR3-THMB", candidates);
            }
            else if (boxType == FourCC('P', 'R', 'V', 'W'))
            {
                TryExtractBoxJpeg(stream, payloadStart, boxEnd, "CR3-PRVW", candidates);
            }

            pos = boxEnd;
        }
    }

    private static void ParseCr3PreviewUuid(Stream stream, long start, long end, List<RawCandidate> candidates)
    {
        // Canon DIGIC 8 / DIGIC X (EOS R6, R6 II, R5, R7, R8, etc.) place an 8-byte header
        // before the inner 'PRVW' box inside the preview UUID box, while some tools place 'PRVW' at +0.
        foreach (var candidateStart in new[] { start, start + 8 })
        {
            if (candidateStart + 8 <= end &&
                ReadBoxHeader(stream, candidateStart, end, out var prvwPayload, out var prvwEnd, out var prvwType) &&
                prvwType == FourCC('P', 'R', 'V', 'W'))
            {
                if (TryExtractBoxJpeg(stream, prvwPayload, prvwEnd, "CR3-PRVW", candidates))
                    return;
            }
        }

        // Resilient fallback: scan the first 96 bytes of the UUID payload for JPEG SOI.
        TryExtractBoxJpeg(stream, start, end, "CR3-PRVW", candidates);
    }

    private static bool TryExtractBoxJpeg(Stream stream, long payloadStart, long boxEnd, string tag, List<RawCandidate> candidates)
    {
        var scanLen = (int)Math.Min(96, boxEnd - payloadStart);
        if (scanLen < 3) return false;

        Span<byte> buf = stackalloc byte[scanLen];
        if (ReadAt(stream, payloadStart, buf) < scanLen) return false;

        for (var i = 0; i <= scanLen - 3; i++)
        {
            if (buf[i] != 0xFF || buf[i + 1] != 0xD8 || buf[i + 2] != 0xFF) continue;

            var jpegStart = payloadStart + i;
            var maxLen = boxEnd - jpegStart;
            var length = maxLen;

            // Both PRVW and THMB store a big-endian uint32 jpegSize immediately before the JPEG SOI.
            if (i >= 4)
            {
                long declared = BinaryPrimitives.ReadUInt32BigEndian(buf.Slice(i - 4, 4));
                if (declared >= 128 && declared <= maxLen) length = declared;
            }

            if (TryAddJpegCandidate(stream, jpegStart, length, tag, candidates))
                return true;
        }

        return false;
    }

    private static void ParseCr3Track(Stream stream, long trakStart, long trakEnd, List<RawCandidate> candidates)
    {
        if (!TryFindChildBox(stream, trakStart, trakEnd, FourCC('m', 'd', 'i', 'a'), out var mdiaStart, out var mdiaEnd)) return;
        if (!TryFindChildBox(stream, mdiaStart, mdiaEnd, FourCC('m', 'i', 'n', 'f'), out var minfStart, out var minfEnd)) return;
        if (!TryFindChildBox(stream, minfStart, minfEnd, FourCC('s', 't', 'b', 'l'), out var stblStart, out var stblEnd)) return;

        long chunkOffset = 0;
        long sampleSize = 0;
        var pos = stblStart;
        Span<byte> buf = stackalloc byte[16];

        for (var i = 0; i < 32 && pos + 8 <= stblEnd; i++)
        {
            if (!ReadBoxHeader(stream, pos, stblEnd, out var payloadStart, out var boxEnd, out var boxType))
                break;

            var payloadLen = boxEnd - payloadStart;
            if (boxType == FourCC('s', 't', 'c', 'o') && payloadLen >= 12 && ReadAt(stream, payloadStart, buf.Slice(0, 12)) == 12)
            {
                var count = BinaryPrimitives.ReadUInt32BigEndian(buf.Slice(4, 4));
                if (count >= 1) chunkOffset = BinaryPrimitives.ReadUInt32BigEndian(buf.Slice(8, 4));
            }
            else if (boxType == FourCC('c', 'o', '6', '4') && payloadLen >= 16 && ReadAt(stream, payloadStart, buf.Slice(0, 16)) == 16)
            {
                var count = BinaryPrimitives.ReadUInt32BigEndian(buf.Slice(4, 4));
                if (count >= 1)
                {
                    var rawOffset = BinaryPrimitives.ReadUInt64BigEndian(buf.Slice(8, 8));
                    if (rawOffset <= (ulong)stream.Length) chunkOffset = (long)rawOffset;
                }
            }
            else if (boxType == FourCC('s', 't', 's', 'z') && payloadLen >= 12 && ReadAt(stream, payloadStart, buf.Slice(0, 12)) == 12)
            {
                var uniformSize = BinaryPrimitives.ReadUInt32BigEndian(buf.Slice(4, 4));
                var count = BinaryPrimitives.ReadUInt32BigEndian(buf.Slice(8, 4));
                if (uniformSize > 0)
                {
                    sampleSize = uniformSize;
                }
                else if (count >= 1 && payloadLen >= 16 && ReadAt(stream, payloadStart + 12, buf.Slice(0, 4)) == 4)
                {
                    sampleSize = BinaryPrimitives.ReadUInt32BigEndian(buf.Slice(0, 4));
                }
            }

            pos = boxEnd;
        }

        if (chunkOffset > 0 && sampleSize >= 128 && chunkOffset + sampleSize <= stream.Length)
            TryAddJpegCandidate(stream, chunkOffset, sampleSize, "CR3-JPEG", candidates);
    }

    private static bool TryFindChildBox(Stream stream, long start, long end, uint targetType, out long payloadStart, out long boxEnd)
    {
        var pos = start;
        for (var i = 0; i < 32 && pos + 8 <= end; i++)
        {
            if (!ReadBoxHeader(stream, pos, end, out var pStart, out var bEnd, out var boxType))
                break;
            if (boxType == targetType)
            {
                payloadStart = pStart;
                boxEnd = bEnd;
                return true;
            }
            pos = bEnd;
        }
        payloadStart = 0;
        boxEnd = 0;
        return false;
    }

    private static bool ReadBoxHeader(Stream stream, long pos, long limit, out long payloadStart, out long boxEnd, out uint boxType)
    {
        payloadStart = 0;
        boxEnd = 0;
        boxType = 0;
        if (pos < 0 || pos + 8 > limit) return false;

        Span<byte> hdr = stackalloc byte[16];
        if (ReadAt(stream, pos, hdr.Slice(0, 8)) < 8) return false;

        long size = BinaryPrimitives.ReadUInt32BigEndian(hdr.Slice(0, 4));
        boxType = BinaryPrimitives.ReadUInt32BigEndian(hdr.Slice(4, 4));
        long headerSize = 8;

        if (size == 1)
        {
            if (pos + 16 > limit || ReadAt(stream, pos + 8, hdr.Slice(8, 8)) < 8) return false;
            var size64 = BinaryPrimitives.ReadUInt64BigEndian(hdr.Slice(8, 8));
            if (size64 < 16 || size64 > (ulong)(limit - pos)) return false;
            size = (long)size64;
            headerSize = 16;
        }
        else if (size == 0)
        {
            size = limit - pos;
        }

        if (size < headerSize || pos + size > limit) return false;
        payloadStart = pos + headerSize;
        boxEnd = pos + size;
        return true;
    }

    private static void ExtractTiffBased(Stream stream, List<RawCandidate> candidates, ref int containerOrientation)
    {
        Span<byte> hdr = stackalloc byte[8];
        if (ReadAt(stream, 0, hdr) < 8) return;
        var littleEndian = hdr[0] == (byte)'I' && hdr[1] == (byte)'I';
        long firstIfd = ReadUInt32(hdr.Slice(4, 4), littleEndian);
        if (firstIfd <= 0 || firstIfd >= stream.Length) return;

        var queue = new Queue<(long IfdOffset, long BaseOffset, bool LittleEndian, bool IsRootIfd0)>();
        var visited = new HashSet<long>();
        queue.Enqueue((firstIfd, 0, littleEndian, true));
        long exifIfdOffset = 0;
        Span<byte> countBuf = stackalloc byte[2];

        while (queue.Count > 0 && visited.Count < 48)
        {
            var (ifdOffset, baseOffset, le, isRootIfd0) = queue.Dequeue();
            if (ifdOffset <= 0 || ifdOffset + 2 > stream.Length || !visited.Add(ifdOffset)) continue;

            if (ReadAt(stream, ifdOffset, countBuf) < 2) continue;
            var entryCount = ReadUInt16(countBuf, le);
            if (entryCount == 0 || entryCount > 512) continue;

            var tableBytes = entryCount * 12 + 4;
            if (ifdOffset + 2 + tableBytes > stream.Length)
                tableBytes = (int)Math.Min(entryCount * 12, stream.Length - ifdOffset - 2);
            if (tableBytes < 12) continue;

            var buf = new byte[tableBytes];
            if (ReadAt(stream, ifdOffset + 2, buf) < tableBytes) continue;
            var actualEntries = Math.Min(entryCount, tableBytes / 12);

            var compression = 0;
            var photometric = -1;
            long jpegOffset = 0;
            long jpegLength = 0;
            long stripOffset = 0;
            long stripLength = 0;
            long rw2Offset = 0;
            long rw2Length = 0;

            for (var i = 0; i < actualEntries; i++)
            {
                var entry = buf.AsSpan(i * 12, 12);
                var tag = ReadUInt16(entry.Slice(0, 2), le);
                var type = ReadUInt16(entry.Slice(2, 2), le);
                var count = ReadUInt32(entry.Slice(4, 4), le);
                var valueBytes = entry.Slice(8, 4);

                switch (tag)
                {
                    case 0x0112 when isRootIfd0 && containerOrientation == 0:
                        containerOrientation = (int)ReadTiffScalar(type, valueBytes, le);
                        break;
                    case 0x0103:
                        compression = (int)ReadTiffScalar(type, valueBytes, le);
                        break;
                    case 0x0106:
                        photometric = (int)ReadTiffScalar(type, valueBytes, le);
                        break;
                    case 0x0201:
                        jpegOffset = ReadTiffScalar(type, valueBytes, le);
                        break;
                    case 0x0202:
                        jpegLength = ReadTiffScalar(type, valueBytes, le);
                        break;
                    case 0x0111 when count == 1:
                        stripOffset = ReadTiffScalar(type, valueBytes, le);
                        break;
                    case 0x0117 when count == 1:
                        stripLength = ReadTiffScalar(type, valueBytes, le);
                        break;
                    case 0x002E when count >= 128:
                        // Panasonic RW2 JpgFromRaw
                        rw2Offset = ReadUInt32(valueBytes, le);
                        rw2Length = count;
                        break;
                    case 0x014A when count > 0:
                        EnqueueSubIfds(stream, baseOffset, type, count, valueBytes, le, queue);
                        break;
                    case 0x8769 when isRootIfd0 && exifIfdOffset == 0:
                        exifIfdOffset = baseOffset + ReadUInt32(valueBytes, le);
                        break;
                }
            }

            if (jpegOffset > 0 && jpegLength >= 128)
            {
                if (!TryAddJpegCandidate(stream, baseOffset + jpegOffset, jpegLength, "TIFF-JPEG", candidates) && baseOffset != 0)
                    TryAddJpegCandidate(stream, jpegOffset, jpegLength, "TIFF-JPEG", candidates);
            }

            if (rw2Offset > 0 && rw2Length >= 128)
                TryAddJpegCandidate(stream, baseOffset + rw2Offset, rw2Length, "RW2-JPEG", candidates);

            // Canon CR2 IFD0 and DNG previews store single-strip JPEG in StripOffsets/StripByteCounts.
            // Reject CFA (32803) and LinearRaw (34892); TryInspectJpegHeader also rejects lossless SOF3 RAW.
            if (stripOffset > 0 && stripLength >= 128 &&
                photometric is not (32803 or 34892) &&
                compression is 0 or 6 or 7)
            {
                TryAddJpegCandidate(stream, baseOffset + stripOffset, stripLength, "TIFF-STRIP-JPEG", candidates);
            }

            if (tableBytes >= entryCount * 12 + 4)
            {
                long nextIfd = ReadUInt32(buf.AsSpan(entryCount * 12, 4), le);
                if (nextIfd > 0) queue.Enqueue((baseOffset + nextIfd, baseOffset, le, false));
            }
        }

        if (exifIfdOffset > 0 && exifIfdOffset + 2 < stream.Length)
            ParseExifMakerNotePreviews(stream, exifIfdOffset, littleEndian, candidates);
    }

    private static void ParseExifMakerNotePreviews(Stream stream, long exifIfdOffset, bool le, List<RawCandidate> candidates)
    {
        Span<byte> countBuf = stackalloc byte[2];
        if (ReadAt(stream, exifIfdOffset, countBuf) < 2) return;
        var count = ReadUInt16(countBuf, le);
        if (count == 0 || count > 512) return;

        var tableLen = (int)Math.Min(count * 12L, stream.Length - exifIfdOffset - 2);
        if (tableLen < 12) return;
        var table = new byte[tableLen];
        if (ReadAt(stream, exifIfdOffset + 2, table) < tableLen) return;

        long makerOffset = 0;
        long makerLength = 0;
        for (var i = 0; i < tableLen / 12; i++)
        {
            var entry = table.AsSpan(i * 12, 12);
            if (ReadUInt16(entry.Slice(0, 2), le) == 0x927C)
            {
                makerLength = ReadUInt32(entry.Slice(4, 4), le);
                makerOffset = ReadUInt32(entry.Slice(8, 4), le);
                break;
            }
        }

        if (makerOffset <= 0 || makerLength < 20 || makerOffset + 20 > stream.Length) return;

        Span<byte> sig = stackalloc byte[18];
        if (ReadAt(stream, makerOffset, sig) < 18) return;

        // Nikon Type 3 MakerNote: "Nikon\0" + 4 bytes + embedded TIFF header
        if (sig[0] == 'N' && sig[1] == 'i' && sig[2] == 'k' && sig[3] == 'o' && sig[4] == 'n' && sig[5] == 0 &&
            IsTiffHeader(sig.Slice(10, 8)))
        {
            var nikonBase = makerOffset + 10;
            var nikonLe = sig[10] == (byte)'I';
            long nikonIfd = ReadUInt32(sig.Slice(14, 4), nikonLe);
            if (nikonIfd > 0 && TryReadSingleTagUInt32(stream, nikonBase + nikonIfd, nikonLe, 0x0011, out var previewIfdRel) && previewIfdRel > 0)
            {
                if (TryReadJpegPair(stream, nikonBase + previewIfdRel, nikonLe, 0x0201, 0x0202, out var start, out var len))
                {
                    if (!TryAddJpegCandidate(stream, nikonBase + start, len, "NEF-MAKERNOTE", candidates))
                        TryAddJpegCandidate(stream, start, len, "NEF-MAKERNOTE", candidates);
                }
            }
            return;
        }

        // Olympus MakerNote: "OLYMPUS\0II\x03\x00" or "OLYMPUS\0MM\x03\x00" (IFD at +12, offsets relative to makerOffset)
        if (sig[0] == 'O' && sig[1] == 'L' && sig[2] == 'Y' && sig[3] == 'M' &&
            sig[4] == 'P' && sig[5] == 'U' && sig[6] == 'S' && sig[7] == 0 &&
            ((sig[8] == 'I' && sig[9] == 'I') || (sig[8] == 'M' && sig[9] == 'M')))
        {
            var olyLe = sig[8] == 'I';
            var olyIfd = makerOffset + 12;
            if (TryReadSingleTagUInt32(stream, olyIfd, olyLe, 0x2020, out var csRel) && csRel > 0)
            {
                var csIfd = makerOffset + csRel;
                if (TryReadJpegPair(stream, csIfd, olyLe, 0x0101, 0x0102, out var start, out var len))
                {
                    if (!TryAddJpegCandidate(stream, makerOffset + start, len, "ORF-PREVIEW", candidates))
                        TryAddJpegCandidate(stream, start, len, "ORF-PREVIEW", candidates);
                }
            }
        }
    }

    private static bool TryReadSingleTagUInt32(Stream stream, long ifdOffset, bool le, ushort targetTag, out long value)
    {
        value = 0;
        if (ifdOffset <= 0 || ifdOffset + 2 > stream.Length) return false;
        Span<byte> countBuf = stackalloc byte[2];
        if (ReadAt(stream, ifdOffset, countBuf) < 2) return false;
        var count = ReadUInt16(countBuf, le);
        if (count == 0 || count > 512) return false;
        var tableLen = (int)Math.Min(count * 12L, stream.Length - ifdOffset - 2);
        var table = new byte[tableLen];
        if (ReadAt(stream, ifdOffset + 2, table) < tableLen) return false;
        for (var i = 0; i < tableLen / 12; i++)
        {
            var entry = table.AsSpan(i * 12, 12);
            if (ReadUInt16(entry.Slice(0, 2), le) == targetTag)
            {
                value = ReadTiffScalar(ReadUInt16(entry.Slice(2, 2), le), entry.Slice(8, 4), le);
                return true;
            }
        }
        return false;
    }

    private static bool TryReadJpegPair(Stream stream, long ifdOffset, bool le, ushort offsetTag, ushort lengthTag, out long offset, out long length)
    {
        offset = 0;
        length = 0;
        if (ifdOffset <= 0 || ifdOffset + 2 > stream.Length) return false;
        Span<byte> countBuf = stackalloc byte[2];
        if (ReadAt(stream, ifdOffset, countBuf) < 2) return false;
        var count = ReadUInt16(countBuf, le);
        if (count == 0 || count > 512) return false;
        var tableLen = (int)Math.Min(count * 12L, stream.Length - ifdOffset - 2);
        var table = new byte[tableLen];
        if (ReadAt(stream, ifdOffset + 2, table) < tableLen) return false;
        for (var i = 0; i < tableLen / 12; i++)
        {
            var entry = table.AsSpan(i * 12, 12);
            var tag = ReadUInt16(entry.Slice(0, 2), le);
            var type = ReadUInt16(entry.Slice(2, 2), le);
            if (tag == offsetTag) offset = ReadTiffScalar(type, entry.Slice(8, 4), le);
            else if (tag == lengthTag) length = ReadTiffScalar(type, entry.Slice(8, 4), le);
        }
        return offset > 0 && length >= 128;
    }

    private static void EnqueueSubIfds(Stream stream, long baseOffset, ushort type, uint count, ReadOnlySpan<byte> valueBytes, bool le, Queue<(long, long, bool, bool)> queue)
    {
        // TIFF SubIFDs (0x014A) are LONG (4) or IFD (13).
        if (type is not (4 or 13)) return;
        var n = (int)Math.Min(count, 16);
        if (n == 1)
        {
            long sub = ReadUInt32(valueBytes, le);
            if (sub > 0) queue.Enqueue((baseOffset + sub, baseOffset, le, false));
            return;
        }
        long arrayOffset = baseOffset + ReadUInt32(valueBytes, le);
        if (arrayOffset <= 0 || arrayOffset + n * 4L > stream.Length) return;
        Span<byte> offsets = stackalloc byte[n * 4];
        if (ReadAt(stream, arrayOffset, offsets) < n * 4) return;
        for (var i = 0; i < n; i++)
        {
            long sub = ReadUInt32(offsets.Slice(i * 4, 4), le);
            if (sub > 0) queue.Enqueue((baseOffset + sub, baseOffset, le, false));
        }
    }

    private static bool TryAddJpegCandidate(Stream stream, long offset, long length, string tag, List<RawCandidate> candidates)
    {
        if (offset < 0 || length < 128 || length > MaxEmbeddedJpegBytes || offset + length > stream.Length)
            return false;
        if (!TryInspectJpegHeader(stream, offset, length, out var info))
            return false;
        candidates.Add(new(offset, (int)length, info.Width, info.Height, info.Orientation, tag));
        return true;
    }

    private static int ReadTiffOrientationFromMemory(ReadOnlySpan<byte> tiff)
    {
        if (tiff.Length < 12 || !IsTiffHeader(tiff)) return 0;
        var le = tiff[0] == (byte)'I';
        var ifdOffset = (int)ReadUInt32(tiff.Slice(4, 4), le);
        if (ifdOffset < 8 || ifdOffset + 2 > tiff.Length) return 0;
        var count = ReadUInt16(tiff.Slice(ifdOffset, 2), le);
        var pos = ifdOffset + 2;
        for (var i = 0; i < count && pos + 12 <= tiff.Length; i++, pos += 12)
        {
            var tag = ReadUInt16(tiff.Slice(pos, 2), le);
            if (tag == 0x0112)
            {
                var type = ReadUInt16(tiff.Slice(pos + 2, 2), le);
                return (int)ReadTiffScalar(type, tiff.Slice(pos + 8, 4), le);
            }
        }
        return 0;
    }

    private static int ResolveOrientation(int jpegOrientation, int containerOrientation, int width, int height)
    {
        if (jpegOrientation is >= 2 and <= 8) return jpegOrientation;
        if (containerOrientation is < 2 or > 8) return 1;
        // If container specifies a 90/270-degree rotation (5..8) but the embedded JPEG is already portrait,
        // avoid rotating a pre-rotated preview twice.
        if (containerOrientation is >= 5 and <= 8 && height > width) return 1;
        return containerOrientation;
    }

    private static int NormalizeOrientation(int value) => value is >= 1 and <= 8 ? value : 1;

    private static bool IsTiffHeader(ReadOnlySpan<byte> data)
    {
        if (data.Length < 8) return false;
        bool le;
        if (data[0] == (byte)'I' && data[1] == (byte)'I') le = true;
        else if (data[0] == (byte)'M' && data[1] == (byte)'M') le = false;
        else return false;

        var magic = ReadUInt16(data.Slice(2, 2), le);
        // 0x002A: Standard TIFF (CR2, ARW, NEF, DNG, PEF, SRW)
        // 0x4F52 / 0x5352: Olympus ORF ('RO' / 'RS')
        // 0x0055: Panasonic RW2
        return magic is 0x002A or 0x4F52 or 0x5352 or 0x0055;
    }

    private static long ReadTiffScalar(ushort type, ReadOnlySpan<byte> valueBytes, bool le) => type switch
    {
        1 or 6 or 7 => valueBytes[0],
        3 or 8 => ReadUInt16(valueBytes.Slice(0, 2), le),
        _ => ReadUInt32(valueBytes, le)
    };

    private static ushort ReadUInt16(ReadOnlySpan<byte> data, bool littleEndian)
        => littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(data) : BinaryPrimitives.ReadUInt16BigEndian(data);

    private static uint ReadUInt32(ReadOnlySpan<byte> data, bool littleEndian)
        => littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(data) : BinaryPrimitives.ReadUInt32BigEndian(data);

    private static uint FourCC(char a, char b, char c, char d)
        => ((uint)a << 24) | ((uint)b << 16) | ((uint)c << 8) | d;

    private static bool IsFourCC(ReadOnlySpan<byte> span, char a, char b, char c, char d)
        => span.Length >= 4 && span[0] == a && span[1] == b && span[2] == c && span[3] == d;

    private static int ReadAt(Stream stream, long offset, Span<byte> destination)
    {
        if (offset < 0 || offset >= stream.Length) return 0;
        stream.Seek(offset, SeekOrigin.Begin);
        var total = 0;
        while (total < destination.Length)
        {
            var read = stream.Read(destination.Slice(total));
            if (read == 0) break;
            total += read;
        }
        return total;
    }
}
