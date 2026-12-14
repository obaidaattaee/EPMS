import { BellRing, FileCog, LayoutTemplate, Mail, Route, Tags, Workflow } from 'lucide-react';
import { perm } from '@epms/permissions';
import type { NavGroup } from '../../shell/nav-types';

const p = perm('config.documents');
export const setupNav: NavGroup = {
  id: 'g.setup', labelKey: 'g.setup', items: [
    { id: 'doc-types', icon: FileCog, labelKey: 'nav.doc-types', permission: p },
    { id: 'metadata', icon: Tags, labelKey: 'nav.metadata', permission: p },
    { id: 'workflows', icon: Workflow, labelKey: 'nav.workflows', permission: p, also: ['workflow'] },
    { id: 'reminders', icon: BellRing, labelKey: 'nav.reminders', permission: p },
    { id: 'templates', icon: Mail, labelKey: 'nav.templates', permission: p },
    { id: 'doc-templates', icon: LayoutTemplate, labelKey: 'nav.doc-templates', permission: p },
    { id: 'exception-rules', icon: Route, labelKey: 'nav.exception-rules', permission: p, flag: 'exceptions' },
  ],
};
