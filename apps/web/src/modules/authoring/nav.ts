import { CalendarClock, Files, Megaphone, UploadCloud } from 'lucide-react';
import { allOf, anyOf, perm } from '@epms/permissions';
import type { NavGroup } from '../../shell/nav-types';

export const authoringNav: NavGroup = {
  id: 'g.authoring', labelKey: 'g.authoring', items: [
    { id: 'documents', icon: Files, labelKey: 'nav.documents', permission: perm('doc.view_drafts', 'all', 'own'), also: ['new', 'editor', 'translate', 'versions', 'quiz', 'publish'] },
    { id: 'reviews', icon: CalendarClock, labelKey: 'nav.reviews', permission: anyOf(perm('pub.publish_retire'), perm('doc.edit', 'own')) },
    { id: 'campaigns', icon: Megaphone, labelKey: 'nav.campaigns', permission: perm('att.manage_campaigns'), also: ['campaign'] },
    { id: 'import', icon: UploadCloud, labelKey: 'nav.import', permission: allOf(perm('import.run'), perm('doc.edit')) },
  ],
};
