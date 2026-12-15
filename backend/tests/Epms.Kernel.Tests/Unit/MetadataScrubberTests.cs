using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Epms.Kernel.Files;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace Epms.Kernel.Tests.Unit;

/// <summary>Builds small files that carry identifying metadata (R-M16-2 fixtures).</summary>
internal static class IdentifyingFiles
{
    public const string Secret = "SARA-PHONE-SN-4471";

    private static byte[] Segment(byte marker, byte[] payload)
    {
        var s = new byte[4 + payload.Length];
        s[0] = 0xFF; s[1] = marker;
        BinaryPrimitives.WriteUInt16BigEndian(s.AsSpan(2), (ushort)(payload.Length + 2));
        payload.CopyTo(s, 4);
        return s;
    }

    /// <summary>A little-endian EXIF block: IFD0 with Orientation and a Make string holding the secret.</summary>
    private static byte[] Exif(ushort orientation)
    {
        var make = Encoding.ASCII.GetBytes(Secret + "\0");
        var t = new byte[8 + 2 + 2 * 12 + 4 + make.Length];
        t[0] = (byte)'I'; t[1] = (byte)'I';
        BinaryPrimitives.WriteUInt16LittleEndian(t.AsSpan(2), 42);
        BinaryPrimitives.WriteUInt32LittleEndian(t.AsSpan(4), 8);
        BinaryPrimitives.WriteUInt16LittleEndian(t.AsSpan(8), 2);
        // Make (0x010F, ASCII) pointing past the IFD
        BinaryPrimitives.WriteUInt16LittleEndian(t.AsSpan(10), 0x010F);
        BinaryPrimitives.WriteUInt16LittleEndian(t.AsSpan(12), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(t.AsSpan(14), (uint)make.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(t.AsSpan(18), (uint)(t.Length - make.Length));
        // Orientation (0x0112, SHORT)
        BinaryPrimitives.WriteUInt16LittleEndian(t.AsSpan(22), 0x0112);
        BinaryPrimitives.WriteUInt16LittleEndian(t.AsSpan(24), 3);
        BinaryPrimitives.WriteUInt32LittleEndian(t.AsSpan(26), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(t.AsSpan(30), orientation);
        make.CopyTo(t, t.Length - make.Length);
        return [.. "Exif\0\0"u8.ToArray(), .. t];
    }

    public static readonly byte[] ScanData = [0x12, 0x34, 0xFF, 0x00, 0x56, 0xFF, 0xD9];

    public static byte[] Jpeg(bool withMetadata, ushort orientation = 6)
    {
        var parts = new List<byte[]> { new byte[] { 0xFF, 0xD8 } };
        parts.Add(Segment(0xE0, [.. "JFIF\0"u8.ToArray(), 1, 1, 0, 0, 1, 0, 1, 0, 0]));
        if (withMetadata)
        {
            parts.Add(Segment(0xE1, Exif(orientation)));
            parts.Add(Segment(0xE1, Encoding.ASCII.GetBytes("http://ns.adobe.com/xap/1.0/\0<x:xmpmeta>" + Secret + "</x:xmpmeta>")));
            parts.Add(Segment(0xED, Encoding.ASCII.GetBytes("Photoshop 3.0\0" + Secret)));
            parts.Add(Segment(0xFE, Encoding.ASCII.GetBytes("taken by " + Secret)));
        }
        parts.Add(Segment(0xDB, new byte[65]));               // quantisation table
        parts.Add(Segment(0xDA, [1, 1, 0, 0, 63, 0]));         // start of scan
        parts.Add(ScanData);
        return [.. parts.SelectMany(p => p)];
    }

    private static byte[] Chunk(string type, byte[] data)
    {
        var c = new byte[12 + data.Length];
        BinaryPrimitives.WriteUInt32BigEndian(c, (uint)data.Length);
        Encoding.ASCII.GetBytes(type).CopyTo(c, 4);
        data.CopyTo(c, 8);
        return c;
    }

    public static byte[] Png(bool withMetadata)
    {
        var parts = new List<byte[]> { MetadataScrubber.Png.Signature, Chunk("IHDR", new byte[13]) };
        if (withMetadata)
        {
            parts.Add(Chunk("tEXt", Encoding.Latin1.GetBytes("Author\0" + Secret)));
            parts.Add(Chunk("eXIf", Encoding.ASCII.GetBytes(Secret)));
            parts.Add(Chunk("tIME", new byte[7]));
        }
        parts.Add(Chunk("IDAT", [1, 2, 3]));
        parts.Add(Chunk("IEND", []));
        return [.. parts.SelectMany(p => p)];
    }

    private static byte[] RiffChunk(string fourcc, byte[] data)
    {
        var padded = data.Length + (data.Length & 1);
        var c = new byte[8 + padded];
        Encoding.ASCII.GetBytes(fourcc).CopyTo(c, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(c.AsSpan(4), (uint)data.Length);
        data.CopyTo(c, 8);
        return c;
    }

    public static byte[] WebP()
    {
        var vp8x = new byte[10];
        vp8x[0] = 0x0C | 0x10; // EXIF + XMP + alpha
        var body = new[]
        {
            "WEBP"u8.ToArray(), RiffChunk("VP8X", vp8x), RiffChunk("VP8L", [9, 8, 7]),
            RiffChunk("EXIF", Encoding.ASCII.GetBytes(Secret)), RiffChunk("XMP ", Encoding.ASCII.GetBytes("<x>" + Secret + "</x>")),
        }.SelectMany(p => p).ToArray();
        var riff = new byte[8 + body.Length];
        "RIFF"u8.CopyTo(riff);
        BinaryPrimitives.WriteUInt32LittleEndian(riff.AsSpan(4), (uint)body.Length);
        body.CopyTo(riff, 8);
        return riff;
    }

    public const string DocumentXml = "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body/></w:document>";

    public static byte[] Docx()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, string text)
            {
                using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
                w.Write(text);
            }
            Add("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"/>");
            Add("word/document.xml", DocumentXml);
            Add("docProps/core.xml",
                "<cp:coreProperties xmlns:cp=\"http://schemas.openxmlformats.org/package/2006/metadata/core-properties\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\">"
                + $"<dc:title>Expense report</dc:title><dc:creator>{Secret}</dc:creator><cp:lastModifiedBy>{Secret}</cp:lastModifiedBy></cp:coreProperties>");
            Add("docProps/app.xml",
                "<Properties xmlns=\"http://schemas.openxmlformats.org/officeDocument/2006/extended-properties\">"
                + $"<Application>Microsoft Office Word</Application><Company>{Secret}</Company><Template>C:\\Users\\{Secret}\\Normal.dotm</Template></Properties>");
            Add("docProps/custom.xml",
                "<Properties xmlns=\"http://schemas.openxmlformats.org/officeDocument/2006/custom-properties\">"
                + $"<property name=\"Owner\">{Secret}</property></Properties>");
        }
        return ms.ToArray();
    }

    public static byte[] Pdf(bool withAuthor)
    {
        var builder = new PdfDocumentBuilder();
        if (withAuthor)
        {
            builder.DocumentInformation.Author = Secret;
            builder.DocumentInformation.Creator = Secret;
        }
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        builder.AddPage(PageSize.A4).AddText("Evidence page", 12, new PdfPoint(40, 700), font);
        builder.AddPage(PageSize.A4).AddText("Second page", 12, new PdfPoint(40, 700), font);
        return builder.Build();
    }

    public static bool Contains(byte[] data, string text) => data.AsSpan().IndexOf(Encoding.ASCII.GetBytes(text)) >= 0;

    /// <summary>An iPhone-style HEIC header (ftyp box, brand heic) followed by an Exif item holding the secret.</summary>
    public static byte[] Heic() => [0, 0, 0, 24, .. "ftypheic"u8.ToArray(), 0, 0, 0, 0, .. "mif1heic"u8.ToArray(), .. Encoding.ASCII.GetBytes("Exif\0\0" + Secret)];

    public static byte[] Zip(params (string Name, string Text)[] parts)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, text) in parts)
            {
                using var w = new StreamWriter(zip.CreateEntry(name, CompressionLevel.Optimal).Open(), new UTF8Encoding(false));
                w.Write(text);
            }
        return ms.ToArray();
    }

    public static string ReadEntry(byte[] zip, string name)
    {
        using var z = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
        using var r = new StreamReader(z.GetEntry(name)!.Open());
        return r.ReadToEnd();
    }
}

