import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { describe, expect, it, vi } from 'vitest';
import {
  AiLabel, Avatar, AvatarStack, Badge, Button, Callout, Card, CardBody, CardHeader, Checkbox, Chip, CHIP_TONES, CitationChip, Combobox,
  CommandPalette, DataTable, DiffInline, pageWindow, Drawer, DropdownMenu, Field, Heatmap, IconButton, Input, KpiTile, Modal, OverdueFlag, PillTabs,
  ProgressBar, RadioCards, Ring, RiskMatrix, ScreenState, Select, Sparkline, StackedBar, StatusChip, STATUS_TONES, Stepper, Switch, Tabs,
  Tag, Textarea, Timeline, Toaster, Tooltip, Tracker, initials, themedOption, toast, type ColumnDef, type LifecycleStatus,
} from '../index';

describe('Button / IconButton', () => {
  it('renders variants as pills and handles clicks', async () => {
    const onClick = vi.fn();
    render(<><Button variant="primary" onClick={onClick}>Save</Button><Button variant="danger" size="sm">Del</Button></>);
    const b = screen.getByRole('button', { name: 'Save' });
    expect(b).toHaveClass('btn', 'btn-primary');
    expect(screen.getByRole('button', { name: 'Del' })).toHaveClass('btn-danger', 'btn-sm');
    await userEvent.click(b);
    expect(onClick).toHaveBeenCalledOnce();
  });
  it('disables while loading', () => {
    render(<Button loading>Go</Button>);
    expect(screen.getByRole('button')).toBeDisabled();
  });
  it('icon button needs an accessible label', () => {
    render(<IconButton label="Close">x</IconButton>);
    expect(screen.getByRole('button', { name: 'Close' })).toHaveClass('icon-btn');
  });
});

describe('Form controls', () => {
  it('wires label, help and error', () => {
    render(<Field label="Name" required error="Required">{(id, d) => <Input id={id} aria-describedby={d} invalid />}</Field>);
    const input = screen.getByLabelText(/Name/);
    expect(input).toHaveAttribute('aria-invalid', 'true');
    expect(input).toHaveAccessibleDescription('Required');
  });
  it('renders textarea, select, checkbox and switch', async () => {
    render(<><Textarea aria-label="t" /><Select aria-label="s" options={[{ value: 'a', label: 'A' }]} /><Checkbox label="c" /><Switch label="w" /></>);
    expect(screen.getByLabelText('t').tagName).toBe('TEXTAREA');
    expect(screen.getByRole('option', { name: 'A' })).toBeInTheDocument();
    await userEvent.click(screen.getByRole('switch', { name: 'w' }));
    expect(screen.getByRole('switch')).toBeChecked();
    expect(screen.getByRole('checkbox', { name: 'c' })).not.toBeChecked();
  });
  it('radio cards mark the selection', async () => {
    function T() { const [v, setV] = useState('a'); return <RadioCards name="p" label="Plan" value={v} onChange={setV} options={[{ value: 'a', title: 'A' }, { value: 'b', title: 'B' }]} />; }
    render(<T />);
    await userEvent.click(screen.getByText('B'));
    expect(screen.getByRole('radio', { name: 'B' })).toBeChecked();
    expect(screen.getByText('B').closest('label')).toHaveClass('on');
  });
  it('combobox filters and selects', async () => {
    const onChange = vi.fn();
    render(<Combobox options={[{ value: '1', label: 'Riyadh' }, { value: '2', label: 'Jeddah' }]} value={null} onChange={onChange} placeholder="Pick" searchPlaceholder="Find" emptyText="None" />);
    await userEvent.click(screen.getByRole('combobox'));
    await userEvent.click(await screen.findByText('Jeddah'));
    expect(onChange).toHaveBeenCalledWith('2');
  });
});

describe('Chips', () => {
  it('has every tone', () => {
    render(<>{CHIP_TONES.map((t) => <Chip key={t} tone={t}>{t}</Chip>)}</>);
    for (const t of CHIP_TONES) expect(screen.getByText(t)).toHaveClass(`chip-${t}`);
  });
  it('maps lifecycle statuses to DESIGN.md tones with translated labels', () => {
    render(<>{(Object.keys(STATUS_TONES) as LifecycleStatus[]).map((s) => <StatusChip key={s} status={s} />)}<OverdueFlag /></>);
    expect(screen.getByText('Published')).toHaveClass('chip-green');
    expect(screen.getByText('In Review')).toHaveClass('chip-amber');
    expect(screen.getByText('Superseded')).toHaveClass('chip-outline');
    expect(screen.getByText('Overdue')).toHaveClass('flag');
  });
  it('tag and badge', () => {
    const { container } = render(<><Tag>ISO</Tag><Badge count={120} /><Badge count={0} /></>);
    expect(screen.getByText('ISO')).toHaveClass('tag');
    expect(screen.getByText('99+')).toHaveClass('badge');
    expect(container.querySelectorAll('.badge')).toHaveLength(1);
  });
});

