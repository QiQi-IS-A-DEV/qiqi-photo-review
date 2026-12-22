using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Xml;

namespace PhotoFileFilter.Core;

public readonly record struct PhotoRatingInfo(int Rating, bool HasExplicitRating, string Source)
{
    public static PhotoRatingInfo None => new(0, false, "");
}

/// <summary>
/// Fast, seek-based reader for in-camera and software star ratings (0-5) embedded in
/// JPEG, CR3, CR2, NEF, ARW, RAF, ORF, RW2, DNG, TIFF, PNG, HEIC files and XMP sidecars.
/// </summary>
public static class PhotoRatingReader
{
    private const int MaxMetadataChunkBytes = 2 * 1024 * 1024;

    private static readonly byte[] XmpJpegHeader = Encoding.ASCII.GetBytes("http://ns.adobe.com/xap/1.0/\0");
    private static readonly byte[] RafMagic = Encoding.ASCII.GetBytes("FUJIFILMCCD-RAW ");
    private static readonly byte[] PngMagic = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    // Standard Adobe XMP UUID box in ISO BMFF (CR3, MP4, etc.): BE7ACFCB-97A9-42E8-9C71-999491E3AFAC
    private static readonly byte[] XmpUuid =
    [
        0xBE, 0x7A, 0xCF, 0xCB, 0x97, 0xA9, 0x42, 0xE8,
        0x9C, 0x71, 0x99, 0x94, 0x91, 0xE3, 0xAF, 0xAC
    ];

    // Canon Metadata UUID box in CR3: 85C0B687-820F-11E0-8111-F4CE462B6A48
    private static readonly byte[] CanonMetadataUuid =
    [
        0x85, 0xC0, 0xB6, 0x87, 0x82, 0x0F, 0x11, 0xE0,
        0x81, 0x11, 0xF4, 0xCE, 0x46, 0x2B, 0x6A, 0x48
    ];

    public static int ReadRating(string filePath) => ReadRatingInfo(filePath).Rating;

    public static PhotoRatingInfo ReadRatingInfo(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return PhotoRatingInfo.None;

        var sidecar = ReadSidecarXmp(filePath);
        if (sidecar.HasExplicitRating) return sidecar;

        try
        {
            if (!File.Exists(filePath)) return PhotoRatingInfo.None;
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return ReadRatingInfo(stream, Path.GetExtension(filePath));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or InvalidDataException)
        {
            return PhotoRatingInfo.None;
        }
    }

    public static PhotoRatingInfo ReadRatingInfo(Stream stream, string? extensionHint = null)
    {
        if (!stream.CanSeek || stream.Length < 12) return PhotoRatingInfo.None;

        Span<byte> header = stackalloc byte[16];
        var read = ReadAt(stream, 0, header);
        if (read < 8) return PhotoRatingInfo.None;

        if (read >= 2 && header[0] == 0xFF && header[1] == 0xD8)
            return ReadFromJpeg(stream, 0, stream.Length);

        if (read >= 8 && header.Slice(0, 8).SequenceEqual(PngMagic))
            return ReadFromPng(stream);

        if (read >= 16 && header.SequenceEqual(RafMagic))
            return ReadFromRaf(stream);

        if (read >= 12 && IsFourCC(header.Slice(4, 4), 'f', 't', 'y', 'p'))
            return ReadFromIsoBmff(stream);

        if (IsTiffHeader(header.Slice(0, 8)))
            return ReadFromTiffContainer(stream, 0, stream.Length, checkEmbeddedJpeg: true);

        if (string.Equals(extensionHint, ".xmp", StringComparison.OrdinalIgnoreCase))
        {
            var len = (int)Math.Min(stream.Length, MaxMetadataChunkBytes);
            var bytes = new byte[len];
            if (ReadAt(stream, 0, bytes) == len)
                return ParseXmpBytes(bytes, "XMP");
        }

        return PhotoRatingInfo.None;
    }