public sealed class MetadataScrubberTests
{
    private readonly MetadataScrubber _scrubber = new();

    [Fact]
    public void Jpeg_loses_exif_xmp_iptc_and_comments_but_keeps_orientation_and_image_data()
    {
        var r = _scrubber.Scrub(IdentifyingFiles.Jpeg(withMetadata: true, orientation: 6));
        Assert.Equal((ScrubOutcome.Stripped, "jpeg"), (r.Outcome, r.Format));
        Assert.False(IdentifyingFiles.Contains(r.Content, IdentifyingFiles.Secret));
        Assert.False(IdentifyingFiles.Contains(r.Content, "Photoshop"));
        Assert.True(IdentifyingFiles.Contains(r.Content, "JFIF"));
        Assert.Equal(IdentifyingFiles.ScanData, r.Content[^IdentifyingFiles.ScanData.Length..]);
        Assert.Equal(IdentifyingFiles.Jpeg(false), Without(r.Content, 0xE1)); // only the orientation block was added back

        var app1 = r.Content.AsSpan().IndexOf("Exif\0\0"u8);
        Assert.True(app1 > 0);
        Assert.Equal((ushort)6, MetadataScrubber.Jpeg.ReadOrientation(r.Content.AsSpan(app1 + 6)));
    }

    [Fact]
    public void Jpeg_without_metadata_or_with_upright_orientation_has_no_exif_block()
    {
        Assert.Equal(ScrubOutcome.Unchanged, _scrubber.Scrub(IdentifyingFiles.Jpeg(false)).Outcome);
        var upright = _scrubber.Scrub(IdentifyingFiles.Jpeg(true, orientation: 1));
        Assert.Equal(IdentifyingFiles.Jpeg(false), upright.Content);
    }

