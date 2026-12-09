import { api, h, button, toast, relativeTime, dateTime, shortPath, copyText, clockFormat, setClockFormat, SOURCE_LABELS, canUpdateAll, canDelete } from './lib.js';
import { icon } from './icons.js';
import { jobs, enqueue, initConsole, toggleConsole } from './jobs.js';
import { confirmDialog, openPalette } from './dialogs.js';
import { initDrawer, openDrawer, closeDrawer, drawerKey, actionLabel } from './drawer.js';
import { renderSettings, loadSettings, currentSettings } from './settings.js';
import { renderTools, loadTools, initTools } from './tools.js';
import { openInstallDialog } from './install.js';
import { initImportExport, exportList, importList } from './importexport.js';

const $ = id => document.getElementById(id);

const state = {
  results: [],
  loading: true,
  view: 'all',
  filter: localStorage.getItem('uc.filter') ?? 'all',
  layout: localStorage.getItem('uc.layout') ?? 'table',
  search: '',
  history: null,
  checkedAt: null,
};

const LIST_SUBTITLE = 'Installed versions, available updates and where each package lives';

// Views other than a single source. A view with render() replaces the package list and its toolbar.
const VIEWS = {
  all: { title: 'All packages', subtitle: LIST_SUBTITLE },
  history: { title: 'History', subtitle: 'Updates, deletes and pins made from Update Center', render: () => renderHistory() },
  tools: { title: 'Tools and PATH', subtitle: 'Programs on PATH that no package manager tracks, and PATH entries to clean up', render: () => renderTools(renderContent) },
  settings: { title: 'Settings', subtitle: 'How Update Center checks and notifies', render: () => renderSettings(renderContent) },
};

const viewInfo = view => VIEWS[view] ?? { title: SOURCE_LABELS[view] ?? view, subtitle: LIST_SUBTITLE, source: view };

const allPackages = () => state.results.flatMap(r => r.packages);
const findPackage = (source, id) => state.results.find(r => r.source === source)?.packages
  .find(p => p.id.toLowerCase() === id.toLowerCase() || p.name.toLowerCase() === id.toLowerCase());

async function loadPackages(refresh) {
  state.loading = true;
  $('refresh').classList.add('busy');
  $('refresh').disabled = true;
  render();
  try {
    state.results = await api(`/api/packages${refresh ? '?refresh=true' : ''}`);
    state.checkedAt = oldestCheck();
    if (refresh) toast('Package list refreshed', 'success');
    return true;
  } catch (e) {
    toast(e.message, 'error');
    return false;
  } finally {
    state.loading = false;
    $('refresh').classList.remove('busy');
    $('refresh').disabled = false;
    render();
    updateBadge();
  }
}

function oldestCheck() {
  const times = state.results.map(r => r.checkedAt).filter(t => t && !t.startsWith('0001'));
  return times.length ? times.sort()[0] : null;
}

async function loadHistory(force) {
  if (!state.history || force) state.history = await api('/api/history').catch(() => []);
  return state.history;
}

function setView(view) {
  state.view = view;
  if (location.hash !== `#/${view}`) history.replaceState(null, '', `#/${view}`);
  if (view === 'history') loadHistory(true).then(render);
  if (view === 'settings') loadSettings(true).then(render).catch(() => {});
  if (view === 'tools') Promise.all([loadTools(true), loadSettings()]).then(render).catch(e => toast(e.message, 'error'));
  render();
}

function render() {
  renderSidebar();
  renderStats();
  renderToolbar();
  renderContent();
}

