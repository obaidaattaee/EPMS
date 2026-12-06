-- Bumped whenever ydoc_state is discarded (a non-collaborative save replaced the content). Browsers key their offline copy
-- (y-indexeddb) by it, so a copy from an older Yjs history is never merged into a rebuilt one (that would duplicate content).
ALTER TABLE aut.content_variant ADD COLUMN collab_epoch int NOT NULL DEFAULT 1;