    private static PhotoRatingInfo ReadSidecarXmp(string photoPath)
    {
        try
        {
            foreach (var candidate in new[] { photoPath + ".xmp", Path.ChangeExtension(photoPath, ".xmp") })
            {
                if (string.IsNullOrWhiteSpace(candidate) || !File.Exists(candidate)) continue;
                var info = new FileInfo(candidate);
                if (info.Length is <= 0 or > MaxMetadataChunkBytes) continue;
                var bytes = File.ReadAllBytes(candidate);
                var parsed = ParseXmpBytes(bytes, "XMP-Sidecar");
                if (parsed.HasExplicitRating) return parsed;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { }
        return PhotoRatingInfo.None;
    }

    private static PhotoRatingInfo ReadFromJpeg(Stream stream, long offset, long length)
    {
        if (offset < 0 || length < 4 || offset + length > stream.Length) return PhotoRatingInfo.None;
        var end = offset + length;

        Span<byte> soi = stackalloc byte[2];
        if (ReadAt(stream, offset, soi) < 2 || soi[0] != 0xFF || soi[1] != 0xD8) return PhotoRatingInfo.None;

        var xmpResult = PhotoRatingInfo.None;
        var exifResult = PhotoRatingInfo.None;

        var pos = offset + 2;
        Span<byte> lenBuf = stackalloc byte[2];
        Span<byte> sig = stackalloc byte[XmpJpegHeader.Length];
        Span<byte> exifSig = stackalloc byte[6];

        for (var seg = 0; seg < 256 && pos + 2 <= end; seg++)
        {
            stream.Seek(pos, SeekOrigin.Begin);
            var b = stream.ReadByte();
            if (b != 0xFF) break;
            pos++;

            int marker;
            do
            {
                if (pos >= end) return PickBest(xmpResult, exifResult);
                marker = stream.ReadByte();
                pos++;
            } while (marker == 0xFF);

            if (marker < 0 || marker == 0x00 || marker == 0xD9 || marker == 0xDA) break;
            if (marker == 0x01 || marker is >= 0xD0 and <= 0xD7) continue;

            if (pos + 2 > end || ReadAt(stream, pos, lenBuf) < 2) break;
            var segLen = BinaryPrimitives.ReadUInt16BigEndian(lenBuf);
            if (segLen < 2 || pos + segLen > end) break;

            var payloadPos = pos + 2;
            var payloadLen = segLen - 2;
            var nextPos = pos + segLen;

            if (marker == 0xE1 && payloadLen > 6 && payloadLen <= MaxMetadataChunkBytes)
            {
                if (!xmpResult.HasExplicitRating && payloadLen > XmpJpegHeader.Length)
                {
                    if (ReadAt(stream, payloadPos, sig) == XmpJpegHeader.Length && sig.SequenceEqual(XmpJpegHeader))
                    {
                        var xmpBytes = new byte[payloadLen - XmpJpegHeader.Length];
                        if (ReadAt(stream, payloadPos + XmpJpegHeader.Length, xmpBytes) == xmpBytes.Length)
                            xmpResult = ParseXmpBytes(xmpBytes, "JPEG-XMP");
                    }
                }

                if (!exifResult.HasExplicitRating)
                {
                    if (ReadAt(stream, payloadPos, exifSig) == 6 &&
                        exifSig[0] == 'E' && exifSig[1] == 'x' && exifSig[2] == 'i' && exifSig[3] == 'f' &&
                        exifSig[4] == 0 && exifSig[5] == 0)
                    {
                        var tiffLen = Math.Min(payloadLen - 6, MaxMetadataChunkBytes);
                        if (tiffLen >= 12)
                        {
                            var tiffBytes = new byte[tiffLen];
                            if (ReadAt(stream, payloadPos + 6, tiffBytes) == tiffLen)
                            {
                                using var ms = new MemoryStream(tiffBytes, writable: false);
                                exifResult = ReadFromTiffContainer(ms, 0, tiffBytes.Length, checkEmbeddedJpeg: false);
                            }
                        }
                    }
                }

                if (xmpResult.HasExplicitRating) return xmpResult;
            }

            pos = nextPos;
        }

        return PickBest(xmpResult, exifResult);
    }

    private static PhotoRatingInfo ReadFromTiffContainer(Stream stream, long baseOffset, long containerLength, bool checkEmbeddedJpeg)
    {
        if (baseOffset < 0 || baseOffset + 8 > stream.Length) return PhotoRatingInfo.None;
        Span<byte> hdr = stackalloc byte[8];
        if (ReadAt(stream, baseOffset, hdr) < 8 || !IsTiffHeader(hdr)) return PhotoRatingInfo.None;

        var littleEndian = hdr[0] == (byte)'I';
        long firstIfd = ReadUInt32(hdr.Slice(4, 4), littleEndian);
        if (firstIfd <= 0 || baseOffset + firstIfd >= stream.Length) return PhotoRatingInfo.None;

        var xmpResult = PhotoRatingInfo.None;
        var ifdRating = PhotoRatingInfo.None;
        var percentRating = PhotoRatingInfo.None;
        var makerNoteRating = PhotoRatingInfo.None;
        long exifIfdOffset = 0;

        var queue = new Queue<(long IfdOffset, bool IsRootIfd0)>();
        var visited = new HashSet<long>();
        queue.Enqueue((baseOffset + firstIfd, true));
        Span<byte> countBuf = stackalloc byte[2];

        while (queue.Count > 0 && visited.Count < 48)
        {
            var (ifdOffset, isRootIfd0) = queue.Dequeue();
            if (ifdOffset <= baseOffset || ifdOffset + 2 > stream.Length || !visited.Add(ifdOffset)) continue;

            if (ReadAt(stream, ifdOffset, countBuf) < 2) continue;
            var entryCount = ReadUInt16(countBuf, littleEndian);
            if (entryCount == 0 || entryCount > 512) continue;

            var tableBytes = (int)Math.Min(entryCount * 12L + 4, stream.Length - ifdOffset - 2);
            if (tableBytes < 12) continue;

            var buf = new byte[tableBytes];
            if (ReadAt(stream, ifdOffset + 2, buf) < tableBytes) continue;
            var actualEntries = Math.Min(entryCount, tableBytes / 12);

            for (var i = 0; i < actualEntries; i++)
            {
                var entry = buf.AsSpan(i * 12, 12);
                var tag = ReadUInt16(entry.Slice(0, 2), littleEndian);
                var type = ReadUInt16(entry.Slice(2, 2), littleEndian);
                var count = ReadUInt32(entry.Slice(4, 4), littleEndian);
                var valueBytes = entry.Slice(8, 4);

                switch (tag)
                {
                    case 0x02BC when !xmpResult.HasExplicitRating && count is > 0 and <= MaxMetadataChunkBytes:
                        var xmpBytes = ReadIfdValueBytes(stream, baseOffset, type, count, valueBytes, littleEndian);
                        if (xmpBytes != null) xmpResult = ParseXmpBytes(xmpBytes, "TIFF-XMP");
                        break;
                    case 0x4746 when !ifdRating.HasExplicitRating:
                        var ratingVal = ReadTiffScalarSigned(type, valueBytes, littleEndian);
                        if (ratingVal is >= 1 and <= 5) ifdRating = new((int)ratingVal, true, "EXIF-Rating");
                        else if (ratingVal == 0) ifdRating = new(0, false, "");
                        break;
                    case 0x4749 when !percentRating.HasExplicitRating:
                        var percentVal = ReadTiffScalarSigned(type, valueBytes, littleEndian);
                        var mapped = MapRatingPercent(percentVal);
                        if (mapped > 0) percentRating = new(mapped, true, "EXIF-RatingPercent");
                        break;
                    case 0x014A when count > 0:
                        EnqueueSubIfds(stream, baseOffset, type, count, valueBytes, littleEndian, queue);
                        break;
                    case 0x8769 when isRootIfd0 && exifIfdOffset == 0:
                        var relExif = ReadUInt32(valueBytes, littleEndian);
                        if (relExif > 0) exifIfdOffset = baseOffset + relExif;
                        break;
                    case 0x927C when !makerNoteRating.HasExplicitRating && count is >= 12 and <= MaxMetadataChunkBytes:
                        var makerRel = ReadUInt32(valueBytes, littleEndian);
                        if (makerRel > 0)
                            makerNoteRating = ReadMakerNoteRating(stream, baseOffset, baseOffset + makerRel, count, littleEndian);
                        break;
                }
            }

            if (tableBytes >= entryCount * 12 + 4)
            {
                long nextIfd = ReadUInt32(buf.AsSpan(entryCount * 12, 4), littleEndian);
                if (nextIfd > 0) queue.Enqueue((baseOffset + nextIfd, false));
            }
        }

        if (xmpResult.HasExplicitRating) return xmpResult;
        if (ifdRating.HasExplicitRating) return ifdRating;
        if (percentRating.HasExplicitRating) return percentRating;

        if (exifIfdOffset > baseOffset && exifIfdOffset + 2 < stream.Length && !makerNoteRating.HasExplicitRating)
            makerNoteRating = ReadExifIfdMakerNote(stream, baseOffset, exifIfdOffset, littleEndian);

        if (makerNoteRating.HasExplicitRating) return makerNoteRating;

        if (checkEmbeddedJpeg)
        {
            var index = RawPreviewExtractor.Extract(stream);
            foreach (var preview in index.Previews)
            {
                var embedded = ReadFromJpeg(stream, preview.Offset, preview.Length);
                if (embedded.HasExplicitRating) return embedded;
            }
        }

        return PhotoRatingInfo.None;
    }

    private static PhotoRatingInfo ReadExifIfdMakerNote(Stream stream, long baseOffset, long exifIfdOffset, bool le)
    {
        Span<byte> countBuf = stackalloc byte[2];
        if (ReadAt(stream, exifIfdOffset, countBuf) < 2) return PhotoRatingInfo.None;
        var count = ReadUInt16(countBuf, le);
        if (count == 0 || count > 512) return PhotoRatingInfo.None;

        var tableLen = (int)Math.Min(count * 12L, stream.Length - exifIfdOffset - 2);
        if (tableLen < 12) return PhotoRatingInfo.None;
        var table = new byte[tableLen];
        if (ReadAt(stream, exifIfdOffset + 2, table) < tableLen) return PhotoRatingInfo.None;

        for (var i = 0; i < tableLen / 12; i++)
        {
            var entry = table.AsSpan(i * 12, 12);
            var tag = ReadUInt16(entry.Slice(0, 2), le);
            var type = ReadUInt16(entry.Slice(2, 2), le);
            var valCount = ReadUInt32(entry.Slice(4, 4), le);
            var valueBytes = entry.Slice(8, 4);

            if (tag == 0x927C && valCount is >= 12 and <= MaxMetadataChunkBytes)
            {
                var makerOffset = ReadUInt32(valueBytes, le);
                if (makerOffset > 0)
                    return ReadMakerNoteRating(stream, baseOffset, baseOffset + makerOffset, valCount, le);
            }
            else if (tag == 0x4746)
            {
                var val = ReadTiffScalarSigned(type, valueBytes, le);
                if (val is >= 1 and <= 5) return new((int)val, true, "EXIF-Rating");
            }
        }

        return PhotoRatingInfo.None;
    }

    private static PhotoRatingInfo ReadMakerNoteRating(Stream stream, long tiffBaseOffset, long makerOffset, long makerLength, bool containerLe)
    {
        if (makerOffset <= 0 || makerLength < 12 || makerOffset + 12 > stream.Length) return PhotoRatingInfo.None;

        Span<byte> header = stackalloc byte[16];
        var hdrRead = ReadAt(stream, makerOffset, header);
        if (hdrRead < 12) return PhotoRatingInfo.None;

        // Fujifilm MakerNote: "FUJIFILM" + 4-byte LE IFD offset relative to makerOffset
        if (hdrRead >= 12 && Encoding.ASCII.GetString(header.Slice(0, 8)) == "FUJIFILM")
        {
            var fujiIfdRel = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(8, 4));
            if (fujiIfdRel >= 12 && fujiIfdRel < makerLength)
                return ReadMakerNoteIfdTag(stream, makerOffset + fujiIfdRel, true, 0x1431, "Fuji-MakerNote");
            return PhotoRatingInfo.None;
        }

        // Sony MakerNote: "SONY DSC \0\0\0" or "SONY CAM \0\0\0" (12-byte header) or direct IFD
        if (hdrRead >= 12 && (StartsWithAscii(header, "SONY DSC ") || StartsWithAscii(header, "SONY CAM ")))
        {
            return ReadMakerNoteIfdTag(stream, makerOffset + 12, containerLe, 0x2002, "Sony-MakerNote");
        }

        // Some Sony ARW files place the Sony MakerNote IFD directly without the 12-byte prefix.
        var directCount = ReadUInt16(header.Slice(0, 2), containerLe);
        if (directCount is >= 1 and <= 256 && makerLength >= 2 + directCount * 12)
        {
            var directSony = ReadMakerNoteIfdTag(stream, makerOffset, containerLe, 0x2002, "Sony-MakerNote");
            if (directSony.HasExplicitRating) return directSony;
        }

        return PhotoRatingInfo.None;
    }

    private static PhotoRatingInfo ReadMakerNoteIfdTag(Stream stream, long ifdOffset, bool le, ushort targetTag, string source)
    {
        if (ifdOffset <= 0 || ifdOffset + 2 > stream.Length) return PhotoRatingInfo.None;
        Span<byte> countBuf = stackalloc byte[2];
        if (ReadAt(stream, ifdOffset, countBuf) < 2) return PhotoRatingInfo.None;
        var count = ReadUInt16(countBuf, le);
        if (count == 0 || count > 512) return PhotoRatingInfo.None;

        var tableLen = (int)Math.Min(count * 12L, stream.Length - ifdOffset - 2);
        if (tableLen < 12) return PhotoRatingInfo.None;
        var table = new byte[tableLen];
        if (ReadAt(stream, ifdOffset + 2, table) < tableLen) return PhotoRatingInfo.None;

        for (var i = 0; i < tableLen / 12; i++)
        {
            var entry = table.AsSpan(i * 12, 12);
            var tag = ReadUInt16(entry.Slice(0, 2), le);
            if (tag != targetTag) continue;

            var type = ReadUInt16(entry.Slice(2, 2), le);
            var valCount = ReadUInt32(entry.Slice(4, 4), le);
            if (valCount != 1) continue;
            var val = ReadTiffScalarSigned(type, entry.Slice(8, 4), le);
            if (val is >= 1 and <= 5) return new((int)val, true, source);
        }

        return PhotoRatingInfo.None;
    }

    private static PhotoRatingInfo ReadFromRaf(Stream stream)
    {
        if (stream.Length < 108) return PhotoRatingInfo.None;
        Span<byte> buf = stackalloc byte[24];
        if (ReadAt(stream, 84, buf) < 24) return PhotoRatingInfo.None;

        long jpegOffset = BinaryPrimitives.ReadUInt32BigEndian(buf.Slice(0, 4));
        long jpegLength = BinaryPrimitives.ReadUInt32BigEndian(buf.Slice(4, 4));
        if (jpegOffset > 0 && jpegLength >= 16)
        {
            var jpegRating = ReadFromJpeg(stream, jpegOffset, jpegLength);
            if (jpegRating.HasExplicitRating) return jpegRating;
        }

        // CFA container offset at 100, length at 104
        long cfaOffset = BinaryPrimitives.ReadUInt32BigEndian(buf.Slice(16, 4));
        long cfaLength = BinaryPrimitives.ReadUInt32BigEndian(buf.Slice(20, 4));
        if (cfaOffset > 0 && cfaLength >= 16 && cfaOffset + cfaLength <= stream.Length)
        {
            var tiffRating = ReadFromTiffContainer(stream, cfaOffset, cfaLength, checkEmbeddedJpeg: false);
            if (tiffRating.HasExplicitRating) return tiffRating;
        }

        return PhotoRatingInfo.None;
    }

    private static PhotoRatingInfo ReadFromIsoBmff(Stream stream)
    {
        var pos = 0L;
        Span<byte> uuid = stackalloc byte[16];
        var xmpResult = PhotoRatingInfo.None;
        var cmtResult = PhotoRatingInfo.None;
        var heifResult = PhotoRatingInfo.None;

        for (var i = 0; i < 128 && pos + 8 <= stream.Length; i++)
        {
            if (!ReadBoxHeader(stream, pos, stream.Length, out var payloadStart, out var boxEnd, out var boxType))
                break;

            if (boxType == FourCC('u', 'u', 'i', 'd') && payloadStart + 16 <= boxEnd)
            {
                if (ReadAt(stream, payloadStart, uuid) == 16)
                {
                    if (uuid.SequenceEqual(XmpUuid))
                    {
                        var len = (int)Math.Min(boxEnd - (payloadStart + 16), MaxMetadataChunkBytes);
                        if (len > 0)
                        {
                            var bytes = new byte[len];
                            if (ReadAt(stream, payloadStart + 16, bytes) == len)
                            {
                                var parsed = ParseXmpBytes(bytes, "CR3-XMP");
                                if (parsed.HasExplicitRating) return parsed;
                            }
                        }
                    }
                    else if (uuid.SequenceEqual(CanonMetadataUuid) && !cmtResult.HasExplicitRating)
                    {
                        cmtResult = ReadCr3MetadataUuid(stream, payloadStart + 16, boxEnd);
                    }
                }
            }
            else if (boxType == FourCC('m', 'o', 'o', 'v'))
            {
                var moovRating = ReadCr3Moov(stream, payloadStart, boxEnd);
                if (moovRating.HasExplicitRating) xmpResult = PickBest(xmpResult, moovRating);
            }
            else if (boxType == FourCC('m', 'e', 't', 'a') && !heifResult.HasExplicitRating)
            {
                heifResult = ReadHeifMetaBox(stream, payloadStart, boxEnd);
            }

            pos = boxEnd;
        }

        return PickBest(xmpResult, PickBest(cmtResult, heifResult));
    }

    private static PhotoRatingInfo ReadCr3Moov(Stream stream, long start, long end)
    {
        var pos = start;
        Span<byte> uuid = stackalloc byte[16];
        var best = PhotoRatingInfo.None;

        for (var i = 0; i < 64 && pos + 8 <= end; i++)
        {
            if (!ReadBoxHeader(stream, pos, end, out var payloadStart, out var boxEnd, out var boxType))
                break;

            if (boxType == FourCC('u', 'u', 'i', 'd') && payloadStart + 16 <= boxEnd && ReadAt(stream, payloadStart, uuid) == 16)
            {
                if (uuid.SequenceEqual(XmpUuid))
                {
                    var len = (int)Math.Min(boxEnd - (payloadStart + 16), MaxMetadataChunkBytes);
                    if (len > 0)
                    {
                        var bytes = new byte[len];
                        if (ReadAt(stream, payloadStart + 16, bytes) == len)
                        {
                            var parsed = ParseXmpBytes(bytes, "CR3-XMP");
                            if (parsed.HasExplicitRating) return parsed;
                        }
                    }
                }
                else if (uuid.SequenceEqual(CanonMetadataUuid))
                {
                    best = PickBest(best, ReadCr3MetadataUuid(stream, payloadStart + 16, boxEnd));
                }
            }

            pos = boxEnd;
        }

        return best;
    }

    private static PhotoRatingInfo ReadCr3MetadataUuid(Stream stream, long start, long end)
    {
        var pos = start;
        var best = PhotoRatingInfo.None;
        Span<byte> scanBuf = stackalloc byte[96];

        for (var i = 0; i < 64 && pos + 8 <= end; i++)
        {
            if (!ReadBoxHeader(stream, pos, end, out var payloadStart, out var boxEnd, out var boxType))
                break;

            if ((boxType == FourCC('C', 'M', 'T', '1') || boxType == FourCC('C', 'M', 'T', '2')) && !best.HasExplicitRating)
            {
                var len = (int)Math.Min(boxEnd - payloadStart, MaxMetadataChunkBytes);
                if (len >= 12)
                {
                    var tiff = new byte[len];
                    if (ReadAt(stream, payloadStart, tiff) == len)
                    {
                        using var ms = new MemoryStream(tiff, writable: false);
                        best = PickBest(best, ReadFromTiffContainer(ms, 0, tiff.Length, checkEmbeddedJpeg: false));
                    }
                }
            }
            else if ((boxType == FourCC('P', 'R', 'V', 'W') || boxType == FourCC('T', 'H', 'M', 'B')) && !best.HasExplicitRating)
            {
                var scanLen = (int)Math.Min(96, boxEnd - payloadStart);
                if (scanLen >= 3)
                {
                    var buf = scanBuf.Slice(0, scanLen);
                    if (ReadAt(stream, payloadStart, buf) == scanLen)
                    {
                        for (var j = 0; j <= scanLen - 3; j++)
                        {
                            if (buf[j] == 0xFF && buf[j + 1] == 0xD8 && buf[j + 2] == 0xFF)
                            {
                                best = PickBest(best, ReadFromJpeg(stream, payloadStart + j, boxEnd - (payloadStart + j)));
                                break;
                            }
                        }
                    }
                }
            }

            pos = boxEnd;
        }

        return best;
    }

    private static PhotoRatingInfo ReadHeifMetaBox(Stream stream, long payloadStart, long boxEnd)
    {
        // ISO BMFF FullBox: 4 bytes (version + flags) before child boxes
        var pos = payloadStart + 4;
        if (pos + 8 > boxEnd) return PhotoRatingInfo.None;

        var itemTypes = new Dictionary<uint, string>();
        var itemLocations = new List<(uint ItemId, long Offset, long Length)>();

        for (var i = 0; i < 64 && pos + 8 <= boxEnd; i++)
        {
            if (!ReadBoxHeader(stream, pos, boxEnd, out var childPayload, out var childEnd, out var childType))
                break;

            if (childType == FourCC('i', 'i', 'n', 'f'))
                ParseHeifIinf(stream, childPayload, childEnd, itemTypes);
            else if (childType == FourCC('i', 'l', 'o', 'c'))
                ParseHeifIloc(stream, childPayload, childEnd, itemLocations);

            pos = childEnd;
        }

        var best = PhotoRatingInfo.None;
        foreach (var (itemId, offset, length) in itemLocations)
        {
            if (!itemTypes.TryGetValue(itemId, out var type)) continue;
            if (length <= 0 || length > MaxMetadataChunkBytes || offset < 0 || offset + length > stream.Length) continue;

            if (type == "mime")
            {
                var bytes = new byte[length];
                if (ReadAt(stream, offset, bytes) == length)
                {
                    var parsed = ParseXmpBytes(bytes, "HEIC-XMP");
                    if (parsed.HasExplicitRating) return parsed;
                }
            }
            else if (type == "Exif" && length > 10)
            {
                var bytes = new byte[length];
                if (ReadAt(stream, offset, bytes) == length)
                {
                    var tiffOffset = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(0, 4));
                    var start = 4 + (int)tiffOffset;
                    if (start >= 4 && start + 8 <= bytes.Length)
                    {
                        using var ms = new MemoryStream(bytes, start, bytes.Length - start, writable: false);
                        best = PickBest(best, ReadFromTiffContainer(ms, 0, ms.Length, checkEmbeddedJpeg: false));
                    }
                }
            }
        }

        return best;
    }

