import { api, h, button, safeUrl, formatBytes, copyText, dateTime, SOURCE_LABELS } from './lib.js';
import { icon } from './icons.js';
import { currentSettings, setCurrentSettings, switchControl } from './settings.js';

let actions = null;
let currentKey = null;
let requestId = 0;

export function initDrawer(handlers) {
  actions = handlers;
  document.getElementById('drawerClose').addEventListener('click', closeDrawer);
}

export const drawerKey = () => currentKey;

export function closeDrawer() {
  currentKey = null;
  document.getElementById('drawer').classList.remove('open');
  document.getElementById('drawer').setAttribute('aria-hidden', 'true');
  actions?.onClose?.();
}

export async function openDrawer(pkg) {
  currentKey = `${pkg.source}/${pkg.id}`;
  const drawer = document.getElementById('drawer');
  drawer.classList.add('open');
  drawer.setAttribute('aria-hidden', 'false');
  const body = document.getElementById('drawerBody');
  const mine = ++requestId;

  renderHeader(pkg);
  body.replaceChildren(...summary(pkg), loadingSection());
  document.getElementById('drawerClose').focus({ preventScroll: true });

  try {
    const [details, history] = await Promise.all([
      api(`/api/details?source=${encodeURIComponent(pkg.source)}&id=${encodeURIComponent(pkg.id)}`),
      actions.history(),
    ]);
    if (mine !== requestId) return;
    body.replaceChildren(...summary(pkg, details), ...sections(pkg, details, history));
  } catch (e) {
    if (mine !== requestId) return;
    body.replaceChildren(...summary(pkg), h('div', { class: 'callout danger' }, icon('alert'), h('span', { text: e.message })));
  }
}

function renderHeader(pkg) {
  const head = document.getElementById('drawerHead');
  head.replaceChildren(...[
    h('span', { class: `source-chip src-${pkg.source}` }, icon(pkg.source), SOURCE_LABELS[pkg.source] ?? pkg.source),
    h('h2', { id: 'drawerTitle', text: pkg.name }),
    pkg.id !== pkg.name ? h('div', { class: 'mono muted small', text: pkg.id }) : null,
  ].filter(Boolean));
}

function summary(pkg, details) {
  const versions = h('div', { class: 'version-block' },
    h('div', {}, h('div', { class: 'label', text: 'Installed' }), h('div', { class: 'mono big', text: pkg.installed || '—' })),
    pkg.updateAvailable ? icon('arrow', 'muted') : null,
    pkg.updateAvailable ? h('div', {}, h('div', { class: 'label', text: 'Latest' }), h('div', { class: `mono big ${pkg.pinned ? '' : 'accent'}`, text: pkg.latest }))
      : pkg.versionUnknown && pkg.latest ? h('div', {}, h('div', { class: 'label', text: 'Offered' }), h('div', { class: 'mono big', text: pkg.latest }))
      : pkg.versionUnknown ? null
      : pkg.latest ? h('span', { class: 'pill ok' }, icon('check'), 'Up to date')
      : h('span', { class: 'pill', title: 'The latest version could not be checked.' }, icon('info'), 'Latest unknown'));

  const buttons = h('div', { class: 'drawer-actions' },
    !pkg.pinned && (pkg.updateAvailable || (pkg.versionUnknown && pkg.latest)) ? h('span', { class: 'update-slot', 'data-update-slot': '' }, actions.updateControl(pkg)) : null,
    pkg.location ? button('Open folder', { iconName: 'folder', onClick: () => actions.openFolder(pkg) }) : null,
    pkg.location ? button('Copy path', { iconName: 'copy', onClick: () => copyText(pkg.location) }) : null,
    pkg.source === 'winget' ? busy(button(pkg.pinned ? 'Unpin' : 'Pin', { iconName: 'pin', disabled: actions.busy(), onClick: () => actions.pin(pkg, !pkg.pinned) })) : null);

  const badges = h('div', { class: 'badges' },
    pkg.pinned ? h('span', { class: 'pill pin' }, icon('pin'), 'Pinned') : null,
    pkg.restartPending ? h('span', { class: 'pill warn' }, icon('refresh'), 'Restart needed') : null,
    details?.running?.length ? h('span', { class: 'pill warn' }, icon('activity'), 'Running now') : null,
    details?.protectedReason ? h('span', { class: 'pill info' }, icon('shield'), 'Protected') : null);

  const pinned = pkg.pinned && (pkg.updateAvailable || pkg.latest && pkg.versionUnknown)
    ? h('div', { class: 'callout info' }, icon('pin'), h('span', { text: `Pinned, so ${pkg.latest} is not installed and is not counted as an update. Unpin to update it.` }))
    : null;

  const unknown = pkg.versionUnknown && !pinned
    ? h('div', { class: 'callout info' }, icon('info'), h('span', { text: pkg.latest
      ? `This app's installer did not record its version, so winget cannot tell whether ${pkg.latest} is newer. It is not counted as an update. Update anyway reinstalls ${pkg.latest}; the version may still show as unknown afterwards.`
      : "This app's installer did not record its version, so winget cannot compare it." }))
    : null;

  return [versions, badges, pinned, unknown, buttons, autoUpdateControl(pkg, details)].filter(Boolean);
}