    [Fact]
    public void Png_loses_text_exif_and_time_chunks()
    {
        var r = _scrubber.Scrub(IdentifyingFiles.Png(true));
        Assert.Equal(ScrubOutcome.Stripped, r.Outcome);
        Assert.Equal(IdentifyingFiles.Png(false), r.Content);
        Assert.Equal(ScrubOutcome.Unchanged, _scrubber.Scrub(IdentifyingFiles.Png(false)).Outcome);
    }

    [Fact]
    public void WebP_loses_exif_and_xmp_and_their_flags()
    {
        var r = _scrubber.Scrub(IdentifyingFiles.WebP());
        Assert.Equal(ScrubOutcome.Stripped, r.Outcome);
        Assert.False(IdentifyingFiles.Contains(r.Content, IdentifyingFiles.Secret));
        Assert.Equal((uint)(r.Content.Length - 8), BinaryPrimitives.ReadUInt32LittleEndian(r.Content.AsSpan(4)));
        Assert.Equal(0x10, r.Content[20]); // VP8X flags: alpha kept, EXIF and XMP cleared
        Assert.True(IdentifyingFiles.Contains(r.Content, "VP8L"));
    }

    [Fact]
    public void Office_file_loses_people_and_paths_but_keeps_its_content_and_title()
    {
        var r = _scrubber.Scrub(IdentifyingFiles.Docx());
        Assert.Equal((ScrubOutcome.Stripped, "ooxml"), (r.Outcome, r.Format));
        using var zip = new ZipArchive(new MemoryStream(r.Content), ZipArchiveMode.Read);
        string Read(string name) { using var s = new StreamReader(zip.GetEntry(name)!.Open()); return s.ReadToEnd(); }
        Assert.Equal(IdentifyingFiles.DocumentXml, Read("word/document.xml"));
        foreach (var part in new[] { "docProps/core.xml", "docProps/app.xml", "docProps/custom.xml" })
            Assert.DoesNotContain(IdentifyingFiles.Secret, Read(part));
        Assert.Contains("Expense report", Read("docProps/core.xml"));
        Assert.Contains("Microsoft Office Word", Read("docProps/app.xml"));
        Assert.Equal(ScrubOutcome.Unchanged, _scrubber.Scrub(r.Content).Outcome);
    }

    [Fact]
    public void Pdf_is_rebuilt_without_its_information_dictionary()
    {
        var r = _scrubber.Scrub(IdentifyingFiles.Pdf(withAuthor: true));
        Assert.Equal((ScrubOutcome.Stripped, "pdf"), (r.Outcome, r.Format));
        Assert.False(IdentifyingFiles.Contains(r.Content, IdentifyingFiles.Secret));
        using var doc = PdfDocument.Open(r.Content);
        Assert.Equal(2, doc.NumberOfPages);
        Assert.Contains("Evidence page", doc.GetPage(1).Text);
        Assert.True(string.IsNullOrEmpty(doc.Information.Author));
    }