    private static void ParseHeifIinf(Stream stream, long payloadStart, long boxEnd, Dictionary<uint, string> itemTypes)
    {
        if (payloadStart + 6 > boxEnd) return;
        Span<byte> hdr = stackalloc byte[6];
        if (ReadAt(stream, payloadStart, hdr) < 6) return;
        var version = hdr[0];
        var entryCount = version == 0 ? BinaryPrimitives.ReadUInt16BigEndian(hdr.Slice(4, 2)) : 0u;
        var pos = payloadStart + 6;
        if (version > 0)
        {
            if (payloadStart + 8 > boxEnd) return;
            Span<byte> count4 = stackalloc byte[4];
            if (ReadAt(stream, payloadStart + 4, count4) < 4) return;
            entryCount = BinaryPrimitives.ReadUInt32BigEndian(count4);
            pos = payloadStart + 8;
        }

        Span<byte> infeBuf = stackalloc byte[64];
        for (var i = 0; i < Math.Min(entryCount, 256) && pos + 8 <= boxEnd; i++)
        {
            if (!ReadBoxHeader(stream, pos, boxEnd, out var infePayload, out var infeEnd, out var infeType)) break;
            if (infeType == FourCC('i', 'n', 'f', 'e') && infePayload + 8 <= infeEnd)
            {
                var len = (int)Math.Min(infeEnd - infePayload, 64);
                var buf = infeBuf.Slice(0, len);
                if (ReadAt(stream, infePayload, buf) == len)
                {
                    var infeVer = buf[0];
                    if (infeVer == 2 && len >= 12)
                    {
                        uint itemId = BinaryPrimitives.ReadUInt16BigEndian(buf.Slice(4, 2));
                        var itemType = Encoding.ASCII.GetString(buf.Slice(8, 4));
                        itemTypes[itemId] = itemType;
                    }
                    else if (infeVer == 3 && len >= 14)
                    {
                        var itemId = BinaryPrimitives.ReadUInt32BigEndian(buf.Slice(4, 4));
                        var itemType = Encoding.ASCII.GetString(buf.Slice(10, 4));
                        itemTypes[itemId] = itemType;
                    }
                }
            }
            pos = infeEnd;
        }
    }

