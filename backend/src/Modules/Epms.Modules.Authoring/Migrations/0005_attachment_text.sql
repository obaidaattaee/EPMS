-- G-M03-1 (LIB-05): attachments of a version are text-indexed. The text is extracted once the file is clean (Word via OpenXML, PDF via
-- PdfPig) and kept with the attachment, so search, drafts and the published version read it without opening the file again.
ALTER TABLE aut.attachment ADD COLUMN file_name text;
ALTER TABLE aut.attachment ADD COLUMN extracted_text text;
