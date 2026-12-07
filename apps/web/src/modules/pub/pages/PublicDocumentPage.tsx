import { useEffect, useState } from 'react';
import { useParams } from '@tanstack/react-router';
import { ShieldCheck } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { useApiQuery } from '@epms/api-client';
import { Card, PillTabs, ScreenState, Skeleton } from '@epms/ui';

interface PublicDoc {
  tenant: { slug: string; nameEn: string; nameAr: string }; code: string; titleEn: string | null; titleAr: string | null; version: string | null;
  effectiveDate: string | null; masterLanguage: string;
  clauses: { stableKey: string; number: string; heading: boolean; textEn: string | null; textAr: string | null }[];
}

/**
 * Public document (PUB-07): read-only, no sign-in and no app chrome. The API answers 404 unless the flag is on, the link is enabled and the
 * document is a Public one in force. `?embed=1` drops the outer margins for the embeddable iframe.
 */
export function PublicDocumentPage() {
  const { t, i18n } = useTranslation();
  const { tenant, slug } = useParams({ from: '/public/$tenant/docs/$slug' });
  const embed = typeof window !== 'undefined' && new URLSearchParams(window.location.search).get('embed') === '1';
  const q = useApiQuery<PublicDoc>(['public', tenant, slug], `/public/${encodeURIComponent(tenant)}/docs/${encodeURIComponent(slug)}`, { retry: false });
  const [lang, setLang] = useState<'en' | 'ar'>(i18n.language === 'ar' ? 'ar' : 'en');
  const d = q.data;
  const title = d ? (lang === 'ar' ? d.titleAr ?? d.titleEn : d.titleEn ?? d.titleAr) ?? d.code : '';
  useEffect(() => { if (d) document.title = `${title} · ${lang === 'ar' ? d.tenant.nameAr : d.tenant.nameEn}`; }, [d, title, lang]);
  useEffect(() => { void i18n.changeLanguage(lang); document.documentElement.dir = lang === 'ar' ? 'rtl' : 'ltr'; document.documentElement.lang = lang; }, [lang, i18n]);

  if (q.isPending) return <main className="max-w-3xl mx-auto p-6"><Skeleton className="h-8 w-2/3" /><Skeleton className="h-40 w-full mt-6" /></main>;
  if (!d) return <main className="max-w-xl mx-auto p-6"><Card><ScreenState kind="notFound" homeHref="" /></Card></main>;
  return (
    <main className={embed ? 'p-4' : 'max-w-3xl mx-auto p-6'} data-testid="public-doc">
      <header className="flex flex-wrap items-center gap-3">
        <div className="w-9 h-9 rounded-xl grid place-items-center bg-primary" aria-hidden><ShieldCheck className="text-teal-deep w-5 h-5" /></div>
        <div className="flex-1 font-bold">{lang === 'ar' ? d.tenant.nameAr : d.tenant.nameEn}</div>
        <PillTabs label={t('lib.doc.reading')} value={lang} onChange={(v) => setLang(v as 'en' | 'ar')} items={[{ id: 'en', label: 'EN' }, { id: 'ar', label: 'العربية' }]} />
      </header>
      <Card className="p-6 mt-4">
        <h1 className="text-[22px] font-bold" dir="auto">{title}</h1>
        <div className="text-[12.5px] muted mt-1"><span dir="ltr">{d.code}</span>{d.version && <> · {t('lib.versionN', { v: d.version })}</>}{d.effectiveDate && <> · {t('lib.col.effective')}: {d.effectiveDate}</>}</div>
        <div className="mt-5 flex flex-col gap-2" lang={lang}>
          {d.clauses.map((c) => {
            const text = (lang === 'ar' ? c.textAr ?? c.textEn : c.textEn ?? c.textAr) ?? '';
            return c.heading
              ? <h2 key={c.stableKey} className="font-bold text-[16px] mt-3" dir="auto">{c.number} {text}</h2>
              : <p key={c.stableKey} className="text-[14px] leading-relaxed" dir="auto"><span className="muted num me-1">{c.number}</span>{text}</p>;
          })}
        </div>
      </Card>
      <footer className="text-center text-[12px] muted mt-4">{t('pub.public.uncontrolled')}</footer>
    </main>
  );
}
