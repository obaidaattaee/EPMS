-- Import warnings (M03 bulk import): a warning is reported but the row is still imported; an error skips the row.
ALTER TABLE kernel.import_row_error ADD COLUMN level text NOT NULL DEFAULT 'error' CHECK (level IN ('error', 'warning'));
