// EPMS mockup — core helpers, Alpine store, directives, chart theming, UI snippets
(function () {
  const M = window.MOCK;
  const TODAY = new Date(M.TODAY + 'T09:00:00');
  const ROLES = ['employee', 'manager', 'author', 'approver', 'policy_admin', 'compliance', 'auditor', 'investigator', 'tenant_admin', 'external'];
  window.ROLES = ROLES;

  const ls = {
    get(k, d) { try { return localStorage.getItem(k) || d; } catch (e) { return d; } },
    set(k, v) { try { localStorage.setItem(k, v); } catch (e) { /* ignore */ } }
  };
  window.ls = ls;

  const params = new URLSearchParams(location.search);
  window.qs = (k) => params.get(k);

  // ---------- language ----------
  const curLang = () => (window.Alpine && Alpine.store('app')) ? Alpine.store('app').lang : (document.documentElement.lang || 'en');
  window.t = function (key, vars) {
    const lang = curLang();
    let s = (I18N[lang] || {})[key];
    if (s == null) s = I18N.en[key];
    if (s == null) return key;
    if (vars) for (const k in vars) s = s.split('{' + k + '}').join(vars[k]);
    return s;
  };
  window.L = function (o, f) {
    if (!o) return '';
    const lang = curLang();
    if (f) return o[f + '_' + lang] != null ? o[f + '_' + lang] : (o[f + '_en'] != null ? o[f + '_en'] : '');
    return o[lang] != null ? o[lang] : (o.en || '');
  };
  window.isAr = () => curLang() === 'ar';

  // ---------- lookups ----------
  window.M = M;
  window.user = (id) => M.users.find(u => u.id === id) || null;
  window.uname = (id) => L(user(id), 'name');
  window.utitle = (id) => L(user(id), 'title');
  window.doc = (id) => M.documents.find(d => d.id === id) || null;
  window.dtitle = (id) => L(doc(id), 'title');
  window.unit = (id) => L(M.orgUnits.find(u => u.id === id));
  window.cat = (id) => M.categories.find(c => c.id === id) || {};
  window.fw = (id) => M.frameworks.find(f => f.id === id) || null;
  window.me = () => {
    const role = Alpine.store('app').role;
    if (role === 'operator') return { id: 'op', name_en: 'Platform Ops', name_ar: 'فريق التشغيل', title_en: 'Vendor operations', title_ar: 'عمليات المزوّد', initials: 'OP', color: '#00A35C', email: 'ops@epms.example' };
    const p = M.personas.find(p => p.role === role) || M.personas[0];
    return user(p.user);
  };

  // ---------- formatting ----------
  const loc = () => curLang() === 'ar' ? 'ar-SA-u-ca-gregory-nu-latn' : 'en-GB';
  window.fmtDate = (iso, style) => {
    if (!iso || iso === 'rolling') return iso === 'rolling' ? (isAr() ? 'مستمر' : 'Rolling') : '—';
    const d = new Date(iso.length <= 10 ? iso + 'T09:00:00' : iso);
    const o = style === 'long' ? { weekday: 'long', day: 'numeric', month: 'long', year: 'numeric' }
      : style === 'time' ? { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' }
        : style === 'short' ? { day: 'numeric', month: 'short' }
          : { day: 'numeric', month: 'short', year: 'numeric' };
    return new Intl.DateTimeFormat(loc(), o).format(d);
  };
  window.hijri = (iso) => {
    const d = iso ? new Date(iso + 'T09:00:00') : TODAY;
    try {
      return new Intl.DateTimeFormat(isAr() ? 'ar-SA-u-ca-islamic-umalqura-nu-latn' : 'en-u-ca-islamic-umalqura', { day: 'numeric', month: 'long', year: 'numeric' }).format(d);
    } catch (e) { return ''; }
  };
  window.num = (n, dec) => new Intl.NumberFormat(isAr() ? 'ar-SA-u-nu-latn' : 'en-US', { maximumFractionDigits: dec == null ? 0 : dec, minimumFractionDigits: dec || 0 }).format(n);
  window.days = (iso) => Math.round((new Date(iso + 'T09:00:00') - TODAY) / 864e5);
  window.dueLabel = (iso) => {
    if (!iso || iso === 'rolling') return fmtDate(iso);
    const d = days(iso);
    return d < 0 ? t('w.overdueBy', { n: -d }) : d === 0 ? t('w.dueToday') : t('w.dueIn', { n: d });
  };
  window.dueTone = (iso) => { const d = days(iso); return d < 0 ? 'c-danger' : d <= 3 ? 'c-warning' : 'muted'; };
  window.ago = (mins) => mins < 1 ? t('t.now') : mins < 60 ? t('t.mins', { n: mins }) : mins < 1440 ? t('t.hours', { n: Math.round(mins / 60) }) : t('t.days', { n: Math.round(mins / 1440) });
  window.monthLabels = (n) => { const arr = isAr() ? M.months_ar : M.months_en; return n ? arr.slice(12 - n) : arr.slice(); };

  // ---------- tones ----------
  const ST = {
    draft: 'chip-grey', in_review: 'chip-amber', approved: 'chip-sky', published: 'chip-green', under_revision: 'chip-violet',
    retired: 'chip-slate', archived: 'chip-dark', superseded: 'chip-outline', assigned: 'chip-grey', in_progress: 'chip-amber',
    completed: 'chip-green', declined: 'chip-red', overdue: 'chip-red', cancelled: 'chip-outline', pending: 'chip-amber',
    rejected: 'chip-red', expired: 'chip-red', closed: 'chip-slate', revoked: 'chip-dark', new: 'chip-sky', triage: 'chip-amber',
    investigating: 'chip-violet', closed_sub: 'chip-green', closed_unsub: 'chip-slate', active: 'chip-green', suspended: 'chip-red',
    invited: 'chip-amber', trial: 'chip-sky', current: 'chip-green', outdated: 'chip-amber', missing: 'chip-grey',
    scheduled: 'chip-sky', running: 'chip-amber', failed: 'chip-red', success: 'chip-green'
  };
  window.stc = (s) => ST[s] || 'chip-grey';
  window.clsc = (c) => ({ public: 'chip-teal', internal: 'chip-navy', confidential: 'chip-amber', restricted: 'chip-red' })[c] || 'chip-grey';
  window.riskLevel = (l, i) => { const s = l * i; return s >= 17 ? 'critical' : s >= 10 ? 'high' : s >= 5 ? 'medium' : 'low'; };
  window.riskc = (lvl) => ({ low: 'chip-green', medium: 'chip-amber', high: 'chip-red', critical: 'chip-dark' })[lvl];
  window.riskColor = (s) => s >= 17 ? '#970606' : s >= 10 ? '#DB3030' : s >= 5 ? '#E9A100' : '#00A35C';
  window.pctTone = (p) => p >= 85 ? 'bg-success' : p >= 70 ? 'bg-warning' : 'bg-danger';
  window.pctColor = (p) => p >= 85 ? '#00A35C' : p >= 70 ? '#E9A100' : '#DB3030';
  window.PAL = ['#00684A', '#016BF8', '#00A35C', '#7B3FF2', '#FA6E39', '#F06BB8', '#A8B3BC', '#3D4F9F'];
  window.SEM = { success: '#00A35C', warning: '#E9A100', danger: '#DB3030', info: '#016BF8', violet: '#7B3FF2', slate: '#A8B3BC', navy: '#00684A', teal: '#00869B', gold: '#00A35C' };

  // ---------- markup helpers ----------
  const ICON_ALIASES = { 'upload-cloud': 'cloud-upload', 'file-bar-chart': 'file-chart-column', 'pie-chart': 'chart-pie', 'bar-chart-3': 'chart-column', 'line-chart': 'chart-line', 'grid-3x3': 'grid-3x3' };
  const pascal = (n) => n.split('-').map(s => s.charAt(0).toUpperCase() + s.slice(1)).join('');
  window.icon = function (name, cls) {
    if (!name || !window.lucide) return '';
    let node = lucide.icons[pascal(name)];
    if (!node && ICON_ALIASES[name]) node = lucide.icons[pascal(ICON_ALIASES[name])];
    if (!node) node = lucide.icons.Circle;
    const el = lucide.createElement(node);
    el.setAttribute('aria-hidden', 'true');
    if (cls) el.setAttribute('class', cls);
    return el.outerHTML;
  };
  window.avatar = (id, size) => {
    const u = id === 'me' ? me() : user(id);
    if (!u) return '';
    return `<span class="avatar ${size || ''}" style="background:${u.color}" title="${L(u, 'name')}">${u.initials}</span>`;
  };
  window.ring = (pct, o) => {
    o = o || {};
    const size = o.size || 120, sw = o.stroke || 10, r = (size - sw) / 2, c = 2 * Math.PI * r;
    const color = o.color || 'var(--brand)', track = o.track || 'var(--surface-3)';
    const off = c * (1 - Math.max(0, Math.min(100, pct)) / 100);
    const fs = o.fs || Math.round(size / 4.6);
    return `<div class="ring-wrap" style="width:${size}px;height:${size}px">
      <svg width="${size}" height="${size}" viewBox="0 0 ${size} ${size}" style="transform:rotate(-90deg)">
        <circle cx="${size / 2}" cy="${size / 2}" r="${r}" fill="none" stroke="${track}" stroke-width="${sw}"/>
        <circle cx="${size / 2}" cy="${size / 2}" r="${r}" fill="none" stroke="${color}" stroke-width="${sw}" stroke-linecap="round" stroke-dasharray="${c}" stroke-dashoffset="${off}" style="transition:stroke-dashoffset 1s ease"/>
      </svg>
      <div class="ring-c"><div><div style="font-size:${fs}px;font-weight:750;${o.light ? 'color:#fff' : ''}">${o.label != null ? o.label : Math.round(pct) + '%'}</div>${o.sub ? `<div style="font-size:${Math.max(10, Math.round(fs / 2.6))}px;${o.light ? 'color:#A8B3BC' : 'color:var(--muted)'};margin-top:2px">${o.sub}</div>` : ''}</div></div>
    </div>`;
  };
  window.hashKey = (s) => s.slice(0, 6) + '…' + s.slice(-4);

  // ---------- states / UI snippets (rendered with x-html; Alpine initializes inside) ----------
  const ART = {
    empty: `<svg class="art" viewBox="0 0 120 96" fill="none"><rect x="22" y="14" width="56" height="70" rx="8" fill="var(--surface-3)"/><rect x="34" y="8" width="56" height="70" rx="8" fill="var(--surface)" stroke="var(--border-strong)"/><rect x="44" y="22" width="30" height="5" rx="2.5" fill="var(--brand-soft)"/><rect x="44" y="33" width="36" height="4" rx="2" fill="var(--surface-3)"/><rect x="44" y="42" width="28" height="4" rx="2" fill="var(--surface-3)"/><circle cx="86" cy="62" r="14" fill="var(--surface)" stroke="var(--brand)" stroke-width="3"/><path d="M96 72l9 9" stroke="var(--brand)" stroke-width="4" stroke-linecap="round"/></svg>`,
    error: `<svg class="art" viewBox="0 0 120 96" fill="none"><path d="M34 70a18 18 0 0 1 2-36 24 24 0 0 1 46 6 15 15 0 0 1 4 30z" fill="var(--danger-soft)" stroke="var(--danger)" stroke-width="2.5"/><path d="M52 46l16 16M68 46L52 62" stroke="var(--danger)" stroke-width="4" stroke-linecap="round"/></svg>`,
    lock: `<svg class="art" viewBox="0 0 120 96" fill="none"><rect x="36" y="40" width="48" height="40" rx="10" fill="var(--brand-soft)" stroke="var(--brand)" stroke-width="2.5"/><path d="M46 40V30a14 14 0 0 1 28 0v10" stroke="var(--brand)" stroke-width="4" stroke-linecap="round"/><circle cx="60" cy="58" r="5" fill="var(--brand)"/><path d="M60 62v8" stroke="var(--brand)" stroke-width="4" stroke-linecap="round"/></svg>`,
    done: `<svg class="art" viewBox="0 0 120 96" fill="none"><circle cx="60" cy="48" r="32" fill="var(--success-soft)"/><circle cx="60" cy="48" r="22" fill="var(--success)"/><path d="M49 48l8 8 15-16" stroke="#fff" stroke-width="5" stroke-linecap="round" stroke-linejoin="round"/><circle cx="24" cy="24" r="4" fill="var(--gold)"/><circle cx="98" cy="20" r="3" fill="var(--info)"/><circle cx="100" cy="74" r="4" fill="var(--violet)"/></svg>`
  };
  window.ART = ART;
  window.ui = {
    empty: (titleKey, descKey, actionHtml) => `<div class="state fade-in">${ART.empty}<div class="st-t" x-text="t('${titleKey || 'state.empty.t'}')"></div><div class="st-d" x-text="t('${descKey || 'state.empty.d'}')"></div>${actionHtml || ''}</div>`,
    error: () => `<div class="state fade-in">${ART.error}<div class="st-t" x-text="t('state.error.t')"></div><div class="st-d" x-text="t('state.error.d')"></div><button class="btn btn-secondary btn-sm" onclick="location.search=location.search.replace(/[?&]state=\\w+/,'')"><span class="ic" x-icon="'rotate-cw'"></span><span x-text="t('state.retry')"></span></button></div>`,
    skel: (rows) => `<div class="p-4 flex flex-col gap-3">${Array.from({ length: rows || 6 }).map(() => `<div class="flex items-center gap-3"><div class="skel" style="width:32px;height:32px;border-radius:99px"></div><div class="flex-1 flex flex-col gap-2"><div class="skel" style="height:10px;width:${40 + Math.random() * 40}%"></div><div class="skel" style="height:8px;width:${20 + Math.random() * 30}%"></div></div><div class="skel" style="height:22px;width:70px;border-radius:99px"></div></div>`).join('')}</div>`,
    toolbar: (o) => {
      o = o || {};
      return `<div class="toolbar">
        <label class="search-box"><span class="ic" x-icon="'search'"></span><input x-model="q" :placeholder="t('${o.ph || 'w.searchList'}')" aria-label="search"></label>
        ${o.noFilter ? '' : `<button class="btn btn-secondary btn-sm" @click="showFilters=!showFilters"><span class="ic" x-icon="'sliders-horizontal'"></span><span x-text="t('w.filter')"></span><span class="chip chip-navy nodot" x-show="(typeof activeFilters==='function') && activeFilters()>0" x-text="(typeof activeFilters==='function') ? activeFilters() : ''"></span></button>`}
        <div class="relative" x-data="{vo:false}"><button class="btn btn-ghost btn-sm" @click="vo=!vo"><span class="ic" x-icon="'bookmark'"></span><span class="hidden sm:inline" x-text="t('w.views')"></span></button>
          <div class="dropdown w-60 p-1.5" style="inset-inline-end:auto;inset-inline-start:0" x-show="vo" x-transition @click.outside="vo=false" x-cloak>
            <template x-for="v in ['v.mine','v.overdue','v.month']"><button class="w-full text-start px-3 py-2 rounded-lg hover:bg-[var(--surface-3)] text-sm flex items-center gap-2" @click="vo=false"><span class="ic muted" x-icon="'bookmark'"></span><span x-text="t(v)"></span></button></template>
            <div class="divider my-1"></div><button class="w-full text-start px-3 py-2 rounded-lg hover:bg-[var(--surface-3)] text-sm flex items-center gap-2 c-brand font-semibold" @click="vo=false;toast(t('toast.saved'))"><span class="ic" x-icon="'plus'"></span><span x-text="t('v.save')"></span></button>
          </div></div>
        <div class="flex-1"></div>
        ${o.extra || ''}
        ${o.noExport ? '' : `<button class="btn btn-secondary btn-sm" @click="exportX()"><span class="ic" x-icon="'download'"></span><span class="hidden sm:inline" x-text="t('w.export')"></span></button>`}
        ${o.add ? `<button class="btn btn-primary btn-sm" @click="${o.addClick || "openModal('add')"}"><span class="ic" x-icon="'plus'"></span><span x-text="t('${o.add}')"></span></button>` : ''}
      </div>`;
    },
    pager: (expr) => `<div class="tbl-foot"><span x-text="t('w.showing',{a: ${expr}?1:0, b: Math.min(25, ${expr}), n: ${expr}})"></span>
      <div class="flex items-center gap-3"><select class="input input-sm" style="width:auto" aria-label="per page"><option>25</option><option>50</option><option>100</option></select>
      <div class="pager"><button class="on">1</button><button x-show="${expr}>25">2</button><button><span class="ic flip-rtl" x-icon="'chevron-right'"></span></button></div></div></div>`,
    kpis: (expr, cols) => `<div class="grid grid-cols-1 sm:grid-cols-2 ${cols || 'xl:grid-cols-4'} gap-4">
      <template x-for="(k,i) in ${expr || 'kpis'}" :key="i">
        <a :href="k.href || null" class="card kpi lift fade-in" :style="'animation-delay:'+(i*50)+'ms'">
          <div class="kpi-top"><span class="tile" :class="k.tone"><span class="ic" x-icon="k.icon"></span></span>
            <span class="trend" :class="k.good===false ? 'down' : (k.good==='flat' ? 'flat' : 'up')" x-show="k.trend"><span class="ic" x-icon="k.arrow==='down' ? 'arrow-down-right' : 'arrow-up-right'"></span><span x-text="k.trend"></span></span></div>
          <div><div class="kpi-v" x-text="k.v"></div><div class="kpi-l mt-1" x-text="k.l"></div></div>
          <template x-if="k.spark"><div class="spark"><canvas x-chart="spark(k.spark, k.color)"></canvas></div></template>
          <template x-if="k.bar != null"><div class="bar thin"><span :class="k.barTone || 'bg-brand'" :style="'width:'+k.bar+'%'"></span></div></template>
        </a></template></div>`
  };

  // ---------- chart helpers ----------
  window.spark = (data, color) => ({
    type: 'line',
    data: { labels: data.map((_, i) => i), datasets: [{ data, borderColor: color || '#00684A', borderWidth: 2, tension: .4, pointRadius: 0, fill: true, backgroundColor: (ctx) => grad(ctx, color || '#00684A', .28) }] },
    options: { scales: false, plugins: { legend: { display: false }, tooltip: { enabled: false } }, animation: { duration: 700 }, layout: { padding: 2 } }
  });
  window.grad = (ctx, color, alpha) => {
    const c = ctx.chart, area = c.chartArea;
    if (!area) return hexA(color, alpha || .2);
    const g = c.ctx.createLinearGradient(0, area.top, 0, area.bottom);
    g.addColorStop(0, hexA(color, alpha || .25)); g.addColorStop(1, hexA(color, 0));
    return g;
  };
  window.hexA = (hex, a) => {
    const h = hex.replace('#', ''); const n = parseInt(h.length === 3 ? h.split('').map(x => x + x).join('') : h, 16);
    return `rgba(${(n >> 16) & 255},${(n >> 8) & 255},${n & 255},${a})`;
  };
  // Centre text plugin for doughnuts
  const centerText = {
    id: 'centerText',
    afterDraw(chart, args, opts) {
      if (!opts || !opts.text) return;
      const { ctx, chartArea: a } = chart; if (!a) return;
      const cx = (a.left + a.right) / 2, cy = opts.half ? a.bottom - 16 : (a.top + a.bottom) / 2;
      const dark = document.documentElement.classList.contains('dark');
      ctx.save(); ctx.textAlign = 'center'; ctx.textBaseline = 'middle';
      ctx.fillStyle = opts.color || (dark ? '#E8EDEB' : '#001E2B');
      ctx.font = `750 ${opts.size || 24}px ${Chart.defaults.font.family}`;
      ctx.fillText(opts.text, cx, opts.half ? cy - 14 : cy - (opts.sub ? 8 : 0));
      if (opts.sub) { ctx.fillStyle = dark ? '#A8B3BC' : '#5C6C7A'; ctx.font = `500 11.5px ${Chart.defaults.font.family}`; ctx.fillText(opts.sub, cx, opts.half ? cy + 8 : cy + 14); }
      ctx.restore();
    }
  };
  // Dashed target line plugin
  const targetLine = {
    id: 'targetLine',
    afterDatasetsDraw(chart, args, opts) {
      if (!opts || opts.value == null) return;
      const y = chart.scales.y; if (!y) return;
      const { ctx, chartArea: a } = chart; const py = y.getPixelForValue(opts.value);
      ctx.save(); ctx.setLineDash([6, 5]); ctx.strokeStyle = opts.color || '#00A35C'; ctx.lineWidth = 1.5;
      ctx.beginPath(); ctx.moveTo(a.left, py); ctx.lineTo(a.right, py); ctx.stroke();
      ctx.setLineDash([]); ctx.fillStyle = opts.color || '#00A35C'; ctx.font = `600 11px ${Chart.defaults.font.family}`;
      const rtl = document.documentElement.dir === 'rtl';
      ctx.textAlign = rtl ? 'left' : 'right'; ctx.fillText(opts.label || '', rtl ? a.left + 4 : a.right - 4, py - 6);
      ctx.restore();
    }
  };
  window.themed = function (cfg) {
    const dark = document.documentElement.classList.contains('dark');
    const rtl = document.documentElement.dir === 'rtl';
    const grid = dark ? 'rgba(148,163,184,.10)' : 'rgba(0,30,43,.06)';
    const tick = dark ? '#A8B3BC' : '#5C6C7A';
    Chart.defaults.font.family = rtl ? "Almarai, Figtree, sans-serif" : "Figtree, Almarai, sans-serif";
    Chart.defaults.color = tick;
    Chart.defaults.borderColor = grid;
    const o = cfg.options = cfg.options || {};
    o.responsive = true; o.maintainAspectRatio = false;
    o.plugins = o.plugins || {};
    o.plugins.legend = Object.assign({ display: false, rtl, position: 'bottom', labels: { usePointStyle: true, pointStyle: 'circle', boxWidth: 8, boxHeight: 8, padding: 14, color: tick, font: { size: 11.5 } } }, o.plugins.legend || {});
    o.plugins.tooltip = Object.assign({ rtl, textDirection: rtl ? 'rtl' : 'ltr', backgroundColor: '#001E2B', borderColor: 'rgba(255,255,255,.1)', borderWidth: 1, padding: 10, cornerRadius: 10, titleFont: { weight: '600' }, boxPadding: 4, usePointStyle: true }, o.plugins.tooltip || {});
    if (cfg.type === 'doughnut' || cfg.type === 'pie' || cfg.type === 'polarArea') {
      (cfg.data.datasets || []).forEach(ds => { if (ds.borderColor == null) ds.borderColor = dark ? '#001E2B' : '#fff'; if (ds.borderWidth == null) ds.borderWidth = 2; });
    }
    if (cfg.type === 'polarArea' || cfg.type === 'radar') {
      o.scales = o.scales || {};
      o.scales.r = Object.assign({ grid: { color: grid }, angleLines: { color: grid }, pointLabels: { color: tick, font: { size: 11 } }, ticks: { display: false, backdropColor: 'transparent' }, beginAtZero: true }, o.scales.r || {});
    }
    if (o.scales === false) o.scales = { x: { display: false }, y: { display: false } }; // sparklines: Chart.js 4 ignores `scales: false`
    else if (['line', 'bar', 'bubble', 'scatter'].includes(cfg.type)) {
      o.scales = o.scales || {};
      ['x', 'y'].forEach(ax => {
        const s = o.scales[ax] = Object.assign({}, o.scales[ax] || {});
        s.grid = Object.assign({ color: grid, drawTicks: false }, s.grid || {});
        s.border = { display: false };
        s.ticks = Object.assign({ color: tick, padding: 8, font: { size: 11 } }, s.ticks || {});
      });
      if (o.indexAxis !== 'y' && o.scales.x.grid.display == null) o.scales.x.grid.display = false;
      if (rtl) { o.scales.x.reverse = !o.scales.x.reverse; o.scales.y.position = 'right'; }
    }
    cfg.plugins = (cfg.plugins || []).concat([centerText, targetLine]);
    return cfg;
  };

  // ---------- global actions ----------
  window.toast = (msg, tone, opts) => {
    const s = Alpine.store('app'); const id = Date.now() + Math.random();
    s.toasts.push(Object.assign({ id, msg, tone: tone || 'success' }, opts || {}));
    setTimeout(() => { s.toasts = s.toasts.filter(x => x.id !== id); }, (opts && opts.ms) || 4200);
  };
  window.exportX = () => toast(t('toast.export'), 'info');
  window.openModal = (name) => { location.hash = 'modal=' + name; };
  window.closeModal = () => { history.replaceState(null, '', location.pathname + location.search); Alpine.store('app').modal = null; };
  window.go = (href) => { location.href = href; };

  // Permissions (simulated; mirrors SRS §10)
  const PERMS = {
    employee: ['attest', 'library', 'ai', 'request', 'report'],
    manager: ['attest', 'library', 'ai', 'request', 'report', 'team', 'dash.team'],
    author: ['attest', 'library', 'ai', 'request', 'report', 'doc.edit', 'doc.own', 'review', 'map', 'dash.own', 'approve.exc', 'versions'],
    approver: ['attest', 'library', 'ai', 'request', 'report', 'approve', 'versions'],
    policy_admin: ['attest', 'library', 'ai', 'request', 'report', 'doc.edit', 'doc.all', 'publish', 'retire', 'campaigns', 'dash', 'exceptions', 'evidence', 'config.docs', 'reports', 'review', 'import', 'versions'],
    compliance: ['attest', 'library', 'ai', 'request', 'report', 'doc.edit', 'doc.all', 'approve', 'approve.exc', 'campaigns', 'dash', 'exceptions', 'frameworks', 'map', 'evidence', 'audit', 'reports', 'versions'],
    auditor: ['library', 'ai', 'dash', 'exceptions', 'frameworks', 'evidence', 'audit', 'reports', 'readonly', 'versions'],
    investigator: ['attest', 'ai', 'cases'],
    tenant_admin: ['config.org', 'audit'],
    external: ['attest', 'library', 'ai', 'report'],
    operator: ['operator']
  };
  window.can = (p) => (PERMS[Alpine.store('app').role] || []).includes(p);
  window.role = () => Alpine.store('app').role;

  // AI assistant engine (canned, grounded answers)
  window.aiMatch = (q) => {
    const s = q.toLowerCase();
    return M.qa.find(x => x.kw.some(k => s.includes(k.toLowerCase())) || s === x.q_en.toLowerCase() || q === x.q_ar) || null;
  };
  window.assistant = () => ({
    q: '', msgs: [], busy: false,
    ask(text) {
      text = (text || this.q || '').trim(); if (!text) return;
      this.msgs.push({ u: true, text }); this.q = ''; this.busy = true; this.scroll();
      setTimeout(() => { const m = aiMatch(text); this.msgs.push(m ? { a: true, qa: m, fb: null } : { a: true, none: true }); this.busy = false; this.scroll(); }, 1100);
    },
    scroll() { this.$nextTick(() => { const el = this.$refs.chat; if (el) el.scrollTop = el.scrollHeight; }); }
  });

  // ---------- Alpine store & directives ----------
  document.addEventListener('alpine:init', () => {
    const forced = qs('state');
    Alpine.store('app', {
      lang: ls.get('epms.lang', 'en'),
      theme: ls.get('epms.theme', 'light'),
      role: (() => {
        const isOp = document.getElementById('content')?.dataset.console === 'operator';
        if (isOp) return 'operator';
        const r = ls.get('epms.role', 'employee');
        return r === 'operator' ? 'employee' : r;
      })(),
      sidebar: false, ai: false, modal: null, toasts: [],
      forced, ready: forced === 'loading' ? false : false,
      get st() { return this.forced === 'empty' ? 'empty' : this.forced === 'error' ? 'error' : this.ready ? 'ready' : 'loading'; },
      toggleLang() {
        this.lang = this.lang === 'en' ? 'ar' : 'en';
        document.documentElement.lang = this.lang; document.documentElement.dir = this.lang === 'ar' ? 'rtl' : 'ltr';
        ls.set('epms.lang', this.lang);
      },
      toggleTheme() {
        this.theme = this.theme === 'dark' ? 'light' : 'dark';
        document.documentElement.classList.toggle('dark', this.theme === 'dark'); ls.set('epms.theme', this.theme);
      },
      setRole(r) {
        ls.set('epms.role', r); this.role = r;
        const inApp = !!document.getElementById('content')?.dataset.page && document.getElementById('content').dataset.console !== 'operator';
        const prefix = location.pathname.includes('/app/') || location.pathname.includes('/operator/') || location.pathname.includes('/mobile/') ? '../' : '';
        location.href = prefix + homeOf(r);
      }
    });
    if (forced !== 'loading') setTimeout(() => { Alpine.store('app').ready = true; }, 380);
    // Pages without the app shell still need a toast host
    if (!window.SHELL) {
      const host = document.createElement('div');
      host.className = 'toasts';
      host.innerHTML = `<template x-for="ts in $store.app.toasts" :key="ts.id"><div class="toast fade-in" :class="ts.tone"><span class="ic" x-icon="ts.tone==='error' ? 'circle-alert' : ts.tone==='info' ? 'info' : 'circle-check'"></span><div class="flex-1" x-text="ts.msg"></div></div></template>`;
      document.body.appendChild(host);
    }
    const readHash = () => { const m = location.hash.match(/modal=([\w-]+)/); Alpine.store('app').modal = m ? m[1] : null; };
    readHash(); window.addEventListener('hashchange', readHash);
    window.addEventListener('keydown', e => { if (e.key === 'Escape') { if (Alpine.store('app').modal) closeModal(); Alpine.store('app').ai = false; Alpine.store('app').sidebar = false; } });

    Alpine.directive('icon', (el, { expression }, { evaluateLater, effect }) => {
      const get = evaluateLater(expression);
      effect(() => get(v => { el.innerHTML = icon(v); }));
    });
    Alpine.directive('chart', (el, { expression }, { evaluateLater, effect, cleanup }) => {
      const get = evaluateLater(expression);
      let ch = null;
      effect(() => {
        const s = Alpine.store('app'); void s.lang; void s.theme;
        get(cfg => {
          if (ch) { ch.destroy(); ch = null; }
          if (!cfg || !window.Chart) return;
          const c = Alpine.raw ? Alpine.raw(cfg) : cfg;
          setTimeout(() => { if (ch) ch.destroy(); ch = new Chart(el, themed(c)); }, 0);
        });
      });
      cleanup(() => { if (ch) ch.destroy(); });
    });
  });

  window.homeOf = (r) => ({
    employee: 'app/tasks.html', manager: 'app/tasks.html', author: 'app/tasks.html', approver: 'app/tasks.html', policy_admin: 'app/tasks.html',
    external: 'app/tasks.html', compliance: 'app/dashboard.html', auditor: 'app/dashboard.html', investigator: 'app/cases.html',
    tenant_admin: 'app/org.html', operator: 'operator/tenants.html'
  })[r] || 'app/tasks.html';
})();
