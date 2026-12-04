import { BadgeCheck, Inbox } from 'lucide-react';
import { anyOf, perm } from '@epms/permissions';
import type { NavGroup } from '../../shell/nav-types';

export const meNav: NavGroup = {
  id: 'g.me', labelKey: 'g.me', items: [
    { id: 'acknowledgments', icon: BadgeCheck, labelKey: 'nav.acknowledgments', permission: perm('att.attest') },
    { id: 'requests', icon: Inbox, labelKey: 'nav.requests', permission: anyOf(perm('exc.request'), perm('vio.report')) },
  ],
};
