using System.Security;
using System.Text;
using System.Text.Json.Nodes;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Epms.Modules.Authoring.Application;
using Epms.Modules.Authoring.Domain;

namespace Epms.Modules.Authoring.Infrastructure;

/// <summary>
/// Branded Word export (AUT-07): styles in the brand fonts, numbered sections and clauses, a header with the document line and the
/// diagonal watermark, a footer with "Page x of y", and right-to-left layout for Arabic. Built as WordprocessingML text for clarity.
/// </summary>
public static class DocxWriter
{
    private const string W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private const string R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string Ns = $"xmlns:w=\"{W}\" xmlns:r=\"{R}\" xmlns:v=\"urn:schemas-microsoft-com:vml\" xmlns:o=\"urn:schemas-microsoft-com:office:office\" " +
        "xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" " +
        "xmlns:pic=\"http://schemas.openxmlformats.org/drawingml/2006/picture\" xmlns:w10=\"urn:schemas-microsoft-com:office:word\"";

    public static byte[] Write(ExportModel m)
    {
        using var ms = new MemoryStream();
        using (var pkg = WordprocessingDocument.Create(ms, WordprocessingDocumentType.Document))
        {
            var main = pkg.AddMainDocumentPart();
            var styles = main.AddNewPart<StyleDefinitionsPart>();
            styles.Styles = new Styles(StylesXml(m));
            var ctx = new Ctx(m, main);
            var header = main.AddNewPart<HeaderPart>();
            header.Header = new Header(HeaderXml(m, ctx.LogoXml(header)));
            var footer = main.AddNewPart<FooterPart>();
            footer.Footer = new Footer(FooterXml(m));
            var body = new StringBuilder();
            body.Append(Para("Title", Run(m.Title, m), m));
            var status = ExportText.Get(m.Lang, $"st.{m.Status}");
            var meta = string.Join(" · ", new[] { m.Code, m.VersionLabel, status, $"{ExportText.Get(m.Lang, "effective")}: {ExportText.Date(m.Lang, m.EffectiveDate)}" }
                .Where(s => !string.IsNullOrWhiteSpace(s)));
            body.Append(Para("Meta", Run(meta, m), m));
            ctx.Body(body);
            var rtl = m.Lang == "ar";
            body.Append($"<w:sectPr><w:headerReference w:type=\"default\" r:id=\"{main.GetIdOfPart(header)}\"/>")
                .Append($"<w:footerReference w:type=\"default\" r:id=\"{main.GetIdOfPart(footer)}\"/>")
                .Append("<w:pgSz w:w=\"11906\" w:h=\"16838\"/><w:pgMar w:top=\"1700\" w:right=\"1080\" w:bottom=\"1440\" w:left=\"1080\" w:header=\"600\" w:footer=\"600\" w:gutter=\"0\"/>")
                .Append(rtl ? "<w:bidi/>" : "").Append("</w:sectPr>");
            main.Document = new Document($"<w:document {Ns}><w:body>{body}</w:body></w:document>");
            pkg.PackageProperties.Title = m.Title;
            pkg.PackageProperties.Identifier = m.Code;
        }
        return ms.ToArray();
    }

    private sealed class Ctx(ExportModel m, MainDocumentPart main)
    {
        private readonly List<string> _footnotes = [];
        private uint _drawingId = 1;
        private int _numId;
        private readonly List<(int Id, bool Ordered)> _lists = [];

        public void Body(StringBuilder sb)
        {
            var n = 0;
            foreach (var section in ContentModel.Sections(m.Content))
            {
                n++;
                var c = 0;
                foreach (var child in ContentModel.Children(section))
                {
                    switch (ContentModel.TypeOf(child))
                    {
                        case ContentModel.Heading when ContentModel.Level(child) is null or 1:
                            sb.Append(Para("Heading1", Num($"{n}.") + Inline(child), m));
                            break;
                        case ContentModel.Clause:
                            c++;
                            sb.Append(Para("Clause", Num($"{n}.{c}") + Inline(child), m, ContentModel.Attr(child, "dir")));
                            break;
                        default:
                            Block(child, sb, 0);
                            break;
                    }
                }
            }
            if (_footnotes.Count > 0)
            {
                sb.Append(Para("Heading2", Run(ExportText.Get(m.Lang, "footnotes"), m), m));
                for (var i = 0; i < _footnotes.Count; i++) sb.Append(Para("Note", Run($"{i + 1}. {_footnotes[i]}", m), m));
            }
            if (_lists.Count > 0) AddNumbering();
        }