function autoUpdateControl(pkg, details) {
  // The background check only installs real updates, which an unknown version never has.
  if (!details || details.protectedReason || pkg.pinned || pkg.versionUnknown) return null;
  const enabled = (currentSettings()?.autoUpdate ?? []).some(k => k.toLowerCase() === `${pkg.source}/${pkg.id}`.toLowerCase());
  return h('div', { class: 'auto-update' },
    switchControl('Update automatically', enabled, async on => {
      try {
        setCurrentSettings(await api('/api/auto-update', { source: pkg.source, id: pkg.id, enabled: on }));
        actions.onSettingsChanged?.();
      } catch (e) {
        actions.toast?.(e.message, 'error');
      }
    }),
    h('p', { class: 'muted small', text: 'The background check installs new versions of this package by itself, unless one of its programs is running.' }));
}

function busy(node) {
  node.dataset.busy = '1';
  return node;
}

function loadingSection() {
  return h('div', { class: 'section' }, h('div', { class: 'skeleton' }), h('div', { class: 'skeleton short' }), h('div', { class: 'skeleton' }));
}

function section(title, ...content) {
  return h('section', { class: 'section' }, h('h3', { text: title }), ...content);
}

function fact(label, value) {
  return value === null || value === undefined || value === '' ? null : h('div', { class: 'fact' }, h('dt', { text: label }), h('dd', {}, value));
}

function link(url, text) {
  const safe = safeUrl(url);
  return safe ? h('a', { href: safe, target: '_blank', rel: 'noopener noreferrer', class: 'link' }, h('span', { text: text ?? new URL(safe).host }), icon('external')) : null;
}

function packageChips(source, ids, emptyText) {
  if (!ids?.length) return h('p', { class: 'muted', text: emptyText });
  return h('div', { class: 'chips' }, ids.map(id => {
    const installed = actions.find(source, id);
    return installed
      ? h('button', { type: 'button', class: 'chip chip-link', title: `Open ${installed.name}`, onClick: () => openDrawer(installed) }, h('span', { text: installed.name }))
      : h('span', { class: 'chip', text: id });
  }));
}

function plainChips(ids, emptyText) {
  if (!ids?.length) return h('p', { class: 'muted', text: emptyText });
  return h('div', { class: 'chips' }, ids.map(id => h('span', { class: 'chip', text: id })));
}