function renderSidebar() {
  const nav = $('sourceNav');
  const total = allPackages().length;
  const updates = allPackages().filter(p => p.updateAvailable).length;
  const item = (view, iconName, label, count, badge, error, notInstalled = false) => h('button', {
    type: 'button',
    class: `nav-item ${state.view === view ? 'active' : ''} ${notInstalled ? 'not-installed' : ''}`,
    title: notInstalled ? `${label} is not installed` : null,
    'aria-current': state.view === view ? 'page' : null,
    onClick: () => setView(view),
  },
  icon(iconName),
  h('span', { class: 'nav-label', text: label }),
  error ? h('span', { class: 'nav-error', title: error }, icon('alert')) : null,
  badge ? h('span', { class: 'nav-badge', text: badge, title: `${badge} update${badge === 1 ? '' : 's'}` }) : null,
  count !== null ? h('span', { class: 'nav-count', text: count }) : null);

  nav.replaceChildren(
    item('all', 'layers', 'All packages', state.loading && !total ? '…' : total, updates),
    h('div', { class: 'nav-heading', text: 'Sources' }),
    ...state.results.map(r => item(r.source, r.source, SOURCE_LABELS[r.source] ?? r.source, r.notInstalled ? 'not installed' : r.packages.length,
      r.packages.filter(p => p.updateAvailable).length, r.notInstalled ? null : r.error, r.notInstalled)),
    h('div', { class: 'nav-heading', text: 'Activity' }),
    item('tools', 'search', 'Tools and PATH', null, 0),
    item('history', 'history', 'History', null, 0),
    item('settings', 'settings', 'Settings', null, 0));
}

function renderStats() {
  const packages = allPackages();
  const updates = packages.filter(p => p.updateAvailable && !p.pinned).length;
  const pinned = packages.filter(p => p.pinned).length;
  const errors = state.results.filter(r => r.error && !r.notInstalled);
  const notInstalled = state.results.filter(r => r.notInstalled).length;
  const used = state.results.length - notInstalled;
  const card = (label, value, sub, iconName, tone = '') => h('div', { class: `stat ${tone}` },
    h('div', { class: 'stat-top' }, h('span', { class: 'stat-label', text: label }), icon(iconName)),
    h('div', { class: 'stat-value', text: value }),
    h('div', { class: 'stat-sub', text: sub }));

  $('stats').replaceChildren(
    card('Installed', state.loading && !packages.length ? '—' : packages.length, `${used - errors.length} of ${used} sources OK${notInstalled ? `, ${notInstalled} not installed` : ''}`, 'box', errors.length ? 'warn' : ''),
    card('Updates waiting', state.loading && !packages.length ? '—' : updates, updates ? updatesHint(packages) : 'Everything is current', 'update', updates ? 'accent' : 'ok'),
    card('Pinned', pinned, pinned ? 'winget skips these in Update all' : 'No winget pins', 'pin'),
    card('Last checked', relativeTime(state.checkedAt), state.checkedAt ? dateTime(state.checkedAt) : 'Not checked yet', 'clock'));
}

function updatesHint(packages) {
  const drivers = packages.filter(p => p.updateAvailable && !canUpdateAll(p.source)).length;
  if (!drivers) return 'Click Update all to install them';
  const label = `${drivers} driver update${drivers === 1 ? '' : 's'}`;
  return drivers === packages.filter(p => p.updateAvailable && !p.pinned).length
    ? `${label}: install from the driver's row`
    : `Update all skips the ${label}`;
}

function renderToolbar() {
  const view = viewInfo(state.view);
  $('listTools').hidden = Boolean(view.render);
  $('updateAll').disabled = jobs.running || visibleResults().every(r => !canUpdateAll(r.source) || !r.packages.some(p => p.updateAvailable));
  $('pageTitle').textContent = view.title;
  $('pageSubtitle').textContent = view.subtitle;
  for (const b of document.querySelectorAll('[data-filter]')) b.setAttribute('aria-pressed', String(b.dataset.filter === state.filter));
  for (const b of document.querySelectorAll('[data-layout]')) b.setAttribute('aria-pressed', String(b.dataset.layout === state.layout));
  for (const b of document.querySelectorAll('[data-clock]')) b.setAttribute('aria-pressed', String(b.dataset.clock === clockFormat()));
}

function visibleResults() {
  const { source } = viewInfo(state.view);
  return source ? state.results.filter(r => r.source === source) : state.results;
}

