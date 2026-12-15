using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Writer;

namespace Epms.Kernel.Files;

public static class ScrubOutcome
{
    /// <summary>Identifying metadata was found and removed.</summary>
    public const string Stripped = "stripped";
    /// <summary>A supported format with nothing to remove.</summary>
    public const string Unchanged = "unchanged";
    /// <summary>A format the scrubber does not rewrite; the file is kept as uploaded.</summary>
    public const string Unsupported = "unsupported";
    /// <summary>The file could not be rewritten (damaged or encrypted); it is kept as uploaded.</summary>
    public const string Failed = "failed";
}

public sealed record ScrubResult(byte[] Content, string Outcome, string Format);

/// <summary>
/// Removes metadata that can identify the person who made a file (camera GPS and serials, author names, template paths)
/// before it is stored. Used for uploads whose owner module opts in (anonymous speak-up evidence, R-M16-2).
/// The format is detected from the content, never from the declared type.
/// </summary>
public interface IMetadataScrubber
{
    ScrubResult Scrub(byte[] content);
}

public sealed class MetadataScrubber : IMetadataScrubber
{
    public ScrubResult Scrub(byte[] content)
    {
        var format = Detect(content);
        try
        {
            var cleaned = format switch
            {
                "jpeg" => Jpeg.Scrub(content),
                "png" => Png.Scrub(content),
                "webp" => WebP.Scrub(content),
                "ooxml" => Ooxml.Scrub(content),
                "pdf" => Pdf.Scrub(content),
                _ => null,
            };
            if (cleaned is null) return new ScrubResult(content, ScrubOutcome.Unsupported, format);
            return cleaned.AsSpan().SequenceEqual(content)
                ? new ScrubResult(content, ScrubOutcome.Unchanged, format)
                : new ScrubResult(cleaned, ScrubOutcome.Stripped, format);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return new ScrubResult(content, ScrubOutcome.Failed, format);
        }
    }

    internal static string Detect(byte[] b)
    {
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return "jpeg";
        if (b.Length >= 8 && b.AsSpan(0, 8).SequenceEqual(Png.Signature)) return "png";
        if (b.Length >= 12 && Ascii(b, 0, 4) == "RIFF" && Ascii(b, 8, 4) == "WEBP") return "webp";
        if (b.Length >= 5 && Ascii(b, 0, 5) == "%PDF-") return "pdf";
        if (b.Length >= 4 && b[0] == 0x50 && b[1] == 0x4B && b[2] == 0x03 && b[3] == 0x04 && Ooxml.IsPackage(b)) return "ooxml";
        return "other";
    }

    private static string Ascii(byte[] b, int offset, int count) => Encoding.ASCII.GetString(b, offset, count);

    /// <summary>JPEG: drop APP1 (EXIF/XMP), APP13 (IPTC), comments and other APPn; keep JFIF, ICC and Adobe.
    /// Lossless (no re-encode). The EXIF orientation is kept in a minimal APP1 so photos are not shown rotated.</summary>
    internal static class Jpeg
    {
        public static byte[] Scrub(byte[] b)
        {
            using var output = new MemoryStream(b.Length);
            output.Write(b, 0, 2); // SOI
            ushort? orientation = null;
            var orientationWritten = false;
            var i = 2;
            while (i < b.Length)
            {
                if (b[i] != 0xFF) throw new InvalidDataException("jpeg marker expected");
                var marker = b[i + 1];
                if (marker == 0xFF) { i++; continue; } // fill byte
                if (marker == 0xD9 || (marker >= 0xD0 && marker <= 0xD7) || marker == 0x01)
                {
                    output.Write(b, i, 2);
                    i += 2;
                    continue;
                }
                var length = BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(i + 2, 2));
                var end = i + 2 + length;
                if (length < 2 || end > b.Length) throw new InvalidDataException("jpeg segment overruns the file");
                var payload = b.AsSpan(i + 4, length - 2);
                if (marker == 0xDA) // start of scan: the rest is entropy-coded data
                {
                    WriteOrientation(output, orientation, ref orientationWritten);
                    output.Write(b, i, b.Length - i);
                    return output.ToArray();
                }
                var keep = marker switch
                {
                    0xE0 => true,                                                // JFIF / JFXX
                    0xE2 => payload.StartsWith("ICC_PROFILE\0"u8),               // colour profile
                    0xEE => true,                                                // Adobe (colour transform)
                    0xE1 => false,                                               // EXIF / XMP
                    0xFE => false,                                               // comment
                    >= 0xE3 and <= 0xEF => false,                                // other application data (IPTC in APP13)
                    _ => true,                                                   // tables, frame headers
                };
                if (marker == 0xE1 && payload.StartsWith("Exif\0\0"u8)) orientation ??= ReadOrientation(payload[6..]);
                if (keep)
                {
                    if (marker is not (0xE0 or 0xE2 or 0xEE)) WriteOrientation(output, orientation, ref orientationWritten);
                    output.Write(b, i, end - i);
                }
                i = end;
            }
            return output.ToArray();
        }

