"""Writes cloud_controls_v2.xlsx, the M15 demo file (prompt §10–§11), with the standard library only.

48 rows in 6 domains: 45 complete, 2 codes that already exist in the "Cloud Controls" target framework (CCS-1-1 and CCS-1-2, which the
demo creates first, so they import as "will update") and 1 row with no Arabic title.  Run:  python backend/tests/fixtures/frameworks/make_xlsx.py
"""
import zipfile
from pathlib import Path
from xml.sax.saxutils import escape

DOMAINS = [
    ("Identity", "الهوية", 9), ("Data protection", "حماية البيانات", 9), ("Network", "الشبكات", 8),
    ("Workloads", "أحمال العمل", 8), ("Logging", "السجلات", 7), ("Resilience", "المرونة", 7),
]
HEADERS = ["Control code", "Domain", "Domain (AR)", "Title (EN)", "Title (AR)", "Requirement text", "نص المتطلب"]


def rows():
    out, n = [], 0
    for d, (en, ar, count) in enumerate(DOMAINS, start=1):
        for i in range(1, count + 1):
            n += 1
            code = f"CCS-{d}-{i}"
            title_ar = "" if n == 48 else f"ضابط {en} رقم {i}"
            out.append([code, en, ar, f"{en} control {i}", title_ar, f"The tenant applies {en.lower()} control {i}.", f"تطبق المنشأة ضابط {ar} رقم {i}."])
    return out


def cell(ref, value):
    return f'<c r="{ref}" t="inlineStr"><is><t xml:space="preserve">{escape(value)}</t></is></c>' if value else ""


def sheet(data):
    cols = "ABCDEFG"
    body = "".join(f'<row r="{r}">' + "".join(cell(f"{cols[c]}{r}", v) for c, v in enumerate(row)) + "</row>" for r, row in enumerate(data, start=1))
    return ('<?xml version="1.0" encoding="UTF-8" standalone="yes"?>'
            '<worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData>' + body + "</sheetData></worksheet>")


FILES = {
    "[Content_Types].xml": '<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">'
    '<Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/>'
    '<Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>'
    '<Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/></Types>',
    "_rels/.rels": '<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">'
    '<Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>',
    "xl/workbook.xml": '<?xml version="1.0" encoding="UTF-8" standalone="yes"?><workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" '
    'xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="Controls" sheetId="1" r:id="rId1"/></sheets></workbook>',
    "xl/_rels/workbook.xml.rels": '<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">'
    '<Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/></Relationships>',
}

if __name__ == "__main__":
    target = Path(__file__).with_name("cloud_controls_v2.xlsx")
    with zipfile.ZipFile(target, "w", zipfile.ZIP_DEFLATED) as z:
        for name, xml in FILES.items():
            z.writestr(name, xml)
        z.writestr("xl/worksheets/sheet1.xml", sheet([HEADERS, *rows()]))
    print(target, len(rows()), "rows")