function sections(pkg, details, history) {
  const meta = details.metadata ?? {};
  const pathState = details.onPath === true ? h('span', { class: 'pill ok' }, icon('check'), 'On PATH')
    : details.onPath === false ? h('span', { class: 'pill' }, 'Not on PATH') : null;

  const location = section('Location',
    details.location
      ? h('div', { class: 'path-box' }, h('code', { class: 'mono', text: details.location }),
        button('', { iconName: 'copy', title: 'Copy path', small: true, onClick: () => copyText(details.location) }))
      : h('p', { class: 'muted', text: 'The package manager does not report a folder for this package.' }),
    h('dl', { class: 'facts' },
      fact('Size on disk', formatBytes(details.sizeBytes)),
      fact('PATH', pathState)));

  const about = section('About',
    meta.description ? h('p', { class: 'description', text: meta.description }) : null,
    h('dl', { class: 'facts' },
      fact('Publisher', meta.publisher),
      fact('License', meta.license),
      fact('Homepage', meta.homepage ? link(meta.homepage) : null),
      fact('Release notes', meta.releaseNotesUrl ? link(meta.releaseNotesUrl, 'View changelog') : null)),
    !meta.description && !meta.publisher && !meta.license && !meta.homepage ? h('p', { class: 'muted', text: 'No metadata found.' }) : null);

  const shared = pkg.source === 'winget';
  const usage = section('Usage',
    h('h4', { text: 'Commands it provides' }),
    details.commands?.length
      ? h('div', { class: 'chips' }, details.commands.map(c => h('code', { class: 'chip mono', text: c })))
      : h('p', { class: 'muted', text: 'None reported.' }),
    h('h4', { text: shared ? 'Depends on' : 'Declared dependencies' }),
    shared ? null : h('p', { class: 'muted small', text: 'Bundled inside this package, not separate installs.' }),
    shared ? packageChips(pkg.source, meta.dependencies, 'No dependencies.') : plainChips(meta.dependencies, 'No dependencies.'),
    shared ? h('h4', { text: 'Used by installed winget packages' }) : null,
    !shared ? null : details.usedByComplete
      ? packageChips(pkg.source, details.usedBy, 'Nothing installed depends on it.')
      : h('p', { class: 'muted' }, icon('loader', 'spin'), ' Still indexing dependencies, open this panel again in a moment.'),
    h('h4', { text: 'Running now' }),
    details.running?.length
      ? h('ul', { class: 'process-list' }, details.running.map(p =>
        h('li', {}, icon('activity'), h('span', { class: 'mono', text: `${p.name}` }), h('span', { class: 'muted mono small', text: `PID ${p.pid}` }))))
      : h('p', { class: 'muted', text: pkg.source === 'npm' ? 'Not tracked: npm tools run as node.exe.' : details.location ? 'Not running.' : 'Unknown, no folder reported.' }));

  return [pendingSection(pkg, details), location, about, usage, historySection(pkg, history), dangerSection(pkg, details)].filter(Boolean);
}

function pendingSection(pkg, details) {
  const files = details.pendingFiles ?? [];
  if (!files.length) return null;
  const running = details.running?.length > 0;
  return section('Waiting for restart',
    h('p', { class: 'muted small', text: 'The update could not replace these files because they were in use. Windows replaces them at the next restart, or you can finish now.' }),
    h('ul', { class: 'pending-list' }, files.map(f => h('li', { class: 'mono small' },
      h('span', { text: shortName(f.source) }),
      icon('arrow', 'muted'),
      h('span', { text: f.target ? shortName(f.target) : 'deleted' })))),
    running
      ? h('div', { class: 'callout warn' }, icon('activity'), h('span', { text: `Close ${[...new Set(details.running.map(r => r.name))].join(', ')} first.` }))
      : null,
    h('div', { class: 'drawer-actions' },
      busy(button('Finish now', { iconName: 'refresh', kind: 'btn-primary', disabled: running || actions.busy(), onClick: () => actions.finishPending(pkg) }))));
}

function shortName(path) {
  return path.split('\\').slice(-2).join('\\');
}

function historySection(pkg, history) {
  const mine = history.filter(e => e.source === pkg.source && e.packageId?.toLowerCase() === pkg.id.toLowerCase()).slice(0, 8);
  return section('History',
    mine.length
      ? h('ul', { class: 'mini-history' }, mine.map(e => h('li', {},
        h('span', { class: `status-dot ${e.succeeded ? 'ok' : 'fail'}` }),
        h('span', { text: actionLabel(e.action) }),
        e.fromVersion || e.toVersion ? h('span', { class: 'mono muted small', text: [e.fromVersion, e.toVersion].filter(Boolean).join(' → ') }) : null,
        h('span', { class: 'muted small push', text: dateTime(e.at) }))))
      : h('p', { class: 'muted', text: 'No changes made from Update Center yet.' }));
}

function dangerSection(pkg, details) {
  return section('Danger zone',
    details.protectedReason
      ? h('div', { class: 'callout info' }, icon('shield'), h('span', { text: `Delete is disabled. ${details.protectedReason}` }))
      : h('div', { class: 'danger-row' },
        h('div', {}, h('strong', { text: 'Delete this package' }), h('p', { class: 'muted small', text: `Runs the ${pkg.source} uninstall command.` })),
        busy(button('Delete', { iconName: 'trash', kind: 'btn-danger', disabled: actions.busy(), onClick: () => actions.uninstall(pkg) }))));
}

export function actionLabel(action) {
  return { update: 'Updated', 'update-all': 'Updated all', uninstall: 'Deleted', pin: 'Pinned', unpin: 'Unpinned', 'finish-pending': 'Finished pending files', 'auto-update': 'Updated automatically', import: 'Imported', 'path-fix': 'Cleaned PATH', 'path-restore': 'Restored PATH', recycle: 'Moved to Recycle Bin', install: 'Installed' }[action] ?? action;
}
