import { api, h, button, toast, copyText } from './lib.js';
import { icon } from './icons.js';

const sections = [];
let data = null;
let loading = null;

// Later features add their own cards here; order decides where a card sits on the page.
export function addSettingsSection(order, render) {
  sections.push({ order, render });
  sections.sort((a, b) => a.order - b.order);
}

export function loadSettings(force = false) {
  if (data && !force) return Promise.resolve(data);
  loading ??= Promise.all([api('/api/settings'), api('/api/about')])
    .then(([settings, about]) => (data = { settings, about }))
    .finally(() => { loading = null; });
  return loading;
}

export const currentSettings = () => data?.settings ?? null;

export function setCurrentSettings(settings) {
  data = { ...(data ?? {}), settings };
}

export async function saveSettings(patch) {
  const settings = await api('/api/settings', patch);
  data = { ...(data ?? {}), settings };
  return settings;
}

export function renderSettings(rerender) {
  if (!data) {
    loadSettings().then(rerender).catch(e => toast(e.message, 'error'));
    return h('div', { class: 'loading-block' }, h('div', { class: 'skeleton row' }), h('div', { class: 'skeleton row' }));
  }
  const context = {
    ...data,
    reload: () => loadSettings(true).then(rerender).catch(e => toast(e.message, 'error')),
    save: async patch => {
      try { await saveSettings(patch); rerender(); }
      catch (e) { toast(e.message, 'error'); }
    },
  };
  return h('div', { class: 'settings' }, ...sections.map(s => s.render(context)).filter(Boolean));
}

export function card(title, iconName, ...content) {
  return h('section', { class: 'settings-card' }, h('h2', {}, icon(iconName), h('span', { text: title })), ...content);
}

export function switchControl(label, checked, onChange) {
  const input = h('input', { type: 'checkbox', role: 'switch', checked: checked || null });
  input.addEventListener('change', () => onChange(input.checked));
  return h('label', { class: 'switch' }, input, h('span', { text: label }));
}

function pathRow(label, path) {
  return h('div', { class: 'settings-row' },
    h('div', { class: 'field' }, h('span', { text: label }), h('code', { class: 'mono small', text: path })),
    button('', { iconName: 'copy', kind: 'btn-ghost', small: true, title: `Copy ${label.toLowerCase()} path`, onClick: () => copyText(path) }));
}

addSettingsSection(10, ({ settings, save }) => card('Notifications', 'bell',
  h('div', { class: 'settings-row' },
    h('p', { class: 'muted', text: 'Show a Windows notification when the background check finds new updates. Each update is announced once.' }),
    switchControl('Notifications', settings.notifications, on => save({ notifications: on }))),
  h('p', { class: 'muted small', text: 'The tray icon menu has the same switch. Right-click the icon to check for updates or quit.' })));

addSettingsSection(20, ({ settings, save }) => card('Automatic updates', 'update',
  h('p', { class: 'muted', text: "Packages updated by the background check without asking. Turn it on in a package's panel. A package is skipped while one of its programs runs, and tried again at the next check." }),
  settings.autoUpdate.length
    ? h('ul', { class: 'key-list' }, settings.autoUpdate.map(key => h('li', {},
      h('span', { class: 'mono', text: key }),
      button('Remove', { kind: 'btn-ghost push', small: true, onClick: () => save({ autoUpdate: settings.autoUpdate.filter(k => k !== key) }) }))))
    : h('p', { class: 'muted small', text: 'No packages yet.' })));

addSettingsSection(90, ({ about }) => card('Background check', 'clock',
  h('p', { text: about.backgroundCheckHours > 0
    ? `Update Center checks every source for updates every ${about.backgroundCheckHours} hour${about.backgroundCheckHours === 1 ? '' : 's'}.`
    : 'The background check is off.' }),
  h('p', { class: 'muted small' }, 'Change ', h('code', { text: 'BackgroundCheck:IntervalHours' }), ' in appsettings.json and restart the app.')));

addSettingsSection(100, ({ about }) => card('Files', 'folder',
  pathRow('Settings', about.settingsPath),
  pathRow('History', about.historyPath)));