function matches(p) {
  const term = state.search;
  if (state.filter === 'updates' && !p.updateAvailable) return false;
  if (state.filter === 'pinned' && !p.pinned) return false;
  if (state.filter === 'restart' && !p.restartPending) return false;
  return !term || p.name.toLowerCase().includes(term) || p.id.toLowerCase().includes(term) || p.location?.toLowerCase().includes(term);
}

function renderContent() {
  const content = $('content');
  const errors = $('errors');
  errors.replaceChildren(...visibleResults().filter(r => r.error && r.error !== 'not loaded' && !r.notInstalled).map(r =>
    h('div', { class: 'callout danger' }, icon('alert'), h('span', {}, h('strong', { text: `${r.source}: ` }), r.error))));

  const view = viewInfo(state.view);
  if (view.render) {
    content.replaceChildren(view.render());
    return;
  }
  if (state.loading && !allPackages().length) {
    content.replaceChildren(h('div', { class: 'loading-block' },
      ...Array.from({ length: 8 }, () => h('div', { class: 'skeleton row' }))));
    return;
  }

  const missing = view.source ? state.results.find(r => r.source === view.source && r.notInstalled) : null;
  if (missing) {
    content.replaceChildren(h('div', { class: 'empty' }, icon(missing.source, 'empty-icon'),
      h('h3', { text: `${view.title} is not installed` }),
      h('p', { class: 'muted', text: `Update Center could not find ${missing.source} on PATH. Install it, then press Check now.` })));
    return;
  }
  const groups = visibleResults().map(r => ({ ...r, visible: r.packages.filter(matches) })).filter(g => g.visible.length);
  if (!groups.length) {
    content.replaceChildren(h('div', { class: 'empty' },
      icon(state.filter === 'updates' ? 'check' : 'search', 'empty-icon'),
      h('h3', { text: state.filter === 'updates' && !state.search ? 'Everything is up to date' : 'Nothing found' }),
      h('p', { class: 'muted', text: state.search ? `No package matches "${state.search}".` : 'Try another filter or source.' })));
    return;
  }
  content.replaceChildren(state.layout === 'cards' ? renderCards(groups) : renderTable(groups));
}

const packageKey = p => `${p.source}/${p.id}`;

const UPDATE_STATES = {
  running: ['loader', 'Updating', 'spin'],
  queued: ['clock', 'Queued', ''],
  succeeded: ['check', 'Updated', ''],
};

const hasUpdateControl = p => p.updateAvailable || jobs.packageState(packageKey(p)) !== null;

function updateControl(p, { small = true } = {}) {
  const status = jobs.packageState(packageKey(p));
  if (status === 'failed') {
    return button('Retry', { iconName: 'alert', kind: 'btn-danger', small, title: `Updating ${p.name} failed. Retry`, disabled: jobs.running, onClick: e => { e.stopPropagation(); updateOne(p); } });
  }
  if (status) {
    const [iconName, label, iconClass] = UPDATE_STATES[status];
    return h('span', { class: `update-state ${status} ${small ? 'small' : ''}`, title: `${label} ${p.name}` },
      icon(iconName, iconClass), h('span', { text: label }));
  }
  return button('Update',{ iconName: 'update', kind: 'btn-primary', small, disabled: jobs.running, onClick: e => { e.stopPropagation(); updateOne(p); } });
}

const isAuto = p => (currentSettings()?.autoUpdate ?? []).some(k => k.toLowerCase() === packageKey(p).toLowerCase());

function autoPill(p) {
  return isAuto(p) ? h('span', { class: 'pill info xs', title: 'Updated automatically by the background check' }, 'auto') : null;
}

function restartPill(p) {
  return p.restartPending ? h('span', { class: 'pill warn xs', title: 'Some files are replaced at the next restart' }, icon('refresh'), 'restart needed') : null;
}

