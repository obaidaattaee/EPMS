# Authoring (M04)

Drafting: the new-document wizard, the structured editor's server side, co-authoring storage, comments, attachments,
DOCX/PDF sources, exports and templates. Screens live in `apps/web/src/modules/authoring`, the shared content schema in
`packages/editor`, and the collaboration server in `apps/collab`.

## Content model

A variant's content is ProseMirror JSON:

```
doc
└── section  (attrs: key, stableKey, mandatory, guidanceEn, guidanceAr)   one or more
    ├── heading (level 1)                                               the section title, always first
    └── clause | paragraph | heading 2/3 | bulletList | orderedList | table | callout | blockquote | image
        clause attrs: stableKey, dir (auto | ltr | rtl), aiSuggested, aiInteractionId
```

Inline: text with bold, italic, underline, superscript, link and `comment` marks (several may overlap), and `footnote` atoms.
Images are stored by file id (`fileId`), never by URL: the editor asks `GET /aut/images/{fileId}/url` for a short-lived link
(uploader, or anyone who can see a draft that holds the image).

## Numbering

Numbers are never stored in the content; they are computed (the editor draws them as decorations, the server writes them into
the clause projection):

- section **n** = its 1-based index among the document's sections;
- clause **n.m** = its 1-based index among the `clause` nodes directly inside section n (paragraphs, lists, tables and
  sub-headings don't take a number);
- the section heading's row is **n** (heading = true).

The C# projection (`Application/Projection.cs`) and the TypeScript one (`packages/editor/src/numbering.ts`) must agree. Both
run the same vectors in `packages/editor/test-vectors/numbering.json` (23 documents: empty, Arabic and mixed text, tables,
moved clauses, duplicate and missing keys, sections without keys…) from Vitest and xUnit. Change the rules in both places and
add a vector.

## Stable keys

Every section and clause has a `stableKey` that never changes while the node exists. Comments, translations (M06), version
diffs (M05), acknowledgments (M10) and control mappings (M15) point at the key, not the number.

| Edit | Result |
|---|---|
| New clause or section | gets a new key (`newStableKey()`, 10 URL-safe characters) |
| Move a clause (Alt+↑/↓, toolbar) | the node moves with its key; only numbers change |
| Split a clause | the first half keeps the key, the second gets a new one |
| Merge two clauses | the surviving (first) node keeps its key |
| Paste or duplicate a clause | the copy gets a new key; the original keeps its own |
| Clone a document | every key is new (a clone is a new document) |
| New version from published | every key is kept |

The editor enforces this with `stableKeysPlugin` (the node that held a key before the change wins a collision). The server
rejects content with duplicate keys (`422 duplicate_clause_key`) and templates' mandatory sections can't be removed
(`422 mandatory_section_removed`; the editor blocks it first with "Required by the {type} template").

## Saving

Drafts are edited only through the collaboration server (Hocuspocus): it loads `GET /internal/aut/variants/{id}/state` and
stores `PUT …/state` (Yjs state + JSON) at most 2 s after a pause and at least every 30 s, with `X-Internal-Key`. A store whose
JSON hash didn't change only refreshes the Yjs state (idempotent; no new projection, no event). The first load of a document
without Yjs state stores the state built from JSON with `initial: true`. A save outside the collaboration path (`PUT
/aut/versions/{id}/variants/{lang}` with `If-Match`, source conversion) clears the Yjs state and bumps `collab_epoch`; browsers
key their offline copy by the epoch, so an old offline copy is never merged into the rebuilt history.

## Contracts used by other modules

- `IAuthoringContent.SubmitChecksAsync(versionId)` — the M08 submit gate (metadata complete, AI suggestions resolved).
- `IDraftContentProvider` (Lib extension point) — makes never-published drafts searchable by their content.
- Events: `Aut.ContentSaved`, `Aut.MentionRaised`, `Aut.DraftCreated`.
