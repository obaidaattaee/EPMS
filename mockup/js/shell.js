// EPMS mockup — application shell (sidebar, header, assistant drawer, toasts, modal host)
(function () {
  const content = document.getElementById('content');
  if (!content) return;
  const pid = content.dataset.page;
  const isOp = content.dataset.console === 'operator';
  const A = window.ROLES;
  const minus = (...r) => A.filter(x => !r.includes(x));

  const NAV = isOp ? [
    { g: 'g.platform', items: [
      { id: 'tenants', icon: 'building-2', also: ['tenant', 'tenant-new'] },
      { id: 'plans', icon: 'layers' },
      { id: 'health', icon: 'activity' },
      { id: 'access', icon: 'key-round', badge: 2 }
    ] }
  ] : [
    { g: 'g.work', items: [
      { id: 'tasks', icon: 'list-checks', roles: A, badge: 'tasks' },
      { id: 'approvals', icon: 'stamp', roles: ['approver', 'compliance', 'author'], also: ['approval'], badge: 'approvals' },
      { id: 'team', icon: 'users-round', roles: ['manager'] },
      { id: 'dashboard', icon: 'layout-dashboard', roles: ['policy_admin', 'compliance', 'auditor', 'manager', 'author'] }
    ] },
    { g: 'g.knowledge', items: [
      { id: 'library', icon: 'library-big', roles: minus('tenant_admin', 'investigator'), also: ['search', 'document'] },
      { id: 'assistant', icon: 'sparkles', roles: minus('tenant_admin') }
    ] },
    { g: 'g.me', items: [
      { id: 'acknowledgments', icon: 'badge-check', roles: minus('auditor', 'tenant_admin') },
      { id: 'requests', icon: 'inbox', roles: minus('auditor', 'tenant_admin', 'investigator') }
    ] },
    { g: 'g.authoring', items: [
      { id: 'documents', icon: 'files', roles: ['author', 'policy_admin', 'compliance', 'auditor'], also: ['new', 'editor', 'translate', 'versions', 'quiz', 'publish'] },
      { id: 'reviews', icon: 'calendar-clock', roles: ['author', 'policy_admin'] },
      { id: 'campaigns', icon: 'megaphone', roles: ['policy_admin', 'compliance'], also: ['campaign'] },
      { id: 'import', icon: 'upload-cloud', roles: ['policy_admin'] }
    ] },
    { g: 'g.compliance', items: [
      { id: 'analytics', icon: 'pie-chart', roles: ['policy_admin', 'compliance', 'auditor'] },
      { id: 'exceptions', icon: 'file-warning', roles: ['policy_admin', 'compliance', 'auditor'], also: ['exception'] },
      { id: 'frameworks', icon: 'landmark', roles: ['compliance', 'auditor'], also: ['framework', 'framework-import'] },
      { id: 'coverage', icon: 'grid-3x3', roles: ['compliance', 'auditor'], also: ['control'] },
      { id: 'evidence', icon: 'package-check', roles: ['policy_admin', 'compliance', 'auditor'] },
      { id: 'audit', icon: 'scroll-text', roles: ['compliance', 'auditor', 'tenant_admin'] },
      { id: 'elevated-access', icon: 'key-square', roles: ['compliance', 'auditor', 'tenant_admin'] },
      { id: 'legal-holds', icon: 'lock-keyhole', roles: ['compliance', 'auditor'] },
      { id: 'reports', icon: 'file-bar-chart', roles: ['policy_admin', 'compliance', 'auditor'] },
      { id: 'ai-insights', icon: 'brain-circuit', roles: ['policy_admin', 'compliance'] }
    ] },
    { g: 'g.cases', items: [
      { id: 'cases', icon: 'siren', roles: ['investigator'], also: ['case'], badge: 2 },
      { id: 'speakup-settings', icon: 'megaphone', roles: ['investigator', 'tenant_admin'] }
    ] },
    { g: 'g.setup', items: [
      { id: 'doc-types', icon: 'file-cog', roles: ['policy_admin'] },
      { id: 'metadata', icon: 'tags', roles: ['policy_admin'] },
      { id: 'workflows', icon: 'workflow', roles: ['policy_admin'], also: ['workflow'] },
      { id: 'reminders', icon: 'bell-ring', roles: ['policy_admin'] },
      { id: 'templates', icon: 'mail', roles: ['policy_admin'] },
      { id: 'doc-templates', icon: 'layout-template', roles: ['policy_admin'] },
      { id: 'exception-rules', icon: 'route', roles: ['policy_admin'] }
    ] },
    { g: 'g.org', items: [
      { id: 'onboarding', icon: 'rocket', roles: ['tenant_admin'] },
      { id: 'org', icon: 'building-2', roles: ['tenant_admin'] },
      { id: 'users', icon: 'users', roles: ['tenant_admin'] },
      { id: 'import-center', icon: 'upload', roles: ['tenant_admin'], also: ['user-import'] },
      { id: 'roles', icon: 'key-round', roles: ['tenant_admin'] },
      { id: 'security', icon: 'shield-check', roles: ['tenant_admin'], badge: 1 },
      { id: 'domains', icon: 'globe', roles: ['tenant_admin'] },
      { id: 'hr-sync', icon: 'refresh-cw', roles: ['tenant_admin'] },
      { id: 'branding', icon: 'palette', roles: ['tenant_admin'] },
      { id: 'integrations', icon: 'plug', roles: ['tenant_admin'] },
      { id: 'ai-settings', icon: 'bot', roles: ['tenant_admin'] },
      { id: 'config-history', icon: 'history', roles: ['tenant_admin'] },
      { id: 'privacy', icon: 'user-search', roles: ['tenant_admin', 'compliance'] },
      { id: 'subscription', icon: 'gauge', roles: ['tenant_admin'] }
    ] }
  ];

  // Page access (pages not in the menu)
  const EXTRA = {
    notifications: A, profile: A,
    new: ['author', 'policy_admin', 'compliance'], editor: ['author', 'policy_admin', 'compliance'], translate: ['author', 'policy_admin', 'compliance'],
    versions: ['author', 'policy_admin', 'compliance', 'auditor', 'approver'], quiz: ['author', 'policy_admin'], publish: ['policy_admin'],
    'framework-import': ['compliance'], approval: ['approver', 'compliance', 'author'],
    exception: ['policy_admin', 'compliance', 'auditor', 'approver', 'author', 'employee', 'manager'],
    'user-import': ['tenant_admin'], 'import-center': ['tenant_admin', 'policy_admin', 'compliance'], 'exception-rules': ['policy_admin', 'compliance']
  };
  const allowedRoles = (id) => {
    if (isOp) return ['operator'];
    if (EXTRA[id]) return EXTRA[id];
    for (const g of NAV) for (const it of g.items) if (it.id === id || (it.also || []).includes(id)) return it.roles;
    return A;
  };
  let role = ls.get('epms.role', 'employee');
  if (!isOp && role === 'operator') role = 'employee';
  const allowed = isOp || allowedRoles(pid).includes(role);
  const navActive = (it) => it.id === pid || (it.also || []).includes(pid);

  window.SHELL = { NAV, allowedRoles, pid };

  const badgeExpr = (b) => typeof b === 'number' ? `'${b}'` : b === 'tasks' ? `(M.myAttest.length + (role()==='approver'||role()==='compliance'?2:0))` : b === 'approvals' ? `M.workflowTasks.filter(w=>w.assignee===me().id).length || ''` : `''`;

  const navHtml = NAV.map(g => {
    const items = g.items.map(it => {
      const rolesArr = JSON.stringify(it.roles || ['operator']);
      return `<a href="${it.id}.html" class="nav-item ${navActive(it) ? 'active' : ''}" x-show='${rolesArr}.includes($store.app.role) || ${isOp}'>
        <span class="ic" x-icon="'${it.icon}'"></span><span class="truncate" x-text="t('nav.${it.id}')"></span>
        ${it.badge ? `<span class="badge" x-show="${badgeExpr(it.badge)}" x-text="${badgeExpr(it.badge)}"></span>` : ''}</a>`;
    }).join('');
    const groupRoles = JSON.stringify([...new Set(g.items.flatMap(i => i.roles || ['operator']))]);
    return `<div x-show='${groupRoles}.includes($store.app.role) || ${isOp}'><div class="nav-group" x-text="t('${g.g}')"></div>${items}</div>`;
  }).join('');

  const personaItems = `
    <template x-for="p in M.personas" :key="p.role">
      <button class="w-full flex items-center gap-3 px-3 py-2 rounded-xl hover:bg-[var(--surface-3)] text-start" :class="$store.app.role===p.role && 'bg-[var(--brand-soft)]'" @click="$store.app.setRole(p.role)">
        <span x-html="avatar(p.user,'sm')"></span>
        <span class="min-w-0 flex-1"><span class="block text-[13px] font-semibold truncate" x-text="uname(p.user)"></span><span class="block text-[11.5px] muted truncate" x-text="t('role.'+p.role)"></span></span>
        <span class="ic c-brand" x-show="$store.app.role===p.role" x-icon="'check'"></span>
      </button>
    </template>
    <div class="divider my-1"></div>
    <button class="w-full flex items-center gap-3 px-3 py-2 rounded-xl hover:bg-[var(--surface-3)] text-start" @click="$store.app.setRole('operator')">
      <span class="avatar sm" style="background:#00A35C">OP</span>
      <span class="min-w-0 flex-1"><span class="block text-[13px] font-semibold" x-text="t('role.operator')"></span><span class="block text-[11.5px] muted" x-text="t('app.operator')"></span></span>
    </button>`;

  const shell = `
  <div class="min-h-screen">
    <div class="fixed inset-0 bg-black/50 z-40 lg:hidden" x-show="$store.app.sidebar" x-transition.opacity @click="$store.app.sidebar=false" x-cloak></div>
    <aside class="sidebar fixed inset-y-0 start-0 w-[264px] z-50 flex flex-col transition-transform duration-200 ltr:-translate-x-full rtl:translate-x-full lg:!translate-x-0" :class="$store.app.sidebar && '!translate-x-0'">
      <div class="flex items-center gap-3 px-5 h-16 shrink-0 border-b border-white/5">
        <div class="w-9 h-9 rounded-xl grid place-items-center" style="background:#00ED64"><span class="ic text-[#001E2B]" style="width:20px;height:20px" x-icon="'${isOp ? 'server-cog' : 'shield-check'}'"></span></div>
        <div class="min-w-0"><div class="text-white font-bold text-[15px] leading-tight">EPMS</div>
          <div class="text-[11.5px] text-[#A8B3BC] truncate" x-text="${isOp ? "t('app.operator')" : "$store.app.role==='external' ? t('app.partner') : L(M.tenant)"}"></div></div>
      </div>
      <nav class="flex-1 overflow-y-auto py-2">${navHtml}</nav>
      <div class="p-3 border-t border-white/5">
        <a href="${isOp ? '#' : 'profile.html'}" class="flex items-center gap-3 p-2 rounded-xl hover:bg-white/5">
          <span x-html="${isOp ? `'<span class=&quot;avatar&quot; style=&quot;background:#00A35C&quot;>OP</span>'` : "avatar(me().id)"}"></span>
          <span class="min-w-0"><span class="block text-white text-[13px] font-semibold truncate" x-text="L(me(),'name')"></span><span class="block text-[11.5px] text-[#A8B3BC] truncate" x-text="t('role.'+$store.app.role)"></span></span>
        </a>
      </div>
    </aside>

    <div class="lg:ps-[264px] min-h-screen flex flex-col">
      <header class="topbar sticky top-0 z-30 h-16 flex items-center gap-2 px-3 lg:px-6">
        <button class="hdr-btn lg:hidden" @click="$store.app.sidebar=true" :aria-label="t('hdr.menu')"><span class="ic" x-icon="'menu'"></span></button>
        <h1 class="font-bold text-[16px] lg:text-[17px] truncate me-2" x-text="t('${content.dataset.title || 'nav.' + pid}')"></h1>
        <div class="flex-1"></div>
        ${isOp ? '' : `<form action="search.html" class="search-box hidden md:flex w-[340px] xl:w-[420px]" x-show="!['tenant_admin','investigator'].includes($store.app.role)">
          <span class="ic" x-icon="'search'"></span><input name="q" :placeholder="t('hdr.search')" aria-label="search"><span class="kbd">⌘K</span></form>
        <button class="btn btn-sm ai-glow c-violet hidden sm:inline-flex" @click="$store.app.ai=true" x-show="$store.app.role!=='tenant_admin'"><span class="ic" x-icon="'sparkles'"></span><span x-text="t('hdr.assistant')"></span></button>`}
        <div class="relative" x-data="{o:false}">
          <button class="hdr-btn" @click="o=!o" :aria-label="t('hdr.notifications')"><span class="ic" x-icon="'bell'"></span><span class="dot">3</span></button>
          <div class="dropdown w-[360px] max-w-[92vw]" x-show="o" x-transition @click.outside="o=false" x-cloak>
            <div class="flex items-center justify-between px-4 py-3 border-b border-[var(--border)]"><span class="font-semibold" x-text="t('hdr.notifications')"></span><button class="text-xs c-brand font-semibold" x-text="t('hdr.markAll')"></button></div>
            <div class="max-h-[380px] overflow-y-auto">
              <template x-for="n in M.notifications"><a :href="n.href" class="flex gap-3 px-4 py-3 hover:bg-[var(--surface-2)] border-b border-[var(--border)]">
                <span class="tile sm" :class="n.tone"><span class="ic" x-icon="n.icon"></span></span>
                <span class="min-w-0 flex-1"><span class="block text-[13px] leading-snug" :class="!n.read && 'font-semibold'" x-text="L(n)"></span><span class="block text-[11.5px] muted mt-0.5" x-text="n.at"></span></span>
                <span class="dot-s bg-brand mt-2" x-show="!n.read"></span></a></template>
            </div>
            <a href="${isOp ? '#' : 'notifications.html'}" class="block text-center py-2.5 text-sm font-semibold c-brand" x-text="t('w.viewAll')"></a>
          </div>
        </div>
        <button class="hdr-btn !w-auto px-2.5 text-[13px] font-bold" @click="$store.app.toggleLang()" x-text="t('hdr.lang')"></button>
        <button class="hdr-btn" @click="$store.app.toggleTheme()" :aria-label="t('hdr.theme')"><span class="ic" x-icon="$store.app.theme==='dark' ? 'sun' : 'moon'"></span></button>
        <div class="relative" x-data="{o:false}">
          <button class="flex items-center gap-2 ps-1 pe-2 h-10 rounded-xl hover:bg-[var(--surface-3)] border border-[var(--border)]" @click="o=!o">
            <span x-html="${isOp ? `'<span class=&quot;avatar sm&quot; style=&quot;background:#00A35C&quot;>OP</span>'` : "avatar(me().id,'sm')"}"></span>
            <span class="hidden xl:block text-start leading-tight"><span class="block text-[12.5px] font-semibold" x-text="L(me(),'name')"></span><span class="block text-[11px] muted" x-text="t('role.'+$store.app.role)"></span></span>
            <span class="ic muted" x-icon="'chevrons-up-down'"></span>
          </button>
          <div class="dropdown w-[300px] p-2" x-show="o" x-transition @click.outside="o=false" x-cloak>
            <div class="px-3 pt-1 pb-2"><div class="text-[11px] font-bold uppercase tracking-wide c-gold" x-text="t('hdr.demo')"></div><div class="text-[12px] muted" x-text="t('hdr.viewAs')"></div></div>
            <div class="max-h-[420px] overflow-y-auto">${personaItems}</div>
            <div class="divider my-1"></div>
            ${isOp ? '' : `<a href="profile.html" class="flex items-center gap-3 px-3 py-2 rounded-xl hover:bg-[var(--surface-3)] text-[13px]"><span class="ic muted" x-icon="'user'"></span><span x-text="t('hdr.profile')"></span></a>`}
            <a href="../index.html" class="flex items-center gap-3 px-3 py-2 rounded-xl hover:bg-[var(--danger-soft)] c-danger text-[13px]"><span class="ic flip-rtl" x-icon="'log-out'"></span><span x-text="t('hdr.signout')"></span></a>
          </div>
        </div>
      </header>
      <main class="flex-1" id="main"></main>
    </div>

    <!-- AI assistant drawer -->
    <div class="backdrop" x-show="$store.app.ai" x-transition.opacity @click="$store.app.ai=false" x-cloak></div>
    <aside class="drawer" x-show="$store.app.ai" x-transition:enter="transition duration-200" x-transition:enter-start="opacity-0 ltr:translate-x-8 rtl:-translate-x-8" x-cloak x-data="assistant()">
      <div class="p-4 flex items-start gap-3 border-b border-[var(--border)]" style="background:var(--surface-2)">
        <span class="tile t-violet"><span class="ic" x-icon="'sparkles'"></span></span>
        <div class="flex-1"><div class="font-bold" x-text="t('ai.title')"></div><div class="text-xs muted" x-text="t('ai.sub')"></div></div>
        <button class="icon-btn" @click="$store.app.ai=false"><span class="ic" x-icon="'x'"></span></button>
      </div>
      <div class="flex-1 overflow-y-auto p-4 flex flex-col gap-3" x-ref="chat">
        <template x-if="!msgs.length"><div>
          <div class="text-xs font-semibold muted mb-2" x-text="t('ai.suggested')"></div>
          <div class="flex flex-col gap-2"><template x-for="x in M.qa"><button class="text-start text-[13px] px-3 py-2.5 rounded-xl border border-[var(--border)] hover:border-[var(--brand)] hover:bg-[var(--brand-soft)] flex items-center gap-2" @click="ask(L(x,'q'))"><span class="ic c-violet" x-icon="'message-circle-question'"></span><span x-text="L(x,'q')"></span></button></template></div>
        </div></template>
        <template x-for="(m,i) in msgs" :key="i"><div class="flex flex-col">
          <template x-if="m.u"><div class="chat-u text-[13.5px]" x-text="m.text"></div></template>
          <template x-if="m.a && m.qa"><div class="chat-a text-[13.5px] fade-in">
            <div class="flex items-center gap-2 mb-1.5"><span class="ai-label"><span class="ic" x-icon="'sparkles'"></span><span x-text="t('ai.generated')"></span></span><span class="text-[11px] muted" x-text="t('ai.confidence')+' '+m.qa.conf+'%'"></span></div>
            <div class="leading-relaxed" x-text="L(m.qa,'a')"></div>
            <div class="text-[11px] font-semibold muted mt-3 mb-1.5" x-text="t('ai.sources')"></div>
            <div class="flex flex-wrap gap-1.5"><template x-for="c in m.qa.cites"><a class="cite" :href="'document.html?id='+c[0]+'#c'+c[2]"><span class="ic" x-icon="'file-text'"></span><span class="ltr" x-text="c[0]+' · v'+c[1]+' · §'+c[2]"></span></a></template></div>
            <div class="flex gap-1 mt-2"><button class="icon-btn" :class="m.fb==='up'&&'c-success'" @click="m.fb='up'" :title="t('ai.helpful')"><span class="ic" x-icon="'thumbs-up'"></span></button><button class="icon-btn" :class="m.fb==='down'&&'c-danger'" @click="m.fb='down'" :title="t('ai.notHelpful')"><span class="ic" x-icon="'thumbs-down'"></span></button></div>
          </div></template>
          <template x-if="m.a && m.none"><div class="chat-a text-[13.5px] fade-in">
            <div class="font-semibold flex items-center gap-2"><span class="ic c-warning" x-icon="'search-x'"></span><span x-text="t('ai.none.t')"></span></div>
            <div class="muted mt-1" x-text="t('ai.none.d')"></div>
            <button class="btn btn-secondary btn-sm mt-3" @click="toast(t('toast.done'))"><span class="ic" x-icon="'send'"></span><span x-text="t('ai.askOwner')"></span></button>
          </div></template>
        </div></template>
        <div x-show="busy" class="chat-a text-[13px] muted flex items-center gap-2"><span class="ic pulse c-violet" x-icon="'sparkles'"></span><span x-text="t('ai.thinking')"></span></div>
      </div>
      <div class="p-3 border-t border-[var(--border)]">
        <form @submit.prevent="ask()" class="flex gap-2"><input class="input" x-model="q" :placeholder="t('ai.placeholder')"><button class="btn btn-primary !px-3" type="submit"><span class="ic flip-rtl" x-icon="'send-horizontal'"></span></button></form>
        <div class="flex items-center justify-between mt-2"><span class="text-[11px] muted" x-text="t('ai.disclaimer')"></span><a href="assistant.html" class="text-[11.5px] font-semibold c-brand whitespace-nowrap" x-text="t('ai.openFull')"></a></div>
      </div>
    </aside>

    <!-- toasts -->
    <div class="toasts">
      <template x-for="ts in $store.app.toasts" :key="ts.id"><div class="toast fade-in" :class="ts.tone">
        <span class="ic" x-icon="ts.tone==='error' ? 'circle-alert' : ts.tone==='info' ? 'info' : 'circle-check'"></span>
        <div class="flex-1" x-text="ts.msg"></div>
        <template x-if="ts.undo"><button class="text-[#00ED64] font-bold text-sm" @click="ts.undo(); $store.app.toasts=$store.app.toasts.filter(x=>x.id!==ts.id)" x-text="ts.undoLabel"></button></template>
      </div></template>
    </div>
  </div>`;

  const wrap = document.createElement('div');
  wrap.innerHTML = shell;
  document.body.insertBefore(wrap.firstElementChild, content);
  const main = document.getElementById('main');
  if (!allowed) {
    content.innerHTML = `<div class="page"><div class="card mt-6 max-w-xl mx-auto">${ART.lock.replace('class="art"', 'class="art mx-auto mt-8"')}
      <div class="state !pt-2"><div class="st-t" x-text="t('state.noaccess.t')"></div><div class="st-d" x-text="t('state.noaccess.d')"></div>
      <a class="btn btn-primary" :href="'../'+homeOf($store.app.role)"><span class="ic" x-icon="'home'"></span><span x-text="t('state.home')"></span></a></div></div></div>`;
  }
  main.appendChild(content);
  document.title = (I18N[document.documentElement.lang] || I18N.en)[content.dataset.title || 'nav.' + pid] + ' · EPMS';
})();