        private string Num(string label) => $"<w:r><w:rPr><w:rStyle w:val=\"Num\"/></w:rPr><w:t xml:space=\"preserve\">{Esc(label)}  </w:t></w:r>";

        private void Block(JsonObject n, StringBuilder sb, int depth)
        {
            switch (ContentModel.TypeOf(n))
            {
                case "heading":
                    sb.Append(Para((int?)n["attrs"]?["level"] >= 3 ? "Heading3" : "Heading2", Inline(n), m)); break;
                case "paragraph": sb.Append(Para("Body", Inline(n), m, ContentModel.Attr(n, "dir"))); break;
                case "bulletList":
                case "orderedList":
                    var id = ++_numId;
                    _lists.Add((id, ContentModel.TypeOf(n) == "orderedList"));
                    foreach (var item in ContentModel.Children(n))
                    foreach (var (child, first) in ContentModel.Children(item).Select((x, i) => (x, i == 0)))
                    {
                        if (ContentModel.TypeOf(child) == "paragraph" && first)
                            sb.Append(Para("ListBody", Inline(child), m, null, $"<w:numPr><w:ilvl w:val=\"{Math.Min(depth, 8)}\"/><w:numId w:val=\"{id}\"/></w:numPr>"));
                        else Block(child, sb, depth + 1);
                    }
                    break;
                case "blockquote": foreach (var c in ContentModel.Children(n)) sb.Append(Para("Quote", Inline(c), m)); break;
                case "callout":
                    var style = ContentModel.Attr(n, "kind") == "warning" ? "CalloutWarning" : "Callout";
                    foreach (var c in ContentModel.Children(n)) sb.Append(Para(style, Inline(c), m));
                    break;
                case "table": sb.Append(Table(n)); break;
                case "image": sb.Append(Image(n)); break;
                case "horizontalRule": sb.Append(Para("Body", "", m)); break;
            }
        }

        private string Table(JsonObject t)
        {
            var sb = new StringBuilder("<w:tbl><w:tblPr><w:tblStyle w:val=\"Grid\"/>");
            if (m.Lang == "ar") sb.Append("<w:bidiVisual/>");
            sb.Append("<w:tblW w:w=\"5000\" w:type=\"pct\"/>");
            sb.Append("<w:tblBorders>");
            foreach (var side in new[] { "top", "start", "bottom", "end", "insideH", "insideV" }) sb.Append($"<w:{side} w:val=\"single\" w:sz=\"4\" w:color=\"CBD5E1\"/>");
            sb.Append("</w:tblBorders></w:tblPr>");
            var columns = ContentModel.Children(t).Select(r => ContentModel.Children(r).Count()).DefaultIfEmpty(1).Max();
            sb.Append("<w:tblGrid>");
            for (var i = 0; i < Math.Max(1, columns); i++) sb.Append($"<w:gridCol w:w=\"{9746 / Math.Max(1, columns)}\"/>");
            sb.Append("</w:tblGrid>");
            foreach (var row in ContentModel.Children(t))
            {
                sb.Append("<w:tr>");
                foreach (var cell in ContentModel.Children(row))
                {
                    var head = ContentModel.TypeOf(cell) == "tableHeader";
                    sb.Append("<w:tc><w:tcPr>").Append(head ? "<w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"F1F5F9\"/>" : "").Append("</w:tcPr>");
                    var paras = ContentModel.Children(cell).ToList();
                    if (paras.Count == 0) sb.Append(Para("Cell", "", m));
                    foreach (var p in paras) sb.Append(Para(head ? "CellHead" : "Cell", Inline(p), m));
                    sb.Append("</w:tc>");
                }
                sb.Append("</w:tr>");
            }
            return sb.Append("</w:tbl>").ToString();
        }