describe('Cards and data viz', () => {
  it('card, KPI tile with trend and sparkline, callout', () => {
    const { container } = render(<><Card><CardHeader title="Title" subtitle="Sub" /><CardBody>Body</CardBody></Card><KpiTile label="Rate" value="92%" trend={{ dir: 'up', text: '+3' }} spark={[1, 3, 2, 5]} /><Callout>Note</Callout></>);
    expect(screen.getByRole('heading', { name: 'Title' })).toHaveClass('card-title');
    expect(screen.getByText('92%')).toHaveClass('kpi-v');
    expect(container.querySelector('.trend.up')).toBeInTheDocument();
    expect(container.querySelector('svg.spark polyline')).toBeInTheDocument();
    expect(screen.getByText('Note').closest('.callout')).toBeInTheDocument();
  });
  it('a trend where up is bad news is coloured by its meaning, the arrow still follows the direction', () => {
    const { container } = render(<KpiTile label="Overdue" value="41" trend={{ dir: 'up', text: '+41', tone: 'bad' }} />);
    const chip = container.querySelector('.trend')!;
    expect(chip).toHaveClass('down');
    expect(chip).not.toHaveClass('up');
    expect(chip.querySelector('svg.lucide-trending-up')).toBeInTheDocument();
  });
  it('sparkline needs two points', () => {
    const { container } = render(<Sparkline data={[1]} />);
    expect(container).toBeEmptyDOMElement();
  });
  it('progress, stacked bar and ring expose values', () => {
    render(<><ProgressBar value={140} label="Done" /><StackedBar label="Mix" segments={[{ value: 2, tone: 'success', label: 'ok' }, { value: 1, tone: 'danger', label: 'bad' }]} /><Ring value={72} label="Score" /></>);
    expect(screen.getByRole('progressbar', { name: 'Done' })).toHaveAttribute('aria-valuenow', '100');
    expect(screen.getByRole('img', { name: /Mix: ok 2, bad 1/ })).toBeInTheDocument();
    expect(screen.getByRole('img', { name: 'Score: 72%' })).toBeInTheDocument();
  });
  it('heatmap and risk matrix render cells', () => {
    render(<><Heatmap label="Cov" rows={['A', 'B']} cols={['X', 'Y']} values={[[95, 40], [70, 0]]} /><RiskMatrix likelihoodLabel="L" impactLabel="I" counts={[[0, 0, 0, 0, 3], [0, 0, 0, 0, 0], [0, 0, 1, 0, 0], [0, 0, 0, 0, 0], [2, 0, 0, 0, 0]]} /></>);
    expect(within(screen.getByRole('table', { name: 'Cov' })).getAllByRole('cell')).toHaveLength(4);
    expect(within(screen.getByRole('table', { name: 'L × I' })).getAllByRole('cell')).toHaveLength(25);
  });
});

describe('Avatar', () => {
  it('builds initials and stacks', () => {
    expect(initials('Dr. Faisal Al-Shehri')).toBe('FS');
    render(<><Avatar name="Sara Al-Qahtani" /><AvatarStack people={[1, 2, 3, 4, 5, 6].map((i) => ({ id: `u${i}`, name: `User ${i}` }))} /></>);
    expect(screen.getByRole('img', { name: 'Sara Al-Qahtani' })).toHaveTextContent('SQ');
    expect(screen.getByText('+2')).toBeInTheDocument();
  });
});

describe('Tabs', () => {
  const items = [{ id: 'a', label: 'One' }, { id: 'b', label: 'Two', count: 3 }];
  it('underline tabs: click and arrow keys (mirrored in RTL)', async () => {
    function T() { const [v, setV] = useState('a'); return <Tabs label="Sections" items={items} value={v} onChange={setV} />; }
    render(<T />);
    await userEvent.click(screen.getByRole('tab', { name: /Two/ }));
    expect(screen.getByRole('tab', { name: /Two/ })).toHaveAttribute('aria-selected', 'true');
    document.documentElement.dir = 'rtl';
    await userEvent.keyboard('{ArrowLeft}');
    expect(screen.getByRole('tab', { name: 'One' })).toHaveAttribute('aria-selected', 'true');
    document.documentElement.dir = 'ltr';
  });
  it('pill tabs', async () => {
    const onChange = vi.fn();
    render(<PillTabs label="Filter" items={items} value="a" onChange={onChange} />);
    expect(screen.getByRole('radio', { name: 'One' })).toHaveClass('on');
    await userEvent.click(screen.getByRole('radio', { name: /Two/ }));
    expect(onChange).toHaveBeenCalledWith('b');
  });
});

