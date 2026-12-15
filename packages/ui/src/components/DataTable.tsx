import { useMemo, useRef, useState, type ReactNode } from 'react';
import {
  flexRender, getCoreRowModel, getFilteredRowModel, getPaginationRowModel, getSortedRowModel, useReactTable,
  type ColumnDef, type SortingState, type VisibilityState,
} from '@tanstack/react-table';
import { useVirtualizer } from '@tanstack/react-virtual';
import { ArrowDown, ArrowUp, ChevronLeft, ChevronRight, Columns3, Filter, Search } from 'lucide-react';
import { cn } from '../cn';
import { DropdownMenu } from './Overlay';
import { Button, IconButton } from './Button';

export interface DataTableLabels {
  search: string; filters: string; columns: string; previous: string; next: string; showing: (n: number) => string; actions: string;
}

export interface DataTableProps<T> {
  data: readonly T[];
  columns: ColumnDef<T, unknown>[];
  labels: DataTableLabels;
  caption: string;
  getRowId?: (row: T) => string;
  rowActions?: (row: T) => ReactNode;
  toolbar?: ReactNode;
  filtersPanel?: ReactNode;
  pageSize?: number;
  /** Virtualised mode for long lists: no pagination, fixed row height. */
  virtual?: { height: number; rowHeight?: number };
  footer?: ReactNode;
  /** Server-side search: the box shows `value` and reports changes; rows are not filtered locally (the caller refetches). */
  search?: { value: string; onChange: (value: string) => void };
  /** Shown in the table body when there are no rows to show. */
  empty?: ReactNode;
}

