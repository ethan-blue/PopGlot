'use strict';

window.PopGlotTextSurfaces = (() => {
  const IS_WPF_HOST = Boolean(window.chrome?.webview);
  if (IS_WPF_HOST) {
    document.documentElement.setAttribute('data-host', 'wpf');
  }

  const SVG_DEFS = [
    ['ic-pin', '<path fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" d="M9 4h6l-1 5 2.5 2.5V13H7.5v-1.5L10 9zM12 13v7"/>'],
    ['ic-ext', '<path fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" d="M14 4h6v6M20 4l-9 9M10 6H5v13h13v-5"/>'],
    ['ic-close', '<path fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" d="M6 6l12 12M18 6 6 18"/>'],
    ['ic-clear', '<circle cx="12" cy="12" r="9" fill="currentColor" opacity="0.18"/><path fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" d="m9 9 6 6m0-6-6 6"/>'],
    ['ic-copy', '<rect x="8" y="8" width="11" height="12" rx="1.5" fill="none" stroke="currentColor" stroke-width="1.8"/><path fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" d="M5 15V5a1.5 1.5 0 0 1 1.5-1.5H15"/>'],
    ['ic-check', '<path fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" d="M5 12.5 9.5 17 19 7.5"/>'],
    ['ic-spk', '<path fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" d="M4 9.5h3.5L12 5.5v13l-4.5-4H4zM15.5 8.5a5 5 0 0 1 0 7M18 6a8.5 8.5 0 0 1 0 12"/>'],
    ['ic-star', '<path fill="none" stroke="currentColor" stroke-width="1.8" stroke-linejoin="round" d="m12 3.5 2.5 5.3 5.8.7-4.3 4 1.1 5.8L12 16.5l-5.1 2.8 1.1-5.8-4.3-4 5.8-.7z"/>'],
    ['ic-star-fill', '<path fill="currentColor" d="m12 3.5 2.5 5.3 5.8.7-4.3 4 1.1 5.8L12 16.5l-5.1 2.8 1.1-5.8-4.3-4 5.8-.7z"/>'],
    ['ic-gear', '<path fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round" d="M12 15a3 3 0 1 0 0-6 3 3 0 0 0 0 6zm7.4-2.1a1.5 1.5 0 0 0 .3 1.7l.1.1a1.8 1.8 0 1 1-2.5 2.5l-.1-.1a1.5 1.5 0 0 0-1.7-.3 1.5 1.5 0 0 0-.9 1.4v.2a1.8 1.8 0 1 1-3.6 0v-.1a1.5 1.5 0 0 0-1-1.4 1.5 1.5 0 0 0-1.7.3l-.1.1a1.8 1.8 0 1 1-2.5-2.5l.1-.1a1.5 1.5 0 0 0 .3-1.7 1.5 1.5 0 0 0-1.4-.9h-.2a1.8 1.8 0 1 1 0-3.6h.1a1.5 1.5 0 0 0 1.4-1 1.5 1.5 0 0 0-.3-1.7l-.1-.1a1.8 1.8 0 1 1 2.5-2.5l.1.1a1.5 1.5 0 0 0 1.7.3h.1a1.5 1.5 0 0 0 .9-1.4v-.2a1.8 1.8 0 1 1 3.6 0v.1a1.5 1.5 0 0 0 .9 1.4 1.5 1.5 0 0 0 1.7-.3l.1-.1a1.8 1.8 0 1 1 2.5 2.5l-.1.1a1.5 1.5 0 0 0-.3 1.7v.1a1.5 1.5 0 0 0 1.4.9h.2a1.8 1.8 0 1 1 0 3.6h-.1a1.5 1.5 0 0 0-1.4.9z"/>'],
    ['ic-swap', '<path fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" d="M5 9h14m0 0-3-3m3 3-3 3M19 15H5m0 0 3-3m-3 3 3 3"/>'],
    ['ic-enter', '<path fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round" d="M18 6v6a2 2 0 0 1-2 2H6m0 0 3.5-3.5M6 14l3.5 3.5"/>'],
    ['ic-edit', '<path fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" d="m15.5 4.5 4 4L8 20H4v-4z"/>'],
    ['ic-play', '<path fill="currentColor" d="M8 5.5v13l10-6.5z"/>'],
    ['ic-sliders', '<path fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" d="M4 7h9m4 0h3M13 5v4M4 17h3m4 0h9M9 15v4"/>'],
    ['ic-compare', '<rect x="3.5" y="4.5" width="7" height="15" rx="1.2" fill="none" stroke="currentColor" stroke-width="1.8"/><rect x="13.5" y="4.5" width="7" height="15" rx="1.2" fill="none" stroke="currentColor" stroke-width="1.8"/>'],
    ['ic-join', '<path fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" d="M4 7h9M4 17h16m0 0-3-3m3 3-3 3"/>'],
    ['ic-retry', '<path fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" d="M20 11a8 8 0 1 0-2.3 5.7M20 4v7h-7"/>'],
    ['ic-writeback', '<path fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" d="M12 5v11m0 0-4-4m4 4 4-4M5 19h14"/>'],
    ['ic-expand', '<path fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" d="M14 4h6v6M20 4l-7 7M10 20H4v-6M4 20l7-7"/>'],
    ['ic-collapse', '<path fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" d="M4 14h6v6M10 14l-7 7M20 10h-6V4M14 10l7-7"/>'],
    ['ic-sparkle', '<path fill="none" stroke="currentColor" stroke-width="1.8" stroke-linejoin="round" d="M12 3c.5 4.5 4.5 8.5 9 9-4.5.5-8.5 4.5-9 9-.5-4.5-4.5-8.5-9-9 4.5-.5 8.5-4.5 9-9z"/>'],
    ['br-openai', '<path fill="currentColor" d="M12 2.4a4.5 4.5 0 0 1 3.9 2.2 4.5 4.5 0 0 1 4.5 4 4.5 4.5 0 0 1-1.2 5.3 4.5 4.5 0 0 1-3.9 5.2 4.5 4.5 0 0 1-5.5-1.1 4.5 4.5 0 0 1-5-4.1 4.5 4.5 0 0 1 1.3-5.3 4.5 4.5 0 0 1 5.9-6.2zm0 6.1L9 10.2v3.6l3 1.7 3-1.7v-3.6z"/>'],
    ['br-claude', '<path fill="currentColor" d="M12 2 13.5 8.6 19.2 4.8 15.4 10.5 22 12l-6.6 1.5 3.8 5.7-5.7-3.8L12 22l-1.5-6.6-5.7 3.8 3.8-5.7L2 12l6.6-1.5-3.8-5.7 5.7 3.8z"/>'],
    ['br-deepseek', '<path fill="currentColor" d="M2.6 14.2c1.6-1.1 2.5-3.1 2.1-5.2 2 .8 3.4 1.9 4.4 2.9 2-4.2 6.9-5.4 10.7-2.9 1.7 1.1 2.4 3.2 1.5 5.4-1.5 3.7-6.2 5.5-11 4.7-3.2-.6-5.9-2.4-7.7-4.9zm14.2-2.4a1.1 1.1 0 1 0 0 2.2 1.1 1.1 0 0 0 0-2.2z"/>'],
    ['br-gemini', '<path fill="currentColor" d="M12 2c.7 5.6 4.4 9.3 10 10-5.6.7-9.3 4.4-10 10-.7-5.6-4.4-9.3-10-10 5.6-.7 9.3-4.4 10-10z"/>'],
    ['br-qwen', '<path fill="currentColor" d="M12 2.5 20.5 7.4v9.2L12 21.5 3.5 16.6V7.4zM12 6l-5.4 3.1v5.8L12 18l5.4-3.1V9.1zm0 3a3 3 0 1 1 0 6 3 3 0 0 1 0-6z"/>'],
    ['br-kimi', '<path fill="currentColor" d="M14.8 3.2a8.8 8.8 0 1 0 6 14.2A7.2 7.2 0 0 1 14.8 3.2zm2.7 3.3 1 2.2 2.2 1-2.2 1-1 2.2-1-2.2-2.2-1 2.2-1z"/>'],
    ['br-doubao', '<path fill="currentColor" d="M12 3.5c4.8 0 8.5 3.5 8.5 8.2 0 4.9-3.7 8.8-8.5 8.8s-8.5-3.9-8.5-8.8C3.5 7 7.2 3.5 12 3.5zm-3 6.5a1.4 1.4 0 1 0 0 2.8 1.4 1.4 0 0 0 0-2.8zm6 0a1.4 1.4 0 1 0 0 2.8 1.4 1.4 0 0 0 0-2.8z"/>'],
    ['br-deepl', '<path fill="currentColor" d="M12 2.5 20 7v10l-8 4.5L4 17V7zm0 4L7.5 9.1 12 11.7l4.5-2.6zm0 6.9-4.5 2.6L12 18.6l4.5-2.6z"/>'],
    ['br-bing', '<path fill="currentColor" d="m7 3.5 3.6 2.3v5.4l6.9 3v4L10.6 21 7 18.8zm3.6 9.3v4.6l4.2-1.6z"/>'],
    ['br-ollama', '<path fill="currentColor" d="m7.5 3.5 2.5 4.5h4l2.5-4.5 1.5 6c1.2 1.3 1.5 3.3 1 5.5-.7 3.2-3.5 5.5-7 5.5s-6.3-2.3-7-5.5c-.5-2.2-.2-4.2 1-5.5z"/>'],
    ['br-mistral', '<path fill="currentColor" d="M4 5h4v4H4zm12 0h4v4h-4zM4 9h6v4H4zm10 0h6v4h-6zM8 13h8v3H8zM4 16h4v4H4zm12 0h4v4h-4z"/>'],
    ['br-grok', '<path fill="currentColor" d="M5 19 19 5h-3.2L5 15.8zm3.8 0L19 8.8V19h-2.5v-4.2L12.3 19z"/>'],
    ['br-caiyun', '<path fill="currentColor" d="M7.5 18.5h9.2a4.3 4.3 0 0 0 .6-8.5A6 6 0 0 0 6 11.2 3.8 3.8 0 0 0 7.5 18.5z"/>'],
    ['br-google', '<path fill="currentColor" d="M12.2 10.6h8.4c.2.7.3 1.5.3 2.3 0 4.9-3.4 8.1-8.7 8.1A9 9 0 1 1 12.2 3c2.5 0 4.6.9 6.2 2.4L15.9 7.8c-1-.9-2.2-1.4-3.7-1.4a5.6 5.6 0 1 0 0 11.2c2.9 0 4.7-1.4 5.2-3.7h-5.2z"/>'],
    ['br-zhipu', '<path fill="currentColor" d="M5 5h14v2.6L9.4 16.4H19V19H5v-2.6L14.6 7.6H5z"/>'],
    ['br-siliconflow', '<path fill="currentColor" d="M12 3 4 7.5v9L12 21l8-4.5v-9zm0 3.2 4.8 2.7L12 11.6 7.2 8.9zM6.5 11l4.3 2.4v4.7L6.5 15.7zm11 0v4.7l-4.3 2.4v-4.7z"/>'],
    ['br-groq', '<path fill="currentColor" d="M12 3a9 9 0 1 0 9 9h-3a6 6 0 1 1-6-6c2 0 3.7.9 4.8 2.4H13v2.8h7.8V3.4h-2.5v2.3A8.9 8.9 0 0 0 12 3z"/>'],
    ['br-openrouter', '<path fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" d="M4 12h6m4-5 5-2m-5 7h6m-5 5 5 2M10 12l4-5m-4 5 4 5"/>'],
    ['br-lm-studio', '<rect x="4" y="5" width="16" height="14" rx="2" fill="none" stroke="currentColor" stroke-width="1.8"/><path fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" d="M8 9v6h3m3-6v6m0-6 2.5 3L19 9v6"/>'],
    ['br-litellm', '<path fill="currentColor" d="M13 2 5 13h6l-1 9 8-11h-6z"/>'],
    ['br-youdao', '<path fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" d="M5 7h14M12 7v11m-4-6h8"/>'],
    ['br-mymemory', '<path fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" d="M5 6h14v12H5zm3 4h8m-8 4h5"/>'],
    ['br-yandex', '<path fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round" d="m7 4 5 8v8m5-16-5 8"/>'],
    ['br-tencent', '<path fill="currentColor" d="M5 5h14v3.2h-5.3v11.3h-3.4V8.2H5z"/>'],
    ['br-volcengine', '<path fill="currentColor" d="M3.5 19 9.8 7.5 13 13.2 15.2 9.5 20.5 19zm8.5-15.5 1.5 3h-3z"/>'],
    ['br-auto', '<path fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" d="M12 3v3m0 12v3M3 12h3m12 0h3m-3.6-6.4-2.1 2.1m-6.6 6.6-2.1 2.1m0-10.8 2.1 2.1m6.6 6.6 2.1 2.1"/>'],
    ['br-custom', '<path fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" d="M9 7H6a2 2 0 0 0-2 2v6a2 2 0 0 0 2 2h3m6-10h3a2 2 0 0 1 2 2v6a2 2 0 0 1-2 2h-3m-6-5h6"/>'],
  ];

  const KNOWN_BRANDS = new Set([
    'openai', 'claude', 'deepseek', 'gemini', 'qwen', 'kimi', 'doubao',
    'deepl', 'bing', 'ollama', 'mistral', 'grok', 'caiyun', 'google',
    'zhipu', 'siliconflow', 'groq', 'openrouter', 'lm-studio', 'litellm',
    'youdao', 'mymemory', 'yandex', 'tencent', 'volcengine', 'auto', 'custom',
  ]);

  function injectSvgSprite() {
    if (document.getElementById('pgSvgSprite')) return;
    const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
    svg.id = 'pgSvgSprite';
    svg.setAttribute('width', '0');
    svg.setAttribute('height', '0');
    svg.setAttribute('class', 'svg-sprite-defs');
    svg.setAttribute('aria-hidden', 'true');
    const defs = document.createElementNS('http://www.w3.org/2000/svg', 'defs');
    for (const [id, markup] of SVG_DEFS) {
      const g = document.createElementNS('http://www.w3.org/2000/svg', 'g');
      g.id = id;
      g.innerHTML = markup;
      defs.appendChild(g);
    }
    svg.appendChild(defs);
    document.body.prepend(svg);
  }

  function svgIcon(iconId, size) {
    const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
    svg.setAttribute('viewBox', '0 0 24 24');
    if (size) {
      svg.setAttribute('width', String(size));
      svg.setAttribute('height', String(size));
    }
    svg.setAttribute('aria-hidden', 'true');
    const use = document.createElementNS('http://www.w3.org/2000/svg', 'use');
    use.setAttribute('href', `#${iconId}`);
    svg.appendChild(use);
    return svg;
  }

  function brandIconId(brandKey) {
    const key = String(brandKey || 'custom').toLowerCase();
    return KNOWN_BRANDS.has(key) ? `br-${key}` : 'br-custom';
  }

  function createBrandBadge(brandKey, title, small = false) {
    const span = document.createElement('span');
    span.className = small ? 'b-badge b-badge-sm' : 'b-badge';
    if (title) span.title = title;
    span.appendChild(svgIcon(brandIconId(brandKey), small ? 12 : 13));
    return span;
  }

  function el(tag, className, text) {
    const node = document.createElement(tag);
    if (className) node.className = className;
    if (text !== undefined && text !== null) node.textContent = text;
    return node;
  }

  function applyTheme(theme, highContrast) {
    document.documentElement.setAttribute('data-theme', theme === 'light' ? 'light' : 'dark');
    if (highContrast) {
      document.documentElement.setAttribute('data-high-contrast', 'true');
    } else {
      document.documentElement.removeAttribute('data-high-contrast');
    }
  }

  function postToHost(payload) {
    if (window.chrome?.webview) {
      window.chrome.webview.postMessage(payload);
    }
  }

  function elementRectPayload(target) {
    const r = target.getBoundingClientRect();
    return {
      left: Math.round(r.left),
      top: Math.round(r.top),
      width: Math.round(r.width),
      height: Math.round(r.height),
    };
  }

  function injectResizeGrips() {
    if (!IS_WPF_HOST || document.getElementById('pgResizeGrips')) return;
    const wrap = document.createElement('div');
    wrap.id = 'pgResizeGrips';
    wrap.setAttribute('aria-hidden', 'true');
    for (const edge of ['t', 'b', 'l', 'r', 'tl', 'tr', 'bl', 'br']) {
      const g = document.createElement('div');
      g.className = `win-resize-grip grip-${edge}`;
      g.dataset.resizeEdge = edge;
      g.addEventListener('dragstart', (e) => e.preventDefault());
      g.addEventListener('pointerdown', (e) => {
        if (e.button !== 0) return;
        e.preventDefault();
        e.stopPropagation();
        postToHost({ type: 'resizeWindow', edge, screenX: e.screenX, screenY: e.screenY });
      });
      wrap.appendChild(g);
    }
    document.body.appendChild(wrap);
  }

  function wireDragBar(barEl) {
    injectResizeGrips();
    if (!barEl) return;
    let startX = 0;
    let startY = 0;
    let armed = false;
    barEl.addEventListener('dragstart', (e) => e.preventDefault());
    barEl.addEventListener('pointerdown', (e) => {
      if (e.button !== 0) return;
      if (e.target.closest('button, input, textarea, select, a, [contenteditable], [role="button"]')) return;
      startX = e.screenX;
      startY = e.screenY;
      armed = true;
    });
    window.addEventListener('pointermove', (e) => {
      if (!armed) return;
      if ((e.buttons & 1) === 0) {
        armed = false;
        return;
      }
      if (Math.hypot(e.screenX - startX, e.screenY - startY) >= 4) {
        armed = false;
        postToHost({ type: 'dragWindow', screenX: e.screenX, screenY: e.screenY });
      }
    });
    window.addEventListener('pointerup', () => { armed = false; });
    window.addEventListener('pointercancel', () => { armed = false; });
  }

  let toastTimer = null;
  function showToast(msg) {
    const toastEl = document.getElementById('toastEl');
    if (!toastEl || !msg) return;
    toastEl.textContent = msg;
    toastEl.classList.add('show');
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => toastEl.classList.remove('show'), 1800);
  }

  function appendHighlightedText(parent, text, glossaryHits) {
    if (!text) return;
    const hitMap = new Map();
    if (Array.isArray(glossaryHits)) {
      for (const h of glossaryHits) {
        if (h && !h.keepOriginal && h.target && h.target.trim()) {
          hitMap.set(h.target.trim(), h.source || '');
        }
      }
    }
    if (hitMap.size === 0) {
      parent.appendChild(document.createTextNode(text));
      return;
    }

    const terms = [...hitMap.keys()].sort((a, b) => b.length - a.length)
      .map((t) => t.replace(/[.*+?^${}()|[\]\\]/g, '\\$&'));
    const regex = new RegExp(terms.join('|'), 'g');
    let offset = 0;
    for (const match of text.matchAll(regex)) {
      if (match.index > offset) {
        parent.appendChild(document.createTextNode(text.slice(offset, match.index)));
      }
      const mark = el('span', 'term-hit', match[0]);
      const src = hitMap.get(match[0]) || '';
      mark.title = src ? `${src} → ${match[0]}` : match[0];
      parent.appendChild(mark);
      offset = match.index + match[0].length;
    }
    if (offset < text.length) {
      parent.appendChild(document.createTextNode(text.slice(offset)));
    }
  }

  function appendInlineMarkdown(parent, line, glossaryHits, depth = 0) {
    if (!line) return;
    if (depth > 4) {
      appendHighlightedText(parent, line, glossaryHits);
      return;
    }
    const tokenRegex = /(`[^`\n]+`|\[[^\]\n]+\]\(https?:\/\/[^)\s]+\)|\*\*\*(?!\s)(.+?)\*\*\*(?!\*)|___(?!\s)(.+?)___(?!_)|\*\*(?!\s)(.+?)\*\*(?!\*)|__(?!\s)(.+?)__(?!_)|(?<!\*)\*(?!\s)([^*\n]+?)\*(?!\*))/g;
    let offset = 0;
    for (const match of line.matchAll(tokenRegex)) {
      if (match.index > offset) {
        appendHighlightedText(parent, line.slice(offset, match.index), glossaryHits);
      }
      const tok = match[0];
      if (tok.startsWith('`') && tok.endsWith('`')) {
        parent.appendChild(el('code', null, tok.slice(1, -1)));
      } else if (tok.startsWith('[') && tok.endsWith(')')) {
        const splitAt = tok.indexOf('](');
        const label = splitAt > 1 ? tok.slice(1, splitAt) : tok;
        const href = splitAt > 1 ? tok.slice(splitAt + 2, -1) : '';
        if (/^https?:\/\//i.test(href)) {
          const link = document.createElement('a');
          link.href = href;
          link.target = '_blank';
          link.rel = 'noopener noreferrer';
          appendInlineMarkdown(link, label, glossaryHits, depth + 1);
          parent.appendChild(link);
        } else {
          appendHighlightedText(parent, tok, glossaryHits);
        }
      } else if ((tok.startsWith('***') && tok.endsWith('***')) || (tok.startsWith('___') && tok.endsWith('___'))) {
        const strong = document.createElement('strong');
        const em = document.createElement('em');
        appendInlineMarkdown(em, tok.slice(3, -3), glossaryHits, depth + 1);
        strong.appendChild(em);
        parent.appendChild(strong);
      } else if ((tok.startsWith('**') && tok.endsWith('**')) || (tok.startsWith('__') && tok.endsWith('__'))) {
        const strong = document.createElement('strong');
        appendInlineMarkdown(strong, tok.slice(2, -2), glossaryHits, depth + 1);
        parent.appendChild(strong);
      } else if (tok.startsWith('*') && tok.endsWith('*')) {
        const em = document.createElement('em');
        appendInlineMarkdown(em, tok.slice(1, -1), glossaryHits, depth + 1);
        parent.appendChild(em);
      }
      offset = match.index + tok.length;
    }
    if (offset < line.length) {
      appendHighlightedText(parent, line.slice(offset), glossaryHits);
    }
  }

  function renderInlineMarkdown(container, text, glossaryHits) {
    container.replaceChildren();
    if (!text) return;
    appendInlineMarkdown(container, String(text).replace(/\r\n?/g, '\n'), glossaryHits);
  }

  function renderRichContent(container, text, isMarkdown, glossaryHits) {
    container.replaceChildren();
    if (!text) {
      container.classList.remove('md-prose', 'md-stream');
      return;
    }
    if (!isMarkdown) {
      container.classList.remove('md-prose');
      container.classList.add('trans-text', 'md-stream');
      appendHighlightedText(container, text, glossaryHits);
      return;
    }

    container.classList.remove('md-stream');
    container.classList.add('trans-text', 'md-prose');
    const lines = String(text).replace(/\r\n?/g, '\n').split('\n');
    let i = 0;
    while (i < lines.length) {
      const line = lines[i];
      const trimmed = line.trim();
      if (!trimmed) { i++; continue; }

      if (trimmed.startsWith('```')) {
        const codeLines = [];
        i++;
        while (i < lines.length && !lines[i].trim().startsWith('```')) {
          codeLines.push(lines[i]);
          i++;
        }
        if (i < lines.length) i++;
        const pre = document.createElement('pre');
        const code = document.createElement('code');
        code.textContent = codeLines.join('\n');
        pre.appendChild(code);
        container.appendChild(pre);
        continue;
      }

      if (/^(?:---|\*\*\*|___)$/.test(trimmed)) {
        container.appendChild(document.createElement('hr'));
        i++;
        continue;
      }

      if (/^>\s?/.test(trimmed)) {
        const quote = document.createElement('blockquote');
        const qLines = [];
        while (i < lines.length && /^>\s?/.test(lines[i].trim())) {
          qLines.push(lines[i].trim().replace(/^>\s?/, ''));
          i++;
        }
        qLines.forEach((qLine, idx) => {
          if (idx > 0) quote.appendChild(document.createElement('br'));
          appendInlineMarkdown(quote, qLine, glossaryHits);
        });
        container.appendChild(quote);
        continue;
      }

      if (/^[-*•]\s+/.test(trimmed)) {
        const ul = document.createElement('ul');
        while (i < lines.length && /^[-*•]\s+/.test(lines[i].trim())) {
          const li = document.createElement('li');
          appendInlineMarkdown(li, lines[i].trim().replace(/^[-*•]\s+/, ''), glossaryHits);
          ul.appendChild(li);
          i++;
        }
        container.appendChild(ul);
        continue;
      }

      if (/^\d+[.)]\s+/.test(trimmed)) {
        const ol = document.createElement('ol');
        while (i < lines.length && /^\d+[.)]\s+/.test(lines[i].trim())) {
          const li = document.createElement('li');
          appendInlineMarkdown(li, lines[i].trim().replace(/^\d+[.)]\s+/, ''), glossaryHits);
          ol.appendChild(li);
          i++;
        }
        container.appendChild(ol);
        continue;
      }

      const heading = trimmed.match(/^#{1,4}\s+(.*)$/);
      if (heading) {
        const p = document.createElement('p');
        const strong = document.createElement('strong');
        appendInlineMarkdown(strong, heading[1], glossaryHits);
        p.appendChild(strong);
        container.appendChild(p);
        i++;
        continue;
      }

      const paraLines = [];
      while (i < lines.length) {
        const cur = lines[i].trim();
        if (!cur || cur.startsWith('```') || /^(?:---|\*\*\*|___)$/.test(cur) || /^>\s?/.test(cur) || /^[-*•]\s+/.test(cur) || /^\d+[.)]\s+/.test(cur) || /^#{1,4}\s+/.test(cur)) {
          break;
        }
        paraLines.push(lines[i]);
        i++;
      }
      const p = document.createElement('p');
      paraLines.forEach((pLine, idx) => {
        if (idx > 0) p.appendChild(document.createElement('br'));
        appendInlineMarkdown(p, pLine, glossaryHits);
      });
      container.appendChild(p);
    }
  }

  let activeComposingTarget = null;
  document.addEventListener('compositionstart', (e) => {
    activeComposingTarget = e.target || null;
  }, true);
  document.addEventListener('compositionend', () => {
    activeComposingTarget = null;
  }, true);
  document.addEventListener('blur', (e) => {
    if (activeComposingTarget && (e.target === activeComposingTarget || !document.contains(activeComposingTarget))) {
      activeComposingTarget = null;
    }
  }, true);

  function isImeComposing(e) {
    if (!e) return Boolean(activeComposingTarget);
    if (e.isComposing || e.keyCode === 229 || e.key === 'Process') {
      if (e.key === 'Escape') activeComposingTarget = null;
      return true;
    }
    if (activeComposingTarget && (e.target === activeComposingTarget || document.activeElement === activeComposingTarget)) {
      if (e.key === 'Escape') activeComposingTarget = null;
      return true;
    }
    return false;
  }

  function updateStreamTextIncremental(node, nextText) {
    if (!node) return;
    const value = nextText || '';
    const first = node.firstChild;
    if (node.childNodes.length === 1 && first && first.nodeType === Node.TEXT_NODE) {
      const cur = first.nodeValue || '';
      if (cur === value) return;
      if (value.startsWith(cur)) {
        first.appendData(value.slice(cur.length));
        return;
      }
      first.nodeValue = value;
      return;
    }
    node.textContent = value;
  }

  function inferVirtualKey(e) {
    if (e.keyCode) return e.keyCode;
    const code = e.code || '';
    if (e.key === 'Enter' || code === 'Enter' || code === 'NumpadEnter') return 0x0D;
    if (e.key === 'Escape' || code === 'Escape') return 0x1B;
    if (e.key === ' ' || code === 'Space') return 0x20;
    if (/^Key([A-Z])$/.test(code)) return code.charCodeAt(3);
    if (/^Digit([0-9])$/.test(code)) return code.charCodeAt(5);
    if (/^F([1-9]|1[0-2])$/.test(code)) return 0x6F + Number(code.slice(1));
    if (e.key && e.key.length === 1) {
      const upper = e.key.toUpperCase();
      const ch = upper.charCodeAt(0);
      if ((ch >= 0x41 && ch <= 0x5A) || (ch >= 0x30 && ch <= 0x39)) return ch;
      const punctuation = {
        ',': 0xBC, '.': 0xBE, '/': 0xBF, ';': 0xBA, '-': 0xBD,
        '=': 0xBB, '[': 0xDB, '\\': 0xDC, ']': 0xDD, '\'': 0xDE, '`': 0xC0,
      };
      if (punctuation[e.key]) return punctuation[e.key];
    }
    return 0;
  }

  function matchHotkeySpec(e, spec) {
    if (!spec || !spec.virtualKey) return false;
    let mods = 0;
    if (e.altKey) mods |= 1;
    if (e.ctrlKey) mods |= 2;
    if (e.shiftKey) mods |= 4;
    if (e.metaKey) mods |= 8;
    return mods === spec.modifiers && inferVirtualKey(e) === spec.virtualKey;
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

  function statusDotClass(tone) {
    if (tone === 'pulse') return 'dot dot-pulse';
    if (tone === 'warn') return 'dot dot-warn';
    if (tone === 'danger') return 'dot dot-danger';
    if (tone === 'dim') return 'dot dot-dim';
    return 'dot';
  }

  /* ================= UNIFIED WEBUI POPOVER MENUS ================= */
  function createPopoverManager({ maxSurfaceHeight = 520, onHeightNeedChange = null, onOpenChange = null } = {}) {
    let active = null;

    function getMaxSurfaceHeight() {
      const v = typeof maxSurfaceHeight === 'function' ? maxSurfaceHeight() : maxSurfaceHeight;
      return Number.isFinite(v) && v > 120 ? v : 520;
    }

    function getFocusableOptions(menuEl) {
      return [...menuEl.querySelectorAll('.pg-pop-opt:not(:disabled)')];
    }

    function focusOption(menuEl, index) {
      const opts = getFocusableOptions(menuEl);
      if (!opts.length) return;
      const clamped = ((index % opts.length) + opts.length) % opts.length;
      opts[clamped].focus();
      opts[clamped].scrollIntoView?.({ block: 'nearest' });
    }

    function close(restoreFocus = false) {
      if (!active) return false;
      const prev = active;
      active = null;
      prev.backdropEl.remove();
      prev.menuEl.remove();
      if (prev.anchorEl) {
        prev.anchorEl.classList.remove('is-pop-open');
        prev.anchorEl.setAttribute('aria-expanded', 'false');
      }
      if (typeof onHeightNeedChange === 'function') {
        onHeightNeedChange(0);
      }
      if (typeof onOpenChange === 'function') {
        onOpenChange(false, prev.kind);
      }
      if (restoreFocus && prev.anchorEl && typeof prev.anchorEl.focus === 'function') {
        prev.anchorEl.focus();
      }
      return true;
    }

    function open({
      kind,
      anchorEl,
      ariaLabel,
      minWidth = 176,
      maxWidth = 276,
      alignRight = false,
      buildContent,
    }) {
      if (!anchorEl || typeof buildContent !== 'function') return false;
      if (active && active.kind === kind) {
        close(true);
        return false;
      }
      if (active) {
        close(false);
      }

      const backdropEl = document.createElement('div');
      backdropEl.className = 'pg-pop-backdrop';
      backdropEl.addEventListener('pointerdown', (e) => {
        e.preventDefault();
        e.stopPropagation();
        close(false);
      });

      const menuEl = document.createElement('div');
      menuEl.className = 'pg-pop-menu';
      menuEl.dataset.popKind = kind;
      menuEl.setAttribute('role', 'menu');
      menuEl.setAttribute('aria-label', ariaLabel || kind);
      menuEl.tabIndex = -1;
      menuEl.style.minWidth = `${minWidth}px`;
      menuEl.style.maxWidth = `${maxWidth}px`;
      menuEl.style.visibility = 'hidden';

      buildContent(menuEl, close);

      menuEl.addEventListener('keydown', (e) => {
        if (isImeComposing(e)) return;
        const opts = getFocusableOptions(menuEl);
        const curIdx = opts.indexOf(document.activeElement);
        if (e.key === 'ArrowDown') {
          e.preventDefault();
          e.stopPropagation();
          focusOption(menuEl, curIdx < 0 ? 0 : curIdx + 1);
        } else if (e.key === 'ArrowUp') {
          e.preventDefault();
          e.stopPropagation();
          focusOption(menuEl, curIdx < 0 ? opts.length - 1 : curIdx - 1);
        } else if (e.key === 'Home') {
          e.preventDefault();
          e.stopPropagation();
          focusOption(menuEl, 0);
        } else if (e.key === 'End') {
          e.preventDefault();
          e.stopPropagation();
          focusOption(menuEl, opts.length - 1);
        } else if (e.key === 'Enter' || e.key === ' ') {
          if (curIdx >= 0) {
            e.preventDefault();
            e.stopPropagation();
            opts[curIdx].click();
          }
        } else if (e.key === 'Escape') {
          e.preventDefault();
          e.stopPropagation();
          close(true);
        } else if (e.key === 'Tab') {
          close(false);
        }
      });

      document.body.append(backdropEl, menuEl);

      const anchorRect = anchorEl.getBoundingClientRect();
      const top = Math.max(6, Math.round(anchorRect.bottom + 4));
      const maxH = Math.max(120, Math.min(340, Math.floor(getMaxSurfaceHeight() - top - 12)));
      menuEl.style.maxHeight = `${maxH}px`;

      const measuredW = Math.min(maxWidth, Math.max(minWidth, Math.ceil(menuEl.getBoundingClientRect().width)));
      const viewportW = Math.max(document.documentElement.clientWidth || 0, window.innerWidth || 0);
      let left = alignRight ? Math.round(anchorRect.right - measuredW) : Math.round(anchorRect.left);
      left = Math.max(8, Math.min(left, Math.max(8, viewportW - measuredW - 8)));

      menuEl.style.left = `${left}px`;
      menuEl.style.top = `${top}px`;
      menuEl.style.visibility = 'visible';

      const desiredMenuH = Math.min(Math.ceil(menuEl.scrollHeight) + 2, maxH);
      const neededHeight = Math.ceil(top + desiredMenuH + 10);

      anchorEl.classList.add('is-pop-open');
      anchorEl.setAttribute('aria-expanded', 'true');
      active = { kind, anchorEl, backdropEl, menuEl };

      if (typeof onHeightNeedChange === 'function') {
        onHeightNeedChange(neededHeight);
      }
      if (typeof onOpenChange === 'function') {
        onOpenChange(true, kind);
      }

      const opts = getFocusableOptions(menuEl);
      if (opts.length) {
        const selectedIdx = opts.findIndex((o) => o.classList.contains('selected'));
        const target = opts[selectedIdx >= 0 ? selectedIdx : 0];
        target.focus();
        target.scrollIntoView?.({ block: 'nearest' });
      } else {
        menuEl.focus();
      }
      return true;
    }

    function isOpen(kind) {
      if (!active) return false;
      return kind ? active.kind === kind : true;
    }

    function currentKind() {
      return active ? active.kind : null;
    }

    return { open, close, isOpen, currentKind };
  }

  function appendPopoverGroup(menuEl, text) {
    menuEl.appendChild(el('div', 'pg-pop-group', text));
  }

  function appendPopoverSeparator(menuEl) {
    const sep = el('div', 'pg-pop-sep');
    sep.setAttribute('role', 'separator');
    menuEl.appendChild(sep);
  }

  function createPopoverActionRow(iconId, label, onClick, close) {
    const btn = el('button', 'c-opt pg-pop-opt pg-pop-action');
    btn.type = 'button';
    btn.tabIndex = -1;
    btn.setAttribute('role', 'menuitem');
    const main = el('span', 'pg-pop-main');
    const iconWrap = el('span', 'b-badge b-badge-sm');
    iconWrap.appendChild(svgIcon(iconId, 12));
    main.append(iconWrap, el('span', 'pg-pop-name', label));
    btn.appendChild(main);
    btn.addEventListener('click', (e) => {
      e.stopPropagation();
      close(false);
      onClick();
    });
    return btn;
  }

  function populateRoutePopover(menuEl, routeMenu, {
    onSelectRoute,
    onToggleComparison = null,
    onManageComparison = null,
    onManageEngines,
  }) {
    const data = routeMenu || {};
    const profiles = Array.isArray(data.profiles) ? data.profiles : [];
    const freeRoutes = Array.isArray(data.freeRoutes) ? data.freeRoutes : [];
    const customApis = Array.isArray(data.customApis) ? data.customApis : [];

    const makeRouteItem = (item, metaText, isMonoMeta) => {
      const btn = el('button', `c-opt pg-pop-opt${item.active ? ' selected' : ''}`);
      btn.type = 'button';
      btn.tabIndex = -1;
      btn.setAttribute('role', 'menuitemradio');
      btn.setAttribute('aria-checked', String(Boolean(item.active)));
      btn.dataset.routeKey = item.key || '';
      if (item.detail) btn.title = item.detail;

      const main = el('span', 'pg-pop-main');
      main.appendChild(createBrandBadge(item.brandKey || 'custom', '', true));

      const textWrap = el('span', 'pg-pop-text');
      textWrap.appendChild(el('span', 'pg-pop-name', item.shortName || item.id || ''));
      if (metaText) {
        textWrap.appendChild(el('span', isMonoMeta ? 'pg-pop-meta mono' : 'pg-pop-meta', metaText));
      }
      main.appendChild(textWrap);

      const tail = el('span', 'pg-pop-tail');
      if (item.inComparison) {
        tail.appendChild(el('span', 'pg-pop-chip is-active', '对比'));
      }
      if (item.active) {
        tail.appendChild(el('span', 'pg-pop-check', '✓'));
      }

      btn.append(main, tail);
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        onSelectRoute(item);
      });
      return btn;
    };

    if (profiles.length > 0) {
      appendPopoverGroup(menuEl, '模型');
      for (const p of profiles) {
        menuEl.appendChild(makeRouteItem(p, p.modelTag || '', true));
      }
    }

    if (freeRoutes.length > 0 || customApis.length > 0) {
      if (profiles.length > 0) appendPopoverSeparator(menuEl);
      appendPopoverGroup(menuEl, '公共');
      for (const f of freeRoutes) {
        menuEl.appendChild(makeRouteItem(f, f.hint || '', false));
      }
      for (const c of customApis) {
        menuEl.appendChild(makeRouteItem(c, c.hint || '', true));
      }
    }

    if (profiles.length === 0 && freeRoutes.length === 0 && customApis.length === 0) {
      menuEl.appendChild(el('div', 'pg-pop-empty', '暂无可用翻译引擎'));
    }

    if (data.includeComparison && typeof onToggleComparison === 'function') {
      appendPopoverSeparator(menuEl);
      const minE = Number.isInteger(data.minComparisonEngines) ? data.minComparisonEngines : 2;
      const maxE = Number.isInteger(data.maxComparisonEngines) ? data.maxComparisonEngines : 6;
      const count = Number.isInteger(data.comparisonCount) ? data.comparisonCount : 0;
      const activeComp = Boolean(data.isComparisonActive);
      const canEnable = Boolean(data.canEnableComparison);

      const compBtn = el('button', `c-opt pg-pop-opt${activeComp ? ' selected' : ''}`);
      compBtn.type = 'button';
      compBtn.tabIndex = -1;
      compBtn.setAttribute('role', 'menuitemcheckbox');
      compBtn.setAttribute('aria-checked', String(activeComp));
      compBtn.dataset.popAction = 'toggleComparison';
      compBtn.title = canEnable
        ? '开启/关闭多引擎同时翻译与纵向卡片对比'
        : `需在「引擎 → 多路对比」选择 ${minE}–${maxE} 个引擎后开启`;

      const main = el('span', 'pg-pop-main');
      const iconWrap = el('span', 'b-badge b-badge-sm');
      iconWrap.appendChild(svgIcon('ic-compare', 12));
      main.append(iconWrap, el('span', 'pg-pop-name', '多引擎对比'));

      const tail = el('span', 'pg-pop-tail');
      const chipText = canEnable ? `${count}/${maxE}` : `需 ${minE}–${maxE} 路`;
      tail.appendChild(el('span', `pg-pop-chip mono${activeComp ? ' is-active' : ''}`, chipText));
      if (activeComp) {
        tail.appendChild(el('span', 'pg-pop-check', '✓'));
      }
      compBtn.append(main, tail);
      compBtn.addEventListener('click', (e) => {
        e.stopPropagation();
        onToggleComparison();
      });
      menuEl.appendChild(compBtn);
    }

    appendPopoverSeparator(menuEl);
    if (data.includeComparison && typeof onManageComparison === 'function') {
      menuEl.appendChild(createPopoverActionRow('ic-compare', '管理对比引擎', onManageComparison, () => {}));
    }
    if (typeof onManageEngines === 'function') {
      menuEl.appendChild(createPopoverActionRow('ic-gear', '管理引擎', onManageEngines, () => {}));
    }
  }

  function populateStylePopover(menuEl, styleMenu, { onSelectStyle, onManageStyles }) {
    const data = styleMenu || {};
    const builtIn = Array.isArray(data.builtIn) ? data.builtIn : [];
    const custom = Array.isArray(data.custom) ? data.custom : [];

    if (data.support === 'FreeEngine') {
      menuEl.appendChild(el('div', 'pg-pop-empty', '公共翻译暂不支持文字风格'));
      appendPopoverSeparator(menuEl);
    }

    const makeStyleItem = (item) => {
      const btn = el('button', `c-opt pg-pop-opt${item.active ? ' selected' : ''}`);
      btn.type = 'button';
      btn.tabIndex = -1;
      btn.setAttribute('role', 'menuitemradio');
      btn.setAttribute('aria-checked', String(Boolean(item.active)));
      btn.dataset.styleId = item.id || '';
      if (item.description) btn.title = item.description;

      const textWrap = el('span', 'pg-pop-text');
      textWrap.appendChild(el('span', 'pg-pop-name', item.label || item.id || ''));
      if (item.description) {
        textWrap.appendChild(el('span', 'pg-pop-meta', item.description));
      }
      const tail = el('span', 'pg-pop-tail');
      if (item.active) {
        tail.appendChild(el('span', 'pg-pop-check', '✓'));
      }
      btn.append(textWrap, tail);
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        onSelectStyle(item);
      });
      return btn;
    };

    if (builtIn.length > 0) {
      for (const s of builtIn) {
        menuEl.appendChild(makeStyleItem(s));
      }
    }

    if (custom.length > 0) {
      if (builtIn.length > 0) appendPopoverSeparator(menuEl);
      appendPopoverGroup(menuEl, '自定义');
      for (const s of custom) {
        menuEl.appendChild(makeStyleItem(s));
      }
    }

    if (builtIn.length === 0 && custom.length === 0) {
      menuEl.appendChild(el('div', 'pg-pop-empty', '暂无可用风格'));
    }

    if (typeof onManageStyles === 'function') {
      appendPopoverSeparator(menuEl);
      menuEl.appendChild(createPopoverActionRow('ic-sliders', '管理风格', onManageStyles, () => {}));
    }
  }

  function populateLanguagePopover(menuEl, options, selectedTag, { onSelectLanguage }) {
    const list = Array.isArray(options) ? options : [];
    const norm = String(selectedTag || '').toLowerCase();
    for (const opt of list) {
      const isSelected = String(opt.tag || '').toLowerCase() === norm;
      const btn = el('button', `c-opt pg-pop-opt${isSelected ? ' selected' : ''}`);
      btn.type = 'button';
      btn.tabIndex = -1;
      btn.setAttribute('role', 'menuitemradio');
      btn.setAttribute('aria-checked', String(isSelected));
      btn.dataset.langTag = opt.tag || '';
      btn.append(
        el('span', 'pg-pop-name', opt.name || opt.short || opt.tag || ''),
        el('span', 'pg-pop-check', isSelected ? '✓' : '')
      );
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        onSelectLanguage(opt);
      });
      menuEl.appendChild(btn);
    }
  }

  return {
    IS_WPF_HOST,
    injectSvgSprite,
    svgIcon,
    brandIconId,
    createBrandBadge,
    el,
    applyTheme,
    postToHost,
    elementRectPayload,
    wireDragBar,
    showToast,
    renderRichContent,
    renderInlineMarkdown,
    updateStreamTextIncremental,
    isImeComposing,
    matchConfiguredHotkey,
    statusDotClass,
    createPopoverManager,
    populateRoutePopover,
    populateStylePopover,
    populateLanguagePopover,
  };
})();