function deleteButton(p) {
  if (!canDelete(p.source)) return null;
  return button('', { iconName: 'trash', kind: 'btn-ghost danger-hover', small: true, title: `Delete ${p.name}`, disabled: jobs.running, onClick: e => { e.stopPropagation(); uninstall(p); } });
}

function renderTable(groups) {
  const showSource = state.view === 'all';
  const table = h('table', { class: 'grid' },
    h('thead', {}, h('tr', {},
      h('th', { text: 'Package' }), h('th', { text: 'Installed' }), h('th', { text: 'Latest' }),
      h('th', { class: 'col-location', text: 'Location' }), h('th', { class: 'col-actions' }, h('span', { class: 'sr-only', text: 'Actions' })))));
  const body = h('tbody');
  for (const group of groups) {
    const updates = group.packages.filter(p => p.updateAvailable);
    if (showSource) {
      body.append(h('tr', { class: 'group-row' }, h('td', { colspan: 5 },
        h('div', { class: 'group-head' },
          h('span', { class: `source-chip src-${group.source}` }, icon(group.source), SOURCE_LABELS[group.source] ?? group.source),
          h('span', { class: 'muted small', text: `${group.packages.length} installed · ${updates.length} update${updates.length === 1 ? '' : 's'}` }),
          updates.length && canUpdateAll(group.source) ? button(`Update all ${updates.length}`, { small: true, kind: 'btn-ghost push', disabled: jobs.running, onClick: () => updateAll(group.source) }) : null))));
    }
    for (const p of group.visible) {
      const selected = drawerKey() === `${p.source}/${p.id}`;
      body.append(h('tr', {
        class: `pkg-row ${selected ? 'selected' : ''} ${p.updateAvailable ? 'has-update' : ''}`,
        tabindex: '0',
        'aria-label': `${p.name}, installed ${p.installed}${p.updateAvailable ? `, update to ${p.latest}` : ''}`,
        onClick: () => openDetails(p),
        onKeydown: e => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); openDetails(p); } },
      },
      h('td', {}, h('div', { class: 'pkg-name' },
        h('span', { class: 'name', text: p.name }),
        p.pinned ? h('span', { class: 'pill pin xs', title: 'Pinned in winget' }, icon('pin'), 'pinned') : null,
        restartPill(p),
        autoPill(p)),
        p.id !== p.name ? h('div', { class: 'pkg-id mono', text: p.id }) : null),
      h('td', { class: 'mono version', text: p.installed }),
      h('td', { class: 'mono version' }, p.updateAvailable ? h('span', { class: 'newer' }, icon('update'), p.latest) : h('span', { class: 'muted', text: p.latest ?? '—', title: p.latest ? null : 'No newer version known' })),
      h('td', { class: 'col-location' }, p.location
        ? h('span', { class: 'location mono', title: p.location }, h('span', { text: shortPath(p.location) }),
          button('', { iconName: 'copy', kind: 'btn-ghost', small: true, title: 'Copy path', onClick: e => { e.stopPropagation(); copyText(p.location); } }))
        : h('span', { class: 'muted small', text: '—' })),
      h('td', { class: 'col-actions' }, h('div', { class: 'row-actions' }, hasUpdateControl(p) ? updateControl(p) : null, deleteButton(p)))));
    }
  }
  table.append(body);
  return h('div', { class: 'table-wrap' }, table);
}

