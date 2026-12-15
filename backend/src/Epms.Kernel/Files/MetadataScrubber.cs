using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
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

public sealed record ScrubResult(byte[] Content, string Outcome, string Format)
{
    /// <summary>Allowlist, fail closed: only formats the scrubber cleaned (JPEG, PNG, WebP, PDF, Office Open XML) or plain text
    /// (no hidden fields) are safe. Anything else (HEIC, TIFF, video, legacy .doc, ODF, RTF, archives, unknown binaries) or a
    /// failed rewrite may still name or locate its author, so an opted-in module must refuse it.</summary>
    public bool MayIdentify => Outcome is ScrubOutcome.Failed or ScrubOutcome.Unsupported;
}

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
                "text" => content, // plain UTF-8 text has no hidden fields: what you see is all there is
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
        if (b.Length >= 4 && ((b[0] == (byte)'I' && b[1] == (byte)'I' && b[2] == 42 && b[3] == 0) || (b[0] == (byte)'M' && b[1] == (byte)'M' && b[2] == 0 && b[3] == 42))) return "tiff";
        if (b.Length >= 12 && Ascii(b, 4, 4) == "ftyp")
        {
            var brand = Ascii(b, 8, 4);
            return brand is "heic" or "heix" or "hevc" or "hevx" or "heim" or "heis" or "mif1" or "msf1" or "avif" ? "heif" : "isobmff"; // phone video (mp4/mov)
        }
        if (b.Length >= 8 && Ascii(b, 4, 4) is "moov" or "mdat" or "wide" or "free") return "isobmff"; // older QuickTime
        if (IsPlainText(b)) return "text";
        return "other";
    }

    /// <summary>
    /// Plain text with nothing an application could hide: UTF-8 without NUL or control characters (other than tab/CR/LF/FF),
    /// and not a text-encoded document — markup (XML, HTML, SVG, flat ODF), RTF (\author, \operator), vCard/vCalendar or an
    /// exported e-mail (headers) — all of which open in an app that shows the body and hides who made it.
    /// </summary>
    internal static bool IsPlainText(byte[] b)
    {
        if (b.Length == 0) return false;
        var span = b.AsSpan();
        if (span.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) span = span[3..];
        foreach (var c in span) if (c < 0x20 && c is not (0x09 or 0x0A or 0x0D or 0x0C)) return false;
        string text;
        try { text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(span); }
        catch (DecoderFallbackException) { return false; }
        var start = text.TrimStart();
        if (start.StartsWith('<') || start.StartsWith("{\\rtf", StringComparison.OrdinalIgnoreCase)) return false;
        var head = text.Length > 8192 ? text[..8192] : text;
        if (StructuredLine.IsMatch(head)) return false;
        return MailHeader.Matches(head).Select(m => m.Groups[1].Value.ToLowerInvariant()).Distinct().Count() < 2;
    }

    private static readonly Regex StructuredLine = new(@"^\s*BEGIN:(VCARD|VCALENDAR|VEVENT)\b", RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex MailHeader = new(@"^(From|To|Cc|Bcc|Date|Subject|Received|Return-Path|Message-ID|MIME-Version|Content-Type|Reply-To|X-[A-Za-z-]+):[ \t]",
        RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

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
    /// template path and custom properties, and the people named in comments and tracked changes. Everything else is copied
    /// unchanged. Packages that expand beyond the limits (zip bombs) are refused.</summary>
    internal static class Ooxml
    {
        internal const long MaxExpandedBytes = 256L * 1024 * 1024;
        internal const long MaxRatio = 200;
        private const string Anonymous = "-";
        private static readonly XNamespace W15 = "http://schemas.microsoft.com/office/word/2012/wordml";
        // Fully qualified XML names of the people fields (the attribute/element is called author in all three vocabularies).
        private static readonly XName WordAuthor = "{http://schemas.openxmlformats.org/wordprocessingml/2006/main}author";
        private static readonly XName WordInitials = "{http://schemas.openxmlformats.org/wordprocessingml/2006/main}initials";
        private static readonly XName SheetAuthor = "{http://schemas.openxmlformats.org/spreadsheetml/2006/main}author";
        private static readonly XName PersonAuthor = "{http://schemas.microsoft.com/office/word/2012/wordml}author";
        private static readonly XmlReaderSettings Xml = new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 64L * 1024 * 1024 };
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
            long expanded = 0;
            foreach (var e in source.Entries)
            {
                expanded += e.Length;
                if (expanded > MaxExpandedBytes || (e.CompressedLength > 0 && e.Length / e.CompressedLength > MaxRatio) || (e.CompressedLength == 0 && e.Length > 0))
                    throw new InvalidDataException("package expands beyond the limits");
            }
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
                        "word/people.xml" => Rewrite(entry, AnonymisePeople),
                        "ppt/commentAuthors.xml" => Rewrite(entry, doc => Blank(doc.Descendants().Attributes().Where(a => a.Name.LocalName is "name" or "initials"))),
                        var n when n.StartsWith("word/", StringComparison.Ordinal) && n.EndsWith(".xml", StringComparison.Ordinal) =>
                            Rewrite(entry, doc => Blank(doc.Descendants().Attributes().Where(a => a.Name == WordAuthor || a.Name == WordInitials))),
                        var n when n.StartsWith("xl/comments", StringComparison.Ordinal) && n.EndsWith(".xml", StringComparison.Ordinal) =>
                            Rewrite(entry, doc => BlankText(doc.Descendants(SheetAuthor))),
                        _ => null,
                    };
                    var copy = target.CreateEntry(entry.FullName, CompressionLevel.Optimal);
                    copy.LastWriteTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
                    using var to = copy.Open();
                    if (rewritten is not null) { to.Write(rewritten); changed = true; }
                    else { using var from = entry.Open(); CopyLimited(from, to, entry.Length); }
                }
            }
            return changed ? output.ToArray() : b;
        }

        /// <summary>Copies at most the declared size (+1 byte to detect a lying header).</summary>
        private static void CopyLimited(Stream from, Stream to, long declared)
        {
            var buffer = new byte[81920];
            long total = 0;
            int n;
            while ((n = from.Read(buffer, 0, buffer.Length)) > 0)
            {
                total += n;
                if (total > declared) throw new InvalidDataException("entry larger than declared");
                to.Write(buffer, 0, n);
            }
        }

        private static bool Blank(IEnumerable<XAttribute> attributes)
        {
            var changed = false;
            foreach (var a in attributes.ToList())
                if (a.Value != Anonymous) { a.Value = Anonymous; changed = true; }
            return changed;
        }

        private static bool BlankText(IEnumerable<XElement> elements)
        {
            var changed = false;
            foreach (var e in elements.ToList())
                if (e.Value != Anonymous) { e.Value = Anonymous; changed = true; }
            return changed;
        }

        /// <summary>word/people.xml names everyone who commented or tracked a change, with their account ids (often an e-mail).</summary>
        private static bool AnonymisePeople(XDocument doc)
        {
            var presence = doc.Descendants(W15 + "presenceInfo").ToList();
            foreach (var p in presence) p.Remove();
            return Blank(doc.Descendants(W15 + "person").Attributes(PersonAuthor)) | presence.Count > 0;
        }

        private static bool Remove(IEnumerable<XElement> elements)
        {
            var list = elements.ToList();
            foreach (var e in list) e.Remove();
            return list.Count > 0;
        }

        private static byte[]? Rewrite(ZipArchiveEntry entry, Func<XDocument, bool> edit)
        {
            if (entry.Length > MaxExpandedBytes) throw new InvalidDataException("part too large");
            XDocument doc;
            using (var s = entry.Open())
            using (var reader = XmlReader.Create(s, Xml)) doc = XDocument.Load(reader);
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
