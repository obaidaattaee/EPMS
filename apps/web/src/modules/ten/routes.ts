import { lazy, type ComponentType } from 'react';

/** `/$page` screens owned by tenancy & subscription (M19), code-split. Security › Operator access lives in the IAM security page. */
export const tenPages: Record<string, ComponentType> = {
  subscription: lazy(() => import('./pages/SubscriptionPage').then((m) => ({ default: m.SubscriptionPage }))),
  onboarding: lazy(() => import('./pages/OnboardingPage').then((m) => ({ default: m.OnboardingPage }))),
  domains: lazy(() => import('./pages/DomainsPage').then((m) => ({ default: m.DomainsPage }))),
};