    private static void ParseHeifIloc(Stream stream, long payloadStart, long boxEnd, List<(uint ItemId, long Offset, long Length)> locations)
    {
        var len = (int)Math.Min(boxEnd - payloadStart, 8192);
        if (len < 8) return;
        var buf = new byte[len];
        if (ReadAt(stream, payloadStart, buf) < len) return;

        var version = buf[0];
        var offsetSize = (buf[4] >> 4) & 0x0F;
        var lengthSize = buf[4] & 0x0F;
        var baseOffsetSize = (buf[5] >> 4) & 0x0F;
        var indexSize = version is 1 or 2 ? buf[5] & 0x0F : 0;

        var cursor = 6;
        uint itemCount;
        if (version < 2)
        {
            if (cursor + 2 > len) return;
            itemCount = BinaryPrimitives.ReadUInt16BigEndian(buf.AsSpan(cursor, 2));
            cursor += 2;
        }
        else if (version == 2)
        {
            if (cursor + 4 > len) return;
            itemCount = BinaryPrimitives.ReadUInt32BigEndian(buf.AsSpan(cursor, 4));
            cursor += 4;
        }
        else return;

        for (var i = 0; i < Math.Min(itemCount, 256) && cursor < len; i++)
        {
            uint itemId;
            if (version < 2)
            {
                if (cursor + 2 > len) break;
                itemId = BinaryPrimitives.ReadUInt16BigEndian(buf.AsSpan(cursor, 2));
                cursor += 2;
            }
            else
            {
                if (cursor + 4 > len) break;
                itemId = BinaryPrimitives.ReadUInt32BigEndian(buf.AsSpan(cursor, 4));
                cursor += 4;
            }

            var constructionMethod = 0;
            if (version is 1 or 2)
            {
                if (cursor + 2 > len) break;
                constructionMethod = BinaryPrimitives.ReadUInt16BigEndian(buf.AsSpan(cursor, 2)) & 0x0F;
                cursor += 2;
            }

            if (cursor + 2 + baseOffsetSize + 2 > len) break;
            var dataRefIndex = BinaryPrimitives.ReadUInt16BigEndian(buf.AsSpan(cursor, 2));
            cursor += 2;
            var baseOffset = ReadSizedUInt(buf.AsSpan(cursor, baseOffsetSize));
            cursor += baseOffsetSize;
            var extentCount = BinaryPrimitives.ReadUInt16BigEndian(buf.AsSpan(cursor, 2));
            cursor += 2;

            for (var e = 0; e < extentCount; e++)
            {
                if (cursor + indexSize + offsetSize + lengthSize > len) break;
                cursor += indexSize;
                var extOffset = ReadSizedUInt(buf.AsSpan(cursor, offsetSize));
                cursor += offsetSize;
                var extLength = ReadSizedUInt(buf.AsSpan(cursor, lengthSize));
                cursor += lengthSize;

                if (e == 0 && extentCount == 1 && constructionMethod == 0 && dataRefIndex == 0)
                    locations.Add((itemId, baseOffset + extOffset, extLength));
            }
        }
    }

