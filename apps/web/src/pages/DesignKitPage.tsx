import { useCallback, useMemo, useState } from 'react';
import { BadgeCheck, CircleCheck, FileText, Info, PenLine, Plus, Send, Trash2, Users } from 'lucide-react';
import { useTranslation } from '@epms/i18n';
import {
  AiLabel, AvatarStack, Button, Callout, Card, CardBody, CardHeader, Chart, Checkbox, Chip, CHIP_TONES, CitationChip, Combobox, DataTable,
  DiffInline, Drawer, Field, Funnel, Gauge, Heatmap, IconButton, Input, KpiSkeleton, KpiTile, Modal, OverdueFlag, PillTabs, ProgressBar, RadioCards, RiskMatrix,
  Ring, ScreenState, Select, StackedBar, STATUS_TONES, StatusChip, Stepper, Switch, Tabs, Tag, Textarea, Timeline, Tracker, toast,
  type ChartTheme, type ColumnDef, type LifecycleStatus,
} from '@epms/ui';
import { registerModal, useModal } from '../shell/modals';
import { Page } from './system';
import { QuizQuestions } from '../modules/trn/runner';
import { LearningContent } from '../modules/trn/learning';

function ExampleModal({ open, onOpenChange }: { open: boolean; onOpenChange: (o: boolean) => void }) {
  const { t } = useTranslation();
  return (
    <Modal open={open} onOpenChange={onOpenChange} title={t('dk.modalTitle')} closeLabel={t('hdr.close')}
      footer={<><Button onClick={() => onOpenChange(false)}>{t('common.cancel')}</Button><Button variant="primary" onClick={() => onOpenChange(false)}>{t('common.save')}</Button></>}>
      <p className="text-2">{t('dk.modalBody')}</p>
      <Field label={t('dk.sample.label')}>{(id) => <Input id={id} placeholder={t('dk.sample.placeholder')} />}</Field>
    </Modal>
  );
}
registerModal('dk-example', ExampleModal);

const Section = ({ id, title, children }: { id: string; title: string; children: React.ReactNode }) => (
  <section aria-labelledby={`dk-${id}`} className="flex flex-col gap-3" data-section={id}>
    <h2 id={`dk-${id}`} className="text-[22px] font-medium">{title}</h2>
    {children}
  </section>
);

const TOKENS = ['primary', 'green-dark', 'green-mid', 'green-soft', 'feature', 'teal-deep', 'teal-brand', 'bg', 'surface', 'surface-3', 'border', 'border-strong', 'text', 'text-2', 'muted', 'success', 'warning', 'danger', 'info', 'violet'] as const;

interface DocRow { code: string; title: string; status: LifecycleStatus; owner: string; updated: string }