    [Fact]
    public void Damaged_and_unknown_files_are_kept_as_uploaded()
    {
        var damaged = Encoding.ASCII.GetBytes("%PDF-1.7\nnot really a pdf");
        var r = _scrubber.Scrub(damaged);
        Assert.Equal((ScrubOutcome.Failed, damaged), (r.Outcome, r.Content));

        var truncatedJpeg = IdentifyingFiles.Jpeg(true)[..30];
        Assert.Equal(ScrubOutcome.Failed, _scrubber.Scrub(truncatedJpeg).Outcome);

        var unknown = new byte[] { 0x00, 0x01, 0x02, 0xFE, 0xFF };
        Assert.Equal((ScrubOutcome.Unsupported, "other"), (_scrubber.Scrub(unknown).Outcome, _scrubber.Scrub(unknown).Format));

        var text = Encoding.UTF8.GetBytes("plain notes · ملاحظات");
        var t = _scrubber.Scrub(text);
        Assert.Equal((ScrubOutcome.Unchanged, "text", text), (t.Outcome, t.Format, t.Content));
    }

    [Fact]
    public void Formats_that_keep_location_or_names_are_flagged_so_opted_in_uploads_fail_closed()
    {
        var heic = _scrubber.Scrub(IdentifyingFiles.Heic());
        Assert.Equal(("heif", ScrubOutcome.Unsupported), (heic.Format, heic.Outcome));
        Assert.True(heic.MayIdentify);
        Assert.True(_scrubber.Scrub([.. "MM\0*"u8.ToArray(), 0, 0, 0, 8]).MayIdentify);                          // TIFF
        Assert.True(_scrubber.Scrub([0, 0, 0, 20, .. "ftypqt  "u8.ToArray(), 0, 0, 0, 0]).MayIdentify);        // phone video
        Assert.True(_scrubber.Scrub(Encoding.ASCII.GetBytes("%PDF-1.7\nbroken")).MayIdentify);                // failed rewrite
        Assert.False(_scrubber.Scrub(Encoding.UTF8.GetBytes("name,amount\nx,1")).MayIdentify);               // plain data
        Assert.False(_scrubber.Scrub(IdentifyingFiles.Jpeg(true)).MayIdentify);
        Assert.False(_scrubber.Scrub(IdentifyingFiles.Docx()).MayIdentify);

        // Allowlist: anything the scrubber can't clean is refused, known or not.
        Assert.True(_scrubber.Scrub(Encoding.ASCII.GetBytes("{\\rtf1 {\\info{\\author Sara}}}")).MayIdentify);              // RTF
        Assert.True(_scrubber.Scrub([0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0, 0]).MayIdentify);                 // legacy .doc/.xls
        Assert.True(_scrubber.Scrub([.. "GIF89a"u8.ToArray(), 1, 0, 1, 0, 0, 0, 0]).MayIdentify);                          // GIF
        Assert.True(_scrubber.Scrub(IdentifyingFiles.Zip(("mimetype", "application/vnd.oasis.opendocument.text"),
            ("meta.xml", "<office:document-meta><meta:initial-creator>Sara</meta:initial-creator></office:document-meta>"))).MayIdentify); // ODF
        Assert.True(_scrubber.Scrub(IdentifyingFiles.Zip(("IMG_0042.jpg", "photo"))).MayIdentify);                        // archive
    }

