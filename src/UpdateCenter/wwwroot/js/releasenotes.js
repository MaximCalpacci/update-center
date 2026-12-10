import { api, h, button, toast } from './lib.js';
import { icon } from './icons.js';
import { openDialog } from './dialogs.js';
import { addSettingsSection, card, switchControl } from './settings.js';
import { appUpdateText, checkAppUpdate, restartToUpdate } from './appupdate.js';

let notes = null;

const load = () => (notes ??= api('/api/release-notes').catch(e => { notes = null; throw e; }));

export async function initReleaseNotes() {
  try {
    const { version, unseen } = await load();
    const foot = document.querySelector('.sidebar-foot');
    foot?.append(h('button', { type: 'button', class: 'btn btn-ghost version-link', title: 'Release notes', onClick: showReleaseNotes },
      icon('info'), h('span', { text: `Version ${version}` })));
    if (unseen.length) {
      await showReleases(`What's new in Update Center ${version}`, unseen);
      await api('/api/release-notes/seen', {});
    }
  } catch (e) {
    toast(`Release notes could not be loaded: ${e.message}`, 'error');
  }
}

export async function showReleaseNotes() {
  try {
    const { releases } = await load();
    await showReleases('Release notes', releases);
  } catch (e) {
    toast(e.message, 'error');
  }
}

function showReleases(title, releases) {
  return openDialog({
    title,
    iconName: 'info',
    wide: true,
    body: h('div', { class: 'release-notes' }, releases.map(release)),
    actions: [{ label: 'Close', value: 'close', primary: true, kind: 'btn-primary' }],
  });
}

function release(r) {
  return h('section', { class: 'release' },
    h('h3', {}, h('span', { text: r.version }), r.date ? h('span', { class: 'muted small', text: r.date }) : null),
    r.sections.map(s => h('div', {},
      h('h4', { text: s.title }),
      h('ul', {}, s.items.map(item => h('li', {}, inline(item)))))));
}

// Notes are plain text with `code`; nothing else is rendered, so no HTML from the file reaches the page.
function inline(text) {
  return text.split(/(`[^`]+`)/).filter(Boolean).map(part =>
    part.startsWith('`') && part.endsWith('`') ? h('code', { text: part.slice(1, -1) }) : document.createTextNode(part));
}

addSettingsSection(110, ({ about, reload }) => {
  const status = about.appUpdate;
  const installed = status.state !== 'unavailable';
  return card('About', 'info',
    h('div', { class: 'settings-row' },
      h('div', { class: 'field' },
        h('span', { text: `Update Center ${about.version}` }),
        h('p', { class: 'muted small', text: appUpdateText(status) })),
      status.state === 'ready'
        ? button(`Restart to update to ${status.available}`, { iconName: 'update', kind: 'btn-primary', onClick: restartToUpdate })
        : installed && status.state !== 'off' && status.state !== 'restarting'
          ? button('Check now', { iconName: 'refresh', disabled: status.state === 'checking', onClick: async () => { await checkAppUpdate(); reload(); } })
          : null,
      button('Release notes', { iconName: 'info', onClick: showReleaseNotes })));
});

addSettingsSection(105, ({ about, settings, save, reload }) => about.appUpdate.state === 'unavailable' ? null : card('Update Center', 'settings',
  h('div', { class: 'settings-row' },
    h('p', { class: 'muted', text: 'Download new versions of Update Center from GitHub in the background. A new version is used after a restart.' }),
    switchControl('Update automatically', settings.appUpdates, async on => { await save({ appUpdates: on }); reload(); })),
  h('div', { class: 'settings-row' },
    h('p', { class: 'muted', text: 'Start Update Center in the tray when you sign in to Windows.' }),
    switchControl('Start with Windows', settings.startWithWindows, on => save({ startWithWindows: on })))));
