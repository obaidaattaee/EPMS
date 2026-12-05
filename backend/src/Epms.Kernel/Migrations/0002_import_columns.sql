-- The file's column headers, so the mapping step can offer them (M01 user import wizard).
ALTER TABLE kernel.import_job ADD COLUMN columns text[] NOT NULL DEFAULT '{}';