/** TanStack table in the mockup's `.tbl` style: toolbar, sort, filters panel, column visibility, pager, row actions, sticky header. */
export function DataTable<T>({ data, columns, labels, caption, getRowId, rowActions, toolbar, filtersPanel, pageSize = 10, virtual, footer, search, empty }: DataTableProps<T>) {
  const [sorting, setSorting] = useState<SortingState>([]);
  const [globalFilter, setGlobalFilter] = useState('');
  const [visibility, setVisibility] = useState<VisibilityState>({});
  const [showFilters, setShowFilters] = useState(false);
  const cols = useMemo(() => (rowActions ? [...columns, { id: '_actions', header: () => <span className="sr-only">{labels.actions}</span>, cell: ({ row }) => <div className="actions">{rowActions(row.original)}</div>, enableSorting: false, enableHiding: false } as ColumnDef<T, unknown>] : columns), [columns, rowActions, labels.actions]);
  const table = useReactTable({
    data: data as T[], columns: cols, getRowId,
    state: { sorting, globalFilter: search ? '' : globalFilter, columnVisibility: visibility },
    onSortingChange: setSorting, onGlobalFilterChange: setGlobalFilter, onColumnVisibilityChange: setVisibility,
    getCoreRowModel: getCoreRowModel(), getSortedRowModel: getSortedRowModel(), getFilteredRowModel: getFilteredRowModel(),
    ...(virtual ? {} : { getPaginationRowModel: getPaginationRowModel(), initialState: { pagination: { pageSize } } }),
  });
  const scrollRef = useRef<HTMLDivElement>(null);
  const rows = table.getRowModel().rows;
  const virtualizer = useVirtualizer({ count: virtual ? rows.length : 0, getScrollElement: () => scrollRef.current, estimateSize: () => virtual?.rowHeight ?? 45, overscan: 8 });
  const items = virtual ? virtualizer.getVirtualItems() : [];
  const padTop = items[0]?.start ?? 0;
  const padBottom = virtual ? virtualizer.getTotalSize() - (items.at(-1)?.end ?? 0) : 0;
  const visibleRows = virtual ? items.map((i) => rows[i.index]!) : rows;
  const colCount = table.getVisibleLeafColumns().length;

  return (
    <div>
      <div className="toolbar">
        <label className="search-box">
          <Search className="ic" aria-hidden />
          <input value={search ? search.value : globalFilter} onChange={(e) => { if (search) search.onChange(e.target.value); else setGlobalFilter(e.target.value); if (!virtual) table.setPageIndex(0); }} placeholder={labels.search} aria-label={labels.search} />
        </label>
        {toolbar}
        <div className="flex-1" />
        {filtersPanel && <Button size="sm" variant={showFilters ? 'primary' : 'secondary'} icon={<Filter />} aria-expanded={showFilters} onClick={() => setShowFilters((s) => !s)}>{labels.filters}</Button>}
        <DropdownMenu trigger={<Button size="sm" icon={<Columns3 />}>{labels.columns}</Button>}
          sections={[{ items: table.getAllLeafColumns().filter((c) => c.getCanHide()).map((c) => ({ id: c.id, label: String(c.columnDef.meta && (c.columnDef.meta as { label?: string }).label || c.id), checked: c.getIsVisible(), onSelect: () => c.toggleVisibility() })) }]} />
      </div>
      {showFilters && filtersPanel && <div className="filter-panel">{filtersPanel}</div>}
      <div ref={scrollRef} className="tbl-wrap" style={virtual ? { maxHeight: virtual.height, overflowY: 'auto' } : undefined}>
        <table className="tbl">
          <caption className="sr-only">{caption}</caption>
          <thead>
            {table.getHeaderGroups().map((hg) => (
              <tr key={hg.id}>
                {hg.headers.map((h) => {
                  const sorted = h.column.getIsSorted();
                  return (
                    <th key={h.id} aria-sort={sorted === 'asc' ? 'ascending' : sorted === 'desc' ? 'descending' : undefined} style={{ zIndex: 1 }}>
                      {h.column.getCanSort() ? (
                        <button type="button" className="inline-flex items-center gap-1" onClick={h.column.getToggleSortingHandler()}>
                          {flexRender(h.column.columnDef.header, h.getContext())}
                          {sorted === 'asc' ? <ArrowUp className="ic !w-3 !h-3" aria-hidden /> : sorted === 'desc' ? <ArrowDown className="ic !w-3 !h-3" aria-hidden /> : null}
                        </button>
                      ) : flexRender(h.column.columnDef.header, h.getContext())}
                    </th>
                  );
                })}
              </tr>
            ))}
          </thead>
          <tbody>
            {padTop > 0 && <tr aria-hidden><td colSpan={colCount} style={{ height: padTop, padding: 0 }} /></tr>}
            {visibleRows.map((r) => (
              <tr key={r.id}>{r.getVisibleCells().map((c) => <td key={c.id}>{flexRender(c.column.columnDef.cell, c.getContext())}</td>)}</tr>
            ))}
            {visibleRows.length === 0 && empty && <tr><td colSpan={colCount} className="text-center muted py-8" data-testid="table-empty">{empty}</td></tr>}
            {padBottom > 0 && <tr aria-hidden><td colSpan={colCount} style={{ height: padBottom, padding: 0 }} /></tr>}
          </tbody>
        </table>
      </div>
      <div className="tbl-foot">
        <span>{labels.showing(table.getFilteredRowModel().rows.length)}</span>
        {footer}
        {!virtual && table.getPageCount() > 1 && (
          <div className="pager">
            <IconButton label={labels.previous} onClick={() => table.previousPage()} disabled={!table.getCanPreviousPage()}><ChevronLeft className="flip-rtl" /></IconButton>
            {pageWindow(table.getState().pagination.pageIndex, table.getPageCount()).map((i, k) => i < 0 ? (
              <span key={`gap-${k}`} className="pager-gap" aria-hidden>…</span>
            ) : (
              <button key={i} type="button" className={cn(table.getState().pagination.pageIndex === i && 'on')} aria-current={table.getState().pagination.pageIndex === i ? 'page' : undefined} onClick={() => table.setPageIndex(i)}>{i + 1}</button>
            ))}
            <IconButton label={labels.next} onClick={() => table.nextPage()} disabled={!table.getCanNextPage()}><ChevronRight className="flip-rtl" /></IconButton>
          </div>
        )}
      </div>
    </div>
  );
}

export type { ColumnDef };

/** Page indexes to show: first, last and the current page ±1; -1 marks a gap. */
export function pageWindow(current: number, count: number): number[] {
  const keep = new Set([0, count - 1, current - 1, current, current + 1].filter((i) => i >= 0 && i < count));
  const out: number[] = [];
  [...keep].sort((a, b) => a - b).forEach((i, k, arr) => { if (k > 0 && i - arr[k - 1]! > 1) out.push(-1); out.push(i); });
  return out;
}