    private static PhotoRatingInfo ReadFromPng(Stream stream)
    {
        var pos = 8L;
        Span<byte> hdr = stackalloc byte[8];
        var best = PhotoRatingInfo.None;

        for (var i = 0; i < 256 && pos + 12 <= stream.Length; i++)
        {
            if (ReadAt(stream, pos, hdr) < 8) break;
            var chunkLen = BinaryPrimitives.ReadUInt32BigEndian(hdr.Slice(0, 4));
            var chunkType = BinaryPrimitives.ReadUInt32BigEndian(hdr.Slice(4, 4));
            var dataPos = pos + 8;
            var nextPos = dataPos + chunkLen + 4;
            if (nextPos > stream.Length) break;

            if (chunkType == FourCC('i', 'T', 'X', 't') && chunkLen is > 25 and <= MaxMetadataChunkBytes)
            {
                var data = new byte[chunkLen];
                if (ReadAt(stream, dataPos, data) == chunkLen)
                {
                    var nullIdx = Array.IndexOf(data, (byte)0);
                    if (nullIdx > 0 && Encoding.ASCII.GetString(data, 0, nullIdx) == "XML:com.adobe.adobe.xmp")
                    {
                        var parsed = ParsePngITXtXmp(data, nullIdx);
                        if (parsed.HasExplicitRating) return parsed;
                    }
                }
            }
            else if (chunkType == FourCC('e', 'X', 'I', 'f') && chunkLen is >= 12 and <= MaxMetadataChunkBytes)
            {
                var data = new byte[chunkLen];
                if (ReadAt(stream, dataPos, data) == chunkLen)
                {
                    using var ms = new MemoryStream(data, writable: false);
                    best = PickBest(best, ReadFromTiffContainer(ms, 0, data.Length, checkEmbeddedJpeg: false));
                }
            }
            else if (chunkType == FourCC('I', 'E', 'N', 'D'))
            {
                break;
            }

            pos = nextPos;
        }

        return best;
    }

