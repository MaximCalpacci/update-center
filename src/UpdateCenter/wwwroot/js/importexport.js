import { api, h, button, toast, SOURCE_LABELS } from './lib.js';
import { icon } from './icons.js';
import { openDialog } from './dialogs.js';
import { addSettingsSection, card, switchControl } from './settings.js';

const GROUPS = [
  ['missing', 'Not installed here', true],
  ['installed-different', 'Installed, another version', false],
  ['installed-same', 'Already installed', false],
  ['source-unavailable', 'Source not available on this PC', false],
  ['invalid', 'Not a valid package id', false],
];

let enqueueJob = () => {};

export function initImportExport({ enqueue }) {
  enqueueJob = enqueue;
}

export function exportList() {
  const link = h('a', { href: '/api/export', download: '' });
  document.body.append(link);
  link.click();
  link.remove();
}

export function importList() {
  const input = h('input', { type: 'file', accept: '.json,application/json', hidden: true });
  input.addEventListener('change', async () => {
    const file = input.files?.[0];
    input.remove();
    if (!file) return;
    try {
      const data = JSON.parse(await file.text());
      const items = await api('/api/import/preview', data);
      await reviewImport(items, file.name);
    } catch (e) {
      toast(e instanceof SyntaxError ? `${file.name} is not valid JSON.` : e.message, 'error');
    }
  });
  document.body.append(input);
  input.click();
}

async function reviewImport(items, fileName) {
  const chosen = new Set(items.filter(i => i.status === 'missing').map(key));
  const options = { exactVersions: false, restorePins: true, restoreAutoUpdate: true };
  let buttons = null;

  const count = h('span');
  const update = () => {
    count.textContent = `${chosen.size} package${chosen.size === 1 ? '' : 's'} selected`;
    const install = buttons?.get('install');
    if (install) {
      install.disabled = chosen.size === 0;
      install.querySelector('span:last-child').textContent = `Install ${chosen.size} package${chosen.size === 1 ? '' : 's'}`;
    }
  };

  const groups = GROUPS.map(([status, title, selectable]) => {
    const members = items.filter(i => i.status === status);
    if (!members.length) return null;
    return h('details', { class: 'tool-group', open: status === 'missing' || null },
      h('summary', { text: `${title} (${members.length})` }),
      h('div', { class: 'checklist' }, members.map(item => {
        const box = h('input', { type: 'checkbox', checked: chosen.has(key(item)) || null, disabled: !selectable || null });
        box.addEventListener('change', () => { if (box.checked) chosen.add(key(item)); else chosen.delete(key(item)); update(); });
        return h('label', {},
          box,
          h('span', { class: `source-chip xs src-${item.source}` }, icon(item.source), SOURCE_LABELS[item.source] ?? item.source),
          h('span', { class: 'name', text: item.name }),
          item.id !== item.name ? h('span', { class: 'mono muted small', text: item.id }) : null,
          h('span', { class: 'mono muted small push', text: item.installedVersion && item.installedVersion !== item.version ? `${item.installedVersion} here, ${item.version ?? '?'} in file` : item.version ?? '' }),
          item.pinned ? h('span', { class: 'pill pin xs', text: 'pinned' }) : null,
          item.autoUpdate ? h('span', { class: 'pill info xs', text: 'auto' }) : null);
      })));
  });

  const result = await openDialog({
    title: `Import ${fileName}`,
    iconName: 'download',
    wide: true,
    body: h('div', { class: 'stack' },
      h('p', { class: 'muted', text: 'Packages missing on this PC are selected. Installed packages are listed for reference and are not changed.' }),
      ...groups.filter(Boolean),
      h('div', { class: 'stack import-options' },
        switchControl('Install the exact versions from the file (otherwise the latest)', options.exactVersions, on => { options.exactVersions = on; }),
        switchControl('Pin winget packages that were pinned', options.restorePins, on => { options.restorePins = on; }),
        switchControl('Turn on automatic updates where the file has them', options.restoreAutoUpdate, on => { options.restoreAutoUpdate = on; })),
      h('p', { class: 'muted small' }, count)),
    actions: [
      { label: 'Cancel', value: 'cancel' },
      { label: 'Install', value: 'install', kind: 'btn-primary', primary: true, iconName: 'download' },
    ],
    setup: controls => { buttons = controls.buttons; update(); },
  });
  if (result !== 'install' || chosen.size === 0) return;

  const selected = items.filter(i => chosen.has(key(i)))
    .map(i => ({ source: i.source, id: i.id, version: i.version, pinned: i.pinned, autoUpdate: i.autoUpdate }));
  enqueueJob('/api/import', { items: selected, ...options }, `Import ${selected.length} package${selected.length === 1 ? '' : 's'}`);
}

const key = item => `${item.source}/${item.id}`.toLowerCase();

addSettingsSection(30, () => card('Export and import', 'download',
  h('p', { class: 'muted', text: 'Save the list of installed packages to a JSON file, then import it on another PC or after a reinstall. The file has package names, versions, pins and automatic-update choices, but no folders or PC names. Drivers are left out.' }),
  h('div', { class: 'drawer-actions' },
    button('Export package list', { iconName: 'download', onClick: exportList }),
    button('Import…', { iconName: 'upload', onClick: importList }))));
