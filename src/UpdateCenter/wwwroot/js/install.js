import { api, h, button, SOURCE_LABELS } from './lib.js';
import { icon } from './icons.js';
import { openDialog } from './dialogs.js';

const SEARCHABLE = ['winget', 'msstore', 'npm', 'pnpm', 'pipx', 'uv', 'dotnet', 'cargo', 'rustup'];
const EXACT_ONLY = new Set(['pipx', 'uv']);

// sources: the loaded, installed sources; findPackage(source, id) says whether a hit is already installed.
export function openInstallDialog({ sources, findPackage, enqueue }) {
  const available = SEARCHABLE.filter(s => sources.includes(s));
  const chosen = new Set(available.filter(s => s !== 'msstore' && s !== 'rustup'));
  const results = new Map();
  let query = '';
  let timer = null;
  let generation = 0;
  let close = () => {};

  const input = h('input', { class: 'input', type: 'search', placeholder: 'Search packages, for example ripgrep', autocomplete: 'off', spellcheck: 'false', 'aria-label': 'Search packages' });
  const chips = h('div', { class: 'chips' });
  const list = h('div', { class: 'install-results', role: 'list' });

  const renderChips = () => chips.replaceChildren(...available.map(source => {
    const on = chosen.has(source);
    return h('button', {
      type: 'button',
      class: `chip chip-toggle src-${source} ${on ? 'on' : ''}`,
      'aria-pressed': String(on),
      onClick: () => { if (on) chosen.delete(source); else chosen.add(source); renderChips(); search(); },
    }, icon(source), h('span', { text: SOURCE_LABELS[source] ?? source }));
  }));

  const renderResults = () => {
    if (query.length < 2) {
      list.replaceChildren(h('p', { class: 'muted', text: 'Type at least 2 characters. pipx and uv find exact PyPI names only, because PyPI has no search.' }));
      return;
    }
    const rows = [];
    for (const source of available.filter(s => chosen.has(s))) {
      const state = results.get(source);
      if (!state || state.loading) {
        rows.push(h('div', { class: 'install-row muted small' }, icon('loader', 'spin'), h('span', { text: `Searching ${SOURCE_LABELS[source] ?? source}` })));
      } else if (state.error) {
        rows.push(h('div', { class: 'install-row muted small' }, icon('alert'), h('span', { text: state.error })));
      } else {
        rows.push(...state.hits.map(hitRow));
      }
    }
    const empty = available.filter(s => chosen.has(s)).every(s => results.get(s) && !results.get(s).loading && !results.get(s).error && !results.get(s).hits.length);
    list.replaceChildren(...rows, empty ? h('p', { class: 'muted', text: `Nothing found for "${query}".` }) : null);
  };

  const hitRow = hit => {
    const installed = findPackage(hit.source, hit.id);
    return h('div', { class: 'install-row', role: 'listitem' },
      h('span', { class: `source-chip xs src-${hit.source}` }, icon(hit.source), SOURCE_LABELS[hit.source] ?? hit.source),
      h('div', { class: 'install-main' },
        h('div', {}, h('strong', { text: hit.name }), hit.id !== hit.name ? h('span', { class: 'mono muted small', text: `  ${hit.id}` }) : null),
        hit.description ? h('div', { class: 'muted small install-desc', text: hit.description }) : null),
      h('span', { class: 'mono small muted', text: hit.version ?? '' }),
      installed
        ? h('span', { class: 'pill ok xs' }, icon('check'), 'Installed')
        : button('Install', { iconName: 'update', kind: 'btn-primary', small: true, onClick: () => install(hit) }));
  };

  const install = hit => {
    close('done');
    enqueue('/api/install', { source: hit.source, id: hit.id }, `Install ${hit.name}`);
  };

  const search = () => {
    const mine = ++generation;
    results.clear();
    renderResults();
    if (query.length < 2) return;
    for (const source of available.filter(s => chosen.has(s))) {
      if (EXACT_ONLY.has(source) && /\s/.test(query)) {
        results.set(source, { hits: [] });
        continue;
      }
      results.set(source, { loading: true });
      api(`/api/search?source=${encodeURIComponent(source)}&q=${encodeURIComponent(query)}`)
        .then(hits => { if (mine === generation) results.set(source, { hits }); })
        .catch(e => { if (mine === generation) results.set(source, { error: e.message }); })
        .finally(() => { if (mine === generation) renderResults(); });
    }
    renderResults();
  };

  input.addEventListener('input', () => {
    clearTimeout(timer);
    timer = setTimeout(() => { query = input.value.trim(); search(); }, 300);
  });

  renderChips();
  renderResults();
  return openDialog({
    title: 'Install a package',
    iconName: 'update',
    wide: true,
    body: h('div', { class: 'stack' }, input, chips, list),
    actions: [{ label: 'Close', value: 'close' }],
    setup: controls => { close = controls.close; },
    focus: () => input,
  });
}