        private static void WriteOrientation(Stream output, ushort? orientation, ref bool written)
        {
            if (written || orientation is null or 1) return;
            written = true;
            // APP1 "Exif\0\0" + big-endian TIFF header + IFD0 with one entry (0x0112 Orientation, SHORT, 1) + no next IFD.
            Span<byte> seg = stackalloc byte[2 + 2 + 6 + 8 + 2 + 12 + 4];
            seg[0] = 0xFF; seg[1] = 0xE1;
            BinaryPrimitives.WriteUInt16BigEndian(seg[2..], (ushort)(seg.Length - 2));
            "Exif\0\0"u8.CopyTo(seg[4..]);
            var t = seg[10..];
            t[0] = (byte)'M'; t[1] = (byte)'M';
            BinaryPrimitives.WriteUInt16BigEndian(t[2..], 42);
            BinaryPrimitives.WriteUInt32BigEndian(t[4..], 8);
            BinaryPrimitives.WriteUInt16BigEndian(t[8..], 1);
            BinaryPrimitives.WriteUInt16BigEndian(t[10..], 0x0112);
            BinaryPrimitives.WriteUInt16BigEndian(t[12..], 3);
            BinaryPrimitives.WriteUInt32BigEndian(t[14..], 1);
            BinaryPrimitives.WriteUInt16BigEndian(t[18..], orientation.Value);
            BinaryPrimitives.WriteUInt16BigEndian(t[20..], 0);
            BinaryPrimitives.WriteUInt32BigEndian(t[22..], 0);
            output.Write(seg);
        }

