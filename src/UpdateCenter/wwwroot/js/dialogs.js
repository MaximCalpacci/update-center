import { h } from './lib.js';
import { icon } from './icons.js';

export function confirmDialog({ title, body, confirmText = 'Confirm', danger = false, requireText = null, blockedReason = null }) {
  return new Promise(resolve => {
    const previous = document.activeElement;
    const confirm = h('button', { type: 'button', class: `btn ${danger ? 'btn-danger' : 'btn-primary'}`, disabled: Boolean(requireText || blockedReason) || null },
      h('span', { text: confirmText }));
    const cancel = h('button', { type: 'button', class: 'btn' }, h('span', { text: 'Cancel' }));

    let input = null;
    if (requireText && !blockedReason) {
      input = h('input', { class: 'input mono', type: 'text', autocomplete: 'off', spellcheck: 'false', 'aria-label': `Type ${requireText} to confirm` });
      input.addEventListener('input', () => { confirm.disabled = input.value.trim() !== requireText; });
    }

    const dialog = h('div', { class: 'modal', role: 'dialog', 'aria-modal': 'true', 'aria-labelledby': 'modalTitle' },
      h('div', { class: 'modal-head' },
        h('span', { class: `modal-icon ${danger ? 'danger' : ''}` }, icon(danger ? 'alert' : 'info')),
        h('h2', { id: 'modalTitle', text: title })),
      h('div', { class: 'modal-body' },
        body,
        blockedReason ? h('div', { class: 'callout danger' }, icon('shield'), h('span', { text: blockedReason })) : null,
        input ? h('label', { class: 'confirm-label' }, h('span', {}, 'Type ', h('code', { text: requireText }), ' to confirm'), input) : null),
      h('div', { class: 'modal-foot' }, cancel, blockedReason ? null : confirm));

    const backdrop = h('div', { class: 'backdrop' }, dialog);
    const close = result => {
      backdrop.classList.add('leaving');
      setTimeout(() => backdrop.remove(), 150);
      document.removeEventListener('keydown', onKey, true);
      previous?.focus?.();
      resolve(result);
    };
    const onKey = e => {
      if (e.key === 'Escape') { e.stopPropagation(); close(false); }
      if (e.key === 'Enter' && !confirm.disabled && document.activeElement !== cancel) { e.preventDefault(); close(true); }
      if (e.key === 'Tab') trapFocus(e, dialog);
    };
    confirm.addEventListener('click', () => close(true));
    cancel.addEventListener('click', () => close(false));
    backdrop.addEventListener('mousedown', e => { if (e.target === backdrop) close(false); });
    document.addEventListener('keydown', onKey, true);
    document.body.append(backdrop);
    (input ?? (blockedReason ? cancel : confirm)).focus();
  });
}

function trapFocus(e, container) {
  const focusable = [...container.querySelectorAll('button:not([disabled]), input, a[href]')];
  if (!focusable.length) return;
  const first = focusable[0], last = focusable[focusable.length - 1];
  if (e.shiftKey && document.activeElement === first) { e.preventDefault(); last.focus(); }
  else if (!e.shiftKey && document.activeElement === last) { e.preventDefault(); first.focus(); }
}

export function openPalette(getItems) {
  if (document.querySelector('.palette-backdrop')) return;
  const previous = document.activeElement;
  const input = h('input', { class: 'palette-input', type: 'text', placeholder: 'Search packages and commands…', 'aria-label': 'Command palette', autocomplete: 'off', spellcheck: 'false' });
  const list = h('ul', { class: 'palette-list', role: 'listbox' });
  const backdrop = h('div', { class: 'backdrop palette-backdrop' },
    h('div', { class: 'palette', role: 'dialog', 'aria-modal': 'true', 'aria-label': 'Command palette' },
      h('div', { class: 'palette-search' }, icon('search'), input, h('kbd', { text: 'Esc' })),
      list));

  let items = [], active = 0;
  const render = () => {
    const term = input.value.trim().toLowerCase();
    items = getItems()
      .filter(item => !term || item.label.toLowerCase().includes(term) || item.hint?.toLowerCase().includes(term))
      .slice(0, 40);
    active = Math.min(active, Math.max(items.length - 1, 0));
    list.replaceChildren(...items.map((item, index) =>
      h('li', {
        class: `palette-item ${index === active ? 'active' : ''}`,
        role: 'option',
        'aria-selected': String(index === active),
        onMousemove: () => { if (active !== index) { active = index; render(); } },
        onClick: () => run(item),
      },
      icon(item.icon ?? 'arrow'),
      h('span', { class: 'palette-label', text: item.label }),
      item.hint ? h('span', { class: 'palette-hint', text: item.hint }) : null)));
    if (!items.length) list.append(h('li', { class: 'palette-empty', text: 'No matches' }));
    list.querySelector('.active')?.scrollIntoView({ block: 'nearest' });
  };
  const close = () => {
    backdrop.remove();
    document.removeEventListener('keydown', onKey, true);
    previous?.focus?.();
  };
  const run = item => { close(); item.run(); };
  const onKey = e => {
    if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); close(); }
    else if (e.key === 'ArrowDown') { e.preventDefault(); active = Math.min(active + 1, items.length - 1); render(); }
    else if (e.key === 'ArrowUp') { e.preventDefault(); active = Math.max(active - 1, 0); render(); }
    else if (e.key === 'Enter' && items[active]) { e.preventDefault(); run(items[active]); }
  };
  input.addEventListener('input', () => { active = 0; render(); });
  backdrop.addEventListener('mousedown', e => { if (e.target === backdrop) close(); });
  document.addEventListener('keydown', onKey, true);
  document.body.append(backdrop);
  render();
  input.focus();
}