describe('Overlays', () => {
  it('modal opens, has a title and closes on Esc', async () => {
    function T() { const [o, setO] = useState(false); return <><button onClick={() => setO(true)}>open</button><Modal open={o} onOpenChange={setO} title="Hello" closeLabel="Close">Body</Modal></>; }
    render(<T />);
    await userEvent.click(screen.getByText('open'));
    expect(screen.getByRole('dialog', { name: 'Hello' })).toBeInTheDocument();
    await userEvent.keyboard('{Escape}');
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(screen.getByText('open')).toHaveFocus();
  });
  it('drawer renders at the inline end', () => {
    render(<Drawer open onOpenChange={() => {}} title="Side" closeLabel="Close">x</Drawer>);
    expect(screen.getByRole('dialog', { name: 'Side' })).toHaveClass('drawer');
  });
  it('dropdown menu items are keyboard reachable', async () => {
    const onSelect = vi.fn();
    render(<DropdownMenu trigger={<button>menu</button>} sections={[{ label: 'Group', items: [{ id: 'p', label: 'Profile', onSelect }] }]} />);
    await userEvent.click(screen.getByText('menu'));
    await userEvent.click(await screen.findByRole('menuitem', { name: 'Profile' }));
    expect(onSelect).toHaveBeenCalled();
  });
  it('tooltip wraps a trigger', () => {
    render(<Tooltip content="Tip"><button>t</button></Tooltip>);
    expect(screen.getByRole('button', { name: 't' })).toBeInTheDocument();
  });
});

describe('Flow', () => {
  it('stepper marks current and done', () => {
    render(<Stepper label="Wizard" steps={['A', 'B', 'C']} current={1} />);
    expect(screen.getByText('B').closest('.step')).toHaveAttribute('aria-current', 'step');
    expect(screen.getByText('A').closest('.step')).toHaveClass('done');
  });
  it('tracker and timeline', () => {
    const { container } = render(<><Tracker steps={[{ title: 'S', state: 'done' }, { title: 'L', state: 'cur' }, { title: 'F', state: 'rej' }]} /><Timeline items={[{ icon: 'i', title: 'Published' }]} /></>);
    expect(container.querySelectorAll('.tr-step')).toHaveLength(3);
    expect(container.querySelector('.tr-step.rej')).toBeInTheDocument();
    expect(screen.getByText('Published')).toBeInTheDocument();
  });
});

describe('ScreenState', () => {
  it.each(['empty', 'forbidden', 'notFound', 'success'] as const)('%s renders title and art', (kind) => {
    const { container } = render(<ScreenState kind={kind} />);
    expect(container.querySelector('svg.art')).toHaveAttribute('viewBox', '0 0 120 96');
    expect(container.querySelector('.st-t')?.textContent).toBeTruthy();
  });
  it('loading shows a skeleton', () => {
    render(<ScreenState kind="loading" />);
    expect(screen.getByRole('status')).toBeInTheDocument();
    expect(screen.getByTestId('table-skeleton')).toBeInTheDocument();
  });
  it('error shows retry and a copyable trace id', async () => {
    const onRetry = vi.fn();
    render(<ScreenState kind="error" onRetry={onRetry} traceId="abc123" />);
    expect(screen.getByRole('alert')).toHaveTextContent('abc123');
    await userEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(onRetry).toHaveBeenCalled();
    expect(screen.getByRole('button', { name: /Copy trace ID/ })).toBeInTheDocument();
  });
  it('forbidden offers the home pill', () => {
    render(<ScreenState kind="forbidden" homeHref="/tasks" />);
    expect(screen.getByRole('link', { name: /Go to my home page/ })).toHaveAttribute('href', '/tasks');
  });
});

describe('Misc', () => {
  it('diff, AI label and citation (LTR id)', () => {
    const { container } = render(<><DiffInline removed="30" added="14" /><AiLabel>AI</AiLabel><CitationChip code="POL-IT-0001" version="3.0" clause="4.2" /></>);
    expect(container.querySelector('del.diff-del')).toHaveTextContent('30');
    expect(container.querySelector('ins.diff-ins')).toHaveTextContent('14');
    expect(screen.getByText('AI')).toHaveClass('ai-label');
    expect(screen.getByText('POL-IT-0001 · v3.0 · §4.2')).toHaveClass('ltr');
  });
});

describe('CommandPalette', () => {
  it('filters pages and searches on Enter', async () => {
    const onSearch = vi.fn(), go = vi.fn();
    render(<CommandPalette open onOpenChange={() => {}} items={[{ id: 'library', label: 'Policy Library', onSelect: go }]} groupLabel="Pages" placeholder="Type" emptyText="None" searchLabel={(q) => `Search ${q}`} onSearch={onSearch} />);
    await userEvent.type(screen.getByPlaceholderText('Type'), 'leave');
    await userEvent.keyboard('{Enter}');
    expect(onSearch).toHaveBeenCalledWith('leave');
  });
});

