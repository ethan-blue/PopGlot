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

  const GALLERY_AI_PRIMARY = [
    { kind: 'ai', key: 'openai', presetId: 'openai', label: 'OpenAI' },
    { kind: 'ai', key: 'claude', presetId: 'claude', label: 'Claude' },
    { kind: 'ai', key: 'deepseek', presetId: 'deepseek', label: 'DeepSeek' },
    { kind: 'ai', key: 'gemini', presetId: 'gemini', label: 'Gemini' },
    { kind: 'ai', key: 'qwen', presetId: 'qwen', label: '通义千问' },
    { kind: 'ai', key: 'kimi', presetId: 'kimi', label: 'Kimi' },
    { kind: 'ai', key: 'doubao', presetId: 'doubao', label: '豆包火山' },
    { kind: 'ai', key: 'ollama', presetId: 'ollama', label: 'Ollama' },
    { kind: 'ai', key: 'mistral', presetId: 'mistral', label: 'Mistral' },
    { kind: 'ai', key: 'grok', presetId: 'grok', label: 'xAI Grok' },
  ];

  const GALLERY_AI_MORE = [
    { kind: 'ai', key: 'zhipu', presetId: 'zhipu', label: '智谱 GLM' },
    { kind: 'ai', key: 'siliconflow', presetId: 'siliconflow', label: 'SiliconFlow' },
    { kind: 'ai', key: 'groq', presetId: 'groq', label: 'Groq' },
    { kind: 'ai', key: 'openrouter', presetId: 'openrouter', label: 'OpenRouter' },
    { kind: 'ai', key: 'lm-studio', presetId: 'lm-studio', label: 'LM Studio' },
    { kind: 'ai', key: 'litellm', presetId: 'litellm', label: 'LiteLLM' },
  ];

  const GALLERY_API_ITEMS = [
    { kind: 'free', key: 'google', freeId: 'Google', label: 'Google 翻译' },
    { kind: 'free', key: 'bing', freeId: 'Bing', label: 'Bing 翻译' },

    { kind: 'free', key: 'mymemory', freeId: 'MyMemory', label: 'MyMemory' },
    { kind: 'free', key: 'yandex', freeId: 'Yandex', label: 'Yandex' },
    { kind: 'free', key: 'tencent', freeId: 'Tencent', label: '腾讯翻译' },
    { kind: 'free', key: 'volcengine', freeId: 'Volcengine', label: '火山翻译' },
    { kind: 'custom-api', key: 'deepl', presetId: 'deeplx', brandAdd: 'deepl', label: 'DeepLX' },
    { kind: 'custom-api', key: 'deepl', presetId: 'deepl-api', label: 'DeepL API' },
    { kind: 'custom-api', key: 'caiyun', presetId: 'caiyun', label: '彩云小译' },
    { kind: 'custom-api', key: 'custom', presetId: 'libre', label: 'LibreTranslate' },
  ];

  const GALLERY_CUSTOM_ITEMS = [
    { kind: 'ai', key: 'custom', presetId: 'custom', label: '自定义 AI 接口 (OpenAI 兼容)' },
    { kind: 'custom-api', key: 'custom', presetId: 'custom-api', label: '自定义 JSON 翻译 API' },
  ];

  const SUGGESTED_MODELS_BY_BRAND = {
    openai: ['gpt-4o-mini', 'gpt-5-mini', 'gpt-5.2'],
    claude: ['claude-haiku-4-5', 'claude-sonnet-4-5', 'claude-sonnet-4-6'],
    deepseek: ['deepseek-chat', 'deepseek-reasoner'],
    gemini: ['gemini-2.5-flash', 'gemini-2.5-pro', 'gemini-3-flash-preview'],
    qwen: ['qwen-turbo', 'qwen-plus', 'qwen3-32b'],
    kimi: ['kimi-k2.5', 'moonshot-v1-8k'],
    doubao: ['doubao-seed-1-6-250615', 'doubao-1-5-pro-32k'],
    zhipu: ['glm-4-flash', 'glm-4.7'],
    grok: ['grok-3-mini', 'grok-3'],
    mistral: ['mistral-small-latest', 'mistral-large-latest'],
    groq: ['llama-3.1-8b-instant', 'llama-3.3-70b-versatile'],
    openrouter: ['openai/gpt-4o-mini', 'anthropic/claude-sonnet-4-5', 'google/gemini-2.5-flash'],
    siliconflow: ['deepseek-ai/DeepSeek-V3', 'Qwen/Qwen3-32B'],
    ollama: ['qwen3:8b', 'gemma3:4b', 'llama3.2'],
    'lm-studio': ['qwen3-8b', 'llama-3.2-3b-instruct'],
  };

  // Foolproof per-brand defaults: fast, accurate translation model + low-latency thinking level.
  const FOOLPROOF_BRAND_DEFAULTS = {
    deepseek: { model: 'deepseek-chat', reasoning: 'auto', officialHost: 'api.deepseek.com' },
    openai: { model: 'gpt-4o-mini', reasoning: 'auto', officialHost: 'api.openai.com' },
    claude: { model: 'claude-haiku-4-5', reasoning: 'off', officialHost: 'api.anthropic.com' },
    gemini: { model: 'gemini-2.5-flash', reasoning: 'off', officialHost: 'generativelanguage.googleapis.com' },
    qwen: { model: 'qwen-plus', reasoning: 'auto', officialHost: 'dashscope.aliyuncs.com' },
    kimi: { model: 'kimi-k2.5', reasoning: 'off', officialHost: 'api.moonshot.cn' },
    doubao: { model: 'doubao-seed-1-6-250615', reasoning: 'off', officialHost: 'ark.cn-beijing.volces.com' },
    zhipu: { model: 'glm-4-flash', reasoning: 'auto', officialHost: 'open.bigmodel.cn' },
    grok: { model: 'grok-3-mini', reasoning: 'low', officialHost: 'api.x.ai' },
    mistral: { model: 'mistral-small-latest', reasoning: 'auto', officialHost: 'api.mistral.ai' },
    groq: { model: 'llama-3.1-8b-instant', reasoning: 'auto', officialHost: 'api.groq.com' },
    openrouter: { model: 'openai/gpt-4o-mini', reasoning: 'auto', officialHost: 'openrouter.ai' },
    siliconflow: { model: 'deepseek-ai/DeepSeek-V3', reasoning: 'auto', officialHost: 'api.siliconflow.cn' },
    ollama: { model: 'qwen3:8b', reasoning: 'off', localAutoFetch: true },
    'lm-studio': { model: 'qwen3-8b', reasoning: 'off', localAutoFetch: true },
  };

  const QUICK_AI_SHORTCUTS = [
    { key: 'deepseek', presetId: 'deepseek', label: 'DeepSeek' },
    { key: 'openai', presetId: 'openai', label: 'OpenAI' },
    { key: 'gemini', presetId: 'gemini', label: 'Gemini' },
    { key: 'claude', presetId: 'claude', label: 'Claude' },
    { key: 'qwen', presetId: 'qwen', label: '通义千问' },
    { key: 'ollama', presetId: 'ollama', label: '本机 Ollama' },
  ];

  function detectBrandFromApiKey(rawKey) {
    const k = String(rawKey || '').trim();
    if (k.length < 12) return null;
    if (/^sk-ant-/i.test(k)) return { key: 'claude', label: 'Claude (Anthropic)' };
    if (/^AIza[0-9A-Za-z_-]{16,}/.test(k)) return { key: 'gemini', label: 'Google Gemini' };
    if (/^sk-or-v1-/i.test(k)) return { key: 'openrouter', label: 'OpenRouter' };
    if (/^gsk_[0-9A-Za-z]{12,}/.test(k)) return { key: 'groq', label: 'Groq' };
    if (/^xai-[0-9A-Za-z]{12,}/i.test(k)) return { key: 'grok', label: 'xAI Grok' };
    return null;
  }

  function extractHostLabel(rawUrl) {
    try {
      return new URL(String(rawUrl || '').trim()).hostname || '';
    } catch {
      return '';
    }
  }

  function resolveEndpointPreview(baseUrl, textEndpoint, model) {
    const b = String(baseUrl || '').trim().replace(/\/+$/, '');
    if (!b) return '';
    let ep = String(textEndpoint || '/chat/completions').trim();
    if (!ep.startsWith('/')) ep = '/' + ep;
    ep = ep.replace('{model}', String(model || '<model>').trim() || '<model>');
    // Avoid duplicating /v1 or /v1beta when base URL already ends with the same version segment.
    const dup = ep.match(/^(\/v\d+(?:beta)?)\//i);
    if (dup && b.toLowerCase().endsWith(dup[1].toLowerCase())) {
      ep = ep.slice(dup[1].length);
    }
    return b + ep;
  }

  function summarizeEngineError(raw, fallback = '连接失败') {
    const s = String(raw || '').trim();
    if (!s) return fallback;
    if (/超时|timed?\s*out/i.test(s)) return '连接超时';
    if (/429|限流|rate\s*limit|额度|quota/i.test(s)) return '请求受限 (429)';
    if (/401|403|api\s*key|密钥|鉴权|unauthorized|invalid.*key/i.test(s)) return '密钥无效或无权限';
    if (/404|not\s*found|模型不存在/i.test(s)) return '地址或模型不存在 (404)';
    if (/离线|未启用网络|安全离线/i.test(s)) return '安全离线模式已拦截';
    if (/网络|连接|dns|ssl|tls|refused|reset/i.test(s)) return '网络连接失败';
    if (s.length <= 24) return s;
    return fallback;
  }

  function renderCompactBannerHtml(ok, shortLabel, detail) {
    const cleanDetail = String(detail || '').trim();
    const showDetails = Boolean(cleanDetail && cleanDetail !== shortLabel);
    if (ok) {
      return `<div class="le-form-msg is-ok"><span class="le-msg-head"><span class="dot"></span><span>${esc(shortLabel)}</span></span></div>`;
    }
    return `<div class="le-form-msg is-error" role="alert">
      <div class="le-msg-head"><span class="dot dot-danger"></span><span>${esc(shortLabel)}</span></div>
      ${showDetails ? `<details class="le-err-details"><summary>详情</summary><div class="le-err-detail-body">${esc(cleanDetail)}</div></details>` : ''}
    </div>`;
  }

  function describeSuggestedModelTag(brandKey, modelId, idx) {
    const low = String(modelId || '').toLowerCase();
    if (idx === 0) return '推荐';
    if (/reasoner|r1|o1|o3|o4|pro|large|sonnet-4-6|5\.2/.test(low)) return '强推理';
    if (/flash|mini|turbo|instant|haiku|small|4b|8b/.test(low)) return '极速';
    return '均衡';
  }

  const PROVIDER_DEFAULT_ENDPOINTS = {
    OpenAiCompatible: '/chat/completions',
    OpenAiResponses: '/responses',
    AnthropicMessages: '/v1/messages',
    GeminiGenerateContent: '/v1beta/models/{model}:generateContent',
  };
  const KNOWN_DEFAULT_ENDPOINTS = new Set(Object.values(PROVIDER_DEFAULT_ENDPOINTS));

  const LIB_PAGE_SIZE = 120;
  const LIB_ROW_HEIGHT = 58;
  const LIB_VIRTUAL_THRESHOLD = 50;
  const LIB_OVERSCAN = 8;

  const state = {
    // Library
    libTab: 'glossary',
    libFilter: '',
    editingGlossarySource: null,
    glossaryEditDraft: null,
    confirmDeleteKey: null,
    importMenuOpen: false,
    exportMenuOpen: false,
    libraryLoaded: false,
    addingGlossary: false,
    savingGlossaryEdit: false,
    loadingMoreTab: null,
    history: [],
    vocab: [],
    glossary: [],
    historyById: new Map(),
    vocabById: new Map(),
    counts: { history: 0, vocab: 0, glossary: 0 },
    tabMeta: {
      history: { loaded: false, stale: true, hasMore: false, totalMatched: 0, serverPaged: false, query: '' },
      vocab: { loaded: false, stale: true, hasMore: false, totalMatched: 0, serverPaged: false, query: '' },
      glossary: { loaded: false, stale: true, hasMore: false, totalMatched: 0, serverPaged: false, query: '' },
    },
    virtualRows: [],
    virtualTab: null,
    virtualRange: null,
    lastRenderedLibTab: null,
    lastRenderedFilter: null,
    vocabularyReadOnly: false,
    vocabularyNotice: null,
    historyEnabled: true,

    // Engines
    enginesLoaded: false,
    ehView: null,
    galleryMoreOpen: false,
    draftPreset: null,
    draftCustomPreset: null,
    profileDrafts: {},
    customDrafts: {},
    assessmentByView: {},
    fetchedModelsByView: {},
    autoDiscoveredModelByView: {},
    fetchingModelsKeys: new Set(),
    modelDropdownOpenView: null,
    modelDropdownFilter: '',
    keyRevealedByView: {},
    manualThinkingViews: new Set(),
    moreHotkeysOpen: false,
    formErrorsByView: {},
    testFeedbackByKey: {},
    testingKeys: new Set(),
    templates: [],
    customApiPresets: [],
    profiles: [],
    freeRoutes: [],
    customApis: [],
    comparison: null,
    tray: null,
    testingKey: null,
    saving: false,
    lastTestMessage: null,
    confirmDeleteProfileId: null,
    confirmDeleteCustomId: null,
    confirmDeleteRowKey: null,
    formError: null,
    legacyCredentialNotice: null,
    undo: null,
    undoTimer: null,

    // Inline Settings
    setTab: 'general',
    settingsLoaded: false,
    settingsData: null,
    helpArticleFile: 'index.md',
    helpArticleCache: {},
    helpLoading: false,
    recordingSlot: null,
    addingPrompt: false,
    promptDraft: null,
    savingPrompt: false,
    promptError: null,
    hotkeyError: null,
    proxyModeDraft: null,
    proxyUrlDraft: null,
    proxyError: null,
    savingProxy: false,
    backupPreview: null,
    backupBusy: false,
    backupError: null,
    checkingUpdate: false,
    updateCheckResult: null,
  };

  let requestCounter = 0;
  let comparisonSaveSeq = 0;
  let comparisonDomSig = '';
  let toastTimer = null;
  let confirmTimer = null;
  const handledSurfaceEvents = new WeakSet();
  const pendingTestRequests = new Map();
  const pendingTestStateRequests = new Map();
  const pendingQuickEnableByTestReq = new Map();
  const autoFetchedLocalViews = new Set();
  const pendingEngineSaves = new Map();
  const latestAssessRequestByView = new Map();
  const pendingLibraryRequests = new Map();
  const pendingSettingsRequests = new Map();
  let pendingPromptSaveRequestId = null;

  function nextRequestId(prefix) {
    requestCounter += 1;
    return `${prefix}-${Date.now()}-${requestCounter}`;
  }

  function esc(str) {
    return String(str ?? '').replace(/[&<>"']/g, (c) => ({
      '&': '&amp;',
      '<': '&lt;',
      '>': '&gt;',
      '"': '&quot;',
      "'": '&#39;',
    }[c]));
  }

  function showToast(msg) {
    if (!msg) return;
    const node = $('#toastEl');
    if (!node) return;
    node.textContent = msg;
    node.classList.add('show');
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => node.classList.remove('show'), 1600);
  }

  async function copyToClipboard(text, okMsg) {
    if (host) {
      host.postMessage({ type: 'copy', text, targetKey: 'lib', label: '' });
      return true;
    }
    if (!navigator.clipboard?.writeText) return false;
    try {
      await navigator.clipboard.writeText(text);
      if (okMsg) showToast(okMsg);
      return true;
    } catch {
      showToast('复制失败');
      return false;
    }
  }

  function brandBadge(brandKey, label, small = false) {
    const cls = small ? 'b-badge b-badge-sm' : 'b-badge';
    const key = String(brandKey || 'custom').toLowerCase();
    const symbolId = KNOWN_BRANDS.has(key) ? `br-${key}` : 'br-custom';
    return `<span class="${cls}" title="${esc(label || key)}" aria-hidden="true"><svg viewBox="0 0 24 24"><use href="#${symbolId}"/></svg></span>`;
  }

  function postToHost(payload) {
    if (!host) {
      showToast('未连接到桌面宿主');
      return false;
    }
    host.postMessage(payload);
    return true;
  }

  function armTwoStepConfirm(key, onTimeout) {
    clearTimeout(confirmTimer);
    state.confirmDeleteKey = key;
    confirmTimer = setTimeout(() => {
      if (state.confirmDeleteKey === key) {
        state.confirmDeleteKey = null;
        if (onTimeout) onTimeout();
      }
    }, 3200);
  }

  function requestLibraryTab(tab, opts = {}) {
    const targetTab = tab || state.libTab || 'glossary';
    const query = typeof opts.query === 'string' ? opts.query : state.libFilter.trim();
    const offset = Number.isFinite(opts.offset) ? Math.max(0, opts.offset) : 0;
    const limit = Number.isFinite(opts.limit) ? opts.limit : LIB_PAGE_SIZE;
    const append = Boolean(opts.append);
    const reqId = nextRequestId('lib-load');
    pendingLibraryRequests.set(reqId, { kind: 'load', tab: targetTab, append, query });
    if (append) {
      state.loadingMoreTab = targetTab;
    }
    postToHost({
      action: 'library:load',
      requestId: reqId,
      tab: targetTab,
      query,
      offset,
      limit,
      append,
    });
  }

  function currentLibraryArray(tab) {
    if (tab === 'history') return state.history;
    if (tab === 'vocab') return state.vocab;
    return state.glossary;
  }

  function rebuildLibraryMaps() {
    state.historyById = new Map();
    for (const item of state.history) {
      if (item && item.id) state.historyById.set(item.id, item);
    }
    state.vocabById = new Map();
    for (const item of state.vocab) {
      if (item && item.id) state.vocabById.set(item.id, item);
    }
  }

  /* ==================== 1. LIBRARY ==================== */
  function initLibraryDom() {
    const pane = $('#pane-library');
    if (!pane) return;

    const activeBtn = $('.seg-btn[data-lib].active', pane);
    if (activeBtn?.dataset.lib) state.libTab = activeBtn.dataset.lib;

    $$('.seg-btn[data-lib]', pane).forEach((btn) => {
      btn.addEventListener('click', () => {
        const nextTab = btn.dataset.lib;
        if (state.libTab === nextTab) return;
        state.libTab = nextTab;
        state.editingGlossarySource = null;
        state.glossaryEditDraft = null;
        state.confirmDeleteKey = null;
        state.importMenuOpen = false;
        state.exportMenuOpen = false;
        renderLibrary();
        const meta = state.tabMeta[nextTab];
        const q = state.libFilter.trim();
        if (!meta?.loaded || meta.stale || meta.query !== q) {
          requestLibraryTab(nextTab, { offset: 0, query: q });
        }
      });
    });

    const filterInput = $('#libFilterInput', pane);
    if (filterInput) {
      let filterTimer = null;
      const applyFilter = () => {
        state.confirmDeleteKey = null;
        const tab = state.libTab;
        const meta = state.tabMeta[tab];
        const arr = currentLibraryArray(tab);
        const total = Number(state.counts?.[tab] ?? arr.length);
        const needsServerFilter = Boolean(meta?.hasMore || meta?.serverPaged || total > arr.length);
        if (needsServerFilter) {
          requestLibraryTab(tab, { offset: 0, query: state.libFilter.trim() });
        } else {
          renderLibrary();
        }
      };
      filterInput.addEventListener('input', (e) => {
        state.libFilter = e.target.value;
        clearTimeout(filterTimer);
        if (!state.libFilter.trim()) {
          applyFilter();
          return;
        }
        filterTimer = setTimeout(applyFilter, 80);
      });
    }

    const importBtn = $('#libImportBtn', pane);
    if (importBtn && importBtn.parentElement && !importBtn.parentElement.classList.contains('le-import-wrap')) {
      const wrap = document.createElement('div');
      wrap.className = 'le-export-wrap le-import-wrap';
      importBtn.parentElement.insertBefore(wrap, importBtn);
      wrap.appendChild(importBtn);

      const menu = document.createElement('div');
      menu.className = 'le-export-menu';
      menu.id = 'leImportMenu';
      menu.hidden = true;
      menu.innerHTML = `
        <button class="le-export-item" type="button" data-imp-overwrite="false"><span>导入 CSV（跳过重复）</span></button>
        <button class="le-export-item" type="button" data-imp-overwrite="true"><span>导入 CSV（覆盖重复）</span></button>
      `;
      wrap.appendChild(menu);

      importBtn.addEventListener('click', (e) => {
        e.stopPropagation();
        state.exportMenuOpen = false;
        renderExportMenu();
        state.importMenuOpen = !state.importMenuOpen;
        menu.hidden = !state.importMenuOpen;
      });

      $$('[data-imp-overwrite]', menu).forEach((item) => {
        item.addEventListener('click', (e) => {
          e.stopPropagation();
          state.importMenuOpen = false;
          menu.hidden = true;
          const reqId = nextRequestId('lib-imp-gl');
          pendingLibraryRequests.set(reqId, { kind: 'imp-gl', tab: 'glossary' });
          postToHost({
            action: 'library:importGlossaryCsv',
            requestId: reqId,
            overwrite: item.dataset.impOverwrite === 'true',
            tab: 'glossary',
            query: state.libFilter.trim(),
            limit: Math.max(LIB_PAGE_SIZE, state.glossary.length),
          });
        });
      });

      document.addEventListener('click', (e) => {
        if (state.importMenuOpen && !wrap.contains(e.target)) {
          state.importMenuOpen = false;
          menu.hidden = true;
        }
      });
    }

    const exportBtn = $('#libExportBtn', pane);
    if (exportBtn && exportBtn.parentElement && !exportBtn.parentElement.classList.contains('le-export-wrap')) {
      const wrap = document.createElement('div');
      wrap.className = 'le-export-wrap';
      exportBtn.parentElement.insertBefore(wrap, exportBtn);
      wrap.appendChild(exportBtn);

      const menu = document.createElement('div');
      menu.className = 'le-export-menu';
      menu.id = 'leExportMenu';
      menu.hidden = true;
      wrap.appendChild(menu);

      exportBtn.addEventListener('click', (e) => {
        e.stopPropagation();
        state.importMenuOpen = false;
        const impMenu = $('#leImportMenu');
        if (impMenu) impMenu.hidden = true;
        state.exportMenuOpen = !state.exportMenuOpen;
        renderExportMenu();
      });

      document.addEventListener('click', (e) => {
        if (state.exportMenuOpen && !wrap.contains(e.target)) {
          state.exportMenuOpen = false;
          renderExportMenu();
        }
      });
    }

    const scopeSel = $('#glNewScope', pane);
    const tgtInput = $('#glNewTgt', pane);
    if (scopeSel && tgtInput) {
      scopeSel.hidden = true;
      const syncTargetField = () => {
        const keep = scopeSel.value === '保留原文';
        tgtInput.disabled = keep;
        tgtInput.required = !keep;
        tgtInput.placeholder = keep ? '保留原文' : '指定译法';
        if (keep) tgtInput.value = '';
        window.PopGlotSyncCustomSelect?.('glNewScopeWrap', scopeSel, { bordered: true });
      };
      scopeSel.addEventListener('change', syncTargetField);
      syncTargetField();
    }

    const addForm = $('#glossaryAddForm', pane);
    if (addForm) {
      addForm.addEventListener('submit', (e) => {
        e.preventDefault();
        if (state.addingGlossary) return;
        const src = ($('#glNewSrc', pane)?.value || '').trim();
        const scope = $('#glNewScope', pane)?.value || '全引擎';
        const keepOriginal = scope === '保留原文';
        const tgt = keepOriginal ? '' : ($('#glNewTgt', pane)?.value || '').trim();
        if (!src || (!keepOriginal && !tgt)) return;
        const reqId = nextRequestId('lib-add-gl');
        state.addingGlossary = true;
        const submitBtn = $('button[type="submit"]', addForm);
        if (submitBtn) submitBtn.disabled = true;
        pendingLibraryRequests.set(reqId, { kind: 'add-gl', tab: 'glossary' });
        if (!postToHost({
          action: 'library:addGlossary',
          requestId: reqId,
          sourceTerm: src,
          targetTerm: tgt,
          keepOriginal,
          tab: 'glossary',
          query: state.libFilter.trim(),
          limit: Math.max(LIB_PAGE_SIZE, state.glossary.length),
        })) {
          state.addingGlossary = false;
          pendingLibraryRequests.delete(reqId);
          if (submitBtn) submitBtn.disabled = false;
        }
      });
    }

    const wrap = $('#libTableWrap', pane);
    if (wrap) {
      const commitGlossaryEdit = () => {
        if (state.savingGlossaryEdit) return;
        const original = state.editingGlossarySource;
        if (!original) return;
        const s = ($('#editGlSrc', wrap)?.value || '').trim();
        const keep = ($('#editGlScope', wrap)?.value || '全引擎') === '保留原文';
        const t = keep ? '' : ($('#editGlTgt', wrap)?.value || '').trim();
        if (!s || (!keep && !t)) {
          showToast(keep ? '请填写术语原文' : '请填写术语原文与译法');
          return;
        }
        const reqId = nextRequestId('lib-upd-gl');
        state.savingGlossaryEdit = true;
        state.glossaryEditDraft = { originalSource: original, sourceTerm: s, targetTerm: t, keepOriginal: keep };
        const saveBtn = $('[data-gl-save]', wrap);
        if (saveBtn) saveBtn.disabled = true;
        pendingLibraryRequests.set(reqId, { kind: 'upd-gl', tab: 'glossary', originalSource: original });
        if (!postToHost({
          action: 'library:updateGlossary',
          requestId: reqId,
          originalSourceTerm: original,
          sourceTerm: s,
          targetTerm: t,
          keepOriginal: keep,
          tab: 'glossary',
          query: state.libFilter.trim(),
          limit: Math.max(LIB_PAGE_SIZE, state.glossary.length),
        })) {
          state.savingGlossaryEdit = false;
          pendingLibraryRequests.delete(reqId);
          if (saveBtn) saveBtn.disabled = false;
        }
      };

      wrap.addEventListener('click', (e) => {
        const target = e.target;
        if (!target || typeof target.closest !== 'function') return;

        if (target.closest('#libClearHistoryBtn')) {
          const clearKey = 'clear-history';
          if (state.confirmDeleteKey !== clearKey) {
            armTwoStepConfirm(clearKey, renderLibrary);
            renderLibrary();
            return;
          }
          state.confirmDeleteKey = null;
          const reqId = nextRequestId('lib-clear-hist');
          pendingLibraryRequests.set(reqId, { kind: 'clear-hist', tab: 'history' });
          postToHost({
            action: 'library:clearHistory',
            requestId: reqId,
            tab: 'history',
            query: state.libFilter.trim(),
            limit: LIB_PAGE_SIZE,
          });
          return;
        }

        if (target.closest('#libRetryVocabBtn')) {
          const reqId = nextRequestId('lib-retry-vocab');
          pendingLibraryRequests.set(reqId, { kind: 'retry-vocab', tab: 'vocab' });
          postToHost({
            action: 'library:retryVocab',
            requestId: reqId,
            tab: 'vocab',
            query: state.libFilter.trim(),
            limit: Math.max(LIB_PAGE_SIZE, state.vocab.length),
          });
          return;
        }

        if (target.closest('#libLoadMoreBtn')) {
          const tab = state.libTab;
          if (state.loadingMoreTab !== tab) {
            requestLibraryTab(tab, { offset: currentLibraryArray(tab).length, append: true });
          }
          return;
        }

        const histSend = target.closest('[data-hist-send]');
        if (histSend) {
          const item = state.historyById.get(histSend.dataset.histSend);
          if (item) {
            reopenInWorkbench(
              item.source,
              item.workbenchSourceTag,
              item.workbenchTargetTag,
              item.translation,
              item.engineName,
              item.brandKey
            );
          }
          return;
        }

        const histCopy = target.closest('[data-hist-copy]');
        if (histCopy) {
          const item = state.historyById.get(histCopy.dataset.histCopy);
          if (item) copyToClipboard(item.translation, '已复制');
          return;
        }

        const histDel = target.closest('[data-hist-del]');
        if (histDel) {
          const reqId = nextRequestId('lib-del-hist');
          pendingLibraryRequests.set(reqId, { kind: 'del-hist', tab: 'history' });
          postToHost({
            action: 'library:deleteHistory',
            requestId: reqId,
            id: histDel.dataset.histDel,
            tab: 'history',
            query: state.libFilter.trim(),
            limit: Math.max(LIB_PAGE_SIZE, state.history.length),
          });
          return;
        }

        const vocabSend = target.closest('[data-vocab-send]');
        if (vocabSend) {
          const item = state.vocabById.get(vocabSend.dataset.vocabSend);
          if (item) {
            reopenInWorkbench(
              item.word,
              item.workbenchSourceTag,
              item.workbenchTargetTag,
              item.translation,
              '',
              ''
            );
          }
          return;
        }

        const vocabCopy = target.closest('[data-vocab-copy]');
        if (vocabCopy) {
          const item = state.vocabById.get(vocabCopy.dataset.vocabCopy);
          if (item) copyToClipboard(`${item.word}\n${item.translation}`, '已复制');
          return;
        }

        const vocabDel = target.closest('[data-vocab-del]');
        if (vocabDel) {
          const reqId = nextRequestId('lib-del-vocab');
          pendingLibraryRequests.set(reqId, { kind: 'del-vocab', tab: 'vocab' });
          postToHost({
            action: 'library:deleteVocab',
            requestId: reqId,
            id: vocabDel.dataset.vocabDel,
            tab: 'vocab',
            query: state.libFilter.trim(),
            limit: Math.max(LIB_PAGE_SIZE, state.vocab.length),
          });
          return;
        }

        if (target.closest('[data-gl-save]')) {
          commitGlossaryEdit();
          return;
        }

        if (target.closest('[data-gl-cancel]')) {
          state.editingGlossarySource = null;
          state.glossaryEditDraft = null;
          state.savingGlossaryEdit = false;
          renderLibrary();
          return;
        }

        const glToggle = target.closest('[data-gl-toggle]');
        if (glToggle) {
          const entry = state.virtualRows[Number(glToggle.dataset.glToggle)];
          if (entry) {
            const reqId = nextRequestId('lib-tog-gl');
            pendingLibraryRequests.set(reqId, { kind: 'tog-gl', tab: 'glossary' });
            postToHost({
              action: 'library:toggleGlossary',
              requestId: reqId,
              sourceTerm: entry.sourceTerm,
              enabled: !entry.enabled,
              tab: 'glossary',
              query: state.libFilter.trim(),
              limit: Math.max(LIB_PAGE_SIZE, state.glossary.length),
            });
          }
          return;
        }

        const glEdit = target.closest('[data-gl-edit]');
        if (glEdit) {
          const entry = state.virtualRows[Number(glEdit.dataset.glEdit)];
          if (!entry) return;
          state.editingGlossarySource = entry.sourceTerm;
          state.glossaryEditDraft = {
            originalSource: entry.sourceTerm,
            sourceTerm: entry.sourceTerm,
            targetTerm: entry.targetTerm || '',
            keepOriginal: Boolean(entry.keepOriginal),
          };
          renderLibrary();
          $('#editGlSrc', wrap)?.focus();
          return;
        }

        const glDel = target.closest('[data-gl-del]');
        if (glDel) {
          const entry = state.virtualRows[Number(glDel.dataset.glDel)];
          if (entry) {
            const reqId = nextRequestId('lib-del-gl');
            pendingLibraryRequests.set(reqId, { kind: 'del-gl', tab: 'glossary' });
            postToHost({
              action: 'library:deleteGlossary',
              requestId: reqId,
              sourceTerm: entry.sourceTerm,
              tab: 'glossary',
              query: state.libFilter.trim(),
              limit: Math.max(LIB_PAGE_SIZE, state.glossary.length),
            });
          }
        }
      });

      const syncGlossaryDraftFromDom = () => {
        if (!state.editingGlossarySource) return;
        const srcEl = $('#editGlSrc', wrap);
        const tgtEl = $('#editGlTgt', wrap);
        const scopeEl = $('#editGlScope', wrap);
        if (!srcEl && !tgtEl && !scopeEl) return;
        const keep = (scopeEl?.value || '全引擎') === '保留原文';
        if (tgtEl) {
          tgtEl.disabled = keep;
          if (keep) tgtEl.value = '';
          tgtEl.placeholder = keep ? '保留原文' : '指定译法';
        }
        state.glossaryEditDraft = {
          originalSource: state.editingGlossarySource,
          sourceTerm: srcEl ? srcEl.value : '',
          targetTerm: keep ? '' : (tgtEl ? tgtEl.value : ''),
          keepOriginal: keep,
        };
      };

      wrap.addEventListener('input', (e) => {
        if (e.target?.id === 'editGlSrc' || e.target?.id === 'editGlTgt') {
          syncGlossaryDraftFromDom();
        }
      });

      wrap.addEventListener('change', (e) => {
        if (e.target?.id === 'editGlScope') {
          syncGlossaryDraftFromDom();
        }
      });

      wrap.addEventListener('keydown', (e) => {
        if (e.target?.id === 'editGlSrc' || e.target?.id === 'editGlTgt') {
          if (e.key === 'Enter') {
            e.preventDefault();
            commitGlossaryEdit();
          } else if (e.key === 'Escape') {
            e.preventDefault();
            state.editingGlossarySource = null;
            state.glossaryEditDraft = null;
            state.savingGlossaryEdit = false;
            renderLibrary();
          }
        }
      });

      let scrollRaf = 0;
      wrap.addEventListener('scroll', () => {
        if (scrollRaf) return;
        scrollRaf = requestAnimationFrame(() => {
          scrollRaf = 0;
          updateVirtualListWindow(wrap);
          const tab = state.libTab;
          const meta = state.tabMeta[tab];
          if (meta?.hasMore && state.loadingMoreTab !== tab) {
            if (wrap.scrollTop + wrap.clientHeight >= wrap.scrollHeight - 280) {
              requestLibraryTab(tab, { offset: currentLibraryArray(tab).length, append: true });
            }
          }
        });
      });
    }
  }

  function renderExportMenu() {
    const menu = $('#leExportMenu');
    if (!menu) return;
    menu.hidden = !state.exportMenuOpen;
    if (!state.exportMenuOpen) return;

    let copyOptions;
    let fileOptions;
    if (state.libTab === 'history') {
      copyOptions = [{ label: '复制 CSV', fmt: 'csv' }, { label: '复制 Markdown', fmt: 'md' }, { label: '复制 JSON', fmt: 'json' }];
      fileOptions = [{ label: '保存 CSV…', fmt: 'csv' }, { label: '保存 Markdown…', fmt: 'md' }, { label: '保存 JSON…', fmt: 'json' }];
    } else if (state.libTab === 'vocab') {
      copyOptions = [{ label: '复制 Anki (.tsv)', fmt: 'anki' }, { label: '复制 CSV', fmt: 'csv' }, { label: '复制 JSON', fmt: 'json' }];
      fileOptions = [{ label: '保存 Anki (.tsv)…', fmt: 'anki' }, { label: '保存 CSV…', fmt: 'csv' }, { label: '保存 Markdown…', fmt: 'md' }];
    } else {
      copyOptions = [{ label: '复制 CSV', fmt: 'csv' }, { label: '复制 JSON', fmt: 'json' }];
      fileOptions = [{ label: '保存 CSV…', fmt: 'csv' }, { label: '保存 JSON…', fmt: 'json' }];
    }

    menu.innerHTML = `
      ${copyOptions.map((o) => `<button class="le-export-item" type="button" data-exp-copy="${o.fmt}"><span>${esc(o.label)}</span></button>`).join('')}
      <div class="le-export-sep"></div>
      ${fileOptions.map((o) => `<button class="le-export-item" type="button" data-exp-file="${o.fmt}"><span>${esc(o.label)}</span></button>`).join('')}
    `;

    $$('[data-exp-copy]', menu).forEach((btn) => {
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        state.exportMenuOpen = false;
        renderExportMenu();
        postToHost({ action: 'library:export', requestId: nextRequestId('lib-exp'), tab: state.libTab, format: btn.dataset.expCopy });
      });
    });

    $$('[data-exp-file]', menu).forEach((btn) => {
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        state.exportMenuOpen = false;
        renderExportMenu();
        postToHost({ action: 'library:exportFile', requestId: nextRequestId('lib-exp-file'), tab: state.libTab, format: btn.dataset.expFile });
      });
    });
  }

  function reopenInWorkbench(sourceText, srcLangTag, tgtLangTag, carriedTranslation = '', engineName = '', brandKey = '') {
    document.dispatchEvent(new CustomEvent('popglot:open-in-workbench', {
      detail: {
        sourceText,
        srcLang: srcLangTag,
        tgtLang: tgtLangTag,
        carriedTranslation: carriedTranslation || '',
        translate: false,
        engineName: engineName || '',
        brandKey: brandKey || '',
      },
      bubbles: true,
    }));
  }

  function renderEmptyState(label) {
    return `
      <div class="empty-centered">
        <span class="eng-icon" style="width:34px;height:34px"><svg width="16" height="16" viewBox="0 0 24 24"><use href="#ic-book"/></svg></span>
        <span>${esc(label)}</span>
      </div>
    `;
  }

  // ---- Library undo bar (one in-memory ticket per delete/clear, 20s window) ----
  function currentUndoTicket() {
    const t = state.undo;
    return t && Number.isFinite(t.expiresAtMs) && t.expiresAtMs > Date.now() ? t : null;
  }

  function applyUndoTicket(data) {
    const id = typeof data.undoTicketId === 'string' ? data.undoTicketId : '';
    const expiresAtMs = typeof data.undoExpiresUtc === 'string' ? Date.parse(data.undoExpiresUtc) : NaN;
    const live = Boolean(id) && Number.isFinite(expiresAtMs) && expiresAtMs > Date.now();
    const prev = state.undo;
    // Only the ticket's identity + deadline decide whether the countdown is
    // replaced. A routine refresh that re-announces the same live ticket must
    // leave the existing expiry timer alone, or the bar would outlive the ticket.
    const changed = live
      ? (!prev || prev.id !== id || prev.expiresAtMs !== expiresAtMs)
      : Boolean(prev);
    if (!live) {
      if (changed) clearTimeout(state.undoTimer);
      state.undo = null;
      return;
    }
    if (changed) {
      clearTimeout(state.undoTimer);
      state.undoTimer = setTimeout(() => {
        state.undo = null;
        renderLibrary();
      }, expiresAtMs - Date.now() + 50);
    }
    state.undo = { id, expiresAtMs, label: typeof data.undoLabel === 'string' ? data.undoLabel : '' };
  }

  function renderUndoBar(pane, wrap) {
    let bar = $('#libUndoBar', pane);
    const ticket = currentUndoTicket();
    if (!ticket) {
      if (bar) bar.remove();
      return;
    }
    if (!bar) {
      bar = document.createElement('div');
      bar.id = 'libUndoBar';
      bar.className = 'le-banner le-banner-warn';
      bar.setAttribute('role', 'status');
      wrap.parentNode.insertBefore(bar, wrap);
    }
    const remain = Math.max(0, Math.ceil((ticket.expiresAtMs - Date.now()) / 1000));
    bar.innerHTML = `<span>${esc(ticket.label || '已删除')} · <span class="dim">${remain}s 内可撤销</span></span>` +
      '<button class="btn btn-xs btn-primary" id="libUndoBtn" type="button">撤销</button>';
    // The bar sits beside #libTableWrap, not inside it, so the list's delegated
    // click handler never sees it: bind the button directly.
    $('#libUndoBtn', bar)?.addEventListener('click', performUndo);
  }

  function performUndo() {
    const ticket = currentUndoTicket();
    clearTimeout(state.undoTimer);
    state.undo = null;
    renderLibrary();
    if (!ticket) return;
    const reqId = nextRequestId('lib-undo');
    pendingLibraryRequests.set(reqId, { kind: 'undo', tab: 'all' });
    postToHost({
      action: 'library:undo',
      requestId: reqId,
      ticketId: ticket.id,
    });
  }

  function renderLibrary() {
    const pane = $('#pane-library');
    if (!pane) return;

    $('#cntHistory', pane).textContent = state.counts.history || '';
    $('#cntVocab', pane).textContent = state.counts.vocab || '';
    $('#cntGlossary', pane).textContent = state.counts.glossary || '';

    $$('.seg-btn[data-lib]', pane).forEach((b) => {
      const active = b.dataset.lib === state.libTab;
      b.classList.toggle('active', active);
      b.setAttribute('aria-selected', active ? 'true' : 'false');
    });

    const addForm = $('#glossaryAddForm', pane);
    if (addForm) addForm.style.display = state.libTab === 'glossary' ? 'grid' : 'none';

    const importBtn = $('#libImportBtn', pane);
    if (importBtn) {
      importBtn.hidden = state.libTab !== 'glossary';
      const impWrap = importBtn.closest('.le-import-wrap');
      if (impWrap) impWrap.hidden = state.libTab !== 'glossary';
      const impMenu = $('#leImportMenu', pane);
      if (impMenu && state.libTab !== 'glossary') impMenu.hidden = true;
    }

    const wrap = $('#libTableWrap', pane);
    if (!wrap) return;
    renderUndoBar(pane, wrap);
    const q = state.libFilter.trim().toLowerCase();
    if (state.lastRenderedLibTab !== state.libTab || state.lastRenderedFilter !== q) {
      wrap.scrollTop = 0;
      state.lastRenderedLibTab = state.libTab;
      state.lastRenderedFilter = q;
    }

    if (state.libTab === 'history') {
      renderHistoryList(wrap, q);
      return;
    }
    if (state.libTab === 'vocab') {
      renderVocabList(wrap, q);
      return;
    }
    renderGlossaryList(wrap, q);
  }

  function renderHistoryRow(r) {
    return `
      <div class="lib-item lib-item-v">
        ${brandBadge(r.brandKey, `${r.engineName} · ${r.timeLabel}`, false)}
        <div class="lib-item-main">
          <div class="lib-clamp muted" style="font-size:12px" title="${esc(r.source)}">${esc(r.source)}</div>
          <div class="lib-clamp" style="font-size:13.5px;font-weight:500" title="${esc(r.translation)}">${esc(r.translation)}</div>
        </div>
        <div class="lib-item-tools">
          <button class="icon-btn icon-btn-sm" data-hist-send="${esc(r.id)}" type="button" title="在工作台打开" aria-label="在工作台打开"><svg width="13" height="13" viewBox="0 0 24 24"><use href="#ic-ext"/></svg></button>
          <button class="icon-btn icon-btn-sm" data-hist-copy="${esc(r.id)}" type="button" title="复制译文" aria-label="复制译文"><svg width="13" height="13" viewBox="0 0 24 24"><use href="#ic-copy"/></svg></button>
          <button class="icon-btn icon-btn-sm" data-hist-del="${esc(r.id)}" type="button" title="删除" aria-label="删除"><svg width="13" height="13" viewBox="0 0 24 24"><use href="#ic-trash"/></svg></button>
        </div>
      </div>
    `;
  }

  function renderVocabRow(r) {
    return `
      <div class="lib-item lib-item-v">
        <div class="lib-item-main">
          <div class="row">
            <strong class="mono" style="font-size:13.5px">${esc(r.word)}</strong>
            ${r.phonetic && r.phonetic !== '—' ? `<span class="mono dim" style="font-size:11.5px">${esc(r.phonetic)}</span>` : ''}
          </div>
          <div class="lib-clamp muted" style="font-size:12.5px" title="${esc(r.translation)}">${esc(r.translation)}</div>
        </div>
        <div class="lib-item-tools">
          <button class="icon-btn icon-btn-sm" data-vocab-send="${esc(r.id)}" type="button" title="在工作台打开" aria-label="在工作台打开"><svg width="13" height="13" viewBox="0 0 24 24"><use href="#ic-ext"/></svg></button>
          <button class="icon-btn icon-btn-sm" data-vocab-copy="${esc(r.id)}" type="button" title="复制" aria-label="复制"><svg width="13" height="13" viewBox="0 0 24 24"><use href="#ic-copy"/></svg></button>
          <button class="icon-btn icon-btn-sm" data-vocab-del="${esc(r.id)}" type="button" title="移除" aria-label="移除" ${state.vocabularyReadOnly ? 'disabled' : ''}><svg width="13" height="13" viewBox="0 0 24 24"><use href="#ic-trash"/></svg></button>
        </div>
      </div>
    `;
  }

  function renderGlossaryRow(r, idx) {
    if (state.editingGlossarySource && state.editingGlossarySource.toLowerCase() === r.sourceTerm.toLowerCase()) {
      const draft = state.glossaryEditDraft && state.glossaryEditDraft.originalSource.toLowerCase() === r.sourceTerm.toLowerCase()
        ? state.glossaryEditDraft
        : { sourceTerm: r.sourceTerm, targetTerm: r.targetTerm, keepOriginal: Boolean(r.keepOriginal) };
      return `
        <div class="lib-item" style="gap:6px">
          <input class="input-compact" id="editGlSrc" value="${esc(draft.sourceTerm)}" style="max-width:160px" aria-label="编辑原文" />
          <input class="input-compact" id="editGlTgt" value="${esc(draft.targetTerm)}" placeholder="${draft.keepOriginal ? '保留原文' : '指定译法'}" ${draft.keepOriginal ? 'disabled' : ''} style="max-width:160px" aria-label="编辑译法" />
          <select class="select-compact" id="editGlScope" aria-label="编辑范围">
            <option value="全引擎" ${!draft.keepOriginal ? 'selected' : ''}>替换</option>
            <option value="保留原文" ${draft.keepOriginal ? 'selected' : ''}>保留</option>
          </select>
          <div class="row" style="gap:4px;flex-shrink:0">
            <button class="btn btn-xs btn-primary" data-gl-save="true" type="button" ${state.savingGlossaryEdit ? 'disabled' : ''}>保存</button>
            <button class="btn btn-xs" data-gl-cancel="true" type="button">取消</button>
          </div>
        </div>
      `;
    }

    return `
      <div class="lib-item">
        <div class="row" style="gap:9px;min-width:0;flex:1">
          <button class="icon-btn icon-btn-sm" data-gl-toggle="${idx}" type="button" title="${r.enabled ? '已启用（点击停用）' : '已停用（点击启用）'}" aria-label="${esc(r.sourceTerm)} ${r.enabled ? '已启用' : '已停用'}">
            <span class="dot ${r.enabled ? '' : 'dot-dim'}"></span>
          </button>
          <code class="lib-clamp" style="font-size:12.5px">${esc(r.sourceTerm)}</code>
          <span class="dim">→</span>
          <span class="lib-clamp" style="font-weight:600;font-size:13px">${r.keepOriginal ? '<span class="dim">[保留原文]</span>' : esc(r.targetTerm)}</span>
        </div>
        <div class="lib-item-tools">
          <button class="icon-btn icon-btn-sm" data-gl-edit="${idx}" type="button" title="编辑" aria-label="编辑"><svg width="13" height="13" viewBox="0 0 24 24"><use href="#ic-edit"/></svg></button>
          <button class="icon-btn icon-btn-sm" data-gl-del="${idx}" type="button" title="删除" aria-label="删除"><svg width="13" height="13" viewBox="0 0 24 24"><use href="#ic-trash"/></svg></button>
        </div>
      </div>
    `;
  }

  function renderRowForTab(tab, row, idx) {
    if (tab === 'history') return renderHistoryRow(row);
    if (tab === 'vocab') return renderVocabRow(row);
    return renderGlossaryRow(row, idx);
  }

  function computeVirtualRange(wrap, total) {
    const viewportH = wrap.clientHeight || 520;
    const scrollTop = wrap.scrollTop || 0;
    const start = Math.max(0, Math.floor(scrollTop / LIB_ROW_HEIGHT) - LIB_OVERSCAN);
    const visible = Math.ceil(viewportH / LIB_ROW_HEIGHT) + LIB_OVERSCAN * 2;
    const end = Math.min(total, start + visible);
    return { start, end };
  }

  function buildVirtualSliceHtml(tab, rows, start, end) {
    const topPad = start * LIB_ROW_HEIGHT;
    const bottomPad = Math.max(0, (rows.length - end) * LIB_ROW_HEIGHT);
    const slice = [];
    if (topPad > 0) slice.push(`<div class="le-vspacer" style="height:${topPad}px"></div>`);
    for (let i = start; i < end; i++) {
      slice.push(renderRowForTab(tab, rows[i], i));
    }
    if (bottomPad > 0) slice.push(`<div class="le-vspacer" style="height:${bottomPad}px"></div>`);
    return slice.join('');
  }

  function updateVirtualListWindow(wrap) {
    const tab = state.virtualTab;
    const rows = state.virtualRows;
    if (!tab || !Array.isArray(rows) || rows.length <= LIB_VIRTUAL_THRESHOLD) return;
    const vlist = $('#libVList', wrap);
    if (!vlist) return;
    const range = computeVirtualRange(wrap, rows.length);
    if (state.virtualRange && state.virtualRange.start === range.start && state.virtualRange.end === range.end) {
      return;
    }
    state.virtualRange = range;
    vlist.innerHTML = buildVirtualSliceHtml(tab, rows, range.start, range.end);
  }

  function renderTabRowsWithVirtualization(wrap, tab, bannerHtml, rows, footerHtml = '') {
    state.virtualTab = tab;
    state.virtualRows = rows;
    if (rows.length <= LIB_VIRTUAL_THRESHOLD) {
      state.virtualRange = null;
      wrap.innerHTML = `
        ${bannerHtml}
        <div class="le-vlist" id="libVList">${rows.map((r, i) => renderRowForTab(tab, r, i)).join('')}</div>
        ${footerHtml}
      `;
      return;
    }
    const range = computeVirtualRange(wrap, rows.length);
    state.virtualRange = range;
    wrap.innerHTML = `
      ${bannerHtml}
      <div class="le-vlist" id="libVList">${buildVirtualSliceHtml(tab, rows, range.start, range.end)}</div>
      ${footerHtml}
    `;
  }

  function renderLoadMoreFooter(tab) {
    const meta = state.tabMeta[tab];
    if (!meta?.hasMore) return '';
    const loading = state.loadingMoreTab === tab;
    const loadedCount = currentLibraryArray(tab).length;
    const total = meta.totalMatched || state.counts[tab] || loadedCount;
    return `
      <div class="le-load-more">
        <button class="btn btn-xs" id="libLoadMoreBtn" type="button" ${loading ? 'disabled' : ''}>
          ${loading ? '加载中…' : `加载更多（已显示 ${loadedCount} / ${total}）`}
        </button>
      </div>
    `;
  }

  function renderHistoryList(wrap, q) {
    const rows = state.history.filter((r) => !q ||
      r.source.toLowerCase().includes(q) ||
      r.translation.toLowerCase().includes(q) ||
      r.engineName.toLowerCase().includes(q));

    if (!rows.length) {
      state.virtualRows = [];
      state.virtualRange = null;
      wrap.innerHTML = renderEmptyState(q ? '无匹配记录' : '暂无历史');
      return;
    }

    const totalHistory = Number.isFinite(state.counts?.history) && state.counts.history > 0
      ? state.counts.history
      : state.history.length;
    const clearKey = 'clear-history';
    const clearArmed = state.confirmDeleteKey === clearKey;
    const countSummary = q
      ? `匹配 ${rows.length} / 共 ${totalHistory} 条`
      : `共 ${totalHistory} 条`;
    const clearBtnLabel = clearArmed
      ? `确认清空全部 ${totalHistory} 条？`
      : '清空全部';
    const clearBtnTitle = q
      ? `将清空全部 ${totalHistory} 条历史记录（不仅是当前筛选的 ${rows.length} 条）`
      : `清空全部 ${totalHistory} 条历史记录`;

    const bannerHtml = `
      <div class="le-banner">
        <span class="dim">${esc(countSummary)}${clearArmed ? ' · 将删除全部历史记录' : ''}</span>
        <button class="btn btn-xs ${clearArmed ? 'btn-danger' : ''}" id="libClearHistoryBtn" type="button" title="${esc(clearBtnTitle)}">
          ${esc(clearBtnLabel)}
        </button>
      </div>
    `;

    renderTabRowsWithVirtualization(wrap, 'history', bannerHtml, rows, renderLoadMoreFooter('history'));
  }

  function renderVocabList(wrap, q) {
    const meta = state.tabMeta.vocab;
    const rows = meta?.serverPaged
      ? state.vocab
      : state.vocab.filter((r) => !q ||
        r.word.toLowerCase().includes(q) ||
        r.translation.toLowerCase().includes(q) ||
        r.explanation.toLowerCase().includes(q));

    const readonlyBanner = state.vocabularyReadOnly ? `
      <div class="le-banner le-banner-warn">
        <span>${esc(state.vocabularyNotice || '生词本只读模式')}</span>
        <button class="btn btn-xs" id="libRetryVocabBtn" type="button">重载</button>
      </div>
    ` : '';

    if (!rows.length) {
      state.virtualRows = [];
      state.virtualRange = null;
      wrap.innerHTML = `${readonlyBanner}${renderEmptyState(q ? '无匹配生词' : '暂无生词')}`;
      return;
    }

    renderTabRowsWithVirtualization(wrap, 'vocab', readonlyBanner, rows, renderLoadMoreFooter('vocab'));
  }

  function renderGlossaryList(wrap, q) {
    const rows = state.glossary.filter((r) => !q ||
      r.sourceTerm.toLowerCase().includes(q) ||
      r.targetTerm.toLowerCase().includes(q));

    if (!rows.length) {
      state.virtualRows = [];
      state.virtualRange = null;
      wrap.innerHTML = renderEmptyState(q ? '无匹配术语' : '暂无术语词条');
      return;
    }

    const activeEl = document.activeElement;
    const activeEditId = activeEl && wrap.contains(activeEl) && (activeEl.id === 'editGlSrc' || activeEl.id === 'editGlTgt' || activeEl.id === 'editGlScope')
      ? activeEl.id
      : null;
    const selStart = activeEditId && typeof activeEl.selectionStart === 'number' ? activeEl.selectionStart : null;
    const selEnd = activeEditId && typeof activeEl.selectionEnd === 'number' ? activeEl.selectionEnd : null;

    renderTabRowsWithVirtualization(wrap, 'glossary', '', rows, renderLoadMoreFooter('glossary'));

    if (activeEditId) {
      const restored = $(`#${activeEditId}`, wrap);
      if (restored && !restored.disabled) {
        restored.focus({ preventScroll: true });
        if (selStart !== null && typeof restored.setSelectionRange === 'function') {
          try { restored.setSelectionRange(selStart, selEnd ?? selStart); } catch { }
        }
      }
    }
  }

  /* ==================== 2. ENGINES (UPRIGHT COMPACT) ==================== */
  function disarmOverviewRowDelete(container) {
    if (!state.confirmDeleteRowKey) return;
    state.confirmDeleteRowKey = null;
    if (!container) return;
    $$('[data-eh-row-del].is-armed', container).forEach((btn) => {
      const name = btn.dataset.ehRowName || '';
      btn.className = 'icon-btn icon-btn-sm le-svc-del-btn';
      btn.title = '删除';
      btn.setAttribute('aria-label', name ? `删除 ${name}` : '删除');
      btn.innerHTML = '<svg width="13" height="13" viewBox="0 0 24 24"><use href="#ic-trash"/></svg>';
    });
  }

  function initEnginesDom() {
    const pane = $('#pane-engines');
    if (!pane) return;

    $('#ehOfflineBtn', pane)?.addEventListener('click', () => {
      postToHost({ action: 'engines:toggleOffline', requestId: nextRequestId('eng-off') });
    });

    $$('[data-eh-tab]', pane).forEach((btn) => {
      btn.addEventListener('click', () => {
        const tab = btn.dataset.ehTab;
        state.formError = null;
        state.lastTestMessage = null;
        state.confirmDeleteRowKey = null;
        if (tab === 'gallery') {
          state.ehView = 'gallery';
        } else if (tab === 'comparison') {
          state.ehView = 'comparison';
        } else {
          state.ehView = 'active';
        }
        renderEngines();
      });
    });

    document.addEventListener('click', (e) => {
      if (state.modelDropdownOpenView) {
        const combo = e.target?.closest?.('#ehModelCombo');
        if (!combo) {
          state.modelDropdownOpenView = null;
          state.modelDropdownFilter = '';
          const dd = $('#ehModelDropdown', pane);
          const caret = $('#ehModelDropBtn', pane);
          if (dd) dd.hidden = true;
          if (caret) {
            caret.classList.remove('is-open');
            caret.setAttribute('aria-expanded', 'false');
          }
        }
      }
      if (!state.confirmDeleteRowKey) return;
      const delBtn = e.target?.closest?.('[data-eh-row-del]');
      if (delBtn && delBtn.dataset.ehRowDel === state.confirmDeleteRowKey) return;
      disarmOverviewRowDelete($('#ehContent', pane));
    });
  }

  function resolveInitialEhView() {
    if (state.ehView) {
      if (state.ehView === 'active' || state.ehView === 'gallery' || state.ehView === 'comparison' ||
          state.ehView.startsWith('new:') || state.ehView.startsWith('new-custom:')) {
        return state.ehView;
      }
      if (!state.enginesLoaded) return state.ehView;
      if (state.ehView.startsWith('profile:') && state.profiles.some((p) => p.id === state.ehView.slice(8))) return state.ehView;
      if (state.ehView.startsWith('free:') && state.freeRoutes.some((f) => f.id === state.ehView.slice(5))) return state.ehView;
      if (state.ehView.startsWith('custom:') && state.customApis.some((c) => c.id === state.ehView.slice(7))) return state.ehView;
    }
    return 'active';
  }

  function comparisonSignature(comp) {
    if (!comp) return '';
    const sel = Array.isArray(comp.selected) ? comp.selected : [];
    const cand = Array.isArray(comp.candidates) ? comp.candidates : [];
    return JSON.stringify({
      enabled: Boolean(comp.enabled),
      selected: sel.map((x) => `${x.kind}:${x.id}:${Boolean(x.autoExpand)}`),
      candidates: cand.map((x) => `${x.kind}:${x.id}`).sort(),
    });
  }

  function isInComparisonList(kind, id) {
    const selected = state.comparison?.selected;
    if (!Array.isArray(selected)) return null;
    return selected.find((x) => x.kind === kind && x.id === id) || null;
  }

  function isViewSaving(viewKey) {
    for (const p of pendingEngineSaves.values()) {
      if (p.viewKey === viewKey) return true;
    }
    return false;
  }

  function captureFocusState(container) {
    const active = document.activeElement;
    if (!active || !container || !container.contains(active) || !active.id) return null;
    const info = { id: active.id };
    if (typeof active.selectionStart === 'number') {
      info.start = active.selectionStart;
      info.end = active.selectionEnd;
    }
    return info;
  }

  function restoreFocusState(container, info) {
    if (!info || !container) return;
    const el = document.getElementById(info.id);
    if (!el || !container.contains(el) || el.disabled) return;
    el.focus({ preventScroll: true });
    if (typeof info.start === 'number' && typeof el.setSelectionRange === 'function') {
      try { el.setSelectionRange(info.start, info.end ?? info.start); } catch { }
    }
  }

  function renderEngines() {
    const pane = $('#pane-engines');
    if (!pane) return;

    const prevView = state.ehView;
    state.ehView = resolveInitialEhView();
    const sidebar = $('#ehSidebar', pane);
    const content = $('#ehContent', pane);
    if (!sidebar || !content) return;

    const focusInfo = prevView === state.ehView ? captureFocusState(content) : null;

    const offlineBtn = $('#ehOfflineBtn', pane);
    if (offlineBtn && state.tray) {
      const off = Boolean(state.tray.offlineMode);
      offlineBtn.classList.toggle('active', off);
      offlineBtn.title = off ? '离线模式：已开启（点击关闭）' : '离线模式：关闭';
      offlineBtn.setAttribute('aria-pressed', String(off));
    }

    const isAddMode = state.ehView === 'gallery' || state.ehView.startsWith('new:') || state.ehView.startsWith('new-custom:');
    const isCompMode = state.ehView === 'comparison';
    const isOverviewMode = state.ehView === 'active';

    $$('[data-eh-tab]', pane).forEach((btn) => {
      const t = btn.dataset.ehTab;
      const on = (t === 'gallery' && isAddMode) || (t === 'comparison' && isCompMode) || (t === 'active' && !isAddMode && !isCompMode);
      btn.classList.toggle('active', on);
    });

    // Horizontal strip is retired; keep hidden programmatic hooks only when outside overview so selector queries stay valid without duplicates.
    sidebar.hidden = true;
    if (isOverviewMode) {
      sidebar.innerHTML = '';
    } else {
      sidebar.innerHTML = `
        <button hidden data-eh-sel="gallery" type="button"></button>
        <button hidden data-eh-sel="comparison" type="button"></button>
        ${state.profiles.map((p) => `<button hidden data-eh-sel="profile:${esc(p.id)}" type="button"></button>`).join('')}
        ${state.customApis.map((c) => `<button hidden data-eh-sel="custom:${esc(c.id)}" type="button"></button>`).join('')}
        ${state.freeRoutes.map((f) => `<button hidden data-eh-sel="free:${esc(f.id)}" type="button"></button>`).join('')}
      `;
      $$('[data-eh-sel]', sidebar).forEach((btn) => {
        btn.addEventListener('click', () => {
          state.ehView = btn.dataset.ehSel;
          state.draftPreset = null;
          state.draftCustomPreset = null;
          state.confirmDeleteProfileId = null;
          state.confirmDeleteCustomId = null;
          renderEngines();
        });
      });
    }

    if (state.ehView !== 'comparison') {
      comparisonDomSig = '';
    }

    if (state.ehView === 'active') {
      renderActiveOverview(content);
    } else if (state.ehView === 'gallery') {
      renderEngineGallery(content);
    } else if (state.ehView === 'comparison') {
      renderComparisonEditor(content);
    } else if (state.ehView.startsWith('new:')) {
      const presetId = state.ehView.slice(4);
      const preset = state.draftPreset || state.templates.find((t) => t.presetId === presetId) || null;
      renderProfileEditor(content, null, preset);
    } else if (state.ehView.startsWith('new-custom:')) {
      const presetId = state.ehView.slice(11);
      const preset = state.draftCustomPreset || findCustomPreset(presetId);
      renderCustomApiEditor(content, null, preset);
    } else if (state.ehView.startsWith('profile:')) {
      const profile = state.profiles.find((p) => p.id === state.ehView.slice(8));
      if (profile) renderProfileEditor(content, profile, null);
      else renderActiveOverview(content);
    } else if (state.ehView.startsWith('free:')) {
      const route = state.freeRoutes.find((f) => f.id === state.ehView.slice(5));
      if (route) renderFreeRouteEditor(content, route);
    } else if (state.ehView.startsWith('custom:')) {
      const custom = state.customApis.find((c) => c.id === state.ehView.slice(7));
      if (custom) renderCustomApiEditor(content, custom, null);
      else renderActiveOverview(content);
    }

    if (focusInfo && prevView === state.ehView) {
      restoreFocusState(content, focusInfo);
    }
  }

  function renderActiveOverview(content) {
    const activeProfile = state.profiles.find((p) => p.isActive);
    const activeCustom = state.customApis.find((c) => c.isActive);
    const activeFree = state.freeRoutes.find((f) => f.isActive);
    const activeName = activeProfile?.shortName || activeProfile?.name || activeCustom?.name || activeFree?.name || '';

    const renderBadges = ({ isActive, isEnabled, compEntry, warnText }) => {
      const badges = [];
      if (isActive) badges.push('<span class="le-svc-badge is-primary">默认</span>');
      if (compEntry) {
        const compLabel = compEntry.autoExpand ? '对比中' : '手动';
        const compTitle = compEntry.autoExpand ? '参与自动多路对比' : '不自动翻译，点 ▶ 才调用，省额度';
        badges.push(`<span class="le-svc-badge is-comp" title="${compTitle}">${compLabel}</span>`);
      }
      if (!isEnabled) badges.push('<span class="le-svc-badge is-dim">已停用</span>');
      else if (warnText) badges.push(`<span class="le-svc-badge is-warn">${esc(warnText)}</span>`);
      return badges.join('');
    };

    const renderRowActions = ({ kind, id, name, isActive, isEnabled, canActivate, canDelete, canSwitch }) => {
      const defaultBtn = isEnabled && !isActive && canActivate
        ? `<button class="btn btn-xs" type="button" data-eh-quick-act="${kind}" data-eh-quick-id="${esc(id)}">设为默认</button>`
        : '';
      let delBtn = '';
      if (canDelete) {
        const delKey = `${kind}:${id}`;
        const armed = state.confirmDeleteRowKey === delKey;
        delBtn = armed
          ? `<button class="btn btn-xs btn-danger le-svc-del-btn is-armed" type="button" data-eh-row-del="${esc(delKey)}" data-eh-row-name="${esc(name)}" title="再次点击确认删除" aria-label="确认删除 ${esc(name)}">确认?</button>`
          : `<button class="icon-btn icon-btn-sm le-svc-del-btn" type="button" data-eh-row-del="${esc(delKey)}" data-eh-row-name="${esc(name)}" title="删除" aria-label="删除 ${esc(name)}"><svg width="13" height="13" viewBox="0 0 24 24"><use href="#ic-trash"/></svg></button>`;
      }
      const swBtn = canSwitch
        ? `<button class="sw sw-sm ${isEnabled ? 'on' : ''}" type="button" role="switch" aria-checked="${Boolean(isEnabled)}" aria-label="${isEnabled ? '停用' : '启用'} ${esc(name)}" title="${isEnabled ? '已启用，点击停用' : '已停用，点击启用'}" data-eh-row-sw="${kind}" data-eh-row-id="${esc(id)}"></button>`
        : '';
      return `${defaultBtn}${delBtn}${swBtn}`;
    };

    const profileRows = state.profiles.map((p) => {
      const compEntry = isInComparisonList('Profile', p.id) || (p.inComparison ? { autoExpand: p.comparisonAutoExpand } : null);
      const badges = renderBadges({
        isActive: p.isActive,
        isEnabled: p.isEnabled,
        compEntry,
        warnText: !p.isExecutable ? (p.notReadyReason || '待完善') : '',
      });
      const detail = p.textModel || p.apiBaseUrl || '';
      const actionsHtml = renderRowActions({
        kind: 'profile',
        id: p.id,
        name: p.shortName || p.name,
        isActive: p.isActive,
        isEnabled: p.isEnabled,
        canActivate: p.isExecutable,
        canDelete: true,
        canSwitch: true,
      });
      return `
        <div class="le-svc-row ${p.isActive ? 'is-active' : ''} ${!p.isEnabled ? 'is-disabled' : ''}">
          <button class="le-svc-main" data-eh-sel="profile:${esc(p.id)}" type="button">
            ${brandBadge(p.brandKey, p.name)}
            <div class="le-svc-info">
              <div class="le-svc-title-row">
                <span class="le-svc-name">${esc(p.shortName || p.name)}</span>
                ${badges}
              </div>
              ${detail ? `<div class="le-svc-detail mono">${esc(detail)}</div>` : ''}
            </div>
          </button>
          <div class="le-svc-actions">
            ${actionsHtml}
          </div>
        </div>
      `;
    }).join('');

    const customRows = state.customApis.map((c) => {
      const compEntry = isInComparisonList('CustomApi', c.id);
      const badges = renderBadges({
        isActive: c.isActive,
        isEnabled: c.isEnabled,
        compEntry,
        warnText: !c.endpoint ? '缺地址' : '',
      });
      const actionsHtml = renderRowActions({
        kind: 'custom',
        id: c.id,
        name: c.name,
        isActive: c.isActive,
        isEnabled: c.isEnabled,
        canActivate: true,
        canDelete: true,
        canSwitch: true,
      });
      return `
        <div class="le-svc-row ${c.isActive ? 'is-active' : ''} ${!c.isEnabled ? 'is-disabled' : ''}">
          <button class="le-svc-main" data-eh-sel="custom:${esc(c.id)}" type="button">
            ${brandBadge(c.brandKey || 'custom', c.name)}
            <div class="le-svc-info">
              <div class="le-svc-title-row">
                <span class="le-svc-name">${esc(c.name)}</span>
                ${badges}
              </div>
              ${c.endpoint ? `<div class="le-svc-detail mono">${esc(c.endpoint)}</div>` : ''}
            </div>
          </button>
          <div class="le-svc-actions">
            ${actionsHtml}
          </div>
        </div>
      `;
    }).join('');

    const freeRows = state.freeRoutes.map((f) => {
      const compEntry = isInComparisonList('FreeProvider', f.id);
      const badges = renderBadges({
        isActive: f.isActive,
        isEnabled: f.isEnabled,
        compEntry,
        warnText: '',
      });
      const actionsHtml = renderRowActions({
        kind: 'free',
        id: f.id,
        name: f.name,
        isActive: f.isActive,
        isEnabled: f.isEnabled,
        canActivate: true,
        canDelete: false,
        canSwitch: f.id !== 'Auto',
      });
      return `
        <div class="le-svc-row ${f.isActive ? 'is-active' : ''} ${!f.isEnabled ? 'is-disabled' : ''}">
          <button class="le-svc-main" data-eh-sel="free:${esc(f.id)}" type="button">
            ${brandBadge(f.brandKey, f.name)}
            <div class="le-svc-info">
              <div class="le-svc-title-row">
                <span class="le-svc-name">${esc(f.name)}</span>
                ${badges}
              </div>
              ${f.detail ? `<div class="le-svc-detail">${esc(f.detail)}</div>` : ''}
            </div>
          </button>
          <div class="le-svc-actions">
            ${actionsHtml}
          </div>
        </div>
      `;
    }).join('');

    content.innerHTML = `
      <div class="eh-overview-head">
        <span class="eh-overview-summary muted">${activeName ? `默认：<strong>${esc(activeName)}</strong>` : '服务列表'}</span>
      </div>

      <div class="le-section-head">
        <div class="le-section-title" style="margin:0">AI 模型</div>
        ${state.profiles.length ? `<button class="btn btn-xs" type="button" data-eh-quick-add="__gallery">+ 添加 AI</button>` : ''}
      </div>
      ${state.profiles.length
        ? `<div class="le-svc-list">${profileRows}</div>`
        : `<div class="le-quickstart-card">
            <div class="le-quickstart-head">
              <strong>3 秒接入 AI 精译</strong>
              <span class="dim">当前已可直接使用免费公共翻译；点下方服务商粘贴 API Key 即可一键启用 AI</span>
            </div>
            <div class="le-quickstart-pills">
              ${QUICK_AI_SHORTCUTS.map((q) => `
                <button class="le-quick-pill" type="button" data-eh-quick-add="${esc(q.presetId)}">
                  ${brandBadge(q.key, q.label, true)}
                  <span>${esc(q.label)}</span>
                </button>
              `).join('')}
              <button class="le-quick-pill is-more" type="button" data-eh-quick-add="__gallery">更多服务商 →</button>
            </div>
          </div>`}

      <div class="le-section-title">翻译 API</div>
      <div class="le-svc-list">
        ${customRows}
        ${freeRows}
      </div>
    `;

    $$('[data-eh-quick-add]', content).forEach((btn) => {
      btn.addEventListener('click', () => {
        const target = btn.dataset.ehQuickAdd;
        state.formError = null;
        state.lastTestMessage = null;
        if (target === '__gallery') {
          state.ehView = 'gallery';
          renderEngines();
          return;
        }
        const tpl = state.templates.find((t) => t.presetId === target || t.brandKey === target)
          || state.templates.find((t) => t.presetId === 'custom');
        if (!tpl) {
          state.ehView = 'gallery';
          renderEngines();
          return;
        }
        state.draftPreset = tpl;
        state.ehView = `new:${tpl.presetId}`;
        renderEngines();
      });
    });

    $$('[data-eh-sel]', content).forEach((btn) => {
      btn.addEventListener('click', () => {
        state.ehView = btn.dataset.ehSel;
        state.draftPreset = null;
        state.draftCustomPreset = null;
        state.confirmDeleteProfileId = null;
        state.confirmDeleteCustomId = null;
        state.confirmDeleteRowKey = null;
        state.formError = null;
        state.lastTestMessage = null;
        renderEngines();
      });
    });

    $$('[data-eh-quick-act]', content).forEach((btn) => {
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        disarmOverviewRowDelete(content);
        const kind = btn.dataset.ehQuickAct;
        const id = btn.dataset.ehQuickId;
        if (!kind || !id) return;
        postToHost({ action: 'engines:activate', requestId: nextRequestId('eng-act'), kind, id });
      });
    });

    $$('[data-eh-row-sw]', content).forEach((btn) => {
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        disarmOverviewRowDelete(content);
        const kind = btn.dataset.ehRowSw;
        const id = btn.dataset.ehRowId;
        if (!kind || !id) return;
        const next = !btn.classList.contains('on');
        const row = btn.closest('.le-svc-row');
        const prevDisabled = row ? row.classList.contains('is-disabled') : !next;

        btn.classList.toggle('on', next);
        btn.setAttribute('aria-checked', String(next));
        btn.title = next ? '已启用，点击停用' : '已停用，点击启用';
        row?.classList.toggle('is-disabled', !next);

        let item = null;
        let sent = false;
        if (kind === 'profile') {
          item = state.profiles.find((p) => p.id === id) || null;
          if (item) item.isEnabled = next;
          sent = postToHost({ action: 'engines:setProfileEnabled', requestId: nextRequestId('eng-en'), id, enabled: next });
        } else if (kind === 'custom') {
          item = state.customApis.find((c) => c.id === id) || null;
          if (item) item.isEnabled = next;
          sent = postToHost({ action: 'engines:toggleCustomApi', requestId: nextRequestId('eng-cust-en'), id, enabled: next });
        } else if (kind === 'free') {
          item = state.freeRoutes.find((f) => f.id === id) || null;
          if (item) item.isEnabled = next;
          sent = postToHost({ action: 'engines:toggleFreeRoute', requestId: nextRequestId('eng-free-en'), id, enabled: next });
        }

        if (!sent) {
          btn.classList.toggle('on', !next);
          btn.setAttribute('aria-checked', String(!next));
          btn.title = !next ? '已启用，点击停用' : '已停用，点击启用';
          row?.classList.toggle('is-disabled', prevDisabled);
          if (item) item.isEnabled = !next;
        }
      });
    });

    $$('[data-eh-row-del]', content).forEach((btn) => {
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        const delKey = btn.dataset.ehRowDel;
        if (!delKey) return;
        if (state.confirmDeleteRowKey !== delKey) {
          disarmOverviewRowDelete(content);
          state.confirmDeleteRowKey = delKey;
          btn.className = 'btn btn-xs btn-danger le-svc-del-btn is-armed';
          btn.textContent = '确认?';
          btn.title = '再次点击确认删除';
          const name = btn.dataset.ehRowName || '';
          btn.setAttribute('aria-label', name ? `确认删除 ${name}` : '确认删除');
          return;
        }
        state.confirmDeleteRowKey = null;
        btn.disabled = true;
        if (delKey.startsWith('profile:')) {
          const id = delKey.slice(8);
          const reqId = nextRequestId('eng-del');
          pendingEngineSaves.set(reqId, { viewKey: 'active', type: 'delete', profileId: id });
          if (!postToHost({ action: 'engines:deleteProfile', requestId: reqId, id })) {
            pendingEngineSaves.delete(reqId);
            btn.disabled = false;
            disarmOverviewRowDelete(content);
          }
        } else if (delKey.startsWith('custom:')) {
          const id = delKey.slice(7);
          const reqId = nextRequestId('eng-cust-del');
          pendingEngineSaves.set(reqId, { viewKey: 'active', type: 'delete-custom', customId: id });
          if (!postToHost({ action: 'engines:deleteCustomApi', requestId: reqId, id })) {
            pendingEngineSaves.delete(reqId);
            btn.disabled = false;
            disarmOverviewRowDelete(content);
          }
        }
      });
    });
  }

  function findCustomPreset(presetId) {
    const matched = state.customApiPresets.find((p) => p.presetId === presetId);
    if (matched) return matched;
    const fallbacks = {
      deeplx: { presetId: 'deeplx', brandKey: 'deepl', name: 'DeepLX', endpoint: 'http://127.0.0.1:1188/translate', requestTemplate: '{"text":"{text}","source_lang":"{sourceUpper}","target_lang":"{targetUpper}"}', responsePointer: '/data', apiKeyHeader: 'Authorization', apiKeyPrefix: 'Bearer ', hint: '' },
      'deepl-api': { presetId: 'deepl-api', brandKey: 'deepl', name: 'DeepL API', endpoint: 'https://api-free.deepl.com/v2/translate', requestTemplate: '{"text":["{text}"],"target_lang":"{targetUpper}"}', responsePointer: '/translations/0/text', apiKeyHeader: 'Authorization', apiKeyPrefix: 'DeepL-Auth-Key ', hint: '' },
      caiyun: { presetId: 'caiyun', brandKey: 'caiyun', name: '彩云小译 API', endpoint: 'https://api.interpreter.caiyunai.com/v1/translator', requestTemplate: '{"source":["{text}"],"trans_type":"{sourceBase}2{targetBase}","request_id":"popglot","detect":true}', responsePointer: '/target/0', apiKeyHeader: 'x-authorization', apiKeyPrefix: 'token ', hint: '' },
      libre: { presetId: 'libre', brandKey: 'custom', name: 'LibreTranslate', endpoint: 'http://127.0.0.1:5000/translate', requestTemplate: '{"q":"{text}","source":"{sourceBase}","target":"{targetBase}","format":"text"}', responsePointer: '/translatedText', apiKeyHeader: 'Authorization', apiKeyPrefix: 'Bearer ', hint: '' },
      'custom-api': { presetId: 'custom-api', brandKey: 'custom', name: '自定义翻译 API', endpoint: '', requestTemplate: '{"q":"{text}","source":"{sourceBase}","target":"{targetBase}","format":"text"}', responsePointer: '/translatedText', apiKeyHeader: 'Authorization', apiKeyPrefix: 'Bearer ', hint: '' },
    };
    return fallbacks[presetId] || state.customApiPresets[0] || fallbacks['custom-api'];
  }

  function isGalleryItemConfigured(item) {
    if (item.kind === 'ai') {
      return item.key !== 'custom' && state.profiles.some((p) => p.brandKey === item.key);
    }
    if (item.kind === 'free') {
      return state.freeRoutes.some((r) => r.id === item.freeId && r.isActive);
    }
    if (item.kind === 'custom-api') {
      if (item.presetId === 'deeplx') {
        return state.customApis.some((c) => c.brandKey === 'deepl' && !(c.endpoint || '').includes('deepl.com'));
      }
      if (item.presetId === 'deepl-api') {
        return state.customApis.some((c) => c.brandKey === 'deepl' && (c.endpoint || '').includes('deepl.com'));
      }
      if (item.presetId === 'caiyun') {
        return state.customApis.some((c) => c.brandKey === 'caiyun');
      }
      if (item.presetId === 'libre') {
        return state.customApis.some((c) => (c.name || '').toLowerCase().includes('libre'));
      }
    }
    return false;
  }

  function renderGalleryTile(item, listName, idx) {
    const configured = isGalleryItemConfigured(item);
    const brandAttr = item.brandAdd
      ? `data-brand-add="${esc(item.brandAdd)}"`
      : item.kind === 'ai' && item.key !== 'custom'
        ? `data-brand-add="${esc(item.key)}"`
        : '';
    return `
      <button class="brand-tile" ${brandAttr} data-gallery-list="${listName}" data-gallery-idx="${idx}" type="button">
        ${brandBadge(item.key, item.label)}
        <span class="eh-tile-label">${esc(item.label)}</span>
        ${configured ? '<span class="eh-tile-dot" title="已配置" aria-label="已配置"></span>' : ''}
      </button>
    `;
  }

  function renderEngineGallery(content) {
    content.innerHTML = `
      <section class="le-gallery-section" data-gallery-section="ai">
        <div class="le-section-title">AI 模型</div>
        <div class="brand-grid">
          ${GALLERY_AI_PRIMARY.map((item, idx) => renderGalleryTile(item, 'ai-primary', idx)).join('')}
        </div>
        <details class="le-advanced le-gallery-more" id="ehGalleryMoreAi" ${state.galleryMoreOpen ? 'open' : ''}>
          <summary>更多 AI</summary>
          <div class="brand-grid brand-grid-more">
            ${GALLERY_AI_MORE.map((item, idx) => renderGalleryTile(item, 'ai-more', idx)).join('')}
          </div>
        </details>
      </section>

      <section class="le-gallery-section" data-gallery-section="api">
        <div class="le-section-title">翻译 API</div>
        <div class="brand-grid">
          ${GALLERY_API_ITEMS.map((item, idx) => renderGalleryTile(item, 'api', idx)).join('')}
        </div>
      </section>

      <section class="le-gallery-section" data-gallery-section="custom">
        <div class="le-section-title">自定义</div>
        <div class="brand-grid brand-grid-custom">
          ${GALLERY_CUSTOM_ITEMS.map((item, idx) => renderGalleryTile(item, 'custom', idx)).join('')}
        </div>
      </section>
    `;

    $('#ehGalleryMoreAi', content)?.addEventListener('toggle', (e) => {
      state.galleryMoreOpen = Boolean(e.currentTarget.open);
    });

    const lists = {
      'ai-primary': GALLERY_AI_PRIMARY,
      'ai-more': GALLERY_AI_MORE,
      api: GALLERY_API_ITEMS,
      custom: GALLERY_CUSTOM_ITEMS,
    };

    $$('[data-gallery-list]', content).forEach((btn) => {
      btn.addEventListener('click', () => {
        const list = lists[btn.dataset.galleryList];
        const item = list?.[Number(btn.dataset.galleryIdx)];
        if (!item) return;

        state.formError = null;
        state.lastTestMessage = null;

        if (item.kind === 'free') {
          const route = state.freeRoutes.find((f) => f.id === item.freeId || f.brandKey === item.key);
          if (route) {
            state.ehView = `free:${route.id}`;
            renderEngines();
          }
          return;
        }

        if (item.kind === 'custom-api') {
          let existing = null;
          if (item.presetId === 'deeplx') {
            existing = state.customApis.find((c) => c.brandKey === 'deepl' && !(c.endpoint || '').includes('deepl.com'));
          } else if (item.presetId === 'deepl-api') {
            existing = state.customApis.find((c) => c.brandKey === 'deepl' && (c.endpoint || '').includes('deepl.com'));
          } else if (item.presetId === 'caiyun') {
            existing = state.customApis.find((c) => c.brandKey === 'caiyun');
          }
          if (existing) {
            state.ehView = `custom:${existing.id}`;
          } else {
            state.draftCustomPreset = findCustomPreset(item.presetId);
            state.ehView = `new-custom:${item.presetId}`;
          }
          renderEngines();
          return;
        }

        if (item.key !== 'custom') {
          const profile = state.profiles.find((p) => p.brandKey === item.key);
          if (profile) {
            state.ehView = `profile:${profile.id}`;
            renderEngines();
            return;
          }
        }
        const tpl = state.templates.find((t) => t.presetId === item.presetId || t.brandKey === item.key)
          || state.templates.find((t) => t.presetId === 'custom');
        if (!tpl) return;
        state.draftPreset = tpl;
        state.ehView = `new:${tpl.presetId}`;
        renderEngines();
      });
    });
  }

  function tryNormalizeUrlOrigin(rawUrl) {
    if (!rawUrl || !String(rawUrl).trim()) return '';
    try {
      let s = String(rawUrl).trim();
      if (!s.includes('://')) {
        if (/^(localhost|127\.0\.0\.1|\[::1\])(:\d+)?(\/|$)/i.test(s)) s = 'http://' + s;
        else return '';
      }
      const u = new URL(s);
      if (u.protocol !== 'http:' && u.protocol !== 'https:') return '';
      if (u.username || u.password) return '';
      const port = u.port || (u.protocol === 'https:' ? '443' : '80');
      const host = (u.hostname || '').replace(/\.+$/, '').toLowerCase();
      return host ? `${u.protocol}//${host}:${port}` : '';
    } catch {
      return '';
    }
  }

  function isSameOriginUrl(a, b) {
    const oa = tryNormalizeUrlOrigin(a);
    const ob = tryNormalizeUrlOrigin(b);
    return Boolean(oa && ob && oa === ob);
  }

  function isLocalUrlDraft(rawUrl) {
    const o = tryNormalizeUrlOrigin(rawUrl);
    if (!o) return false;
    try {
      const h = new URL(o).hostname.replace(/^\[|\]$/g, '').toLowerCase();
      return h === 'localhost' || h === '127.0.0.1' || h === '::1';
    } catch {
      return false;
    }
  }

  function buildCapabilityHintHtml(cap) {
    if (!cap) return '';
    const cls = cap.isValid === false ? 'le-form-msg is-error' : 'le-form-msg is-info';
    const notesHtml = Array.isArray(cap.notes) && cap.notes.length > 0
      ? `<div style="margin-top:3px;opacity:0.88">${cap.notes.map((n) => esc(n)).join('<br>')}</div>`
      : '';
    const conflictHtml = cap.conflictReason
      ? `<div style="margin-top:3px;font-weight:600">${esc(cap.conflictReason)}</div>`
      : '';
    return `<div class="${cls}" id="ehCapHintBox" style="font-size:11px;line-height:1.45">
      <div><strong>${esc(cap.capabilityLabel || '')}</strong> · <code>${esc(cap.wireControlPreview || '')}</code></div>
      ${conflictHtml}${notesHtml}
    </div>`;
  }

  function describeThinkingPlainTip(level, cap) {
    if (cap?.isValid === false && cap.conflictReason) {
      return `<div class="le-think-tip is-error">${esc(cap.conflictReason)}</div>`;
    }
    if (cap && cap.supportsThinkingControl === false) {
      return `<div class="le-think-tip">${esc(cap.capabilityLabel || '该模型无需思考控制')} · 直接输出译文，速度最快</div>`;
    }
    const isToggle = cap?.effectiveCapabilityMode === 'Toggle';
    const text = (() => {
      switch (level) {
        case 'off': return '关闭思考 · 速度最快（对混合思考模型可提速 3–10 倍，日常划词首选）';
        case 'low': return isToggle ? '开启思考 · 适合专业术语与复杂长句' : '低档思考 · 轻度推敲，兼顾速度与准确度';
        case 'medium': return isToggle ? '开启思考 · 适合专业术语与复杂长句' : '中档思考 · 适合技术文档与复杂句式';
        case 'high': return isToggle ? '开启思考 · 适合专业术语与复杂长句' : '高档思考 · 深度推敲，耗时会明显增加';
        default: return '跟随服务端默认 · 不携带思考参数（注意：Gemini 2.5 / Qwen3 等模型默认会思考，选「极速(关)」更快）';
      }
    })();
    return `<div class="le-think-tip">${esc(text)}</div>`;
  }

  function buildThinkingPillsHtml(currentVal, cap) {
    const cur = String(currentVal || 'auto').trim().toLowerCase() || 'auto';
    if (cap && cap.supportsThinkingControl === false && cur === 'auto') {
      return `<div class="le-think-readonly">${esc(cap.capabilityLabel || '普通对话模型')} · 无需配置思考程度</div>`;
    }
    const isToggle = cap?.effectiveCapabilityMode === 'Toggle';
    const rawSupported = Array.isArray(cap?.supportedLevels) && cap.supportedLevels.length > 0
      ? cap.supportedLevels.map((x) => String(x || '').trim().toLowerCase())
      : ['auto'];
    const supportedSet = new Set(rawSupported);
    supportedSet.add('auto');

    const choices = isToggle
      ? [
          { val: 'off', label: '极速直译', title: '关闭思考，翻译速度最快（日常推荐）' },
          { val: 'high', label: '开启思考', title: '开启深度思考，适合专业术语与长难句' },
          { val: 'auto', label: '跟随默认', title: '不附加思考参数，遵循服务端默认' },
        ]
      : [
          { val: 'off', label: '极速(关)', title: '显式关闭思考，响应最快（日常推荐）' },
          { val: 'low', label: '轻度(低)', title: '低档思考，兼顾速度与准确度' },
          { val: 'medium', label: '均衡(中)', title: '中档思考，适合技术文档与复杂句式' },
          { val: 'high', label: '深度(高)', title: '高档思考，深度推敲，耗时增加' },
          { val: 'auto', label: '跟随默认', title: '遵循服务端默认设置' },
        ];

    const effectiveSelected = isToggle && (cur === 'low' || cur === 'medium') ? 'high' : cur;
    return `<div class="le-think-pills" role="radiogroup" aria-label="思考程度">
      ${choices.map((c) => {
        const supported = supportedSet.has(c.val);
        const active = effectiveSelected === c.val;
        const invalid = active && (!supported || cap?.isValid === false);
        const tip = !supported ? `${c.label}：当前模型不支持此档位` : c.title;
        return `<button class="le-think-pill ${active ? 'active' : ''} ${invalid ? 'is-invalid' : ''}" type="button" role="radio" aria-checked="${active ? 'true' : 'false'}" data-think-val="${esc(c.val)}" ${!supported && !active ? 'disabled' : ''} title="${esc(tip)}">${esc(c.label)}</button>`;
      }).join('')}
    </div>`;
  }

  function buildReasoningOptionsHtml(currentVal, cap) {
    const normalizedCurrent = String(currentVal || 'auto').trim().toLowerCase() || 'auto';
    const isToggle = cap?.effectiveCapabilityMode === 'Toggle';
    const levelLabel = (lvl) => {
      switch (lvl) {
        case 'auto': return '跟随服务（默认）';
        case 'off': return isToggle ? '关闭思考' : '关闭';
        case 'low': return isToggle ? '开启思考（低）' : '低';
        case 'medium': return isToggle ? '开启思考（中）' : '中';
        case 'high': return isToggle ? '开启思考' : '高';
        default: return lvl;
      }
    };

    const rawSupported = Array.isArray(cap?.supportedLevels) && cap.supportedLevels.length > 0
      ? cap.supportedLevels
      : ['auto'];
    let levels = [];
    for (const entry of rawSupported) {
      const norm = String(entry || '').trim().toLowerCase();
      if (norm && !levels.includes(norm)) levels.push(norm);
    }
    if (!levels.includes('auto')) levels.unshift('auto');
    if (isToggle) {
      const collapsed = levels.filter((lvl) => lvl === 'auto' || lvl === 'off' || lvl === 'high' || lvl === normalizedCurrent);
      if (collapsed.includes('off') || collapsed.includes('high')) {
        levels = collapsed;
      }
    }

    const currentSupported = levels.includes(normalizedCurrent);
    const opts = levels.map((lvl) => {
      const isSelected = lvl === normalizedCurrent;
      const markedInvalid = isSelected && cap?.isValid === false;
      const suffix = markedInvalid ? '（当前配置无效）' : '';
      return `<option value="${esc(lvl)}" ${isSelected ? 'selected' : ''} ${markedInvalid ? 'data-invalid-level="true"' : ''}>${esc(levelLabel(lvl) + suffix)}</option>`;
    });

    if (!currentSupported) {
      const suffix = cap ? '（当前设置不支持，请切换）' : '（待确认）';
      opts.push(`<option value="${esc(normalizedCurrent)}" selected data-invalid-level="${cap ? 'true' : 'pending'}">${esc(levelLabel(normalizedCurrent) + suffix)}</option>`);
    }

    return opts.join('');
  }

  function pickFastestSupportedThinking(cap) {
    if (!cap || cap.supportsThinkingControl === false) return 'auto';
    const supported = Array.isArray(cap.supportedLevels)
      ? cap.supportedLevels.map((x) => String(x || '').trim().toLowerCase())
      : [];
    if (supported.includes('off')) return 'off';
    if (supported.includes('low')) return 'low';
    return 'auto';
  }

  function applyAssessmentToDom(cap, viewKey) {
    const slot = $('#ehCapHintSlot');
    if (slot) {
      slot.innerHTML = buildCapabilityHintHtml(cap);
    }
    const sel = $('#ehReasoningSel');
    let nextVal = String(sel?.value || 'auto').trim().toLowerCase() || 'auto';
    const rawSupported = Array.isArray(cap?.supportedLevels) && cap.supportedLevels.length > 0
      ? cap.supportedLevels.map((x) => String(x || '').trim().toLowerCase())
      : ['auto'];
    const supportedSet = new Set(rawSupported);
    supportedSet.add('auto');

    // Auto-select fastest valid thinking level on new profiles (before manual choice)
    // or whenever switching models makes the previous thinking level unsupported.
    const isNewView = typeof viewKey === 'string' && viewKey.startsWith('new:');
    const shouldAutoFastest = (isNewView && !state.manualThinkingViews.has(viewKey)) ||
      !supportedSet.has(nextVal) ||
      cap?.isValid === false;
    if (shouldAutoFastest && cap) {
      const fastest = pickFastestSupportedThinking(cap);
      if (fastest !== nextVal) {
        nextVal = fastest;
        if (viewKey && state.profileDrafts[viewKey]) {
          state.profileDrafts[viewKey].reasoningLevel = nextVal;
        }
      }
    }

    if (sel) {
      sel.innerHTML = buildReasoningOptionsHtml(nextVal, cap);
      sel.value = nextVal;
      const selectedOpt = sel.selectedOptions?.[0];
      const invalid = Boolean(selectedOpt?.dataset?.invalidLevel === 'true' || (cap?.isValid === false && !supportedSet.has(nextVal)));
      sel.classList.toggle('is-invalid', invalid);
      sel.setAttribute('aria-invalid', invalid ? 'true' : 'false');
    }
    const pillsWrap = $('#ehThinkPillsWrap');
    if (pillsWrap) {
      pillsWrap.innerHTML = buildThinkingPillsHtml(nextVal, cap);
    }
    const tipWrap = $('#ehThinkTipSlot');
    if (tipWrap) {
      tipWrap.innerHTML = describeThinkingPlainTip(nextVal, cap);
    }
  }

  function renderProfileEditor(content, profile, preset) {
    const isNew = !profile;
    const viewKey = profile ? `profile:${profile.id}` : `new:${preset?.presetId || 'custom'}`;
    const savedDraft = state.profileDrafts[viewKey] || null;
    const brandKey = profile ? profile.brandKey : (preset?.brandKey || 'custom');
    const brandDefaults = FOOLPROOF_BRAND_DEFAULTS[brandKey] || null;
    const title = savedDraft ? savedDraft.name : (profile ? profile.name : (preset?.name || '新建引擎'));
    const baseUrl = savedDraft ? savedDraft.apiBaseUrl : (profile ? profile.apiBaseUrl : (preset?.apiBaseUrl || ''));
    const endpoint = savedDraft ? savedDraft.textEndpoint : (profile ? profile.textEndpoint : (preset?.textEndpoint || '/chat/completions'));
    const model = savedDraft
      ? savedDraft.textModel
      : (profile ? profile.textModel : (state.autoDiscoveredModelByView[viewKey] || preset?.defaultModel || brandDefaults?.model || ''));
    const visionModel = savedDraft ? savedDraft.visionModel : (profile ? (profile.visionModel || '') : '');
    const visionEndpoint = savedDraft ? savedDraft.visionEndpoint : (profile ? (profile.visionEndpoint || endpoint) : endpoint);
    const supportsVision = savedDraft ? Boolean(savedDraft.supportsVision) : Boolean(profile?.supportsVision);
    const reasoningLevel = savedDraft
      ? (savedDraft.reasoningLevel || 'auto')
      : (profile ? (profile.reasoningLevel || 'auto') : (brandDefaults?.reasoning || 'auto'));
    const capabilityMode = savedDraft ? (savedDraft.capabilityMode || 'FollowModel') : (profile?.capabilityMode || 'FollowModel');
    const compatibleModelId = savedDraft ? (savedDraft.compatibleModelId || '') : (profile?.compatibleModelId || '');
    const contextTokens = savedDraft ? (savedDraft.contextTokens || 0) : (profile?.contextTokens || 0);
    const outputTokens = savedDraft ? (savedDraft.outputTokens || 0) : (profile?.outputTokens || 0);
    const allowLan = savedDraft ? Boolean(savedDraft.allowLanEndpoints) : Boolean(profile?.allowLanEndpoints);
    const providerType = savedDraft ? savedDraft.providerType : (profile ? profile.providerType : (preset?.providerType || 'OpenAiCompatible'));
    const isEnabled = savedDraft ? Boolean(savedDraft.isEnabled) : (profile ? profile.isEnabled : true);
    const comparisonStandby = savedDraft && savedDraft.comparisonStandby != null
      ? Boolean(savedDraft.comparisonStandby)
      : Boolean(profile?.inComparison && !profile.comparisonAutoExpand);
    const typedApiKey = savedDraft ? (savedDraft.apiKey || '') : '';
    let clearKeyRequested = Boolean(savedDraft?.clearKey);
    const isLocal = profile ? profile.isLocal : Boolean(preset?.isLocal);
    const hasKey = Boolean(profile?.hasKey);
    const isTesting = state.testingKeys.has(viewKey);
    const isSaving = isViewSaving(viewKey);
    const viewError = state.formErrorsByView[viewKey] || null;
    const testFeedback = state.testFeedbackByKey[viewKey] || null;
    const activeAssessment = state.assessmentByView[viewKey] || profile?.capability || null;

    const renderCapabilityHintHtml = (cap) => buildCapabilityHintHtml(cap);

    const postAssessDraft = (overrideDraft) => {
      const reqId = nextRequestId('eng-assess');
      latestAssessRequestByView.set(viewKey, reqId);
      postToHost({
        action: 'engines:assessDraft',
        requestId: reqId,
        viewKey,
        id: profile ? profile.id : null,
        providerType: overrideDraft.providerType,
        textModel: overrideDraft.textModel,
        reasoningLevel: overrideDraft.reasoningLevel,
        contextTokens: overrideDraft.contextTokens || 0,
        outputTokens: overrideDraft.outputTokens || 0,
        capabilityMode: overrideDraft.capabilityMode || 'FollowModel',
        compatibleModelId: overrideDraft.compatibleModelId || '',
      });
    };

    let dotClass = 'dot-dim';
    let statusLabel = isNew ? '新建' : profile.statusText;
    if (isTesting) { dotClass = 'dot-pulse'; statusLabel = '测速中…'; }
    else if (testFeedback) { dotClass = testFeedback.ok ? '' : 'dot-danger'; statusLabel = testFeedback.text; }
    else if (profile) {
      dotClass = profile.statusTone === 'ok' ? '' : profile.statusTone === 'warn' ? 'dot-warn' : profile.statusTone === 'danger' ? 'dot-danger' : 'dot-dim';
      if (profile.lastTestOutcome === 'ok' && profile.lastTestLatencyMs != null) statusLabel = `${profile.lastTestLatencyMs}ms`;
    }

    const delArmed = profile && state.confirmDeleteProfileId === profile.id;
    const savedOriginSource = profile ? (profile.credentialOrigin || profile.apiBaseUrl) : '';
    const computeKeyPlaceholder = (isClear, urlVal) => {
      if (isClear) return '保存时清除密钥';
      const urlLocal = urlVal ? isLocalUrlDraft(urlVal) : isLocal;
      if (urlLocal) return '本地服务可留空';
      if (profile && hasKey) {
        return isSameOriginUrl(savedOriginSource, urlVal)
          ? '已保存密钥（留空不变）'
          : '接口地址已更换源，请重新输入新密钥';
      }
      return 'API Key';
    };
    const computeKeyHintText = (isClear, urlVal) => {
      if (!hasKey) return '';
      if (isClear) return '已标记清除。';
      const urlLocal = urlVal ? isLocalUrlDraft(urlVal) : isLocal;
      if (!isSameOriginUrl(savedOriginSource, urlVal)) {
        return urlLocal
          ? '目标已切为本地服务，不会复用原密钥。'
          : '目标地址已换源，测试或保存需填写新密钥。';
      }
      return '密钥已加密存储。';
    };
    const keyPlaceholder = computeKeyPlaceholder(clearKeyRequested, baseUrl);
    const keyHintText = computeKeyHintText(clearKeyRequested, baseUrl);
    const hasAdvancedValues = Boolean(savedDraft?.advancedOpen) || Boolean(visionModel) || allowLan || capabilityMode !== 'FollowModel' || contextTokens > 0 || outputTokens > 0;
    const isFetchingModels = state.fetchingModelsKeys.has(viewKey);
    const fetchedModels = state.fetchedModelsByView[viewKey] || null;
    const curatedModels = SUGGESTED_MODELS_BY_BRAND[brandKey] || [];
    const fetchedList = Array.isArray(fetchedModels) ? fetchedModels : [];
    const isModelDropdownOpen = state.modelDropdownOpenView === viewKey;
    const keyRevealed = Boolean(state.keyRevealedByView[viewKey]);

    const currentHost = extractHostLabel(baseUrl);
    const isOfficialPresetUrl = Boolean(brandDefaults?.officialHost && currentHost && currentHost.toLowerCase() === brandDefaults.officialHost.toLowerCase());
    const hideConnectionBoilerplate = !isLocal && brandKey !== 'custom' && brandKey !== 'litellm' && isOfficialPresetUrl;
    const detectedBrand = detectBrandFromApiKey(typedApiKey);
    const keyMismatchBrand = detectedBrand && detectedBrand.key !== brandKey ? detectedBrand : null;
    const quickGuideLine = isLocal
      ? '本机模型无需 API Key，点「拉取模型」自动识别已装模型，再点「测试并启用」即可使用。'
      : hideConnectionBoilerplate
        ? `已预填 ${title} 官方地址（${currentHost}）与推荐翻译模型，只需粘贴 API Key 即可一键启用。`
        : '填好服务地址、API Key 和模型后，点「测试并启用」一步完成测速与切换。';
    const resolvedUrlPreview = resolveEndpointPreview(baseUrl, endpoint, model);

    const connectionFieldsHtml = `
      <div class="form-grid">
        <div>
          <label class="field-label" for="ehNameInput">服务名称</label>
          <input class="input-compact" id="ehNameInput" type="text" value="${esc(title)}" placeholder="OpenAI / DeepSeek" />
        </div>
        <div>
          <label class="field-label" for="ehProviderTypeSel">接口协议</label>
          <select class="select-compact" id="ehProviderTypeSel" style="width:100%">
            <option value="OpenAiCompatible" ${providerType === 'OpenAiCompatible' ? 'selected' : ''}>OpenAI 兼容 (Chat)</option>
            <option value="OpenAiResponses" ${providerType === 'OpenAiResponses' ? 'selected' : ''}>OpenAI Responses</option>
            <option value="AnthropicMessages" ${providerType === 'AnthropicMessages' ? 'selected' : ''}>Anthropic Messages</option>
            <option value="GeminiGenerateContent" ${providerType === 'GeminiGenerateContent' ? 'selected' : ''}>Google Gemini</option>
          </select>
        </div>
      </div>
      <div>
        <label class="field-label" for="ehBaseUrlInput">服务地址（Base URL）</label>
        <input class="input-compact mono" id="ehBaseUrlInput" type="text" value="${esc(baseUrl)}" placeholder="https://api.openai.com/v1" />
        <div class="le-url-preview mono" id="ehUrlPreviewSlot">${resolvedUrlPreview ? `实际请求：${esc(resolvedUrlPreview)}` : ''}</div>
      </div>
    `;

    const buildModelDropdownItemsHtml = (filterQuery) => {
      const q = String(filterQuery || '').trim().toLowerCase();
      const tokens = q ? q.split(/\s+/).filter(Boolean) : [];
      const matches = (id) => {
        if (!tokens.length) return true;
        const low = String(id).toLowerCase();
        return tokens.every((t) => low.includes(t));
      };
      const matchedCurated = curatedModels.filter(matches);
      const curatedSet = new Set(curatedModels);
      const matchedFetched = fetchedList.filter((m) => !curatedSet.has(m) && matches(m));
      const parts = [];
      if (matchedCurated.length > 0) {
        parts.push(`<div class="le-mp-group">推荐翻译模型</div>`);
        matchedCurated.forEach((m, idx) => {
          const active = m === model;
          const tag = describeSuggestedModelTag(brandKey, m, curatedModels.indexOf(m));
          parts.push(`<button class="le-mp-item ${active ? 'active' : ''}" type="button" role="option" aria-selected="${active ? 'true' : 'false'}" data-mp-pick="${esc(m)}">
            <span class="le-mp-name mono">${esc(m)}</span>
            <span class="le-mp-right"><span class="le-mp-tag">${esc(tag)}</span>${active ? '<span class="le-mp-check">✓</span>' : ''}</span>
          </button>`);
        });
      }
      if (matchedFetched.length > 0) {
        parts.push(`<div class="le-mp-group">已从接口拉取（${matchedFetched.length}）</div>`);
        matchedFetched.slice(0, 120).forEach((m) => {
          const active = m === model;
          parts.push(`<button class="le-mp-item ${active ? 'active' : ''}" type="button" role="option" aria-selected="${active ? 'true' : 'false'}" data-mp-pick="${esc(m)}">
            <span class="le-mp-name mono">${esc(m)}</span>
            <span class="le-mp-right">${active ? '<span class="le-mp-check">✓</span>' : ''}</span>
          </button>`);
        });
        if (matchedFetched.length > 120) {
          parts.push(`<div class="le-mp-hint">仅展示前 120 项，请输入关键词缩小范围</div>`);
        }
      }
      if (!parts.length) {
        const trimmedQ = String(filterQuery || '').trim();
        if (trimmedQ) {
          parts.push(`<button class="le-mp-item" type="button" data-mp-pick="${esc(trimmedQ)}">
            <span class="le-mp-name">使用自定义模型：<strong class="mono">${esc(trimmedQ)}</strong></span>
          </button>`);
        } else {
          parts.push(`<div class="le-mp-hint">可直接输入模型 ID，或点击右侧「拉取模型」获取列表</div>`);
        }
      }
      return parts.join('');
    };

    const totalCatalogCount = new Set([...curatedModels, ...fetchedList]).size;
    const feedbackBannerHtml = (() => {
      if (viewError) {
        return renderCompactBannerHtml(false, summarizeEngineError(viewError, '操作失败'), viewError);
      }
      if (testFeedback) {
        if (testFeedback.ok) {
          return renderCompactBannerHtml(true, `连接成功 · ${testFeedback.text}`, '');
        }
        return renderCompactBannerHtml(false, summarizeEngineError(testFeedback.detail || testFeedback.text, '连接失败'), testFeedback.detail || testFeedback.text);
      }
      return '';
    })();

    content.innerHTML = `
      <div class="eh-detail-bar">
        <button class="btn btn-xs" id="ehDetailBackBtn" type="button">← ${isNew ? '返回添加' : '返回服务列表'}</button>
        <div class="row" style="min-width:0;flex:1">
          ${brandBadge(brandKey, title, true)}
          <span class="eh-detail-title">${esc(title)}</span>
        </div>
        <span class="stat-inline" id="ehConnStat"><span class="dot ${dotClass}"></span> ${esc(statusLabel)}</span>
      </div>
      <div class="set-card" style="padding:14px;display:flex;flex-direction:column;gap:12px">
        ${isNew ? `<div class="le-quick-banner">${esc(quickGuideLine)}</div>` : ''}
        ${feedbackBannerHtml}

        ${hideConnectionBoilerplate ? '' : connectionFieldsHtml}

        <div>
          <label class="field-label" for="ehKeyInput">${!isLocal ? `API Key ${isNew ? '<span class="le-req-tag">必填</span>' : ''}` : 'API Key（本机默认留空）'}</label>
          <div class="row">
            <div class="le-key-wrap">
              <input class="input-compact le-key-input" id="ehKeyInput" type="${keyRevealed ? 'text' : 'password'}" value="${esc(typedApiKey)}" autocomplete="off" placeholder="${esc(keyPlaceholder)}" />
              <button class="le-key-eye" id="ehKeyRevealBtn" type="button" title="${keyRevealed ? '隐藏密钥' : '显示密钥'}" aria-label="${keyRevealed ? '隐藏密钥' : '显示密钥'}">${keyRevealed ? '隐藏' : '显示'}</button>
            </div>
            <button class="btn" id="ehTestBtn" type="button" ${isTesting ? 'disabled' : ''}>${isTesting ? '测试中…' : '测速'}</button>
          </div>
          ${!isLocal ? `<div id="ehKeyBrandHintSlot">${keyMismatchBrand ? `<div class="le-key-detect">检测到 <strong>${esc(keyMismatchBrand.label)}</strong> 密钥 <button class="btn btn-xs" type="button" id="ehSwitchDetectedBrandBtn" data-switch-brand="${esc(keyMismatchBrand.key)}">一键切换到 ${esc(keyMismatchBrand.label)}</button></div>` : ''}</div>` : ''}
          ${!isLocal && hasKey ? `<div class="le-field-hint"><span id="ehKeyHintText">${esc(keyHintText)}</span><button type="button" class="le-footer-link" id="ehClearKeyBtn">清除密钥</button></div>` : ''}
        </div>

        <div class="le-model-section">
          <div class="row-between">
            <label class="field-label" for="ehModelInput" style="margin-bottom:0">翻译模型</label>
            ${fetchedList.length > 0 ? `<span class="dim" style="font-size:11px">已拉取 ${fetchedList.length} 个模型</span>` : ''}
          </div>
          <div class="le-model-combo" id="ehModelCombo">
            <div class="row">
              <div class="le-combo-input-wrap">
                <input class="input-compact mono le-combo-input" id="ehModelInput" type="text" autocomplete="off" value="${esc(model)}" placeholder="选择或输入模型 ID" />
                <button class="le-combo-caret ${isModelDropdownOpen ? 'is-open' : ''}" id="ehModelDropBtn" type="button" aria-label="展开模型列表" aria-expanded="${isModelDropdownOpen ? 'true' : 'false'}" title="选择模型">▾</button>
              </div>
              <button class="btn" id="ehFetchModelsBtn" type="button" ${isFetchingModels ? 'disabled' : ''} title="从服务地址拉取可用模型">${isFetchingModels ? '拉取中…' : '拉取模型'}</button>
            </div>
            <div class="le-mp-popover" id="ehModelDropdown" role="listbox" ${isModelDropdownOpen ? '' : 'hidden'}>
              ${totalCatalogCount > 5 ? `
                <div class="le-mp-search-wrap">
                  <input class="input-compact le-mp-search" id="ehModelSearchInp" type="text" autocomplete="off" value="${esc(state.modelDropdownFilter)}" placeholder="搜索模型（共 ${totalCatalogCount} 个）…" />
                </div>
              ` : ''}
              <div class="le-mp-list" id="ehModelDropdownList">
                ${buildModelDropdownItemsHtml(state.modelDropdownFilter)}
              </div>
            </div>
          </div>
          ${curatedModels.length > 0 ? `
            <div class="le-model-chips" id="ehModelChips">
              ${curatedModels.slice(0, 3).map((m) => `<button class="le-model-chip ${m === model ? 'active' : ''}" type="button" data-pick-model="${esc(m)}">${esc(m)}</button>`).join('')}
            </div>
          ` : ''}
        </div>

        <div class="le-think-section">
          <div class="row-between">
            <label class="field-label" for="ehReasoningSel" style="margin-bottom:0">思考程度（日常翻译推荐极速直译）</label>
            <select class="select-compact" id="ehReasoningSel" hidden aria-hidden="true">
              ${buildReasoningOptionsHtml(reasoningLevel, activeAssessment)}
            </select>
          </div>
          <div id="ehThinkPillsWrap">${buildThinkingPillsHtml(reasoningLevel, activeAssessment)}</div>
          <div id="ehThinkTipSlot">${describeThinkingPlainTip(reasoningLevel, activeAssessment)}</div>
        </div>

        <div class="le-toggle-row">
          <label class="le-check-label">
            <input type="checkbox" id="ehEnabledChk" ${isEnabled ? 'checked' : ''} />
            <span>启用</span>
          </label>
          <label class="le-check-label">
            <input type="checkbox" id="ehSupportsVisionChk" ${supportsVision ? 'checked' : ''} />
            <span>允许视觉直译</span>
          </label>
          ${profile?.inComparison ? `
            <label class="le-check-label" title="不自动翻译，点 ▶ 才调用，省额度">
              <input type="checkbox" id="ehStandbyChk" ${comparisonStandby ? 'checked' : ''} />
              <span>对比时手动触发</span>
            </label>
          ` : ''}
        </div>

        <details class="le-advanced" id="ehAdvancedDetails" ${hasAdvancedValues ? 'open' : ''}>
          <summary>${hideConnectionBoilerplate ? `接口地址与高级参数（${esc(currentHost)}）` : '高级参数（路径 / Token 限制 / 协议覆写）'}</summary>
          <div class="le-advanced-body">
            ${hideConnectionBoilerplate ? connectionFieldsHtml : ''}
            <div class="form-grid">
              <div>
                <label class="field-label" for="ehTextEndpointInput">文本接口路径</label>
                <input class="input-compact mono" id="ehTextEndpointInput" type="text" value="${esc(endpoint)}" />
              </div>
              <div>
                <label class="field-label" for="ehCapabilityModeSel">思考协议覆写</label>
                <select class="select-compact" id="ehCapabilityModeSel" style="width:100%">
                  <option value="FollowModel" ${capabilityMode === 'FollowModel' ? 'selected' : ''}>自动识别（推荐）</option>
                  <option value="None" ${capabilityMode === 'None' ? 'selected' : ''}>不发送思考参数</option>
                  <option value="Effort" ${capabilityMode === 'Effort' ? 'selected' : ''}>OpenAI Effort (low/med/high)</option>
                  <option value="EffortWithNone" ${capabilityMode === 'EffortWithNone' ? 'selected' : ''}>OpenAI Effort (含 none 关闭)</option>
                  <option value="Toggle" ${capabilityMode === 'Toggle' ? 'selected' : ''}>思考开关 (enabled/disabled)</option>
                  <option value="ManualBudget" ${capabilityMode === 'ManualBudget' ? 'selected' : ''}>手动 Token 预算</option>
                  <option value="AdaptiveEffort" ${capabilityMode === 'AdaptiveEffort' ? 'selected' : ''}>Claude 自适应 (adaptive)</option>
                  <option value="ThinkingLevel" ${capabilityMode === 'ThinkingLevel' ? 'selected' : ''}>Gemini thinkingLevel</option>
                </select>
              </div>
            </div>
            <div class="form-grid">
              <div>
                <label class="field-label" for="ehVisionModelInput">独立视觉模型（可选）</label>
                <input class="input-compact mono" id="ehVisionModelInput" type="text" value="${esc(visionModel)}" placeholder="留空则使用主模型" />
              </div>
              <div>
                <label class="field-label" for="ehVisionEndpointInput">视觉接口路径</label>
                <input class="input-compact mono" id="ehVisionEndpointInput" type="text" value="${esc(visionEndpoint)}" />
              </div>
            </div>
            <div class="form-grid">
              <div>
                <label class="field-label" for="ehCtxTokensInput">上下文上限（0 = 自动）</label>
                <input class="input-compact mono" id="ehCtxTokensInput" type="number" min="0" step="1024" value="${contextTokens}" />
              </div>
              <div>
                <label class="field-label" for="ehOutTokensInput">输出上限（0 = 自动）</label>
                <input class="input-compact mono" id="ehOutTokensInput" type="number" min="0" step="256" value="${outputTokens}" />
              </div>
            </div>
            <div class="le-toggle-row">
              <label class="le-check-label"><input type="checkbox" id="ehAllowLanChk" ${allowLan ? 'checked' : ''} /><span>允许访问局域网地址</span></label>
            </div>
            <div id="ehCapHintSlot">${renderCapabilityHintHtml(activeAssessment)}</div>
          </div>
        </details>

        <div class="row-between" style="padding-top:6px;border-top:1px solid var(--border)">
          ${isNew
            ? `<button class="btn" id="ehBackGalleryBtn" type="button">返回</button>`
            : `<button class="btn btn-danger" id="ehDelBtn" type="button" ${isSaving ? 'disabled' : ''}>${delArmed ? '确认删除？' : '删除'}</button>`}
          <div class="row">
            <button class="btn" id="ehSaveBtn" type="button" ${isSaving ? 'disabled' : ''}>${isSaving ? '保存中…' : '仅保存'}</button>
            ${isNew
              ? `<button class="btn btn-primary" title="自动测速验证，通过后保存并设为默认引擎" id="ehQuickEnableBtn" type="button" ${isTesting || isSaving ? 'disabled' : ''}>${isTesting ? '验证连接中…' : isSaving ? '启用中…' : '测试并启用'}</button>`
              : `<button class="btn btn-primary" title="保存配置并设为默认翻译引擎" id="ehSavePrimaryBtn" type="button" ${isSaving ? 'disabled' : ''}>${isSaving ? '保存中…' : '保存并设为默认'}</button>`}
          </div>
        </div>
      </div>
    `;

    const readFormDraft = () => {
      const ctxVal = Number.parseInt($('#ehCtxTokensInput', content)?.value || '0', 10);
      const outVal = Number.parseInt($('#ehOutTokensInput', content)?.value || '0', 10);
      return {
        id: profile ? profile.id : null,
        name: ($('#ehNameInput', content)?.value || '').trim(),
        providerType: $('#ehProviderTypeSel', content)?.value || providerType,
        apiBaseUrl: ($('#ehBaseUrlInput', content)?.value || '').trim(),
        textEndpoint: ($('#ehTextEndpointInput', content)?.value || '').trim() || endpoint,
        textModel: ($('#ehModelInput', content)?.value || '').trim(),
        visionModel: ($('#ehVisionModelInput', content)?.value || '').trim(),
        visionEndpoint: ($('#ehVisionEndpointInput', content)?.value || '').trim(),
        supportsVision: $('#ehSupportsVisionChk', content)?.checked ?? false,
        reasoningLevel: $('#ehReasoningSel', content)?.value || 'auto',
        capabilityMode: $('#ehCapabilityModeSel', content)?.value || 'FollowModel',
        compatibleModelId: compatibleModelId || '',
        contextTokens: Number.isFinite(ctxVal) && ctxVal >= 0 ? ctxVal : 0,
        outputTokens: Number.isFinite(outVal) && outVal >= 0 ? outVal : 0,
        allowLanEndpoints: $('#ehAllowLanChk', content)?.checked ?? false,
        apiKey: ($('#ehKeyInput', content)?.value || '').trim(),
        clearKey: clearKeyRequested,
        isEnabled: $('#ehEnabledChk', content)?.checked ?? true,
        comparisonStandby: $('#ehStandbyChk', content) ? $('#ehStandbyChk', content).checked : null,
        advancedOpen: Boolean($('#ehAdvancedDetails', content)?.open),
      };
    };

    const persistProfileDraft = () => { state.profileDrafts[viewKey] = readFormDraft(); };
    const syncKeyOriginHint = () => {
      const keyInp = $('#ehKeyInput', content);
      const urlVal = $('#ehBaseUrlInput', content)?.value || '';
      if (keyInp) keyInp.placeholder = computeKeyPlaceholder(clearKeyRequested, urlVal);
      const hintEl = $('#ehKeyHintText', content);
      if (hintEl) hintEl.textContent = computeKeyHintText(clearKeyRequested, urlVal);
    };
    const assessInputs = new Set(['ehModelInput', 'ehProviderTypeSel', 'ehReasoningSel', 'ehCapabilityModeSel', 'ehCtxTokensInput', 'ehOutTokensInput']);
    $$('input, select', content).forEach((f) => {
      const onUpdate = () => {
        if (f.id === 'ehKeyInput' && (f.value || '').trim()) {
          clearKeyRequested = false;
          syncKeyOriginHint();
        } else if (f.id === 'ehBaseUrlInput') {
          syncKeyOriginHint();
        } else if (f.id === 'ehModelInput') {
          const curM = (f.value || '').trim();
          $$('[data-pick-model]', content).forEach((chip) => {
            chip.classList.toggle('active', chip.dataset.pickModel === curM);
          });
        }
        const d = readFormDraft();
        state.profileDrafts[viewKey] = d;
        if (assessInputs.has(f.id)) postAssessDraft(d);
      };
      f.addEventListener('input', onUpdate);
      f.addEventListener('change', onUpdate);
    });
    $('#ehThinkPillsWrap', content)?.addEventListener('click', (e) => {
      const pill = e.target?.closest?.('[data-think-val]');
      if (!pill || pill.disabled) return;
      state.manualThinkingViews.add(viewKey);
      const val = pill.dataset.thinkVal || 'auto';
      const sel = $('#ehReasoningSel', content);
      if (sel) {
        if (!Array.from(sel.options).some((o) => o.value === val)) {
          const opt = document.createElement('option');
          opt.value = val;
          opt.textContent = val;
          sel.appendChild(opt);
        }
        sel.value = val;
      }
      const d = readFormDraft();
      state.profileDrafts[viewKey] = d;
      const cap = state.assessmentByView[viewKey] || activeAssessment;
      const wrap = $('#ehThinkPillsWrap', content);
      if (wrap) wrap.innerHTML = buildThinkingPillsHtml(val, cap);
      const tipWrap = $('#ehThinkTipSlot', content);
      if (tipWrap) tipWrap.innerHTML = describeThinkingPlainTip(val, cap);
      postAssessDraft(d);
    });
    const setModelDropdownOpen = (open) => {
      state.modelDropdownOpenView = open ? viewKey : null;
      if (!open) state.modelDropdownFilter = '';
      const dd = $('#ehModelDropdown', content);
      const caret = $('#ehModelDropBtn', content);
      if (dd) dd.hidden = !open;
      if (caret) {
        caret.classList.toggle('is-open', open);
        caret.setAttribute('aria-expanded', open ? 'true' : 'false');
      }
      if (open) {
        const listEl = $('#ehModelDropdownList', content);
        if (listEl) listEl.innerHTML = buildModelDropdownItemsHtml(state.modelDropdownFilter);
        const searchInp = $('#ehModelSearchInp', content);
        if (searchInp) {
          searchInp.value = state.modelDropdownFilter;
          setTimeout(() => searchInp.focus({ preventScroll: true }), 0);
        }
      }
    };

    const pickModelValue = (picked) => {
      const inp = $('#ehModelInput', content);
      if (inp) {
        inp.value = picked;
        inp.dispatchEvent(new Event('input', { bubbles: true }));
      }
      $$('[data-pick-model]', content).forEach((c) => c.classList.toggle('active', c.dataset.pickModel === picked));
      setModelDropdownOpen(false);
    };

    $('#ehModelDropBtn', content)?.addEventListener('click', (e) => {
      e.stopPropagation();
      setModelDropdownOpen(state.modelDropdownOpenView !== viewKey);
    });

    $('#ehModelInput', content)?.addEventListener('keydown', (e) => {
      if (e.key === 'ArrowDown' && state.modelDropdownOpenView !== viewKey) {
        e.preventDefault();
        setModelDropdownOpen(true);
      } else if (e.key === 'Escape' && state.modelDropdownOpenView === viewKey) {
        e.preventDefault();
        setModelDropdownOpen(false);
      }
    });

    $('#ehModelSearchInp', content)?.addEventListener('input', (e) => {
      state.modelDropdownFilter = e.target.value || '';
      const listEl = $('#ehModelDropdownList', content);
      if (listEl) listEl.innerHTML = buildModelDropdownItemsHtml(state.modelDropdownFilter);
    });

    $('#ehModelSearchInp', content)?.addEventListener('keydown', (e) => {
      if (e.key === 'Escape') {
        e.preventDefault();
        setModelDropdownOpen(false);
        $('#ehModelInput', content)?.focus();
      } else if (e.key === 'Enter') {
        e.preventDefault();
        const firstItem = $('#ehModelDropdownList [data-mp-pick]', content);
        if (firstItem) pickModelValue(firstItem.dataset.mpPick || '');
      }
    });

    $('#ehModelDropdownList', content)?.addEventListener('click', (e) => {
      const item = e.target?.closest?.('[data-mp-pick]');
      if (!item) return;
      pickModelValue(item.dataset.mpPick || '');
    });

    $('#ehModelChips', content)?.addEventListener('click', (e) => {
      const chip = e.target?.closest?.('[data-pick-model]');
      if (!chip) return;
      pickModelValue(chip.dataset.pickModel || '');
    });

    const updateUrlPreview = () => {
      const slot = $('#ehUrlPreviewSlot', content);
      if (!slot) return;
      const preview = resolveEndpointPreview(
        $('#ehBaseUrlInput', content)?.value || '',
        $('#ehTextEndpointInput', content)?.value || endpoint,
        $('#ehModelInput', content)?.value || '');
      slot.textContent = preview ? `实际请求：${preview}` : '';
    };
    $('#ehBaseUrlInput', content)?.addEventListener('input', updateUrlPreview);
    $('#ehTextEndpointInput', content)?.addEventListener('input', updateUrlPreview);
    $('#ehModelInput', content)?.addEventListener('input', updateUrlPreview);

    $('#ehKeyRevealBtn', content)?.addEventListener('click', () => {
      const next = !state.keyRevealedByView[viewKey];
      state.keyRevealedByView[viewKey] = next;
      const inp = $('#ehKeyInput', content);
      const btn = $('#ehKeyRevealBtn', content);
      if (inp) inp.type = next ? 'text' : 'password';
      if (btn) {
        btn.textContent = next ? '隐藏' : '显示';
        btn.title = next ? '隐藏密钥' : '显示密钥';
      }
    });

    $('#ehFetchModelsBtn', content)?.addEventListener('click', () => {
      if (state.fetchingModelsKeys.has(viewKey)) return;
      const draft = readFormDraft();
      state.profileDrafts[viewKey] = draft;
      if (!draft.apiBaseUrl) {
        state.formErrorsByView[viewKey] = '请先填写服务地址（Base URL）';
        renderEngines();
        return;
      }
      state.fetchingModelsKeys.add(viewKey);
      delete state.formErrorsByView[viewKey];
      renderEngines();
      const reqId = nextRequestId('eng-models');
      if (!postToHost({
        action: 'engines:fetchModels',
        requestId: reqId,
        viewKey,
        id: draft.id,
        providerType: draft.providerType,
        apiBaseUrl: draft.apiBaseUrl,
        apiKey: draft.apiKey,
        clearKey: draft.clearKey,
        allowLanEndpoints: draft.allowLanEndpoints,
      })) {
        state.fetchingModelsKeys.delete(viewKey);
        renderEngines();
      }
    });
    postAssessDraft(readFormDraft());
    $('#ehAdvancedDetails', content)?.addEventListener('toggle', persistProfileDraft);

    $('#ehProviderTypeSel', content)?.addEventListener('change', (e) => {
      const nextDefault = PROVIDER_DEFAULT_ENDPOINTS[e.target.value];
      const textEp = $('#ehTextEndpointInput', content);
      const visEp = $('#ehVisionEndpointInput', content);
      if (nextDefault && textEp) {
        const prevText = textEp.value.trim();
        if (!prevText || KNOWN_DEFAULT_ENDPOINTS.has(prevText)) {
          textEp.value = nextDefault;
          if (visEp && (!visEp.value.trim() || visEp.value.trim() === prevText || KNOWN_DEFAULT_ENDPOINTS.has(visEp.value.trim()))) {
            visEp.value = nextDefault;
          }
        }
      }
      persistProfileDraft();
    });

    $('#ehClearKeyBtn', content)?.addEventListener('click', () => {
      clearKeyRequested = true;
      const keyInp = $('#ehKeyInput', content);
      if (keyInp) keyInp.value = '';
      syncKeyOriginHint();
      persistProfileDraft();
    });

    $('#ehDetailBackBtn', content)?.addEventListener('click', () => {
      if (isNew) {
        delete state.profileDrafts[viewKey];
        delete state.assessmentByView[viewKey];
        latestAssessRequestByView.delete(viewKey);
        delete state.formErrorsByView[viewKey];
        state.ehView = 'gallery';
        state.draftPreset = null;
      } else {
        state.ehView = 'active';
        state.confirmDeleteProfileId = null;
      }
      renderEngines();
    });

    $('#ehBackGalleryBtn', content)?.addEventListener('click', () => {
      delete state.profileDrafts[viewKey];
      delete state.assessmentByView[viewKey];
      latestAssessRequestByView.delete(viewKey);
      delete state.formErrorsByView[viewKey];
      state.ehView = 'gallery';
      state.draftPreset = null;
      renderEngines();
    });

    const visionInp = $('#ehVisionModelInput', content);
    const supportsVisionChk = $('#ehSupportsVisionChk', content);
    visionInp?.addEventListener('input', () => {
      if (supportsVisionChk && visionInp.value.trim()) supportsVisionChk.checked = true;
      persistProfileDraft();
    });

    const triggerProfileTest = (autoEnableOnSuccess) => {
      if (state.testingKeys.has(viewKey) || isViewSaving(viewKey)) return;
      const draft = readFormDraft();
      state.profileDrafts[viewKey] = draft;
      if (!draft.name) { state.formErrorsByView[viewKey] = '请填写名称'; renderEngines(); return; }
      if (!draft.apiBaseUrl) { state.formErrorsByView[viewKey] = '请填写 Base URL'; renderEngines(); return; }
      const reqId = nextRequestId('eng-test');
      pendingTestRequests.set(reqId, viewKey);
      pendingTestStateRequests.set(reqId, viewKey);
      if (autoEnableOnSuccess) {
        pendingQuickEnableByTestReq.set(reqId, { viewKey, draft: { ...draft, isEnabled: true } });
      }
      state.testingKeys.add(viewKey);
      state.testingKey = viewKey;
      delete state.formErrorsByView[viewKey];
      renderEngines();
      if (!postToHost({
        action: 'engines:testProfile',
        requestId: reqId,
        id: draft.id,
        name: draft.name,
        providerType: draft.providerType,
        apiBaseUrl: draft.apiBaseUrl,
        textEndpoint: draft.textEndpoint,
        textModel: draft.textModel,
        apiKey: draft.apiKey,
        clearKey: draft.clearKey,
        allowLanEndpoints: draft.allowLanEndpoints,
        reasoningLevel: draft.reasoningLevel,
        contextTokens: draft.contextTokens,
        outputTokens: draft.outputTokens,
        capabilityMode: draft.capabilityMode,
        compatibleModelId: draft.compatibleModelId,
      })) {
        pendingTestRequests.delete(reqId);
        pendingTestStateRequests.delete(reqId);
        pendingQuickEnableByTestReq.delete(reqId);
        state.testingKeys.delete(viewKey);
        renderEngines();
      }
    };

    $('#ehTestBtn', content)?.addEventListener('click', () => triggerProfileTest(false));
    $('#ehQuickEnableBtn', content)?.addEventListener('click', () => triggerProfileTest(true));

    // Smart API key prefix recognition: suggest switching to the detected provider in 1 click.
    const updateKeyBrandHint = () => {
      const slot = $('#ehKeyBrandHintSlot', content);
      if (!slot) return;
      const detected = detectBrandFromApiKey($('#ehKeyInput', content)?.value || '');
      if (detected && detected.key !== brandKey) {
        slot.innerHTML = `<div class="le-key-detect">检测到 <strong>${esc(detected.label)}</strong> 密钥 <button class="btn btn-xs" type="button" id="ehSwitchDetectedBrandBtn" data-switch-brand="${esc(detected.key)}">一键切换到 ${esc(detected.label)}</button></div>`;
        $('#ehSwitchDetectedBrandBtn', slot)?.addEventListener('click', () => {
          const tpl = state.templates.find((t) => t.presetId === detected.key || t.brandKey === detected.key);
          if (!tpl) return;
          const rawKey = ($('#ehKeyInput', content)?.value || '').trim();
          const nextKey = `new:${tpl.presetId}`;
          const nextDefaults = FOOLPROOF_BRAND_DEFAULTS[detected.key] || null;
          state.profileDrafts[nextKey] = {
            id: null,
            name: tpl.name,
            providerType: tpl.providerType || 'OpenAiCompatible',
            apiBaseUrl: tpl.apiBaseUrl || '',
            textEndpoint: tpl.textEndpoint || '/chat/completions',
            textModel: tpl.defaultModel || nextDefaults?.model || '',
            visionModel: '',
            visionEndpoint: tpl.textEndpoint || '/chat/completions',
            supportsVision: false,
            apiKey: rawKey,
            clearKey: false,
            allowLanEndpoints: false,
            reasoningLevel: nextDefaults?.reasoning || 'auto',
            capabilityMode: 'FollowModel',
            compatibleModelId: '',
            contextTokens: 0,
            outputTokens: 0,
            isEnabled: true,
            comparisonStandby: false,
            advancedOpen: false,
          };
          state.draftPreset = tpl;
          state.ehView = nextKey;
          showToast(`已切换至 ${tpl.name} 并保留密钥`);
          renderEngines();
        });
      } else {
        slot.innerHTML = '';
      }
    };
    $('#ehKeyInput', content)?.addEventListener('input', updateKeyBrandHint);
    if (keyMismatchBrand) updateKeyBrandHint();

    // Local runtime (Ollama / LM Studio): automatically discover installed models once on first open.
    if (isNew && brandDefaults?.localAutoFetch && !autoFetchedLocalViews.has(viewKey) && !state.fetchingModelsKeys.has(viewKey) && baseUrl) {
      autoFetchedLocalViews.add(viewKey);
      const reqId = nextRequestId('eng-models-auto');
      state.fetchingModelsKeys.add(viewKey);
      postToHost({
        action: 'engines:fetchModels',
        requestId: reqId,
        viewKey,
        id: null,
        providerType,
        apiBaseUrl: baseUrl,
        apiKey: '',
        clearKey: false,
        allowLanEndpoints: false,
      });
    }

    const submitSave = (makePrimary) => {
      if (isViewSaving(viewKey)) return;
      const draft = readFormDraft();
      state.profileDrafts[viewKey] = draft;
      if (!draft.name) { state.formErrorsByView[viewKey] = '请填写名称'; renderEngines(); return; }
      if (!draft.apiBaseUrl) { state.formErrorsByView[viewKey] = '请填写 Base URL'; renderEngines(); return; }
      const reqId = nextRequestId('eng-save');
      pendingEngineSaves.set(reqId, { viewKey, type: 'profile' });
      state.saving = true;
      delete state.formErrorsByView[viewKey];
      renderEngines();
      if (!postToHost({ action: 'engines:saveProfile', requestId: reqId, ...draft, makePrimary })) {
        pendingEngineSaves.delete(reqId);
        state.saving = pendingEngineSaves.size > 0;
        renderEngines();
      }
    };

    const syncPrimaryAvailability = () => {
      const button = $('#ehSavePrimaryBtn', content);
      if (button) button.disabled = isViewSaving(viewKey) || !$('#ehEnabledChk', content)?.checked;
    };
    $('#ehEnabledChk', content)?.addEventListener('change', syncPrimaryAvailability);
    syncPrimaryAvailability();

    $('#ehSaveBtn', content)?.addEventListener('click', () => submitSave(false));
    $('#ehSavePrimaryBtn', content)?.addEventListener('click', () => submitSave(true));
    $('#ehDelBtn', content)?.addEventListener('click', () => {
      if (!profile || isViewSaving(viewKey)) return;
      if (state.confirmDeleteProfileId !== profile.id) {
        state.profileDrafts[viewKey] = readFormDraft();
        state.confirmDeleteProfileId = profile.id;
        renderEngines();
        return;
      }
      state.confirmDeleteProfileId = null;
      const reqId = nextRequestId('eng-del');
      pendingEngineSaves.set(reqId, { viewKey, type: 'delete', profileId: profile.id });
      state.saving = true;
      renderEngines();
      if (!postToHost({ action: 'engines:deleteProfile', requestId: reqId, id: profile.id })) {
        pendingEngineSaves.delete(reqId);
        state.saving = pendingEngineSaves.size > 0;
        renderEngines();
      }
    });
  }

  function renderCustomApiEditor(content, custom, preset) {
    const isNew = !custom;
    const viewKey = custom ? `custom:${custom.id}` : `new-custom:${preset?.presetId || 'custom-api'}`;
    const savedDraft = state.customDrafts[viewKey] || null;
    const brandKey = custom ? (custom.brandKey || 'custom') : (preset?.brandKey || 'custom');
    const title = savedDraft ? savedDraft.name : (custom ? custom.name : (preset?.name || '自定义翻译 API'));
    const endpoint = savedDraft ? savedDraft.endpoint : (custom ? custom.endpoint : (preset?.endpoint || ''));
    const requestTemplate = savedDraft ? savedDraft.requestTemplate : (custom ? custom.requestTemplate : (preset?.requestTemplate || ''));
    const responsePointer = savedDraft ? savedDraft.responsePointer : (custom ? custom.responsePointer : (preset?.responsePointer || '/translatedText'));
    const apiKeyHeader = savedDraft ? savedDraft.apiKeyHeader : (custom ? custom.apiKeyHeader : (preset?.apiKeyHeader || 'Authorization'));
    const apiKeyPrefix = savedDraft ? savedDraft.apiKeyPrefix : (custom ? custom.apiKeyPrefix : (preset?.apiKeyPrefix || 'Bearer '));
    const isEnabled = savedDraft ? Boolean(savedDraft.isEnabled) : (custom ? custom.isEnabled : true);
    const typedApiKey = savedDraft ? (savedDraft.apiKey || '') : '';
    let clearKeyRequested = Boolean(savedDraft?.clearKey);
    const detailsOpen = savedDraft ? Boolean(savedDraft.detailsOpen) : (isNew || !preset);
    const hasKey = Boolean(custom?.hasKey);
    const isTesting = state.testingKeys.has(viewKey);
    const isSaving = isViewSaving(viewKey);
    const viewError = state.formErrorsByView[viewKey] || null;
    const testFeedback = state.testFeedbackByKey[viewKey] || null;
    const delArmed = custom && state.confirmDeleteCustomId === custom.id;

    const dotClass = isTesting ? 'dot-pulse' : testFeedback ? (testFeedback.ok ? '' : 'dot-danger') : custom?.isEnabled ? '' : 'dot-dim';
    const statusText = isTesting ? '测速中…' : testFeedback ? testFeedback.text : custom ? (custom.isActive ? '默认' : '就绪') : '新建';

    content.innerHTML = `
      <div class="eh-detail-bar">
        <button class="btn btn-xs" id="ehDetailBackBtn" type="button">← ${isNew ? '返回添加' : '返回服务列表'}</button>
        <div class="row" style="min-width:0;flex:1">
          ${brandBadge(brandKey, title, true)}
          <span class="eh-detail-title">${esc(title)}</span>
        </div>
        <span class="stat-inline" id="ehCustomStat"><span class="dot ${dotClass}"></span> ${esc(statusText)}</span>
      </div>
      <div class="set-card" style="padding:12px;display:flex;flex-direction:column;gap:9px">
        ${viewError ? `<div class="le-form-msg is-error" role="alert">${esc(viewError)}</div>` : ''}

        <div class="le-preset-bar">
          ${state.customApiPresets.filter((p) => p.presetId !== 'custom-api').map((p) => `
            <button class="btn btn-xs" type="button" data-custom-preset="${esc(p.presetId)}">${esc(p.name)}</button>
          `).join('')}
        </div>

        <div class="form-grid">
          <div>
            <label class="field-label" for="ehCustomNameInput">名称</label>
            <input class="input-compact" id="ehCustomNameInput" type="text" value="${esc(title)}" />
          </div>
          <div>
            <label class="field-label" for="ehCustomPointerInput">JSON Pointer</label>
            <input class="input-compact mono" id="ehCustomPointerInput" type="text" value="${esc(responsePointer)}" />
          </div>
        </div>

        <div>
          <label class="field-label" for="ehCustomEndpointInput">Endpoint</label>
          <input class="input-compact mono" id="ehCustomEndpointInput" type="text" value="${esc(endpoint)}" placeholder="http://127.0.0.1:1188/translate" />
        </div>

        <div>
          <label class="field-label" for="ehCustomKeyInput">Token / Key</label>
          <div class="row">
            <input class="input-compact" id="ehCustomKeyInput" type="password" value="${esc(typedApiKey)}" autocomplete="off" placeholder="${clearKeyRequested ? '保存时清除' : hasKey ? '已保存（留空不变）' : '可选'}" />
            <button class="btn" id="ehCustomTestBtn" type="button" ${isTesting ? 'disabled' : ''}>${isTesting ? '测试中…' : '测试连接'}</button>
          </div>
          ${hasKey ? `<div class="le-field-hint"><button type="button" class="le-footer-link" id="ehCustomClearKeyBtn">清除密钥</button></div>` : ''}
        </div>

        <details class="le-advanced" id="ehCustomDetails" ${detailsOpen ? 'open' : ''}>
          <summary>请求模板与请求头</summary>
          <div class="le-advanced-body">
            <div class="form-grid">
              <div>
                <label class="field-label" for="ehCustomHeaderInput">Header</label>
                <input class="input-compact mono" id="ehCustomHeaderInput" type="text" value="${esc(apiKeyHeader)}" />
              </div>
              <div>
                <label class="field-label" for="ehCustomPrefixInput">Prefix</label>
                <input class="input-compact mono" id="ehCustomPrefixInput" type="text" value="${esc(apiKeyPrefix)}" />
              </div>
            </div>
            <div>
              <label class="field-label" for="ehCustomTemplateInput">JSON 模板</label>
              <textarea class="le-code-area" id="ehCustomTemplateInput">${esc(requestTemplate)}</textarea>
            </div>
          </div>
        </details>

        <label class="le-check-label" style="font-size:12px">
          <input type="checkbox" id="ehCustomEnabledChk" ${isEnabled ? 'checked' : ''} />
          <span>启用</span>
        </label>

        <div class="row-between" style="padding-top:6px;border-top:1px solid var(--border)">
          ${isNew
            ? `<button class="btn" id="ehCustomBackBtn" type="button">返回</button>`
            : `<button class="btn btn-danger" id="ehCustomDelBtn" type="button" ${isSaving ? 'disabled' : ''}>${delArmed ? '确认删除？' : '删除'}</button>`}
          <div class="row">
            <button class="btn btn-primary" id="ehCustomSaveBtn" type="button" ${isSaving ? 'disabled' : ''}>${isSaving ? '保存中…' : '保存配置'}</button>
            <button class="btn" title="保存配置并设为默认翻译引擎" id="ehCustomSavePrimaryBtn" type="button" ${isSaving ? 'disabled' : ''}>${isSaving ? '保存中…' : '保存并设为默认'}</button>
          </div>
        </div>
      </div>
    `;

    const readCustomDraft = () => ({
      id: custom ? custom.id : null,
      name: ($('#ehCustomNameInput', content)?.value || '').trim(),
      endpoint: ($('#ehCustomEndpointInput', content)?.value || '').trim(),
      requestTemplate: $('#ehCustomTemplateInput', content)?.value || '',
      responsePointer: ($('#ehCustomPointerInput', content)?.value || '').trim(),
      apiKeyHeader: ($('#ehCustomHeaderInput', content)?.value || '').trim(),
      apiKeyPrefix: $('#ehCustomPrefixInput', content)?.value ?? '',
      apiKey: ($('#ehCustomKeyInput', content)?.value || '').trim(),
      clearKey: clearKeyRequested,
      isEnabled: $('#ehCustomEnabledChk', content)?.checked ?? true,
      detailsOpen: Boolean($('#ehCustomDetails', content)?.open),
    });

    const persistCustomDraft = () => { state.customDrafts[viewKey] = readCustomDraft(); };
    $$('input, textarea', content).forEach((f) => {
      f.addEventListener('input', persistCustomDraft);
      f.addEventListener('change', persistCustomDraft);
    });
    $('#ehCustomDetails', content)?.addEventListener('toggle', persistCustomDraft);

    $('#ehCustomClearKeyBtn', content)?.addEventListener('click', () => {
      clearKeyRequested = true;
      const inp = $('#ehCustomKeyInput', content);
      if (inp) { inp.value = ''; inp.placeholder = '保存时清除'; }
      persistCustomDraft();
    });

    $$('[data-custom-preset]', content).forEach((btn) => {
      btn.addEventListener('click', () => {
        const chosen = findCustomPreset(btn.dataset.customPreset);
        if (!chosen) return;
        $('#ehCustomNameInput', content).value = chosen.name;
        $('#ehCustomEndpointInput', content).value = chosen.endpoint;
        $('#ehCustomPointerInput', content).value = chosen.responsePointer;
        $('#ehCustomHeaderInput', content).value = chosen.apiKeyHeader;
        $('#ehCustomPrefixInput', content).value = chosen.apiKeyPrefix;
        $('#ehCustomTemplateInput', content).value = chosen.requestTemplate;
        persistCustomDraft();
      });
    });

    $('#ehDetailBackBtn', content)?.addEventListener('click', () => {
      if (isNew) {
        delete state.customDrafts[viewKey];
        delete state.formErrorsByView[viewKey];
        state.ehView = 'gallery';
        state.draftCustomPreset = null;
      } else {
        state.ehView = 'active';
        state.confirmDeleteCustomId = null;
      }
      renderEngines();
    });

    $('#ehCustomBackBtn', content)?.addEventListener('click', () => {
      delete state.customDrafts[viewKey];
      delete state.formErrorsByView[viewKey];
      state.ehView = 'gallery';
      state.draftCustomPreset = null;
      renderEngines();
    });

    $('#ehCustomTestBtn', content)?.addEventListener('click', () => {
      if (state.testingKeys.has(viewKey)) return;
      const draft = readCustomDraft();
      state.customDrafts[viewKey] = draft;
      const reqId = nextRequestId('eng-cust-test');
      pendingTestRequests.set(reqId, viewKey);
      pendingTestStateRequests.set(reqId, viewKey);
      state.testingKeys.add(viewKey);
      state.testingKey = viewKey;
      delete state.formErrorsByView[viewKey];
      renderEngines();
      if (!postToHost({ action: 'engines:testCustomApi', requestId: reqId, ...draft })) {
        pendingTestRequests.delete(reqId);
        pendingTestStateRequests.delete(reqId);
        state.testingKeys.delete(viewKey);
        renderEngines();
      }
    });

    const submitCustomSave = (makePrimary) => {
      if (isViewSaving(viewKey)) return;
      const draft = readCustomDraft();
      state.customDrafts[viewKey] = draft;
      if (!draft.endpoint) { state.formErrorsByView[viewKey] = '请填写 Endpoint'; renderEngines(); return; }
      const reqId = nextRequestId('eng-cust-save');
      pendingEngineSaves.set(reqId, { viewKey, type: 'custom' });
      state.saving = true;
      delete state.formErrorsByView[viewKey];
      renderEngines();
      if (!postToHost({ action: 'engines:saveCustomApi', requestId: reqId, ...draft, makePrimary })) {
        pendingEngineSaves.delete(reqId);
        state.saving = pendingEngineSaves.size > 0;
        renderEngines();
      }
    };

    const syncCustomPrimaryAvailability = () => {
      const button = $('#ehCustomSavePrimaryBtn', content);
      if (button) button.disabled = isViewSaving(viewKey) || !$('#ehCustomEnabledChk', content)?.checked;
    };
    $('#ehCustomEnabledChk', content)?.addEventListener('change', syncCustomPrimaryAvailability);
    syncCustomPrimaryAvailability();

    $('#ehCustomSaveBtn', content)?.addEventListener('click', () => submitCustomSave(false));
    $('#ehCustomSavePrimaryBtn', content)?.addEventListener('click', () => submitCustomSave(true));
    $('#ehCustomDelBtn', content)?.addEventListener('click', () => {
      if (!custom || isViewSaving(viewKey)) return;
      if (state.confirmDeleteCustomId !== custom.id) {
        state.customDrafts[viewKey] = readCustomDraft();
        state.confirmDeleteCustomId = custom.id;
        renderEngines();
        return;
      }
      state.confirmDeleteCustomId = null;
      const reqId = nextRequestId('eng-cust-del');
      pendingEngineSaves.set(reqId, { viewKey, type: 'delete-custom', customId: custom.id });
      state.saving = true;
      renderEngines();
      if (!postToHost({ action: 'engines:deleteCustomApi', requestId: reqId, id: custom.id })) {
        pendingEngineSaves.delete(reqId);
        state.saving = pendingEngineSaves.size > 0;
        renderEngines();
      }
    });
  }

  function renderComparisonSelectedRows(selected) {
    if (!selected.length) {
      return '<div class="dim" style="font-size:12px">从下方添加至少 2 个引擎</div>';
    }
    return selected.map((item, idx) => `
      <div class="le-comp-row ${!item.autoExpand ? 'is-standby' : ''}" data-comp-row="${idx}">
        <div class="le-comp-meta">
          <button class="le-comp-grip" type="button" data-comp-grip="${idx}"
            aria-label="调整 ${esc(item.displayName)} 的顺序，当前第 ${idx + 1} 位"
            aria-pressed="false" aria-keyshortcuts="ArrowUp ArrowDown"
            title="拖动排序，或用方向键上下移动"
            ${selected.length < 2 ? 'disabled' : ''}>
            <svg width="10" height="14" viewBox="0 0 10 14" fill="currentColor" aria-hidden="true">
              <circle cx="3" cy="2.5" r="1.1"/><circle cx="7" cy="2.5" r="1.1"/>
              <circle cx="3" cy="7" r="1.1"/><circle cx="7" cy="7" r="1.1"/>
              <circle cx="3" cy="11.5" r="1.1"/><circle cx="7" cy="11.5" r="1.1"/>
            </svg>
          </button>
          ${brandBadge(item.brandKey, item.displayName, true)}
          <span class="le-comp-name">${esc(item.displayName)}</span>
          <span class="mono le-comp-detail">${esc(item.detail)}</span>
        </div>
        <div class="le-comp-actions">
          <div class="le-mode-seg" role="group" aria-label="${esc(item.displayName)} 触发方式" title="自动：每次翻译自动调用；手动：不自动调用，点 ▶ 才翻译省额度">
            <input type="checkbox" class="le-mode-chk" data-comp-standby="${idx}" ${!item.autoExpand ? 'checked' : ''} aria-label="切换 ${esc(item.displayName)} 为手动触发" />
            <button type="button" class="le-mode-opt is-auto" data-comp-mode="auto" data-comp-mode-idx="${idx}" tabindex="-1">自动</button>
            <button type="button" class="le-mode-opt is-manual" data-comp-mode="manual" data-comp-mode-idx="${idx}" tabindex="-1">手动</button>
          </div>
          <button class="icon-btn icon-btn-sm" type="button" data-comp-remove="${idx}" title="移出对比" aria-label="移出对比 ${esc(item.displayName)}"><svg width="13" height="13" viewBox="0 0 24 24"><use href="#ic-close"/></svg></button>
        </div>
      </div>
    `).join('');
  }

  function renderComparisonCandidateSection(title, items, isFull) {
    if (!items.length) return '';
    return `
      <div class="le-section-title">${esc(title)}</div>
      <div class="le-comp-list">
        ${items.map(({ item, idx }) => `
          <div class="le-comp-row">
            <div class="le-comp-meta">
              ${brandBadge(item.brandKey, item.displayName, true)}
              <span class="le-comp-name">${esc(item.displayName)}</span>
              <span class="mono le-comp-detail">${esc(item.detail)}</span>
            </div>
            <button class="btn btn-xs" type="button" data-comp-add="${idx}" ${isFull ? 'disabled' : ''}>+ 加入</button>
          </div>
        `).join('')}
      </div>
    `;
  }

  function renderComparisonEditor(content) {
    const comp = state.comparison || { enabled: false, maxEngines: 6, minActiveEngines: 2, selected: [], candidates: [] };
    const selected = Array.isArray(comp.selected) ? comp.selected : [];
    const candidates = Array.isArray(comp.candidates) ? comp.candidates : [];
    const maxEngines = comp.maxEngines || 6;
    const minActive = comp.minActiveEngines || 2;
    const isFull = selected.length >= maxEngines;

    comparisonDomSig = comparisonSignature(comp);

    const aiCands = [];
    const apiCands = [];
    candidates.forEach((item, idx) => {
      if (item.kind === 'Profile') aiCands.push({ item, idx });
      else apiCands.push({ item, idx });
    });

    content.innerHTML = `
      <div class="set-card">
        <div class="set-row">
          <div class="row" style="gap:8px">
            <span>同时对比翻译</span>
            <span class="eng-count-badge mono" id="ehCompCountBadge">${selected.length}/${maxEngines}</span>
          </div>
          <label class="le-check-label" title="关闭可临时只用默认引擎，但保留下方组合">
            <input type="checkbox" id="ehCompEnabledChk" ${comp.enabled ? 'checked' : ''} ${selected.length < minActive ? 'disabled' : ''} />
            <span class="muted" id="ehCompModeLabel" style="font-size:12px">${comp.enabled ? '已开启' : '已暂停'}</span>
          </label>
        </div>
      </div>
      ${state.formErrorsByView.comparison ? `<p class="le-form-msg is-error" role="alert">${esc(state.formErrorsByView.comparison)}</p>` : ''}

      <div class="le-comp-list" id="ehCompSelected">
        ${renderComparisonSelectedRows(selected)}
      </div>

      ${renderComparisonCandidateSection('AI 模型', aiCands, isFull)}
      ${renderComparisonCandidateSection('翻译 API', apiCands, isFull)}
    `;

    const selectedListEl = $('#ehCompSelected', content);

    const commitComparison = (nextEnabled, nextSelected, nextCandidates, mode, focusIndex = null) => {
      const curComp = state.comparison || { enabled: false, maxEngines: 6, minActiveEngines: 2, selected: [], candidates: [] };
      const prevComparison = curComp;
      const nextComp = {
        ...curComp,
        enabled: nextEnabled,
        selected: nextSelected,
        candidates: nextCandidates,
      };
      state.comparison = nextComp;
      const nextSig = comparisonSignature(nextComp);
      comparisonDomSig = nextSig;
      delete state.formErrorsByView.comparison;

      if (mode === 'standby' && Number.isInteger(focusIndex)) {
        const row = $(`[data-comp-row="${focusIndex}"]`, selectedListEl);
        if (row) row.classList.toggle('is-standby', !nextSelected[focusIndex]?.autoExpand);
      } else if (mode === 'enabled') {
        const modeLbl = $('#ehCompModeLabel', content);
        if (modeLbl) modeLbl.textContent = nextEnabled ? '已开启' : '已暂停';
      } else if (mode === 'reorder' && selectedListEl) {
        selectedListEl.innerHTML = renderComparisonSelectedRows(nextSelected);
        if (Number.isInteger(focusIndex)) {
          $(`[data-comp-grip="${focusIndex}"]`, selectedListEl)?.focus({ preventScroll: true });
        }
      } else {
        renderComparisonEditor(content);
      }

      comparisonSaveSeq += 1;
      const seq = comparisonSaveSeq;
      const requestId = nextRequestId('eng-comp');
      pendingEngineSaves.set(requestId, {
        viewKey: 'comparison',
        type: 'comparison',
        seq,
        prevComparison,
        signature: nextSig,
        focusIndex: mode === 'reorder' ? focusIndex : null,
      });

      if (!postToHost({
        action: 'engines:saveComparison',
        requestId,
        enabled: nextEnabled,
        engines: nextSelected.map((item) => ({ kind: item.kind, id: item.id, autoExpand: Boolean(item.autoExpand) })),
      })) {
        pendingEngineSaves.delete(requestId);
        state.comparison = prevComparison;
        renderEngines();
      }
    };

    $('#ehCompEnabledChk', content)?.addEventListener('change', (e) => {
      const cur = state.comparison || { enabled: false, selected: [], candidates: [] };
      commitComparison(e.target.checked, cur.selected || [], cur.candidates || [], 'enabled');
    });

    if (selectedListEl) {
      selectedListEl.addEventListener('change', (e) => {
        const chk = e.target?.closest?.('[data-comp-standby]');
        if (!chk) return;
        const idx = Number(chk.dataset.compStandby);
        const cur = state.comparison || { enabled: false, selected: [], candidates: [] };
        const sel = Array.isArray(cur.selected) ? cur.selected : [];
        if (!sel[idx]) return;
        const nextSel = sel.map((item, i) => (i === idx ? { ...item, autoExpand: !chk.checked } : item));
        commitComparison(Boolean(cur.enabled), nextSel, cur.candidates || [], 'standby', idx);
      });

      selectedListEl.addEventListener('click', (e) => {
        const modeBtn = e.target?.closest?.('[data-comp-mode]');
        if (modeBtn) {
          const idx = Number(modeBtn.dataset.compModeIdx);
          const wantManual = modeBtn.dataset.compMode === 'manual';
          const chk = $(`[data-comp-standby="${idx}"]`, selectedListEl);
          if (chk && !chk.disabled && chk.checked !== wantManual) {
            chk.checked = wantManual;
            chk.dispatchEvent(new Event('change', { bubbles: true }));
          }
          return;
        }
        const btn = e.target?.closest?.('[data-comp-remove]');
        if (!btn) return;
        const idx = Number(btn.dataset.compRemove);
        const cur = state.comparison || { enabled: false, maxEngines: 4, minActiveEngines: 2, selected: [], candidates: [] };
        const sel = Array.isArray(cur.selected) ? cur.selected : [];
        const cands = Array.isArray(cur.candidates) ? cur.candidates : [];
        const removed = sel[idx];
        if (!removed) return;
        const nextSel = sel.filter((_, i) => i !== idx);
        const nextEnabled = Boolean(cur.enabled) && nextSel.length >= (cur.minActiveEngines || 2);
        const nextCands = [...cands, { ...removed, autoExpand: true }];
        commitComparison(nextEnabled, nextSel, nextCands, 'list');
      });

      bindComparisonOrder(selectedListEl, (from, to) => {
        const cur = state.comparison || { enabled: false, selected: [], candidates: [] };
        const sel = Array.isArray(cur.selected) ? cur.selected : [];
        if (from < 0 || from >= sel.length || to < 0 || to >= sel.length || from === to) return;
        const nextSel = [...sel];
        nextSel.splice(to, 0, nextSel.splice(from, 1)[0]);
        commitComparison(Boolean(cur.enabled), nextSel, cur.candidates || [], 'reorder', to);
      });
    }

    $$('[data-comp-add]', content).forEach((btn) => {
      btn.addEventListener('click', () => {
        const idx = Number(btn.dataset.compAdd);
        const cur = state.comparison || { enabled: false, maxEngines: 6, minActiveEngines: 2, selected: [], candidates: [] };
        const sel = Array.isArray(cur.selected) ? cur.selected : [];
        const cands = Array.isArray(cur.candidates) ? cur.candidates : [];
        const cand = cands[idx];
        if (!cand || sel.length >= (cur.maxEngines || 6)) return;
        const minReq = cur.minActiveEngines || 2;
        const nextSel = [...sel, { ...cand, autoExpand: true }];
        const nextCands = cands.filter((_, i) => i !== idx);
        const nextEnabled = Boolean(cur.enabled) || (sel.length < minReq && nextSel.length >= minReq);
        commitComparison(nextEnabled, nextSel, nextCands, 'list');
      });
    });
  }

  function bindComparisonOrder(list, move) {
    const getRows = () => $$('[data-comp-row]', list);
    let drag = null;
    let picked = null;
    let suppressClick = false;

    const setPicked = (grip) => {
      picked?.setAttribute('aria-pressed', 'false');
      picked = grip;
      picked?.setAttribute('aria-pressed', 'true');
    };
    const clearDrag = () => {
      const rows = getRows();
      if (drag) {
        rows[drag.from]?.classList.remove('is-dragging');
        rows[drag.to]?.classList.remove('drop-before', 'drop-after');
      }
      drag = null;
    };

    list.addEventListener('pointerdown', (event) => {
      const grip = event.target.closest('[data-comp-grip]:enabled');
      if (!grip || !event.isPrimary || event.button !== 0) return;
      suppressClick = false;
      const from = Number(grip.dataset.compGrip);
      drag = { pointerId: event.pointerId, startY: event.clientY, from, to: from, moved: false };
      grip.setPointerCapture(event.pointerId);
    });
    list.addEventListener('pointermove', (event) => {
      if (drag?.pointerId !== event.pointerId) return;
      if (!drag.moved && Math.abs(event.clientY - drag.startY) < 5) return;
      const rows = getRows();
      if (!rows[drag.from]) return;
      drag.moved = true;
      setPicked(null);
      rows[drag.from].classList.add('is-dragging');

      const to = rows.findIndex((row) => event.clientY <= row.getBoundingClientRect().bottom);
      const target = to === -1 ? rows.length - 1 : to;
      rows[drag.to]?.classList.remove('drop-before', 'drop-after');
      drag.to = target;
      if (target !== drag.from && rows[target]) {
        rows[target].classList.add(target < drag.from ? 'drop-before' : 'drop-after');
      }
    });
    list.addEventListener('pointerup', (event) => {
      if (drag?.pointerId !== event.pointerId) return;
      const { from, to, moved } = drag;
      suppressClick = moved;
      clearDrag();
      if (moved && from !== to) move(from, to);
    });
    list.addEventListener('click', (event) => {
      const grip = event.target.closest('[data-comp-grip]:enabled');
      if (!grip) return;
      // A drag returned to its starting position is a no-op, even if it emits a click.
      if (suppressClick && event.detail > 0) { suppressClick = false; return; }
      const source = picked;
      setPicked(source ? null : grip);
      if (source && source !== grip) move(Number(source.dataset.compGrip), Number(grip.dataset.compGrip));
    });
    list.addEventListener('lostpointercapture', () => { if (drag) clearDrag(); });
    list.addEventListener('keydown', (event) => {
      const grip = event.target.closest('[data-comp-grip]:enabled');
      if (!grip) return;
      if (event.key === 'Escape') {
        setPicked(null);
        if (drag) clearDrag();
        return;
      }
      if (event.key !== 'ArrowUp' && event.key !== 'ArrowDown') return;
      event.preventDefault();
      const rows = getRows();
      const from = Number(grip.dataset.compGrip);
      const to = from + (event.key === 'ArrowUp' ? -1 : 1);
      if (to >= 0 && to < rows.length) move(from, to);
    });
  }

  function renderFreeRouteEditor(content, route) {
    const viewKey = `free:${route.id}`;
    const isTesting = state.testingKeys.has(viewKey);
    const testFeedback = state.testFeedbackByKey[viewKey] || null;
    const dotClass = isTesting ? 'dot-pulse' : testFeedback ? (testFeedback.ok ? '' : 'dot-danger') : route.lastHealthOk === true ? '' : 'dot-dim';
    const statusText = isTesting ? '测速中…' : testFeedback ? testFeedback.text : route.lastHealthMessage || (route.isActive ? '当前默认' : '免 Key');

    content.innerHTML = `
      <div class="eh-detail-bar">
        <button class="btn btn-xs" id="ehDetailBackBtn" type="button">← 返回服务列表</button>
        <div class="row" style="min-width:0;flex:1">
          ${brandBadge(route.brandKey, route.name, true)}
          <span class="eh-detail-title">${esc(route.name)}</span>
        </div>
        <span class="stat-inline"><span class="dot ${dotClass}"></span> ${esc(statusText)}</span>
      </div>
      <div class="set-card" style="padding:12px;display:flex;flex-direction:column;gap:10px">
        ${route.id !== 'Auto' ? `
          <label class="le-check-label" style="font-size:12.5px">
            <input type="checkbox" id="ehFreeEnabledChk" ${route.isEnabled ? 'checked' : ''} />
            <span>启用此公共线路</span>
          </label>
        ` : `<div class="muted" style="font-size:12px">${esc(route.detail || '自动选择可用公共线路')}</div>`}

        <div class="row-between" style="padding-top:6px;border-top:1px solid var(--border)">
          <button class="btn" id="ehFreeProbeBtn" type="button" ${isTesting ? 'disabled' : ''}>${isTesting ? '测试中…' : '测试连接'}</button>
          <button class="btn btn-primary" id="ehFreeActivateBtn" type="button" ${route.isActive ? 'disabled' : ''}>${route.isActive ? '当前默认' : '设为默认'}</button>
        </div>
      </div>
    `;

    $('#ehDetailBackBtn', content)?.addEventListener('click', () => {
      state.ehView = 'active';
      renderEngines();
    });
    $('#ehFreeEnabledChk', content)?.addEventListener('change', (e) => {
      postToHost({ action: 'engines:toggleFreeRoute', requestId: nextRequestId('eng-free-en'), id: route.id, enabled: e.target.checked });
    });
    $('#ehFreeProbeBtn', content)?.addEventListener('click', () => {
      if (state.testingKeys.has(viewKey)) return;
      const reqId = nextRequestId('eng-free-probe');
      pendingTestRequests.set(reqId, viewKey);
      pendingTestStateRequests.set(reqId, viewKey);
      state.testingKeys.add(viewKey);
      state.testingKey = viewKey;
      renderEngines();
      if (!postToHost({ action: 'engines:probeFreeRoute', requestId: reqId, id: route.id })) {
        pendingTestRequests.delete(reqId);
        pendingTestStateRequests.delete(reqId);
        state.testingKeys.delete(viewKey);
        renderEngines();
      }
    });
    $('#ehFreeActivateBtn', content)?.addEventListener('click', () => {
      postToHost({ action: 'engines:activate', requestId: nextRequestId('eng-free-act'), kind: 'free', id: route.id });
    });
  }

  /* ==================== 3. INLINE SETTINGS (#pane-settings) ==================== */
  function mapBrowserKeyToToken(e) {
    const code = e.code || '';
    if (code.startsWith('Key') && code.length === 4) return code.slice(3).toUpperCase();
    if (code.startsWith('Digit') && code.length === 6) return code.slice(5);
    const arrowMap = {
      ArrowUp: 'Up',
      ArrowDown: 'Down',
      ArrowLeft: 'Left',
      ArrowRight: 'Right',
    };
    if (arrowMap[e.key]) return arrowMap[e.key];
    if (e.key === ' ') return 'Space';
    if (e.key.length === 1) return e.key.toUpperCase();
    return e.key;
  }

  function initSettingsDom() {
    const pane = $('#pane-settings');
    if (!pane) return;

    $$('[data-set-tab]', pane).forEach((btn) => {
      btn.addEventListener('click', () => {
        if (state.recordingSlot) stopRecordingHotkey();
        state.setTab = btn.dataset.setTab;
        renderSettings();
      });
    });

    document.addEventListener('keydown', (e) => {
      if (!state.recordingSlot || state.setTab !== 'shortcuts' || !$('#pane-settings')?.classList.contains('active')) return;
      e.preventDefault();
      e.stopPropagation();

      if (e.key === 'Escape') {
        stopRecordingHotkey();
        renderSettings();
        return;
      }
      if ((e.key === 'Backspace' || e.key === 'Delete') && !e.ctrlKey && !e.altKey && !e.shiftKey && !e.metaKey) {
        const slot = state.recordingSlot;
        state.recordingSlot = null;
        state.hotkeyError = null;
        const reqId = nextRequestId('set-hk');
        pendingSettingsRequests.set(reqId, { kind: 'hotkey', tab: 'shortcuts', slot });
        postToHost({ action: 'settings:setHotkey', requestId: reqId, slot, binding: 'none', unbind: true });
        return;
      }
      if (['Control', 'Alt', 'Shift', 'Meta'].includes(e.key)) return;

      const parts = [];
      if (e.metaKey) parts.push('Win');
      if (e.ctrlKey) parts.push('Ctrl');
      if (e.altKey) parts.push('Alt');
      if (e.shiftKey) parts.push('Shift');
      parts.push(mapBrowserKeyToToken(e));

      const slot = state.recordingSlot;
      state.recordingSlot = null;
      state.hotkeyError = null;
      const reqId = nextRequestId('set-hk');
      pendingSettingsRequests.set(reqId, { kind: 'hotkey', tab: 'shortcuts', slot });
      postToHost({ action: 'settings:setHotkey', requestId: reqId, slot, binding: parts.join('+') });
    }, true);

    window.addEventListener('blur', () => {
      if (state.recordingSlot) {
        stopRecordingHotkey();
        renderSettings();
      }
    });
    document.addEventListener('visibilitychange', () => {
      if (document.hidden && state.recordingSlot) {
        stopRecordingHotkey();
        renderSettings();
      }
    });
    document.addEventListener('pointerdown', (e) => {
      if (state.recordingSlot && !e.target?.closest?.('[data-hk-slot]')) {
        stopRecordingHotkey();
        renderSettings();
      }
    });
  }

  function stopRecordingHotkey() {
    if (!state.recordingSlot) return;
    state.recordingSlot = null;
    postToHost({ action: 'settings:suspendHotkeys', suspended: false });
  }

  function renderSettings() {
    const pane = $('#pane-settings');
    if (!pane) return;

    $$('[data-set-tab]', pane).forEach((b) => b.classList.toggle('active', b.dataset.setTab === state.setTab));
    const body = $('#setBody', pane);
    if (!body) return;

    const focusInfo = captureFocusState(body);

    const d = state.settingsData;
    if (!d) {
      body.innerHTML = `<div class="dim" style="font-size:12.5px">正在读取设置…</div>`;
      return;
    }

    if (state.setTab === 'general') {
      const g = d.general || {};
      const activeProxyMode = state.proxyModeDraft || g.proxyMode || 'system';
      const proxyUrlVal = state.proxyUrlDraft !== null ? state.proxyUrlDraft : (g.customProxyUrl || '');
      const toggleRows = [
        ['startWithWindows', '开机自动启动', g.startWithWindows],
        ['closeMainWindowToTray', '关闭时最小化到托盘', g.closeMainWindowToTray],
        ['closePanelOnFocusLoss', '点击外部收起浮窗', g.closePanelOnFocusLoss],
        ['copyTranslationAutomatically', '译后自动复制', g.copyTranslationAutomatically],
        ['floatingTriggerEnabled', '划词显示悬浮图标', g.floatingTriggerEnabled],
        ['doubleCopyTranslateEnabled', '双击 Ctrl+C 划词翻译', g.doubleCopyTranslateEnabled],
        ['liveTranslateEnabled', '极速查词边输边译', g.liveTranslateEnabled],
        ['checkUpdatesEnabled', '自动检查更新', g.checkUpdatesEnabled],
      ];

      const upd = state.updateCheckResult;
      const updateBannerHtml = upd && !upd.ok
        ? `<div class="le-form-msg is-error" id="setUpdateBanner" role="status">${esc(upd.message || '检查更新失败')}</div>`
        : upd && !upd.upToDate && upd.latestVersion
          ? `<div class="le-form-msg is-info row-between" id="setUpdateBanner" role="status"><button class="le-footer-link" id="setOpenReleaseBtn" type="button">发现新版本 v${esc(upd.latestVersion)} · 前往下载 ↗</button></div>`
          : '';
      const updateInlineStatus = upd && upd.ok && upd.upToDate
        ? '<span class="ok-text" id="setUpdateStatusText">已是最新版本</span>'
        : '';

      body.innerHTML = `
        <div class="set-card">
          ${toggleRows.map(([k, label, on]) => `
            <div class="set-row">
              <span>${label}</span>
              <button class="sw ${on ? 'on' : ''}" type="button" role="switch" data-gen-sw="${k}" aria-checked="${Boolean(on)}" aria-label="${esc(label)}"></button>
            </div>
          `).join('')}
          <div class="set-row">
            <span>网络代理</span>
            <select class="select-compact" id="setProxyModeSel" aria-label="网络代理模式">
              <option value="system" ${activeProxyMode === 'system' ? 'selected' : ''}>系统代理</option>
              <option value="direct" ${activeProxyMode === 'direct' ? 'selected' : ''}>直连</option>
              <option value="custom" ${activeProxyMode === 'custom' ? 'selected' : ''}>自定义</option>
            </select>
          </div>
          ${activeProxyMode === 'custom' ? `
            <div class="set-row" style="flex-direction:column;align-items:stretch;gap:6px">
              <div class="row">
                <input class="input-compact mono" id="setProxyUrlInp" type="text" value="${esc(proxyUrlVal)}" placeholder="http://127.0.0.1:7890" aria-label="自定义代理地址" />
                <button class="btn" id="setSaveProxyBtn" type="button" ${state.savingProxy ? 'disabled' : ''}>${state.savingProxy ? '保存中…' : '保存'}</button>
              </div>
              ${state.proxyError ? `<div class="le-form-msg is-error" role="alert">${esc(state.proxyError)}</div>` : ''}
            </div>
          ` : ''}
        </div>
        ${updateBannerHtml}
        <div class="row-between dim" style="font-size:11.5px;padding:0 4px">
          <span>PopGlot <span class="mono">v${esc(d.version || '0.0.0')}</span></span>
          <div class="row" style="gap:6px">
            ${updateInlineStatus}
            <button class="btn btn-xs" id="setCheckUpdateBtn" type="button" ${state.checkingUpdate ? 'disabled' : ''}>${state.checkingUpdate ? '检查中…' : '检查更新'}</button>
          </div>
        </div>
      `;

      $$('[data-gen-sw]', body).forEach((btn) => {
        btn.addEventListener('click', () => {
          const key = btn.dataset.genSw;
          const next = !btn.classList.contains('on');
          const reqId = nextRequestId('set-gen');
          pendingSettingsRequests.set(reqId, { kind: 'general', tab: 'general', key });
          if (postToHost({ action: 'settings:updateGeneral', requestId: reqId, key, value: next })) {
            btn.classList.toggle('on', next);
            btn.setAttribute('aria-checked', String(next));
          } else {
            pendingSettingsRequests.delete(reqId);
          }
        });
      });

      $('#setProxyModeSel', body)?.addEventListener('change', (e) => {
        const mode = e.target.value;
        state.proxyError = null;
        if (mode === 'custom') {
          const existingUrl = (state.proxyUrlDraft !== null ? state.proxyUrlDraft : (g.customProxyUrl || '')).trim();
          state.proxyModeDraft = 'custom';
          if (!existingUrl) {
            renderSettings();
            $('#setProxyUrlInp', body)?.focus();
            return;
          }
          const reqId = nextRequestId('set-prx');
          state.savingProxy = true;
          pendingSettingsRequests.set(reqId, { kind: 'proxy', tab: 'general' });
          renderSettings();
          if (!postToHost({ action: 'settings:updateGeneral', requestId: reqId, key: 'proxyMode', value: 'custom', customProxyUrl: existingUrl })) {
            pendingSettingsRequests.delete(reqId);
            state.savingProxy = false;
            renderSettings();
          }
          return;
        }
        state.proxyModeDraft = null;
        state.proxyUrlDraft = null;
        const reqId = nextRequestId('set-prx');
        pendingSettingsRequests.set(reqId, { kind: 'proxy', tab: 'general' });
        postToHost({ action: 'settings:updateGeneral', requestId: reqId, key: 'proxyMode', value: mode });
      });

      $('#setProxyUrlInp', body)?.addEventListener('input', (e) => {
        state.proxyUrlDraft = e.target.value;
        state.proxyError = null;
      });

      const submitProxyUrl = () => {
        if (state.savingProxy) return;
        const val = ($('#setProxyUrlInp', body)?.value || '').trim();
        state.proxyModeDraft = 'custom';
        state.proxyUrlDraft = val;
        state.proxyError = null;
        const reqId = nextRequestId('set-prx-url');
        state.savingProxy = true;
        pendingSettingsRequests.set(reqId, { kind: 'proxy-url', tab: 'general' });
        renderSettings();
        if (!postToHost({ action: 'settings:updateGeneral', requestId: reqId, key: 'customProxyUrl', value: val, activateCustom: true })) {
          pendingSettingsRequests.delete(reqId);
          state.savingProxy = false;
          renderSettings();
        }
      };

      $('#setSaveProxyBtn', body)?.addEventListener('click', submitProxyUrl);
      $('#setProxyUrlInp', body)?.addEventListener('keydown', (e) => {
        if (e.key === 'Enter') {
          e.preventDefault();
          submitProxyUrl();
        }
      });
      $('#setCheckUpdateBtn', body)?.addEventListener('click', () => {
        if (state.checkingUpdate) return;
        const reqId = nextRequestId('set-upd');
        state.checkingUpdate = true;
        state.updateCheckResult = null;
        pendingSettingsRequests.set(reqId, { kind: 'check-update', tab: 'general' });
        renderSettings();
        if (!postToHost({ action: 'settings:checkUpdate', requestId: reqId })) {
          pendingSettingsRequests.delete(reqId);
          state.checkingUpdate = false;
          renderSettings();
        }
      });
      $('#setOpenReleaseBtn', body)?.addEventListener('click', () => {
        const url = state.updateCheckResult?.releaseUrl || '';
        postToHost({ action: 'settings:openReleaseUrl', requestId: nextRequestId('set-rel'), url });
      });
      restoreFocusState(body, focusInfo);
      return;
    }

    if (state.setTab === 'shortcuts') {
      const g = d.general || {};
      const hks = Array.isArray(d.hotkeys) ? d.hotkeys : [];
      const ifHks = Array.isArray(d.interfaceHotkeys) ? d.interfaceHotkeys : [];
      const fr = d.fixedRegion || {};
      const CORE_SLOTS = new Set(['screenshot', 'fixedRegion', 'quickSearch', 'showWindow']);
      const coreHks = hks.filter((h) => CORE_SLOTS.has(h.slot));
      const extraGlobalHks = hks.filter((h) => !CORE_SLOTS.has(h.slot));
      const extraAllHks = [...extraGlobalHks, ...ifHks];
      const recordingExtra = Boolean(state.recordingSlot && extraAllHks.some((x) => x.slot === state.recordingSlot));
      const openMore = Boolean(state.moreHotkeysOpen || recordingExtra);
      const renderHkRow = (h) => `
        <div class="set-row">
          <span>${esc(h.label)}</span>
          <button class="hk-pill ${state.recordingSlot === h.slot ? 'recording' : ''} ${h.isUnset ? 'is-unset' : ''}" type="button" data-hk-slot="${esc(h.slot)}" title="点击录制，Backspace 解绑，Esc 取消" aria-label="${esc(h.label)}快捷键：${state.recordingSlot === h.slot ? '按下组合键' : esc(h.value)}">
            ${state.recordingSlot === h.slot ? '按下组合键…' : esc(h.value)}
          </button>
        </div>
      `;
      body.innerHTML = `
        ${state.hotkeyError ? renderCompactBannerHtml(false, '快捷键冲突或不可用', state.hotkeyError) : ''}
        <div class="le-section-title">常用翻译入口</div>
        <div class="set-card">
          <div class="set-row">
            <div>
              <div>双击 <kbd class="mono">Ctrl+C+C</kbd> 划词翻译</div>
              <div class="dim" style="font-size:11px">选中文字后连按两次 Ctrl+C 立即弹出译文（默认开启）</div>
            </div>
            <button class="sw ${g.doubleCopyTranslateEnabled ? 'on' : ''}" id="setDoubleCopySw" type="button" role="switch" aria-checked="${Boolean(g.doubleCopyTranslateEnabled)}" aria-label="双击 Ctrl+C 划词翻译"></button>
          </div>
          ${coreHks.map(renderHkRow).join('')}
        </div>
        <div class="le-section-title">固定截图区域</div>
        <div class="set-card">
          <div class="set-row">
            <div>
              <div>当前固定区域</div>
              <div class="mono dim" style="font-size:11px">${esc(fr.summary || '未框选')}</div>
            </div>
            <div class="row">
              <button class="btn btn-xs" type="button" data-fr-act="select">框选</button>
              <button class="btn btn-xs" type="button" data-fr-act="preview" ${fr.hasActive ? '' : 'disabled'}>预览</button>
              <button class="btn btn-xs" type="button" data-fr-act="clear" ${fr.hasActive ? '' : 'disabled'}>清除</button>
            </div>
          </div>
        </div>
        <details class="le-advanced le-more-hotkeys" id="setMoreHotkeysDetails" ${openMore ? 'open' : ''}>
          <summary>高级与窗口内快捷键（${extraAllHks.length} 项）</summary>
          <div class="set-card" style="margin-top:8px">
            ${extraAllHks.map(renderHkRow).join('')}
          </div>
        </details>
        <div class="row-between" style="padding:2px">
          <span class="dim" style="font-size:11.5px">点击快捷键录制 · Backspace 解绑</span>
          <button class="btn btn-xs" id="setResetHkBtn" type="button">恢复默认</button>
        </div>
      `;

      $('#setDoubleCopySw', body)?.addEventListener('click', (e) => {
        const btn = e.currentTarget;
        const next = !btn.classList.contains('on');
        const reqId = nextRequestId('set-gen');
        pendingSettingsRequests.set(reqId, { kind: 'general', tab: 'shortcuts', key: 'doubleCopyTranslateEnabled' });
        if (postToHost({ action: 'settings:updateGeneral', requestId: reqId, key: 'doubleCopyTranslateEnabled', value: next })) {
          btn.classList.toggle('on', next);
          btn.setAttribute('aria-checked', String(next));
        } else {
          pendingSettingsRequests.delete(reqId);
        }
      });

      $('#setMoreHotkeysDetails', body)?.addEventListener('toggle', (e) => {
        state.moreHotkeysOpen = Boolean(e.currentTarget.open);
      });

      $$('[data-hk-slot]', body).forEach((btn) => {
        btn.addEventListener('click', () => {
          const slot = btn.dataset.hkSlot;
          state.hotkeyError = null;
          if (state.recordingSlot === slot) {
            stopRecordingHotkey();
          } else {
            state.recordingSlot = slot;
            postToHost({ action: 'settings:suspendHotkeys', suspended: true });
          }
          renderSettings();
        });
      });

      $$('[data-fr-act]', body).forEach((btn) => {
        btn.addEventListener('click', () => {
          if (state.recordingSlot) stopRecordingHotkey();
          postToHost({ action: 'settings:fixedRegionAction', requestId: nextRequestId('set-fr'), kind: btn.dataset.frAct });
        });
      });

      $('#setResetHkBtn', body)?.addEventListener('click', () => {
        if (state.recordingSlot) state.recordingSlot = null;
        state.hotkeyError = null;
        const reqId = nextRequestId('set-hk-rst');
        pendingSettingsRequests.set(reqId, { kind: 'hotkey-reset', tab: 'shortcuts' });
        postToHost({ action: 'settings:resetHotkeys', requestId: reqId });
      });
      return;
    }

    if (state.setTab === 'prompts') {
      const prompts = Array.isArray(d.prompts) ? d.prompts : [];
      const draftName = state.promptDraft?.name ?? '';
      const draftInst = state.promptDraft?.instruction ?? '';
      body.innerHTML = `
        <div class="set-card">
          ${prompts.map((p) => `
            <div class="set-row">
              <div style="min-width:0;flex:1">
                <div class="row">
                  <strong style="font-size:13px">${esc(p.name)}</strong>
                  ${p.builtin ? '<span class="mono dim" style="font-size:10.5px">内置</span>' : ''}
                </div>
                ${p.description ? `<div class="dim lib-clamp" style="font-size:11.5px">${esc(p.description)}</div>` : ''}
              </div>
              <div class="row">
                ${!p.builtin ? `<button class="icon-btn icon-btn-sm" type="button" data-del-prompt="${esc(p.id)}" title="删除" aria-label="删除风格 ${esc(p.name)}"><svg width="13" height="13" viewBox="0 0 24 24"><use href="#ic-trash"/></svg></button>` : ''}
                <button class="btn btn-xs ${p.isActive ? 'active' : ''}" type="button" data-act-prompt="${esc(p.id)}">${p.isActive ? '使用中' : '启用'}</button>
              </div>
            </div>
          `).join('')}
        </div>

        ${state.addingPrompt ? `
          <div class="set-card" style="padding:12px;display:flex;flex-direction:column;gap:8px">
            ${state.promptError ? `<div class="le-form-msg is-error" role="alert">${esc(state.promptError)}</div>` : ''}
            <input class="input-compact" id="newPromptName" type="text" value="${esc(draftName)}" placeholder="风格名称（如 技术文档）" aria-label="风格名称" />
            <textarea class="le-code-area" id="newPromptInst" placeholder="翻译要求指令（如 保持术语准确、句式精炼）" aria-label="翻译要求指令">${esc(draftInst)}</textarea>
            <div class="row-between">
              <button class="btn btn-xs" id="cancelNewPromptBtn" type="button">取消</button>
              <button class="btn btn-xs btn-primary" id="saveNewPromptBtn" type="button" ${state.savingPrompt ? 'disabled' : ''}>${state.savingPrompt ? '保存中…' : '保存并启用'}</button>
            </div>
          </div>
        ` : `
          <div><button class="btn" id="openNewPromptBtn" type="button">+ 新建自定义风格</button></div>
        `}
      `;

      $$('[data-act-prompt]', body).forEach((btn) => {
        btn.addEventListener('click', () => {
          postToHost({ action: 'settings:activatePrompt', requestId: nextRequestId('set-prm-act'), id: btn.dataset.actPrompt });
        });
      });
      $$('[data-del-prompt]', body).forEach((btn) => {
        btn.addEventListener('click', () => {
          postToHost({ action: 'settings:deletePrompt', requestId: nextRequestId('set-prm-del'), id: btn.dataset.delPrompt });
        });
      });
      $('#openNewPromptBtn', body)?.addEventListener('click', () => {
        state.addingPrompt = true;
        state.promptError = null;
        if (!state.promptDraft) state.promptDraft = { name: '', instruction: '' };
        renderSettings();
        $('#newPromptName', body)?.focus();
      });
      const persistPromptDraft = () => {
        state.promptDraft = {
          name: $('#newPromptName', body)?.value || '',
          instruction: $('#newPromptInst', body)?.value || '',
        };
      };
      $('#newPromptName', body)?.addEventListener('input', persistPromptDraft);
      $('#newPromptInst', body)?.addEventListener('input', persistPromptDraft);
      $('#cancelNewPromptBtn', body)?.addEventListener('click', () => {
        state.addingPrompt = false;
        state.promptDraft = null;
        state.promptError = null;
        state.savingPrompt = false;
        renderSettings();
      });
      $('#saveNewPromptBtn', body)?.addEventListener('click', () => {
        if (state.savingPrompt) return;
        const name = ($('#newPromptName', body)?.value || '').trim();
        const instruction = ($('#newPromptInst', body)?.value || '').trim();
        state.promptDraft = { name: $('#newPromptName', body)?.value || '', instruction: $('#newPromptInst', body)?.value || '' };
        if (!name || !instruction) {
          state.promptError = '请填写模板名称与翻译指令。';
          renderSettings();
          return;
        }
        const reqId = nextRequestId('set-prm-save');
        pendingPromptSaveRequestId = reqId;
        pendingSettingsRequests.set(reqId, { kind: 'prompt-save', tab: 'prompts' });
        state.savingPrompt = true;
        state.promptError = null;
        renderSettings();
        if (!postToHost({ action: 'settings:savePrompt', requestId: reqId, name, instruction })) {
          pendingSettingsRequests.delete(reqId);
          pendingPromptSaveRequestId = null;
          state.savingPrompt = false;
          renderSettings();
        }
      });
      restoreFocusState(body, focusInfo);
      return;
    }

    if (state.setTab === 'help') {
      const articles = Array.isArray(d.helpArticles) && d.helpArticles.length > 0
        ? d.helpArticles
        : [
            { title: '帮助首页', file: 'index.md', available: true },
            { title: '快速上手', file: 'getting-started.md', available: true },
            { title: '快捷键全景', file: 'keyboard-shortcuts.md', available: true },
            { title: '翻译引擎配置', file: 'provider-setup/index.md', available: true },
            { title: '隐私与数据安全', file: 'privacy-and-security.md', available: true },
            { title: '故障排查', file: 'troubleshooting.md', available: true },
          ];
      const activeFile = state.helpArticleFile || articles[0].file;
      const cached = state.helpArticleCache[activeFile] || null;
      if (!cached && !state.helpLoading) {
        state.helpLoading = true;
        postToHost({ action: 'settings:loadHelpArticle', requestId: nextRequestId('set-help'), file: activeFile });
      }
      const renderInlineMd = (text) => esc(text)
        .replace(/\[([^\]]+)\]\((?:https?:\/\/|[^)\s]+\.md)[^)]*\)/g, '$1')
        .replace(/`([^`]+)`/g, '<code>$1</code>')
        .replace(/\*\*([^*]+)\*\*/g, '<strong>$1</strong>');
      const renderMarkdownSafe = (md) => {
        if (!md) return '<div class="dim" style="padding:12px">正在读取离线手册…</div>';
        const lines = String(md).replace(/\r\n/g, '\n').split('\n');
        const out = [];
        let inList = false;
        let inCode = false;
        let codeLines = [];
        const closeList = () => { if (inList) { out.push('</ul>'); inList = false; } };
        for (const raw of lines) {
          if (raw.trim().startsWith('```')) {
            closeList();
            if (inCode) {
              out.push(`<pre class="help-md-pre"><code>${esc(codeLines.join('\n'))}</code></pre>`);
              codeLines = [];
              inCode = false;
            } else {
              inCode = true;
            }
            continue;
          }
          if (inCode) { codeLines.push(raw); continue; }
          const trimmed = raw.trim();
          if (!trimmed) { closeList(); continue; }
          if (trimmed.startsWith('### ')) { closeList(); out.push(`<h4>${renderInlineMd(trimmed.slice(4))}</h4>`); continue; }
          if (trimmed.startsWith('## ')) { closeList(); out.push(`<h3>${renderInlineMd(trimmed.slice(3))}</h3>`); continue; }
          if (trimmed.startsWith('# ')) { closeList(); out.push(`<h2>${renderInlineMd(trimmed.slice(2))}</h2>`); continue; }
          if (/^[-*]\s+/.test(trimmed)) {
            if (!inList) { out.push('<ul>'); inList = true; }
            out.push(`<li>${renderInlineMd(trimmed.replace(/^[-*]\s+/, ''))}</li>`);
            continue;
          }
          if (/^\d+\.\s+/.test(trimmed)) {
            if (!inList) { out.push('<ul>'); inList = true; }
            out.push(`<li>${renderInlineMd(trimmed.replace(/^\d+\.\s+/, ''))}</li>`);
            continue;
          }
          closeList();
          out.push(`<p>${renderInlineMd(trimmed)}</p>`);
        }
        closeList();
        return out.join('');
      };

      body.innerHTML = `
        <div class="le-section-title">快速上手</div>
        <div class="set-card help-card">
          <div class="help-flow-list">
            <div class="help-flow-row">
              <span class="help-flow-icon"><svg width="14" height="14" viewBox="0 0 24 24"><use href="#ic-translate"/></svg></span>
              <div class="help-flow-text">
                <strong>多路对照</strong>
                <span class="dim">点引擎图标启停对比，拖拽译文卡片左侧可直排顺序</span>
              </div>
              <button class="btn btn-xs" type="button" data-guide-go="workbench">工作台</button>
            </div>
            <div class="help-flow-row">
              <span class="help-flow-icon"><svg width="14" height="14" viewBox="0 0 24 24"><use href="#ic-float"/></svg></span>
              <div class="help-flow-text">
                <strong>划词浮窗</strong>
                <span class="dim">选中文字按划词键即译，支持合并断行、编辑与写回</span>
              </div>
              <button class="btn btn-xs" type="button" data-guide-go="floating">浮窗</button>
            </div>
            <div class="help-flow-row">
              <span class="help-flow-icon"><svg width="14" height="14" viewBox="0 0 24 24"><use href="#ic-compare"/></svg></span>
              <div class="help-flow-text">
                <strong>截图翻译</strong>
                <span class="dim">拖框识图翻译，Shift 仅提字，Ctrl / F 锁固定区</span>
              </div>
              <button class="btn btn-xs" type="button" data-guide-go="screenshot">截图</button>
            </div>
            <div class="help-flow-row">
              <span class="help-flow-icon"><svg width="14" height="14" viewBox="0 0 24 24"><use href="#ic-search"/></svg></span>
              <div class="help-flow-text">
                <strong>查词与词库</strong>
                <span class="dim">极速查词支持生词收藏，术语表自动高亮与替换</span>
              </div>
              <button class="btn btn-xs" type="button" data-guide-go="quicksearch">查词</button>
            </div>
            <div class="help-flow-row">
              <span class="help-flow-icon"><svg width="14" height="14" viewBox="0 0 24 24"><use href="#ic-bolt"/></svg></span>
              <div class="help-flow-text">
                <strong>引擎与思考程度</strong>
                <span class="dim">支持免 Key 公共线路、主流 AI API（可独立调思考程度）及 Ollama</span>
              </div>
              <button class="btn btn-xs" type="button" data-guide-go="engines" data-guide-view="gallery">添加</button>
            </div>
          </div>
        </div>

        <div class="row-between" style="padding:2px 2px 0">
          <span class="le-section-title" style="margin:0">离线完整手册</span>
          <button class="btn btn-xs" type="button" data-guide-go="reopenOnboarding">重新显示新手引导</button>
        </div>
        <div class="le-model-chips" id="setHelpArticleTabs">
          ${articles.map((a) => `
            <button class="le-model-chip ${a.file === activeFile ? 'active' : ''}" type="button" data-help-file="${esc(a.file)}" ${a.available === false ? 'disabled' : ''}>${esc(a.title)}</button>
          `).join('')}
        </div>
        <div class="set-card help-md-body" id="setHelpArticleBody">
          ${renderMarkdownSafe(cached?.markdown || '')}
        </div>
      `;

      $$('[data-help-file]', body).forEach((btn) => {
        btn.addEventListener('click', () => {
          const file = btn.dataset.helpFile;
          if (!file) return;
          state.helpArticleFile = file;
          if (!state.helpArticleCache[file]) {
            state.helpLoading = true;
            postToHost({ action: 'settings:loadHelpArticle', requestId: nextRequestId('set-help'), file });
          }
          renderSettings();
        });
      });
      return;
    }

    // Privacy & Data
    const p = d.privacy || {};
    const privRows = [
      ['offlineMode', '纯本地离线模式', p.offlineMode],
      ['freeEngineAllowed', '允许公共免费翻译线路', p.freeEngineAllowed],
      ['historyEnabled', '保存翻译历史', p.historyEnabled],
      ['allowImageUpload', '截图允许视觉模型直传', p.allowImageUpload],
      ['cloudSpeechEnabled', '允许在线语音朗读', p.cloudSpeechEnabled],
    ];
    const bp = state.backupPreview;

    body.innerHTML = `
      ${state.privacyError ? `<div class="le-form-msg is-error" role="alert">${esc(state.privacyError)}</div>` : ''}
      <div class="set-card">
        ${privRows.map(([k, label, on]) => `
          <div class="set-row">
            <span>${label}</span>
            <button class="sw ${on ? 'on' : ''}" type="button" role="switch" data-priv-sw="${k}" aria-checked="${Boolean(on)}" aria-label="${esc(label)}"></button>
          </div>
        `).join('')}
        <div class="set-row">
          <span>本机离线 OCR</span>
          <span class="mono dim" style="font-size:11.5px">${esc(p.ocrSummary || '已检测')}</span>
        </div>
        <div class="set-row">
          <span>本地数据备份</span>
          <div class="row">
            <button class="btn btn-xs" id="setBackupExpBtn" type="button" ${state.backupBusy ? 'disabled' : ''}>导出</button>
            <button class="btn btn-xs" id="setBackupImpBtn" type="button" ${state.backupBusy ? 'disabled' : ''}>恢复</button>
          </div>
        </div>
      </div>
      ${state.backupError ? `<div class="le-form-msg is-error" role="alert">${esc(state.backupError)}</div>` : ''}
      ${bp ? `
        <div class="set-card le-backup-preview" id="setBackupPreviewCard">
          <div class="le-backup-title">确认从备份恢复：${esc(bp.fileName || '')}</div>
          <div class="le-backup-meta">${esc(bp.summaryText || `历史 ${bp.backupHistoryCount} 条（当前 ${bp.currentHistoryCount} 条），生词 ${bp.backupVocabCount} 个（当前 ${bp.currentVocabCount} 个）`)}</div>
          <div class="le-backup-warn">确认后将覆盖当前对应数据；若任一项写入或快捷键校验失败，将自动回滚保护原数据。</div>
          <div class="row-between">
            <button class="btn btn-xs" id="setBackupCancelBtn" type="button" ${state.backupBusy ? 'disabled' : ''}>取消</button>
            <button class="btn btn-xs btn-primary" id="setBackupConfirmBtn" type="button" ${state.backupBusy ? 'disabled' : ''}>${state.backupBusy ? '恢复中…' : '确认恢复'}</button>
          </div>
        </div>
      ` : ''}
    `;

    $$('[data-priv-sw]', body).forEach((btn) => {
      btn.addEventListener('click', () => {
        const key = btn.dataset.privSw;
        const next = !btn.classList.contains('on');
        state.privacyError = null;
        const reqId = nextRequestId('set-priv');
        pendingSettingsRequests.set(reqId, { kind: 'privacy', tab: 'privacy', key });
        if (postToHost({ action: 'settings:updatePrivacy', requestId: reqId, key, value: next })) {
          btn.classList.toggle('on', next);
          btn.setAttribute('aria-checked', String(next));
        } else {
          pendingSettingsRequests.delete(reqId);
        }
      });
    });

    $('#setBackupExpBtn', body)?.addEventListener('click', () => {
      if (state.backupBusy) return;
      state.backupBusy = true;
      state.backupError = null;
      const reqId = nextRequestId('set-bk-exp');
      pendingSettingsRequests.set(reqId, { kind: 'backup-export', tab: 'privacy' });
      renderSettings();
      if (!postToHost({ action: 'settings:backupExport', requestId: reqId })) {
        pendingSettingsRequests.delete(reqId);
        state.backupBusy = false;
        renderSettings();
      }
    });
    $('#setBackupImpBtn', body)?.addEventListener('click', () => {
      if (state.backupBusy) return;
      state.backupBusy = true;
      state.backupError = null;
      state.backupPreview = null;
      const reqId = nextRequestId('set-bk-prev');
      pendingSettingsRequests.set(reqId, { kind: 'backup-preview', tab: 'privacy' });
      renderSettings();
      if (!postToHost({ action: 'settings:backupPreview', requestId: reqId })) {
        pendingSettingsRequests.delete(reqId);
        state.backupBusy = false;
        renderSettings();
      }
    });
    $('#setBackupCancelBtn', body)?.addEventListener('click', () => {
      if (state.backupBusy) return;
      state.backupPreview = null;
      state.backupError = null;
      renderSettings();
      postToHost({ action: 'settings:backupCancel', requestId: nextRequestId('set-bk-cancel') });
    });
    $('#setBackupConfirmBtn', body)?.addEventListener('click', () => {
      if (state.backupBusy || !state.backupPreview?.previewToken) return;
      state.backupBusy = true;
      state.backupError = null;
      const reqId = nextRequestId('set-bk-imp');
      pendingSettingsRequests.set(reqId, { kind: 'backup-import', tab: 'privacy' });
      const previewToken = state.backupPreview.previewToken;
      renderSettings();
      if (!postToHost({ action: 'settings:backupImport', requestId: reqId, previewToken, confirm: true })) {
        pendingSettingsRequests.delete(reqId);
        state.backupBusy = false;
        renderSettings();
      }
    });
  }

  /* ==================== HOST MESSAGE LISTENER ==================== */
  function handleHostMessage(event) {
    const data = event?.data;
    if (!data || typeof data !== 'object' || typeof data.type !== 'string') return;
    if (data.type === 'releaseIdleCaches') {
      state.history = [];
      state.vocab = [];
      state.glossary = [];
      state.historyById = new Map();
      state.vocabById = new Map();
      state.virtualRows = [];
      state.virtualTab = null;
      state.virtualRange = null;
      state.lastRenderedLibTab = null;
      state.lastRenderedFilter = null;
      state.libraryLoaded = false;
      state.tabMeta.history = { loaded: false, stale: true, hasMore: false, totalMatched: 0, serverPaged: false, query: '' };
      state.tabMeta.vocab = { loaded: false, stale: true, hasMore: false, totalMatched: 0, serverPaged: false, query: '' };
      state.tabMeta.glossary = { loaded: false, stale: true, hasMore: false, totalMatched: 0, serverPaged: false, query: '' };
      state.helpArticleCache = {};
      state.helpLoading = false;
      const tableWrap = $('#libTableWrap');
      if (tableWrap) tableWrap.replaceChildren();
      const helpBody = $('#setHelpArticleBody');
      if (helpBody) helpBody.replaceChildren();
      return;
    }
    if (data.type === 'windowShown') {
      if ($('#pane-library')?.classList.contains('active')) {
        const meta = state.tabMeta[state.libTab];
        if (!meta?.loaded || meta.stale) {
          requestLibraryTab(state.libTab, { offset: 0, query: state.libFilter.trim() });
        }
      } else if ($('#pane-settings')?.classList.contains('active') && state.setTab === 'help') {
        const file = state.helpArticleFile || 'index.md';
        if (!state.helpArticleCache[file] && !state.helpLoading) {
          state.helpLoading = true;
          postToHost({ action: 'settings:loadHelpArticle', requestId: nextRequestId('set-help'), file });
        }
      }
      return;
    }
    if (!data.type.startsWith('library:') && !data.type.startsWith('engines:') && !data.type.startsWith('settings:')) return;

    switch (data.type) {
      case 'library:state': {
        const reqId = typeof data.requestId === 'string' ? data.requestId : '';
        const pendingLib = reqId ? pendingLibraryRequests.get(reqId) : null;
        if (reqId) pendingLibraryRequests.delete(reqId);

        const wasAddSuccess = Boolean(data.ok) && (pendingLib?.kind === 'add-gl' || reqId.startsWith('lib-add-gl'));
        const wasUpdateSuccess = Boolean(data.ok) && (pendingLib?.kind === 'upd-gl' || reqId.startsWith('lib-upd-gl'));
        const wasGlossaryMutation = Boolean(data.ok) && (
          reqId.startsWith('lib-add-gl') || reqId.startsWith('lib-upd-gl') ||
          reqId.startsWith('lib-tog-gl') || reqId.startsWith('lib-del-gl') || reqId.startsWith('lib-imp-gl')
        );

        if (pendingLib?.kind === 'add-gl' || reqId.startsWith('lib-add-gl')) {
          state.addingGlossary = false;
          const submitBtn = $('#glossaryAddForm button[type="submit"]');
          if (submitBtn) submitBtn.disabled = false;
        }
        if (pendingLib?.kind === 'upd-gl' || reqId.startsWith('lib-upd-gl')) {
          state.savingGlossaryEdit = false;
        }
        if (pendingLib?.kind === 'load') {
          if (state.loadingMoreTab === pendingLib.tab) state.loadingMoreTab = null;
        }

        const includedTab = typeof data.includedTab === 'string' ? data.includedTab : 'all';
        const isAppend = Boolean(data.append || pendingLib?.append);
        const queryUsed = typeof data.query === 'string' ? data.query : (pendingLib?.query ?? '');

        state.libraryLoaded = true;
        if (includedTab === 'all' || includedTab === 'history') {
          const incoming = Array.isArray(data.history) ? data.history : [];
          if (isAppend && state.history.length > 0) {
            const seen = new Set(state.history.map((x) => x.id));
            state.history = [...state.history, ...incoming.filter((x) => !seen.has(x.id))];
          } else {
            state.history = incoming;
          }
          state.tabMeta.history = {
            loaded: true,
            stale: false,
            hasMore: Boolean(data.hasMore),
            totalMatched: Number.isFinite(data.totalMatched) ? data.totalMatched : state.history.length,
            serverPaged: Boolean(data.hasMore) || Boolean(queryUsed) || (includedTab === 'history' && data.limit != null),
            query: queryUsed,
          };
        }
        if (includedTab === 'all' || includedTab === 'vocab') {
          const incoming = Array.isArray(data.vocab) ? data.vocab : [];
          if (isAppend && state.vocab.length > 0) {
            const seen = new Set(state.vocab.map((x) => x.id));
            state.vocab = [...state.vocab, ...incoming.filter((x) => !seen.has(x.id))];
          } else {
            state.vocab = incoming;
          }
          state.tabMeta.vocab = {
            loaded: true,
            stale: false,
            hasMore: Boolean(data.hasMore),
            totalMatched: Number.isFinite(data.totalMatched) ? data.totalMatched : state.vocab.length,
            serverPaged: Boolean(data.hasMore) || Boolean(queryUsed) || (includedTab === 'vocab' && data.limit != null),
            query: queryUsed,
          };
        }
        if (includedTab === 'all' || includedTab === 'glossary') {
          const incoming = Array.isArray(data.glossary) ? data.glossary : [];
          if (isAppend && state.glossary.length > 0) {
            const seen = new Set(state.glossary.map((x) => x.sourceTerm.toLowerCase()));
            state.glossary = [...state.glossary, ...incoming.filter((x) => !seen.has(x.sourceTerm.toLowerCase()))];
          } else {
            state.glossary = incoming;
          }
          state.tabMeta.glossary = {
            loaded: true,
            stale: false,
            hasMore: Boolean(data.hasMore),
            totalMatched: Number.isFinite(data.totalMatched) ? data.totalMatched : state.glossary.length,
            serverPaged: Boolean(data.hasMore) || Boolean(queryUsed) || (includedTab === 'glossary' && data.limit != null),
            query: queryUsed,
          };
        }

        rebuildLibraryMaps();
        state.counts = data.counts || { history: state.history.length, vocab: state.vocab.length, glossary: state.glossary.length };
        state.vocabularyReadOnly = Boolean(data.vocabularyReadOnly);
        state.vocabularyNotice = data.vocabularyNotice || null;
        state.historyEnabled = data.historyEnabled !== false;
        applyUndoTicket(data);

        if (wasAddSuccess) {
          const srcInp = $('#glNewSrc');
          const tgtInp = $('#glNewTgt');
          const scopeSel = $('#glNewScope');
          if (srcInp) srcInp.value = '';
          if (tgtInp) { tgtInp.value = ''; tgtInp.disabled = false; tgtInp.required = true; }
          if (scopeSel) {
            scopeSel.value = '全引擎';
            window.PopGlotSyncCustomSelect?.('glNewScopeWrap', scopeSel, { bordered: true });
          }
          srcInp?.focus();
        }
        if (wasUpdateSuccess) {
          state.editingGlossarySource = null;
          state.glossaryEditDraft = null;
        }

        renderLibrary();
        if (wasGlossaryMutation) {
          document.dispatchEvent(new CustomEvent('popglot:glossary-changed', { bubbles: true }));
        }
        if (data.message && (!data.ok || !reqId.startsWith('lib-load'))) {
          showToast(data.message);
        }
        break;
      }

      case 'library:export':
        if (data.ok && typeof data.content === 'string') {
          copyToClipboard(data.content, `已复制 ${data.count} 条记录`);
        } else if (data.message) {
          showToast(data.message);
        }
        break;

      case 'library:fileResult':
        if (!data.cancelled && data.message) showToast(data.message);
        break;

      case 'library:error': {
        const reqId = typeof data.requestId === 'string' ? data.requestId : '';
        const pendingLib = reqId ? pendingLibraryRequests.get(reqId) : null;
        if (reqId) pendingLibraryRequests.delete(reqId);
        if (pendingLib?.kind === 'add-gl' || reqId.startsWith('lib-add-gl')) {
          state.addingGlossary = false;
          const submitBtn = $('#glossaryAddForm button[type="submit"]');
          if (submitBtn) submitBtn.disabled = false;
        }
        if (pendingLib?.kind === 'upd-gl' || reqId.startsWith('lib-upd-gl')) {
          state.savingGlossaryEdit = false;
        }
        if (pendingLib?.kind === 'load' && state.loadingMoreTab === pendingLib.tab) {
          state.loadingMoreTab = null;
        }
        if (data.message) showToast(data.message);
        renderLibrary();
        break;
      }

      case 'engines:models': {
        const vk = typeof data.viewKey === 'string' && data.viewKey ? data.viewKey : null;
        const reqId = typeof data.requestId === 'string' ? data.requestId : '';
        const isAutoLocal = reqId.startsWith('eng-models-auto');
        if (vk) state.fetchingModelsKeys.delete(vk);
        if (data.ok && vk && Array.isArray(data.models) && data.models.length > 0) {
          state.fetchedModelsByView[vk] = data.models;
          // Auto-open the themed model picker right after manual fetch so user sees models immediately.
          if (!isAutoLocal && vk === state.ehView) {
            state.modelDropdownOpenView = vk;
            state.modelDropdownFilter = '';
          }
          // Auto-select the first discovered local model if user hasn't customized one yet.
          if (isAutoLocal && vk.startsWith('new:')) {
            state.autoDiscoveredModelByView[vk] = data.models[0];
            const curDraft = state.profileDrafts[vk];
            if (curDraft && (!curDraft.textModel || SUGGESTED_MODELS_BY_BRAND[vk.slice(4)]?.includes(curDraft.textModel))) {
              curDraft.textModel = data.models[0];
            }
          }
        }
        if (data.message && !isAutoLocal) showToast(data.message);
        if (vk && vk === state.ehView) renderEngines();
        break;
      }

      case 'engines:assessment': {
        const cap = data.capability || null;
        const reqId = typeof data.requestId === 'string' ? data.requestId : '';
        const vk = typeof data.viewKey === 'string' && data.viewKey ? data.viewKey : null;
        if (!vk || !cap) break;
        const latestReqId = latestAssessRequestByView.get(vk);
        if (reqId && latestReqId && reqId !== latestReqId) {
          break;
        }
        state.assessmentByView[vk] = cap;
        if (vk === state.ehView) {
          applyAssessmentToDom(cap, vk);
        }
        break;
      }

      case 'engines:test-result': {
        const reqId = typeof data.requestId === 'string' ? data.requestId : '';
        const trackedKey = reqId && pendingTestRequests.has(reqId) ? pendingTestRequests.get(reqId) : null;
        const quickEnable = reqId && pendingQuickEnableByTestReq.has(reqId) ? pendingQuickEnableByTestReq.get(reqId) : null;
        if (reqId) {
          pendingTestRequests.delete(reqId);
          pendingQuickEnableByTestReq.delete(reqId);
        }
        if (trackedKey) {
          state.testingKeys.delete(trackedKey);
        } else if (!reqId) {
          state.testingKeys.clear();
        }
        state.testingKey = state.testingKeys.size > 0 ? [...state.testingKeys][0] : null;
        const key = trackedKey || (state.ehView?.startsWith('free:') || state.ehView?.startsWith('custom:') || state.ehView?.startsWith('new-custom:') ? state.ehView : data.id ? `profile:${data.id}` : state.ehView);
        const msgObj = {
          key,
          ok: Boolean(data.ok),
          text: data.ok ? (data.latencyMs != null ? `${data.latencyMs}ms` : '连通') : (data.message || '未通过'),
          detail: data.detail || data.message || null,
        };
        if (key) state.testFeedbackByKey[key] = msgObj;
        state.lastTestMessage = msgObj;
        if (quickEnable && data.ok) {
          const saveReqId = nextRequestId('eng-save');
          pendingEngineSaves.set(saveReqId, { viewKey: quickEnable.viewKey, type: 'profile' });
          state.saving = true;
          delete state.formErrorsByView[quickEnable.viewKey];
          showToast(data.latencyMs != null ? `连通 (${data.latencyMs}ms)，正在设为默认引擎…` : '连通，正在设为默认引擎…');
          if (!postToHost({ action: 'engines:saveProfile', requestId: saveReqId, ...quickEnable.draft, makePrimary: true })) {
            pendingEngineSaves.delete(saveReqId);
            state.saving = pendingEngineSaves.size > 0;
          }
          renderEngines();
          break;
        }
        if (data.message) showToast(data.message);
        renderEngines();
        break;
      }

      case 'engines:state': {
        const reqId = typeof data.requestId === 'string' ? data.requestId : '';
        const pendingSave = reqId ? pendingEngineSaves.get(reqId) : null;
        if (reqId) pendingEngineSaves.delete(reqId);
        const pendingTestStateKey = reqId ? pendingTestStateRequests.get(reqId) : null;
        if (reqId) pendingTestStateRequests.delete(reqId);
        const isTestResponse = Boolean(pendingTestStateKey) || reqId.startsWith('eng-test') || reqId.startsWith('eng-cust-test') || reqId.startsWith('eng-free-probe');
        const hasNewerCompSave = pendingSave?.type === 'comparison' &&
          [...pendingEngineSaves.values()].some((p) => p.type === 'comparison' && p.seq > pendingSave.seq);

        state.enginesLoaded = true;
        state.saving = [...pendingEngineSaves.values()].some((p) => p.type !== 'comparison');
        state.templates = Array.isArray(data.templates) ? data.templates : [];
        state.customApiPresets = Array.isArray(data.customApiPresets) ? data.customApiPresets : [];
        state.profiles = Array.isArray(data.profiles) ? data.profiles : [];
        state.freeRoutes = Array.isArray(data.freeRoutes) ? data.freeRoutes : [];
        state.customApis = Array.isArray(data.customApis) ? data.customApis : [];
        if (!(hasNewerCompSave && data.ok)) {
          state.comparison = data.comparison || (pendingSave?.type === 'comparison' && !data.ok ? pendingSave.prevComparison : null);
        }
        state.tray = data.tray || null;
        state.legacyCredentialNotice = typeof data.legacyCredentialNotice === 'string' && data.legacyCredentialNotice
          ? data.legacyCredentialNotice
          : null;

        const originView = pendingSave?.viewKey || null;

        if (!data.ok && data.message) {
          if (!isTestResponse) {
            const targetView = originView || state.ehView;
            if (targetView) state.formErrorsByView[targetView] = data.message;
            state.formError = data.message;
          }
        } else if (!isTestResponse) {
          if (originView) {
            delete state.formErrorsByView[originView];
          }
          state.formError = null;
          if (data.ok && pendingSave?.type === 'delete' && pendingSave.profileId) {
            delete state.profileDrafts[`profile:${pendingSave.profileId}`];
            delete state.assessmentByView[`profile:${pendingSave.profileId}`];
            latestAssessRequestByView.delete(`profile:${pendingSave.profileId}`);
          }
          if (data.ok && pendingSave?.type === 'delete-custom' && pendingSave.customId) {
            delete state.customDrafts[`custom:${pendingSave.customId}`];
          }
          if (data.ok && (pendingSave?.type === 'profile' || reqId.startsWith('eng-save'))) {
            const draftKey = originView || state.ehView;
            if (draftKey) {
              delete state.profileDrafts[draftKey];
              delete state.assessmentByView[draftKey];
              latestAssessRequestByView.delete(draftKey);
            }
            const affectedId = typeof data.affectedId === 'string' && data.affectedId ? data.affectedId : null;
            if (affectedId) {
              delete state.profileDrafts[`profile:${affectedId}`];
              delete state.assessmentByView[`profile:${affectedId}`];
              latestAssessRequestByView.delete(`profile:${affectedId}`);
            }
            if (draftKey?.startsWith('new:') && state.ehView === draftKey && state.profiles.length > 0) {
              const target = (affectedId && state.profiles.find((p) => p.id === affectedId)) || state.profiles[state.profiles.length - 1];
              state.ehView = `profile:${target.id}`;
              state.draftPreset = null;
            }
          }
          if (data.ok && (pendingSave?.type === 'custom' || reqId.startsWith('eng-cust-save'))) {
            const draftKey = originView || state.ehView;
            if (draftKey) delete state.customDrafts[draftKey];
            const affectedId = typeof data.affectedId === 'string' && data.affectedId ? data.affectedId : null;
            if (affectedId) delete state.customDrafts[`custom:${affectedId}`];
            if (draftKey?.startsWith('new-custom:') && state.ehView === draftKey && state.customApis.length > 0) {
              const target = (affectedId && state.customApis.find((c) => c.id === affectedId)) || state.customApis[state.customApis.length - 1];
              state.ehView = `custom:${target.id}`;
              state.draftCustomPreset = null;
            }
          }
        }

        const isOnComparison = state.ehView === 'comparison' && Boolean($('#ehCompSelected'));
        const comparisonMatchesDom = isOnComparison &&
          data.ok &&
          !isTestResponse &&
          !$('#ehContent .le-form-msg.is-error') &&
          comparisonSignature(state.comparison) === comparisonDomSig;

        if (!(hasNewerCompSave && data.ok) && !comparisonMatchesDom) {
          renderEngines();
          if (state.ehView === 'comparison' && $('#pane-engines')?.classList.contains('active') &&
              Number.isInteger(pendingSave?.focusIndex)) {
            $(`[data-comp-grip="${pendingSave.focusIndex}"]`)?.focus();
          }
        }
        if (data.ok && !reqId.startsWith('eng-load') && !isTestResponse) {
          document.dispatchEvent(new CustomEvent('popglot:engines-changed', { bubbles: true }));
        }
        if (data.message && !isTestResponse && (!data.ok || !reqId.startsWith('eng-load'))) {
          showToast(data.message);
        }
        break;
      }

      case 'engines:error': {
        const reqId = typeof data.requestId === 'string' ? data.requestId : '';
        const pendingSave = reqId ? pendingEngineSaves.get(reqId) : null;
        if (reqId) pendingEngineSaves.delete(reqId);
        const testView = reqId ? pendingTestRequests.get(reqId) : null;
        if (reqId) {
          pendingTestRequests.delete(reqId);
          pendingTestStateRequests.delete(reqId);
          pendingQuickEnableByTestReq.delete(reqId);
        }
        if (testView) state.testingKeys.delete(testView);
        state.saving = [...pendingEngineSaves.values()].some((p) => p.type !== 'comparison');
        state.testingKey = state.testingKeys.size > 0 ? [...state.testingKeys][0] : null;
        const hasNewerCompSave = pendingSave?.type === 'comparison' &&
          [...pendingEngineSaves.values()].some((p) => p.type === 'comparison' && p.seq > pendingSave.seq);
        if (pendingSave?.type === 'comparison' && pendingSave.prevComparison && !hasNewerCompSave) {
          state.comparison = pendingSave.prevComparison;
        }
        const originView = pendingSave?.viewKey || testView || state.ehView;
        if (data.message) {
          if (originView) state.formErrorsByView[originView] = data.message;
          state.formError = data.message;
          showToast(data.message);
        }
        if (!hasNewerCompSave) {
          renderEngines();
        }
        break;
      }

      case 'settings:backupPreview': {
        const reqId = typeof data.requestId === 'string' ? data.requestId : '';
        if (reqId) pendingSettingsRequests.delete(reqId);
        state.backupBusy = false;
        if (data.ok) {
          state.backupPreview = data;
          state.backupError = null;
        } else {
          state.backupPreview = null;
          state.backupError = data.message || '备份校验失败';
          showToast(state.backupError);
        }
        renderSettings();
        break;
      }

      case 'settings:backupCancelled': {
        const reqId = typeof data.requestId === 'string' ? data.requestId : '';
        if (reqId) pendingSettingsRequests.delete(reqId);
        state.backupBusy = false;
        state.backupPreview = null;
        renderSettings();
        break;
      }

      case 'settings:updateResult': {
        const reqId = typeof data.requestId === 'string' ? data.requestId : '';
        if (reqId) pendingSettingsRequests.delete(reqId);
        state.checkingUpdate = false;
        const ok = data.ok !== false && !data.error;
        const rawVer = data.latestVersion || data.version || '';
        const cleanVer = String(rawVer).replace(/^v/i, '');
        const upToDate = typeof data.upToDate === 'boolean'
          ? data.upToDate
          : (typeof data.hasUpdate === 'boolean' ? !data.hasUpdate : !cleanVer);
        const releaseUrl = data.releaseUrl || data.url || '';
        const message = data.message || data.error || '';
        state.updateCheckResult = {
          ok,
          upToDate,
          latestVersion: cleanVer,
          releaseUrl,
          message,
        };
        renderSettings();
        if (!ok) {
          showToast(message || '检查更新失败');
        } else if (!upToDate && cleanVer) {
          showToast(`发现新版本 v${cleanVer}`);
        } else {
          showToast(message || '已是最新版本');
        }
        break;
      }

      case 'settings:helpArticle': {
        state.helpLoading = false;
        if (typeof data.file === 'string' && data.file) {
          state.helpArticleCache[data.file] = {
            title: data.title || '',
            markdown: data.markdown || '',
            ok: Boolean(data.ok),
          };
        }
        if (state.setTab === 'help') renderSettings();
        break;
      }

      case 'settings:state': {
        const reqId = typeof data.requestId === 'string' ? data.requestId : '';
        const pendingSet = reqId ? pendingSettingsRequests.get(reqId) : null;
        if (reqId) pendingSettingsRequests.delete(reqId);

        state.settingsLoaded = true;
        state.settingsData = data;

        if (pendingSet?.kind === 'proxy' || pendingSet?.kind === 'proxy-url' || reqId.startsWith('set-prx')) {
          state.savingProxy = false;
          if (data.ok) {
            state.proxyModeDraft = null;
            state.proxyUrlDraft = null;
            state.proxyError = null;
          } else {
            state.proxyModeDraft = 'custom';
            state.proxyError = data.message || '代理设置保存失败';
          }
        } else if (pendingSet?.kind === 'hotkey' || pendingSet?.kind === 'hotkey-reset' || reqId.startsWith('set-hk')) {
          state.hotkeyError = data.ok ? null : (data.message || '快捷键设置未生效');
        } else if (pendingSet?.kind === 'prompt-save' || reqId === pendingPromptSaveRequestId || reqId.startsWith('set-prm-save')) {
          state.savingPrompt = false;
          if (!reqId || reqId === pendingPromptSaveRequestId || pendingSet?.kind === 'prompt-save') {
            pendingPromptSaveRequestId = null;
            if (data.ok) {
              state.addingPrompt = false;
              state.promptDraft = null;
              state.promptError = null;
            } else {
              state.addingPrompt = true;
              state.promptError = data.message || '保存风格模板失败';
            }
          }
        } else if (pendingSet?.kind === 'privacy' || reqId.startsWith('set-priv')) {
          state.privacyError = data.ok ? null : (data.message || '保存隐私设置失败');
        } else if (pendingSet?.kind === 'check-update' || reqId.startsWith('set-upd')) {
          state.checkingUpdate = false;
          if (!data.ok) {
            state.updateCheckResult = { ok: false, upToDate: true, latestVersion: '', releaseUrl: '', message: data.message || '检查更新失败' };
          }
        } else if (pendingSet?.kind === 'backup-export' || pendingSet?.kind === 'backup-preview' || pendingSet?.kind === 'backup-import' || reqId.startsWith('set-bk')) {
          state.backupBusy = false;
          if (data.ok) {
            state.backupPreview = null;
            state.backupError = null;
          } else {
            state.backupPreview = null;
            state.backupError = data.message || '备份操作失败';
          }
        }

        renderSettings();
        if (data.message && (!data.ok || !reqId.startsWith('set-load'))) {
          showToast(data.message);
        }
        break;
      }
    }
  }

  function onSurfaceNavigated(event) {
    if (!event || handledSurfaceEvents.has(event)) return;
    handledSurfaceEvents.add(event);
    const surface = event.detail;
    if (state.recordingSlot && surface !== 'settings') {
      stopRecordingHotkey();
    }
    if (surface === 'library') {
      state.tabMeta.history.stale = true;
      state.tabMeta.vocab.stale = true;
      state.tabMeta.glossary.stale = true;
      requestLibraryTab(state.libTab, { offset: 0, query: state.libFilter.trim() });
    } else if (surface === 'engines') {
      postToHost({ action: 'engines:load', requestId: nextRequestId('eng-load') });
    } else if (surface === 'settings') {
      postToHost({ action: 'settings:load', requestId: nextRequestId('set-load') });
    }
  }

  function applyEnginesNavigation(detail) {
    const view = typeof detail === 'string' ? detail : (detail && typeof detail.view === 'string' ? detail.view : '');
    if (!view) return false;

    const customApiDraft = detail && typeof detail === 'object' ? detail.customApiDraft : null;
    state.ehView = view;
    state.draftPreset = null;
    state.draftCustomPreset = null;
    state.formError = null;
    state.confirmDeleteProfileId = null;
    state.confirmDeleteCustomId = null;

    if (view.startsWith('new-custom:') && customApiDraft && typeof customApiDraft === 'object') {
      delete state.customDrafts[view];
      const presetId = view.slice(11);
      const basePreset = findCustomPreset(presetId);
      state.draftCustomPreset = { ...basePreset, brandKey: customApiDraft.brandKey || basePreset.brandKey || 'custom' };
      state.customDrafts[view] = {
        id: null,
        name: customApiDraft.name || basePreset.name || '自定义翻译 API',
        endpoint: customApiDraft.endpoint ?? basePreset.endpoint ?? '',
        requestTemplate: customApiDraft.requestTemplate || basePreset.requestTemplate || '',
        responsePointer: customApiDraft.responsePointer || basePreset.responsePointer || '/translatedText',
        apiKeyHeader: customApiDraft.apiKeyHeader || basePreset.apiKeyHeader || 'Authorization',
        apiKeyPrefix: customApiDraft.apiKeyPrefix ?? basePreset.apiKeyPrefix ?? 'Bearer ',
        apiKey: '',
        clearKey: false,
        isEnabled: customApiDraft.isEnabled !== false,
        detailsOpen: true,
      };
    }
    return true;
  }

  function init() {
    initLibraryDom();
    initEnginesDom();
    initSettingsDom();

    host?.addEventListener('message', handleHostMessage);
    document.addEventListener('popglot:surface', onSurfaceNavigated);
    window.addEventListener('popglot:surface', onSurfaceNavigated);

    document.addEventListener('popglot:engines-view', (e) => {
      window.__popglotPendingEnginesNav = null;
      if (applyEnginesNavigation(e.detail)) renderEngines();
    });

    document.addEventListener('popglot:settings-tab', (e) => {
      window.__popglotPendingSettingsTab = null;
      if (typeof e.detail === 'string' && e.detail) {
        state.setTab = e.detail;
        renderSettings();
      }
    });

    if (window.__popglotPendingEnginesNav) {
      const pending = window.__popglotPendingEnginesNav;
      window.__popglotPendingEnginesNav = null;
      applyEnginesNavigation(pending);
    }
    if (window.__popglotPendingSettingsTab) {
      state.setTab = window.__popglotPendingSettingsTab;
      window.__popglotPendingSettingsTab = null;
    }

    renderLibrary();
    renderEngines();
    renderSettings();

    if ($('#pane-library')?.classList.contains('active')) {
      requestLibraryTab(state.libTab, { offset: 0, query: state.libFilter.trim() });
    } else if ($('#pane-engines')?.classList.contains('active')) {
      postToHost({ action: 'engines:load', requestId: nextRequestId('eng-load') });
    } else if ($('#pane-settings')?.classList.contains('active')) {
      postToHost({ action: 'settings:load', requestId: nextRequestId('set-load') });
    }
  }

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', init);
  } else {
    init();
  }
})();