    [Fact]
    public void Office_comments_tracked_changes_and_people_lose_their_authors()
    {
        const string w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        var docx = IdentifyingFiles.Zip(
            ("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"/>"),
            ("word/document.xml", $"<w:document xmlns:w=\"{w}\"><w:body><w:ins w:id=\"1\" w:author=\"{IdentifyingFiles.Secret}\"><w:r><w:t>new</w:t></w:r></w:ins></w:body></w:document>"),
            ("word/comments.xml", $"<w:comments xmlns:w=\"{w}\"><w:comment w:id=\"0\" w:author=\"{IdentifyingFiles.Secret}\" w:initials=\"SQ\"><w:p/></w:comment></w:comments>"),
            ("word/people.xml", "<w15:people xmlns:w15=\"http://schemas.microsoft.com/office/word/2012/wordml\">"
                + $"<w15:person w15:author=\"{IdentifyingFiles.Secret}\"><w15:presenceInfo w15:providerId=\"AD\" w15:userId=\"sara@nour.example\"/></w15:person></w15:people>"));
        var r = _scrubber.Scrub(docx);
        Assert.Equal(ScrubOutcome.Stripped, r.Outcome);
        foreach (var part in new[] { "word/document.xml", "word/comments.xml", "word/people.xml" })
        {
            var text = IdentifyingFiles.ReadEntry(r.Content, part);
            Assert.DoesNotContain(IdentifyingFiles.Secret, text);
            Assert.DoesNotContain("sara@nour.example", text);
        }
        Assert.Contains("<w:t>new</w:t>", IdentifyingFiles.ReadEntry(r.Content, "word/document.xml")); // the change itself stays

        var xlsx = IdentifyingFiles.Zip(
            ("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"/>"),
            ("xl/comments1.xml", $"<comments xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><authors><author>{IdentifyingFiles.Secret}</author></authors></comments>"));
        Assert.DoesNotContain(IdentifyingFiles.Secret, IdentifyingFiles.ReadEntry(_scrubber.Scrub(xlsx).Content, "xl/comments1.xml"));
    }

    [Fact]
    public void Office_package_that_expands_too_far_is_refused()
    {
        var bomb = IdentifyingFiles.Zip(
            ("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"/>"),
            ("word/media/blank.bin", new string('A', 8 * 1024 * 1024)));
        var r = _scrubber.Scrub(bomb);
        Assert.Equal(ScrubOutcome.Failed, r.Outcome);
        Assert.True(r.MayIdentify);
    }

    [Theory]
    [InlineData("<?xml version=\"1.0\"?><office:document><office:meta><meta:initial-creator>Sara</meta:initial-creator></office:meta></office:document>")] // flat ODF
    [InlineData("  \n<svg xmlns=\"http://www.w3.org/2000/svg\"><metadata>Sara</metadata></svg>")]   // SVG after whitespace
    [InlineData("<!doctype html><html><head><meta name=\"author\" content=\"Sara\"></head></html>")]
    [InlineData("\r\n {\\rtf1 {\\info{\\author Sara}}}")]                                         // RTF after whitespace
    [InlineData("BEGIN:VCARD\nFN:Sara Al-Qahtani\nEND:VCARD")]
    [InlineData("Received: from mail.nour.example\nFrom: sara@nour.example\nSubject: invoices\n\nbody")] // exported e-mail
    public void Text_encoded_documents_are_not_plain_text(string content)
    {
        var r = _scrubber.Scrub(Encoding.UTF8.GetBytes(content));
        Assert.Equal("other", r.Format);
        Assert.True(r.MayIdentify);
    }

    [Theory]
    [InlineData("I saw the purchase orders being split to stay under the approval limit.")]
    [InlineData("date,amount,supplier\n2026-11-02,49000,Al Noor Trading")]
    [InlineData("رأيت أوامر الشراء تُقسَّم لتبقى تحت حد الاعتماد.\nSubject of concern: procurement")]   // one header-like line is fine
    public void Ordinary_notes_and_data_stay_plain_text(string content)
    {
        var r = _scrubber.Scrub(Encoding.UTF8.GetBytes(content));
        Assert.Equal(("text", ScrubOutcome.Unchanged), (r.Format, r.Outcome));
        Assert.False(r.MayIdentify);
    }

    [Theory]
    [InlineData("notes.txt", "notes.txt", "text/plain; charset=utf-8")]
    [InlineData("orders.CSV", "orders.CSV", "text/csv; charset=utf-8")]
    [InlineData("page.html", "page.html.txt", "text/plain; charset=utf-8")]
    [InlineData("README", "README.txt", "text/plain; charset=utf-8")]
    public void Accepted_text_is_stored_as_plain_text(string name, string stored, string type) =>
        Assert.Equal((stored, type), FileScanJob.AsPlainText(name));

    [Fact]
    public void Format_comes_from_the_content_not_the_name()
    {
        Assert.Equal("jpeg", MetadataScrubber.Detect(IdentifyingFiles.Jpeg(false)));
        Assert.Equal("png", MetadataScrubber.Detect(IdentifyingFiles.Png(false)));
        Assert.Equal("webp", MetadataScrubber.Detect(IdentifyingFiles.WebP()));
        Assert.Equal("ooxml", MetadataScrubber.Detect(IdentifyingFiles.Docx()));
        Assert.Equal("pdf", MetadataScrubber.Detect(IdentifyingFiles.Pdf(false)));
    }

    /// <summary>The JPEG with every segment of the given marker removed.</summary>
    private static byte[] Without(byte[] jpeg, byte marker)
    {
        var o = new List<byte> { 0xFF, 0xD8 };
        var i = 2;
        while (jpeg[i + 1] != 0xDA)
        {
            var len = BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(i + 2));
            if (jpeg[i + 1] != marker) o.AddRange(jpeg.AsSpan(i, len + 2).ToArray());
            i += len + 2;
        }
        o.AddRange(jpeg[i..]);
        return [.. o];
    }
}
