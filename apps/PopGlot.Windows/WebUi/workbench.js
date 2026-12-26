(() => {
  'use strict';

  const host = window.chrome?.webview ?? null;
  const $ = (sel, root = document) => root.querySelector(sel);
  const $$ = (sel, root = document) => Array.from(root.querySelectorAll(sel));

  const KNOWN_BRANDS = new Set([
    'openai', 'claude', 'deepseek', 'gemini', 'qwen', 'kimi', 'doubao',
    'deepl', 'bing', 'ollama', 'mistral', 'grok', 'caiyun', 'google',
    'zhipu', 'siliconflow', 'groq', 'openrouter', 'lm-studio', 'litellm',
    'youdao', 'mymemory', 'yandex', 'tencent', 'volcengine', 'auto', 'custom',
  ]);

  const SHORT_LANG_LABELS = {
    auto: '自动',
    'zh-CN': '简中',
    'zh-TW': '繁中',
  };

  const MAX_VISIBLE_ENGINES = 6;

  const wbContentArea = $('#wbContentArea');
  const wbSrcInput = $('#wbSrcInput');
  const wbSrcLang = $('#wbSrcLang');
  const wbTgtLang = $('#wbTgtLang');
  const wbSwapLang = $('#wbSwapLang');
  const wbStyleWrap = $('#wbStyleWrap');
  const wbStyleSel = $('#wbStyleSel');
  const wbRunBtn = $('#wbRunBtn');
  const wbStopBtn = $('#wbStopBtn');
  const wbSrcSpeakBtn = $('#wbSrcSpeakBtn');
  const wbSrcCopyBtn = $('#wbSrcCopyBtn');
  const wbSrcClearBtn = $('#wbSrcClearBtn');
  const wbPopFloatBtn = $('#wbPopFloatBtn');
  const wbJumpEnginesBtn = $('#wbJumpEnginesBtn');
  const wbInlineAlert = $('#wbInlineAlert');
  const engToggleStrip = $('#engToggleStrip');
  const wbEngOverflowWrap = $('#wbEngOverflowWrap');
  const wbEngOverflowBtn = $('#wbEngOverflowBtn');
  const wbEngOverflowMenu = $('#wbEngOverflowMenu');
  const wbEngCountBadge = $('#wbEngCountBadge');
  const railButtons = $$('.rail-btn[data-jump]');
  const themeToggle = $('#themeToggleBtn');

  const state = {
    surface: 'workbench',
    theme: 'dark',
    highContrast: false,
    offlineMode: false,
    windowMaximized: false,

    wbRoutes: 1,
    maxComparisonEngines: 6,
    wbSource: '',
    wbSrcLang: 'auto',
    wbTgtLang: 'zh-CN',
    wbStyleId: 'faithful',
    styleSupport: 'Unknown',
    styles: [],
    engines: [],
    activeEngineKey: '',
    activeEngineKeys: [],
    comparisonRoutes: [],
    glossary: [],
    hotkeys: null,

    engineConfigSeq: 0,
    pendingEngineSeq: 0,
    pendingAddedLane: null,
    translateAfterEngineCommit: false,
    isSubmitted: false,
    overflowOpen: false,

    pending: null, // { lane?: number, stale: boolean, requestId: number }
    nextRequestId: 1,
    cancelledRequestIds: new Set(),
    results: [],
    copiedKey: null,
    summaries: {}, // 'lane:0' -> { open, loading, requestId, text, notes, error }
    summarySeq: 1,
    lastStatusError: null,
    shortcutConflict: null,
    lastAlertSignature: '',
  };

  let toastTimer = null;
  function showToast(msg) {
    const node = $('#toastEl');
    if (!node || !msg) return;
    node.textContent = msg;
    node.classList.add('show');
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => node.classList.remove('show'), 1600);
  }

  function createSvgUse(symbolId, width, height) {
    const svgNS = 'http://www.w3.org/2000/svg';
    const svg = document.createElementNS(svgNS, 'svg');
    if (width) svg.setAttribute('width', String(width));
    if (height) svg.setAttribute('height', String(height));
    svg.setAttribute('viewBox', '0 0 24 24');
    svg.setAttribute('aria-hidden', 'true');
    const use = document.createElementNS(svgNS, 'use');
    use.setAttribute('href', `#${symbolId}`);
    svg.appendChild(use);
    return svg;
  }

  function setMaxComparisonEngines(value) {
    if (Number.isInteger(value) && value >= 2) {
      state.maxComparisonEngines = value;
    }
  }

  function getMaxComparisonEngines() {
    return Number.isInteger(state.maxComparisonEngines) && state.maxComparisonEngines >= 2
      ? state.maxComparisonEngines
      : 6;
  }

  function createBrandBadge(brandKey, tooltip = '') {
    const span = document.createElement('span');
    span.className = 'eng-icon lane-badge res-lane-badge';
    if (tooltip) span.title = tooltip;
    const key = String(brandKey || 'custom').toLowerCase();
    const symbolId = KNOWN_BRANDS.has(key) ? `br-${key}` : 'br-custom';
    span.dataset.brandKey = key;
    span.appendChild(createSvgUse(symbolId));
    return span;
  }

  function createCardGrip(index) {
    const grip = el('button', 'res-card-grip');
    grip.type = 'button';
    grip.dataset.cardGrip = String(index);
    grip.setAttribute('aria-keyshortcuts', 'ArrowUp ArrowDown');
    grip.setAttribute('aria-label', `拖动调整第 ${index + 1} 路引擎顺序`);
    grip.title = '拖动排序，或聚焦后按 ↑/↓ 调整顺序';
    const svgNS = 'http://www.w3.org/2000/svg';
    const svg = document.createElementNS(svgNS, 'svg');
    svg.setAttribute('width', '10');
    svg.setAttribute('height', '14');
    svg.setAttribute('viewBox', '0 0 10 14');
    svg.setAttribute('fill', 'currentColor');
    svg.setAttribute('aria-hidden', 'true');
    for (const [cx, cy] of [[3, 3], [7, 3], [3, 7], [7, 7], [3, 11], [7, 11]]) {
      const dot = document.createElementNS(svgNS, 'circle');
      dot.setAttribute('cx', String(cx));
      dot.setAttribute('cy', String(cy));
      dot.setAttribute('r', '1.15');
      svg.appendChild(dot);
    }
    grip.appendChild(svg);
    return grip;
  }

  function el(tag, className, text) {
    const node = document.createElement(tag);
    if (className) node.className = className;
    if (text !== undefined && text !== null) node.textContent = text;
    return node;
  }

  function formatElapsed(ms) {
    if (!ms || ms <= 0) return '';
    return ms < 1000 ? `${Math.round(ms)}ms` : `${(ms / 1000).toFixed(1)}s`;
  }

  function shortLangText(tag, fallbackLabel) {
    return SHORT_LANG_LABELS[tag] || fallbackLabel || tag;
  }

  /* ==================== HOTKEY MATCHING & FORMATTING ==================== */
  const VK_NAME_MAP = {
    0x08: 'Backspace',
    0x09: 'Tab',
    0x0D: 'Enter',
    0x1B: 'Esc',
    0x20: 'Space',
    0x2C: 'PrintScreen',
    0xBA: ';',
    0xBB: '=',
    0xBC: ',',
    0xBD: '-',
    0xBE: '.',
    0xBF: '/',
    0xC0: '`',
    0xDB: '[',
    0xDC: '\\',
    0xDD: ']',
    0xDE: "'",
  };

  function formatVirtualKey(vk) {
    if (!vk) return '';
    if (VK_NAME_MAP[vk]) return VK_NAME_MAP[vk];
    if ((vk >= 0x30 && vk <= 0x39) || (vk >= 0x41 && vk <= 0x5A)) {
      return String.fromCharCode(vk);
    }
    if (vk >= 0x70 && vk <= 0x87) {
      return `F${vk - 0x6F}`;
    }
    return `VK${vk}`;
  }

  function formatHotkeySpec(spec) {
    if (!spec || !spec.virtualKey) return '';
    const parts = [];
    if (spec.modifiers & 8) parts.push('Win');
    if (spec.modifiers & 2) parts.push('Ctrl');
    if (spec.modifiers & 1) parts.push('Alt');
    if (spec.modifiers & 4) parts.push('Shift');
    const keyName = formatVirtualKey(spec.virtualKey);
    if (keyName) parts.push(keyName);
    return parts.join('+');
  }

  function matchHotkeySpec(e, spec) {
    if (!spec || !spec.virtualKey) return false;
    let mods = 0;
    if (e.altKey) mods |= 1;
    if (e.ctrlKey) mods |= 2;
    if (e.shiftKey) mods |= 4;
    if (e.metaKey) mods |= 8;
    const vk = e.keyCode || e.which || 0;
    return mods === spec.modifiers && vk === spec.virtualKey;
  }

  function matchConfiguredHotkey(e, hotkeys) {
    if (!hotkeys) return null;
    if (matchHotkeySpec(e, hotkeys.translate)) return 'translate';
    if (matchHotkeySpec(e, hotkeys.copyResult)) return 'copyResult';
    if (matchHotkeySpec(e, hotkeys.retry)) return 'retry';
    if (matchHotkeySpec(e, hotkeys.star)) return 'star';
    if (matchHotkeySpec(e, hotkeys.speak)) return 'speak';
    if (matchHotkeySpec(e, hotkeys.model)) return 'model';
    if (matchHotkeySpec(e, hotkeys.style)) return 'style';
    if (matchHotkeySpec(e, hotkeys.swap)) return 'swap';
    if (matchHotkeySpec(e, hotkeys.clear)) return 'clear';
    if (matchHotkeySpec(e, hotkeys.settings)) return 'settings';
    if (matchHotkeySpec(e, hotkeys.workbench)) return 'workbench';
    if (matchHotkeySpec(e, hotkeys.library)) return 'library';
    if (matchHotkeySpec(e, hotkeys.engines)) return 'engines';
    if (matchHotkeySpec(e, hotkeys.theme)) return 'theme';
    return null;
  }

  function applyHotkeyHints() {
    const h = state.hotkeys;
    const translateKey = formatHotkeySpec(h?.translate) || 'Ctrl+Enter';
    const swapKey = formatHotkeySpec(h?.swap);
    const styleKey = formatHotkeySpec(h?.style);
    const clearKey = formatHotkeySpec(h?.clear);
    const wbKey = formatHotkeySpec(h?.workbench);
    const libKey = formatHotkeySpec(h?.library);
    const engKey = formatHotkeySpec(h?.engines);
    const setKey = formatHotkeySpec(h?.settings);
    const themeKey = formatHotkeySpec(h?.theme);

    if (wbRunBtn) {
      wbRunBtn.title = `翻译 (${translateKey})`;
      wbRunBtn.setAttribute('aria-keyshortcuts', translateKey);
    }
    if (wbSrcClearBtn) {
      wbSrcClearBtn.title = clearKey ? `清空 (${clearKey})` : '清空';
      if (clearKey) wbSrcClearBtn.setAttribute('aria-keyshortcuts', clearKey);
      else wbSrcClearBtn.removeAttribute('aria-keyshortcuts');
    }
    if (wbSwapLang) {
      wbSwapLang.title = swapKey ? `互换语言 (${swapKey})` : '互换语言';
      if (swapKey) wbSwapLang.setAttribute('aria-keyshortcuts', swapKey);
      else wbSwapLang.removeAttribute('aria-keyshortcuts');
    }
    if (wbStyleSel) {
      const curStyleLabel = [...wbStyleSel.options].find((o) => o.value === wbStyleSel.value)?.textContent || '准确';
      const baseStyleTitle = wbStyleSel.disabled
        ? '公共翻译不支持文字风格；点亮 AI 引擎后生效'
        : `译文风格：${curStyleLabel}`;
      wbStyleSel.title = !wbStyleSel.disabled && styleKey ? `${baseStyleTitle} (${styleKey})` : baseStyleTitle;
      const styleTrigger = $('#wbStyleWrap .c-select-trigger');
      if (styleTrigger) {
        styleTrigger.title = wbStyleSel.title;
        styleTrigger.setAttribute('aria-label', wbStyleSel.title);
        if (!wbStyleSel.disabled && styleKey) styleTrigger.setAttribute('aria-keyshortcuts', styleKey);
        else styleTrigger.removeAttribute('aria-keyshortcuts');
      }
    }
    if (themeToggle) {
      themeToggle.title = themeKey ? `切换浅色 / 深色 (${themeKey})` : '切换浅色 / 深色';
      if (themeKey) themeToggle.setAttribute('aria-keyshortcuts', themeKey);
      else themeToggle.removeAttribute('aria-keyshortcuts');
    }
    railButtons.forEach((btn) => {
      const jump = btn.dataset.jump;
      if (jump === 'workbench') {
        btn.title = wbKey ? `翻译 (${wbKey})` : '翻译';
        if (wbKey) btn.setAttribute('aria-keyshortcuts', wbKey);
        else btn.removeAttribute('aria-keyshortcuts');
      } else if (jump === 'library') {
        btn.title = libKey ? `词库 (${libKey})` : '词库';
        if (libKey) btn.setAttribute('aria-keyshortcuts', libKey);
        else btn.removeAttribute('aria-keyshortcuts');
      } else if (jump === 'engines') {
        btn.title = engKey ? `引擎 (${engKey})` : '引擎';
        if (engKey) btn.setAttribute('aria-keyshortcuts', engKey);
        else btn.removeAttribute('aria-keyshortcuts');
      } else if (jump === 'settings') {
        btn.title = setKey ? `设置 (${setKey})` : '设置';
        if (setKey) btn.setAttribute('aria-keyshortcuts', setKey);
        else btn.removeAttribute('aria-keyshortcuts');
      }
    });
  }

  /* ==================== CUSTOM ACCESSIBLE KEYBOARD SELECTS ==================== */
  const customSelectConfigs = new Map();

  function closeCustomSelectMenu(wrap, restoreFocus = false) {
    if (!wrap) return;
    const wasOpen = wrap.classList.contains('open');
    wrap.classList.remove('open');
    const trigger = $('.c-select-trigger', wrap);
    if (trigger) {
      trigger.setAttribute('aria-expanded', 'false');
      if (wasOpen && restoreFocus) trigger.focus();
    }
  }

  function closeAllCustomSelects(exceptWrap = null, restoreFocus = false) {
    $$('.c-select.open').forEach((w) => {
      if (w !== exceptWrap) closeCustomSelectMenu(w, restoreFocus);
    });
  }

  function focusMenuOption(menu, idx) {
    const opts = $$('.c-opt', menu);
    if (!opts.length) return;
    const safeIdx = ((idx % opts.length) + opts.length) % opts.length;
    const target = opts[safeIdx];
    target.focus();
    target.scrollIntoView?.({ block: 'nearest' });
  }

  function openCustomSelectMenu(wrap, focusMode = 'selected') {
    if (!wrap) return;
    const trigger = $('.c-select-trigger', wrap);
    const menu = $('.c-menu', wrap);
    if (!trigger || !menu || trigger.disabled) return;

    closeAllCustomSelects(wrap, false);
    closeEngineOverflowMenu(false);

    wrap.classList.add('open');
    trigger.setAttribute('aria-expanded', 'true');

    const opts = $$('.c-opt', menu);
    if (!opts.length) return;
    let targetIdx = opts.findIndex((o) => o.classList.contains('selected'));
    if (targetIdx < 0) targetIdx = 0;
    if (focusMode === 'first') targetIdx = 0;
    else if (focusMode === 'last') targetIdx = opts.length - 1;
    focusMenuOption(menu, targetIdx);
  }

  function syncCustomSelect(wrapId, selectEl, options = {}) {
    const wrap = document.getElementById(wrapId);
    if (!wrap || !selectEl) return;

    customSelectConfigs.set(wrapId, { selectEl, options });

    const alignRight = wrap.dataset.align === 'right';
    const iconOnly = Boolean(options.iconOnly);
    const bordered = Boolean(options.bordered);
    const selectedOpt = [...selectEl.options].find((o) => o.value === selectEl.value) || selectEl.options[0];
    const fullText = selectedOpt?.textContent || '';
    const currentText = options.shortLabel
      ? shortLangText(selectedOpt?.value || '', fullText)
      : fullText;
    const menuId = `${wrapId}Menu`;
    const baseLabel = selectEl.getAttribute('aria-label') || options.titlePrefix || '选项';

    let trigger = $('.c-select-trigger', wrap);
    let menu = $('.c-menu', wrap);

    if (!trigger) {
      trigger = document.createElement('button');
      trigger.type = 'button';
      trigger.className = iconOnly
        ? 'icon-btn icon-btn-sm c-select-trigger'
        : `lang-trigger c-select-trigger${bordered ? ' bordered' : ''}`;
      trigger.setAttribute('aria-haspopup', 'listbox');
      trigger.setAttribute('aria-expanded', 'false');
      trigger.setAttribute('aria-controls', menuId);
      trigger.addEventListener('click', (e) => {
        e.stopPropagation();
        if (trigger.disabled) return;
        if (wrap.classList.contains('open')) {
          closeCustomSelectMenu(wrap, false);
        } else {
          openCustomSelectMenu(wrap, 'selected');
        }
      });
      trigger.addEventListener('keydown', (e) => {
        if (trigger.disabled || e.isComposing) return;
        if (e.key === 'ArrowDown' || e.key === 'Enter' || e.key === ' ') {
          e.preventDefault();
          e.stopPropagation();
          if (wrap.classList.contains('open') && (e.key === 'Enter' || e.key === ' ')) {
            closeCustomSelectMenu(wrap, true);
          } else {
            openCustomSelectMenu(wrap, 'selected');
          }
        } else if (e.key === 'ArrowUp') {
          e.preventDefault();
          e.stopPropagation();
          openCustomSelectMenu(wrap, 'last');
        } else if (e.key === 'Escape' && wrap.classList.contains('open')) {
          e.preventDefault();
          e.stopPropagation();
          closeCustomSelectMenu(wrap, true);
        }
      });
      wrap.appendChild(trigger);
    }

    if (!menu) {
      menu = document.createElement('div');
      menu.id = menuId;
      menu.className = `c-menu${alignRight ? ' right' : ''}`;
      menu.setAttribute('role', 'listbox');
      menu.tabIndex = -1;
      menu.addEventListener('keydown', (e) => {
        if (e.isComposing) return;
        const opts = $$('.c-opt', menu);
        if (!opts.length) return;
        const curIdx = opts.indexOf(document.activeElement);

        if (e.key === 'ArrowDown') {
          e.preventDefault();
          e.stopPropagation();
          focusMenuOption(menu, curIdx < 0 ? 0 : curIdx + 1);
        } else if (e.key === 'ArrowUp') {
          e.preventDefault();
          e.stopPropagation();
          focusMenuOption(menu, curIdx < 0 ? opts.length - 1 : curIdx - 1);
        } else if (e.key === 'Home') {
          e.preventDefault();
          e.stopPropagation();
          focusMenuOption(menu, 0);
        } else if (e.key === 'End') {
          e.preventDefault();
          e.stopPropagation();
          focusMenuOption(menu, opts.length - 1);
        } else if (e.key === 'Enter' || e.key === ' ') {
          e.preventDefault();
          e.stopPropagation();
          if (curIdx >= 0) opts[curIdx].click();
        } else if (e.key === 'Escape') {
          e.preventDefault();
          e.stopPropagation();
          closeCustomSelectMenu(wrap, true);
        } else if (e.key === 'Tab') {
          closeCustomSelectMenu(wrap, false);
        } else if (e.key.length === 1 && !e.ctrlKey && !e.altKey && !e.metaKey) {
          const ch = e.key.toLowerCase();
          const start = curIdx >= 0 ? curIdx + 1 : 0;
          for (let offset = 0; offset < opts.length; offset++) {
            const candidateIdx = (start + offset) % opts.length;
            const txt = (opts[candidateIdx].textContent || '').trim().toLowerCase();
            if (txt.startsWith(ch)) {
              e.preventDefault();
              focusMenuOption(menu, candidateIdx);
              break;
            }
          }
        }
      });
      wrap.appendChild(menu);
    }

    menu.setAttribute('aria-label', baseLabel);
    trigger.disabled = Boolean(selectEl.disabled);
    trigger.setAttribute('aria-expanded', String(wrap.classList.contains('open')));
    if (iconOnly) {
      trigger.replaceChildren(createSvgUse(options.iconId || 'ic-sliders', 14, 14));
      trigger.title = selectEl.title || `${options.titlePrefix || '风格'}：${fullText}`;
      trigger.setAttribute('aria-label', trigger.title);
    } else {
      trigger.replaceChildren(
        el('span', '', currentText),
        el('span', 'lang-caret', '▾')
      );
      const accessibleLabel = `${baseLabel}：${fullText}`;
      trigger.title = selectEl.title || accessibleLabel;
      trigger.setAttribute('aria-label', accessibleLabel);
    }

    menu.replaceChildren();
    for (const opt of selectEl.options) {
      const selected = opt.value === selectEl.value;
      const btn = el('button', `c-opt${selected ? ' selected' : ''}`);
      btn.type = 'button';
      btn.tabIndex = -1;
      btn.setAttribute('role', 'option');
      btn.setAttribute('aria-selected', String(selected));
      btn.dataset.value = opt.value;
      if (opt.title) btn.title = opt.title;
      btn.append(
        el('span', '', opt.textContent || ''),
        el('span', '', selected ? '✓' : '')
      );
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        closeCustomSelectMenu(wrap, true);
        if (selectEl.value !== opt.value) {
          selectEl.value = opt.value;
          selectEl.dispatchEvent(new Event('change', { bubbles: true }));
        }
        const cfg = customSelectConfigs.get(wrapId);
        syncCustomSelect(wrapId, selectEl, cfg?.options || options);
      });
      menu.appendChild(btn);
    }
  }

  window.PopGlotSyncCustomSelect = syncCustomSelect;

  document.addEventListener('click', (e) => {
    $$('.c-select.open').forEach((w) => {
      if (!w.contains(e.target)) closeCustomSelectMenu(w, false);
    });
    if (state.overflowOpen && wbEngOverflowWrap && !wbEngOverflowWrap.contains(e.target)) {
      closeEngineOverflowMenu(false);
    }
  });

  function syncAllWorkbenchSelects() {
    syncCustomSelect('wbSrcLangWrap', wbSrcLang, { shortLabel: true });
    syncCustomSelect('wbTgtLangWrap', wbTgtLang, { shortLabel: true });
    syncCustomSelect('wbStyleWrap', wbStyleSel, { iconOnly: true, iconId: 'ic-sliders', titlePrefix: '译文风格' });
    applyHotkeyHints();
  }

  /* ==================== GLOSSARY HIGHLIGHTING ==================== */
  function isAsciiWordChar(ch) {
    return /^[A-Za-z0-9_]$/.test(ch);
  }

  function containsGlossaryTerm(sourceText, term) {
    if (!sourceText || !term) return false;
    const lowSrc = sourceText.toLowerCase();
    const lowTerm = term.toLowerCase();
    const checkLead = isAsciiWordChar(lowTerm[0]);
    const checkTrail = isAsciiWordChar(lowTerm[lowTerm.length - 1]);
    let idx = 0;
    while (idx <= lowSrc.length - lowTerm.length) {
      const found = lowSrc.indexOf(lowTerm, idx);
      if (found < 0) return false;
      const leadOk = !checkLead || found === 0 || !isAsciiWordChar(lowSrc[found - 1]);
      const end = found + lowTerm.length;
      const trailOk = !checkTrail || end >= lowSrc.length || !isAsciiWordChar(lowSrc[end]);
      if (leadOk && trailOk) return true;
      idx = found + 1;
    }
    return false;
  }

  function getMatchedTerms(sourceText) {
    const src = (sourceText || '').trim();
    if (!src || !state.glossary.length) return [];
    return state.glossary.filter((g) => g.enabled && g.sourceTerm && containsGlossaryTerm(src, g.sourceTerm));
  }

  let cachedHighlightKey = null;
  let cachedHighlightSpec = null;

  function getCompiledGlossaryHighlight(sourceText) {
    const src = (sourceText || '').trim();
    if (!src || !state.glossary.length) return null;
    if (cachedHighlightKey &&
        cachedHighlightKey.glossary === state.glossary &&
        cachedHighlightKey.source === src) {
      return cachedHighlightSpec;
    }

    const matched = getMatchedTerms(src).filter((g) => !g.keepOriginal && g.targetTerm);
    if (!matched.length) {
      cachedHighlightKey = { glossary: state.glossary, source: src };
      cachedHighlightSpec = null;
      return null;
    }

    const targetMap = new Map();
    for (const entry of matched) {
      const key = entry.targetTerm.toLowerCase();
      if (!targetMap.has(key)) targetMap.set(key, entry);
    }

    const escaped = [...targetMap.values()]
      .map((e) => e.targetTerm)
      .sort((a, b) => b.length - a.length)
      .map((t) => t.replace(/[.*+?^${}()|[\]\\]/g, '\\$&'));

    const spec = escaped.length
      ? { targetMap, pattern: new RegExp(escaped.join('|'), 'gi') }
      : null;
    cachedHighlightKey = { glossary: state.glossary, source: src };
    cachedHighlightSpec = spec;
    return spec;
  }

  function buildHighlightedFragment(translatedText, sourceText) {
    const frag = document.createDocumentFragment();
    if (!translatedText) return frag;

    const compiled = getCompiledGlossaryHighlight(sourceText);
    if (!compiled) {
      frag.appendChild(document.createTextNode(translatedText));
      return frag;
    }

    const { targetMap, pattern } = compiled;
    pattern.lastIndex = 0;
    let offset = 0;
    for (const match of translatedText.matchAll(pattern)) {
      const idx = match.index ?? 0;
      if (idx > offset) {
        frag.appendChild(document.createTextNode(translatedText.slice(offset, idx)));
      }
      const entry = targetMap.get(match[0].toLowerCase());
      const span = document.createElement('span');
      span.className = 'term-hit';
      span.textContent = match[0];
      if (entry) span.title = `${entry.sourceTerm} → ${entry.targetTerm}`;
      frag.appendChild(span);
      offset = idx + match[0].length;
    }
    if (offset < translatedText.length) {
      frag.appendChild(document.createTextNode(translatedText.slice(offset)));
    }
    return frag;
  }

  function getSurfaceGlossaryHits(sourceText) {
    const compiled = getCompiledGlossaryHighlight(sourceText);
    if (!compiled) return null;
    const hits = [];
    for (const entry of compiled.targetMap.values()) {
      hits.push({ source: entry.sourceTerm, target: entry.targetTerm });
    }
    return hits;
  }

  function renderSurfaceText(container, text, isMarkdown, sourceText) {
    const surface = window.PopGlotTextSurfaces;
    if (surface?.renderRichContent) {
      surface.renderRichContent(container, text, Boolean(isMarkdown), getSurfaceGlossaryHits(sourceText));
      return;
    }
    container.replaceChildren(buildHighlightedFragment(text, sourceText));
  }

  /* ==================== THEME, WINDOW CHROME & NAVIGATION ==================== */
  function setTheme(theme, highContrast = false) {
    state.theme = theme === 'light' ? 'light' : 'dark';
    state.highContrast = Boolean(highContrast);
    document.documentElement.setAttribute('data-theme', state.theme);
    const themeUse = $('#themeIcon use');
    if (themeUse) {
      themeUse.setAttribute('href', state.theme === 'dark' ? '#ic-sun' : '#ic-moon');
    }
    if (themeToggle) {
      const nextLabel = state.theme === 'dark' ? '浅色模式 (T)' : '深色模式 (T)';
      themeToggle.title = nextLabel;
      themeToggle.setAttribute('aria-label', nextLabel);
    }
    if (state.highContrast) {
      document.documentElement.setAttribute('data-high-contrast', 'true');
    } else {
      document.documentElement.removeAttribute('data-high-contrast');
    }
  }

  function updateMaximizeIcons(maximized) {
    state.windowMaximized = Boolean(maximized);
    document.documentElement.toggleAttribute('data-maximized', state.windowMaximized);
    $$('.win-max-use').forEach((u) => {
      u.setAttribute('href', state.windowMaximized ? '#ic-restore' : '#ic-max');
    });
    $$('[data-win-act="max"]').forEach((btn) => {
      const label = state.windowMaximized ? '向下还原' : '最大化';
      btn.title = label;
      btn.setAttribute('aria-label', label);
    });
  }

  function wireWindowBars() {
    if (host && !document.getElementById('wbResizeGrips')) {
      const gripWrap = document.createElement('div');
      gripWrap.id = 'wbResizeGrips';
      gripWrap.setAttribute('aria-hidden', 'true');
      for (const edge of ['t', 'b', 'l', 'r', 'tl', 'tr', 'bl', 'br']) {
        const g = document.createElement('div');
        g.className = `win-resize-grip grip-${edge}`;
        g.dataset.resizeEdge = edge;
        g.addEventListener('dragstart', (e) => e.preventDefault());
        g.addEventListener('pointerdown', (e) => {
          if (e.button !== 0 || state.windowMaximized) return;
          e.preventDefault();
          e.stopPropagation();
          host.postMessage({ type: 'resizeWindow', edge, screenX: e.screenX, screenY: e.screenY });
        });
        gripWrap.appendChild(g);
      }
      document.body.appendChild(gripWrap);
    }

    const dragTargets = [...$$('[data-drag-bar]'), $('#wbRail')].filter(Boolean);
    const interactiveSel = 'button, input, textarea, select, a, .c-select, .seg-group, [role="button"]';
    let dragArmed = false;
    let startX = 0;
    let startY = 0;

    for (const bar of dragTargets) {
      bar.addEventListener('dragstart', (e) => e.preventDefault());
      bar.addEventListener('pointerdown', (e) => {
        if (e.button !== 0) return;
        if (e.target.closest(interactiveSel)) return;
        startX = e.screenX;
        startY = e.screenY;
        dragArmed = true;
      });
      if (bar.hasAttribute('data-drag-bar')) {
        bar.addEventListener('dblclick', (e) => {
          if (e.target.closest(interactiveSel)) return;
          dragArmed = false;
          host?.postMessage({ type: 'toggleMaximize' });
        });
      }
    }

    window.addEventListener('pointermove', (e) => {
      if (!dragArmed) return;
      if ((e.buttons & 1) === 0) {
        dragArmed = false;
        return;
      }
      if (Math.hypot(e.screenX - startX, e.screenY - startY) >= 4) {
        dragArmed = false;
        host?.postMessage({ type: 'dragWindow', screenX: e.screenX, screenY: e.screenY });
      }
    });
    window.addEventListener('pointerup', () => { dragArmed = false; });
    window.addEventListener('pointercancel', () => { dragArmed = false; });

    $$('[data-win-act]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const act = btn.dataset.winAct;
        if (act === 'min') host?.postMessage({ type: 'windowMinimize' });
        else if (act === 'max') host?.postMessage({ type: 'windowMaximize' });
        else if (act === 'close') host?.postMessage({ type: 'windowClose' });
      });
    });
  }

  function setSurface(name, view, customApiDraft, refreshWorkbench = true) {
    if (name === 'help') {
      name = 'settings';
      view = 'help';
    }
    const normalized = (name === 'library' || name === 'engines' || name === 'settings') ? name : 'workbench';
    const prev = state.surface;
    state.surface = normalized;

    closeAllCustomSelects(null, false);
    closeEngineOverflowMenu(false);

    railButtons.forEach((btn) => {
      const active = btn.dataset.jump === normalized;
      btn.classList.toggle('active', active);
      if (active) btn.setAttribute('aria-current', 'page');
      else btn.removeAttribute('aria-current');
    });

    $$('.surface-pane').forEach((pane) => {
      pane.classList.toggle('active', pane.id === `pane-${normalized}`);
    });

    if (normalized === 'library' || normalized === 'engines' || normalized === 'settings') {
      if (normalized === 'engines' && view) {
        const navDetail = { view, customApiDraft: customApiDraft || null };
        window.__popglotPendingEnginesNav = navDetail;
        document.dispatchEvent(new CustomEvent('popglot:engines-view', { detail: navDetail, bubbles: true }));
      }
      if (normalized === 'settings' && view) {
        window.__popglotPendingSettingsTab = view;
        document.dispatchEvent(new CustomEvent('popglot:settings-tab', { detail: view, bubbles: true }));
      }
    } else if (prev !== 'workbench' && refreshWorkbench) {
      host?.postMessage({ type: 'syncState' });
    }
    document.dispatchEvent(new CustomEvent('popglot:surface', { detail: normalized, bubbles: true }));
  }

  function postCopy(text, targetKey, label) {
    if (!text) return;
    if (host) {
      host.postMessage({ type: 'copy', text, targetKey, label: label || '' });
      return;
    }
    navigator.clipboard?.writeText?.(text).then(() => {
      state.copiedKey = targetKey;
      updateResults();
      showToast('已复制');
    });
  }

  function autoResizeSource() {
    if (!wbSrcInput) return;
    wbSrcInput.style.height = 'auto';
    const next = Math.min(168, Math.max(62, wbSrcInput.scrollHeight));
    wbSrcInput.style.height = `${next}px`;
  }

  /* ==================== STREAM COALESCING & CANCELLATION ==================== */
  const pendingStreamLanes = new Map();
  const pendingSummaryDeltas = new Map();
  let streamFlushHandle = null;
  let streamFlushUsesRaf = false;

  function cancelScheduledStreamFlush() {
    if (streamFlushHandle === null) return;
    if (streamFlushUsesRaf && typeof cancelAnimationFrame === 'function') {
      cancelAnimationFrame(streamFlushHandle);
    } else {
      clearTimeout(streamFlushHandle);
    }
    streamFlushHandle = null;
    streamFlushUsesRaf = false;
  }

  function clearPendingStreamUpdates(laneOnly) {
    if (Number.isInteger(laneOnly)) {
      pendingStreamLanes.delete(laneOnly);
      pendingSummaryDeltas.delete(`lane:${laneOnly}`);
      if (pendingStreamLanes.size === 0 && pendingSummaryDeltas.size === 0) {
        cancelScheduledStreamFlush();
      }
      return;
    }
    pendingStreamLanes.clear();
    pendingSummaryDeltas.clear();
    cancelScheduledStreamFlush();
  }

  function flushStreamUpdates() {
    streamFlushHandle = null;
    streamFlushUsesRaf = false;

    const lanesToRender = new Set();
    const pending = state.pending;

    if (pendingStreamLanes.size > 0) {
      for (const [lane, queue] of pendingStreamLanes.entries()) {
        if (!pending || pending.stale) continue;
        const messages = Array.isArray(queue) ? queue : [queue];
        for (const msg of messages) {
          if (typeof msg.RequestId === 'number' && msg.RequestId !== pending.requestId) continue;
          if (state.cancelledRequestIds.has(msg.RequestId)) continue;
          if (msg.IsSnapshot || msg.Result) {
            state.results[lane] = { ...msg.Result, Running: Boolean(msg.Running) };
            lanesToRender.add(lane);
          } else if (typeof msg.Delta === 'string') {
            let cur = state.results[lane];
            if (!cur && msg.Meta) {
              cur = { ...msg.Meta, Text: '', Error: null, Standby: false, Running: true };
              state.results[lane] = cur;
            }
            const curText = cur?.Text || '';
            if (cur && curText.length === msg.Offset) {
              cur.Text = curText + msg.Delta;
              cur.Running = Boolean(msg.Running);
              lanesToRender.add(lane);
            } else {
              host?.postMessage({ type: 'resyncStream', lane, requestId: pending.requestId });
              break;
            }
          }
        }
      }
      pendingStreamLanes.clear();
    }

    if (pendingSummaryDeltas.size > 0) {
      for (const [targetKey, queue] of pendingSummaryDeltas.entries()) {
        const entry = state.summaries[targetKey];
        const messages = Array.isArray(queue) ? queue : [queue];
        for (const msg of messages) {
          if (!entry || entry.requestId !== msg.requestId) continue;
          if (msg.isSnapshot || (typeof msg.text === 'string' && msg.delta === undefined)) {
            entry.text = msg.text || '';
          } else if (typeof msg.delta === 'string') {
            const curText = entry.text || '';
            if (curText.length === msg.offset) {
              entry.text = curText + msg.delta;
            } else {
              host?.postMessage({ type: 'resyncSummary', targetKey, requestId: entry.requestId });
              break;
            }
          }
          const laneMatch = /^lane:(\d+)$/.exec(targetKey);
          if (laneMatch) lanesToRender.add(Number(laneMatch[1]));
        }
      }
      pendingSummaryDeltas.clear();
    }

    for (const lane of lanesToRender) {
      updateResults(lane);
    }
  }

  function scheduleStreamFlush() {
    if (streamFlushHandle !== null) return;
    if (typeof requestAnimationFrame === 'function') {
      streamFlushUsesRaf = true;
      streamFlushHandle = requestAnimationFrame(flushStreamUpdates);
    } else {
      streamFlushUsesRaf = false;
      streamFlushHandle = setTimeout(flushStreamUpdates, 16);
    }
  }

  function cancelActiveSummaries() {
    for (const [targetKey, entry] of Object.entries(state.summaries)) {
      if (!entry || !entry.loading || typeof entry.requestId !== 'number') continue;
      host?.postMessage({
        type: 'cancelSummary',
        targetKey,
        requestId: entry.requestId,
      });
      pendingSummaryDeltas.delete(targetKey);
    }
  }

  function markCancelledRequestId(id) {
    if (typeof id !== 'number') return;
    state.cancelledRequestIds.add(id);
    while (state.cancelledRequestIds.size > 64) {
      const oldest = state.cancelledRequestIds.values().next().value;
      state.cancelledRequestIds.delete(oldest);
    }
  }

  function cancelActiveTranslation(reason = 'stop') {
    clearPendingStreamUpdates();
    if (reason !== 'engine-change') state.translateAfterEngineCommit = false;
    if (reason === 'stop' || reason === 'edit' || reason === 'clear') {
      cancelActiveSummaries();
    }
    const pending = state.pending;
    if (pending && !pending.stale) {
      pending.stale = true;
      markCancelledRequestId(pending.requestId);
      state.pending = null;
      host?.postMessage({
        type: 'cancelTranslation',
        requestId: pending.requestId,
        lane: pending.lane,
        clear: reason === 'clear',
        cancelSummaries: reason === 'edit' || reason === 'clear' || reason === 'stop',
      });
    } else if (reason === 'clear') {
      host?.postMessage({ type: 'cancelTranslation', clear: true, cancelSummaries: true });
    }

    if (reason === 'stop') {
      state.isSubmitted = false;
      for (const entry of Object.values(state.summaries)) {
        if (entry && entry.loading) {
          entry.loading = false;
          entry.isPartial = Boolean(entry.text);
          entry.error = entry.error || '已取消';
        }
      }
      if (Array.isArray(state.results) && state.results.length > 0) {
        state.results = state.results.map((r) => {
          if (!r || !r.Running) return r;
          return {
            ...r,
            Running: false,
            IsCancelled: true,
            Error: r.Error || '已取消',
          };
        });
      }
      updateResults();
    } else if (reason === 'clear') {
      state.isSubmitted = false;
      state.results = [];
      state.copiedKey = null;
      state.summaries = {};
      state.lastStatusError = null;
      updateResults();
    }
  }

  function syncSourceText(value, fromControl) {
    const changed = state.wbSource !== value;
    state.wbSource = value;
    if (fromControl !== 'input' && wbSrcInput && wbSrcInput.value !== value) {
      wbSrcInput.value = value;
    }
    autoResizeSource();
    if (fromControl === 'input') {
      state.isSubmitted = false;
      if (changed) {
        cancelActiveTranslation('edit');
      }
    }
    if (fromControl !== 'restore') {
      invalidateResults();
    }
  }

  function invalidateResults() {
    clearPendingStreamUpdates();
    cancelActiveSummaries();
    if (state.pending) {
      state.pending.stale = true;
      state.cancelledRequestIds.add(state.pending.requestId);
    }
    state.pending = null;
    state.results = [];
    state.copiedKey = null;
    state.summaries = {};
    state.lastStatusError = null;
    updateResults();
  }

  function summarizeShortError(raw, fallback = '翻译失败') {
    const s = String(raw || '').trim();
    if (!s) return fallback;
    if (/超时|timed?\s*out/i.test(s)) return '连接超时';
    if (/429|限流|rate\s*limit|受限|额度|quota/i.test(s)) return '请求受限';
    if (/401|403|api\s*key|密钥|鉴权|unauthorized|invalid.*key/i.test(s)) return '密钥无效';
    if (/混合文本|无法可靠判断|选择原文语言|语言不匹配|same\s*lang/i.test(s)) return '需指定源语言';
    if (/离线|未启用网络|安全离线/i.test(s)) return '离线已拦截';
    if (/取消|cancel/i.test(s)) return '已取消';
    if (/网络|连接|dns|ssl|tls|refused|reset|eof/i.test(s)) return '网络失败';
    if (/ocr|识别/i.test(s)) return '识别失败';
    return fallback;
  }

  function buildCompactErrorNode(rawError, opts = {}) {
    const label = summarizeShortError(rawError, opts.fallback || '翻译失败');
    const detail = String(rawError || '').trim();
    const wrap = el('div', 'err-compact');
    const head = el('div', 'err-compact-head');
    const badge = el('span', 'err-compact-badge');
    badge.append(el('span', 'dot dot-danger'), el('span', '', label));
    head.appendChild(badge);

    const actions = el('div', 'err-compact-actions');
    if (typeof opts.onRetry === 'function') {
      const retryBtn = el('button', 'btn btn-xs', '重试');
      retryBtn.type = 'button';
      retryBtn.addEventListener('click', (e) => {
        e.stopPropagation();
        opts.onRetry();
      });
      actions.appendChild(retryBtn);
    }
    if (opts.showEngines) {
      const engBtn = el('button', 'btn btn-xs', '换引擎');
      engBtn.type = 'button';
      engBtn.addEventListener('click', (e) => {
        e.stopPropagation();
        setSurface('engines');
      });
      actions.appendChild(engBtn);
    }
    head.appendChild(actions);
    wrap.appendChild(head);

    if (detail && detail !== label) {
      const det = el('details', 'err-compact-details');
      det.appendChild(el('summary', '', '详情'));
      det.appendChild(el('div', 'err-compact-body', detail));
      wrap.appendChild(det);
    }
    return wrap;
  }

  function updateInlineAlert() {
    if (!wbInlineAlert) return;
    const rawMsg = state.lastStatusError || state.shortcutConflict || (state.offlineMode ? '离线模式' : '');
    const displayMsg = state.lastStatusError ? summarizeShortError(state.lastStatusError, '操作失败') : rawMsg;
    const sig = `${state.lastStatusError ? 'err' : 'warn'}:${rawMsg}`;
    if (sig === state.lastAlertSignature) return;
    state.lastAlertSignature = sig;
    wbInlineAlert.replaceChildren();
    if (!rawMsg) {
      wbInlineAlert.hidden = true;
      wbInlineAlert.removeAttribute('title');
      return;
    }
    wbInlineAlert.hidden = false;
    wbInlineAlert.title = rawMsg;
    wbInlineAlert.className = state.lastStatusError ? 'wb-alert-bar stat-inline is-error' : 'wb-alert-bar stat-inline';
    wbInlineAlert.append(
      el('span', state.lastStatusError ? 'dot dot-danger' : 'dot dot-warn'),
      el('span', 'stat-inline-text', displayMsg)
    );
  }

  function matchSelectOption(selectEl, rawTag) {
    if (!selectEl || !rawTag || typeof rawTag !== 'string') return null;
    const opts = [...selectEl.options];
    const exact = opts.find((o) => o.value === rawTag);
    if (exact) return exact.value;
    const lower = rawTag.trim().toLowerCase();
    const ci = opts.find((o) => o.value.toLowerCase() === lower);
    if (ci) return ci.value;
    if (lower === 'zh' || lower === 'zh-hans') {
      const zhCn = opts.find((o) => o.value === 'zh-CN');
      if (zhCn) return zhCn.value;
    }
    if (lower === 'zh-hant') {
      const zhTw = opts.find((o) => o.value === 'zh-TW');
      if (zhTw) return zhTw.value;
    }
    return null;
  }

  function populateLanguageSelects(sources, targets) {
    if (Array.isArray(sources) && sources.length) {
      const curSrc = state.wbSrcLang;
      wbSrcLang.replaceChildren();
      for (const opt of sources) {
        const option = document.createElement('option');
        option.value = opt.tag;
        option.textContent = opt.displayName;
        wbSrcLang.appendChild(option);
      }
      if ([...wbSrcLang.options].some((o) => o.value === curSrc)) {
        wbSrcLang.value = curSrc;
      } else {
        state.wbSrcLang = wbSrcLang.value;
      }
    }

    if (Array.isArray(targets) && targets.length) {
      const curTgt = state.wbTgtLang;
      wbTgtLang.replaceChildren();
      for (const opt of targets) {
        const option = document.createElement('option');
        option.value = opt.tag;
        option.textContent = opt.displayName;
        wbTgtLang.appendChild(option);
      }
      if ([...wbTgtLang.options].some((o) => o.value === curTgt)) {
        wbTgtLang.value = curTgt;
      } else {
        state.wbTgtLang = wbTgtLang.value;
      }
    }
    syncAllWorkbenchSelects();
  }

  function populateStyles(styles, activeStyleId, styleSupport) {
    if (Array.isArray(styles) && styles.length) {
      state.styles = styles;
      wbStyleSel.replaceChildren();
      for (const s of styles) {
        const option = document.createElement('option');
        option.value = s.id;
        option.textContent = s.label;
        if (s.description) option.title = s.description;
        wbStyleSel.appendChild(option);
      }
    }
    if (activeStyleId && [...wbStyleSel.options].some((o) => o.value === activeStyleId)) {
      state.wbStyleId = activeStyleId;
      wbStyleSel.value = activeStyleId;
    }
    if (styleSupport) {
      state.styleSupport = styleSupport;
    }
    const isFreeSingle = state.wbRoutes === 1 && state.styleSupport === 'FreeEngine';
    wbStyleSel.disabled = isFreeSingle;
    if (wbStyleWrap) wbStyleWrap.hidden = isFreeSingle;
    if (isFreeSingle) closeCustomSelectMenu(wbStyleWrap, false);
    const curLabel = [...wbStyleSel.options].find((o) => o.value === wbStyleSel.value)?.textContent || '准确';
    wbStyleSel.title = isFreeSingle
      ? '公共翻译不支持文字风格；点亮 AI 引擎后生效'
      : `译文风格：${curLabel}`;
    syncCustomSelect('wbStyleWrap', wbStyleSel, { iconOnly: true, iconId: 'ic-sliders', titlePrefix: '译文风格' });
    applyHotkeyHints();
  }

  /* ==================== ENGINE ICON TOGGLE BAR, OVERFLOW & COUNT ==================== */
  function deriveCommittedEngineKeys() {
    if (state.wbRoutes === 1) {
      if (state.activeEngineKey) return [state.activeEngineKey];
      const first = state.engines[0];
      return first ? [first.key] : [];
    }
    const compKeys = state.comparisonRoutes
      .slice(0, state.wbRoutes)
      .map((r) => r.canonicalKey)
      .filter(Boolean);
    if (compKeys.length > 0) return compKeys;
    return state.engines
      .filter((e) => e.selectableInComparison !== false)
      .slice(0, state.wbRoutes)
      .map((e) => e.key);
  }

  function getActiveEngineKeys() {
    if (Array.isArray(state.activeEngineKeys) && state.activeEngineKeys.length > 0) {
      return [...state.activeEngineKeys];
    }
    return deriveCommittedEngineKeys();
  }

  function getAllEngineCatalogItems() {
    const byKey = new Map();
    for (const eng of state.engines) {
      byKey.set(eng.key, eng);
    }
    for (const r of state.comparisonRoutes) {
      if (r.canonicalKey && !byKey.has(r.canonicalKey)) {
        byKey.set(r.canonicalKey, {
          key: r.canonicalKey,
          shortName: r.displayName,
          modelTag: r.shortDetail || '',
          label: r.shortDetail ? `${r.displayName} · ${r.shortDetail}` : r.displayName,
          brandKey: r.brandKey || 'custom',
          supportsSummary: Boolean(r.supportsSummary),
          selectableInComparison: true,
        });
      }
    }
    return [...byKey.values()];
  }

  function partitionStripEngines(catalog, activeKeys) {
    const byKey = new Map(catalog.map((engine) => [engine.key, engine]));
    const active = activeKeys.map((key) => byKey.get(key)).filter(Boolean);
    const activeSet = new Set(activeKeys);
    const ordered = [...active, ...catalog.filter((engine) => !activeSet.has(engine.key))];
    return {
      visible: ordered.slice(0, MAX_VISIBLE_ENGINES),
      overflow: ordered.slice(MAX_VISIBLE_ENGINES),
    };
  }

  function isEngineStandby(key) {
    const activeKeys = getActiveEngineKeys();
    if (activeKeys.length <= 1) return false;
    const route = state.comparisonRoutes.find((r) => r.canonicalKey === key);
    return Boolean(route?.standby);
  }

  function closeEngineOverflowMenu(restoreFocus = false) {
    state.overflowOpen = false;
    wbEngOverflowWrap?.classList.remove('open');
    if (wbEngOverflowMenu) wbEngOverflowMenu.hidden = true;
    if (wbEngOverflowBtn) {
      wbEngOverflowBtn.setAttribute('aria-expanded', 'false');
      if (restoreFocus) wbEngOverflowBtn.focus();
    }
  }

  function openEngineOverflowMenu(focusMode = 'first') {
    if (!wbEngOverflowWrap || !wbEngOverflowMenu || !wbEngOverflowBtn) return;
    closeAllCustomSelects(null, false);
    state.overflowOpen = true;
    wbEngOverflowWrap.classList.add('open');
    wbEngOverflowMenu.classList.remove('align-left');
    wbEngOverflowMenu.hidden = false;
    if (wbEngOverflowMenu.getBoundingClientRect().left < 50) {
      wbEngOverflowMenu.classList.add('align-left');
    }
    wbEngOverflowBtn.setAttribute('aria-expanded', 'true');

    const opts = $$('.eng-overflow-opt', wbEngOverflowMenu);
    if (!opts.length) return;
    let idx = 0;
    if (focusMode === 'last') idx = opts.length - 1;
    else if (focusMode === 'selected') {
      const checkedIdx = opts.findIndex((o) => o.getAttribute('aria-checked') === 'true');
      idx = checkedIdx >= 0 ? checkedIdx : 0;
    }
    opts[idx].focus();
    opts[idx].scrollIntoView?.({ block: 'nearest' });
  }

  let lastEngineStripSig = null;

  function updateEngineCountBadge(activeKeys) {
    if (!wbEngCountBadge) return;
    const maxEngines = getMaxComparisonEngines();
    const activeCount = Math.max(1, activeKeys.length || state.wbRoutes || 1);
    const standbyCount = activeCount > 1
      ? activeKeys.filter((k) => isEngineStandby(k)).length
      : 0;
    wbEngCountBadge.textContent = `${activeCount}/${maxEngines}`;
    wbEngCountBadge.classList.toggle('has-standby', standbyCount > 0);
    const detailText = standbyCount > 0
      ? `已启用 ${activeCount} 个引擎（最多 ${maxEngines} 个），其中 ${standbyCount} 个为手动触发，点 ▶ 才调用`
      : `已启用 ${activeCount} 个引擎（最多 ${maxEngines} 个）`;
    wbEngCountBadge.title = detailText;
    wbEngCountBadge.setAttribute('aria-label', detailText);
  }

  function renderEngineToggleStrip() {
    if (!engToggleStrip) return;

    const maxEngines = getMaxComparisonEngines();
    const activeKeys = getActiveEngineKeys();
    const catalog = getAllEngineCatalogItems();
    const stripSig = [
      maxEngines,
      state.wbRoutes,
      state.activeEngineKey || '',
      activeKeys.map((k) => `${k}:${isEngineStandby(k) ? 1 : 0}`).join(','),
      catalog.map((e) => `${e.key}:${e.brandKey || ''}:${e.label || ''}:${e.modelTag || ''}`).join(','),
    ].join('||');
    if (lastEngineStripSig === stripSig) return;
    lastEngineStripSig = stripSig;

    engToggleStrip.replaceChildren();

    const activeSet = new Set(activeKeys);
    const { visible, overflow } = partitionStripEngines(catalog, activeKeys);

    for (const eng of visible) {
      const isOn = activeSet.has(eng.key);
      const isSole = isOn && activeSet.size <= 1;
      const standby = isOn && isEngineStandby(eng.key);
      const pill = el('button', `eng-pill${isOn ? ' on' : ''}${standby ? ' is-standby' : ''}`);
      pill.type = 'button';
      pill.dataset.engKey = eng.key;
      pill.setAttribute('aria-pressed', String(isOn));
      const baseName = eng.label || eng.shortName || eng.key;
      const stateSuffix = isSole
        ? '（当前唯一启用引擎）'
        : isOn
          ? (standby ? '（手动触发，点击移出对比）' : '（点击移出对比）')
          : eng.key === 'FreeProvider:Auto' ? '（切换为单路自动优选）' : '（加入多路对比）';
      pill.title = `${baseName}${stateSuffix}`;
      pill.setAttribute('aria-label', pill.title);
      const bKey = String(eng.brandKey || 'custom').toLowerCase();
      const sym = KNOWN_BRANDS.has(bKey) ? `br-${bKey}` : 'br-custom';
      pill.appendChild(createSvgUse(sym, 14, 14));
      pill.addEventListener('click', () => handleEnginePillToggle(eng));
      engToggleStrip.appendChild(pill);
    }

    if (wbEngOverflowWrap && wbEngOverflowBtn && wbEngOverflowMenu) {
      if (overflow.length === 0) {
        closeEngineOverflowMenu(false);
        wbEngOverflowWrap.hidden = true;
        wbEngOverflowMenu.replaceChildren();
      } else {
        wbEngOverflowWrap.hidden = false;
        wbEngOverflowBtn.textContent = `+${overflow.length}`;
        const overflowLabel = `更多引擎（还有 ${overflow.length} 个）`;
        wbEngOverflowBtn.title = overflowLabel;
        wbEngOverflowBtn.setAttribute('aria-label', overflowLabel);

        wbEngOverflowMenu.replaceChildren();
        for (const eng of overflow) {
          const isOn = activeSet.has(eng.key);
          const standby = isOn && isEngineStandby(eng.key);
          const item = el('button', `c-opt eng-overflow-opt${isOn ? ' selected' : ''}`);
          item.type = 'button';
          item.tabIndex = -1;
          item.setAttribute('role', 'menuitemcheckbox');
          item.setAttribute('aria-checked', String(isOn));
          item.dataset.engKey = eng.key;

          const main = el('span', 'eng-overflow-main');
          main.appendChild(createBrandBadge(eng.brandKey || 'custom'));
          const textWrap = el('span', 'eng-overflow-text');
          textWrap.appendChild(el('span', 'eng-overflow-name', eng.shortName || eng.label || eng.key));
          if (eng.modelTag) {
            textWrap.appendChild(el('span', 'eng-overflow-meta mono', eng.modelTag));
          }
          main.appendChild(textWrap);

          const tail = el('span', 'eng-overflow-tail');
          if (standby) tail.appendChild(el('span', 'eng-standby-chip', '手动'));
          if (isOn) tail.appendChild(el('span', '', '✓'));

          item.append(main, tail);
          item.addEventListener('click', (e) => {
            e.stopPropagation();
            closeEngineOverflowMenu(true);
            handleEnginePillToggle(eng);
          });
          wbEngOverflowMenu.appendChild(item);
        }
      }
    }

    updateEngineCountBadge(activeKeys);
  }

  function buildOptimisticComparisonRoutes(keys) {
    const prevByKey = new Map();
    for (const r of state.comparisonRoutes) {
      if (r.canonicalKey) prevByKey.set(r.canonicalKey, r);
    }
    const engByKey = new Map();
    for (const e of state.engines) {
      if (e.key) engByKey.set(e.key, e);
    }
    return keys.map((key) => {
      const prev = prevByKey.get(key);
      if (prev) return prev;
      const eng = engByKey.get(key);
      return {
        canonicalKey: key,
        displayName: eng?.shortName || eng?.label || key,
        shortDetail: eng?.modelTag || '',
        brandKey: eng?.brandKey || 'custom',
        standby: false,
        supportsSummary: Boolean(eng?.supportsSummary),
        profileId: eng?.kind === 'Profile' ? eng.id : null,
      };
    });
  }

  function isPrefixKeys(prefix, full) {
    if (prefix.length >= full.length) return false;
    for (let i = 0; i < prefix.length; i++) {
      if (prefix[i] !== full[i]) return false;
    }
    return true;
  }

  function commitWorkbenchEngineKeys(nextKeys, retranslateRequested) {
    const prevKeys = getActiveEngineKeys();
    const isAddOne = nextKeys.length === prevKeys.length + 1 && isPrefixKeys(prevKeys, nextKeys);
    const prevSet = new Set(prevKeys);
    const isSubsetRemoval = nextKeys.length > 0 && nextKeys.length < prevKeys.length && nextKeys.every((k) => prevSet.has(k));
    const hasExistingResults = state.results.some((r) => r && (r.Text || r.Running));
    const preserveOnAdd = isAddOne && Boolean(state.wbSource.trim()) && (state.isSubmitted || hasExistingResults);
    const preserveOnRemove = isSubsetRemoval && hasExistingResults;

    let shouldRetranslate = Boolean(retranslateRequested && state.isSubmitted && state.wbSource.trim());

    if (preserveOnAdd) {
      shouldRetranslate = false;
      state.pendingAddedLane = nextKeys.length - 1;
      state.lastStatusError = null;
    } else if (preserveOnRemove) {
      shouldRetranslate = false;
      state.pendingAddedLane = null;
      remapLanesByPermutation(prevKeys, nextKeys);
      state.lastStatusError = null;
    } else {
      state.pendingAddedLane = null;
      cancelActiveTranslation('engine-change');
      state.results = [];
      state.copiedKey = null;
      state.summaries = {};
      state.lastStatusError = null;
    }

    state.activeEngineKeys = [...nextKeys];
    state.wbRoutes = nextKeys.length;
    if (nextKeys.length === 1) {
      state.activeEngineKey = nextKeys[0];
    } else {
      state.comparisonRoutes = buildOptimisticComparisonRoutes(nextKeys);
    }

    const seq = ++state.engineConfigSeq;
    state.pendingEngineSeq = seq;

    drawLayout();

    host?.postMessage({
      type: 'setWorkbenchEngines',
      keys: nextKeys,
      seq,
      retranslate: shouldRetranslate,
    });
  }

  function handleEnginePillToggle(eng) {
    const curKeys = getActiveEngineKeys();
    const isOn = curKeys.includes(eng.key);

    // Last enabled engine click must NEVER translate or disable itself
    if (isOn && curKeys.length <= 1) {
      showToast('至少保留 1 个启用引擎');
      return;
    }

    let nextKeys;
    if (isOn) {
      nextKeys = curKeys.filter((k) => k !== eng.key);
    } else {
      const maxEngines = getMaxComparisonEngines();
      if (curKeys.length >= maxEngines) {
        showToast(`最多同时开启 ${maxEngines} 个引擎`);
        return;
      }
      nextKeys = [...curKeys, eng.key];
    }

    commitWorkbenchEngineKeys(nextKeys, true);
  }

  /* ==================== LANE REORDER & VERTICAL STACKED RESULT CARDS ==================== */
  let lastLayoutSig = null;

  function isSameKeyOrder(a, b) {
    if (a.length !== b.length) return false;
    for (let i = 0; i < a.length; i++) {
      if (a[i] !== b[i]) return false;
    }
    return true;
  }

  function isKeyPermutation(a, b) {
    if (a.length !== b.length || a.length === 0) return false;
    const setA = new Set(a);
    const setB = new Set(b);
    if (setA.size !== a.length || setB.size !== b.length) return false;
    for (const key of setA) {
      if (!setB.has(key)) return false;
    }
    return true;
  }

  function remapLanesByPermutation(prevKeys, nextKeys) {
    const oldIndexByKey = new Map();
    prevKeys.forEach((k, idx) => oldIndexByKey.set(k, idx));
    const newIndexByOld = new Map();
    nextKeys.forEach((k, newIdx) => {
      const oldIdx = oldIndexByKey.get(k);
      if (oldIdx !== undefined) newIndexByOld.set(oldIdx, newIdx);
    });

    if (Array.isArray(state.results) && state.results.length > 0) {
      const remapped = [];
      for (let newIdx = 0; newIdx < nextKeys.length; newIdx++) {
        const oldIdx = oldIndexByKey.get(nextKeys[newIdx]);
        if (oldIdx !== undefined && state.results[oldIdx] !== undefined) {
          remapped[newIdx] = state.results[oldIdx];
        }
      }
      state.results = remapped;
    }

    const prevSummaries = state.summaries || {};
    const nextSummaries = {};
    for (const [sumKey, entry] of Object.entries(prevSummaries)) {
      const match = /^lane:(\d+)$/.exec(sumKey);
      if (match) {
        const newIdx = newIndexByOld.get(Number(match[1]));
        if (newIdx !== undefined) {
          nextSummaries[`lane:${newIdx}`] = entry;
        }
      } else {
        nextSummaries[sumKey] = entry;
      }
    }
    state.summaries = nextSummaries;

    if (typeof state.copiedKey === 'string') {
      const match = /^lane:(\d+)$/.exec(state.copiedKey);
      if (match) {
        const newIdx = newIndexByOld.get(Number(match[1]));
        state.copiedKey = newIdx !== undefined ? `lane:${newIdx}` : null;
      }
    }

    const orderChanged = !isSameKeyOrder(prevKeys, nextKeys);
    if (state.pending && !state.pending.stale && orderChanged) {
      cancelActiveTranslation('engine-change');
    } else if (state.pending && Number.isInteger(state.pending.lane)) {
      const newIdx = newIndexByOld.get(state.pending.lane);
      if (newIdx !== undefined) state.pending.lane = newIdx;
      else cancelActiveTranslation('engine-change');
    } else if (state.pending && !state.pending.stale && prevKeys.length !== nextKeys.length) {
      cancelActiveTranslation('engine-change');
    }

    if (pendingStreamLanes.size > 0) {
      const remappedStreams = new Map();
      for (const [oldLane, queue] of pendingStreamLanes.entries()) {
        const newIdx = newIndexByOld.get(oldLane);
        if (newIdx !== undefined) {
          const items = Array.isArray(queue) ? queue : [queue];
          remappedStreams.set(newIdx, items.map((m) => ({ ...m, Lane: newIdx })));
        }
      }
      pendingStreamLanes.clear();
      for (const [lane, list] of remappedStreams.entries()) {
        pendingStreamLanes.set(lane, list);
      }
    }
  }

  function reorderWorkbenchLanes(fromIdx, toIdx, options = {}) {
    if (state.wbRoutes < 2) return;
    const prevKeys = getActiveEngineKeys();
    if (
      fromIdx === toIdx ||
      fromIdx < 0 ||
      toIdx < 0 ||
      fromIdx >= prevKeys.length ||
      toIdx >= prevKeys.length
    ) {
      return;
    }

    const nextKeys = [...prevKeys];
    const [movedKey] = nextKeys.splice(fromIdx, 1);
    nextKeys.splice(toIdx, 0, movedKey);

    remapLanesByPermutation(prevKeys, nextKeys);
    state.activeEngineKeys = nextKeys;
    state.comparisonRoutes = buildOptimisticComparisonRoutes(nextKeys);

    const seq = ++state.engineConfigSeq;
    state.pendingEngineSeq = seq;

    renderEngineToggleStrip();
    updateResults();

    if (Number.isInteger(options.focusGripIndex)) {
      wbContentArea?.querySelector(`[data-card-grip="${options.focusGripIndex}"]`)?.focus();
    }

    host?.postMessage({
      type: 'setWorkbenchEngines',
      keys: nextKeys,
      seq,
      retranslate: false,
      reorderOnly: true,
    });
  }

  function wireCardReorder() {
    if (!wbContentArea) return;
    let drag = null;

    const clearDragVisuals = () => {
      $$('.res-card', wbContentArea).forEach((c) => {
        c.classList.remove('dragging', 'drop-before', 'drop-after');
      });
    };

    const endDrag = (commit, clientY) => {
      if (!drag) return;
      const { from, to, moved, pointerId, captureEl } = drag;
      clearDragVisuals();
      drag = null;
      try {
        if (captureEl?.hasPointerCapture?.(pointerId)) {
          captureEl.releasePointerCapture(pointerId);
        }
      } catch {
        // Synthetic test pointer events may not have active capture.
      }
      if (commit && moved && from !== to) {
        reorderWorkbenchLanes(from, to);
      }
      void clientY;
    };

    wbContentArea.addEventListener('pointerdown', (event) => {
      if (state.wbRoutes < 2 || !event.isPrimary || event.button !== 0) return;
      const handle = event.target.closest('[data-card-grip], .res-card-lead');
      if (!handle) return;
      const card = handle.closest('.res-card[data-lane]');
      if (!card) return;
      const from = Number(card.dataset.lane);
      if (!Number.isInteger(from)) return;
      drag = {
        pointerId: event.pointerId,
        startY: event.clientY,
        from,
        to: from,
        moved: false,
        captureEl: handle,
      };
      try {
        handle.setPointerCapture(event.pointerId);
      } catch {
        // Synthetic pointer events in unit tests do not register active pointer IDs.
      }
    });

    const handlePointerMove = (event) => {
      if (!drag || drag.pointerId !== event.pointerId) return;
      if (!drag.moved && Math.abs(event.clientY - drag.startY) < 4) return;
      const cards = $$('.res-card', wbContentArea);
      if (cards.length < 2 || drag.from >= cards.length) {
        endDrag(false);
        return;
      }
      drag.moved = true;
      cards[drag.from].classList.add('dragging');

      const hit = cards.findIndex((row) => event.clientY <= row.getBoundingClientRect().bottom);
      const target = hit === -1 ? cards.length - 1 : hit;
      if (drag.to !== target && cards[drag.to]) {
        cards[drag.to].classList.remove('drop-before', 'drop-after');
      }
      drag.to = target;
      if (target !== drag.from && cards[target]) {
        cards[target].classList.add(target < drag.from ? 'drop-before' : 'drop-after');
      }
    };

    wbContentArea.addEventListener('pointermove', handlePointerMove);
    window.addEventListener('pointermove', handlePointerMove);
    wbContentArea.addEventListener('pointerup', (event) => {
      if (drag && drag.pointerId === event.pointerId) endDrag(true, event.clientY);
    });
    window.addEventListener('pointerup', (event) => {
      if (drag && drag.pointerId === event.pointerId) endDrag(true, event.clientY);
    });
    wbContentArea.addEventListener('pointercancel', (event) => {
      if (drag && drag.pointerId === event.pointerId) endDrag(false);
    });
    wbContentArea.addEventListener('lostpointercapture', (event) => {
      if (drag && drag.pointerId === event.pointerId) endDrag(false);
    });

    wbContentArea.addEventListener('keydown', (event) => {
      const grip = event.target.closest('[data-card-grip]');
      if (!grip || state.wbRoutes < 2) return;
      if (event.key === 'Escape') {
        if (drag) endDrag(false);
        return;
      }
      if (event.key !== 'ArrowUp' && event.key !== 'ArrowDown') return;
      event.preventDefault();
      const from = Number(grip.dataset.cardGrip);
      const cards = $$('.res-card', wbContentArea);
      const to = from + (event.key === 'ArrowUp' ? -1 : 1);
      if (to >= 0 && to < cards.length && to !== from) {
        reorderWorkbenchLanes(from, to, { focusGripIndex: to });
      }
    });
  }

  function createResultCard(i, count) {
    const card = el('article', `res-card wb-col${count >= 2 ? ' is-reorderable' : ''}`);
    card.dataset.lane = String(i);

    const lead = el('div', 'res-card-lead');
    const grip = createCardGrip(i);
    grip.hidden = count < 2;
    const badge = createBrandBadge('custom');
    lead.append(grip, badge);

    const main = el('div', 'res-card-main');
    const runBar = el('div', 'run-bar');
    runBar.hidden = true;
    runBar.appendChild(el('div', 'run-bar-fill'));

    const textBox = el('div', 'trans-hero lane-text');
    if (count === 1 && i === 0) {
      textBox.id = 'wbSingleTransText';
    }

    const noteBox = el('div', 'inline-note lane-note');
    noteBox.hidden = true;

    main.append(runBar, textBox, noteBox);

    const tools = el('div', 'res-card-tools');

    const manualTag = el('span', 'lane-manual-tag', '手动');
    manualTag.hidden = true;

    const runBtn = el('button', 'icon-btn icon-btn-sm lane-run-btn');
    runBtn.type = 'button';
    runBtn.title = '运行此引擎';
    runBtn.setAttribute('aria-label', '运行此引擎');
    runBtn.hidden = true;
    runBtn.appendChild(createSvgUse('ic-play', 13, 13));
    runBtn.addEventListener('click', () => {
      const laneIdx = Number(card.dataset.lane);
      runTranslation(state.wbRoutes === 1 ? undefined : laneIdx);
    });

    const sumBtn = el('button', 'icon-btn icon-btn-sm lane-sum-btn');
    sumBtn.type = 'button';
    sumBtn.title = '提炼要点';
    sumBtn.setAttribute('aria-label', '提炼要点');
    sumBtn.hidden = true;
    sumBtn.appendChild(createSvgUse('ic-spark', 13.5, 13.5));
    sumBtn.addEventListener('click', () => {
      const laneIdx = Number(card.dataset.lane);
      toggleSummary(`lane:${laneIdx}`, laneIdx);
    });

    const spkBtn = el('button', 'icon-btn icon-btn-sm lane-speak-btn');
    spkBtn.type = 'button';
    spkBtn.title = '朗读';
    spkBtn.setAttribute('aria-label', '朗读译文');
    spkBtn.hidden = true;
    spkBtn.appendChild(createSvgUse('ic-spk', 13.5, 13.5));
    spkBtn.addEventListener('click', () => {
      const laneIdx = Number(card.dataset.lane);
      const res = state.results[laneIdx];
      if (res?.Text) host?.postMessage({ type: 'speakText', text: res.Text, lang: state.wbTgtLang });
    });

    const copyBtn = el('button', 'icon-btn icon-btn-sm lane-copy-btn');
    copyBtn.type = 'button';
    copyBtn.title = '复制';
    copyBtn.setAttribute('aria-label', '复制译文');
    copyBtn.hidden = true;
    copyBtn.dataset.copied = 'false';
    copyBtn.appendChild(createSvgUse('ic-copy', 13.5, 13.5));
    copyBtn.addEventListener('click', () => {
      const laneIdx = Number(card.dataset.lane);
      const res = state.results[laneIdx];
      if (res?.Text) postCopy(res.Text, `lane:${laneIdx}`, res.Label);
    });

    const retryBtn = el('button', 'icon-btn icon-btn-sm lane-retry-btn');
    retryBtn.type = 'button';
    retryBtn.title = '重试';
    retryBtn.setAttribute('aria-label', '重试');
    retryBtn.hidden = true;
    retryBtn.appendChild(createSvgUse('ic-retry', 13, 13));
    retryBtn.addEventListener('click', () => {
      const laneIdx = Number(card.dataset.lane);
      runTranslation(state.wbRoutes === 1 ? undefined : laneIdx);
    });

    tools.append(manualTag, runBtn, sumBtn, spkBtn, copyBtn, retryBtn);
    card.append(lead, main, tools);
    return card;
  }

  function drawLayout() {
    renderEngineToggleStrip();

    const count = Math.max(1, Math.min(getMaxComparisonEngines(), state.wbRoutes || 1));
    const mode = count === 1 ? 'single' : 'multi';
    const layoutSig = `${mode}:${count}`;
    const existingCards = $$('.res-card', wbContentArea);

    if (lastLayoutSig === layoutSig && existingCards.length === count) {
      existingCards.forEach((card, i) => {
        card.dataset.lane = String(i);
        card.classList.toggle('is-reorderable', count >= 2);
        const grip = card.querySelector('.res-card-grip');
        if (grip) {
          grip.hidden = count < 2;
          grip.dataset.cardGrip = String(i);
        }
        const textBox = card.querySelector('.lane-text');
        if (textBox) {
          if (count === 1 && i === 0) textBox.id = 'wbSingleTransText';
          else if (textBox.id === 'wbSingleTransText') textBox.removeAttribute('id');
        }
      });
    } else {
      lastLayoutSig = layoutSig;
      wbContentArea.replaceChildren();
      for (let i = 0; i < count; i++) {
        wbContentArea.appendChild(createResultCard(i, count));
      }
    }

    populateStyles(null, null, state.styleSupport);
    updateResults();
  }

  function resolveIdleMetaForSlot(index) {
    const activeKeys = getActiveEngineKeys();
    if (state.wbRoutes === 1) {
      const targetKey = activeKeys[0] || state.activeEngineKey;
      const active = state.engines.find((e) => e.key === targetKey) || state.engines[0];
      return {
        brandKey: active?.brandKey || 'custom',
        name: active?.shortName || active?.label || '翻译引擎',
        detail: active?.modelTag || '',
        standby: false,
        supportsSummary: Boolean(active?.supportsSummary),
      };
    }
    const route = state.comparisonRoutes[index];
    if (route) {
      return {
        brandKey: route.brandKey || 'custom',
        name: route.displayName || `引擎 ${index + 1}`,
        detail: route.shortDetail || '',
        standby: Boolean(route.standby),
        supportsSummary: Boolean(route.supportsSummary),
      };
    }
    const fallbackKey = activeKeys[index];
    const fallbackEng = (fallbackKey && state.engines.find((e) => e.key === fallbackKey))
      || state.engines.filter((e) => e.selectableInComparison !== false)[index];
    return {
      brandKey: fallbackEng?.brandKey || 'custom',
      name: fallbackEng?.shortName || `引擎 ${index + 1}`,
      detail: fallbackEng?.modelTag || '',
      standby: false,
      supportsSummary: Boolean(fallbackEng?.supportsSummary),
    };
  }

  function updateCardSlot(card, index, pending) {
    const res = state.results[index] || null;
    const idleMeta = resolveIdleMetaForSlot(index);
    const running = Boolean(
      pending &&
      (pending.lane === index || (pending.lane === undefined && (res ? res.Running : !idleMeta.standby)))
    );
    const isStandby = Boolean(!running && state.wbRoutes > 1 && (res ? res.Standby : (idleMeta.standby && !res)));
    const hasError = Boolean(!running && res?.Error);
    const hasText = Boolean(res?.Text);

    card.classList.toggle('is-standby', isStandby);
    card.classList.toggle('is-reorderable', state.wbRoutes >= 2);

    const brandKey = String(res?.BrandKey || idleMeta.brandKey || 'custom').toLowerCase();
    const name = res?.Label || idleMeta.name;
    const detail = res?.Detail || idleMeta.detail;
    const latency = res?.ElapsedMs > 0 ? formatElapsed(res.ElapsedMs) : '';
    const tooltipParts = [name, detail && detail !== name ? detail : '', latency].filter(Boolean);
    const tooltip = tooltipParts.join(' · ');

    const grip = card.querySelector('.res-card-grip');
    if (grip) {
      grip.hidden = state.wbRoutes < 2;
      grip.dataset.cardGrip = String(index);
      grip.setAttribute('aria-label', `拖动调整 ${name} 的顺序，当前第 ${index + 1} 位`);
    }

    const oldBadge = card.querySelector('.lane-badge');
    if (oldBadge) {
      if (oldBadge.dataset.brandKey !== brandKey) {
        const nextBadge = createBrandBadge(brandKey, tooltip);
        oldBadge.replaceWith(nextBadge);
      } else if (oldBadge.title !== tooltip) {
        oldBadge.title = tooltip;
      }
    }

    const runBar = card.querySelector('.run-bar');
    runBar.hidden = !running;

    const textBox = card.querySelector('.lane-text');
    const showsTranslation = hasText || Boolean(running && res?.Text);
    textBox.className = showsTranslation
      ? 'trans-hero trans-text lane-text'
      : 'trans-hero lane-text';

    if (running) {
      if (res?.Text) {
        if (textBox.firstElementChild?.classList.contains('lane-placeholder')) {
          textBox.replaceChildren();
        }
        window.PopGlotTextSurfaces.updateStreamTextIncremental(textBox, res.Text);
      } else if (!textBox.firstElementChild?.classList.contains('lane-placeholder') || textBox.childNodes.length !== 1) {
        textBox.replaceChildren(el('span', 'lane-placeholder', '翻译中…'));
      }
    } else {
      textBox.replaceChildren();
      if (isStandby) {
        textBox.appendChild(el('span', 'lane-placeholder', '点击右侧 ▶ 翻译'));
      } else if (hasText) {
        const renderMd = Boolean(res?.IsMarkdown) || (!res?.IsPartial && !hasError);
        renderSurfaceText(textBox, res.Text, renderMd, state.wbSource);
        if (hasError) {
          const partialNote = buildCompactErrorNode(res.Error, {
            fallback: '未完成',
            onRetry: () => runTranslation(state.wbRoutes > 1 ? index : undefined),
          });
          partialNote.style.marginTop = '8px';
          textBox.appendChild(partialNote);
        }
      } else if (hasError) {
        textBox.appendChild(buildCompactErrorNode(res.Error, {
          fallback: '翻译失败',
          showEngines: true,
          onRetry: () => runTranslation(state.wbRoutes > 1 ? index : undefined),
        }));
      } else {
        const translateHint = (formatHotkeySpec(state.hotkeys?.translate) || 'Ctrl+Enter').replace('Enter', '↵');
        textBox.appendChild(el('span', 'lane-placeholder', state.wbSource.trim() ? `按 ${translateHint} 翻译` : '译文显示在此处'));
      }
    }

    const sumKey = `lane:${index}`;
    const summaryState = state.summaries[sumKey];
    const supportsSummary = res ? Boolean(res.SupportsSummary) : idleMeta.supportsSummary;

    const manualTag = card.querySelector('.lane-manual-tag');
    if (manualTag) manualTag.hidden = !isStandby;

    const runBtn = card.querySelector('.lane-run-btn');
    runBtn.hidden = !isStandby;
    runBtn.disabled = Boolean(pending) || !state.wbSource.trim();

    const sumBtn = card.querySelector('.lane-sum-btn');
    sumBtn.hidden = running || isStandby || !hasText || !supportsSummary;
    sumBtn.classList.toggle('active', Boolean(summaryState?.open));
    sumBtn.setAttribute('aria-expanded', String(Boolean(summaryState?.open)));

    const spkBtn = card.querySelector('.lane-speak-btn');
    spkBtn.hidden = running || isStandby || !hasText;

    const copyBtn = card.querySelector('.lane-copy-btn');
    copyBtn.hidden = running || isStandby || !hasText;
    const isCopied = state.copiedKey === sumKey;
    copyBtn.classList.toggle('active', isCopied);
    if (copyBtn.dataset.copied !== String(isCopied)) {
      copyBtn.dataset.copied = String(isCopied);
      copyBtn.replaceChildren(createSvgUse(isCopied ? 'ic-check' : 'ic-copy', 13.5, 13.5));
    }

    const retryBtn = card.querySelector('.lane-retry-btn');
    retryBtn.hidden = running || isStandby || (!hasError && !hasText);
    retryBtn.disabled = Boolean(pending);

    const noteBox = card.querySelector('.lane-note');
    if (summaryState?.open && hasText) {
      noteBox.hidden = false;
      const isPartialSummary = Boolean(summaryState.isPartial && summaryState.text);
      noteBox.className = summaryState.error
        ? (isPartialSummary ? 'inline-note is-warning lane-note' : 'inline-note is-error lane-note')
        : 'inline-note lane-note';
      if (summaryState.text) {
        if (summaryState.loading && !summaryState.error && !summaryState.isMarkdown) {
          let streamBody = noteBox.firstElementChild;
          if (!streamBody || !streamBody.classList.contains('summary-stream-body') || noteBox.childElementCount !== 1) {
            noteBox.replaceChildren();
            streamBody = el('div', 'summary-stream-body');
            noteBox.appendChild(streamBody);
          }
          window.PopGlotTextSurfaces.updateStreamTextIncremental(streamBody, summaryState.text);
        } else {
          noteBox.replaceChildren();
          const summaryBody = el('div');
          const renderMd = Boolean(summaryState.isMarkdown) || !summaryState.loading;
          renderSurfaceText(summaryBody, summaryState.text, renderMd, state.wbSource);
          noteBox.appendChild(summaryBody);
          if (summaryState.notes && !summaryState.error) {
            const notesEl = el('div', 'inline-note-meta');
            renderSurfaceText(notesEl, summaryState.notes, true, state.wbSource);
            noteBox.appendChild(notesEl);
          }
          if (summaryState.error) {
            noteBox.appendChild(buildCompactErrorNode(summaryState.error, { fallback: isPartialSummary ? '要点未完整' : '要点失败' }));
          }
        }
      } else if (summaryState.error) {
        noteBox.replaceChildren();
        noteBox.appendChild(buildCompactErrorNode(summaryState.error, { fallback: '要点失败' }));
      } else if (summaryState.loading) {
        noteBox.replaceChildren();
        noteBox.textContent = '正在提炼要点…';
      }
    } else if (!running && !isStandby && res?.Explanation) {
      noteBox.replaceChildren();
      noteBox.hidden = false;
      noteBox.className = 'inline-note lane-note';
      renderSurfaceText(noteBox, res.Explanation, true, state.wbSource);
      noteBox.classList.add('inline-note', 'lane-note');
    } else {
      noteBox.replaceChildren();
      noteBox.hidden = true;
    }
  }

  function updateResults(onlyLane) {
    const pendingActive = Boolean(state.pending && !state.pending.stale);
    const hasSrc = Boolean(state.wbSource.trim());
    if (wbStopBtn) wbStopBtn.hidden = !pendingActive;
    wbRunBtn.disabled = !host || !hasSrc || pendingActive;
    if (wbSrcSpeakBtn) wbSrcSpeakBtn.disabled = !hasSrc;
    if (wbSrcCopyBtn) wbSrcCopyBtn.disabled = !hasSrc;
    if (wbSrcClearBtn) wbSrcClearBtn.disabled = !state.wbSource.length && !pendingActive;

    const pending = pendingActive ? state.pending : null;
    if (Number.isInteger(onlyLane)) {
      const card = wbContentArea.querySelector(`.res-card[data-lane="${onlyLane}"]`);
      if (card) {
        updateCardSlot(card, onlyLane, pending);
        updateInlineAlert();
        return;
      }
    }
    const cards = $$('.res-card', wbContentArea);
    cards.forEach((card, idx) => updateCardSlot(card, idx, pending));
    updateInlineAlert();
  }

  function runTranslation(lane) {
    if (!host) {
      showToast('未连接到桌面宿主');
      return;
    }
    const trimmed = state.wbSource.trim();
    if (!trimmed) {
      wbSrcInput?.focus();
      return;
    }
    if (trimmed.length > 100000) {
      state.lastStatusError = '原文超过 100,000 字符上限';
      updateInlineAlert();
      return;
    }
    if (state.pendingEngineSeq > 0) {
      if (!state.translateAfterEngineCommit) showToast('正在切换引擎，确认后翻译');
      state.translateAfterEngineCommit = true;
      return;
    }

    clearPendingStreamUpdates(lane === undefined ? undefined : lane);
    if (state.pending && !state.pending.stale) {
      state.pending.stale = true;
      markCancelledRequestId(state.pending.requestId);
    }

    state.isSubmitted = true;
    state.lastStatusError = null;
    const requestId = state.nextRequestId++;
    state.pending = { lane, stale: false, requestId };
    if (lane === undefined) {
      state.results = [];
      state.copiedKey = null;
      state.summaries = {};
    } else {
      delete state.summaries[`lane:${lane}`];
      if (state.copiedKey === `lane:${lane}`) state.copiedKey = null;
      if (state.results[lane]) {
        state.results[lane] = { ...state.results[lane], Error: null, Standby: false, Running: true };
      }
    }
    updateResults();

    const payload = {
      source: trimmed,
      from: state.wbSrcLang,
      to: state.wbTgtLang,
      routes: state.wbRoutes,
      requestId,
    };
    if (lane !== undefined) payload.lane = lane;
    host.postMessage(payload);
    dismissGuideTip();
  }

  function setRoutes(count) {
    const next = Math.max(1, Math.min(getMaxComparisonEngines(), Number(count) || 1));
    if (state.wbRoutes === next) return;

    const curKeys = getActiveEngineKeys();
    let nextKeys;
    if (next === 1) {
      const first = curKeys[0] || state.activeEngineKey || state.engines[0]?.key;
      if (!first) return;
      nextKeys = [first];
    } else {
      const pool = [...curKeys];
      for (const eng of state.engines) {
        if (pool.length >= next) break;
        if (eng.selectableInComparison !== false && !pool.includes(eng.key)) {
          pool.push(eng.key);
        }
      }
      if (pool.length < 2) {
        showToast('可用对比引擎不足 2 个');
        return;
      }
      nextKeys = pool.slice(0, next);
    }

    commitWorkbenchEngineKeys(nextKeys, true);
  }

  function toggleSummary(targetKey, laneIndex) {
    const existing = state.summaries[targetKey];
    if (existing?.open) {
      existing.open = false;
      updateResults();
      return;
    }

    const res = state.results[laneIndex];
    if (!res?.Text || !host) return;

    if (existing && existing.text && !existing.loading) {
      existing.open = true;
      updateResults();
      return;
    }

    const reqId = state.summarySeq++;
    state.summaries[targetKey] = {
      open: true,
      loading: true,
      requestId: reqId,
      text: '',
      notes: '',
      error: null,
    };
    updateResults();

    host.postMessage({
      type: 'summarize',
      targetKey,
      requestId: reqId,
      source: state.wbSource.trim(),
      from: state.wbSrcLang,
      to: state.wbTgtLang,
      profileId: res.ProfileId || null,
    });
  }

  /* ==================== HOST MESSAGE HANDLER ==================== */
  function handleHostMessage(data) {
    if (!data) return;

    if (!Array.isArray(data) && Number.isInteger(data.Lane)) {
      const pending = state.pending;
      if (!pending || pending.stale) return;
      if (typeof data.RequestId === 'number' && data.RequestId !== pending.requestId) return;
      if (typeof data.RequestId === 'number' && state.cancelledRequestIds.has(data.RequestId)) return;
      if (data.IsSnapshot || data.Result) {
        pendingStreamLanes.set(data.Lane, [data]);
      } else {
        const queue = pendingStreamLanes.get(data.Lane) || [];
        queue.push(data);
        pendingStreamLanes.set(data.Lane, queue);
      }
      scheduleStreamFlush();
      return;
    }

    if (data.type === 'translationResult' && Array.isArray(data.results)) {
      clearPendingStreamUpdates();
      const pending = state.pending;
      if (!pending || data.requestId !== pending.requestId) return;
      if (state.cancelledRequestIds.has(data.requestId)) return;
      state.pending = null;
      if (pending.stale) {
        updateResults();
        return;
      }
      const results = data.results;
      if (results.length === 1 && results[0]?.Error && !results[0]?.Text && state.wbRoutes > 1 && results[0]?.Label === '多路对照') {
        state.lastStatusError = results[0].Error;
        if (Number.isInteger(pending.lane) && state.results.length > 0) {
          state.results[pending.lane] = {
            ...(state.results[pending.lane] || {}),
            Running: false,
            Error: results[0].Error,
          };
        } else {
          state.results = [];
        }
      } else if (Number.isInteger(pending.lane) && results.length === 1 && state.wbRoutes > 1) {
        state.lastStatusError = null;
        state.results[pending.lane] = results[0];
      } else {
        state.lastStatusError = null;
        state.results = results;
      }
      updateResults();
      return;
    }

    if (typeof data.type !== 'string') return;

    switch (data.type) {
      case 'init': {
        setTheme(data.theme, data.highContrast);
        updateMaximizeIcons(Boolean(data.windowMaximized));
        state.shortcutConflict = data.shortcutConflict || null;
        state.offlineMode = Boolean(data.offlineMode);
        if (data.hotkeys) state.hotkeys = data.hotkeys;
        populateLanguageSelects(data.sources, data.targets);
        if (data.defaultSrcLang && [...wbSrcLang.options].some((o) => o.value === data.defaultSrcLang)) {
          state.wbSrcLang = data.defaultSrcLang;
          wbSrcLang.value = data.defaultSrcLang;
        }
        if (data.defaultTgtLang && [...wbTgtLang.options].some((o) => o.value === data.defaultTgtLang)) {
          state.wbTgtLang = data.defaultTgtLang;
          wbTgtLang.value = data.defaultTgtLang;
        }
        syncAllWorkbenchSelects();
        populateStyles(data.styles, data.activeStyleId, data.styleSupport);
        state.engines = Array.isArray(data.engines) ? data.engines : [];
        state.activeEngineKey = data.activeEngineKey || '';
        state.comparisonRoutes = Array.isArray(data.comparisonRoutes) ? data.comparisonRoutes : [];
        state.glossary = Array.isArray(data.glossary) ? data.glossary : [];
        setMaxComparisonEngines(data.maxComparisonEngines);

        const initialRoutes = typeof data.wbRoutes === 'number'
          ? data.wbRoutes
          : (typeof data.defaultRoutes === 'number' ? data.defaultRoutes : 1);
        state.wbRoutes = Math.max(1, Math.min(getMaxComparisonEngines(), initialRoutes));
        state.activeEngineKeys = deriveCommittedEngineKeys();

        drawLayout();
        if (data.initialSurface) {
          setSurface(data.initialSurface, data.initialEnginesView, data.initialCustomApiDraft);
        }
        host?.postMessage({ type: 'initialized' });
        break;
      }

      case 'theme':
        setTheme(data.theme, data.highContrast);
        break;

      case 'windowState':
        updateMaximizeIcons(Boolean(data.maximized));
        break;

      case 'shortcutConflict':
        state.shortcutConflict = data.message || null;
        updateInlineAlert();
        break;

      case 'hotkeysSync':
        if (data.hotkeys) {
          state.hotkeys = data.hotkeys;
          applyHotkeyHints();
          updateResults();
        }
        break;

      case 'surface':
        setSurface(data.surface, data.view, data.customApiDraft);
        break;

      case 'openWorkbenchText': {
        cancelActiveTranslation('external');
        // The handoff already supplies the result lanes. Reloading the configured
        // routes here can clear those lanes as soon as the host replies.
        setSurface('workbench', undefined, undefined, false);

        const hasCarriedResults = Array.isArray(data.results) && data.results.length > 0;
        if (typeof data.source === 'string') {
          syncSourceText(data.source, hasCarriedResults ? 'restore' : 'external');
        }
        const resolvedFrom = matchSelectOption(wbSrcLang, data.from);
        if (resolvedFrom) {
          state.wbSrcLang = resolvedFrom;
          wbSrcLang.value = resolvedFrom;
        }
        const resolvedTo = matchSelectOption(wbTgtLang, data.to);
        if (resolvedTo) {
          state.wbTgtLang = resolvedTo;
          wbTgtLang.value = resolvedTo;
        }
        syncAllWorkbenchSelects();

        if (hasCarriedResults) {
          state.isSubmitted = false;
          state.lastStatusError = null;
          state.copiedKey = null;
          state.summaries = {};
          state.results = data.results;
          const nextRoutes = Math.max(1, Math.min(getMaxComparisonEngines(), data.results.length));
          if (state.wbRoutes !== nextRoutes) {
            state.wbRoutes = nextRoutes;
            state.activeEngineKeys = deriveCommittedEngineKeys();
            drawLayout();
          } else {
            updateResults();
          }
        } else {
          if (typeof data.routes === 'number' && data.routes >= 1 && data.routes <= getMaxComparisonEngines() && state.wbRoutes !== data.routes) {
            state.wbRoutes = data.routes;
            state.activeEngineKeys = deriveCommittedEngineKeys();
            drawLayout();
          }
          if (data.translate === true && state.wbSource.trim()) {
            runTranslation();
          } else {
            state.isSubmitted = false;
            updateResults();
          }
        }
        break;
      }

      case 'stateSync': {
        state.offlineMode = Boolean(data.offlineMode);
        setMaxComparisonEngines(data.maxComparisonEngines);
        if (data.hotkeys) state.hotkeys = data.hotkeys;
        if (Array.isArray(data.styles)) {
          populateStyles(data.styles, data.activeStyleId, data.styleSupport);
        } else if (data.styleSupport) {
          populateStyles(null, data.activeStyleId, data.styleSupport);
        }
        if (Array.isArray(data.engines)) state.engines = data.engines;
        if (Array.isArray(data.glossary)) state.glossary = data.glossary;

        const incomingSeq = typeof data.engineSeq === 'number' ? data.engineSeq : 0;
        const staleEngineSnapshot = state.pendingEngineSeq > 0 && incomingSeq < state.pendingEngineSeq;
        let translateAfterCommit = false;
        let addedLaneToTranslate = null;
        let engineCommitFailed = false;

        if (!staleEngineSnapshot) {
          const prevKeys = getActiveEngineKeys();
          const acknowledgesEngineCommit = state.pendingEngineSeq > 0 && incomingSeq >= state.pendingEngineSeq;
          if (acknowledgesEngineCommit) {
            translateAfterCommit = state.translateAfterEngineCommit;
            state.translateAfterEngineCommit = false;
            state.pendingEngineSeq = 0;
            if (Number.isInteger(state.pendingAddedLane)) {
              addedLaneToTranslate = state.pendingAddedLane;
              state.pendingAddedLane = null;
            }
          }
          if (typeof data.activeEngineKey === 'string') state.activeEngineKey = data.activeEngineKey;
          if (Array.isArray(data.comparisonRoutes)) state.comparisonRoutes = data.comparisonRoutes;
          if (typeof data.wbRoutes === 'number' && data.wbRoutes >= 1 && data.wbRoutes <= getMaxComparisonEngines()) {
            if (state.wbRoutes !== data.wbRoutes) {
              state.wbRoutes = data.wbRoutes;
            }
          }
          const nextKeys = deriveCommittedEngineKeys();
          state.activeEngineKeys = nextKeys;
          const exactMatch = isSameKeyOrder(prevKeys, nextKeys);
          const permutationOnly = !exactMatch && isKeyPermutation(prevKeys, nextKeys);
          const hasSharedKeys = !exactMatch && !permutationOnly && prevKeys.some((k) => nextKeys.includes(k));
          if (permutationOnly || hasSharedKeys) {
            remapLanesByPermutation(prevKeys, nextKeys);
          } else if (!exactMatch) {
            cancelActiveTranslation('engine-change');
            state.results = [];
            state.copiedKey = null;
            state.summaries = {};
            state.lastStatusError = null;
          }
          engineCommitFailed = acknowledgesEngineCommit && Boolean(data.engineError || !exactMatch);
          if (engineCommitFailed) {
            addedLaneToTranslate = null;
            state.lastStatusError = data.engineError || '切换引擎失败，请重新选择。';
            showToast(state.lastStatusError);
          }
          drawLayout();
        } else {
          renderEngineToggleStrip();
          updateResults();
        }

        applyHotkeyHints();

        if (!staleEngineSnapshot && !engineCommitFailed && state.wbSource.trim()) {
          if (translateAfterCommit || (data.retranslate && state.isSubmitted)) {
            runTranslation();
          } else if (
            Number.isInteger(addedLaneToTranslate) &&
            addedLaneToTranslate >= 0 &&
            addedLaneToTranslate < state.activeEngineKeys.length &&
            !isEngineStandby(state.activeEngineKeys[addedLaneToTranslate])
          ) {
            runTranslation(addedLaneToTranslate);
          }
        }
        break;
      }

      case 'summaryDelta': {
        const match = resolveSummaryTarget(data.targetKey, data.requestId);
        if (!match) return;
        const item = { ...data, targetKey: match.targetKey };
        if (item.isSnapshot || (typeof item.text === 'string' && item.delta === undefined)) {
          pendingSummaryDeltas.set(match.targetKey, [item]);
        } else {
          const queue = pendingSummaryDeltas.get(match.targetKey) || [];
          queue.push(item);
          pendingSummaryDeltas.set(match.targetKey, queue);
        }
        scheduleStreamFlush();
        break;
      }

      case 'summaryResult': {
        const match = resolveSummaryTarget(data.targetKey, data.requestId);
        if (!match) return;
        pendingSummaryDeltas.delete(match.targetKey);
        const entry = match.entry;
        entry.loading = false;
        const preservedText = (typeof data.text === 'string' && data.text.length > 0)
          ? data.text
          : (data.error && entry.text ? entry.text : '');
        entry.text = preservedText;
        entry.notes = data.notes || '';
        entry.isPartial = Boolean(data.isPartial) || Boolean(data.error && preservedText);
        entry.isMarkdown = data.isMarkdown !== undefined ? Boolean(data.isMarkdown) : Boolean(preservedText);
        entry.error = data.error || null;
        const laneMatch = /^lane:(\d+)$/.exec(match.targetKey);
        updateResults(laneMatch ? Number(laneMatch[1]) : undefined);
        break;
      }

      case 'clipboardResult': {
        if (data.ok) {
          state.copiedKey = data.targetKey || null;
          updateResults();
          showToast(data.message || '已复制');
        } else {
          showToast(data.message || '复制失败');
        }
        break;
      }

      case 'error': {
        if (data.message) {
          clearPendingStreamUpdates();
          state.lastStatusError = data.message;
          if (state.pending) state.pending = null;
          updateResults();
          showToast(data.message);
        }
        break;
      }

      case 'releaseIdleCaches': {
        cachedHighlightKey = null;
        cachedHighlightSpec = null;
        if (!state.pending || state.pending.stale) {
          state.cancelledRequestIds.clear();
        }
        host?.postMessage({
          type: 'draftSnapshot',
          source: state.wbSource || '',
          from: state.wbSrcLang || 'auto',
          to: state.wbTgtLang || 'zh-CN',
          surface: state.surface || 'workbench',
        });
        break;
      }
    }
  }

  host?.addEventListener('message', (event) => handleHostMessage(event.data));

  /* ==================== EVENT BINDINGS ==================== */
  const guideTip = $('#wbGuideTip');
  const guideTipStorageKey = 'pg_seen_howto_tip';
  if (guideTip) guideTip.hidden = true;

  function dismissGuideTip() {
    if (guideTip) guideTip.hidden = true;
    try {
      localStorage.setItem(guideTipStorageKey, '1');
    } catch {
      // The tip is still dismissed for this window.
    }
  }
  $('#wbDismissGuideTip')?.addEventListener('click', dismissGuideTip);

  function resolveSummaryTarget(targetKey, requestId) {
    const direct = state.summaries[targetKey];
    if (direct && direct.requestId === requestId) {
      return { targetKey, entry: direct };
    }
    for (const [key, entry] of Object.entries(state.summaries)) {
      if (entry && entry.requestId === requestId) {
        return { targetKey: key, entry };
      }
    }
    return null;
  }

  document.addEventListener('click', event => {
    const button = event.target.closest('[data-guide-go]');
    if (!button) return;
    if (button.dataset.guideView) setSurface(button.dataset.guideGo, button.dataset.guideView);
    else navigateToSurface(button.dataset.guideGo);
  });

  function navigateToSurface(dest) {
    if (dest === 'workbench' || dest === 'library' || dest === 'engines' || dest === 'settings' || dest === 'help') {
      setSurface(dest);
    } else if (dest === 'floating') {
      host?.postMessage({ destination: 'floating', source: state.wbSource });
    } else if (['quicksearch', 'screenshot', 'reopenOnboarding', 'openOfflineHelp'].includes(dest)) {
      host?.postMessage({ destination: dest });
    }
  }

  railButtons.forEach((btn) => {
    btn.addEventListener('click', () => navigateToSurface(btn.dataset.jump));
  });

  themeToggle?.addEventListener('click', () => {
    const theme = state.theme === 'dark' ? 'light' : 'dark';
    setTheme(theme, state.highContrast);
    host?.postMessage({ type: 'setTheme', theme });
  });

  wbPopFloatBtn?.addEventListener('click', () => {
    host?.postMessage({ destination: 'floating', source: state.wbSource });
  });

  wbJumpEnginesBtn?.addEventListener('click', () => {
    setSurface('engines', 'gallery');
  });

  wbEngOverflowBtn?.addEventListener('click', (e) => {
    e.stopPropagation();
    if (state.overflowOpen) closeEngineOverflowMenu(false);
    else openEngineOverflowMenu('selected');
  });

  wbEngOverflowBtn?.addEventListener('keydown', (e) => {
    if (e.isComposing) return;
    if (e.key === 'ArrowDown' || e.key === 'Enter' || e.key === ' ') {
      e.preventDefault();
      e.stopPropagation();
      if (state.overflowOpen && (e.key === 'Enter' || e.key === ' ')) {
        closeEngineOverflowMenu(true);
      } else {
        openEngineOverflowMenu('selected');
      }
    } else if (e.key === 'ArrowUp') {
      e.preventDefault();
      e.stopPropagation();
      openEngineOverflowMenu('last');
    } else if (e.key === 'Escape' && state.overflowOpen) {
      e.preventDefault();
      e.stopPropagation();
      closeEngineOverflowMenu(true);
    }
  });

  wbEngOverflowMenu?.addEventListener('keydown', (e) => {
    if (e.isComposing) return;
    const opts = $$('.eng-overflow-opt', wbEngOverflowMenu);
    if (!opts.length) return;
    const curIdx = opts.indexOf(document.activeElement);
    if (e.key === 'ArrowDown') {
      e.preventDefault();
      e.stopPropagation();
      const next = opts[((curIdx < 0 ? 0 : curIdx + 1) % opts.length)];
      next.focus();
      next.scrollIntoView?.({ block: 'nearest' });
    } else if (e.key === 'ArrowUp') {
      e.preventDefault();
      e.stopPropagation();
      const prevIdx = curIdx < 0 ? opts.length - 1 : (curIdx - 1 + opts.length) % opts.length;
      opts[prevIdx].focus();
      opts[prevIdx].scrollIntoView?.({ block: 'nearest' });
    } else if (e.key === 'Home') {
      e.preventDefault();
      e.stopPropagation();
      opts[0].focus();
    } else if (e.key === 'End') {
      e.preventDefault();
      e.stopPropagation();
      opts[opts.length - 1].focus();
    } else if (e.key === 'Enter' || e.key === ' ') {
      e.preventDefault();
      e.stopPropagation();
      if (curIdx >= 0) opts[curIdx].click();
    } else if (e.key === 'Escape') {
      e.preventDefault();
      e.stopPropagation();
      closeEngineOverflowMenu(true);
    } else if (e.key === 'Tab') {
      closeEngineOverflowMenu(false);
    }
  });

  wbSrcInput?.addEventListener('input', (e) => syncSourceText(e.target.value, 'input'));

  wbSrcSpeakBtn?.addEventListener('click', () => {
    const txt = state.wbSource.trim();
    if (txt) host?.postMessage({ type: 'speakText', text: txt, lang: state.wbSrcLang });
  });

  wbSrcCopyBtn?.addEventListener('click', () => {
    const txt = state.wbSource;
    if (txt) postCopy(txt, 'source', '原文');
  });

  wbSrcClearBtn?.addEventListener('click', () => {
    cancelActiveTranslation('clear');
    syncSourceText('', 'clear');
    wbSrcInput?.focus();
  });

  wbStopBtn?.addEventListener('click', () => {
    cancelActiveTranslation('stop');
  });

  wbSrcLang?.addEventListener('change', (e) => {
    state.wbSrcLang = e.target.value;
    syncAllWorkbenchSelects();
    invalidateResults();
    if (state.isSubmitted && state.wbSource.trim()) runTranslation();
  });

  wbTgtLang?.addEventListener('change', (e) => {
    state.wbTgtLang = e.target.value;
    syncAllWorkbenchSelects();
    invalidateResults();
    if (state.isSubmitted && state.wbSource.trim()) runTranslation();
  });

  wbSwapLang?.addEventListener('click', () => {
    const src = state.wbSrcLang;
    const tgt = state.wbTgtLang;
    const nextSrc = tgt;
    const nextTgt = src === 'auto' ? (tgt.startsWith('zh') ? 'en' : 'zh-CN') : src;
    const resolvedSrc = matchSelectOption(wbSrcLang, nextSrc);
    const resolvedTgt = matchSelectOption(wbTgtLang, nextTgt);
    if (resolvedSrc) {
      state.wbSrcLang = resolvedSrc;
      wbSrcLang.value = resolvedSrc;
    }
    if (resolvedTgt) {
      state.wbTgtLang = resolvedTgt;
      wbTgtLang.value = resolvedTgt;
    }
    syncAllWorkbenchSelects();
    invalidateResults();
    if (state.isSubmitted && state.wbSource.trim()) runTranslation();
  });

  wbStyleSel?.addEventListener('change', (e) => {
    const templateId = e.target.value;
    state.wbStyleId = templateId;
    syncAllWorkbenchSelects();
    host?.postMessage({
      type: 'setStyle',
      templateId,
      retranslate: Boolean(state.isSubmitted && state.wbSource.trim()),
    });
  });

  wbRunBtn?.addEventListener('click', () => runTranslation());

  function handleConfiguredAction(action) {
    switch (action) {
      case 'translate':
        if (state.surface === 'workbench') {
          runTranslation();
          return true;
        }
        return false;
      case 'swap':
        if (state.surface === 'workbench') {
          wbSwapLang?.click();
          return true;
        }
        return false;
      case 'style':
        if (state.surface === 'workbench' && !wbStyleSel.disabled) {
          const wrap = document.getElementById('wbStyleWrap');
          if (wrap?.classList.contains('open')) closeCustomSelectMenu(wrap, true);
          else openCustomSelectMenu(wrap, 'selected');
          return true;
        }
        return false;
      case 'model':
        if (state.surface === 'workbench') {
          const activePill = $('.eng-pill.on', engToggleStrip) || $('.eng-pill', engToggleStrip);
          if (activePill) {
            activePill.focus();
            return true;
          }
          if (wbEngOverflowWrap && !wbEngOverflowWrap.hidden) {
            openEngineOverflowMenu('selected');
            return true;
          }
        }
        return false;
      case 'speak':
        if (state.surface === 'workbench') {
          const firstWithText = state.results.find((r) => r?.Text && !r.Standby);
          if (firstWithText?.Text) {
            host?.postMessage({ type: 'speakText', text: firstWithText.Text, lang: state.wbTgtLang });
          } else if (state.wbSource.trim()) {
            host?.postMessage({ type: 'speakText', text: state.wbSource.trim(), lang: state.wbSrcLang });
          }
          return true;
        }
        return false;
      case 'copyResult':
        if (state.surface === 'workbench') {
          const firstIdx = state.results.findIndex((r) => r?.Text && !r.Standby);
          const firstWithText = firstIdx >= 0 ? state.results[firstIdx] : null;
          if (firstWithText?.Text) {
            postCopy(firstWithText.Text, `lane:${firstIdx}`, firstWithText.Label);
            return true;
          }
        }
        return false;
      case 'retry':
        if (state.surface === 'workbench' && state.wbSource.trim()) {
          runTranslation();
          return true;
        }
        return false;
      case 'clear':
        if (state.surface === 'workbench') {
          wbSrcClearBtn?.click();
          return true;
        }
        return false;
      case 'workbench':
        setSurface('workbench');
        return true;
      case 'library':
        setSurface('library');
        return true;
      case 'engines':
        setSurface('engines');
        return true;
      case 'settings':
        setSurface('settings');
        return true;
      case 'theme':
        themeToggle?.click();
        return true;
      default:
        return false;
    }
  }

  document.addEventListener('keydown', (event) => {
    if (event.isComposing || event.keyCode === 229) return;
    if (document.querySelector('#pane-settings .hk-pill.recording')) return;

    if (event.key === 'Escape') {
      if (state.overflowOpen) {
        event.preventDefault();
        closeEngineOverflowMenu(true);
        return;
      }
      if (document.querySelector('.c-select.open')) {
        event.preventDefault();
        closeAllCustomSelects(null, true);
        return;
      }
      if (state.surface === 'workbench' && (state.translateAfterEngineCommit || (state.pending && !state.pending.stale))) {
        event.preventDefault();
        cancelActiveTranslation('stop');
        return;
      }
    }

    const configuredAction = matchConfiguredHotkey(event, state.hotkeys);
    if (configuredAction && handleConfiguredAction(configuredAction)) {
      event.preventDefault();
      return;
    }

    // Fallback Ctrl+Enter / Cmd+Enter when the translation hotkey is unset.
    const translateUnset = !state.hotkeys?.translate?.virtualKey;
    if (translateUnset && (event.ctrlKey || event.metaKey) && !event.altKey && event.key === 'Enter' && state.surface === 'workbench') {
      event.preventDefault();
      runTranslation();
      return;
    }
  });

  document.addEventListener('popglot:glossary-changed', () => host?.postMessage({ type: 'syncState' }));
  document.addEventListener('popglot:engines-changed', () => host?.postMessage({ type: 'syncState' }));
  document.addEventListener('popglot:open-in-workbench', (event) => {
    const detail = event.detail || {};
    cancelActiveTranslation('external');

    const rawSource = typeof detail.sourceText === 'string'
      ? detail.sourceText
      : (typeof detail.source === 'string' ? detail.source : null);
    const rawFrom = detail.srcLang || detail.from || detail.workbenchSourceTag || detail.sourceLanguage || null;
    const rawTo = detail.tgtLang || detail.to || detail.workbenchTargetTag || detail.targetLanguage || null;

    const carriedResultsList = Array.isArray(detail.results) && detail.results.length > 0
      ? detail.results
      : null;
    const rawCarriedText = typeof detail.carriedTranslation === 'string'
      ? detail.carriedTranslation
      : (typeof detail.translation === 'string' ? detail.translation : null);
    const hasCarried = Boolean(carriedResultsList || (rawCarriedText && rawCarriedText.trim().length > 0));
    setSurface('workbench', undefined, undefined, !hasCarried);

    if (typeof rawSource === 'string') {
      syncSourceText(rawSource, hasCarried ? 'restore' : 'external');
    }

    const resolvedFrom = matchSelectOption(wbSrcLang, rawFrom);
    if (resolvedFrom) {
      state.wbSrcLang = resolvedFrom;
      wbSrcLang.value = resolvedFrom;
    }
    const resolvedTo = matchSelectOption(wbTgtLang, rawTo);
    if (resolvedTo) {
      state.wbTgtLang = resolvedTo;
      wbTgtLang.value = resolvedTo;
    }
    syncAllWorkbenchSelects();

    if (hasCarried) {
      state.isSubmitted = false;
      state.lastStatusError = null;
      state.copiedKey = null;
      state.summaries = {};

      if (carriedResultsList) {
        state.results = carriedResultsList;
      } else {
        const activeEng = state.engines.find((e) => e.key === (state.activeEngineKey || state.activeEngineKeys[0]))
          || state.engines[0];
        state.results = [
          {
            Label: detail.engineName || activeEng?.shortName || activeEng?.label || '历史记录',
            Text: rawCarriedText,
            Error: null,
            Detail: detail.detail || activeEng?.modelTag || '',
            BrandKey: detail.brandKey || activeEng?.brandKey || 'custom',
            SupportsSummary: typeof detail.supportsSummary === 'boolean'
              ? detail.supportsSummary
              : Boolean(activeEng?.supportsSummary),
            ProfileId: detail.profileId || activeEng?.id || null,
            ElapsedMs: typeof detail.elapsedMs === 'number' ? detail.elapsedMs : 0,
            Explanation: typeof detail.explanation === 'string' ? detail.explanation : '',
          },
        ];
      }

      const nextRoutes = Math.max(1, Math.min(getMaxComparisonEngines(), state.results.length));
      if (state.wbRoutes !== nextRoutes) {
        state.wbRoutes = nextRoutes;
        state.activeEngineKeys = deriveCommittedEngineKeys();
        drawLayout();
      } else {
        updateResults();
      }
      return;
    }

    state.isSubmitted = false;
    if (detail.translate === true && state.wbSource.trim()) {
      runTranslation();
    } else if (detail.translate !== false && detail.translate !== undefined && state.wbSource.trim()) {
      runTranslation();
    } else {
      updateResults();
    }
  });

  wireWindowBars();
  wireCardReorder();
  setTheme(matchMedia('(prefers-color-scheme: light)').matches ? 'light' : 'dark', false);
  syncAllWorkbenchSelects();
  drawLayout();

  // Expose programmatic route helper for automation/tests
  window.__popglotSetRoutes = setRoutes;

  const signalHostReady = () => queueMicrotask(() => host?.postMessage({ type: 'ready' }));
  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', signalHostReady, { once: true });
  } else {
    signalHostReady();
  }
})();
