import { Blocks, FolderSync, KeySquare, Mail, Webhook } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import { SectionMenu, useSection, type SectionDef } from '../../adm/components';
import { EmailSection } from '../../ntf/pages/IntegrationsPage';
import { useSession } from '../../../lib/session';
import { directoryRule } from '../lib';
import { ConnectedApps, orderedConnectors, useConnectors } from '../sections/ConnectedApps';
import { ApiClients, useApiClients } from '../sections/ApiClients';
import { Webhooks, useWebhooks } from '../sections/Webhooks';
import { Directories, useDirectories } from '../sections/Directories';

const ALL = ['apps', 'api', 'hooks', 'directories', 'email'] as const;
type Section = (typeof ALL)[number];

/**
 * Integrations (M20 §7.1, §7.2b): connected apps, API clients, webhooks and directory connectors, plus M07's Email section.
 * `?section=` deep-links a section; directory connectors also need the people-import permission.
 */
export function IntegrationsPage() {
  const { t } = useTranslation();
  const { can } = useSession();
  const dirs = can(directoryRule);
  const ids = ALL.filter((s) => s !== 'directories' || dirs);
  const [section, go] = useSection<Section>('integrations', ids);
  // The menu counts share the sections' queries (react-query dedupes them).
  const apps = useConnectors();
  const clients = useApiClients();
  const hooks = useWebhooks();
  const directories = useDirectories(dirs);
  const appList = apps.data ? orderedConnectors(apps.data.items) : null;
  const sections: SectionDef<Section>[] = [
    { id: 'apps', icon: Blocks, tone: 't-teal', count: appList ? `${appList.filter((a) => a.status === 'connected').length}/${appList.length}` : undefined },
    { id: 'api', icon: KeySquare, tone: 't-navy', count: clients.data?.items.filter((c) => !c.revokedAt).length },
    { id: 'hooks', icon: Webhook, tone: 't-violet', count: hooks.data?.items.length },
    ...(dirs ? [{ id: 'directories' as const, icon: FolderSync, tone: 't-sky', count: directories.data?.items.length }] : []),
    { id: 'email', icon: Mail, tone: 't-gold' },
  ];
  return (
    <div className="page" data-testid="int-page">
      <div className="page-h"><div><h2 className="page-title">{t('nav.integrations')}</h2><p className="page-sub">{t('int.sub')}</p></div></div>
      <div className="grid grid-cols-1 lg:grid-cols-[250px_1fr] gap-4 items-start">
        <SectionMenu sections={sections} value={section} onChange={go} label={t('int.menu')} prefix="int.s" />
        <div className="min-w-0" data-section-active={section}>
          {section === 'apps' && <ConnectedApps />}
          {section === 'api' && <ApiClients />}
          {section === 'hooks' && <Webhooks />}
          {section === 'directories' && <Directories />}
          {section === 'email' && <EmailSection />}
        </div>
      </div>
    </div>
  );
}
