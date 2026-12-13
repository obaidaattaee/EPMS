import type { ComponentType } from 'react';

/**
 * Extra sections of the document-type modal (M02), supplied by later modules (M10: HR disciplinary link settings).
 * A section shows only for a saved type. It gets the switch values of the form and registers a save step that runs after the type itself is saved.
 */
export interface DocTypeSectionProps {
  typeCode: string;
  hrDisciplinaryLink: boolean;
  /** Called once with the section's save step; return a rejected promise to keep the modal open. */
  onRegister: (save: () => Promise<void>) => void;
}
export interface DocTypeSection { id: string; order: number; component: ComponentType<DocTypeSectionProps> }

const sections: DocTypeSection[] = [];
export function registerDocTypeSection(s: DocTypeSection) {
  if (!sections.some((x) => x.id === s.id)) sections.push(s);
  sections.sort((a, b) => a.order - b.order);
}
export const docTypeSections = (): readonly DocTypeSection[] => sections;