function renderCards(groups) {
  return h('div', { class: 'cards' }, groups.flatMap(g => g.visible).map(p => h('article', {
    class: `card ${p.updateAvailable ? 'has-update' : ''}`,
    tabindex: '0',
    onClick: () => openDetails(p),
    onKeydown: e => { if (e.key === 'Enter') openDetails(p); },
  },
  h('div', { class: 'card-top' },
    h('span', { class: `source-chip src-${p.source}` }, icon(p.source), SOURCE_LABELS[p.source] ?? p.source),
    p.pinned ? h('span', { class: 'pill pin xs' }, icon('pin'), 'pinned') : null,
    restartPill(p),
    autoPill(p)),
  h('h3', { class: 'card-title', text: p.name }),
  h('div', { class: 'card-versions mono' },
    h('span', { text: p.installed }),
    p.updateAvailable ? [icon('arrow', 'muted'), h('span', { class: 'newer', text: p.latest })]
      : p.latest ? h('span', { class: 'pill ok xs' }, icon('check'), 'current') : h('span', { class: 'pill xs', title: 'No newer version known' }, 'no offer')),
  h('div', { class: 'card-location mono muted', title: p.location ?? '', text: p.location ? shortPath(p.location) : 'No folder reported' }),
  h('div', { class: 'card-actions' }, hasUpdateControl(p) ? updateControl(p) : null, deleteButton(p)))));
}

function renderHistory() {
  const entries = state.history ?? [];
  if (!entries.length) {
    return h('div', { class: 'empty' }, icon('history', 'empty-icon'), h('h3', { text: 'No history yet' }),
      h('p', { class: 'muted', text: 'Updates, deletes and pins you run here are listed in this view.' }));
  }
  return h('ol', { class: 'timeline' }, entries.map(e => h('li', { class: `timeline-item ${e.succeeded ? 'ok' : 'fail'}` },
    h('span', { class: 'timeline-dot' }, icon(e.succeeded ? 'check' : 'x')),
    h('div', { class: 'timeline-body' },
      h('div', { class: 'timeline-head' },
        h('span', { class: `source-chip src-${e.source}` }, icon(e.source), SOURCE_LABELS[e.source] ?? e.source),
        h('strong', { text: e.title }),
        e.fromVersion || e.toVersion ? h('span', { class: 'mono muted small', text: [e.fromVersion, e.toVersion].filter(Boolean).join(' → ') }) : null,
        h('span', { class: `pill xs ${e.succeeded ? 'ok' : 'danger'}`, text: e.succeeded ? actionLabel(e.action) : `Failed (${e.exitCode})` }),
        e.action === 'auto-update' ? h('span', { class: 'pill info xs', text: 'auto' }) : null,
        e.restartPending ? h('span', { class: 'pill warn xs', text: 'restart needed' }) : null,
        h('time', { class: 'muted small push', datetime: e.at, text: dateTime(e.at) })),
      e.log?.length ? h('details', { class: 'timeline-log' }, h('summary', { text: 'Output' }), h('pre', { class: 'mono', text: e.log.join('\n') })) : null))));
}

function openDetails(p) {
  openDrawer(p);
  render();
}

async function inUse(p) {
  return api(`/api/in-use?source=${encodeURIComponent(p.source)}&id=${encodeURIComponent(p.id)}`).catch(() => ({ running: [] }));
}

function runningNotice(running, verb) {
  if (!running?.length) return null;
  return h('div', { class: 'callout warn' }, icon('activity'), h('div', {},
    h('strong', { text: `Running now: ${[...new Set(running.map(r => r.name))].join(', ')}` }),
    h('p', { text: `Close it first, or the ${verb} may fail or close it for you.` })));
}

async function updateOne(p) {
  if (p.source === 'drivers') {
    const ok = await confirmDialog({
      title: `Update the driver for ${p.name}?`,
      body: h('div', {},
        h('p', {}, h('span', { class: 'mono', text: `${p.installed} → ${p.latest}` })),
        h('div', { class: 'callout warn' }, icon('shield'), h('div', {},
          h('strong', { text: 'Installs from Windows Update with administrator rights' }),
          h('p', { text: 'Windows asks for permission. The device may stop briefly while the driver changes, and some drivers need a restart. Roll back in Device Manager if it misbehaves.' })))),
      confirmText: 'Update driver',
    });
    if (ok) enqueue('/api/update', { source: p.source, id: p.id }, `Update ${p.name}`, () => [packageKey(p)]);
    return;
  }
  const { running } = await inUse(p);
  if (running?.length) {
    const ok = await confirmDialog({
      title: `Update ${p.name}?`,
      body: h('div', {}, h('p', {}, h('span', { class: 'mono', text: `${p.installed} → ${p.latest}` })), runningNotice(running, 'update')),
      confirmText: 'Update anyway',
    });
    if (!ok) return;
  }
  enqueue('/api/update', { source: p.source, id: p.id }, `Update ${p.name}`, () => [packageKey(p)]);
}

