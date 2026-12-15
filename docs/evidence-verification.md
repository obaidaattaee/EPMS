# Verifying an EPMS evidence pack offline / التحقق من حزمة أدلة EPMS دون اتصال

An evidence pack is a signed PDF report plus a ZIP:

| File | Purpose |
|---|---|
| `manifest.json` | every file with its SHA-256, the pack metadata, the audit chain head at generation and the latest anchor |
| `manifest.sig` | detached CMS (CAdES-B-B) signature over `manifest.json` |
| `signer.pem` | the signing certificate (compare its fingerprint with the one your organisation publishes) |
| `report.pdf` | the report, signed PAdES-B-B (any PDF signature validator shows it) |
| `csv/*.csv` | data, UTF-8 with BOM |
| `documents/{code}/{version}.pdf` | rendered document versions |

## With epms-verify (release artifact; `dotnet publish backend/tools/Epms.Verify -c Release -r <rid>` with PublishSingleFile)
```
$ epms-verify pack.zip --cert nour-evidence.pem
Signature valid (signer: CN=EPMS Evidence Service — Nour Holding Co., O=EPMS, SHA-256 fingerprint 3f1c…)
14 file(s) OK
Anchor reference present (2026-12-15, 9ab2…)
VERIFIED
```
Change one byte of a CSV and it reports `FAILED: csv/attestations.csv (hash differs)` and `NOT VERIFIED` (exit code 1). A different key reports
`Signature made with a different key`. `--anchor anchor-2026-12-15.json` (downloaded from Audit log › Anchors) also checks the anchor object
and its signature against the manifest.

## With openssl
```
openssl cms -verify -binary -inform DER -in manifest.sig -content manifest.json -certfile signer.pem -noverify -out /dev/null
sha256sum csv/*.csv report.pdf    # compare with manifest.json
```

## بالعربية
- `epms-verify pack.zip --cert الشهادة.pem` يتحقق من التوقيع ومن بصمة كل ملف، ويذكر اسم أي ملف تغيّر.
- `--anchor` يطابق المرساة اليومية المنزّلة من «سجل التدقيق › المراسي» مع البيان.
- رمز الخروج 0 يعني تم التحقق، و1 يعني فشل التحقق.
