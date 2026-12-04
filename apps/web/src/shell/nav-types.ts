import type { LucideIcon } from 'lucide-react';
import type { Rule } from '@epms/permissions';

/** One sidebar entry. `permission` is a permission rule over keys + scopes, never a role (SDC-23). */
export interface NavItem {
  id: string;
  icon: LucideIcon;
  labelKey: string;
  permission: Rule;
  /** Feature flag that must be on, in addition to the permission. */
  flag?: string;
  /** Query key whose count is shown as a badge (wired by later modules). */
  badgeQuery?: string;
  /** Child routes that keep this item active. */
  also?: string[];
}

export interface NavGroup { id: string; labelKey: string; items: NavItem[] }
