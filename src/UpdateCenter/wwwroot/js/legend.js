import { h } from './lib.js';
import { icon } from './icons.js';
import { openDialog } from './dialogs.js';

// Each sample is built with the same classes the list and the details panel use, so the legend matches them.
const pill = (kind, iconName, text) => h('span', { class: `pill ${kind}`.trim() }, iconName ? icon(iconName) : null, text);
const sampleButton = (text, iconName, kind = '') => h('span', { class: `btn btn-sm ${kind} legend-button`.trim() }, icon(iconName), h('span', { text }));
const state = (iconName, text, cls) => h('span', { class: `update-state ${cls} small` }, icon(iconName, cls === 'running' ? 'spin' : ''), h('span', { text }));

const STATUSES = [
  [h('span', { class: 'newer mono' }, icon('update'), '2.1.0'), 'A newer version is waiting. It counts toward the update badge, and Update all installs it.'],
  [h('span', { class: 'muted mono', text: '2.1.0' }), 'In the Latest column without the arrow: the installed version is the newest one known.'],
  [h('span', { class: 'muted mono', text: '—' }), 'The source does not say what the newest version is.'],
  [pill('pin xs', 'pin', 'pinned'), 'Pinned in winget. Its newer version is shown grey and is not counted, listed in Updates or installed by Update all or the background check. Unpin it in its details to update.'],
  [pill('xs', null, 'unknown'), 'The installer did not record a version, so winget cannot tell whether its offer is newer. Not counted as an update. Its details offer Update anyway.'],
  [pill('info xs', null, 'auto'), 'Updated automatically: the background check installs new versions by itself, unless one of its programs is running.'],
  [pill('warn xs', 'refresh', 'restart needed'), 'The last update could not replace files in use. Windows replaces them at the next restart, or use Finish now in its details.'],
  [pill('warn', 'activity', 'Running now'), 'In the details: one of its programs is running. Close it before updating or deleting.'],
  [pill('info', 'shield', 'Protected'), 'In the details: Update Center will not delete it, because Update Center or your active Rust toolchain needs it. The details say which.'],
  [state('clock', 'Queued', 'queued'), 'Waiting for the update in front of it to finish.'],
  [state('loader', 'Updating', 'running'), 'The update is running. Open the console at the bottom to follow it.'],
  [state('check', 'Updated', 'succeeded'), 'The update finished and the newer version is installed.'],
  [sampleButton('Retry', 'alert', 'btn-danger'), 'The update failed, or the old version is still installed. The console and History show why.'],
];

const ACTIONS = [
  [sampleButton('Check now', 'refresh'), 'Asks every source again for installed packages and newer versions.'],
  [sampleButton('Update', 'update', 'btn-primary'), "Installs the newer version of one package with its own package manager's update command."],
  [sampleButton('Update all', 'update', 'btn-primary'), 'Updates every waiting package in the current view after you confirm the list. Pinned packages are left out.'],
  [sampleButton('Update anyway', 'update', 'btn-primary'), 'For a winget app with an unknown version: installs the offered version even though winget cannot compare it.'],
  [sampleButton('Install', 'plus'), 'Searches the sources for a new package and installs it.'],
  [sampleButton('Pin', 'pin'), 'winget only. Keeps the installed version: the package stops counting as an update. Unpin to allow updates again.'],
  [h('span', { class: 'switch' }, h('input', { type: 'checkbox', checked: true, disabled: true, tabindex: '-1', 'aria-hidden': 'true' }), h('span', { text: 'Update automatically' })), 'In the details: lets the background check install new versions of this package by itself.'],
  [sampleButton('Finish now', 'refresh', 'btn-primary'), 'Replaces the files an update left for the next restart, without restarting.'],
  [sampleButton('Open folder', 'folder'), 'Opens the folder the package is installed in. Copy path copies it.'],
  [sampleButton('Delete', 'trash', 'btn-danger'), "Runs the package manager's uninstall command after you confirm. Protected packages cannot be deleted."],
];

const table = (title, rows) => h('section', { class: 'legend-section' },
  h('h3', { text: title }),
  h('dl', { class: 'legend' }, rows.map(([sample, text]) =>
    h('div', { class: 'legend-row' }, h('dt', {}, sample), h('dd', { text })))));

export function showLegend() {
  return openDialog({
    title: 'What the labels and buttons mean',
    iconName: 'info',
    wide: true,
    body: h('div', { class: 'legend-body' }, table('Statuses', STATUSES), table('Actions', ACTIONS)),
    actions: [{ label: 'Close', value: 'close', primary: true, kind: 'btn-primary' }],
  });
}
