import { Bot, Building2, Gauge, Globe, History, KeyRound, Palette, Plug, RefreshCw, Rocket, ShieldCheck, Upload, Users, UserSearch } from 'lucide-react';
import { allOf, anyOf, perm } from '@epms/permissions';
import type { NavGroup } from '../../shell/nav-types';

const org = perm('config.org');
export const orgNav: NavGroup = {
  id: 'g.org', labelKey: 'g.org', items: [
    { id: 'onboarding', icon: Rocket, labelKey: 'nav.onboarding', permission: org },
    { id: 'org', icon: Building2, labelKey: 'nav.org', permission: org },
    { id: 'users', icon: Users, labelKey: 'nav.users', permission: perm('users.manage') },
    { id: 'import-center', icon: Upload, labelKey: 'nav.import-center', permission: anyOf(perm('users.import'), org), also: ['user-import'] },
    { id: 'roles', icon: KeyRound, labelKey: 'nav.roles', permission: perm('roles.manage') },
    { id: 'security', icon: ShieldCheck, labelKey: 'nav.security', permission: perm('security.manage') },
    { id: 'domains', icon: Globe, labelKey: 'nav.domains', permission: org },
    { id: 'hr-sync', icon: RefreshCw, labelKey: 'nav.hr-sync', permission: anyOf(org, perm('integrations.manage')) },
    { id: 'branding', icon: Palette, labelKey: 'nav.branding', permission: org },
    { id: 'integrations', icon: Plug, labelKey: 'nav.integrations', permission: anyOf(org, perm('integrations.manage')) },
    { id: 'ai-settings', icon: Bot, labelKey: 'nav.ai-settings', permission: org },
    { id: 'config-history', icon: History, labelKey: 'nav.config-history', permission: org },
    { id: 'privacy', icon: UserSearch, labelKey: 'nav.privacy', permission: anyOf(org, allOf(perm('audit.view', 'all'), perm('cmp.manage_mapping', 'all'))) },
    { id: 'subscription', icon: Gauge, labelKey: 'nav.subscription', permission: org },
  ],
};