        private string Image(JsonObject n)
        {
            if (ContentModel.Attr(n, "fileId") is not { } fid || !m.Images.TryGetValue(fid, out var dataUri)) return "";
            var comma = dataUri.IndexOf(',');
            if (comma < 0) return "";
            var type = dataUri[5..dataUri.IndexOf(';')];
            var bytes = Convert.FromBase64String(dataUri[(comma + 1)..]);
            var partType = type switch { "image/png" => ImagePartType.Png, "image/jpeg" => ImagePartType.Jpeg, "image/gif" => ImagePartType.Gif, _ => (PartTypeInfo?)null };
            if (partType is null) return "";
            var part = main.AddImagePart(partType.Value);
            using (var s = new MemoryStream(bytes)) part.FeedData(s);
            var rid = main.GetIdOfPart(part);
            var (w, h) = ImageSize(bytes);
            const long maxWidth = 5_760_000; // 16 cm in EMU
            var cx = Math.Min(maxWidth, w * 9525L);
            var cy = w == 0 ? 3_240_000 : cx * h / w;
            var alt = Esc((m.Lang == "ar" ? ContentModel.Attr(n, "altAr") : ContentModel.Attr(n, "altEn")) ?? ContentModel.Attr(n, "altEn") ?? "");
            var id = _drawingId++;
            var drawing = $"<w:r><w:drawing><wp:inline><wp:extent cx=\"{cx}\" cy=\"{cy}\"/><wp:docPr id=\"{id}\" name=\"Image {id}\" descr=\"{alt}\"/>" +
                "<a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/picture\"><pic:pic>" +
                $"<pic:nvPicPr><pic:cNvPr id=\"{id}\" name=\"Image {id}\" descr=\"{alt}\"/><pic:cNvPicPr/></pic:nvPicPr>" +
                $"<pic:blipFill><a:blip r:embed=\"{rid}\"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill>" +
                $"<pic:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"{cx}\" cy=\"{cy}\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></pic:spPr>" +
                "</pic:pic></a:graphicData></a:graphic></wp:inline></w:drawing></w:r>";
            return Para("Body", drawing, m);
        }

        public string LogoXml(HeaderPart header)
        {
            if (m.Logo is null || m.LogoType is not ("image/png" or "image/jpeg")) return "";
            var part = header.AddImagePart(m.LogoType == "image/png" ? ImagePartType.Png : ImagePartType.Jpeg);
            using (var s = new MemoryStream(m.Logo)) part.FeedData(s);
            var rid = header.GetIdOfPart(part);
            var (w, h) = ImageSize(m.Logo);
            const long cy = 228_600; // 0.25 in
            var cx = h == 0 ? 685_800 : cy * w / h;
            return $"<w:r><w:drawing><wp:inline><wp:extent cx=\"{cx}\" cy=\"{cy}\"/><wp:docPr id=\"900\" name=\"Logo\" descr=\"\"/>" +
                "<a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/picture\"><pic:pic>" +
                "<pic:nvPicPr><pic:cNvPr id=\"900\" name=\"Logo\"/><pic:cNvPicPr/></pic:nvPicPr>" +
                $"<pic:blipFill><a:blip r:embed=\"{rid}\"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill>" +
                $"<pic:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"{cx}\" cy=\"{cy}\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></pic:spPr>" +
                "</pic:pic></a:graphicData></a:graphic></wp:inline></w:drawing></w:r><w:r><w:t xml:space=\"preserve\">   </w:t></w:r>";
        }