    private static PhotoRatingInfo ParsePngITXtXmp(byte[] data, int keywordEnd)
    {
        // iTXt: keyword\0 + compressionFlag(1) + compressionMethod(1) + languageTag\0 + translatedKeyword\0 + text
        var cursor = keywordEnd + 1;
        if (cursor + 2 >= data.Length) return PhotoRatingInfo.None;
        var compressionFlag = data[cursor];
        if (compressionFlag != 0) return PhotoRatingInfo.None;
        cursor += 2;
        var langNull = Array.IndexOf(data, (byte)0, cursor);
        if (langNull < 0) return PhotoRatingInfo.None;
        cursor = langNull + 1;
        var transNull = Array.IndexOf(data, (byte)0, cursor);
        if (transNull < 0) return PhotoRatingInfo.None;
        cursor = transNull + 1;
        if (cursor >= data.Length) return PhotoRatingInfo.None;
        return ParseXmpBytes(data.AsSpan(cursor), "PNG-XMP");
    }

    public static PhotoRatingInfo ParseXmpBytes(ReadOnlySpan<byte> rawBytes, string source)
    {
        if (rawBytes.IsEmpty) return PhotoRatingInfo.None;
        var text = Encoding.UTF8.GetString(rawBytes).Trim('\0', ' ', '\t', '\r', '\n');
        if (text.Length == 0) return PhotoRatingInfo.None;

        var start = text.IndexOf("<x:xmpmeta", StringComparison.OrdinalIgnoreCase);
        if (start < 0) start = text.IndexOf("<rdf:RDF", StringComparison.OrdinalIgnoreCase);
        if (start >= 0) text = text[start..];

        var endTag = text.LastIndexOf("</x:xmpmeta>", StringComparison.OrdinalIgnoreCase);
        if (endTag >= 0) text = text[..(endTag + "</x:xmpmeta>".Length)];
        else
        {
            endTag = text.LastIndexOf("</rdf:RDF>", StringComparison.OrdinalIgnoreCase);
            if (endTag >= 0) text = text[..(endTag + "</rdf:RDF>".Length)];
        }

        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true,
                IgnoreWhitespace = true
            };
            using var stringReader = new StringReader(text);
            using var reader = XmlReader.Create(stringReader, settings);
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element) continue;

                if (IsXmpRatingName(reader.LocalName, reader.NamespaceURI, reader.Prefix))
                {
                    var content = reader.ReadElementContentAsString();
                    if (TryParseRatingText(content, out var elemRating))
                        return new(elemRating, true, source);
                    continue;
                }

                if (reader.HasAttributes)
                {
                    for (var i = 0; i < reader.AttributeCount; i++)
                    {
                        reader.MoveToAttribute(i);
                        if (IsXmpRatingName(reader.LocalName, reader.NamespaceURI, reader.Prefix) &&
                            TryParseRatingText(reader.Value, out var attrRating))
                        {
                            return new(attrRating, true, source);
                        }
                    }
                    reader.MoveToElement();
                }
            }
        }
        catch (XmlException) { }

        return PhotoRatingInfo.None;
    }

    private static bool IsXmpRatingName(string localName, string namespaceUri, string prefix)
    {
        if (!string.Equals(localName, "Rating", StringComparison.Ordinal)) return false;
        if (string.Equals(namespaceUri, "http://ns.adobe.com/xap/1.0/", StringComparison.OrdinalIgnoreCase)) return true;
        return prefix is "xmp" or "xap";
    }

    private static bool TryParseRatingText(string? value, out int rating)
    {
        rating = 0;
        if (string.IsNullOrWhiteSpace(value)) return false;
        if (!double.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) || !double.IsFinite(parsed))
            return false;
        var rounded = (int)Math.Round(parsed, MidpointRounding.AwayFromZero);
        if (rounded <= 0) { rating = 0; return true; }
        rating = Math.Clamp(rounded, 0, 5);
        return true;
    }

    private static int MapRatingPercent(long percent) => percent switch
    {
        <= 0 => 0,
        < 20 => 1,
        < 40 => 2,
        < 60 => 3,
        < 80 => 4,
        <= 100 => 5,
        _ => 0
    };

    private static PhotoRatingInfo PickBest(PhotoRatingInfo preferred, PhotoRatingInfo fallback)
        => preferred.HasExplicitRating ? preferred : fallback;

    private static byte[]? ReadIfdValueBytes(Stream stream, long baseOffset, ushort type, uint count, ReadOnlySpan<byte> valueBytes, bool le)
    {
        var elemSize = type switch
        {
            1 or 2 or 6 or 7 => 1,
            3 or 8 => 2,
            4 or 9 or 11 => 4,
            5 or 10 or 12 => 8,
            _ => 1
        };
        var byteLen = (long)count * elemSize;
        if (byteLen <= 0 || byteLen > MaxMetadataChunkBytes) return null;

        if (byteLen <= 4)
            return valueBytes.Slice(0, (int)byteLen).ToArray();

        var offset = baseOffset + ReadUInt32(valueBytes, le);
        if (offset < 0 || offset + byteLen > stream.Length) return null;
        var result = new byte[byteLen];
        return ReadAt(stream, offset, result) == byteLen ? result : null;
    }

    private static void EnqueueSubIfds(Stream stream, long baseOffset, ushort type, uint count, ReadOnlySpan<byte> valueBytes, bool le, Queue<(long, bool)> queue)
    {
        if (type is not (4 or 13)) return;
        var n = (int)Math.Min(count, 16);
        if (n == 1)
        {
            long sub = ReadUInt32(valueBytes, le);
            if (sub > 0) queue.Enqueue((baseOffset + sub, false));
            return;
        }
        long arrayOffset = baseOffset + ReadUInt32(valueBytes, le);
        if (arrayOffset <= 0 || arrayOffset + n * 4L > stream.Length) return;
        Span<byte> offsets = stackalloc byte[n * 4];
        if (ReadAt(stream, arrayOffset, offsets) < n * 4) return;
        for (var i = 0; i < n; i++)
        {
            long sub = ReadUInt32(offsets.Slice(i * 4, 4), le);
            if (sub > 0) queue.Enqueue((baseOffset + sub, false));
        }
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

    private static bool IsTiffHeader(ReadOnlySpan<byte> data)
    {
        if (data.Length < 8) return false;
        bool le;
        if (data[0] == (byte)'I' && data[1] == (byte)'I') le = true;
        else if (data[0] == (byte)'M' && data[1] == (byte)'M') le = false;
        else return false;

        var magic = ReadUInt16(data.Slice(2, 2), le);
        return magic is 0x002A or 0x4F52 or 0x5352 or 0x0055;
    }

    private static long ReadTiffScalarSigned(ushort type, ReadOnlySpan<byte> valueBytes, bool le) => type switch
    {
        1 or 7 => valueBytes[0],
        6 => (sbyte)valueBytes[0],
        3 => ReadUInt16(valueBytes.Slice(0, 2), le),
        8 => le ? BinaryPrimitives.ReadInt16LittleEndian(valueBytes.Slice(0, 2)) : BinaryPrimitives.ReadInt16BigEndian(valueBytes.Slice(0, 2)),
        9 => le ? BinaryPrimitives.ReadInt32LittleEndian(valueBytes) : BinaryPrimitives.ReadInt32BigEndian(valueBytes),
        _ => ReadUInt32(valueBytes, le)
    };

    private static long ReadSizedUInt(ReadOnlySpan<byte> bytes)
    {
        long val = 0;
        for (var i = 0; i < bytes.Length; i++)
            val = (val << 8) | bytes[i];
        return val;
    }

    private static ushort ReadUInt16(ReadOnlySpan<byte> data, bool littleEndian)
        => littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(data) : BinaryPrimitives.ReadUInt16BigEndian(data);

    private static uint ReadUInt32(ReadOnlySpan<byte> data, bool littleEndian)
        => littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(data) : BinaryPrimitives.ReadUInt32BigEndian(data);

    private static uint FourCC(char a, char b, char c, char d)
        => ((uint)a << 24) | ((uint)b << 16) | ((uint)c << 8) | d;

    private static bool IsFourCC(ReadOnlySpan<byte> span, char a, char b, char c, char d)
        => span.Length >= 4 && span[0] == a && span[1] == b && span[2] == c && span[3] == d;

    private static bool StartsWithAscii(ReadOnlySpan<byte> span, string prefix)
    {
        if (span.Length < prefix.Length) return false;
        for (var i = 0; i < prefix.Length; i++)
            if (span[i] != (byte)prefix[i]) return false;
        return true;
    }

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