export function DesignKitPage() {
  const { t } = useTranslation();
  const modal = useModal();
  const [drawer, setDrawer] = useState(false);
  const [tab, setTab] = useState('t1');
  const [seg, setSeg] = useState('all');
  const [plan, setPlan] = useState('b');
  const [dept, setDept] = useState<string | null>(null);

  const weeks = useMemo(() => Array.from({ length: 8 }, (_, i) => t('dk.week', { n: i + 1 })), [t]);
  const line = useCallback((th: ChartTheme) => ({
    grid: { top: 30, bottom: 24, left: 36, right: 12 },
    legend: { top: 0, [th.rtl ? 'left' : 'right']: 0 },
    tooltip: { trigger: 'axis' },
    xAxis: { type: 'category', data: weeks, inverse: th.rtl, axisLine: { lineStyle: { color: th.grid } }, axisLabel: { color: th.muted } },
    yAxis: { type: 'value', position: th.rtl ? 'right' : 'left', splitLine: { lineStyle: { color: th.grid } }, axisLabel: { color: th.muted } },
    series: [
      { name: t('dk.series.ack'), type: 'line', smooth: true, symbol: 'none', areaStyle: { opacity: 0.08 }, data: [62, 68, 71, 70, 78, 83, 86, 91] },
      { name: t('dk.series.target'), type: 'line', symbol: 'none', lineStyle: { type: 'dashed', width: 1.5 }, data: [85, 85, 85, 85, 85, 85, 85, 85] },
    ],
  }), [t, weeks]);
  const types = useMemo(() => ['dk.typePolicy', 'dk.typeStandard', 'dk.typeProcedure', 'dk.typeGuideline', 'dk.typeForm'].map((k) => t(k)), [t]);
  const bar = useCallback((th: ChartTheme) => ({
    grid: { top: 12, bottom: 24, left: 36, right: 12 }, tooltip: { trigger: 'axis' },
    xAxis: { type: 'category', data: types, inverse: th.rtl, axisLabel: { color: th.muted }, axisLine: { lineStyle: { color: th.grid } } },
    yAxis: { type: 'value', position: th.rtl ? 'right' : 'left', splitLine: { lineStyle: { color: th.grid } }, axisLabel: { color: th.muted } },
    series: [{ type: 'bar', barWidth: 22, itemStyle: { borderRadius: [6, 6, 0, 0] }, data: [42, 28, 64, 19, 33] }],
  }), [types]);
  const donut = useCallback((th: ChartTheme) => ({
    tooltip: { trigger: 'item' }, legend: { bottom: 0 },
    series: [{ type: 'pie', radius: ['55%', '78%'], center: ['50%', '42%'], label: { show: false }, itemStyle: { borderColor: th.surface, borderWidth: 2 },
      data: [['published', 120, '#00A35C'], ['in_review', 18, '#E9A100'], ['draft', 26, '#A8B3BC'], ['under_revision', 9, '#7B3FF2']].map(([k, v, c]) => ({ name: t(`status.${k}`), value: v, itemStyle: { color: c } })) }],
  }), [t]);
  const gauge = useCallback((th: ChartTheme) => ({
    series: [{ type: 'gauge', startAngle: 200, endAngle: -20, min: 0, max: 100, progress: { show: true, width: 12, itemStyle: { color: th.dark ? '#00ED64' : '#00684A' } },
      axisLine: { lineStyle: { width: 12, color: [[1, th.grid]] } }, axisTick: { show: false }, splitLine: { show: false }, axisLabel: { show: false }, pointer: { show: false },
      detail: { valueAnimation: true, offsetCenter: [0, '10%'], fontSize: 28, fontWeight: 500, color: th.text, formatter: '{value}%' }, data: [{ value: 87 }] }],
  }), []);
  const depts = useMemo(() => ['dk.dept.hr', 'dk.dept.it', 'dk.dept.fin', 'dk.dept.legal'].map((k) => t(k)), [t]);
  const heat = useCallback((th: ChartTheme) => ({
    grid: { top: 8, bottom: 40, left: 70, right: 8 }, tooltip: { position: 'top' },
    xAxis: { type: 'category', data: weeks.slice(0, 6), inverse: th.rtl, splitArea: { show: true }, axisLabel: { color: th.muted } },
    yAxis: { type: 'category', data: depts, position: th.rtl ? 'right' : 'left', axisLabel: { color: th.muted } },
    visualMap: { min: 0, max: 100, calculable: false, orient: 'horizontal', left: 'center', bottom: 0, itemHeight: 80, textStyle: { color: th.muted }, inRange: { color: th.dark ? ['#0B2D3B', '#00ED64'] : ['#E3FCEF', '#00684A'] } },
    series: [{ type: 'heatmap', data: depts.flatMap((_, y) => weeks.slice(0, 6).map((__, x) => [x, y, (x * 17 + y * 29 + 40) % 100])), itemStyle: { borderColor: th.surface, borderWidth: 2, borderRadius: 4 } }],
  }), [weeks, depts]);

  const rows: DocRow[] = useMemo(() => ([
    ['POL-IT-0001', 'dk.sample.doc1', 'published', 'dk.owner1', '2026-11-28'], ['POL-HR-0007', 'dk.sample.doc2', 'in_review', 'dk.owner2', '2026-11-30'],
    ['PRC-FIN-0012', 'dk.sample.doc3', 'draft', 'dk.owner3', '2026-12-01'], ['STD-IT-0004', 'dk.sample.doc4', 'approved', 'dk.owner1', '2026-11-15'],
    ['GDL-HR-0002', 'dk.sample.doc5', 'under_revision', 'dk.owner2', '2026-10-02'], ['FRM-PRC-0009', 'dk.sample.doc6', 'retired', 'dk.owner3', '2026-06-20'],
  ] as const).map(([code, title, status, owner, updated]) => ({ code, title: t(title), status, owner: t(owner), updated })), [t]);
  const columns = useMemo<ColumnDef<DocRow, unknown>[]>(() => [
    { accessorKey: 'code', header: t('dk.sample.colCode'), cell: (c) => <span className="id">{String(c.getValue())}</span>, meta: { label: t('dk.sample.colCode') } },
    { accessorKey: 'title', header: t('dk.sample.colTitle'), cell: (c) => <span className="strong">{String(c.getValue())}</span>, meta: { label: t('dk.sample.colTitle') } },
    { accessorKey: 'status', header: t('dk.sample.colStatus'), cell: (c) => <StatusChip status={c.getValue() as LifecycleStatus} />, meta: { label: t('dk.sample.colStatus') } },
    { accessorKey: 'owner', header: t('dk.sample.colOwner'), meta: { label: t('dk.sample.colOwner') } },
    { accessorKey: 'updated', header: t('dk.sample.colUpdated'), cell: (c) => <span className="num">{String(c.getValue())}</span>, meta: { label: t('dk.sample.colUpdated') } },
  ], [t]);
  const bigRows = useMemo(() => Array.from({ length: 2000 }, (_, i) => ({ ...rows[i % rows.length]!, code: `DOC-${String(i + 1).padStart(4, '0')}` })), [rows]);
  const labels = { search: t('common.search'), filters: t('common.filters'), columns: t('common.columns'), previous: t('common.previous'), next: t('common.next'), showing: (n: number) => t('common.showing', { count: n }), actions: t('common.actions') };

  return (
    <Page title={t('dk.title')} subtitle={t('dk.sub')}>
      <div className="flex flex-col gap-8">
        <Section id="colors" title={t('dk.colors')}>
          <div className="grid grid-cols-2 sm:grid-cols-4 lg:grid-cols-5 xl:grid-cols-10 gap-3">
            {TOKENS.map((k) => (
              <div key={k} className="card p-2">
                <div className="h-10 rounded-lg border border-[var(--border)]" style={{ background: `var(--${k})` }} />
                <div className="text-[11.5px] font-semibold mt-2 mono ltr">{`--${k}`}</div>
              </div>
            ))}
          </div>
        </Section>

        <Section id="type" title={t('dk.type')}>
          <Card className="p-5 flex flex-col gap-2">
            <div className="text-[40px] font-medium leading-tight">{t('dk.type.display')}</div>
            <div className="page-title">{t('dk.type.page')}</div>
            <div className="text-[22px] font-medium">{t('dk.type.section')}</div>
            <div className="card-title">{t('dk.type.card')}</div>
            <p className="text-2">{t('dk.type.body')}</p>
            <div className="nav-group !p-0 !text-[var(--muted)]" style={{ fontSize: 11, letterSpacing: 1, textTransform: 'uppercase', fontWeight: 600 }}>{t('dk.type.eyebrow')}</div>
            <code className="id mono text-[13px] c-brand ltr">{'POL-IT-0001 · v3.0 · §4.2'}</code>
          </Card>
        </Section>

        <Section id="buttons" title={t('dk.buttons')}>
          <Card className="p-5 flex flex-wrap gap-2 items-center">
            <Button variant="primary" icon={<Plus />}>{t('dk.btn.primary')}</Button>
            <Button>{t('dk.btn.secondary')}</Button>
            <Button variant="ghost">{t('dk.btn.ghost')}</Button>
            <Button variant="success" icon={<CircleCheck />}>{t('dk.btn.success')}</Button>
            <Button variant="danger" icon={<Trash2 />}>{t('dk.btn.danger')}</Button>
            <Button size="sm">{t('dk.btn.small')}</Button>
            <Button size="lg" variant="primary" iconEnd={<Send />}>{t('dk.btn.large')}</Button>
            <Button disabled>{t('dk.btn.secondary')}</Button>
            <IconButton label={t('common.edit')}><PenLine /></IconButton>
            <IconButton label={t('common.delete')} tone="danger"><Trash2 /></IconButton>
            <span className="inline-flex gap-2 p-2 rounded-xl" style={{ background: 'var(--teal-deep)' }}>
              <Button variant="primary" size="sm">{t('dk.btn.primary')}</Button>
              <Button variant="on-dark" size="sm">{t('dk.btn.onDark')}</Button>
            </span>
          </Card>
        </Section>

        <Section id="chips" title={t('dk.chips')}>
          <Card className="p-5 flex flex-col gap-3">
            <div className="flex flex-wrap gap-2">{(Object.keys(STATUS_TONES) as LifecycleStatus[]).map((s) => <StatusChip key={s} status={s} />)}<OverdueFlag /></div>
            <div className="flex flex-wrap gap-2">{CHIP_TONES.map((tone) => <Chip key={tone} tone={tone} dot={false}>{tone}</Chip>)}</div>
            <div className="flex flex-wrap gap-2 items-center"><Tag>{'ISO 27001'}</Tag><Tag>{'NCA ECC'}</Tag><AiLabel>{t('dk.sample.ai')}</AiLabel><CitationChip code="POL-IT-0001" version="3.0" clause="4.2" /></div>
          </Card>
        </Section>

        <Section id="inputs" title={t('dk.inputs')}>
          <Card className="p-5 grid md:grid-cols-3 gap-4">
            <Field label={t('dk.sample.label')} required help={t('dk.sample.help')}>{(id, d) => <Input id={id} aria-describedby={d} placeholder={t('dk.sample.placeholder')} />}</Field>
            <Field label={t('dk.sample.label')}>{(id) => <Select id={id} options={[1, 2, 3].map((n) => ({ value: String(n), label: t('dk.sample.option', { n }) }))} />}</Field>
            <Field label={t('dk.sample.label')} error={t('dk.sample.error')}>{(id, d) => <Input id={id} aria-describedby={d} invalid defaultValue="—" />}</Field>
            <Field label={t('dk.combo')}>{(id) => <Combobox id={id} options={depts.map((d, i) => ({ value: String(i), label: d }))} value={dept} onChange={setDept} placeholder={t('dk.sample.placeholder')} searchPlaceholder={t('common.search')} emptyText={t('cmd.empty')} />}</Field>
            <Field label={t('sample.description')} optionalLabel={t('common.optional')}>{(id) => <Textarea id={id} rows={2} />}</Field>
            <div className="flex flex-col gap-3 justify-center"><Switch label={t('dk.sample.switch')} defaultChecked /><Checkbox label={t('dk.sample.check')} /></div>
            <div className="md:col-span-3">
              <RadioCards name="plan" label={t('dk.sample.label')} value={plan} onChange={setPlan} options={['a', 'b', 'c'].map((v, i) => ({ value: v, title: t('dk.sample.option', { n: i + 1 }), description: t('dk.sample.help'), icon: <FileText /> }))} />
            </div>
          </Card>
        </Section>

        <Section id="tabs" title={t('dk.tabs')}>
          <Card>
            <Tabs label={t('dk.tabs')} value={tab} onChange={setTab} items={[{ id: 't1', label: t('dk.sample.tab1') }, { id: 't2', label: t('dk.sample.tab2'), count: 4 }, { id: 't3', label: t('dk.sample.tab3') }]} />
            <CardBody><PillTabs label={t('common.filters')} value={seg} onChange={setSeg} items={[{ id: 'all', label: t('dk.sample.all'), count: 42 }, { id: 'mine', label: t('dk.sample.mine') }, { id: 'overdue', label: t('dk.sample.overdue'), count: 3 }]} /></CardBody>
          </Card>
        </Section>

        <Section id="cards" title={t('dk.cards')}>
          <div className="grid sm:grid-cols-2 xl:grid-cols-4 gap-4">
            <KpiTile label={t('dk.sample.kpi1')} value="91%" icon={<BadgeCheck />} trend={{ dir: 'up', text: '+4.2' }} spark={[62, 68, 71, 70, 78, 83, 86, 91]} />
            <KpiTile label={t('dk.sample.kpi2')} value="7" icon={<Info />} tone="amber" trend={{ dir: 'down', text: '-2' }} spark={[12, 11, 9, 10, 9, 8, 7]} />
            <KpiTile label={t('dk.sample.kpi3')} value="14" icon={<Users />} tone="violet" trend={{ dir: 'flat', text: '0' }} />
            <KpiSkeleton />
          </div>
          <div className="grid md:grid-cols-2 gap-4">
            <Card lift>
              <CardHeader title={t('dk.sample.cardTitle')} subtitle={t('dk.sample.cardSub')} icon={<FileText />} actions={<AvatarStack people={[t('dk.owner1'), t('dk.owner2'), t('dk.owner3'), 'A B', 'C D', 'E F'].map((name, i) => ({ id: `p${i}`, name }))} />} />
              <CardBody className="flex flex-col gap-3">
                <p className="text-2">{t('dk.sample.cardBody')}</p>
                <ProgressBar value={72} label={t('dk.sample.kpi1')} />
                <StackedBar label={t('dk.chart.donut')} segments={[{ value: 120, tone: 'success', label: t('status.published') }, { value: 18, tone: 'warning', label: t('status.in_review') }, { value: 26, tone: 'muted', label: t('status.draft') }]} />
              </CardBody>
            </Card>
            <Card className="flex items-center justify-around p-5 gap-4 flex-wrap">
              <Ring value={82} size={120} stroke={12} label={t('dk.chart.gauge')} />
              <Ring value={64} label={t('dk.sample.kpi1')} color="var(--info)" />
              <Ring value={38} size={80} stroke={8} label={t('dk.sample.kpi2')} color="var(--warning)" />
            </Card>
          </div>
        </Section>

        <Section id="table" title={t('dk.table')}>
          <Card>
            <DataTable data={rows} columns={columns} labels={labels} caption={t('dk.table')} pageSize={4} getRowId={(r) => r.code}
              filtersPanel={<><Field label={t('dk.sample.colStatus')}>{(id) => <Select id={id} options={[{ value: '', label: t('dk.sample.all') }]} />}</Field><Field label={t('dk.sample.colOwner')}>{(id) => <Select id={id} options={[{ value: '', label: t('dk.sample.all') }]} />}</Field></>}
              rowActions={() => <><IconButton label={t('common.edit')}><PenLine /></IconButton><IconButton label={t('common.delete')} tone="danger"><Trash2 /></IconButton></>} />
          </Card>
          <Card>
            <CardHeader title={t('dk.virtual')} />
            <DataTable data={bigRows} columns={columns} labels={labels} caption={t('dk.virtual')} getRowId={(r) => r.code} virtual={{ height: 320 }} />
          </Card>
        </Section>

        <Section id="overlays" title={t('dk.overlays')}>
          <Card className="p-5 flex flex-wrap gap-2">
            <Button onClick={() => modal.open('dk-example')} data-testid="open-modal">{t('dk.openModal')}</Button>
            <Button onClick={() => setDrawer(true)}>{t('dk.openDrawer')}</Button>
            <Button onClick={() => toast.success(t('dk.toastMsg'))}>{t('dk.toastSuccess')}</Button>
            <Button onClick={() => toast.error(t('dk.toastErr'))}>{t('dk.toastError')}</Button>
            <Button onClick={() => toast.success(t('dk.toastUndoMsg'), { undo: { label: t('toast.undo'), onUndo: () => toast.info(t('toast.done')) } })}>{t('dk.toastUndo')}</Button>
          </Card>
          <Drawer open={drawer} onOpenChange={setDrawer} title={t('dk.drawerTitle')} closeLabel={t('hdr.close')} footer={<Button variant="primary" onClick={() => setDrawer(false)}>{t('common.save')}</Button>}>
            <p className="text-2">{t('dk.sample.cardBody')}</p>
          </Drawer>
        </Section>

        <Section id="flow" title={t('dk.flow')}>
          <Card><Stepper label={t('dk.flow')} current={2} steps={[t('dk.sample.step1'), t('dk.sample.step2'), t('dk.sample.step3'), t('dk.sample.step4')]} /></Card>
          <div className="grid md:grid-cols-2 gap-4">
            <Card className="p-5"><Tracker steps={[{ title: t('dk.sample.tr1'), meta: '2026-11-28', state: 'done' }, { title: t('dk.sample.tr2'), meta: t('dk.owner2'), state: 'cur' }, { title: t('dk.sample.tr3'), state: 'todo' }]} /></Card>
            <Card className="p-5"><Timeline items={[{ icon: <CircleCheck />, title: t('dk.sample.tl1'), meta: '2026-12-01', tone: 'green' }, { icon: <Send />, title: t('dk.sample.tl2'), meta: '2026-11-20', tone: 'sky' }]} /></Card>
          </div>
        </Section>

        <Section id="states" title={t('dk.states')}>
          <div className="grid md:grid-cols-3 gap-4">
            <Card><ScreenState kind="loading" /></Card>
            <Card><ScreenState kind="empty" action={<Button size="sm" variant="primary" icon={<Plus />}>{t('common.create')}</Button>} /></Card>
            <Card><ScreenState kind="error" traceId="4bf92f3577b34da6a3ce929d0e0e4736" onRetry={() => toast.info(t('state.retry'))} /></Card>
            <Card><ScreenState kind="forbidden" homeHref="/tasks" /></Card>
            <Card><ScreenState kind="notFound" /></Card>
            <Card><ScreenState kind="success" /></Card>
          </div>
        </Section>

        <Section id="charts" title={t('dk.charts')}>
          <div className="grid md:grid-cols-2 xl:grid-cols-3 gap-4">
            <Card><CardHeader title={t('dk.chart.line')} /><CardBody><Chart option={line} label={t('dk.chart.line')} /></CardBody></Card>
            <Card><CardHeader title={t('dk.chart.bar')} /><CardBody><Chart option={bar} label={t('dk.chart.bar')} /></CardBody></Card>
            <Card><CardHeader title={t('dk.chart.donut')} /><CardBody><Chart option={donut} label={t('dk.chart.donut')} /></CardBody></Card>
            <Card><CardHeader title={t('dk.chart.gauge')} /><CardBody><Chart option={gauge} label={t('dk.chart.gauge')} /></CardBody></Card>
            <Card><CardHeader title={t('dk.chart.heatmap')} /><CardBody><Chart option={heat} label={t('dk.chart.heatmap')} /></CardBody></Card>
            <Card className="bg-[#001E2B] text-white"><CardHeader title={t('rpt.idx')} /><CardBody><Gauge value={83} label={t('rpt.idx')} caption={t('rpt.idx')} textColor="#fff" /></CardBody></Card>
            <Card><CardHeader title={t('rpt.pipe.title')} /><CardBody><Funnel label={t('rpt.pipe.title')} stages={[{ key: 'draft', label: t('rpt.st.draft'), count: 9, color: '#5C6C7A' },
              { key: 'in_review', label: t('rpt.st.in_review'), count: 6, color: '#E9A100' }, { key: 'approved', label: t('rpt.st.approved'), count: 3, color: '#016BF8' },
              { key: 'published', label: t('rpt.st.published'), count: 24, color: '#00A35C' }]} /></CardBody></Card>
            <Card><CardHeader title={t('dk.chart.risk')} /><CardBody><RiskMatrix likelihoodLabel={t('dk.likelihood')} impactLabel={t('dk.impact')} counts={[[0, 0, 1, 2, 1], [0, 1, 2, 3, 0], [1, 2, 4, 1, 0], [2, 3, 1, 0, 0], [3, 1, 0, 0, 0]]} /></CardBody></Card>
          </div>
          <Card className="p-5">
            <Heatmap label={t('dk.chart.heatmap')} rows={depts} cols={[1, 2, 3, 4, 5].map((n) => t('dk.ctl', { n }))} values={[[95, 82, 40, 100, 66], [72, 91, 55, 0, 88], [100, 64, 77, 93, 45], [58, 99, 81, 70, 92]]} />
          </Card>
        </Section>

        <Section id="learning" title={t('dk.learning')}>
          <LearningSamples />
        </Section>

        <Section id="misc" title={t('dk.misc')}>
          <Card className="p-5 flex flex-col gap-3">
            <Callout icon={<Info />}>{t('dk.sample.callout')}</Callout>
            <p className="text-2"><DiffInline removed={t('dk.sample.diffOld')} added={t('dk.sample.diffNew')} /></p>
            <div className="flex gap-2 items-center flex-wrap"><AiLabel>{t('dk.sample.ai')}</AiLabel><CitationChip code="POL-HR-0007" version="2.1" clause="3" href="#" /></div>
          </Card>
        </Section>
      </div>
    </Page>
  );
}

