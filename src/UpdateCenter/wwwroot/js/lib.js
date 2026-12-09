import { icon } from './icons.js';

export async function api(path, body) {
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

export function h(tag, attrs = {}, ...children) {
  const node = document.createElement(tag);
  for (const [key, value] of Object.entries(attrs ?? {})) {
    if (value === null || value === undefined || value === false) continue;
    if (key === 'class') node.className = value;
    else if (key === 'text') node.textContent = value;
    else if (key.startsWith('on') && typeof value === 'function') node.addEventListener(key.slice(2).toLowerCase(), value);
    else node.setAttribute(key, value === true ? '' : value);
  }
  node.append(...children.flat(Infinity).filter(c => c !== null && c !== undefined && c !== false));
  return node;
}

export function button(label, { iconName, kind = '', title, onClick, disabled, small } = {}) {
  return h('button', {
    type: 'button',
    class: ['btn', kind, small ? 'btn-sm' : '', label ? '' : 'btn-icon'].filter(Boolean).join(' '),
    title: title ?? null,
    'aria-label': label ? null : title,
    disabled: disabled || null,
    onClick,
  }, iconName ? icon(iconName) : null, label ? h('span', { text: label }) : null);
}

export function safeUrl(url) {
  try {
    const parsed = new URL(url);
    return parsed.protocol === 'https:' || parsed.protocol === 'http:' ? parsed.href : null;
  } catch {
    return null;
  }
}

export function formatBytes(bytes) {
  if (bytes === null || bytes === undefined) return null;
  const units = ['B', 'KB', 'MB', 'GB', 'TB'];
  let value = bytes, unit = 0;
  while (value >= 1024 && unit < units.length - 1) { value /= 1024; unit++; }
  return `${value.toFixed(value >= 10 || unit === 0 ? 0 : 1)} ${units[unit]}`;
}

export function relativeTime(iso) {
  if (!iso) return 'never';
  const seconds = Math.round((Date.now() - new Date(iso).getTime()) / 1000);
  if (seconds < 45) return 'just now';
  const minutes = Math.round(seconds / 60);
  if (minutes < 60) return `${minutes} min ago`;
  const hours = Math.round(minutes / 60);
  if (hours < 24) return `${hours} h ago`;
  return new Date(iso).toLocaleDateString(undefined, { day: 'numeric', month: 'short' });
}

export function clockFormat() {
  const saved = localStorage.getItem('uc.clock');
  if (saved === '12' || saved === '24') return saved;
  return new Intl.DateTimeFormat(undefined, { hour: 'numeric' }).resolvedOptions().hour12 ? '12' : '24';
}

export function setClockFormat(format) {
  localStorage.setItem('uc.clock', format);
}

export function dateTime(iso) {
  return new Date(iso).toLocaleString(undefined, { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit', hour12: clockFormat() === '12' });
}

export function shortPath(path) {
  if (!path) return '';
  const parts = path.replace(/[\\/]+$/, '').split(/[\\/]/);
  return parts.length <= 3 ? path : `…\\${parts.slice(-2).join('\\')}`;
}

export async function copyText(text) {
  await navigator.clipboard.writeText(text);
  toast('Copied to clipboard', 'success');
}

export function toast(message, kind = 'info') {
  const host = document.getElementById('toasts');
  const names = { success: 'check', error: 'alert', info: 'info' };
  const node = h('div', { class: `toast toast-${kind}`, role: kind === 'error' ? 'alert' : 'status' }, icon(names[kind] ?? 'info'), h('span', { text: message }));
  host.append(node);
  setTimeout(() => {
    node.classList.add('leaving');
    node.addEventListener('animationend', () => node.remove(), { once: true });
    setTimeout(() => node.remove(), 400);
  }, kind === 'error' ? 7000 : 3500);
}

export const SOURCE_LABELS = { winget: 'winget', msstore: 'Microsoft Store', npm: 'npm', pnpm: 'pnpm', pipx: 'pipx', uv: 'uv', dotnet: '.NET tools', rustup: 'Rust toolchains', cargo: 'cargo', psmodule: 'PowerShell', drivers: 'Drivers', path: 'PATH', tools: 'Tools' };

export const canUpdateAll = source => source !== 'drivers';
export const canDelete = source => source !== 'drivers';
