import {
  Activity, BookOpen, Briefcase, Building2, ClipboardCheck, Compass, Cpu, FileInput, FileText, Fingerprint, Gavel, Globe, HardHat, HeartPulse, Landmark, Leaf,
  ListOrdered, Lock, Ruler, Scale, Shield, ShieldCheck, ShoppingCart, Truck, Users, type LucideIcon,
} from 'lucide-react';

/** Icons an admin can pick for document types and categories (stored as lucide names). */
export const ICONS: Record<string, LucideIcon> = {
  'shield-check': ShieldCheck, ruler: Ruler, 'list-ordered': ListOrdered, compass: Compass, 'file-input': FileInput, 'file-text': FileText,
  shield: Shield, users: Users, landmark: Landmark, scale: Scale, 'hard-hat': HardHat, 'shopping-cart': ShoppingCart, fingerprint: Fingerprint,
  activity: Activity, 'book-open': BookOpen, briefcase: Briefcase, 'building-2': Building2, 'clipboard-check': ClipboardCheck, cpu: Cpu, gavel: Gavel,
  globe: Globe, 'heart-pulse': HeartPulse, leaf: Leaf, lock: Lock, truck: Truck,
};

export function DynIcon({ name, className }: { name: string; className?: string }) {
  const Icon = ICONS[name] ?? FileText;
  return <Icon className={className ?? 'ic'} aria-hidden />;
}

/** Category tones (tile classes) the API accepts. */
export const TONES = ['t-navy', 't-teal', 't-gold', 't-violet', 't-amber', 't-sky', 't-rose', 't-green', 't-red', 't-slate'] as const;