        internal static ushort? ReadOrientation(ReadOnlySpan<byte> tiff)
        {
            if (tiff.Length < 8) return null;
            var little = tiff[0] == (byte)'I' && tiff[1] == (byte)'I';
            if (!little && !(tiff[0] == (byte)'M' && tiff[1] == (byte)'M')) return null;
            static ushort U16(ReadOnlySpan<byte> t, bool le, int at) => le ? BinaryPrimitives.ReadUInt16LittleEndian(t[at..]) : BinaryPrimitives.ReadUInt16BigEndian(t[at..]);
            var offset = little ? BinaryPrimitives.ReadUInt32LittleEndian(tiff[4..]) : BinaryPrimitives.ReadUInt32BigEndian(tiff[4..]);
            if (offset < 8 || offset + 2 > (uint)tiff.Length) return null;
            var ifd = (int)offset;
            var count = U16(tiff, little, ifd);
            for (var e = 0; e < count; e++)
            {
                var at = ifd + 2 + e * 12;
                if (at + 12 > tiff.Length) return null;
                if (U16(tiff, little, at) == 0x0112 && U16(tiff, little, at + 2) == 3)
                {
                    var v = U16(tiff, little, at + 8);
                    return v is >= 1 and <= 8 ? v : null;
                }
            }
            return null;
        }
    }

    /// <summary>PNG: drop text (tEXt/zTXt/iTXt), EXIF (eXIf) and time (tIME) chunks.</summary>
    internal static class Png
    {
        public static readonly byte[] Signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        private static readonly HashSet<string> Drop = ["tEXt", "zTXt", "iTXt", "eXIf", "tIME"];

        public static byte[] Scrub(byte[] b)
        {
            using var output = new MemoryStream(b.Length);
            output.Write(Signature);
            var i = 8;
            while (i < b.Length)
            {
                if (i + 12 > b.Length) throw new InvalidDataException("png chunk overruns the file");
                var length = (int)BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(i, 4));
                var type = Encoding.ASCII.GetString(b, i + 4, 4);
                var total = 12 + length;
                if (length < 0 || i + total > b.Length) throw new InvalidDataException("png chunk overruns the file");
                if (!Drop.Contains(type)) output.Write(b, i, total);
                i += total;
                if (type == "IEND") break;
            }
            return output.ToArray();
        }
    }

    /// <summary>WebP: drop the EXIF and XMP chunks and clear their flags in VP8X.</summary>
    internal static class WebP
    {
        public static byte[] Scrub(byte[] b)
        {
            using var body = new MemoryStream(b.Length);
            body.Write("WEBP"u8);
            var i = 12;
            var riffEnd = Math.Min(b.Length, 8 + (int)BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(4, 4)));
            while (i + 8 <= riffEnd)
            {
                var fourcc = Encoding.ASCII.GetString(b, i, 4);
                var size = (int)BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(i + 4, 4));
                var padded = size + (size & 1);
                if (size < 0 || i + 8 + size > b.Length) throw new InvalidDataException("webp chunk overruns the file");
                var take = Math.Min(8 + padded, b.Length - i);
                if (fourcc is "EXIF" or "XMP ") { i += take; continue; }
                var chunk = b.AsSpan(i, take).ToArray();
                if (fourcc == "VP8X" && size >= 1) chunk[8] &= unchecked((byte)~0x0C); // EXIF (0x08) and XMP (0x04) flags
                body.Write(chunk);
                i += take;
            }
            var payload = body.ToArray();
            var output = new byte[8 + payload.Length];
            "RIFF"u8.CopyTo(output);
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(4), (uint)payload.Length);
            payload.CopyTo(output, 8);
            return output;
        }
    }

    /// <summary>Office Open XML (docx/xlsx/pptx): clear author, last-modified-by, last-printed, company, manager,
    /// template path and custom properties. Everything else in the package is copied unchanged.</summary>
    internal static class Ooxml
    {
        private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
        private static readonly XNamespace Cp = "http://schemas.openxmlformats.org/package/2006/metadata/core-properties";
        private static readonly XNamespace Ep = "http://schemas.openxmlformats.org/officeDocument/2006/extended-properties";
        private static readonly XName[] CoreDrop = [Dc + "creator", Cp + "lastModifiedBy", Cp + "lastPrinted"];
        private static readonly string[] AppDrop = ["Company", "Manager", "Template", "HyperlinkBase"];

        public static bool IsPackage(byte[] b)
        {
            try
            {
                using var zip = new ZipArchive(new MemoryStream(b, writable: false), ZipArchiveMode.Read);
                return zip.GetEntry("[Content_Types].xml") is not null;
            }
            catch (InvalidDataException) { return false; }
        }

        public static byte[] Scrub(byte[] b)
        {
            using var source = new ZipArchive(new MemoryStream(b, writable: false), ZipArchiveMode.Read);
            var changed = false;
            using var output = new MemoryStream(b.Length);
            using (var target = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var entry in source.Entries)
                {
                    var rewritten = entry.FullName switch
                    {
                        "docProps/core.xml" => Rewrite(entry, doc => Remove(doc.Root!.Elements().Where(e => CoreDrop.Contains(e.Name)))),
                        "docProps/app.xml" => Rewrite(entry, doc => Remove(doc.Root!.Elements().Where(e => e.Name.Namespace == Ep && AppDrop.Contains(e.Name.LocalName)))),
                        "docProps/custom.xml" => Rewrite(entry, doc => Remove(doc.Root!.Elements())),
                        _ => null,
                    };
                    var copy = target.CreateEntry(entry.FullName, CompressionLevel.Optimal);
                    copy.LastWriteTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
                    using var to = copy.Open();
                    if (rewritten is not null) { to.Write(rewritten); changed = true; }
                    else { using var from = entry.Open(); from.CopyTo(to); }
                }
            }
            return changed ? output.ToArray() : b;
        }

        private static bool Remove(IEnumerable<XElement> elements)
        {
            var list = elements.ToList();
            foreach (var e in list) e.Remove();
            return list.Count > 0;
        }

        private static byte[]? Rewrite(ZipArchiveEntry entry, Func<XDocument, bool> edit)
        {
            XDocument doc;
            using (var s = entry.Open()) doc = XDocument.Load(s);
            if (doc.Root is null || !edit(doc)) return null;
            using var ms = new MemoryStream();
            doc.Save(ms, SaveOptions.DisableFormatting);
            return ms.ToArray();
        }
    }

    /// <summary>PDF: copy every page into a new document. The document information dictionary (author, creator,
    /// producer) and the XMP metadata stream are not carried over.</summary>
    internal static class Pdf
    {
        public static byte[] Scrub(byte[] b)
        {
            using var source = PdfDocument.Open(b);
            var info = source.Information;
            var hasXmp = source.TryGetXmpMetadata(out _);
            if (!hasXmp && string.IsNullOrEmpty(info.Author) && string.IsNullOrEmpty(info.Creator) && string.IsNullOrEmpty(info.Producer)
                && string.IsNullOrEmpty(info.Title) && string.IsNullOrEmpty(info.Subject) && string.IsNullOrEmpty(info.Keywords))
                return b;
            using var builder = new PdfDocumentBuilder();
            builder.DocumentInformation.Producer = string.Empty; // no tool name either
            for (var p = 1; p <= source.NumberOfPages; p++) builder.AddPage(source, p);
            return builder.Build();
        }
    }
}
