import { Toaster as Sonner, toast as sonner } from 'sonner';
import { CircleAlert, CircleCheck, Info } from 'lucide-react';

/** Toast host: bottom-end, teal-deep (DESIGN.md). Mount once in the shell. */
export function Toaster({ dir }: { dir: 'ltr' | 'rtl' }) {
  return (
    <Sonner position={dir === 'rtl' ? 'bottom-left' : 'bottom-right'} dir={dir} visibleToasts={4}
      toastOptions={{ unstyled: false, classNames: { toast: 'epms-toast' } }}
      icons={{ success: <CircleCheck />, error: <CircleAlert />, info: <Info /> }} />
  );
}

/** `duration` in ms; 9,000 is the longest a toast stays (DESIGN.md). */
export interface ToastOptions { undo?: { label: string; onUndo: () => void }; duration?: number }
const opts = (o?: ToastOptions) => ({
  ...(o?.undo ? { action: { label: o.undo.label, onClick: o.undo.onUndo } } : {}),
  ...(o?.duration ? { duration: Math.min(o.duration, 9000) } : {}),
});

export const toast = {
  success: (msg: string, o?: ToastOptions) => sonner.success(msg, opts(o)),
  error: (msg: string, o?: ToastOptions) => sonner.error(msg, opts(o)),
  info: (msg: string, o?: ToastOptions) => sonner.info(msg, opts(o)),
};
