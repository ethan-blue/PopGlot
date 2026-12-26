'use strict';

(() => {
  const UI = window.PopGlotTextSurfaces;
  UI.injectSvgSprite();

  const $ = (id) => document.getElementById(id);

  const rootEl = $('qsRoot');
  const qsBar = $('qsBar');
  const engineBtn = $('qsEngineBtn');
  const qsInput = $('qsInput');
  const clearBtn = $('qsClearBtn');
  const langDirBtn = $('qsLangDirBtn');
  const enterBtn = $('qsEnterBtn');
  const modeBtn = $('qsModeBtn');
  const pinBtn = $('qsPinBtn');
  const closeBtn = $('qsCloseBtn');
  const progressBar = $('qsProgressBar');

  const expandedBar = $('qsExpandedBar');
  const expSrcLangBtn = $('qsExpSrcLangBtn');
  const expSwapBtn = $('qsExpSwapBtn');
  const expTgtLangBtn = $('qsExpTgtLangBtn');
  const styleBtn = $('qsStyleBtn');
  const copySourceBtn = $('qsCopySourceBtn');
  const openMainBtn = $('qsOpenMainBtn');
  const settingsBtn = $('qsSettingsBtn');

  const qsBody = $('qsBody');
  const liveBar = $('qsLiveBar');
  const enableAiLiveBtn = $('qsEnableAiLiveBtn');

  clearBtn.appendChild(UI.svgIcon('ic-clear', 14));
  enterBtn.appendChild(UI.svgIcon('ic-enter', 13));
  modeBtn.appendChild(UI.svgIcon('ic-expand', 13));
  pinBtn.appendChild(UI.svgIcon('ic-pin', 13));
  closeBtn.appendChild(UI.svgIcon('ic-close', 13));
  styleBtn.appendChild(UI.svgIcon('ic-sliders', 13));
  copySourceBtn.appendChild(UI.svgIcon('ic-copy', 13));
  openMainBtn.appendChild(UI.svgIcon('ic-ext', 13));
  settingsBtn.appendChild(UI.svgIcon('ic-gear', 13));

  UI.wireDragBar(qsBar);
  qsBar.addEventListener('dblclick', (e) => {
    if (e.target.closest('button, input, textarea, select, a, [role="button"]')) return;
    UI.postToHost({ type: 'toggleWindowMode' });
  });

  let currentSnapshot = null;
  let revealFrame = 0;

  function receiveSnapshot(msg) {
    // Only chrome survives omission. Session fields (including cleared errors)
    // belong exclusively to this snapshot.
    const snap = {
      routeMenu: currentSnapshot?.routeMenu,
      styleMenu: currentSnapshot?.styleMenu,
      languageMenu: currentSnapshot?.languageMenu,
      hotkeys: currentSnapshot?.hotkeys,
      ...msg,
    };
    renderSnapshot(snap);
    if (msg.revealSeq != null) {
      if (revealFrame) cancelAnimationFrame(revealFrame);
      const height = Math.ceil(rootEl.getBoundingClientRect().height);
      revealFrame = requestAnimationFrame(() => {
        revealFrame = 0;
        UI.postToHost({ type: 'revealReady', seq: msg.revealSeq, height });
        // A timeout can beat this acknowledgement. Let ordinary layout recover
        // the measured height even if an earlier report was ignored while cloaked.
        lastReportedHeight = 0;
        scheduleLayoutHeight();
      });
    }
  }
  let lastBodyContentKey = '';
  let bodyActionRefs = null;

  function autoResizeInput() {
    qsInput.style.height = 'auto';
    const next = Math.min(80, Math.max(24, qsInput.scrollHeight));
    qsInput.style.height = `${next}px`;
  }

  let lastReportedHeight = 0;
  let popoverMinHeight = 0;
  let layoutRafId = 0;
  function reportLayoutHeight() {
    if (!UI.IS_WPF_HOST || currentSnapshot?.mode === 'expanded') return;
    const rect = rootEl.getBoundingClientRect();
    const h = Math.max(Math.ceil(rect.height), popoverMinHeight);
    if (h > 0 && h !== lastReportedHeight) {
      lastReportedHeight = h;
      UI.postToHost({ type: 'layoutHeight', height: h });
    }
  }

  function scheduleLayoutHeight() {
    if (!UI.IS_WPF_HOST || currentSnapshot?.mode === 'expanded' || layoutRafId) return;
    layoutRafId = requestAnimationFrame(() => {
      layoutRafId = 0;
      reportLayoutHeight();
    });
  }

  const popovers = UI.createPopoverManager({
    maxSurfaceHeight: () => (currentSnapshot?.mode === 'expanded'
      ? Math.max(window.innerHeight || 480, 320)
      : 380),
    onHeightNeedChange: (needed) => {
      popoverMinHeight = needed > 0 ? needed : 0;
      reportLayoutHeight();
    },
    onOpenChange: (open) => {
      UI.postToHost({ type: 'popoverState', open: Boolean(open) });
    },
  });

  function openRoutePopover() {
    if (engineBtn.disabled) return;
    const routeMenu = currentSnapshot?.routeMenu;
    if (!routeMenu) {
      UI.postToHost({ type: 'openRouteMenu', rect: UI.elementRectPayload(engineBtn) });
      return;
    }
    popovers.open({
      kind: 'route',
      anchorEl: engineBtn,
      ariaLabel: '选择查词引擎',
      minWidth: 214,
      maxWidth: 286,
      buildContent: (menuEl, close) => {
        UI.populateRoutePopover(menuEl, routeMenu, {
          onSelectRoute: (item) => {
            close(false);
            if (!item.active) {
              UI.postToHost({ type: 'selectRoute', kind: item.kind, id: item.id });
            }
            qsInput.focus();
          },
          onManageEngines: () => {
            close(false);
            UI.postToHost({ type: 'openSettings', page: 'Provider' });
          },
        });
      },
    });
  }

  function openStylePopover() {
    if (currentSnapshot?.mode !== 'expanded' || styleBtn.hidden || styleBtn.disabled) return;
    const styleMenu = currentSnapshot?.styleMenu;
    if (!styleMenu) {
      UI.postToHost({ type: 'openStyleMenu', rect: UI.elementRectPayload(styleBtn) });
      return;
    }
    popovers.open({
      kind: 'style',
      anchorEl: styleBtn,
      ariaLabel: '选择译文风格',
      minWidth: 168,
      maxWidth: 248,
      buildContent: (menuEl, close) => {
        UI.populateStylePopover(menuEl, styleMenu, {
          onSelectStyle: (item) => {
            close(false);
            if (!item.active) {
              UI.postToHost({ type: 'selectStyle', templateId: item.id });
            }
            qsInput.focus();
          },
          onManageStyles: () => {
            close(false);
            UI.postToHost({ type: 'openSettings', page: 'Prompt' });
          },
        });
      },
    });
  }

  function openLanguagePopover(isSource) {
    const anchorEl = isSource ? expSrcLangBtn : expTgtLangBtn;
    const options = isSource ? currentSnapshot?.languageMenu?.sources : currentSnapshot?.languageMenu?.targets;
    if (!Array.isArray(options) || options.length === 0) {
      UI.postToHost({ type: isSource ? 'openSourceLangMenu' : 'openTargetLangMenu', rect: UI.elementRectPayload(anchorEl) });
      return;
    }
    const currentTag = isSource ? currentSnapshot?.sourceLang?.tag : currentSnapshot?.targetLang?.tag;
    popovers.open({
      kind: isSource ? 'sourceLang' : 'targetLang',
      anchorEl,
      ariaLabel: isSource ? '选择源语言' : '选择目标语言',
      minWidth: 136,
      maxWidth: 190,
      buildContent: (menuEl, close) => {
        UI.populateLanguagePopover(menuEl, options, currentTag, {
          onSelectLanguage: (opt) => {
            close(false);
            UI.postToHost({ type: isSource ? 'setSourceLang' : 'setTargetLang', tag: opt.tag });
            qsInput.focus();
          },
        });
      },
    });
  }

  if (typeof ResizeObserver !== 'undefined') {
    const observer = new ResizeObserver(() => scheduleLayoutHeight());
    observer.observe(rootEl);
  }

  function renderSnapshot(snap) {
    currentSnapshot = snap;
    UI.applyTheme(snap.theme, snap.highContrast);

    const mode = snap.mode === 'expanded' ? 'expanded' : 'compact';
    document.documentElement.setAttribute('data-mode', mode);
    if (mode === 'expanded') {
      lastReportedHeight = 0;
    }

    const brandKey = String(snap.engineBrandKey || 'custom');
    if (engineBtn.dataset.brandKey !== brandKey) {
      engineBtn.dataset.brandKey = brandKey;
      engineBtn.replaceChildren(UI.svgIcon(UI.brandIconId(brandKey), 13));
    }
    engineBtn.title = snap.engineTooltip || `${snap.engineLabel || '模型'}（点击切换）`;
    engineBtn.disabled = Boolean(snap.routeBusy);

    const q = snap.query || '';
    if (document.activeElement !== qsInput && qsInput.value !== q) {
      qsInput.value = q;
      autoResizeInput();
    }

    clearBtn.hidden = q.length === 0;
    const hasText = q.trim().length > 0;
    enterBtn.disabled = !hasText;
    enterBtn.hidden = !hasText && mode === 'compact';
    enterBtn.setAttribute('aria-label', hasText ? '立即查询' : '立即查询（请先输入文本）');

    langDirBtn.hidden = mode === 'expanded';
    langDirBtn.textContent = snap.langBadgeText || '自动 → 简中';

    expandedBar.hidden = mode !== 'expanded';
    expSrcLangBtn.textContent = snap.sourceLang?.short || '自动';
    expTgtLangBtn.textContent = snap.targetLang?.short || '简中';
    const styleVisible = snap.styleMenu ? Boolean(snap.styleMenu.visible) : Boolean(snap.styleEnabled);
    const styleEnabled = snap.styleMenu ? Boolean(snap.styleMenu.enabled) : Boolean(snap.styleEnabled);
    styleBtn.hidden = !styleVisible;
    styleBtn.disabled = !styleVisible || !styleEnabled;
    styleBtn.title = snap.styleMenu?.tooltip || snap.styleTooltip || `译文风格：${snap.styleLabel || '准确'}`;
    if ((mode !== 'expanded' || !styleVisible) && popovers.isOpen('style')) {
      popovers.close(false);
    }

    const modeIcon = mode === 'expanded' ? 'ic-collapse' : 'ic-expand';
    if (modeBtn.dataset.modeIcon !== modeIcon) {
      modeBtn.dataset.modeIcon = modeIcon;
      modeBtn.replaceChildren(UI.svgIcon(modeIcon, 13));
    }
    modeBtn.title = mode === 'expanded' ? '小窗模式' : '大窗模式';
    modeBtn.setAttribute('aria-label', mode === 'expanded' ? '切换到小窗模式' : '切换到大窗模式');

    pinBtn.classList.toggle('active', Boolean(snap.pinned));
    pinBtn.setAttribute('aria-pressed', String(Boolean(snap.pinned)));
    pinBtn.setAttribute('aria-label', snap.pinned ? '取消固定查词栏' : '固定查词栏');

    progressBar.hidden = !snap.isProgressVisible;

    renderBody(snap);

    const f = snap.footer || {};
    liveBar.hidden = !f.showEnableAiLivePrompt;

    scheduleLayoutHeight();
  }

  function buildBodyContentKey(snap) {
    return JSON.stringify([
      snap.mode || 'compact',
      Boolean(snap.isResultVisible),
      Boolean(snap.isStreamLayerVisible),
      snap.isStreamLayerVisible ? '' : (snap.finalText || ''),
      snap.resultTitle || '',
      snap.dictionaryBadge || '',
      snap.phonetic || '',
      snap.structuredDict || null,
      snap.explanation || '',
      Boolean(snap.explanationExpanded),
      snap.error || null,
      Array.isArray(snap.recentWords) ? snap.recentWords : [],
      Array.isArray(snap.glossaryHits) ? snap.glossaryHits : [],
      Boolean(snap.isIncompleteBadgeVisible),
      snap.incompleteTone || '',
      snap.incompleteBadgeText || '',
    ]);
  }

  function syncBodyActionButtons(refs, snap) {
    if (!refs) return;
    if (refs.spkBtn) {
      refs.spkBtn.hidden = !snap.canSpeak;
      refs.spkBtn.classList.toggle('active', Boolean(snap.speaking));
      const spkTitle = snap.speaking ? '停止朗读' : '朗读';
      refs.spkBtn.title = spkTitle;
      refs.spkBtn.setAttribute('aria-label', spkTitle);
    }
    if (refs.starBtn) {
      if (refs.isPlainSingle) {
        refs.starBtn.hidden = !snap.canStar;
      } else {
        refs.starBtn.disabled = !snap.canStar;
      }
      refs.starBtn.classList.toggle('active', Boolean(snap.starred));
      const starTitle = snap.starred ? '取消收藏' : '收藏生词';
      refs.starBtn.title = starTitle;
      refs.starBtn.setAttribute('aria-label', starTitle);
      const starIcon = snap.starred ? 'ic-star-fill' : 'ic-star';
      if (refs.starBtn.dataset.icon !== starIcon) {
        refs.starBtn.dataset.icon = starIcon;
        refs.starBtn.replaceChildren(UI.svgIcon(starIcon, refs.isPlainSingle ? 13.5 : 14));
      }
    }
    if (refs.copyBtn) {
      refs.copyBtn.disabled = !snap.canCopy;
    }
  }

  function renderBody(snap) {
    const stickBottom = qsBody.scrollHeight - qsBody.clientHeight - qsBody.scrollTop <= 24;
    qsBody.classList.toggle('is-dimmed', Boolean(snap.isDimmingPreviousResult));

    const contentKey = buildBodyContentKey(snap);
    if (contentKey === lastBodyContentKey && bodyActionRefs) {
      if (snap.isStreamLayerVisible && bodyActionRefs.streamBox) {
        UI.updateStreamTextIncremental(bodyActionRefs.streamBox, snap.streamText || '');
        if (stickBottom) qsBody.scrollTop = qsBody.scrollHeight;
      }
      syncBodyActionButtons(bodyActionRefs, snap);
      return;
    }
    lastBodyContentKey = contentKey;
    bodyActionRefs = null;
    qsBody.replaceChildren();

    if (!snap.isResultVisible) {
      const chips = Array.isArray(snap.recentWords) ? snap.recentWords : [];
      if (chips.length > 0) {
        qsBody.hidden = false;
        const wrap = UI.el('div', 'qs-empty-wrap');
        const chipRow = UI.el('div', 'row qs-empty-chips');
        for (const word of chips) {
          const chip = UI.el('button', 'qs-chip', word);
          chip.type = 'button';
          chip.addEventListener('click', () => {
            qsInput.value = word;
            autoResizeInput();
            UI.postToHost({ type: 'pickRecent', word });
            qsInput.focus();
          });
          chipRow.appendChild(chip);
        }
        wrap.appendChild(chipRow);
        qsBody.appendChild(wrap);
      } else if (snap.mode === 'expanded') {
        qsBody.hidden = false;
        qsBody.appendChild(UI.el('div', 'dim', '输入词句后按 Enter 查询'));
      } else {
        qsBody.hidden = true;
      }
      return;
    }

    qsBody.hidden = false;
    const refs = { isPlainSingle: false, streamBox: null, spkBtn: null, starBtn: null, copyBtn: null };

    const isPlainSingle = !snap.structuredDict && !snap.phonetic && !snap.dictionaryBadge;
    if (isPlainSingle && !snap.error) {
      refs.isPlainSingle = true;
      const row = UI.el('div', 'row-between');
      row.style.alignItems = 'flex-start';
      row.style.gap = '10px';

      const textCol = UI.el('div', '');
      textCol.style.flex = '1';
      textCol.style.minWidth = '0';

      if (snap.isIncompleteBadgeVisible) {
        const cls = snap.incompleteTone === 'danger' ? 'qs-badge-pill qs-badge-danger' : 'qs-badge-pill qs-badge-warn';
        const badge = UI.el('span', cls, snap.incompleteBadgeText || '未完成');
        badge.style.marginBottom = '4px';
        badge.style.display = 'inline-flex';
        textCol.appendChild(badge);
      }

      if (snap.isStreamLayerVisible) {
        const streamBox = UI.el('div', 'trans-text md-stream');
        streamBox.style.fontSize = '14px';
        streamBox.textContent = snap.streamText || '';
        refs.streamBox = streamBox;
        textCol.appendChild(streamBox);
      } else if (snap.finalText) {
        const finalBox = UI.el('div', 'trans-text');
        finalBox.style.fontSize = '14px';
        UI.renderRichContent(finalBox, snap.finalText, true, snap.glossaryHits);
        textCol.appendChild(finalBox);
      }

      const actions = UI.el('div', 'row');
      actions.style.gap = '2px';
      actions.style.flexShrink = '0';

      const spk = UI.el('button', 'icon-btn icon-btn-sm');
      spk.type = 'button';
      spk.appendChild(UI.svgIcon('ic-spk', 13.5));
      spk.addEventListener('click', () => UI.postToHost({ type: 'speak' }));
      refs.spkBtn = spk;
      actions.appendChild(spk);

      const starBtn = UI.el('button', 'icon-btn icon-btn-sm');
      starBtn.type = 'button';
      starBtn.dataset.icon = snap.starred ? 'ic-star-fill' : 'ic-star';
      starBtn.appendChild(UI.svgIcon(starBtn.dataset.icon, 13.5));
      starBtn.addEventListener('click', () => UI.postToHost({ type: 'toggleStar' }));
      refs.starBtn = starBtn;
      actions.appendChild(starBtn);

      const copyBtn = UI.el('button', 'icon-btn icon-btn-sm');
      copyBtn.type = 'button';
      copyBtn.title = '复制译文';
      copyBtn.setAttribute('aria-label', '复制译文');
      copyBtn.appendChild(UI.svgIcon('ic-copy', 13.5));
      copyBtn.addEventListener('click', () => UI.postToHost({ type: 'copyResult' }));
      refs.copyBtn = copyBtn;
      actions.appendChild(copyBtn);

      row.append(textCol, actions);
      qsBody.appendChild(row);
    } else {
      const headRow = UI.el('div', 'row-between');
      const headLeft = UI.el('div', 'row');
      headLeft.style.flexWrap = 'wrap';

      const titleText = snap.resultTitle || snap.query || '';
      if (titleText) {
        headLeft.appendChild(UI.el('strong', 'qs-word-title', titleText));
      }
      const inlinePhonetic = snap.structuredDict?.phoneticLine || (snap.phonetic ? `[${snap.phonetic}]` : '');
      if (inlinePhonetic) {
        headLeft.appendChild(UI.el('span', 'mono muted qs-phonetic', inlinePhonetic));
      }
      const spk = UI.el('button', 'icon-btn icon-btn-sm');
      spk.type = 'button';
      spk.appendChild(UI.svgIcon('ic-spk', 13.5));
      spk.addEventListener('click', () => UI.postToHost({ type: 'speak' }));
      refs.spkBtn = spk;
      headLeft.appendChild(spk);

      if (snap.isIncompleteBadgeVisible) {
        const cls = snap.incompleteTone === 'danger' ? 'qs-badge-pill qs-badge-danger' : 'qs-badge-pill qs-badge-warn';
        headLeft.appendChild(UI.el('span', cls, snap.incompleteBadgeText || '未完成'));
      }

      const headRight = UI.el('div', 'row');
      headRight.style.gap = '2px';
      const starBtn = UI.el('button', 'icon-btn icon-btn-sm');
      starBtn.type = 'button';
      starBtn.dataset.icon = snap.starred ? 'ic-star-fill' : 'ic-star';
      starBtn.appendChild(UI.svgIcon(starBtn.dataset.icon, 14));
      starBtn.addEventListener('click', () => UI.postToHost({ type: 'toggleStar' }));
      refs.starBtn = starBtn;

      const copyBtn = UI.el('button', 'icon-btn icon-btn-sm');
      copyBtn.type = 'button';
      copyBtn.title = '复制译文';
      copyBtn.setAttribute('aria-label', '复制译文');
      copyBtn.appendChild(UI.svgIcon('ic-copy', 13.5));
      copyBtn.addEventListener('click', () => UI.postToHost({ type: 'copyResult' }));
      refs.copyBtn = copyBtn;

      headRight.append(starBtn, copyBtn);
      headRow.append(headLeft, headRight);
      qsBody.appendChild(headRow);

      if (snap.isStreamLayerVisible) {
        const streamBox = UI.el('div', 'trans-text md-stream');
        streamBox.textContent = snap.streamText || '';
        refs.streamBox = streamBox;
        qsBody.appendChild(streamBox);
      } else if (snap.structuredDict) {
        const dict = snap.structuredDict;
        if (Array.isArray(dict.senses) && dict.senses.length > 0) {
          const sensesEl = UI.el('div', 'qs-senses');
          for (const s of dict.senses) {
            const row = UI.el('div', 'qs-sense-row');
            row.appendChild(UI.el('span', 'qs-pos', s.pos));
            const defSpan = document.createElement('span');
            UI.renderInlineMarkdown(defSpan, s.meaning, snap.glossaryHits);
            defSpan.className = '';
            row.appendChild(defSpan);
            sensesEl.appendChild(row);
          }
          qsBody.appendChild(sensesEl);
        }
        if (dict.formsLine) {
          qsBody.appendChild(UI.el('div', 'mono dim qs-forms', dict.formsLine));
        }
        if (Array.isArray(dict.examples) && dict.examples.length > 0) {
          const exList = UI.el('div', 'qs-examples');
          for (const ex of dict.examples) {
            const exCard = UI.el('div', 'qs-example');
            exCard.appendChild(UI.el('div', 'qs-example-en', ex.source));
            if (ex.target) {
              exCard.appendChild(UI.el('div', 'muted qs-example-zh', ex.target));
            }
            exList.appendChild(exCard);
          }
          qsBody.appendChild(exList);
        }
      } else if (snap.finalText) {
        const finalBox = UI.el('div', 'trans-text');
        UI.renderRichContent(finalBox, snap.finalText, true, snap.glossaryHits);
        qsBody.appendChild(finalBox);
      }
    }

    syncBodyActionButtons(refs, snap);
    bodyActionRefs = refs;

    if (snap.explanation) {
      if (snap.mode === 'compact') {
        const toggleBtn = UI.el('button', 'btn btn-xs', snap.explanationExpanded ? '收起释义 ▴' : '释义 ▾');
        toggleBtn.type = 'button';
        toggleBtn.style.alignSelf = 'flex-start';
        toggleBtn.addEventListener('click', () => UI.postToHost({ type: 'toggleExplanation' }));
        qsBody.appendChild(toggleBtn);
        if (snap.explanationExpanded) {
          const noteEl = UI.el('div', 'inline-note');
          UI.renderRichContent(noteEl, snap.explanation, true, snap.glossaryHits);
          qsBody.appendChild(noteEl);
        }
      } else {
        const noteEl = UI.el('div', 'inline-note');
        UI.renderRichContent(noteEl, snap.explanation, true, snap.glossaryHits);
        qsBody.appendChild(noteEl);
      }
    }

    if (snap.error && snap.error.title) {
      const fullErr = [snap.error.title, snap.error.detail].filter(Boolean).join(' · ');
      const shortTitle = /超时|timed?\s*out/i.test(fullErr) ? '连接超时'
        : /429|限流|rate\s*limit|受限|额度/i.test(fullErr) ? '请求受限'
        : /401|403|api\s*key|密钥|鉴权/i.test(fullErr) ? '密钥无效'
        : /混合文本|无法可靠判断|原文语言/i.test(fullErr) ? '需指定源语言'
        : /离线|未启用/i.test(fullErr) ? '离线已拦截'
        : /网络|连接|dns|ssl|tls/i.test(fullErr) ? '网络失败'
        : '翻译失败';
      const errCard = UI.el('div', 'qs-error-card qs-error-compact');
      const head = UI.el('div', 'fp-err-head');
      head.appendChild(UI.el('div', 'qs-error-title', shortTitle));
      const actions = UI.el('div', 'row');
      const retryBtn = UI.el('button', 'btn btn-xs', '重试');
      retryBtn.type = 'button';
      retryBtn.addEventListener('click', () => UI.postToHost({ type: 'retry' }));
      const setBtn = UI.el('button', 'btn btn-xs', '换引擎');
      setBtn.type = 'button';
      setBtn.addEventListener('click', () => UI.postToHost({ type: 'openSettings', page: 'Provider' }));
      actions.append(retryBtn, setBtn);
      head.appendChild(actions);
      errCard.appendChild(head);
      if (fullErr && fullErr !== shortTitle) {
        const det = UI.el('details', 'fp-err-details');
        det.appendChild(UI.el('summary', '', '详情'));
        det.appendChild(UI.el('div', 'fp-err-detail-body', fullErr));
        errCard.appendChild(det);
      }
      qsBody.appendChild(errCard);
    }

    if (snap.isStreamLayerVisible && stickBottom) {
      qsBody.scrollTop = qsBody.scrollHeight;
    }
  }

  engineBtn.addEventListener('click', (e) => {
    e.stopPropagation();
    openRoutePopover();
  });
  langDirBtn.addEventListener('click', () => UI.postToHost({ type: 'swapLang' }));
  enterBtn.addEventListener('click', () => UI.postToHost({ type: 'submitTranslate', text: qsInput.value }));
  clearBtn.addEventListener('click', () => {
    qsInput.value = '';
    autoResizeInput();
    UI.postToHost({ type: 'clearQuery' });
    qsInput.focus();
  });
  modeBtn.addEventListener('click', () => UI.postToHost({ type: 'toggleWindowMode' }));
  pinBtn.addEventListener('click', () => UI.postToHost({ type: 'togglePin' }));
  closeBtn.addEventListener('click', () => UI.postToHost({ type: 'closeWindow' }));

  expSrcLangBtn.addEventListener('click', (e) => {
    e.stopPropagation();
    openLanguagePopover(true);
  });
  expSwapBtn.addEventListener('click', () => UI.postToHost({ type: 'swapLang' }));
  expTgtLangBtn.addEventListener('click', (e) => {
    e.stopPropagation();
    openLanguagePopover(false);
  });
  styleBtn.addEventListener('click', (e) => {
    e.stopPropagation();
    openStylePopover();
  });
  copySourceBtn.addEventListener('click', () => UI.postToHost({ type: 'copySource' }));
  openMainBtn.addEventListener('click', () => UI.postToHost({ type: 'openInMain' }));
  settingsBtn.addEventListener('click', () => UI.postToHost({ type: 'openSettings', page: null }));
  enableAiLiveBtn.addEventListener('click', () => UI.postToHost({ type: 'enableAiLive' }));

  qsInput.addEventListener('input', (e) => {
    if (!e.isTrusted) return;
    autoResizeInput();
    const text = qsInput.value;
    const hasText = text.trim().length > 0;
    clearBtn.hidden = text.length === 0;
    enterBtn.disabled = !hasText;
    enterBtn.hidden = !hasText && currentSnapshot?.mode !== 'expanded';
    UI.postToHost({ type: 'queryInput', text, composing: UI.isImeComposing(e) });
    scheduleLayoutHeight();
  });

  qsInput.addEventListener('compositionend', () => {
    UI.postToHost({ type: 'queryInput', text: qsInput.value, composing: false });
  });

  document.addEventListener('keydown', (e) => {
    if (UI.isImeComposing(e)) return;
    if (e.key === 'Escape') {
      if (popovers.isOpen()) {
        e.preventDefault();
        popovers.close(true);
        return;
      }
      e.preventDefault();
      UI.postToHost({ type: 'escape' });
      return;
    }

    const action = UI.matchConfiguredHotkey(e, currentSnapshot?.hotkeys);
    if (action) {
      if (action === 'style' && currentSnapshot?.mode !== 'expanded') return;
      e.preventDefault();
      if (!e.repeat) {
        if (action === 'model') {
          openRoutePopover();
        } else if (action === 'style') {
          openStylePopover();
        } else if (action === 'clear') {
          qsInput.value = '';
          autoResizeInput();
          clearBtn.hidden = true;
          enterBtn.disabled = true;
          enterBtn.hidden = currentSnapshot?.mode !== 'expanded';
          UI.postToHost({ type: 'clearQuery' });
          qsInput.focus();
        } else if (action === 'translate') {
          UI.postToHost({ type: 'hotkey', action, text: qsInput.value });
        } else {
          UI.postToHost({ type: 'hotkey', action });
        }
      }
      return;
    }

    if (e.target === qsInput && e.key === 'Enter' && !e.shiftKey && !e.altKey && !e.metaKey) {
      e.preventDefault();
      if (!e.repeat) {
        UI.postToHost({ type: 'submitTranslate', text: qsInput.value });
      }
    }
  });

  let pendingStreamText = null;
  let streamDeltaRafId = 0;

  function flushPendingStreamDelta() {
    streamDeltaRafId = 0;
    if (pendingStreamText === null) return;
    const text = pendingStreamText;
    pendingStreamText = null;
    const streamBox = qsBody.querySelector('.md-stream');
    if (!streamBox) return;
    qsBody.hidden = false;
    const stickBottom = qsBody.scrollHeight - qsBody.clientHeight - qsBody.scrollTop <= 24;
    UI.updateStreamTextIncremental(streamBox, text);
    if (stickBottom) {
      qsBody.scrollTop = qsBody.scrollHeight;
    }
    scheduleLayoutHeight();
  }

  function applyStreamDelta(msg) {
    pendingStreamText = msg.text || '';
    if (!streamDeltaRafId) {
      streamDeltaRafId = requestAnimationFrame(flushPendingStreamDelta);
    }
    return true;
  }

  if (window.chrome?.webview) {
    window.chrome.webview.addEventListener('message', (event) => {
      const msg = event.data;
      if (!msg || typeof msg !== 'object') return;
      if (msg.type === 'snapshot') {
        if (streamDeltaRafId) {
          cancelAnimationFrame(streamDeltaRafId);
          streamDeltaRafId = 0;
        }
        pendingStreamText = null;
        receiveSnapshot(msg);
      } else if (msg.type === 'streamDelta') {
        applyStreamDelta(msg);
      } else if (msg.type === 'toast' && msg.message) {
        UI.showToast(msg.message);
      } else if (msg.type === 'focusInput') {
        qsInput.focus();
        if (msg.selectAll) {
          qsInput.select();
        }
      } else if (msg.type === 'openPopover') {
        if (msg.kind === 'route') openRoutePopover();
        else if (msg.kind === 'style') openStylePopover();
      } else if (msg.type === 'closePopover') {
        popovers.close(false);
      } else if (msg.type === 'resetForHide') {
        if (streamDeltaRafId) {
          cancelAnimationFrame(streamDeltaRafId);
          streamDeltaRafId = 0;
        }
        if (revealFrame) {
          cancelAnimationFrame(revealFrame);
          revealFrame = 0;
        }
        if (layoutRafId) {
          cancelAnimationFrame(layoutRafId);
          layoutRafId = 0;
        }
        pendingStreamText = null;
        popovers.close(false);
        qsBody.innerHTML = '';
        qsBody.hidden = true;
        lastBodyContentKey = '';
        bodyActionRefs = null;
        lastReportedHeight = 0;
        if (currentSnapshot) {
          currentSnapshot = {
            routeMenu: currentSnapshot.routeMenu,
            styleMenu: currentSnapshot.styleMenu,
            languageMenu: currentSnapshot.languageMenu,
            hotkeys: currentSnapshot.hotkeys,
          };
        }
      }
    });
    UI.postToHost({ type: 'ready' });
  }
})();
