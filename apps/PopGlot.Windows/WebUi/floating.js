'use strict';

(() => {
  const UI = window.PopGlotTextSurfaces;
  UI.injectSvgSprite();

  const $ = (id) => document.getElementById(id);

  const rootEl = $('fpRoot');
  const pinBtn = $('fpPinBtn');
  const routeBtn = $('fpRouteBtn');
  const styleBtn = $('fpStyleBtn');
  const srcLangBtn = $('fpSrcLangBtn');
  const swapLangBtn = $('fpSwapLangBtn');
  const tgtLangBtn = $('fpTgtLangBtn');
  const compareQuickBtn = $('fpCompareQuickBtn');
  const openWbBtn = $('fpOpenWbBtn');
  const settingBtn = $('fpSettingBtn');
  const closeBtn = $('fpCloseBtn');
  const progressBar = $('fpProgressBar');

  const srcTextarea = $('fpSrcTextarea');
  const joinLinesBtn = $('fpJoinLinesBtn');
  const srcSpeakBtn = $('fpSrcSpeakBtn');
  const srcCopyBtn = $('fpSrcCopyBtn');
  const srcClearBtn = $('fpSrcClearBtn');
  const retranslateBtn = $('fpRetranslateBtn');

  const fixedRegionBar = $('fpFixedRegionBar');
  const fixedRegionDot = $('fpFixedRegionDot');
  const fixedRegionMeta = $('fpFixedRegionMeta');
  const recaptureBtn = $('fpRecaptureBtn');
  const reselectBtn = $('fpReselectBtn');
  const ocrNoticeBar = $('fpOcrNoticeBar');
  const ocrNoticeDismissBtn = $('fpOcrNoticeDismissBtn');

  const streamEl = $('fpStream');

  pinBtn.appendChild(UI.svgIcon('ic-pin', 13.5));
  routeBtn.appendChild(UI.svgIcon('br-openai', 13));
  styleBtn.appendChild(UI.svgIcon('ic-sliders', 13.5));
  compareQuickBtn.appendChild(UI.svgIcon('ic-compare', 13.5));
  openWbBtn.appendChild(UI.svgIcon('ic-ext', 13.5));
  settingBtn.appendChild(UI.svgIcon('ic-gear', 13.5));
  closeBtn.appendChild(UI.svgIcon('ic-close', 13.5));

  srcSpeakBtn.appendChild(UI.svgIcon('ic-spk', 12.5));
  srcCopyBtn.appendChild(UI.svgIcon('ic-copy', 12.5));
  joinLinesBtn.appendChild(UI.svgIcon('ic-join', 12.5));
  srcClearBtn.appendChild(UI.svgIcon('ic-clear', 12.5));
  retranslateBtn.appendChild(UI.svgIcon('ic-enter', 12.5));
  ocrNoticeDismissBtn.appendChild(UI.svgIcon('ic-close', 11));

  UI.wireDragBar($('fpTopbar'));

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
  let lastSourceSignature = '';
  const localEditedTranslations = new Map();
  const cardStates = new Map();

  function autoResizeSource() {
    if (!srcTextarea) return;
    srcTextarea.style.height = 'auto';
    const next = Math.min(108, Math.max(36, srcTextarea.scrollHeight));
    srcTextarea.style.height = `${next}px`;
  }

  let lastReportedHeight = 0;
  let popoverMinHeight = 0;
  let layoutRafId = 0;
  function reportLayoutHeight() {
    if (!UI.IS_WPF_HOST || !rootEl) return;
    const contentH = Math.ceil(rootEl.getBoundingClientRect().height);
    const h = Math.max(contentH, popoverMinHeight);
    if (h > 0 && h !== lastReportedHeight) {
      lastReportedHeight = h;
      UI.postToHost({ type: 'layoutHeight', height: h });
    }
  }

  function scheduleLayoutHeight() {
    if (!UI.IS_WPF_HOST || !rootEl || layoutRafId) return;
    layoutRafId = requestAnimationFrame(() => {
      layoutRafId = 0;
      reportLayoutHeight();
    });
  }

  const popovers = UI.createPopoverManager({
    maxSurfaceHeight: 520,
    onHeightNeedChange: (needed) => {
      popoverMinHeight = needed > 0 ? needed : 0;
      reportLayoutHeight();
    },
    onOpenChange: (open) => {
      UI.postToHost({ type: 'popoverState', open: Boolean(open) });
    },
  });

  function openRoutePopover() {
    if (routeBtn.disabled) return;
    const routeMenu = currentSnapshot?.routeMenu;
    if (!routeMenu) {
      UI.postToHost({ type: 'openRouteMenu', rect: UI.elementRectPayload(routeBtn) });
      return;
    }
    popovers.open({
      kind: 'route',
      anchorEl: routeBtn,
      ariaLabel: '选择翻译引擎',
      minWidth: 214,
      maxWidth: 286,
      buildContent: (menuEl, close) => {
        UI.populateRoutePopover(menuEl, routeMenu, {
          onSelectRoute: (item) => {
            close(false);
            if (!item.active || routeMenu.isComparisonActive) {
              UI.postToHost({ type: 'selectRoute', kind: item.kind, id: item.id });
            }
          },
          onToggleComparison: () => {
            close(false);
            UI.postToHost({ type: 'toggleComparison' });
          },
          onManageComparison: () => {
            close(false);
            UI.postToHost({ type: 'openSettings', page: 'Comparison' });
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
    if (styleBtn.hidden || styleBtn.disabled) return;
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
    const anchorEl = isSource ? srcLangBtn : tgtLangBtn;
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
          },
        });
      },
    });
  }

  if (typeof ResizeObserver !== 'undefined' && rootEl) {
    const observer = new ResizeObserver(() => scheduleLayoutHeight());
    observer.observe(rootEl);
  }

  function focusEditableAtEnd(node) {
    if (!node) return;
    node.focus();
    try {
      const sel = window.getSelection();
      if (!sel) return;
      const range = document.createRange();
      range.selectNodeContents(node);
      range.collapse(false);
      sel.removeAllRanges();
      sel.addRange(range);
    } catch {
      // Ignore selection range failures.
    }
  }

  function readEditableText(node) {
    if (!node) return '';
    if ((node.textContent || '') === '') return '';
    return (node.innerText || '').replace(/\r\n?/g, '\n');
  }

  function renderSnapshot(snap) {
    currentSnapshot = snap;
    UI.applyTheme(snap.theme, snap.highContrast);

    const sig = `${snap.sourceLang?.tag || ''}|${snap.targetLang?.tag || ''}|${snap.sourceText || ''}`;
    if (sig !== lastSourceSignature) {
      localEditedTranslations.clear();
      lastSourceSignature = sig;
    }

    const cards = Array.isArray(snap.cards) ? snap.cards : [];
    for (const card of cards) {
      if (card.stage === 'waiting' || card.stage === 'streaming' || card.stage === 'standby' || card.stage === 'idle') {
        localEditedTranslations.delete(card.index);
      }
    }

    pinBtn.classList.toggle('active', Boolean(snap.pinned));
    pinBtn.setAttribute('aria-pressed', String(Boolean(snap.pinned)));
    if (snap.pinTooltip) {
      pinBtn.title = snap.pinTooltip;
      pinBtn.setAttribute('aria-label', snap.pinTooltip);
    }

    srcLangBtn.textContent = snap.sourceLang?.short || '自动';
    srcLangBtn.title = snap.sourceLang?.name ? `源语言：${snap.sourceLang.name}` : '选择源语言';
    tgtLangBtn.textContent = snap.targetLang?.short || '简中';
    tgtLangBtn.title = snap.targetLang?.name ? `目标语言：${snap.targetLang.name}` : '选择目标语言';

    progressBar.hidden = !snap.busy;

    const sourceText = snap.sourceText || '';
    if (snap.sourcePlaceholder) {
      srcTextarea.placeholder = snap.sourcePlaceholder;
    }
    if ((snap.revealSeq != null || document.activeElement !== srcTextarea) && srcTextarea.value !== sourceText) {
      srcTextarea.value = sourceText;
      autoResizeSource();
    }

    const hasSource = Boolean(sourceText.trim());
    srcSpeakBtn.disabled = !hasSource;
    srcCopyBtn.disabled = !hasSource;
    joinLinesBtn.disabled = !sourceText.includes('\n');
    srcClearBtn.disabled = !sourceText.length;
    retranslateBtn.disabled = !hasSource || Boolean(snap.busy);
    if (snap.translateKeyName) {
      retranslateBtn.title = `按修改后的原文重译 (${snap.translateKeyName})`;
    }

    if (snap.fixedRegion) {
      fixedRegionBar.hidden = false;
      fixedRegionDot.className = snap.fixedRegion.clamped ? 'dot dot-warn' : 'dot';
      const suffix = snap.fixedRegion.clamped ? ' · 已适配' : '';
      fixedRegionMeta.textContent = `${snap.fixedRegion.name} · ${snap.fixedRegion.width}×${snap.fixedRegion.height}${suffix}`;
      fixedRegionMeta.title = fixedRegionMeta.textContent;
    } else {
      fixedRegionBar.hidden = true;
    }

    ocrNoticeBar.hidden = !snap.showOcrEnglishNotice;

    const f = snap.footer || {};
    const primaryCard = cards[0] || null;
    const isComparison = Boolean(snap.comparisonActive || snap.routeMenu?.isComparisonActive);
    const routeBrand = isComparison ? '__compare__' : (primaryCard?.brandKey || 'openai');
    if (routeBtn.dataset.brandKey !== routeBrand) {
      routeBtn.dataset.brandKey = routeBrand;
      routeBtn.replaceChildren(
        isComparison ? UI.svgIcon('ic-compare', 13.5) : UI.svgIcon(UI.brandIconId(routeBrand), 13)
      );
    }
    routeBtn.classList.toggle('active', isComparison);
    routeBtn.disabled = Boolean(f.routeBusy);
    routeBtn.title = f.routeTooltip2 || (isComparison ? '多引擎对比（点击切换）' : `当前引擎：${f.routeLabel || '模型'}（点击切换）`);

    const styleVisible = snap.styleMenu ? Boolean(snap.styleMenu.visible) : Boolean(f.styleEnabled);
    const styleEnabled = snap.styleMenu ? Boolean(snap.styleMenu.enabled) : Boolean(f.styleEnabled);
    styleBtn.hidden = !styleVisible;
    styleBtn.disabled = !styleVisible || !styleEnabled;
    styleBtn.title = snap.styleMenu?.tooltip || f.styleTooltip || `译文风格：${f.styleLabel || '准确'}`;
    if (!styleVisible && popovers.isOpen('style')) {
      popovers.close(false);
    }

    compareQuickBtn.hidden = isComparison || !primaryCard?.showCompareButton;

    renderCards(snap);
    scheduleLayoutHeight();
  }

  function syncCardActionButtons(state, snap, card, displayTranslation) {
    if (!state || !state.buttons) return;
    const hasUsableText = displayTranslation.trim().length > 0;
    const btns = state.buttons;
    if (btns.wbBtn) {
      btns.wbBtn.disabled = !card.canWriteBack || !hasUsableText;
      btns.wbBtn.title = hasUsableText ? '写回替换原窗口选区' : '译文为空，无法写回';
      btns.wbBtn.setAttribute('aria-label', hasUsableText ? '写回原窗口' : '译文为空，无法写回');
    }
    if (btns.spkBtn) {
      const canStop = Boolean(snap.speaking);
      btns.spkBtn.disabled = !canStop && (!card.canSpeak || !hasUsableText);
      btns.spkBtn.classList.toggle('active', canStop);
      const spkTitle = canStop ? '停止朗读' : (hasUsableText ? '朗读译文' : '译文为空，无法朗读');
      btns.spkBtn.title = spkTitle;
      btns.spkBtn.setAttribute('aria-label', spkTitle);
    }
    if (btns.cpyBtn) {
      btns.cpyBtn.disabled = !card.canCopy || !hasUsableText;
      btns.cpyBtn.classList.toggle('active', Boolean(card.copied));
      const cpyTitle = hasUsableText ? '复制译文' : '译文为空，无法复制';
      btns.cpyBtn.title = cpyTitle;
      btns.cpyBtn.setAttribute('aria-label', cpyTitle);
      const nextIcon = card.copied ? 'ic-check' : 'ic-copy';
      if (btns.cpyBtn.dataset.icon !== nextIcon) {
        btns.cpyBtn.dataset.icon = nextIcon;
        btns.cpyBtn.replaceChildren(UI.svgIcon(nextIcon, 12.5));
      }
    }
    if (btns.starBtn) {
      btns.starBtn.disabled = !card.canStar || !hasUsableText;
      btns.starBtn.classList.toggle('active', Boolean(card.starred));
      const starTitle = !hasUsableText
        ? '译文为空，无法收藏'
        : (card.starred ? '取消收藏' : '收藏生词');
      btns.starBtn.title = starTitle;
      btns.starBtn.setAttribute('aria-label', starTitle);
      const nextStarIcon = card.starred ? 'ic-star-fill' : 'ic-star';
      if (btns.starBtn.dataset.icon !== nextStarIcon) {
        btns.starBtn.dataset.icon = nextStarIcon;
        btns.starBtn.replaceChildren(UI.svgIcon(nextStarIcon, 12.5));
      }
    }
    if (btns.sumBtn) {
      btns.sumBtn.classList.toggle('active', Boolean(card.summary?.visible));
      btns.sumBtn.setAttribute('aria-expanded', String(Boolean(card.summary?.visible)));
    }
  }

  function renderCards(snap) {
    const cards = Array.isArray(snap.cards) ? snap.cards : [];
    const activeEdit = document.activeElement?.closest?.('.trans-editable');
    const activeEditCardEl = activeEdit?.closest?.('.fp-card');
    const activeEditCardIdx = activeEditCardEl ? Number(activeEditCardEl.dataset.fpCard) : null;

    const bannerKey = snap.batchBanner?.message
      ? `${snap.batchBanner.message}|${Boolean(snap.batchBanner.showSettings)}`
      : '';
    const canPatchInPlace = streamEl.dataset.bannerKey === bannerKey &&
      streamEl.children.length === (bannerKey ? 1 : 0) + cards.length &&
      cards.every((card, i) => {
        const node = streamEl.children[(bannerKey ? 1 : 0) + i];
        return node && node.dataset.fpCard === String(card.index);
      });

    if (canPatchInPlace) {
      for (const card of cards) {
        const state = cardStates.get(card.index);
        if (!state) {
          fullRebuildCards(snap, cards, bannerKey);
          return;
        }
        const isEditingThisCard = activeEdit && activeEditCardIdx === card.index &&
          card.stage !== 'waiting' && card.stage !== 'streaming' && card.stage !== 'standby' && card.stage !== 'idle';
        if (isEditingThisCard) {
          state.card = card;
          state.cardEl.classList.toggle('is-selected', Boolean(snap.comparisonActive && card.selected));
          const displayTranslation = localEditedTranslations.has(card.index)
            ? localEditedTranslations.get(card.index)
            : readEditableText(state.editableNode);
          syncCardActionButtons(state, snap, card, displayTranslation);
          continue;
        }
        const patched = tryPatchCardElement(state, snap, card);
        if (!patched) {
          const rebuilt = buildCardElement(snap, card);
          streamEl.replaceChild(rebuilt.cardEl, state.cardEl);
          cardStates.set(card.index, rebuilt);
        }
      }
      return;
    }

    fullRebuildCards(snap, cards, bannerKey, activeEditCardIdx, activeEdit);
  }

  function fullRebuildCards(snap, cards, bannerKey, activeEditCardIdx = null, activeEdit = null) {
    // If the user is actively typing in an editable card that is not restarting,
    // keep its existing DOM node alive inside the stream if possible.
    const preserved = (activeEdit && activeEditCardIdx !== null && cardStates.has(activeEditCardIdx))
      ? cardStates.get(activeEditCardIdx)
      : null;

    streamEl.replaceChildren();
    streamEl.dataset.bannerKey = bannerKey;

    if (bannerKey) {
      const banner = UI.el('div', 'fp-err-box');
      banner.appendChild(UI.el('span', 'fp-err-text', snap.batchBanner.message));
      if (snap.batchBanner.showSettings) {
        const sBtn = UI.el('button', 'btn btn-xs', '设置');
        sBtn.type = 'button';
        sBtn.addEventListener('click', () => UI.postToHost({ type: 'openSettings', page: 'Provider' }));
        banner.appendChild(sBtn);
      }
      streamEl.appendChild(banner);
    }

    const nextStates = new Map();
    for (const card of cards) {
      if (preserved && card.index === activeEditCardIdx &&
          card.stage !== 'waiting' && card.stage !== 'streaming' && card.stage !== 'standby' && card.stage !== 'idle') {
        preserved.card = card;
        preserved.cardEl.classList.toggle('is-selected', Boolean(snap.comparisonActive && card.selected));
        const liveText = localEditedTranslations.has(card.index)
          ? localEditedTranslations.get(card.index)
          : readEditableText(preserved.editableNode);
        syncCardActionButtons(preserved, snap, card, liveText);
        streamEl.appendChild(preserved.cardEl);
        nextStates.set(card.index, preserved);
        continue;
      }
      const built = buildCardElement(snap, card);
      streamEl.appendChild(built.cardEl);
      nextStates.set(card.index, built);
    }
    cardStates.clear();
    for (const [k, v] of nextStates) {
      cardStates.set(k, v);
    }
  }

  function buildCardRenderKey(snap, card, displayTranslation) {
    const hasEdit = localEditedTranslations.has(card.index);
    const isMd = Boolean(card.isMarkdown) && !hasEdit;
    const glossaryKey = Array.isArray(card.glossaryHits)
      ? card.glossaryHits.map((g) => `${g.source}:${g.target}:${g.keepOriginal}`).join(',')
      : '';
    const termsKey = Array.isArray(card.protectedTerms) ? card.protectedTerms.join('\u0001') : '';
    const summaryKey = card.summary?.visible
      ? `1|${card.summary.complete}|${card.summary.meta}|${card.summary.canSpeak}|${card.summary.canCopy}|${card.summary.text || ''}`
      : '0';
    return JSON.stringify([
      card.stage,
      card.brandKey,
      card.displayName,
      card.modelTag,
      card.statusTone,
      card.statusText,
      card.phonetic || '',
      displayTranslation,
      isMd,
      Boolean(card.canEdit ?? (!['standby', 'waiting', 'streaming', 'idle'].includes(card.stage) && Boolean(card.text))),
      glossaryKey,
      card.warning || '',
      termsKey,
      card.explanation || '',
      Boolean(card.errorActionSettings),
      summaryKey,
      Boolean(card.canCopy),
      Boolean(card.hasBaseCopy),
      Boolean(card.canWriteBack),
      Boolean(card.hasBaseWriteBack),
      Boolean(card.canSpeak),
      Boolean(card.canStar),
      Boolean(card.hasBaseActions),
      Boolean(snap.comparisonActive),
    ]);
  }

  function tryPatchCardElement(state, snap, card) {
    const displayTranslation = localEditedTranslations.has(card.index)
      ? localEditedTranslations.get(card.index)
      : (card.text || '');
    const nextRenderKey = buildCardRenderKey(snap, card, displayTranslation);

    state.card = card;
    state.cardEl.classList.toggle('is-selected', Boolean(snap.comparisonActive && card.selected));

    if (state.renderKey === nextRenderKey) {
      syncCardActionButtons(state, snap, card, displayTranslation);
      return true;
    }

    // Fast path for summary streaming inside an existing summary box
    if (state.summaryBody && card.summary?.visible && state.baseRenderKey === buildCardRenderKey(snap, { ...card, summary: { visible: false } }, displayTranslation)) {
      if (card.summary.text) {
        if (card.summary.complete || !card.summary.running) {
          UI.renderRichContent(state.summaryBody, card.summary.text, true, null);
        } else {
          state.summaryBody.classList.remove('md-prose');
          state.summaryBody.classList.add('md-stream');
          UI.updateStreamTextIncremental(state.summaryBody, card.summary.text);
        }
      } else {
        state.summaryBody.textContent = '正在提炼要点…';
      }
      if (state.summaryMetaEl) state.summaryMetaEl.textContent = card.summary.meta || '';
      if (state.summarySpkBtn) {
        state.summarySpkBtn.disabled = !card.summary.canSpeak;
        state.summarySpkBtn.classList.toggle('active', Boolean(snap.speaking));
      }
      if (state.summaryCpyBtn) state.summaryCpyBtn.disabled = !card.summary.canCopy;
      state.renderKey = nextRenderKey;
      syncCardActionButtons(state, snap, card, displayTranslation);
      return true;
    }

    return false;
  }

  function buildCardElement(snap, card) {
    const isStandby = card.stage === 'standby';
    const isWaitingOrStreaming = card.stage === 'waiting' || card.stage === 'streaming';
    const displayTranslation = localEditedTranslations.has(card.index)
      ? localEditedTranslations.get(card.index)
      : (card.text || '');
    const canEditTrans = !isStandby && !isWaitingOrStreaming &&
      (card.canEdit !== undefined ? Boolean(card.canEdit) : Boolean(card.text || localEditedTranslations.has(card.index)));

    const cardEl = UI.el('div', `res-card fp-card${isStandby ? ' is-standby' : ''}`);
    cardEl.dataset.fpCard = String(card.index);
    if (snap.comparisonActive && card.selected) {
      cardEl.classList.add('is-selected');
    }

    const state = {
      card,
      cardEl,
      editableNode: null,
      summaryBody: null,
      summaryMetaEl: null,
      summarySpkBtn: null,
      summaryCpyBtn: null,
      buttons: {},
      renderKey: buildCardRenderKey(snap, card, displayTranslation),
      baseRenderKey: buildCardRenderKey(snap, { ...card, summary: { visible: false } }, displayTranslation),
    };

    cardEl.addEventListener('click', () => {
      if (currentSnapshot?.comparisonActive) {
        UI.postToHost({ type: 'selectCard', index: card.index });
      }
    });

    const tooltipParts = [
      card.displayName || '',
      card.modelTag || '',
      card.statusTone === 'ok' && card.statusText ? card.statusText : '',
    ].filter(Boolean);
    const badge = UI.createBrandBadge(card.brandKey, tooltipParts.join(' · '));
    cardEl.appendChild(badge);

    const mainEl = UI.el('div', 'res-card-main');
    let editableNode = null;

    if (isStandby) {
      clearWaitingTimer(card.index);
      const sb = UI.el('span', 'dim', '手动 · 点击 ▶ 翻译');
      sb.style.fontSize = '12.5px';
      mainEl.appendChild(sb);
    } else {
      if (card.phonetic) {
        mainEl.appendChild(UI.el('div', 'mono fp-phonetic', `[${card.phonetic}]`));
      }

      if (card.stage === 'waiting' && !displayTranslation) {
        const skel = UI.el('div', 'fp-skeleton');
        skel.appendChild(UI.el('div', 'fp-skel-line fp-skel-1'));
        skel.appendChild(UI.el('div', 'fp-skel-line fp-skel-2'));
        const slowHint = UI.el('div', 'fp-waiting-slow dim', '');
        slowHint.style.fontSize = '11.5px';
        slowHint.style.marginTop = '4px';
        slowHint.hidden = true;
        skel.appendChild(slowHint);
        mainEl.appendChild(skel);
        startWaitingTimer(card.index, slowHint);
      } else {
        clearWaitingTimer(card.index);
        if (displayTranslation || canEditTrans) {
        const textNode = UI.el('div', 'trans-text');
        textNode.style.fontSize = '14px';
        UI.renderRichContent(textNode, displayTranslation, Boolean(card.isMarkdown) && !localEditedTranslations.has(card.index), card.glossaryHits);
        if (canEditTrans) {
          textNode.classList.add('trans-editable');
          textNode.setAttribute('contenteditable', 'true');
          textNode.setAttribute('role', 'textbox');
          textNode.setAttribute('aria-multiline', 'true');
          textNode.setAttribute('aria-label', '译文微调编辑框');
          textNode.setAttribute('spellcheck', 'false');
          textNode.dataset.placeholder = '译文已清空，可继续编辑或重试';
          textNode.dataset.empty = displayTranslation.trim().length > 0 ? 'false' : 'true';
          textNode.title = '点击可直接微调译文，再复制或写回';
          textNode.addEventListener('click', (e) => e.stopPropagation());
          textNode.addEventListener('input', () => {
            const edited = readEditableText(textNode);
            localEditedTranslations.set(card.index, edited);
            textNode.dataset.empty = edited.trim().length > 0 ? 'false' : 'true';
            const liveSnap = currentSnapshot || snap;
            const liveCard = (Array.isArray(liveSnap.cards) ? liveSnap.cards.find((c) => c.index === card.index) : null) || state.card;
            syncCardActionButtons(state, liveSnap, liveCard, edited);
            UI.postToHost({ type: 'editTranslation', index: card.index, text: edited });
            scheduleLayoutHeight();
          });
          editableNode = textNode;
          state.editableNode = textNode;
        }
        mainEl.appendChild(textNode);
      } else if (card.stage === 'idle') {
        const cue = UI.el('span', 'dim', '输入或划词后翻译');
        cue.style.fontSize = '13px';
        mainEl.appendChild(cue);
      }
      }

      const hasCompactErrorCard = Boolean(card.explanation) &&
        (card.stage === 'failed' || card.stage === 'blocked' || card.stage === 'partial');
      if (card.warning && !hasCompactErrorCard) {
        mainEl.appendChild(UI.el('div', 'fp-warn-box', card.warning));
      }

      if (Array.isArray(card.protectedTerms) && card.protectedTerms.length > 0) {
        const termsRow = UI.el('div', 'fp-terms-row');
        for (const term of card.protectedTerms) {
          const chip = UI.el('button', 'qs-chip', term);
          chip.type = 'button';
          chip.title = `复制术语：${term}`;
          chip.addEventListener('click', (e) => {
            e.stopPropagation();
            UI.postToHost({ type: 'copyTerm', term });
          });
          termsRow.appendChild(chip);
        }
        mainEl.appendChild(termsRow);
      }

      if (card.explanation) {
        if (card.stage === 'failed' || card.stage === 'blocked' || card.stage === 'partial') {
          const rawErr = String(card.explanation || '').trim();
          const shortErr = /超时|timed?\s*out/i.test(rawErr) ? '连接超时'
            : /429|限流|rate\s*limit|受限|额度/i.test(rawErr) ? '请求受限'
            : /401|403|api\s*key|密钥|鉴权/i.test(rawErr) ? '密钥无效'
            : /混合文本|无法可靠判断|原文语言/i.test(rawErr) ? '需指定源语言'
            : /离线|未启用/i.test(rawErr) ? '离线已拦截'
            : /网络|连接|dns|ssl|tls/i.test(rawErr) ? '网络失败'
            : /长度上限|截断/.test(rawErr) ? '输出达到上限'
            : card.stage === 'partial' ? '译文未完整' : '翻译失败';
          const errBox = UI.el('div', 'fp-err-box fp-err-compact');
          const topRow = UI.el('div', 'fp-err-head');
          topRow.appendChild(UI.el('span', 'fp-err-badge', shortErr));
          const actRow = UI.el('div', 'row');
          const rBtn = UI.el('button', 'btn btn-xs', '重试');
          rBtn.type = 'button';
          rBtn.addEventListener('click', (e) => {
            e.stopPropagation();
            if (snap.comparisonActive) {
              UI.postToHost({ type: 'triggerCard', index: card.index });
            } else {
              UI.postToHost({ type: 'retry' });
            }
          });
          actRow.appendChild(rBtn);
          if (card.errorActionSettings) {
            const sBtn = UI.el('button', 'btn btn-xs', '换引擎');
            sBtn.type = 'button';
            sBtn.addEventListener('click', (e) => {
              e.stopPropagation();
              UI.postToHost({ type: 'openSettings', page: 'Provider' });
            });
            actRow.appendChild(sBtn);
          }
          topRow.appendChild(actRow);
          errBox.appendChild(topRow);
          if (rawErr && rawErr !== shortErr) {
            const det = UI.el('details', 'fp-err-details');
            det.appendChild(UI.el('summary', '', '详情'));
            det.appendChild(UI.el('div', 'fp-err-detail-body', rawErr));
            errBox.appendChild(det);
          }
          mainEl.appendChild(errBox);
        } else {
          const noteEl = UI.el('div', 'fp-note-sub');
          UI.renderRichContent(noteEl, card.explanation, true, card.glossaryHits);
          noteEl.classList.add('fp-note-sub');
          mainEl.appendChild(noteEl);
        }
      }

      if (card.summary && card.summary.visible) {
        const sumParts = buildSummaryElement(card.index, card.summary, snap.speaking);
        state.summaryBody = sumParts.body;
        state.summaryMetaEl = sumParts.metaEl;
        state.summarySpkBtn = sumParts.spkBtn;
        state.summaryCpyBtn = sumParts.cpyBtn;
        mainEl.appendChild(sumParts.box);
      }
    }

    cardEl.appendChild(mainEl);

    const tools = UI.el('div', 'res-card-tools');
    const getEffectiveEditedText = () => {
      if (editableNode && localEditedTranslations.has(card.index)) {
        return readEditableText(editableNode);
      }
      if (localEditedTranslations.has(card.index)) {
        return localEditedTranslations.get(card.index);
      }
      return null;
    };

    if (isStandby) {
      const trigBtn = UI.el('button', 'icon-btn icon-btn-sm');
      trigBtn.type = 'button';
      trigBtn.title = '翻译此路';
      trigBtn.setAttribute('aria-label', '翻译此路');
      trigBtn.appendChild(UI.svgIcon('ic-play', 12.5));
      trigBtn.addEventListener('click', (e) => {
        e.stopPropagation();
        UI.postToHost({ type: 'triggerCard', index: card.index });
      });
      state.buttons.trigBtn = trigBtn;
      tools.appendChild(trigBtn);
    } else if (!isWaitingOrStreaming) {
      if (canEditTrans && editableNode) {
        const editBtn = UI.el('button', 'icon-btn icon-btn-sm');
        editBtn.type = 'button';
        editBtn.title = '微调译文';
        editBtn.setAttribute('aria-label', '微调译文');
        editBtn.appendChild(UI.svgIcon('ic-edit', 12.5));
        editBtn.addEventListener('click', (e) => {
          e.stopPropagation();
          focusEditableAtEnd(editableNode);
        });
        state.buttons.editBtn = editBtn;
        tools.appendChild(editBtn);
      }

      if (card.canWriteBack || card.hasBaseWriteBack) {
        const wbBtn = UI.el('button', 'icon-btn icon-btn-sm');
        wbBtn.type = 'button';
        wbBtn.appendChild(UI.svgIcon('ic-writeback', 12.5));
        wbBtn.addEventListener('click', (e) => {
          e.stopPropagation();
          if (wbBtn.disabled) return;
          UI.postToHost({
            type: 'writeBackCard',
            index: card.index,
            editedText: getEffectiveEditedText(),
          });
        });
        state.buttons.wbBtn = wbBtn;
        tools.appendChild(wbBtn);
      }

      if (card.canSummarize) {
        const sumBtn = UI.el('button', `icon-btn icon-btn-sm${card.summary?.visible ? ' active' : ''}`);
        sumBtn.type = 'button';
        sumBtn.title = '提炼要点';
        sumBtn.setAttribute('aria-label', '提炼要点');
        sumBtn.setAttribute('aria-expanded', String(Boolean(card.summary?.visible)));
        sumBtn.appendChild(UI.svgIcon('ic-sparkle', 12.5));
        sumBtn.addEventListener('click', (e) => {
          e.stopPropagation();
          UI.postToHost({ type: 'toggleCardSummary', index: card.index });
        });
        state.buttons.sumBtn = sumBtn;
        tools.appendChild(sumBtn);
      }

      if (card.canSpeak || card.hasBaseActions) {
        const spkBtn = UI.el('button', `icon-btn icon-btn-sm${snap.speaking ? ' active' : ''}`);
        spkBtn.type = 'button';
        spkBtn.appendChild(UI.svgIcon('ic-spk', 12.5));
        spkBtn.addEventListener('click', (e) => {
          e.stopPropagation();
          if (spkBtn.disabled) return;
          UI.postToHost({ type: 'speakCard', index: card.index });
        });
        state.buttons.spkBtn = spkBtn;
        tools.appendChild(spkBtn);
      }

      if (card.canCopy || card.hasBaseCopy) {
        const cpyBtn = UI.el('button', `icon-btn icon-btn-sm${card.copied ? ' active' : ''}`);
        cpyBtn.type = 'button';
        cpyBtn.dataset.icon = card.copied ? 'ic-check' : 'ic-copy';
        cpyBtn.appendChild(UI.svgIcon(cpyBtn.dataset.icon, 12.5));
        cpyBtn.addEventListener('click', (e) => {
          e.stopPropagation();
          if (cpyBtn.disabled) return;
          UI.postToHost({
            type: 'copyCard',
            index: card.index,
            editedText: getEffectiveEditedText(),
          });
        });
        state.buttons.cpyBtn = cpyBtn;
        tools.appendChild(cpyBtn);
      }

      if (!snap.comparisonActive && (card.canStar || card.hasBaseActions)) {
        const starBtn = UI.el('button', `icon-btn icon-btn-sm${card.starred ? ' active' : ''}`);
        starBtn.type = 'button';
        starBtn.dataset.icon = card.starred ? 'ic-star-fill' : 'ic-star';
        starBtn.appendChild(UI.svgIcon(starBtn.dataset.icon, 12.5));
        starBtn.addEventListener('click', (e) => {
          e.stopPropagation();
          if (starBtn.disabled) return;
          UI.postToHost({ type: 'toggleStar' });
        });
        state.buttons.starBtn = starBtn;
        tools.appendChild(starBtn);
      }

      if (card.stage === 'failed' || card.stage === 'partial' || card.stage === 'cancelled') {
        const rBtn = UI.el('button', 'icon-btn icon-btn-sm');
        rBtn.type = 'button';
        rBtn.title = '重试';
        rBtn.setAttribute('aria-label', '重试');
        rBtn.appendChild(UI.svgIcon('ic-retry', 12.5));
        rBtn.addEventListener('click', (e) => {
          e.stopPropagation();
          if (currentSnapshot?.comparisonActive) {
            UI.postToHost({ type: 'triggerCard', index: card.index });
          } else {
            UI.postToHost({ type: 'retry' });
          }
        });
        state.buttons.rBtn = rBtn;
        tools.appendChild(rBtn);
      }
    }

    syncCardActionButtons(state, snap, card, displayTranslation);
    cardEl.appendChild(tools);
    return state;
  }

  function buildSummaryElement(cardIndex, summary, speaking) {
    const box = UI.el('div', 'inline-note');
    const head = UI.el('div', 'fp-summary-head');

    const titleRow = UI.el('div', 'row');
    const sparkle = UI.svgIcon('ic-sparkle', 11);
    sparkle.style.color = 'var(--accent)';
    titleRow.appendChild(sparkle);
    titleRow.appendChild(UI.el('span', 'fp-summary-title', '要点'));
    let metaEl = null;
    if (summary.meta) {
      metaEl = UI.el('span', 'fp-summary-meta', summary.meta);
      titleRow.appendChild(metaEl);
    }
    head.appendChild(titleRow);

    const actions = UI.el('div', 'row', '');
    actions.style.gap = '2px';

    const spkBtn = UI.el('button', `icon-btn icon-btn-sm${speaking ? ' active' : ''}`);
    spkBtn.type = 'button';
    spkBtn.disabled = !summary.canSpeak;
    spkBtn.title = '朗读要点';
    spkBtn.setAttribute('aria-label', '朗读要点');
    spkBtn.appendChild(UI.svgIcon('ic-spk', 11));
    spkBtn.addEventListener('click', (e) => {
      e.stopPropagation();
      UI.postToHost({ type: 'speakCardSummary', index: cardIndex });
    });

    const cpyBtn = UI.el('button', 'icon-btn icon-btn-sm');
    cpyBtn.type = 'button';
    cpyBtn.disabled = !summary.canCopy;
    cpyBtn.title = '复制要点';
    cpyBtn.setAttribute('aria-label', '复制要点');
    cpyBtn.appendChild(UI.svgIcon('ic-copy', 11));
    cpyBtn.addEventListener('click', (e) => {
      e.stopPropagation();
      UI.postToHost({ type: 'copyCardSummary', index: cardIndex });
    });

    const clsBtn = UI.el('button', 'icon-btn icon-btn-sm');
    clsBtn.type = 'button';
    clsBtn.title = '收起';
    clsBtn.setAttribute('aria-label', '收起要点');
    clsBtn.appendChild(UI.svgIcon('ic-close', 10));
    clsBtn.addEventListener('click', (e) => {
      e.stopPropagation();
      UI.postToHost({ type: 'collapseCardSummary', index: cardIndex });
    });

    actions.append(spkBtn, cpyBtn, clsBtn);
    head.appendChild(actions);
    box.appendChild(head);

    const body = UI.el('div', 'fp-summary-body');
    if (summary.text) {
      UI.renderRichContent(body, summary.text, Boolean(summary.complete) || !summary.running, null);
      body.classList.add('fp-summary-body');
    } else {
      body.textContent = '正在提炼要点…';
    }
    box.appendChild(body);
    return { box, body, metaEl, spkBtn, cpyBtn };
  }

  pinBtn.addEventListener('click', () => UI.postToHost({ type: 'togglePin' }));
  routeBtn.addEventListener('click', (e) => {
    e.stopPropagation();
    openRoutePopover();
  });
  styleBtn.addEventListener('click', (e) => {
    e.stopPropagation();
    openStylePopover();
  });
  srcLangBtn.addEventListener('click', (e) => {
    e.stopPropagation();
    openLanguagePopover(true);
  });
  swapLangBtn.addEventListener('click', () => UI.postToHost({ type: 'swapLang' }));
  tgtLangBtn.addEventListener('click', (e) => {
    e.stopPropagation();
    openLanguagePopover(false);
  });
  compareQuickBtn.addEventListener('click', () => UI.postToHost({ type: 'compareQuick' }));
  openWbBtn.addEventListener('click', () => UI.postToHost({ type: 'openInMain' }));
  settingBtn.addEventListener('click', () => UI.postToHost({ type: 'openSettings', page: null }));
  closeBtn.addEventListener('click', () => UI.postToHost({ type: 'closeWindow' }));

  srcTextarea.addEventListener('input', (e) => {
    autoResizeSource();
    const text = srcTextarea.value;
    const hasSrc = Boolean(text.trim());
    srcSpeakBtn.disabled = !hasSrc;
    srcCopyBtn.disabled = !hasSrc;
    joinLinesBtn.disabled = !text.includes('\n');
    srcClearBtn.disabled = !text.length;
    retranslateBtn.disabled = !hasSrc;
    if (e.isTrusted) {
      UI.postToHost({ type: 'sourceEdit', text });
    }
    scheduleLayoutHeight();
  });

  joinLinesBtn.addEventListener('click', () => {
    UI.postToHost({ type: 'mergeLines' });
    srcTextarea.focus();
  });
  srcSpeakBtn.addEventListener('click', () => UI.postToHost({ type: 'speakSource' }));
  srcCopyBtn.addEventListener('click', () => UI.postToHost({ type: 'copySource' }));
  srcClearBtn.addEventListener('click', () => {
    srcTextarea.value = '';
    autoResizeSource();
    UI.postToHost({ type: 'clearSource' });
    srcTextarea.focus();
  });
  retranslateBtn.addEventListener('click', () => UI.postToHost({ type: 'retranslate' }));

  recaptureBtn.addEventListener('click', () => UI.postToHost({ type: 'recaptureFixedRegion' }));
  reselectBtn.addEventListener('click', () => UI.postToHost({ type: 'reselectFixedRegion' }));
  ocrNoticeDismissBtn.addEventListener('click', () => UI.postToHost({ type: 'dismissOcrEnglishTip' }));

  document.addEventListener('keydown', (e) => {
    if (UI.isImeComposing(e)) return;
    if (e.key === 'Escape') {
      if (popovers.isOpen()) {
        e.preventDefault();
        popovers.close(true);
        return;
      }
      const activeEditable = document.activeElement?.closest?.('.trans-editable') || e.target?.closest?.('.trans-editable');
      if (activeEditable) {
        activeEditable.blur();
        return;
      }
      e.preventDefault();
      UI.postToHost({ type: 'escape' });
      return;
    }

    const action = UI.matchConfiguredHotkey(e, currentSnapshot?.hotkeys);
    if (action) {
      e.preventDefault();
      if (!e.repeat) {
        if (action === 'model') {
          openRoutePopover();
        } else if (action === 'style') {
          openStylePopover();
        } else if (action === 'clear') {
          srcTextarea.value = '';
          autoResizeSource();
          UI.postToHost({ type: 'clearSource' });
          srcTextarea.focus();
        } else if (action === 'translate') {
          UI.postToHost({ type: 'hotkey', action, text: srcTextarea.value });
        } else {
          UI.postToHost({ type: 'hotkey', action });
        }
      }
      return;
    }

    if (e.target === srcTextarea && e.key === 'Enter' && !e.altKey && !e.shiftKey && !e.metaKey) {
      if (e.ctrlKey || currentSnapshot?.isLocalOcr) {
        e.preventDefault();
        if (!e.repeat) {
          UI.postToHost({ type: 'hotkey', action: 'translate', text: srcTextarea.value });
        }
      }
    }
  });

  const pendingStreamDeltas = new Map();
  let streamDeltaRafId = 0;

  const waitingTimers = new Map();
  function clearWaitingTimer(idx) {
    const entry = waitingTimers.get(idx);
    if (entry) {
      clearInterval(entry.id);
      waitingTimers.delete(idx);
    }
  }
  function clearAllWaitingTimers() {
    for (const entry of waitingTimers.values()) {
      clearInterval(entry.id);
    }
    waitingTimers.clear();
  }
  function startWaitingTimer(idx, hintEl) {
    const existing = waitingTimers.get(idx);
    const startedAt = existing ? existing.startedAt : Date.now();
    if (existing) clearInterval(existing.id);
    const update = () => {
      const secs = Math.floor((Date.now() - startedAt) / 1000);
      if (secs >= 3) {
        hintEl.hidden = false;
        hintEl.textContent = secs >= 8
          ? `等待模型首字（${secs}s）· 可能是思考模型或代理较慢`
          : `等待模型首字（${secs}s）…`;
        scheduleLayoutHeight();
      }
    };
    update();
    const id = setInterval(() => {
      if (!hintEl.isConnected) {
        clearWaitingTimer(idx);
        return;
      }
      update();
    }, 1000);
    waitingTimers.set(idx, { id, startedAt });
  }

  function flushPendingStreamDeltas() {
    streamDeltaRafId = 0;
    if (pendingStreamDeltas.size === 0) return;
    let updated = false;
    for (const [idx, text] of pendingStreamDeltas) {
      const cardEl = streamEl.querySelector(`.fp-card[data-fp-card="${idx}"]`);
      const textNode = cardEl?.querySelector('.res-card-main > .trans-text');
      if (textNode) {
        UI.updateStreamTextIncremental(textNode, text);
        updated = true;
      }
    }
    pendingStreamDeltas.clear();
    if (updated) scheduleLayoutHeight();
  }

  function applyStreamDelta(msg) {
    const idx = Number.isInteger(msg.index) ? msg.index : 0;
    pendingStreamDeltas.set(idx, msg.text || '');
    if (!streamDeltaRafId) {
      streamDeltaRafId = requestAnimationFrame(flushPendingStreamDeltas);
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
        pendingStreamDeltas.clear();
        receiveSnapshot(msg);
      } else if (msg.type === 'streamDelta') {
        applyStreamDelta(msg);
      } else if (msg.type === 'toast' && msg.message) {
        UI.showToast(msg.message);
      } else if (msg.type === 'focusSource') {
        srcTextarea.focus();
      } else if (msg.type === 'openPopover') {
        if (msg.kind === 'route') openRoutePopover();
        else if (msg.kind === 'style') openStylePopover();
      } else if (msg.type === 'closePopover') {
        popovers.close(false);
      } else if (msg.type === 'resetForHide') {
        clearAllWaitingTimers();
        if (streamDeltaRafId) {
          cancelAnimationFrame(streamDeltaRafId);
          streamDeltaRafId = 0;
        }
        pendingStreamDeltas.clear();
        cardStates.clear();
        localEditedTranslations.clear();
        if (streamEl) {
          streamEl.innerHTML = '';
        }
        lastReportedHeight = 0;
      } else if (msg.type === 'syncLayout') {
        lastReportedHeight = 0;
        scheduleLayoutHeight();
      }
    });
    window.addEventListener('resize', () => {
      lastReportedHeight = 0;
      scheduleLayoutHeight();
    });
    UI.postToHost({ type: 'ready' });
  }
})();
