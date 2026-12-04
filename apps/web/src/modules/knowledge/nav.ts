import { LibraryBig, Sparkles } from 'lucide-react';
import { perm } from '@epms/permissions';
import type { NavGroup } from '../../shell/nav-types';

export const knowledgeNav: NavGroup = {
  id: 'g.knowledge', labelKey: 'g.knowledge', items: [
    { id: 'library', icon: LibraryBig, labelKey: 'nav.library', permission: perm('doc.view_published'), also: ['search', 'document'] },
    { id: 'assistant', icon: Sparkles, labelKey: 'nav.assistant', permission: perm('ai.qa'), flag: 'ai.assistant' },
  ],
};
