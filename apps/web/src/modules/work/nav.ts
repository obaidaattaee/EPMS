import { LayoutDashboard, ListChecks, Stamp, UsersRound } from 'lucide-react';
import { anyOf, perm } from '@epms/permissions';
import type { NavGroup } from '../../shell/nav-types';

export const workNav: NavGroup = {
  id: 'g.work', labelKey: 'g.work', items: [
    { id: 'tasks', icon: ListChecks, labelKey: 'nav.tasks', permission: perm('self.service'), badgeQuery: 'tasks.count' },
    { id: 'approvals', icon: Stamp, labelKey: 'nav.approvals', permission: anyOf(perm('wf.review_approve'), perm('exc.approve')), also: ['approval'], badgeQuery: 'approvals.count' },
    { id: 'team', icon: UsersRound, labelKey: 'nav.team', permission: perm('att.view_status', 'team') },
    { id: 'dashboard', icon: LayoutDashboard, labelKey: 'nav.dashboard', permission: perm('rpt.view', 'all', 'team', 'own_docs') },
  ],
};
