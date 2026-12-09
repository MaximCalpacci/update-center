import { h } from './lib.js';
import { icon } from './icons.js';

// Resolves with the clicked action's value, or null when the dialog is dismissed.
// actions: [{ label, value, kind, disabled, primary }]; the primary action also runs on Enter.
export function openDialog({ title, iconName = 'info', tone = '', body, actions = [], wide = false, setup, focus }) {
  return new Promise(resolve => {
    const previous = document.activeElement;
    const buttons = new Map(actions.map(a => [a.value, h('button', {
      type: 'button',
      class: `btn ${a.kind ?? ''}`.trim(),
      disabled: a.disabled || null,
    }, a.iconName ? icon(a.iconName) : null, h('span', { text: a.label }))]));
    const primary = actions.find(a => a.primary);

    const dialog = h('div', { class: `modal ${wide ? 'modal-wide' : ''}`.trim(), role: 'dialog', 'aria-modal': 'true', 'aria-labelledby': 'modalTitle' },
      h('div', { class: 'modal-head' },
        h('span', { class: `modal-icon ${tone}`.trim() }, icon(iconName)),
        h('h2', { id: 'modalTitle', text: title })),
      h('div', { class: 'modal-body' }, body),
      buttons.size ? h('div', { class: 'modal-foot' }, ...buttons.values()) : null);

    const backdrop = h('div', { class: 'backdrop' }, dialog);
    let closed = false;
    const close = result => {
      if (closed) return;
      closed = true;
      backdrop.classList.add('leaving');
      setTimeout(() => backdrop.remove(), 150);
      document.removeEventListener('keydown', onKey, true);
      previous?.focus?.();
      resolve(result);
    };
    const onKey = e => {
      if (e.key === 'Escape') { e.stopPropagation(); close(null); return; }
      const primaryButton = primary ? buttons.get(primary.value) : null;
      if (e.key === 'Enter' && primaryButton && !primaryButton.disabled && !e.target.closest('button, textarea')) {
        e.preventDefault();
        close(primary.value);
      }
      if (e.key === 'Tab') trapFocus(e, dialog);
    };
    for (const [value, b] of buttons) b.addEventListener('click', () => close(value));
    backdrop.addEventListener('mousedown', e => { if (e.target === backdrop) close(null); });
    document.addEventListener('keydown', onKey, true);
    document.body.append(backdrop);
    setup?.({ buttons, close, dialog });
    const target = focus?.(dialog) ?? (primary && !buttons.get(primary.value).disabled ? buttons.get(primary.value) : [...buttons.values()][0]);
    target?.focus();
  });
}

export async function confirmDialog({ title, body, confirmText = 'Confirm', danger = false, requireText = null, blockedReason = null }) {
  let input = null;
  if (requireText && !blockedReason) {
    input = h('input', { class: 'input mono danger', type: 'text', autocomplete: 'off', spellcheck: 'false', 'aria-label': `Type ${requireText} to confirm` });
  }
  const actions = [{ label: 'Cancel', value: 'cancel' }];
  if (!blockedReason) {
    actions.push({ label: confirmText, value: 'confirm', kind: danger ? 'btn-danger' : 'btn-primary', primary: true, disabled: Boolean(requireText) });
  }
  const result = await openDialog({
    title,
    iconName: danger ? 'alert' : 'info',
    tone: danger ? 'danger' : '',
    body: h('div', { class: 'stack' },
      body,
      blockedReason ? h('div', { class: 'callout danger' }, icon('shield'), h('span', { text: blockedReason })) : null,
      input ? h('label', { class: 'confirm-label' }, h('span', {}, 'Type ', h('code', { text: requireText }), ' to confirm'), input) : null),
    actions,
    setup: ({ buttons }) => input?.addEventListener('input', () => { buttons.get('confirm').disabled = input.value.trim() !== requireText; }),
    focus: () => input ?? null,
  });
  return result === 'confirm';
}

function trapFocus(e, container) {
  const focusable = [...container.querySelectorAll('button:not([disabled]), input:not([disabled]), select, textarea, a[href]')];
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
