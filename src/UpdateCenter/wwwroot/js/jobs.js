import { api, h, toast } from './lib.js';
import { icon } from './icons.js';

const queue = [];
const listeners = new Set();
const finished = new Map();
let current = null;

export const jobs = {
  get running() { return current !== null || queue.length > 0; },
  get current() { return current; },
  get pending() { return queue.length; },
  onChange(listener) { listeners.add(listener); },
  onIdle: () => {},
  onJobDone: async () => null,
  packageState(key) {
    if (current?.packages.has(key)) return 'running';
    if (queue.some(j => j.packages.has(key))) return 'queued';
    return finished.get(key) ?? null;
  },
};

function changed() {
  for (const listener of listeners) listener();
  renderStatus();
}

export async function enqueue(path, body, title, packagesFor = () => []) {
  try {
    const data = await api(path, body);
    const list = data.jobs ?? [{ id: data.jobId, source: body.source }];
    if (list.length === 0) {
      toast('Nothing to update', 'info');
      return [];
    }
    if (!jobs.running) finished.clear();
    const outcomes = list.map((job, i) => new Promise(resolve => {
      const packages = new Set(packagesFor(job.source));
      for (const key of packages) finished.delete(key);
      queue.push({ id: job.id, title: list.length > 1 ? `${title} (${i + 1}/${list.length})` : title, packages, resolve });
    }));
    setOpen(true);
    if (!current) drain();
    else changed();
    return Promise.all(outcomes);
  } catch (e) {
    toast(e.message, 'error');
    log(`error: ${e.message}`, 'err');
    return [];
  }
}

async function drain() {
  while (queue.length) {
    current = queue.shift();
    changed();
    const done = await follow(current);
    const results = await jobs.onJobDone(current).catch(() => null);
    for (const key of current.packages) finished.set(key, results?.get(key) ?? (done.state === 'succeeded' ? 'succeeded' : 'failed'));
    toast(done.state === 'succeeded' ? `${current.title}: done`
      : done.hint ? `${current.title}: ${done.hint}`
      : `${current.title}: failed (exit code ${done.exitCode})`,
      done.state === 'succeeded' ? 'success' : 'error');
    current.resolve(done);
  }
  current = null;
  changed();
  await jobs.onIdle();
}

function follow(job) {
  log(`── ${job.title} ──`, 'head');
  return new Promise(resolve => {
    const events = new EventSource(`/api/jobs/${job.id}/stream`);
    events.onmessage = e => {
      const line = JSON.parse(e.data);
      log(line, line.startsWith('> ') ? 'cmd' : /error|failed/i.test(line) ? 'err' : '');
    };
    events.addEventListener('done', e => {
      const done = JSON.parse(e.data);
      setLastState(done.state);
      events.close();
      resolve(done);
    });
    events.onerror = () => { events.close(); setLastState('failed'); resolve({ state: 'failed', exitCode: null }); };
  });
}

let lastState = 'idle';
function setLastState(state) { lastState = state; }

function log(text, kind = '') {
  const output = document.getElementById('consoleText');
  output.append(h('div', { class: `line ${kind}`, text }));
  output.scrollTop = output.scrollHeight;
}

function renderStatus() {
  const status = document.getElementById('consoleStatus');
  status.replaceChildren();
  if (current) {
    status.className = 'console-status running';
    status.append(icon('loader', 'spin'), h('span', { text: current.title }));
    if (queue.length) status.append(h('span', { class: 'muted', text: `+${queue.length} queued` }));
  } else {
    const labels = { idle: 'Idle', succeeded: 'Last job finished', failed: 'Last job failed' };
    status.className = `console-status ${lastState}`;
    status.append(h('span', { class: 'dot' }), h('span', { text: labels[lastState] ?? 'Idle' }));
  }
}

export function setOpen(open) {
  const panel = document.getElementById('console');
  panel.classList.toggle('open', open);
  document.getElementById('consoleToggle').setAttribute('aria-expanded', String(open));
  localStorage.setItem('uc.console', open ? 'open' : 'closed');
}

export function initConsole() {
  document.getElementById('consoleToggle').addEventListener('click', () =>
    setOpen(!document.getElementById('console').classList.contains('open')));
  document.getElementById('consoleClear').addEventListener('click', () => document.getElementById('consoleText').replaceChildren());
  setOpen(localStorage.getItem('uc.console') === 'open');
  renderStatus();
}

export function toggleConsole() {
  setOpen(!document.getElementById('console').classList.contains('open'));
}
