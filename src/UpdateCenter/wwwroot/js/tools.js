import { api, h, button, toast, shortPath, formatBytes, dateTime } from './lib.js';
import { icon } from './icons.js';
import { openDialog, confirmDialog } from './dialogs.js';
import { saveSettings, loadSettings, currentSettings, switchControl } from './settings.js';

let tools = null;
let health = null;
let loading = null;
let rerender = () => {};
let enqueueJob = () => {};
const selected = { User: new Set(), Machine: new Set() };

export function initTools({ enqueue }) {
  enqueueJob = enqueue;
}

export function loadTools(force = false) {
  if (tools && health && !force) return Promise.resolve();
  if (loading && !force) return loading;
  // A forced load waits for one in flight and then asks again: that one may have scanned PATH before a file moved.
  const load = (loading ?? Promise.resolve()).catch(() => {})
    .then(() => Promise.all([api('/api/tools'), api('/api/path-health')]))
    .then(([t, p]) => {
      tools = t;
      health = p;
      preselect();
      lookUpPending();
    })
    .finally(() => { if (loading === load) loading = null; });
  loading = load;
  return load;
}

export function renderTools(onChange) {
  rerender = onChange;
  if (!tools || !health) {
    loadTools().then(rerender).catch(e => toast(e.message, 'error'));
    return h('div', { class: 'loading-block' }, ...Array.from({ length: 6 }, () => h('div', { class: 'skeleton row' })));
  }
  return h('div', { class: 'settings tools' }, toolsCard(), pathCard());
}

function lookUpPending() {
  for (const entry of tools.filter(t => !t.lookedUp)) {
    entry.looking = true;
    api(`/api/tools/lookup?name=${encodeURIComponent(entry.tool.name)}`)
      .then(r => { entry.match = r.match; })
      .catch(() => { entry.match = null; })
      .finally(() => { entry.looking = false; entry.lookedUp = true; rerender(); });
  }
}

function toolsCard() {
  const unmanaged = tools.filter(t => t.tool.kind === 'unmanaged');
  const installer = tools.filter(t => t.tool.kind === 'installer');
  return h('section', { class: 'settings-card' },
    h('h2', {}, icon('search'), h('span', { text: 'Unmanaged tools on PATH' })),
    h('p', { text: 'Programs on PATH that no package manager here knows about, usually copied by hand or installed by a script. Where winget has the same tool, install it from winget and move the old copy to the Recycle Bin.' }),
    unmanaged.length
      ? h('div', { class: 'table-wrap' }, h('table', { class: 'grid' },
        h('thead', {}, h('tr', {}, h('th', { text: 'Tool' }), h('th', { text: 'Version' }), h('th', { text: 'winget' }), h('th', { class: 'col-actions' }, h('span', { class: 'sr-only', text: 'Actions' })))),
        h('tbody', {}, byFolder(unmanaged).flatMap(([folder, entries]) => [
          h('tr', { class: 'group-row' }, h('td', { colspan: 4 },
            h('div', { class: 'group-head' },
              icon('folder'),
              h('span', { class: 'mono small', title: folder, text: folder }),
              h('span', { class: 'muted small', text: `${entries.length} program${entries.length === 1 ? '' : 's'}` })))),
          ...entries.map(toolRow),
        ]))))
      : h('p', { class: 'muted', text: 'Every program on PATH belongs to a package manager or an installer.' }),
    installer.length
      ? h('details', { class: 'tool-group' },
        h('summary', { text: `Installed by their own installer (${installer.length})` }),
        h('ul', { class: 'key-list' }, installer.map(t => h('li', {},
          h('span', { class: 'mono', text: t.tool.name }),
          h('span', { class: 'muted small', text: t.tool.installedBy }),
          h('span', { class: 'muted small mono push', title: t.tool.path, text: shortPath(t.tool.folder) })))))
      : null,
    ignoredList());
}

