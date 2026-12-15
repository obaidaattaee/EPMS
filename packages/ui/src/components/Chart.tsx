import { useEffect, useRef, useState } from 'react';
import * as echarts from 'echarts/core';
import { BarChart, GaugeChart, HeatmapChart, LineChart, PieChart, RadarChart, ScatterChart } from 'echarts/charts';
import { GridComponent, LegendComponent, MarkLineComponent, RadarComponent, TitleComponent, TooltipComponent, VisualMapComponent } from 'echarts/components';
import { SVGRenderer } from 'echarts/renderers';
import type { EChartsCoreOption } from 'echarts/core';

echarts.use([LineChart, BarChart, PieChart, GaugeChart, HeatmapChart, RadarChart, ScatterChart, GridComponent, RadarComponent, TitleComponent, TooltipComponent, LegendComponent, VisualMapComponent, MarkLineComponent, SVGRenderer]);

/** Fixed chart palette (DESIGN.md "Chart palette"). */
export const CHART_PALETTE = ['#00684A', '#016BF8', '#00A35C', '#7B3FF2', '#FA6E39', '#F06BB8', '#A8B3BC', '#3D4F9F'] as const;
const DARK_PALETTE = ['#00ED64', '#0498EC', '#71F6BA', '#B45AF2', '#FA6E39', '#F06BB8', '#A8B3BC', '#8A9BE0'] as const;

export interface ChartTheme { dark: boolean; rtl: boolean; text: string; muted: string; grid: string; surface: string; font: string }

const readTheme = (): ChartTheme => {
  const root = document.documentElement, css = getComputedStyle(root);
  const v = (n: string, f: string) => css.getPropertyValue(n).trim() || f;
  return {
    dark: root.classList.contains('dark'), rtl: root.dir === 'rtl',
    text: v('--text', '#001E2B'), muted: v('--muted', '#5C6C7A'), surface: v('--surface', '#fff'),
    grid: root.classList.contains('dark') ? 'rgba(232,237,235,.08)' : 'rgba(0,30,43,.06)',
    font: root.lang === 'ar' ? 'Almarai, Figtree, sans-serif' : 'Figtree, Almarai, sans-serif',
  };
};

/** Re-renders when <html> class (theme), dir or lang changes, so charts re-theme without reload. */
export function useChartTheme(): ChartTheme {
  const [theme, setTheme] = useState(readTheme);
  useEffect(() => {
    const mo = new MutationObserver(() => setTheme(readTheme()));
    mo.observe(document.documentElement, { attributes: true, attributeFilter: ['class', 'dir', 'lang'] });
    return () => mo.disconnect();
  }, []);
  return theme;
}

export function baseOption(t: ChartTheme): EChartsCoreOption {
  return {
    color: [...(t.dark ? DARK_PALETTE : CHART_PALETTE)],
    textStyle: { fontFamily: t.font, color: t.muted },
    tooltip: { backgroundColor: '#001E2B', borderColor: '#1C2D38', textStyle: { color: '#fff', fontFamily: t.font }, confine: true },
    legend: { textStyle: { color: t.muted }, icon: 'circle', itemWidth: 8, itemHeight: 8 },
  };
}

/**
 * The chart's option on the theme. The theme only styles a legend the chart asks for: ECharts draws a legend component whenever the option
 * has one, and a default legend on top overlaps donuts and plots that show their own legend in the card (FS-M17-8).
 */
export function themedOption(t: ChartTheme, option: EChartsCoreOption): EChartsCoreOption {
  const { legend, ...base } = baseOption(t) as EChartsCoreOption & { legend: object };
  const own = option.legend;
  if (!own) return { ...base, ...option };
  return { ...base, ...option, legend: Array.isArray(own) ? own.map((l) => ({ ...legend, ...l })) : { ...legend, ...(own as object) } };
}

export interface ChartProps { option: (t: ChartTheme) => EChartsCoreOption; height?: number; label: string; /** Drill-down: called with the clicked item's name, series and data. */ onItemClick?: (p: { name: string; seriesName?: string; data: unknown; dataIndex: number }) => void }

/** ECharts (SVG renderer) themed from DESIGN.md tokens. Category axes run end-to-start in RTL. */
export function Chart({ option, height = 240, label, onItemClick }: ChartProps) {
  const el = useRef<HTMLDivElement>(null);
  const theme = useChartTheme();
  useEffect(() => {
    if (!el.current) return;
    const chart = echarts.init(el.current, undefined, { renderer: 'svg' });
    chart.setOption(themedOption(theme, option(theme)));
    if (onItemClick) chart.on('click', (p) => onItemClick({ name: String(p.name ?? ''), seriesName: p.seriesName, data: p.data, dataIndex: p.dataIndex }));
    const ro = new ResizeObserver(() => chart.resize());
    ro.observe(el.current);
    return () => { ro.disconnect(); chart.dispose(); };
  }, [theme, option, onItemClick]);
  return <div ref={el} className="chart-box" style={{ height }} role="img" aria-label={label} />;
}

export { echarts };
