import { Fragment } from 'react';

const decoder = typeof DOMParser !== 'undefined' ? new DOMParser() : null;
const decode = (s: string) => decoder?.parseFromString(`<!doctype html><body>${s}`, 'text/html').body.textContent ?? s;

/** Renders the server's highlight (HTML-encoded text with <mark> tags) as text + <mark> elements, never as raw HTML. */
export function Highlighted({ html }: { html: string }) {
  const parts = html.split(/<mark>(.*?)<\/mark>/gs);
  return <>{parts.map((p, i) => (i % 2 ? <mark key={i}>{decode(p)}</mark> : <Fragment key={i}>{decode(p)}</Fragment>))}</>;
}