function toolRow(entry) {
  const { tool, match } = entry;
  const wingetCell = entry.looking || !entry.lookedUp
    ? h('span', { class: 'muted small' }, icon('loader', 'spin'), ' Searching winget')
    : match
      ? h('span', {}, h('span', { class: 'mono', text: match.id }), match.version ? h('span', { class: 'muted small', text: ` ${match.version}` }) : null,
        match.installed ? h('span', { class: 'pill ok xs' }, icon('check'), 'installed') : null)
      : h('span', { class: 'muted small', text: 'No winget package' });

  return h('tr', {},
    h('td', {},
      h('div', { class: 'pkg-name' }, h('span', { class: 'name mono', title: tool.path, text: tool.name })),
      tool.productName ? h('div', { class: 'pkg-id', text: tool.productName }) : null),
    h('td', { class: 'mono version' },
      h('span', { class: 'tool-version', title: tool.productVersion ?? '', text: tool.productVersion ?? '—' }),
      tool.sizeBytes ? h('div', { class: 'muted small', text: formatBytes(tool.sizeBytes) }) : null),
    h('td', {}, wingetCell),
    h('td', { class: 'col-actions' }, h('div', { class: 'row-actions' },
      match && !match.installed && wingetIsOlder(entry)
        ? h('span', { class: 'pill warn xs', title: `winget has ${match.version}, older than the ${tool.productVersion} here. Installing it would put an older copy on PATH.` }, icon('alert'), 'winget is older')
        : null,
      match && !match.installed ? button('Install with winget', { iconName: 'update', kind: wingetIsOlder(entry) ? '' : 'btn-primary', small: true, onClick: () => installMatch(entry) }) : null,
      match?.installed ? button('Move old copy to Recycle Bin', { iconName: 'trash', small: true, onClick: () => recycle(entry) }) : null,
      button('Ignore', { kind: 'btn-ghost', small: true, title: `Stop listing ${tool.name}`, onClick: () => ignore(tool.name) }))));
}

function byFolder(entries) {
  const groups = new Map();
  for (const entry of entries) {
    const key = entry.tool.folder;
    if (!groups.has(key)) groups.set(key, []);
    groups.get(key).push(entry);
  }
  return [...groups];
}

function ignoredList() {
  const ignored = currentSettings()?.ignoredTools ?? [];
  if (!ignored.length) return null;
  return h('details', { class: 'tool-group' },
    h('summary', { text: `Ignored (${ignored.length})` }),
    h('ul', { class: 'key-list' }, ignored.map(name => h('li', {},
      h('span', { class: 'mono', text: name }),
      button('Show again', { kind: 'btn-ghost push', small: true, onClick: () => unignore(name) })))));
}

// Only plain dotted numbers compare; anything else (a commit hash, "1.2-beta") gives no warning.
function compareVersions(a, b) {
  const parse = v => {
    const text = (v ?? '').trim().replace(/\s*,\s*/g, '.').split(' ')[0];
    return /^\d+(\.\d+)*$/.test(text) ? text.split('.').map(Number) : null;
  };
  const left = parse(a), right = parse(b);
  if (!left || !right) return null;
  for (let i = 0; i < Math.max(left.length, right.length); i++) {
    const diff = (left[i] ?? 0) - (right[i] ?? 0);
    if (diff) return Math.sign(diff);
  }
  return 0;
}

function wingetIsOlder({ tool, match }) {
  return compareVersions(match?.version, tool.productVersion) === -1;
}