describe('DataTable', () => {
  interface Row { id: string; title: string; n: number }
  const data: Row[] = Array.from({ length: 25 }, (_, i) => ({ id: `r${i}`, title: `Doc ${String(i).padStart(2, '0')}`, n: i }));
  const columns: ColumnDef<Row, unknown>[] = [{ accessorKey: 'title', header: 'Title' }, { accessorKey: 'n', header: 'N' }];
  const labels = { search: 'Search', filters: 'Filters', columns: 'Columns', previous: 'Prev', next: 'Next', showing: (n: number) => `Showing ${n}`, actions: 'Actions' };
  it('paginates, sorts and filters', async () => {
    render(<DataTable data={data} columns={columns} labels={labels} caption="Docs" pageSize={10} />);
    expect(screen.getAllByRole('row')).toHaveLength(11);
    await userEvent.click(screen.getByRole('button', { name: 'Next' }));
    expect(screen.getByText('Doc 10')).toBeInTheDocument();
    await userEvent.type(screen.getByRole('textbox', { name: 'Search' }), 'Doc 2');
    expect(screen.getByText('Showing 5')).toBeInTheDocument(); // Doc 20–24
    await userEvent.click(screen.getByRole('button', { name: 'Title' }));
    expect(screen.getByRole('columnheader', { name: /Title/ })).toHaveAttribute('aria-sort', 'ascending');
  });
  it('renders row actions', () => {
    render(<DataTable data={data.slice(0, 2)} columns={columns} labels={labels} caption="Docs" rowActions={(r) => <button>{`edit ${r.id}`}</button>} />);
    expect(screen.getByRole('button', { name: 'edit r1' })).toBeInTheDocument();
  });
  it('hands search to the server and shows the empty state', async () => {
    const onChange = vi.fn();
    const { rerender } = render(<DataTable data={data} columns={columns} labels={labels} caption="Docs" pageSize={30} search={{ value: '', onChange }} empty="Nothing found" />);
    await userEvent.type(screen.getByRole('textbox', { name: 'Search' }), 'x');
    expect(onChange).toHaveBeenCalledWith('x');
    expect(screen.getAllByRole('row')).toHaveLength(26); // not filtered locally
    rerender(<DataTable data={[]} columns={columns} labels={labels} caption="Docs" search={{ value: 'x', onChange }} empty="Nothing found" />);
    expect(screen.getByText('Nothing found')).toBeInTheDocument();
  });
});

describe('pageWindow', () => {
  it('keeps first, last and the neighbours of the current page, with gaps', () => {
    expect(pageWindow(0, 1)).toEqual([0]);
    expect(pageWindow(0, 3)).toEqual([0, 1, 2]);
    expect(pageWindow(0, 10)).toEqual([0, 1, -1, 9]);
    expect(pageWindow(5, 10)).toEqual([0, -1, 4, 5, 6, -1, 9]);
    expect(pageWindow(9, 10)).toEqual([0, -1, 8, 9]);
  });
});

describe('Toast undo (FS-M09-3)', () => {
  it('runs the undo action even after the dialog that started it was unmounted while open', async () => {
    // jsdom has no pointer capture (sonner uses it on pointerdown).
    Element.prototype.setPointerCapture ??= () => {};
    Element.prototype.releasePointerCapture ??= () => {};
    Element.prototype.hasPointerCapture ??= () => false;
    const onUndo = vi.fn();
    const { rerender } = render(<><Toaster dir="ltr" /><Modal open onOpenChange={() => {}} title="Retire" closeLabel="Close">body</Modal></>);
    // The page behind the modal re-renders into another state (e.g. an error screen) and the dialog disappears without closing.
    rerender(<><Toaster dir="ltr" /></>);
    toast.info('Document retired. You can undo for 10 minutes', { duration: 9000, undo: { label: 'Undo', onUndo } });
    const button = await screen.findByRole('button', { name: 'Undo' });
    expect(getComputedStyle(document.body).pointerEvents).not.toBe('none');
    await userEvent.click(button);
    expect(onUndo).toHaveBeenCalledOnce();
  });
});

describe('themedOption (FS-M17-8)', () => {
  const th = { dark: false, rtl: false, text: '#000', muted: '#666', grid: '#eee', surface: '#fff', font: 'Figtree' };
  it('adds no legend unless the chart asks for one', () => {
    expect(themedOption(th, { series: [] })).not.toHaveProperty('legend');
  });
  it('styles a legend the chart asks for', () => {
    const o = themedOption(th, { legend: { bottom: 0 } }) as { legend: { bottom: number; icon: string } };
    expect(o.legend.bottom).toBe(0);
    expect(o.legend.icon).toBe('circle');
  });
});