async function updateAll(source) {
  const updates = state.results.filter(r => (!source || r.source === source) && canUpdateAll(r.source)).flatMap(r => r.packages.filter(p => p.updateAvailable));
  if (!updates.length) return;
  const ok = await confirmDialog({
    title: `Update ${updates.length} package${updates.length === 1 ? '' : 's'}?`,
    body: h('ul', { class: 'confirm-list' }, updates.map(p => h('li', {},
      h('span', { class: `source-chip xs src-${p.source}`, text: p.source }),
      h('span', { class: 'name', text: p.name }),
      h('span', { class: 'mono muted small push', text: `${p.installed} → ${p.latest}` }),
      p.pinned ? h('span', { class: 'pill pin xs', title: 'winget skips pinned packages' }, 'skipped, pinned') : null))),
    confirmText: 'Update all',
  });
  if (ok) enqueue('/api/update-all', { source: source ?? null }, source ? `Update all ${source}` : 'Update all',
    jobSource => updates.filter(p => p.source === jobSource && !p.pinned).map(packageKey));
}

async function uninstall(p) {
  const { running, protectedReason } = await inUse(p);
  const ok = await confirmDialog({
    title: `Delete ${p.name}?`,
    danger: true,
    body: h('div', {},
      h('p', {}, 'This runs ', h('code', { text: `${p.source} uninstall` }), ` for ${p.name} ${p.installed}.${p.source === 'winget' || p.source === 'msstore' ? ' Apps that depend on it may stop working.' : ''}`),
      p.location ? h('div', { class: 'path-box' }, h('code', { class: 'mono', text: p.location })) : null,
      runningNotice(running, 'uninstall')),
    confirmText: 'Delete',
    requireText: p.source === 'winget' || p.source === 'msstore' ? p.id : null,
    blockedReason: protectedReason,
  });
  if (!ok) return;
  enqueue('/api/uninstall', { source: p.source, id: p.id }, `Delete ${p.name}`);
  closeDrawer();
}

function finishPending(p) {
  enqueue('/api/finish-pending', { source: p.source, id: p.id }, `Finish pending files for ${p.name}`);
}

function pin(p, pinned) {
  enqueue('/api/pin', { id: p.id, pinned }, `${pinned ? 'Pin' : 'Unpin'} ${p.name}`);
}

async function openFolder(p) {
  try { await api('/api/open-folder', { source: p.source, id: p.id }); }
  catch (e) { toast(e.message, 'error'); }
}

function paletteItems() {
  const commands = [
    { label: 'Check for updates', hint: 'Refresh', icon: 'refresh', run: () => loadPackages(true) },
    { label: 'Update all', hint: 'Every source', icon: 'update', run: () => updateAll(null) },
    { label: 'Show all packages', icon: 'layers', run: () => setView('all') },
    { label: 'Show history', icon: 'history', run: () => setView('history') },
    { label: 'Open settings', icon: 'settings', run: () => setView('settings') },
    { label: 'Install a package…', icon: 'plus', run: openInstall },
    { label: 'Export package list', icon: 'download', run: exportList },
    { label: 'Import package list…', icon: 'upload', run: importList },
    { label: 'Find unmanaged tools and check PATH', icon: 'search', run: () => setView('tools') },
    { label: 'Only packages with updates', icon: 'update', run: () => setFilter('updates') },
    { label: 'Toggle console', icon: 'terminal', run: toggleConsole },
    { label: 'Switch light / dark theme', icon: 'sun', run: toggleTheme },
    { label: 'Switch 12 / 24-hour clock', icon: 'clock', run: () => setClock(clockFormat() === '12' ? '24' : '12') },
    ...state.results.map(r => ({ label: `Go to ${SOURCE_LABELS[r.source] ?? r.source}`, hint: `${r.packages.length} packages`, icon: r.source, run: () => setView(r.source) })),
  ];
  const packages = allPackages().map(p => ({
    label: p.name,
    hint: `${p.source} · ${p.installed}${p.updateAvailable ? ` → ${p.latest}` : ''}`,
    icon: p.source,
    run: () => { setView(p.source); openDetails(p); },
  }));
  return [...commands, ...packages];
}