        private string Inline(JsonObject n)
        {
            var sb = new StringBuilder();
            foreach (var c in ContentModel.Children(n))
            {
                switch (ContentModel.TypeOf(c))
                {
                    case "text":
                        var marks = (c["marks"] as JsonArray ?? []).OfType<JsonObject>().Select(x => (string?)x["type"]).ToHashSet();
                        var link = (c["marks"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(x => (string?)x["type"] == "link");
                        var run = Run((string?)c["text"] ?? "", m, marks.Contains("bold"), marks.Contains("italic"), marks.Contains("underline") || link is not null,
                            marks.Contains("superscript"), link is not null);
                        var href = link is null ? null : Html.SafeHref((string?)link["attrs"]?["href"]);
                        if (href is not null && !href.StartsWith('#'))
                        {
                            var rel = main.AddHyperlinkRelationship(new Uri(href, UriKind.Absolute), true);
                            sb.Append($"<w:hyperlink r:id=\"{rel.Id}\">{run}</w:hyperlink>");
                        }
                        else sb.Append(run);
                        break;
                    case "hardBreak": sb.Append("<w:r><w:br/></w:r>"); break;
                    case "footnote":
                        _footnotes.Add(ContentModel.Attr(c, "text") ?? "");
                        sb.Append(Run(_footnotes.Count.ToString(), m, superscript: true));
                        break;
                }
            }
            return sb.ToString();
        }

        private void AddNumbering()
        {
            var part = main.AddNewPart<NumberingDefinitionsPart>();
            var sb = new StringBuilder($"<w:numbering {Ns}>");
            foreach (var (id, ordered) in _lists)
            {
                sb.Append($"<w:abstractNum w:abstractNumId=\"{id}\"><w:multiLevelType w:val=\"hybridMultilevel\"/>");
                for (var lvl = 0; lvl < 9; lvl++)
                {
                    var fmt = ordered ? (lvl % 3 == 0 ? "decimal" : lvl % 3 == 1 ? "lowerLetter" : "lowerRoman") : "bullet";
                    var text = ordered ? $"%{lvl + 1}." : (lvl % 2 == 0 ? "•" : "◦");
                    var ind = 720 + lvl * 360;
                    sb.Append($"<w:lvl w:ilvl=\"{lvl}\"><w:start w:val=\"1\"/><w:numFmt w:val=\"{fmt}\"/><w:lvlText w:val=\"{text}\"/><w:lvlJc w:val=\"left\"/>")
                      .Append($"<w:pPr><w:ind w:start=\"{ind}\" w:hanging=\"360\"/></w:pPr></w:lvl>");
                }
                sb.Append("</w:abstractNum>");
            }
            foreach (var (id, _) in _lists) sb.Append($"<w:num w:numId=\"{id}\"><w:abstractNumId w:val=\"{id}\"/></w:num>");
            part.Numbering = new Numbering(sb.Append("</w:numbering>").ToString());
        }
    }

    private static string Para(string style, string runs, ExportModel m, string? dir = null, string extraPPr = "")
    {
        var rtl = dir == "rtl" || (dir is not "ltr" && m.Lang == "ar");
        return $"<w:p><w:pPr><w:pStyle w:val=\"{style}\"/>{extraPPr}{(rtl ? "<w:bidi/>" : "")}</w:pPr>{runs}</w:p>";
    }

    private static string Run(string text, ExportModel m, bool bold = false, bool italic = false, bool underline = false, bool superscript = false, bool link = false)
    {
        var rtl = m.Lang == "ar" || Domain.TextDirection.Detect(text) == "rtl";
        var props = new StringBuilder();
        if (link) props.Append("<w:rStyle w:val=\"Link\"/>");
        if (bold) props.Append("<w:b/><w:bCs/>");
        if (italic) props.Append("<w:i/><w:iCs/>");
        if (underline) props.Append("<w:u w:val=\"single\"/>");
        if (superscript) props.Append("<w:vertAlign w:val=\"superscript\"/>");
        if (rtl) props.Append("<w:rtl/>");
        return $"<w:r>{(props.Length > 0 ? $"<w:rPr>{props}</w:rPr>" : "")}<w:t xml:space=\"preserve\">{Esc(text)}</w:t></w:r>";
    }

    private static string Esc(string s)
    {
        // XML 1.0 forbids most control characters; drop them rather than producing a corrupt package.
        var clean = new string(s.Where(ch => ch is '\t' or '\n' or '\r' || ch >= ' ').ToArray());
        return SecurityElement.Escape(clean) ?? "";
    }

    private static (int W, int H) ImageSize(byte[] b)
    {
        // PNG: IHDR width/height at bytes 16–23. JPEG: scan for an SOF marker.
        if (b.Length > 24 && b[0] == 0x89 && b[1] == 0x50)
            return ((b[16] << 24) | (b[17] << 16) | (b[18] << 8) | b[19], (b[20] << 24) | (b[21] << 16) | (b[22] << 8) | b[23]);
        if (b.Length > 4 && b[0] == 0xFF && b[1] == 0xD8)
        {
            var i = 2;
            while (i + 9 < b.Length)
            {
                if (b[i] != 0xFF) { i++; continue; }
                var marker = b[i + 1];
                var len = (b[i + 2] << 8) | b[i + 3];
                if (marker is >= 0xC0 and <= 0xC3) return ((b[i + 7] << 8) | b[i + 8], (b[i + 5] << 8) | b[i + 6]);
                i += 2 + len;
            }
        }
        return (600, 400);
    }

    private static string StylesXml(ExportModel m)
    {
        var rtl = m.Lang == "ar";
        // Paragraph borders have no start/end form in WordprocessingML: the leading side is chosen by language.
        var side = rtl ? "right" : "left";
        var fonts = "<w:rFonts w:ascii=\"Figtree\" w:hAnsi=\"Figtree\" w:cs=\"Almarai\" w:eastAsia=\"Almarai\"/>";
        string Style(string id, string name, string ppr, string rpr, string type = "paragraph") =>
            $"<w:style w:type=\"{type}\" w:styleId=\"{id}\"><w:name w:val=\"{name}\"/>{(type == "paragraph" ? "<w:basedOn w:val=\"Normal\"/><w:qFormat/>" : "")}" +
            $"{(ppr.Length > 0 ? $"<w:pPr>{ppr}</w:pPr>" : "")}{(rpr.Length > 0 ? $"<w:rPr>{rpr}</w:rPr>" : "")}</w:style>";
        var sb = new StringBuilder($"<w:styles {Ns}>");
        sb.Append($"<w:docDefaults><w:rPrDefault><w:rPr>{fonts}<w:color w:val=\"0F172A\"/><w:sz w:val=\"21\"/><w:szCs w:val=\"21\"/>")
          .Append("<w:lang w:val=\"en-GB\" w:bidi=\"ar-SA\"/></w:rPr></w:rPrDefault><w:pPrDefault><w:pPr>").Append(rtl ? "<w:bidi/>" : "")
          .Append("<w:spacing w:after=\"120\" w:line=\"320\" w:lineRule=\"auto\"/></w:pPr></w:pPrDefault></w:docDefaults>");
        sb.Append("<w:style w:type=\"paragraph\" w:default=\"1\" w:styleId=\"Normal\"><w:name w:val=\"Normal\"/><w:qFormat/></w:style>");
        sb.Append(Style("Title", "Title", "<w:spacing w:after=\"60\"/>", "<w:b/><w:bCs/><w:color w:val=\"0B1F3A\"/><w:sz w:val=\"40\"/><w:szCs w:val=\"40\"/>"));
        sb.Append(Style("Meta", "Document meta", "<w:spacing w:after=\"360\"/>", "<w:color w:val=\"475569\"/><w:sz w:val=\"19\"/><w:szCs w:val=\"19\"/>"));
        sb.Append(Style("Heading1", "heading 1", "<w:keepNext/><w:spacing w:before=\"360\" w:after=\"120\"/><w:outlineLvl w:val=\"0\"/>",
            "<w:b/><w:bCs/><w:color w:val=\"0B1F3A\"/><w:sz w:val=\"27\"/><w:szCs w:val=\"27\"/>"));
        sb.Append(Style("Heading2", "heading 2", "<w:keepNext/><w:spacing w:before=\"240\" w:after=\"80\"/><w:outlineLvl w:val=\"1\"/>",
            "<w:b/><w:bCs/><w:sz w:val=\"23\"/><w:szCs w:val=\"23\"/>"));
        sb.Append(Style("Heading3", "heading 3", "<w:keepNext/><w:spacing w:before=\"200\" w:after=\"60\"/><w:outlineLvl w:val=\"2\"/>",
            "<w:b/><w:bCs/><w:sz w:val=\"21\"/><w:szCs w:val=\"21\"/>"));
        sb.Append(Style("Clause", "Clause", "<w:ind w:start=\"0\"/>", ""));
        sb.Append(Style("Body", "Body", "", ""));
        sb.Append(Style("ListBody", "List body", "<w:spacing w:after=\"60\"/><w:contextualSpacing/>", ""));
        sb.Append(Style("Quote", "Quote", $"<w:pBdr><w:{side} w:val=\"single\" w:sz=\"12\" w:space=\"8\" w:color=\"CBD5E1\"/></w:pBdr><w:ind w:start=\"360\"/>",
            "<w:color w:val=\"334155\"/>"));
        sb.Append(Style("Callout", "Callout", $"<w:pBdr><w:{side} w:val=\"single\" w:sz=\"18\" w:space=\"8\" w:color=\"0F766E\"/></w:pBdr><w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"F1F5F9\"/>", ""));
        sb.Append(Style("CalloutWarning", "Callout warning", $"<w:pBdr><w:{side} w:val=\"single\" w:sz=\"18\" w:space=\"8\" w:color=\"B45309\"/></w:pBdr><w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"FEF3C7\"/>", ""));
        sb.Append(Style("Cell", "Table cell", "<w:spacing w:after=\"0\"/>", ""));
        sb.Append(Style("CellHead", "Table header", "<w:spacing w:after=\"0\"/>", "<w:b/><w:bCs/>"));
        sb.Append(Style("Note", "Note", "<w:spacing w:after=\"40\"/>", "<w:color w:val=\"475569\"/><w:sz w:val=\"18\"/><w:szCs w:val=\"18\"/>"));
        sb.Append(Style("HeaderText", "header", "<w:spacing w:after=\"0\"/><w:jc w:val=\"end\"/>", "<w:color w:val=\"475569\"/><w:sz w:val=\"16\"/><w:szCs w:val=\"16\"/>"));
        sb.Append(Style("FooterText", "footer", "<w:tabs><w:tab w:val=\"end\" w:pos=\"9746\"/></w:tabs><w:spacing w:after=\"0\"/>",
            "<w:color w:val=\"475569\"/><w:sz w:val=\"16\"/><w:szCs w:val=\"16\"/>"));
        sb.Append(Style("Num", "Clause number", "", "<w:rFonts w:ascii=\"Source Code Pro\" w:hAnsi=\"Source Code Pro\"/><w:color w:val=\"0F766E\"/>", "character"));
        sb.Append(Style("Link", "Hyperlink", "", "<w:color w:val=\"0F766E\"/>", "character"));
        sb.Append("<w:style w:type=\"table\" w:styleId=\"Grid\"><w:name w:val=\"Table Grid\"/><w:tblPr><w:tblCellMar><w:top w:w=\"60\" w:type=\"dxa\"/>")
          .Append("<w:start w:w=\"100\" w:type=\"dxa\"/><w:bottom w:w=\"60\" w:type=\"dxa\"/><w:end w:w=\"100\" w:type=\"dxa\"/></w:tblCellMar></w:tblPr></w:style>");
        return sb.Append("</w:styles>").ToString();
    }

