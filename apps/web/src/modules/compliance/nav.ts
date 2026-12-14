import { BrainCircuit, FileBarChart, FileWarning, Grid3x3, KeySquare, Landmark, LockKeyhole, PackageCheck, PieChart, ScrollText } from 'lucide-react';
import { anyOf, perm } from '@epms/permissions';
import type { NavGroup } from '../../shell/nav-types';

export const complianceNav: NavGroup = {
  id: 'g.compliance', labelKey: 'g.compliance', items: [
    { id: 'analytics', icon: PieChart, labelKey: 'nav.analytics', permission: perm('rpt.view', 'all') },
    { id: 'exceptions', icon: FileWarning, labelKey: 'nav.exceptions', permission: perm('exc.view'), flag: 'exceptions', also: ['exception'] },
    { id: 'frameworks', icon: Landmark, labelKey: 'nav.frameworks', permission: perm('cmp.manage_mapping', 'all', 'view'), also: ['framework', 'framework-import'] },
    { id: 'coverage', icon: Grid3x3, labelKey: 'nav.coverage', permission: perm('cmp.manage_mapping', 'all', 'view'), also: ['control', 'controls'] },
    { id: 'evidence', icon: PackageCheck, labelKey: 'nav.evidence', permission: perm('evidence.export', 'all') },
    { id: 'audit', icon: ScrollText, labelKey: 'nav.audit', permission: perm('audit.view') },
    { id: 'elevated-access', icon: KeySquare, labelKey: 'nav.elevated-access', permission: perm('audit.view') },
    { id: 'legal-holds', icon: LockKeyhole, labelKey: 'nav.legal-holds', permission: anyOf(perm('retention.legal_hold'), perm('retention.view')) },
    { id: 'reports', icon: FileBarChart, labelKey: 'nav.reports', permission: perm('rpt.view', 'all') },
    { id: 'ai-insights', icon: BrainCircuit, labelKey: 'nav.ai-insights', permission: perm('ai.authoring', 'all') },
  ],
};