async function installMatch(entry) {
  const { tool, match } = entry;
  const older = wingetIsOlder(entry);
  let replace = !older;
  const ok = await confirmDialog({
    title: `Install ${match.name} with winget?`,
    body: h('div', { class: 'stack' },
      older ? h('div', { class: 'callout warn' }, icon('alert'),
        h('span', { text: `winget has ${match.version}, older than the ${tool.productVersion} at ${tool.path}. If that copy updates itself, keep it and choose Ignore instead.` })) : null,
      h('p', {}, 'This runs ', h('code', { text: `winget install --id ${match.id} --exact` }), '.'),
      h('div', { class: 'path-box' }, h('code', { class: 'mono', text: tool.path })),
      switchControl('Then move this copy to the Recycle Bin', replace, on => { replace = on; }),
      h('p', { class: 'muted', text: 'The old copy is moved only if the install succeeds, and you can restore it from the Recycle Bin. Otherwise both copies stay on PATH and whichever folder comes first wins.' })),
    confirmText: 'Install',
  });
  if (!ok) return;
  const [done] = await enqueueJob('/api/install', { source: 'winget', id: match.id }, `Install ${match.name}`) ?? [];
  if (replace && done?.state === 'succeeded') await recycleNow(entry);
}

async function recycle(entry) {
  const ok = await confirmDialog({
    title: `Move ${entry.tool.name} to the Recycle Bin?`,
    body: h('div', { class: 'stack' },
      h('div', { class: 'path-box' }, h('code', { class: 'mono', text: entry.tool.path })),
      h('p', { class: 'muted', text: `${entry.match.id} is installed with winget, so the command keeps working from there. You can restore the file from the Recycle Bin.` })),
    confirmText: 'Move to Recycle Bin',
    danger: true,
  });
  if (ok) await recycleNow(entry);
}

async function recycleNow(entry) {
  try {
    await api('/api/tools/recycle', { path: entry.tool.path });
    toast(`${entry.tool.name} moved to the Recycle Bin`, 'success');
    await loadTools(true);
    rerender();
  } catch (e) { toast(e.message, 'error'); }
}

async function ignore(name) {
  await loadSettings();
  const ignored = [...(currentSettings()?.ignoredTools ?? []), name];
  try {
    await saveSettings({ ignoredTools: ignored });
    tools = tools.filter(t => t.tool.name.toLowerCase() !== name.toLowerCase());
    rerender();
  } catch (e) { toast(e.message, 'error'); }
}

async function unignore(name) {
  const ignored = (currentSettings()?.ignoredTools ?? []).filter(n => n.toLowerCase() !== name.toLowerCase());
  try {
    await saveSettings({ ignoredTools: ignored });
    await loadTools(true);
    rerender();
  } catch (e) { toast(e.message, 'error'); }
}

const PRESELECT = new Set(['missing', 'duplicate', 'empty']);
const ISSUE_TONES = { missing: 'danger', duplicate: 'warn', 'duplicate-across': 'warn', empty: 'warn', shadowed: 'info' };
const ISSUE_LABELS = { missing: 'missing', duplicate: 'duplicate', 'duplicate-across': 'also in Machine', empty: 'empty', shadowed: 'shadows' };

function issuesFor(scope, index) {
  return health.issues.filter(i => i.scope === scope && i.index === index);
}

function preselect() {
  for (const scope of ['User', 'Machine']) {
    selected[scope] = new Set(health.issues.filter(i => i.scope === scope && PRESELECT.has(i.kind)).map(i => i.index));
  }
}

function pathCard() {
  const problems = health.issues.filter(i => i.kind !== 'shadowed').length;
  return h('section', { class: 'settings-card' },
    h('h2', {}, icon('alert'), h('span', { text: 'PATH health' })),
    h('p', { text: problems
      ? `${problems} entr${problems === 1 ? 'y needs' : 'ies need'} attention. Missing and duplicate entries are selected; fixing writes a backup first.`
      : 'No missing or duplicate entries.' }),
    scopeList('Machine', 'Machine PATH (searched first, needs administrator rights to change)'),
    scopeList('User', 'User PATH'),
    h('div', { class: 'drawer-actions' },
      button(`Restore a backup${health.backups.length ? ` (${health.backups.length})` : ''}`, { iconName: 'history', disabled: !health.backups.length, onClick: restoreDialog })));
}