/** M11: the knowledge-check question list and the Summary & FAQ content with sample data. */
function LearningSamples() {
  const { t, i18n } = useTranslation();
  const lang: 'en' | 'ar' = i18n.language === 'ar' ? 'ar' : 'en';
  const [answers, setAnswers] = useState<Record<string, string[]>>({});
  const attempt = useMemo(() => ({
    attemptId: 'a', preview: true, language: lang, passMark: 80, attemptsUsed: 0, attemptsAllowed: 2, attemptsLeft: 2,
    document: { code: 'POL-IT-0012', title: '' }, version: 'v3.1',
    questions: [
      { id: 'q1', type: 'single' as const, text: t('dk.sample.quizQ1'), fallback: false, options: [1, 2, 3].map((n) => ({ id: `q1o${n}`, text: t(`dk.sample.quizQ1o${n}`) })) },
      { id: 'q2', type: 'multi' as const, text: t('dk.sample.quizQ2'), fallback: false, options: [1, 2, 3].map((n) => ({ id: `q2o${n}`, text: t(`dk.sample.quizQ2o${n}`) })) },
    ],
  }), [t, lang]);
  const learning = useMemo(() => ({
    versionId: 'v', language: lang, fallback: false,
    summary: { text: t('dk.sample.summary'), source: 'human', ai: false },
    highlights: { items: [t('dk.sample.hl1'), t('dk.sample.hl2')], source: 'ai', ai: true },
    faqs: [{ id: 'f1', question: t('dk.sample.faqQ'), answer: t('dk.sample.faqA'), promoted: true }],
    training: [{ id: 'c1', title: t('dk.sample.course'), url: '#', kind: 'url', requiredBeforeAck: true, completedAt: null }],
  }), [t, lang]);
  return (
    <div className="grid lg:grid-cols-2 gap-4">
      <Card className="p-5 flex flex-col gap-3"><QuizQuestions attempt={attempt} answers={answers} setAnswers={setAnswers} /></Card>
      <Card><LearningContent l={learning} lang={lang} /></Card>
    </div>
  );
}