function openInstall() {
  openInstallDialog({
    sources: state.results.filter(r => !r.notInstalled && !r.error).map(r => r.source),
    findPackage: (source, id) => state.results.find(r => r.source === source)?.packages.some(p => p.id.toLowerCase() === id.toLowerCase()),
    enqueue,
  });
}

function setFilter(filter) {
  state.filter = filter;
  localStorage.setItem('uc.filter', filter);
  render();
}

function setClock(format) {
  setClockFormat(format);
  render();
  const key = drawerKey();
  if (key) {
    const [source, ...rest] = key.split('/');
    const p = findPackage(source, rest.join('/'));
    if (p) openDrawer(p);
  }
}

function toggleTheme() {
  const next = document.documentElement.dataset.theme === 'light' ? 'dark' : 'light';
  document.documentElement.dataset.theme = next;
  localStorage.setItem('uc.theme', next);
  $('themeToggle').replaceChildren(icon(next === 'light' ? 'moon' : 'sun'), h('span', { text: next === 'light' ? 'Dark theme' : 'Light theme' }));
  updateBadge();
}

let lastBadge = -1;
function updateBadge(count = allPackages().filter(p => p.updateAvailable && !p.pinned).length) {
  document.title = count ? `(${count}) Update Center` : 'Update Center';
  const canvas = document.createElement('canvas');
  canvas.width = canvas.height = 64;
  const ctx = canvas.getContext('2d');
  ctx.fillStyle = '#22C55E';
  ctx.beginPath(); ctx.roundRect(4, 4, 56, 56, 14); ctx.fill();
  ctx.strokeStyle = '#052E16'; ctx.lineWidth = 7; ctx.lineCap = 'round'; ctx.lineJoin = 'round';
  ctx.beginPath(); ctx.moveTo(32, 46); ctx.lineTo(32, 18); ctx.moveTo(20, 30); ctx.lineTo(32, 18); ctx.lineTo(44, 30); ctx.stroke();
  if (count) {
    ctx.fillStyle = '#EF4444';
    ctx.beginPath(); ctx.arc(46, 18, 17, 0, Math.PI * 2); ctx.fill();
    ctx.fillStyle = '#fff'; ctx.font = 'bold 24px Segoe UI, sans-serif'; ctx.textAlign = 'center'; ctx.textBaseline = 'middle';
    ctx.fillText(count > 9 ? '9+' : String(count), 46, 19);
  }
  if (count !== lastBadge) {
    $('favicon').href = canvas.toDataURL();
    lastBadge = count;
  }
}

async function pollStatus() {
  try {
    const status = await api('/api/status');
    if (!jobs.running && !state.loading && status.loaded && status.checkedAt && status.checkedAt !== state.checkedAt) {
      await loadPackages(false);
    } else {
      updateBadge(status.updates);
      renderStats();
    }
  } catch {
  }
}