function scopeList(scope, title) {
  const entries = health.entries.filter(e => e.scope === scope);
  const chosen = selected[scope];
  const list = h('div', { class: 'checklist path-list' }, entries.map(entry => {
    const issues = issuesFor(scope, entry.index);
    const box = h('input', { type: 'checkbox', checked: chosen.has(entry.index) || null, 'aria-label': `Remove entry ${entry.index + 1}` });
    box.addEventListener('change', () => { if (box.checked) chosen.add(entry.index); else chosen.delete(entry.index); rerender(); });
    return h('label', { class: issues.some(i => i.kind !== 'shadowed') ? 'has-issue' : '' },
      box,
      h('span', { class: 'muted small mono path-index', text: String(entry.index + 1) }),
      h('span', { class: 'mono small path-raw', title: entry.expanded !== entry.raw ? entry.expanded : null, text: entry.raw || '(empty)' }),
      h('span', { class: 'path-pills' }, issues.map(i => h('span', { class: `pill xs ${ISSUE_TONES[i.kind] ?? ''}`, title: i.message, text: ISSUE_LABELS[i.kind] ?? i.kind }))));
  }));
  return h('div', { class: 'stack path-scope' },
    h('div', { class: 'settings-row' },
      h('h3', { class: 'path-scope-title', text: title }),
      button(`Remove selected (${chosen.size})`, { iconName: 'trash', small: true, kind: chosen.size ? 'btn-danger' : '', disabled: !chosen.size, onClick: () => fixScope(scope) })),
    entries.length ? list : h('p', { class: 'muted', text: 'Empty.' }));
}

async function fixScope(scope) {
  const remove = [...selected[scope]].sort((a, b) => a - b);
  const raw = scope === 'User' ? health.user : health.machine;
  const parts = raw.split(';');
  const kept = parts.filter((_, i) => !selected[scope].has(i));
  const ok = await confirmDialog({
    title: `Remove ${remove.length} ${scope} PATH entr${remove.length === 1 ? 'y' : 'ies'}?`,
    body: h('div', { class: 'stack' },
      h('p', { text: `Before: ${parts.length} entries. After: ${kept.length}. A backup of the current value is saved first, and Restore a backup puts it back.` }),
      h('ul', { class: 'pending-list' }, remove.map(i => h('li', { class: 'mono small' }, h('span', { class: 'muted', text: `${i + 1}.` }), h('span', { text: parts[i] || '(empty)' })))),
      scope === 'Machine' ? h('div', { class: 'callout info' }, icon('shield'), h('span', { text: 'The Machine PATH needs administrator rights, so Windows asks for permission.' })) : null,
      h('p', { class: 'muted small', text: 'Programs already running keep their old PATH. New terminals and programs see the change.' })),
    confirmText: 'Remove',
    danger: true,
  });
  if (ok) enqueueJob('/api/path-fix', { scope, raw, removeIndexes: remove }, `Clean up the ${scope} PATH`);
}

async function restoreDialog() {
  let pick = () => {};
  const choice = await openDialog({
    title: 'Restore a PATH backup',
    iconName: 'history',
    body: h('div', { class: 'stack' },
      h('p', { class: 'muted', text: 'Restoring saves the current value as a new backup first.' }),
      h('ul', { class: 'key-list' }, health.backups.map(b => h('li', {},
        h('span', { class: 'pill xs', text: b.scope }),
        h('span', { text: dateTime(b.at) }),
        h('span', { class: 'muted small', text: `${b.entries} entries` }),
        button('Restore', { kind: 'push', small: true, onClick: () => pick(b) }))))),
    actions: [{ label: 'Close', value: 'close' }],
    setup: ({ close }) => { pick = close; },
  });
  if (choice?.name) enqueueJob('/api/path-restore', { scope: choice.scope, backup: choice.name }, `Restore the ${choice.scope} PATH`);
}
