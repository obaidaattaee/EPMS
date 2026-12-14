import { Megaphone, Siren } from 'lucide-react';
import { anyOf, perm } from '@epms/permissions';
import type { NavGroup } from '../../shell/nav-types';

export const casesNav: NavGroup = {
  id: 'g.cases', labelKey: 'g.cases', items: [
    { id: 'cases', icon: Siren, labelKey: 'nav.cases', permission: perm('vio.manage_cases'), flag: 'violations', also: ['case'], badgeQuery: 'cases.count' },
    { id: 'speakup-settings', icon: Megaphone, labelKey: 'nav.speakup-settings', permission: anyOf(perm('vio.configure'), perm('config.org')), flag: 'violations' },
  ],
};