function initShell() {
  const theme = localStorage.getItem('uc.theme') ?? 'dark';
  document.documentElement.dataset.theme = theme === 'light' ? 'dark' : 'light';
  toggleTheme();

  $('refresh').replaceChildren(icon('refresh'), h('span', { text: 'Check now' }));
  $('installOpen').replaceChildren(icon('plus'), h('span', { text: 'Install' }));
  $('installOpen').addEventListener('click', openInstall);
  $('updateAll').replaceChildren(icon('update'), h('span', { text: 'Update all' }));
  $('paletteOpen').prepend(icon('command'));
  $('searchIcon').replaceWith(icon('search', 'search-icon'));
  $('brandIcon').replaceWith(icon('logo', 'brand-icon'));
  $('drawerClose').replaceChildren(icon('x'));
  $('consoleIcon').replaceWith(icon('terminal'));
  $('consoleChevron').replaceWith(icon('chevron', 'chevron'));
  $('consoleClear').replaceChildren(h('span', { text: 'Clear' }));
  for (const b of document.querySelectorAll('[data-layout]')) b.prepend(icon(b.dataset.layout === 'table' ? 'list' : 'grid'));

  $('refresh').addEventListener('click', () => loadPackages(true));
  $('updateAll').addEventListener('click', () => updateAll(state.view === 'all' ? null : state.view));
  $('themeToggle').addEventListener('click', toggleTheme);
  $('paletteOpen').addEventListener('click', () => openPalette(paletteItems));
  $('search').addEventListener('input', e => { state.search = e.target.value.trim().toLowerCase(); renderContent(); });
  for (const b of document.querySelectorAll('[data-filter]')) b.addEventListener('click', () => setFilter(b.dataset.filter));
  $('clockIcon').replaceWith(icon('clock', 'clock-icon'));
  for (const b of document.querySelectorAll('[data-clock]')) b.addEventListener('click', () => setClock(b.dataset.clock));
  for (const b of document.querySelectorAll('[data-layout]')) b.addEventListener('click', () => {
    state.layout = b.dataset.layout;
    localStorage.setItem('uc.layout', state.layout);
    render();
  });

  document.addEventListener('keydown', e => {
    const typing = e.target.closest('input, textarea, select');
    if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') { e.preventDefault(); openPalette(paletteItems); }
    else if (e.key === '/' && !typing) { e.preventDefault(); $('search').focus(); }
    else if (e.key === 'Escape' && drawerKey() && !document.querySelector('.backdrop')) { closeDrawer(); }
  });

  window.addEventListener('hashchange', () => setView(location.hash.replace(/^#\/?/, '') || 'all'));
  state.view = location.hash.replace(/^#\/?/, '') || 'all';
}

initShell();
initTools({ enqueue });
initImportExport({ enqueue });
initConsole();
initDrawer({
  busy: () => jobs.running,
  updateControl: p => updateControl(p, { small: false }),
  uninstall,
  pin,
  finishPending,
  toast,
  onSettingsChanged: () => render(),
  openFolder,
  find: findPackage,
  history: () => loadHistory(false),
  onClose: () => render(),
});
jobs.onChange(() => {
  render();
  for (const b of document.querySelectorAll('#drawer [data-busy]')) b.disabled = jobs.running;
  const slot = document.querySelector('#drawer [data-update-slot]');
  const [source, ...rest] = drawerKey()?.split('/') ?? [];
  const p = slot && source ? findPackage(source, rest.join('/')) : null;
  if (p) slot.replaceChildren(updateControl(p, { small: false }));
});
jobs.onJobDone = async job => {
  if (!await loadPackages(false)) return null;
  return new Map([...job.packages].map(key => {
    const [source, ...rest] = key.split('/');
    return [key, findPackage(source, rest.join('/'))?.updateAvailable ? 'failed' : 'succeeded'];
  }));
};
jobs.onIdle = async () => {
  await loadHistory(true);
  if (state.view === 'history') render();
  if (state.view === 'tools') loadTools(true).then(render).catch(() => {});
  const key = drawerKey();
  if (key) {
    const [source, ...rest] = key.split('/');
    const p = findPackage(source, rest.join('/'));
    if (p) openDrawer(p); else closeDrawer();
  }
};

if (state.view === 'history') loadHistory(true).then(render);
loadSettings().then(render).catch(() => {});
loadPackages(false);
setInterval(pollStatus, 60_000);
setInterval(renderStats, 30_000);
