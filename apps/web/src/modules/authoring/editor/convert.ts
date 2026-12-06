/**
 * "Convert to editable" (AUT-02): the server turns a .docx into plain HTML (Mammoth). This shapes it into the content model:
 * every h1/h2 opens a section (as its heading), paragraphs become clauses, lists and tables are kept, everything else becomes
 * a clause with its text. Stable keys are assigned by the editor's key plugin when the content is loaded.
 */
export function structureImportedHtml(html: string, untitled: string): string {
  const src = new DOMParser().parseFromString(`<body>${html}</body>`, 'text/html').body;
  const out = document.createElement('div');
  let section: HTMLElement | null = null;
  const open = (title: string) => {
    section = document.createElement('section');
    section.setAttribute('data-section', `imported_${out.children.length + 1}`);
    const h = document.createElement('h1');
    h.textContent = title;
    section.append(h);
    out.append(section);
    return section;
  };
  const current = () => section ?? open(untitled);
  const clause = (from: Element) => {
    const p = document.createElement('p');
    p.setAttribute('data-clause', '');
    p.innerHTML = from.innerHTML;
    return p;
  };
  for (const node of [...src.childNodes]) {
    if (node.nodeType === Node.TEXT_NODE) {
      if (node.textContent?.trim()) { const p = document.createElement('p'); p.setAttribute('data-clause', ''); p.textContent = node.textContent; current().append(p); }
      continue;
    }
    if (!(node instanceof Element)) continue;
    const tag = node.tagName.toLowerCase();
    if (tag === 'h1' || tag === 'h2') { open(node.textContent?.trim() || untitled); continue; }
    if (tag === 'h3' || tag === 'h4' || tag === 'h5' || tag === 'h6') {
      const h = document.createElement(tag === 'h3' ? 'h2' : 'h3');
      h.innerHTML = node.innerHTML;
      current().append(h);
      continue;
    }
    if (tag === 'p') { if (node.textContent?.trim() || node.querySelector('img')) current().append(clause(node)); continue; }
    if (tag === 'ul' || tag === 'ol' || tag === 'table' || tag === 'blockquote') { current().append(node.cloneNode(true)); continue; }
    if (node.textContent?.trim()) current().append(clause(node));
  }
  if (!out.children.length) open(untitled);
  return out.innerHTML;
}
