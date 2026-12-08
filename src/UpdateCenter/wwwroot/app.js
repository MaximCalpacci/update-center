const $ = id => document.getElementById(id);
let results = [];
let running = false;
const queue = [];

async function api(path, body) {
  const options = body === undefined ? {} : {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-UpdateCenter': '1' },
    body: JSON.stringify(body),
  };
  const response = await fetch(path, options);
  const data = await response.json().catch(() => ({}));
  if (!response.ok) throw new Error(data.error || `${response.status} ${response.statusText}`);
  return data;
}

async function load(refresh) {
  $('refresh').disabled = true;
  $('summary').textContent = 'Checking for updates...';
  try {
    results = await api(`/api/packages${refresh ? '?refresh=true' : ''}`);
    const select = $('source');
    if (select.options.length === 1) {
      for (const r of results) select.add(new Option(r.source, r.source));
    }
    render();
  } catch (e) {
    $('summary').textContent = e.message;
  } finally {
    $('refresh').disabled = false;
  }
}

function el(tag, props = {}, ...children) {
  const node = Object.assign(document.createElement(tag), props);
  node.append(...children.filter(c => c !== null && c !== undefined));
  return node;
}

function render() {
  const source = $('source').value;
  const onlyUpdates = $('onlyUpdates').checked;
  const term = $('search').value.trim().toLowerCase();
  const rows = $('rows');
  const errors = $('errors');
  rows.replaceChildren();
  errors.replaceChildren();

  let total = 0, outdated = 0;
  for (const r of results) {
    if (source && r.source !== source) continue;
    if (r.error) errors.append(el('p', { className: 'error', textContent: `${r.source}: ${r.error}` }));
    total += r.packages.length;
    const updates = r.packages.filter(p => p.updateAvailable);
    outdated += updates.length;

    const visible = r.packages.filter(p =>
      (!onlyUpdates || p.updateAvailable) &&
      (!term || p.name.toLowerCase().includes(term) || p.id.toLowerCase().includes(term)));
    if (visible.length === 0 && (onlyUpdates || term)) continue;

    const updateAll = el('button', { textContent: `Update all (${updates.length})`, disabled: running || updates.length === 0 });
    updateAll.onclick = () => confirmUpdateAll(r.source, updates);
    rows.append(el('tr', { className: 'group' },
      el('td', { colSpan: 4 }, r.source, el('span', { className: 'count', textContent: `${r.packages.length} installed, ${updates.length} with updates` })),
      el('td', { className: 'actions' }, updateAll)));

    for (const p of visible) {
      const button = el('button', { textContent: 'Update', disabled: running || !p.updateAvailable });
      button.onclick = () => startUpdate(p);
      rows.append(el('tr', {},
        el('td', {}, p.name, p.pinned ? el('span', { className: 'badge', textContent: 'pinned' }) : null),
        el('td', { className: 'id', textContent: p.id === p.name ? '' : p.id }),
        el('td', { className: 'version', textContent: p.installed }),
        el('td', { className: `version latest${p.updateAvailable ? ' newer' : ''}`, textContent: p.latest ?? '' }),
        el('td', { className: 'actions' }, p.updateAvailable ? button : null)));
    }
  }
  if (!rows.children.length) {
    rows.append(el('tr', {}, el('td', { colSpan: 5, className: 'empty', textContent: onlyUpdates ? 'Everything is up to date.' : 'Nothing found.' })));
  }
  $('summary').textContent = `${total} packages, ${outdated} with updates`;
  $('updateAll').disabled = running || outdated === 0;
}

function confirmUpdateAll(source, updates) {
  const list = updates.map(p => `  ${p.source}: ${p.name}  ${p.installed} -> ${p.latest}${p.pinned ? '  (pinned, winget skips it)' : ''}`).join('\n');
  if (!confirm(`Update ${updates.length} package(s)?\n\n${list}`)) return;
  enqueue('/api/update-all', { source });
}

function startUpdate(p) {
  enqueue('/api/update', { source: p.source, id: p.id });
}

async function enqueue(path, body) {
  try {
    const data = await api(path, body);
    const ids = data.jobIds ?? [data.jobId];
    queue.push(...ids);
    if (!running) drain();
  } catch (e) {
    log(`error: ${e.message}`);
  }
}

async function drain() {
  running = true;
  render();
  while (queue.length) await follow(queue.shift());
  running = false;
  await load(false);
}

function follow(jobId) {
  return new Promise(resolve => {
    const title = $('logTitle');
    title.className = 'running';
    title.textContent = 'Running...';
    const events = new EventSource(`/api/jobs/${jobId}/stream`);
    events.onmessage = e => log(JSON.parse(e.data));
    events.addEventListener('done', e => {
      const done = JSON.parse(e.data);
      title.className = done.state;
      title.textContent = done.state === 'succeeded' ? 'Finished' : `Failed (exit code ${done.exitCode})`;
      events.close();
      resolve();
    });
    events.onerror = () => { events.close(); resolve(); };
  });
}

function log(line) {
  const text = $('logText');
  text.textContent += line + '\n';
  text.scrollTop = text.scrollHeight;
}

$('refresh').onclick = () => load(true);
$('source').onchange = render;
$('onlyUpdates').onchange = render;
$('search').oninput = render;
$('clearLog').onclick = () => { $('logText').textContent = ''; };
$('updateAll').onclick = () => {
  const source = $('source').value;
  const updates = results.filter(r => !source || r.source === source).flatMap(r => r.packages.filter(p => p.updateAvailable));
  confirmUpdateAll(source || null, updates);
};

load(false);
