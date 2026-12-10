import { api, h, button, toast, relativeTime } from './lib.js';

let slot = null;

export function appUpdateText(status) {
  switch (status.state) {
    case 'unavailable': return 'This copy was not installed with Setup.exe, so it does not update itself.';
    case 'off': return 'Update Center does not download new versions. A version downloaded before you turned this off waits until you turn it on again.';
    case 'restarting': return 'Restarting to finish the update…';
    case 'checking': return 'Checking for a new version…';
    case 'ready': return `Version ${status.available} is downloaded. Restart Update Center to finish, or it finishes at the next start.`;
    case 'failed': return `The last check failed: ${status.error}`;
    default: return status.checkedAt ? `Up to date. Checked ${relativeTime(status.checkedAt)}.` : 'Checks for a new version shortly after start.';
  }
}

export async function restartToUpdate() {
  try {
    await api('/api/app-update/apply', {});
    toast('Restarting Update Center…');
  } catch (e) {
    toast(e.message, 'error');
  }
}

export async function checkAppUpdate() {
  try {
    const status = await api('/api/app-update/check', {});
    showSidebar(status);
    if (status.state === 'idle') toast('Update Center is up to date.');
    return status;
  } catch (e) {
    toast(e.message, 'error');
    return null;
  }
}

function showSidebar(status) {
  if (!slot) {
    slot = h('div', { class: 'app-update-slot' });
    document.querySelector('.sidebar-foot')?.prepend(slot);
  }
  slot.replaceChildren(status.state === 'ready'
    ? button(`Restart to update to ${status.available}`, { iconName: 'update', kind: 'btn-primary app-update-btn', small: true, onClick: restartToUpdate })
    : '');
}

async function poll() {
  try {
    showSidebar(await api('/api/app-update'));
  } catch {
  }
}

export function initAppUpdate() {
  poll();
  setInterval(poll, 5 * 60_000);
}