    private static string HeaderXml(ExportModel m, string logo)
    {
        var status = ExportText.Get(m.Lang, $"st.{m.Status}");
        var line = string.Join(" · ", new[] { m.TenantName, m.Code, m.VersionLabel, status }.Where(s => !string.IsNullOrWhiteSpace(s)));
        var effective = $"{ExportText.Get(m.Lang, "effective")}: {ExportText.Date(m.Lang, m.EffectiveDate)}";
        var mark = m.Watermark switch
        {
            Watermarks.Draft => ExportText.Get(m.Lang, "draft"),
            Watermarks.ControlledCopy => m.WatermarkText ?? ExportText.Get(m.Lang, "controlled_copy"),
            _ => null,
        };
        // The classic Word watermark: a rotated VML text path anchored behind the text on every page.
        var wm = mark is null ? "" :
            "<w:r><w:pict><v:shapetype id=\"_x0000_t136\" coordsize=\"21600,21600\" o:spt=\"136\" adj=\"10800\" path=\"m@7,l@8,m@5,21600l@6,21600e\">" +
            "<v:path textpathok=\"t\" o:connecttype=\"custom\"/><v:textpath on=\"t\" fitshape=\"t\"/></v:shapetype>" +
            $"<v:shape id=\"EpmsWatermark\" o:spid=\"_x0000_s2049\" type=\"#_x0000_t136\" style=\"position:absolute;margin-left:0;margin-top:0;width:460pt;height:120pt;rotation:315;z-index:-251654144;mso-position-horizontal:center;mso-position-horizontal-relative:margin;mso-position-vertical:center;mso-position-vertical-relative:margin\" fillcolor=\"{(m.Watermark == Watermarks.Draft ? "#B91C1C" : "#0F766E")}\" stroked=\"f\">" +
            $"<v:fill opacity=\".12\"/><v:textpath style=\"font-family:&quot;{(m.Lang == "ar" ? "Almarai" : "Figtree")}&quot;;font-size:1pt\" string=\"{Esc(mark)}\"/>" +
            "<w10:wrap anchorx=\"margin\" anchory=\"margin\"/></v:shape></w:pict></w:r>";
        return $"<w:hdr {Ns}>{Para("HeaderText", logo + Run(line, m) + wm, m)}{Para("HeaderText", Run(effective, m), m)}</w:hdr>";
    }

    private static string FooterXml(ExportModel m)
    {
        static string Field(string instr) =>
            $"<w:r><w:fldChar w:fldCharType=\"begin\"/></w:r><w:r><w:instrText xml:space=\"preserve\"> {instr} </w:instrText></w:r>" +
            "<w:r><w:fldChar w:fldCharType=\"separate\"/></w:r><w:r><w:t>1</w:t></w:r><w:r><w:fldChar w:fldCharType=\"end\"/></w:r>";
        var runs = Run(m.FooterText, m) + "<w:r><w:tab/></w:r>" + Run($"{ExportText.Get(m.Lang, "page")} ", m) + Field("PAGE") +
                   Run($" {ExportText.Get(m.Lang, "of")} ", m) + Field("NUMPAGES");
        return $"<w:ftr {Ns}>{Para("FooterText", runs, m)}</w:ftr>";
    }
}
