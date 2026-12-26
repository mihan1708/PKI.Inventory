(() => {
  const key = 'pki.inventory.feedback.v1';
  const defaults = { volume: 70, muted: false, errorSound: 'error.mp3', successSound: 'success.mp3' };
  const read = () => { try { return { ...defaults, ...(JSON.parse(localStorage.getItem(key) || '{}')) }; } catch { return { ...defaults }; } };
  const save = value => localStorage.setItem(key, JSON.stringify(value));
  let settings = read();
  const host = () => {
    let el = document.getElementById('pki-toast-host');
    if (!el) { el = document.createElement('div'); el.id = 'pki-toast-host'; el.setAttribute('aria-live','polite'); document.body.appendChild(el); }
    return el;
  };
  const play = file => {
    if (settings.muted || !file) return;
    const audio = new Audio('/Sounds/' + encodeURIComponent(file));
    audio.volume = Math.max(0, Math.min(1, Number(settings.volume || 0) / 100));
    audio.play().catch(() => {});
  };
  const showToast = (message, error = false) => {
    if (!message) return;
    const item = document.createElement('div');
    item.className = 'pki-toast ' + (error ? 'pki-toast-error' : 'pki-toast-success');
    item.textContent = message;
    host().appendChild(item);
    play(error ? settings.errorSound : settings.successSound);
    setTimeout(() => { item.classList.add('pki-toast-out'); setTimeout(() => item.remove(), 220); }, 5000);
  };
  const lastToastByNode = new WeakMap();
  const toast = (source) => {
    if (!source || source.classList.contains('notice-direct-toast')) return;
    const message = (source.innerText || source.textContent || '').trim();
    if (!message) return;
    const now = Date.now();
    const previous = lastToastByNode.get(source);
    // Blazor may emit several mutations for one render. Suppress only that render's duplicates;
    // the same message shown again later must produce a new toast.
    if (previous && previous.message === message && now - previous.time < 500) return;
    lastToastByNode.set(source, { message, time: now });
    showToast(message, source.classList.contains('notice-error'));
    source.classList.add('notice-toast-proxy');
  };
  const scan = root => {
    if (!root) return;
    if (root.nodeType === 3) { const parent = root.parentElement?.closest('.notice'); if (parent) toast(parent); return; }
    if (root.nodeType !== 1) return;
    if (root.matches?.('.notice')) toast(root);
    root.querySelectorAll?.('.notice').forEach(toast);
  };
  const observer = new MutationObserver(records => {
    const notices = new Set();
    for (const record of records) {
      if (record.type === 'characterData') {
        const notice = record.target.parentElement?.closest('.notice'); if (notice) notices.add(notice);
      } else if (record.type === 'attributes') {
        if (record.target.matches?.('.notice')) notices.add(record.target);
      } else {
        record.addedNodes.forEach(node => {
          if (node.nodeType === 1) {
            if (node.matches?.('.notice')) notices.add(node);
            node.querySelectorAll?.('.notice').forEach(notice => notices.add(notice));
          } else if (node.nodeType === 3) {
            const notice = node.parentElement?.closest('.notice'); if (notice) notices.add(notice);
          }
        });
        if (record.target.nodeType === 1) {
          const notice = record.target.closest?.('.notice'); if (notice) notices.add(notice);
        }
      }
    }
    notices.forEach(toast);
  });
  const startObserver = () => {
    host();
    scan(document.body);
    observer.observe(document.documentElement, { childList: true, characterData: true, attributes: true, attributeFilter: ['class'], subtree: true });
  };
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', startObserver, { once: true });
  else startObserver();
  let mainSelectionHandler = null;
  const muteDotnetRefs = new Set();
  const publishMute = () => { for (const ref of muteDotnetRefs) ref.invokeMethodAsync('SyncMuteState', !!settings.muted).catch(() => {}); };
  window.pkiFeedback = {
    getSettings: () => read(),
    getViewportSize: () => [window.innerWidth || 1200, window.innerHeight || 800],
    toggleMute: () => { settings = { ...settings, muted: !settings.muted }; save(settings); publishMute(); return settings.muted; },
    attachMuteListener: dotnetRef => { muteDotnetRefs.add(dotnetRef); publishMute(); },
    detachMuteListener: dotnetRef => { if (dotnetRef) muteDotnetRefs.delete(dotnetRef); else muteDotnetRefs.clear(); },
    attachMainSelectionClear: dotnetRef => {
      if (mainSelectionHandler) document.querySelector('main')?.removeEventListener('click', mainSelectionHandler, true);
      mainSelectionHandler = event => {
        if (location.pathname !== '/composition') return;
        const target = event.target;
        if (target?.closest?.('.composition-table tbody tr, .composition-floating-menu, .composition-menu-dismiss, [data-keep-selection]')) return;
        if (dotnetRef) dotnetRef.invokeMethodAsync('ClearSelectionFromMain').catch(() => {});
      };
      document.querySelector('main')?.addEventListener('click', mainSelectionHandler, true);
    },
    detachMainSelectionClear: () => {
      if (mainSelectionHandler) document.querySelector('main')?.removeEventListener('click', mainSelectionHandler, true);
      mainSelectionHandler = null;
    },
    setSettings: value => { settings = { ...settings, ...value }; save(settings); publishMute(); return settings; },
    showToast,
    captureScrollState: () => JSON.stringify({
      windowX: window.scrollX,
      windowY: window.scrollY,
      containers: Array.from(document.querySelectorAll('[data-live-scroll]')).map(element => ({ key: element.dataset.liveScroll, left: element.scrollLeft, top: element.scrollTop })),
      active: document.activeElement?.dataset?.liveEditKey ? { key: document.activeElement.dataset.liveEditKey, value: document.activeElement.value, start: document.activeElement.selectionStart, end: document.activeElement.selectionEnd } : null
    }),
    restoreScrollState: state => {
      let value;
      try { value = typeof state === 'string' ? JSON.parse(state) : state; } catch { return; }
      requestAnimationFrame(() => requestAnimationFrame(() => {
        if (!value) return;
        if (value.active?.key) {
          const editor = Array.from(document.querySelectorAll('[data-live-edit-key]')).find(element => element.dataset.liveEditKey === value.active.key);
          if (editor) { editor.value = value.active.value ?? ''; editor.focus({ preventScroll: true }); if (String(value.active.key).endsWith('-serial')) editor.dispatchEvent(new Event('input', { bubbles: true })); try { if (typeof value.active.start === 'number') editor.setSelectionRange(value.active.start, value.active.end ?? value.active.start); } catch { /* Select elements do not expose a text caret. */ } }
        }
        const containers = document.querySelectorAll('[data-live-scroll]');
        containers.forEach(element => {
          const saved = value.containers?.find(item => item.key === element.dataset.liveScroll);
          if (saved) { element.scrollLeft = saved.left || 0; element.scrollTop = saved.top || 0; }
        });
        window.scrollTo(value.windowX || 0, value.windowY || 0);
      }));
    },
    createBackup: async () => {
      try {
        const response = await fetch('/admin/backup', { method: 'POST', credentials: 'same-origin' });
        const body = await response.text();
        if (!response.ok) {
          let message = body || `Ошибка HTTP ${response.status}`;
          try {
            const problem = JSON.parse(body);
            message = problem.detail || problem.title || message;
          } catch { /* Ответ сервера может быть обычным текстом. */ }
          showToast(message, true);
          return false;
        }
        showToast(body || 'Резервная копия успешно создана.', false);
        return true;
      } catch (error) {
        showToast(`Не удалось создать резервную копию: ${error?.message || error}`, true);
        return false;
      }
    },
    preview: kind => play(kind === 'error' ? settings.errorSound : settings.successSound),
    focusSerialInput: positionId => {
      const input = Array.from(document.querySelectorAll('input[data-position-id]'))
        .find(element => element.dataset.positionId === String(positionId));
      if (!input) return false;
      input.focus({ preventScroll: false });
      try { input.setSelectionRange(input.value.length, input.value.length); } catch { /* Text input caret positioning is optional. */ }
      return document.activeElement === input;
    },
    speakType: text => {
      if (settings.muted || !('speechSynthesis' in window) || !text) return;
      window.speechSynthesis.cancel();
      const utterance = new SpeechSynthesisUtterance(text);
      utterance.lang = 'ru-RU';
      utterance.volume = Math.max(0, Math.min(1, Number(settings.volume || 0) / 100));
      const speak = () => {
        const voices = window.speechSynthesis.getVoices();
        const ru = voices.find(v => /^ru([_-]|$)/i.test(v.lang));
        if (!ru) return; // Не подменяем русскую подсказку голосом другого языка.
        utterance.voice = ru;
        window.speechSynthesis.speak(utterance);
      };
      if (window.speechSynthesis.getVoices().some(v => /^ru([_-]|$)/i.test(v.lang))) speak();
      else window.speechSynthesis.addEventListener('voiceschanged', speak, { once: true });
    }
  };
  document.addEventListener('DOMContentLoaded', () => { host(); scan(document.body); });
})();
