using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PopGlot.Windows;
using PopGlot.Windows.Services;
using PopGlot.Windows.Services.AiConnections;

namespace PopGlot.Windows.CliTests;

internal static partial class Program
{
    private static async Task ReviewItem02AtomicPromptRestoreAsync()
    {
        var previousTemplates = CoreBridge.ListPromptTemplates()
            .Where(t => !t.IsBuiltIn)
            .ToArray();
        var previousActiveId = CoreBridge.GetActivePromptTemplate().Id;
        var tempDir = Path.Combine(Path.GetTempPath(), $"popglot-cli-prompt-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var initial = new[]
            {
                new PromptTemplateDto("orig-style-1", Name: "保留风格一", Instruction: "Use concise engineering terms.", Domain: "software"),
                new PromptTemplateDto("orig-style-2", Name: "保留风格二", Instruction: "Keep Markdown bullets intact.", Domain: "docs"),
            };
            await CoreBridge.ReplacePromptTemplatesAsync(initial);
            await CoreBridge.SetActivePromptTemplateAsync("orig-style-1");

            var hist = new HistoryStore(Path.Combine(tempDir, "hist.json"));
            var vocab = new VocabularyStore(Path.Combine(tempDir, "vocab.json"));

            // Backup containing a valid custom template + an invalid built-in override ID must fail atomically
            // and keep orig-style-1 active as well as both orig custom templates intact.
            var badPkg = UserDataBackupService.CreateBackup(
                hist,
                vocab,
                promptTemplates:
                [
                    new PromptTemplateDto("new-partial-style", Name: "不应残留", Instruction: "Should roll back", Domain: "general"),
                    new PromptTemplateDto("faithful", Name: "非法内置覆盖", Instruction: "Should reject", Domain: "general"),
                ]);

            var threw = false;
            try
            {
                UserDataBackupService.RestoreBackup(
                    badPkg,
                    hist,
                    vocab,
                    applyPromptTemplates: list => CoreBridge.ReplacePromptTemplatesAsync(list));
            }
            catch
            {
                threw = true;
            }
            Assert(threw, "invalid prompt batch restore must throw");

            var afterFail = CoreBridge.ListPromptTemplates().Where(t => !t.IsBuiltIn).ToArray();
            Assert(afterFail.Length == 2 &&
                   afterFail.Any(t => t.Id == "orig-style-1") &&
                   afterFail.Any(t => t.Id == "orig-style-2"),
                $"atomic failure must keep all existing custom prompt templates, got [{string.Join(", ", afterFail.Select(t => t.Id))}]");
            Assert(afterFail.All(t => t.Id != "new-partial-style"),
                "failed restore must not partially insert new custom templates");
            Assert(CoreBridge.GetActivePromptTemplate().Id == "orig-style-1",
                "failed restore must preserve previously active prompt template ID");

            // Valid batch replaces cleanly via CoreBridge.ReplacePromptTemplatesAsync.
            await CoreBridge.ReplacePromptTemplatesAsync(
            [
                new PromptTemplateDto("orig-style-3", Name: "替换后风格", Instruction: "Clean valid replacement.", Domain: "general"),
            ]);
            var afterValid = CoreBridge.ListPromptTemplates().Where(t => !t.IsBuiltIn).ToArray();
            Assert(afterValid.Length == 1 && afterValid[0].Id == "orig-style-3",
                "valid ReplacePromptTemplatesAsync must replace custom template set atomically");
        }
        finally
        {
            try { await CoreBridge.ReplacePromptTemplatesAsync(previousTemplates); } catch { }
            try { await CoreBridge.SetActivePromptTemplateAsync(previousActiveId); } catch { }
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static Task ReviewItem03And06CoreProfileIsolationAsync()
    {
        var previousConfig = ProfileManager.Load();
        var previousShell = ShellSettingsStore.Load();
        var previousCore = CoreBridge.GetSettings();
        var settingsPath = Path.Combine(StoragePaths.CoreConfigDirectory, "provider-settings.json");
        var hadOriginalSettingsFile = File.Exists(settingsPath);
        var originalSettingsBytes = hadOriginalSettingsFile ? File.ReadAllBytes(settingsPath) : null;
        var hadOriginalProductConfig = File.Exists(StoragePaths.ProductConfig);
        var originalProductConfigBytes = hadOriginalProductConfig ? File.ReadAllBytes(StoragePaths.ProductConfig) : null;
        try
        {
            // Item 3: end-to-end ProfileManager.Load() refuses to migrate legacy key once product-config.json exists
            // (regardless of remaining count or active selection), and migrates ONLY during first-time upgrade
            // when no product-config.json exists yet.
            CredentialStore.SaveApiKey("sk-legacy-cli-key", CredentialStore.DefaultTargetName);
            var owner = new ProviderProfile
            {
                Id = "cli-owner",
                Name = "Owner",
                ExecutionKind = EngineExecutionKindNames.Format(EngineExecutionKind.NativeApi),
                ApiBaseUrl = "https://api.owner.example/v1",
                TextModel = "m1",
                CredentialTarget = "PopGlot/Profiles/cli-owner",
                IsEnabled = true,
            };
            var peer = new ProviderProfile
            {
                Id = "cli-peer",
                Name = "Peer",
                ExecutionKind = EngineExecutionKindNames.Format(EngineExecutionKind.NativeApi),
                ApiBaseUrl = "https://api.peer.example/v1",
                TextModel = "m2",
                CredentialTarget = "PopGlot/Profiles/cli-peer",
                IsEnabled = true,
            };

            // 1. Existing product-config.json with no provider-settings.json -> refuse, keep key, prompt rebind.
            if (File.Exists(settingsPath)) File.Delete(settingsPath);
            var unverifiedSeed = new CoreProductConfig
            {
                ActiveProfileId = owner.Id,
                LegacyGlobalKeyMigrated = false,
                Profiles = [new ProviderProfile(owner), new ProviderProfile(peer)],
            };
            File.WriteAllText(StoragePaths.ProductConfig, JsonSerializer.Serialize(unverifiedSeed));
            ProfileManager.ResetForTests();
            var unverifiedReload = ProfileManager.Load();
            Assert(!unverifiedReload.LegacyGlobalKeyMigrated, "must not mark migrated without original source evidence");
            Assert(CredentialStore.LoadApiKey(CredentialStore.DefaultTargetName) == "sk-legacy-cli-key",
                "unproven legacy DefaultTargetName must stay intact");
            Assert(!CredentialStore.HasApiKey(owner.CredentialTarget) && !CredentialStore.HasApiKey(peer.CredentialTarget),
                "neither profile may receive unproven legacy key");
            Assert(!string.IsNullOrWhiteSpace(ProfileManager.GetLegacyCredentialRebindNotice()),
                "unproven legacy key must surface rebind notice");

            // 2. Existing product-config.json ([owner, peer], active=peer) WITH provider-settings.json pointing to owner:
            // provider-settings.json is mutable by ApplyActiveToCore, so an existing profile installation must STILL refuse migration.
            File.WriteAllText(
                settingsPath,
                """{"schema_version":3,"provider_type":"OpenAiCompatible","api_base_url":"https://api.owner.example/v1","text_model":"m1","api_key_configured":true}""");
            var existingMultiSeed = new CoreProductConfig
            {
                ActiveProfileId = peer.Id,
                LegacyGlobalKeyMigrated = false,
                Profiles = [new ProviderProfile(owner), new ProviderProfile(peer)],
            };
            File.WriteAllText(StoragePaths.ProductConfig, JsonSerializer.Serialize(existingMultiSeed));
            ProfileManager.ResetForTests();
            var existingMultiReloaded = ProfileManager.Load();
            Assert(!existingMultiReloaded.LegacyGlobalKeyMigrated,
                "existing multi-profile install must not trust provider-settings.json");
            Assert(CredentialStore.LoadApiKey(CredentialStore.DefaultTargetName) == "sk-legacy-cli-key",
                "legacy DefaultTargetName must stay preserved on existing multi-profile install");
            Assert(!CredentialStore.HasApiKey(owner.CredentialTarget) && !CredentialStore.HasApiKey(peer.CredentialTarget),
                "neither owner nor peer may receive key from mutable provider-settings.json");
            Assert(!string.IsNullOrWhiteSpace(ProfileManager.GetLegacyCredentialRebindNotice()),
                "must prompt rebind when existing profile install lacks independent original binding");

            // 3. Real end-to-end A-deleted-leaving-only-B: TryDeleteProfile runs real ApplyActiveToCore(peer) via Rust core,
            // overwriting provider-settings.json with peer; subsequent Load() must NOT bind A's legacy key to peer!
            var deleteCfg = new CoreProductConfig
            {
                ActiveProfileId = owner.Id,
                LegacyGlobalKeyMigrated = false,
                Profiles = [new ProviderProfile(owner), new ProviderProfile(peer)],
            };
            ProfileManager.Save(deleteCfg);
            Assert(ProfileManager.TryDeleteProfile(deleteCfg, owner.Id, out _, out _, out _),
                "deleting owner profile must succeed and apply peer to core");
            ProfileManager.Save(deleteCfg);
            ProfileManager.ResetForTests();
            var onlyPeerReloaded = ProfileManager.Load();
            Assert(onlyPeerReloaded.Profiles.Count == 1 && onlyPeerReloaded.Profiles[0].Id == peer.Id,
                "only peer must remain after deleting owner");
            Assert(!onlyPeerReloaded.LegacyGlobalKeyMigrated,
                "actual Load after deleting owner leaving only peer must NOT mark migrated");
            Assert(!CredentialStore.HasApiKey(peer.CredentialTarget),
                "peer must NEVER receive owner's legacy key after ApplyActiveToCore rewrites provider-settings.json");
            Assert(CredentialStore.LoadApiKey(CredentialStore.DefaultTargetName) == "sk-legacy-cli-key",
                "legacy global key must remain preserved");
            Assert(!string.IsNullOrWhiteSpace(ProfileManager.GetLegacyCredentialRebindNotice()),
                "must surface rebind notice in settings");
            Assert(!string.IsNullOrWhiteSpace(ProfileManager.TakeLegacyCredentialNotice()),
                "must surface startup tray notice");

            // 4. First-time upgrade from truly legacy format (NO product-config.json yet):
            // SeedFromLiveSettings may read provider-settings.json before any ApplyActiveToCore overwrite.
            if (File.Exists(StoragePaths.ProductConfig)) File.Delete(StoragePaths.ProductConfig);
            CoreBridge.SaveSettings(previousCore with
            {
                ProviderType = ProviderType.OpenAiCompatible,
                ApiBaseUrl = "https://api.owner.example/v1",
                TextEndpoint = "/chat/completions",
                VisionEndpoint = "/chat/completions",
                TextModel = "m1",
                VisionModel = string.Empty,
                ApiKeyConfigured = true,
            });
            ProfileManager.ResetForTests();
            var seeded = ProfileManager.Load();
            Assert(seeded.LegacyGlobalKeyMigrated,
                "first-time upgrade without product-config.json must complete one-time legacy credential migration");
            Assert(seeded.Profiles.Count == 1 && seeded.Profiles[0].Id == "default",
                "first-time legacy upgrade must seed single default profile");
            Assert(seeded.Profiles[0].CredentialOrigin == "https://api.owner.example:443",
                "seeded profile must bind CredentialOrigin to normalized legacy origin");
            Assert(string.IsNullOrEmpty(CredentialStore.LoadApiKey(CredentialStore.DefaultTargetName)),
                "one-time first upgrade migration must remove legacy DefaultTargetName");
            Assert(CredentialStore.LoadApiKey(seeded.Profiles[0].CredentialTarget) == "sk-legacy-cli-key",
                "seeded profile must receive legacy key on first-time upgrade");
            Assert(ProfileManager.GetLegacyCredentialRebindNotice() is null,
                "rebind notice must clear after successful first-time legacy migration");
            Assert(ProfileManager.TakeLegacyCredentialNotice() is null,
                "startup rebind notice must be cleared after successful first-time legacy migration");

            var members = new[] { FreeEngineProvider.Google, FreeEngineProvider.MyMemory, FreeEngineProvider.Auto }
                .Select(provider => ComparisonEngineRef.ForFreeProvider(provider)).ToArray();
            ShellSettingsStore.Update(s => s with
            {
                FreeEngineConsent = FreeEngineConsent.Allowed,
                DisabledFreeRoutes = [],
                TranslationComparison = new ComparisonSettings(true, members),
            });
            foreach (var selected in new[] { FreeEngineProvider.Google, FreeEngineProvider.Auto })
            {
                Assert(ProfileManager.TrySwitchToFreeEngine(selected, out var error), error);
                var saved = ShellSettingsStore.Load();
                Assert(saved.FreeEngineProvider == selected && saved.TranslationComparison is { Enabled: true } comparison &&
                    comparison.Engines!.SequenceEqual(members), "changing default must preserve all comparison lanes");
            }
            // Item 6: TrySwitchToFreeEngine(Auto) fails cleanly when all 4 concrete auto routes are disabled.
            ShellSettingsStore.Update(s => s with
            {
                FreeEngineConsent = FreeEngineConsent.Allowed,
                DisabledFreeRoutes = ["Google", "Bing", "Youdao", "MyMemory"],
            });
            var autoAllowed = ProfileManager.TrySwitchToFreeEngine(FreeEngineProvider.Auto, out var autoError);
            Assert(!autoAllowed && !string.IsNullOrWhiteSpace(autoError),
                "TrySwitchToFreeEngine(Auto) must fail when all auto-eligible free routes are disabled");
        }
        finally
        {
            try { CredentialStore.DeleteApiKey(CredentialStore.DefaultTargetName); } catch { }
            try { CredentialStore.DeleteApiKey("PopGlot/provider/default"); } catch { }
            try
            {
                if (hadOriginalSettingsFile && originalSettingsBytes is not null)
                    File.WriteAllBytes(settingsPath, originalSettingsBytes);
                else if (File.Exists(settingsPath))
                    File.Delete(settingsPath);
            }
            catch { }
            try
            {
                if (hadOriginalProductConfig && originalProductConfigBytes is not null)
                    File.WriteAllBytes(StoragePaths.ProductConfig, originalProductConfigBytes);
                else if (File.Exists(StoragePaths.ProductConfig))
                    File.Delete(StoragePaths.ProductConfig);
            }
            catch { }
            try { ShellSettingsStore.Save(previousShell); } catch { }
            try { ProfileManager.Save(previousConfig); } catch { }
            try { CoreBridge.SaveSettings(previousCore); } catch { }
            ProfileManager.ResetForTests();
        }
        return Task.CompletedTask;
    }

    private static async Task ReviewItem14And17WorkbenchSummaryAndIncrementalJsAsync()
    {
        // 1. C# backend check: config change cancels active RunSummaryTaskAsync cleanly via PumpSummaryDeltasAsync
        // while keeping incremental delta delivery O(N) without forcing snapshots.
        using var listener = new HttpListener();
        var port = Random.Shared.Next(20000, 45000);
        var prefix = $"http://127.0.0.1:{port}/";
        listener.Prefixes.Add(prefix);
        listener.Start();

        var oldConfig = ProfileManager.Load();
        var oldCore = CoreBridge.GetSettings();
        try
        {
            var serverTask = Task.Run(async () =>
            {
                var ctx = await listener.GetContextAsync();
                ctx.Response.StatusCode = 200;
                ctx.Response.ContentType = "text/event-stream; charset=utf-8";
                await using var writer = new StreamWriter(ctx.Response.OutputStream, new UTF8Encoding(false));
                await writer.WriteAsync("data: {\"choices\":[{\"delta\":{\"content\":\"第一部分要点\"}}]}\n\n");
                await writer.FlushAsync();
                await Task.Delay(150);
                // Mutate config revision mid-stream to simulate switching engines/settings in C#.
                ProfileManager.BumpRevision();
                await Task.Delay(300);
                try
                {
                    await writer.WriteAsync("data: {\"choices\":[{\"delta\":{\"content\":\"\" ,\"finish_reason\":\"stop\"}}]}\n\n");
                    await writer.FlushAsync();
                }
                catch
                {
                }
                ctx.Response.Close();
            });

            var profile = new ProviderProfile
            {
                Id = "wb-sum-test",
                Name = "Mock OpenAI",
                ExecutionKind = EngineExecutionKindNames.Format(EngineExecutionKind.NativeApi),
                ApiBaseUrl = prefix.TrimEnd('/'),
                TextModel = "gpt-4o-mini",
                ProviderType = ProviderType.OpenAiCompatible,
                IsEnabled = true,
            };
            ProfileManager.Save(new CoreProductConfig
            {
                ActiveProfileId = profile.Id,
                PreferFreeEngine = false,
                Profiles = [profile],
            });
            CoreBridge.SaveSettings(CoreBridge.GetSettings() with { NetworkEnabled = true, SafeDevMode = false });
            CredentialStore.SaveApiKey("sk-loopback-test-key", ProfileManager.ResolveCredentialTargetFor(profile));
            var coordinator = new TranslationCoordinator();
            var snapshot = coordinator.CreateSummarySnapshot("Source text to summarize", "en", "zh-CN", TextTaskKind.Summarize, 101, profile.Id);

            var streamed = new StringBuilder();
            var cancelledByConfigChange = false;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                _ = await coordinator.RunSummaryTaskAsync(
                    snapshot,
                    cts.Token,
                    explicitProfileId: profile.Id,
                    onDeltaIncremental: (delta, offset, _) =>
                    {
                        if (offset == streamed.Length) streamed.Append(delta);
                    });
            }
            catch (OperationCanceledException) when (!cts.IsCancellationRequested)
            {
                cancelledByConfigChange = true;
            }
            Assert(cancelledByConfigChange, "config version change mid-summary must raise OperationCanceledException to end loading");
            Assert(streamed.ToString().Contains("第一部分要点", StringComparison.Ordinal),
                $"incremental summary delta must arrive prior to config-change cancel; got '{streamed}'");
            await Task.WhenAny(serverTask, Task.Delay(1000));
        }
        finally
        {
            try { listener.Stop(); } catch { }
            try { ProfileManager.Save(oldConfig); } catch { }
            try { CoreBridge.SaveSettings(oldCore); } catch { }
        }

        // 2. Node.js DOM/host harness testing actual WebUi/text-surfaces.js + WebUi/workbench.js behavior
        // for Item 14 (edit cancelSummary, summaryResult error partial preservation) & Item 17 (incremental DOM/delta + gap resync).
        var webUiDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "apps", "PopGlot.Windows", "WebUi"));
        if (!Directory.Exists(webUiDir))
        {
            webUiDir = Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, "apps", "PopGlot.Windows", "WebUi"));
        }
        var scriptPath = Path.Combine(Path.GetTempPath(), $"popglot-webui-harness-{Guid.NewGuid():N}.cjs");
        var harnessJs = $$"""
const fs = require('fs');
const path = require('path');
const vm = require('vm');
const assert = require('assert');

class TextNode {
  constructor(value) { this.nodeType = 3; this.nodeValue = String(value ?? ''); this.parentNode = null; }
  get textContent() { return this.nodeValue; }
  set textContent(v) { this.nodeValue = String(v ?? ''); }
  appendData(s) { this.nodeValue += String(s ?? ''); }
}

class DomEl {
  constructor(tag = 'div') {
    this.nodeType = 1;
    this.tagName = tag.toUpperCase();
    this._classes = new Set();
    this._attrs = new Map();
    this.dataset = {};
    this.style = {};
    this.children = [];
    this.childNodes = [];
    this._listeners = new Map();
    this.hidden = false;
    this.disabled = false;
    this.value = '';
    this.options = [];
    this.selectedIndex = -1;
    this.replaceChildrenCalls = 0;
  }
  get className() { return Array.from(this._classes).join(' '); }
  set className(v) {
    this._classes = new Set(String(v || '').split(/\s+/).filter(Boolean));
  }
  get classList() {
    const self = this;
    return {
      contains: c => self._classes.has(c),
      add: (...cs) => cs.forEach(c => self._classes.add(c)),
      remove: (...cs) => cs.forEach(c => self._classes.delete(c)),
      toggle: (c, force) => {
        if (force === undefined) {
          if (self._classes.has(c)) { self._classes.delete(c); return false; }
          self._classes.add(c); return true;
        }
        if (force) self._classes.add(c); else self._classes.delete(c);
        return Boolean(force);
      },
    };
  }
  setAttribute(k, v) { this._attrs.set(k, String(v)); if (k === 'class') this.className = v; if (k === 'id') this.id = String(v); }
  getAttribute(k) { return this._attrs.get(k) ?? null; }
  hasAttribute(k) { return this._attrs.has(k); }
  removeAttribute(k) { this._attrs.delete(k); }
  toggleAttribute(k, force) {
    const next = force === undefined ? !this._attrs.has(k) : Boolean(force);
    if (next) this._attrs.set(k, ''); else this._attrs.delete(k);
    return next;
  }
  insertAdjacentElement(_pos, ch) { return this.appendChild(ch); }
  getBoundingClientRect() { return { left: 0, top: 0, right: 100, bottom: 30, width: 100, height: 30 }; }
  addEventListener(t, fn) { if (!this._listeners.has(t)) this._listeners.set(t, []); this._listeners.get(t).push(fn); }
  removeEventListener() {}
  setPointerCapture() {}
  releasePointerCapture() {}
  scrollTo() {}
  dispatchEvent(ev) {
    ev.target = ev.target || this;
    ev.preventDefault = ev.preventDefault || (() => {});
    for (const fn of (this._listeners.get(ev.type) || [])) fn(ev);
  }
  focus() {}
  select() {}
  closest() { return null; }
  appendChild(ch) {
    this.childNodes.push(ch);
    if (ch.nodeType === 1) {
      this.children.push(ch);
      if (this.tagName === 'SELECT' && ch.tagName === 'OPTION') {
        this.options.push(ch);
      }
    }
    ch.parentNode = this;
    return ch;
  }
  append(...items) {
    for (const it of items) {
      this.appendChild(typeof it === 'string' ? new TextNode(it) : it);
    }
  }
  replaceWith(next) {
    if (!this.parentNode) return;
    const p = this.parentNode;
    const cnIdx = p.childNodes.indexOf(this);
    if (cnIdx >= 0) p.childNodes[cnIdx] = next;
    const chIdx = p.children.indexOf(this);
    if (chIdx >= 0 && next.nodeType === 1) p.children[chIdx] = next;
    next.parentNode = p;
  }
  replaceChildren(...items) {
    this.replaceChildrenCalls++;
    this.childNodes = [];
    this.children = [];
    if (this.tagName === 'SELECT') this.options = [];
    for (const it of items) this.appendChild(typeof it === 'string' ? new TextNode(it) : it);
  }
  get firstChild() { return this.childNodes[0] || null; }
  get firstElementChild() { return this.children[0] || null; }
  get childElementCount() { return this.children.length; }
  get textContent() { return this.childNodes.map(c => c.textContent).join(''); }
  set textContent(v) { this.replaceChildren(); if (v !== '' && v !== null && v !== undefined) this.appendChild(new TextNode(v)); }
  get innerHTML() { return this.textContent; }
  set innerHTML(v) { this.textContent = ''; }
  _matchSimple(sel) {
    if (sel.startsWith('#')) return this.id === sel.slice(1);
    const cls = sel.match(/\.([A-Za-z0-9_-]+)/g)?.map(s => s.slice(1)) || [];
    const attrM = sel.match(/\[data-lane="(\d+)"\]/);
    if (attrM && String(this.dataset.lane) !== attrM[1]) return false;
    const tagMatch = /^[A-Za-z0-9_-]+/.exec(sel);
    if (tagMatch && this.tagName !== tagMatch[0].toUpperCase()) return false;
    return cls.every(c => this._classes.has(c));
  }
  querySelectorAll(sel) {
    const out = [];
    const matchChain = (node, chain) => {
      if (chain.length === 1) {
        const walk = cur => {
          for (const ch of cur.children) {
            if (ch._matchSimple(chain[0]) && !out.includes(ch)) out.push(ch);
            walk(ch);
          }
        };
        walk(node);
        return;
      }
      const roots = [];
      const findRoots = cur => {
        for (const ch of cur.children) {
          if (ch._matchSimple(chain[0])) roots.push(ch);
          findRoots(ch);
        }
      };
      findRoots(node);
      for (const r of roots) matchChain(r, chain.slice(1));
    };
    for (const part of sel.split(',')) {
      const chain = part.trim().split(/\s+/).filter(Boolean);
      if (chain.length > 0) matchChain(this, chain);
    }
    return out;
  }
  querySelector(sel) { return this.querySelectorAll(sel)[0] || null; }
  cloneNode() { return new DomEl(this.tagName); }
}

const byId = new Map();
const rootDoc = new DomEl('body');
function ensureEl(id, tag = 'div') {
  if (!byId.has(id)) {
    const e = new DomEl(tag);
    e.id = id;
    byId.set(id, e);
    rootDoc.appendChild(e);
  }
  return byId.get(id);
}
for (const [id, tag] of [
  ['wbContentArea', 'div'], ['wbSrcInput', 'textarea'], ['wbSrcLang', 'select'], ['wbTgtLang', 'select'],
  ['wbSwapLang', 'button'], ['wbStyleWrap', 'div'], ['wbStyleSel', 'select'], ['wbRunBtn', 'button'],
  ['wbStopBtn', 'button'], ['wbSrcSpeakBtn', 'button'], ['wbSrcCopyBtn', 'button'], ['wbSrcClearBtn', 'button'],
  ['wbPopFloatBtn', 'button'], ['wbJumpEnginesBtn', 'button'], ['wbInlineAlert', 'div'],
  ['engToggleStrip', 'div'], ['wbEngOverflowWrap', 'div'], ['wbEngOverflowBtn', 'button'],
  ['wbEngOverflowMenu', 'div'], ['wbEngCountBadge', 'span'], ['themeToggleBtn', 'button'],
  ['wbGuideTip', 'div'], ['wbDismissGuideTip', 'button'], ['helpTabs', 'div'], ['helpBody', 'div'],
]) {
  ensureEl(id, tag);
}

const posted = [];
const hostListeners = [];
const sandbox = {
  Node: { TEXT_NODE: 3, ELEMENT_NODE: 1 },
  console,
  setTimeout: (fn) => { sandbox._timers.push(fn); return sandbox._timers.length; },
  clearTimeout: () => {},
  queueMicrotask: (fn) => Promise.resolve().then(fn),
  requestAnimationFrame: (fn) => { sandbox._rafs.push(fn); return sandbox._rafs.length; },
  cancelAnimationFrame: () => {},
  _timers: [],
  _rafs: [],
  localStorage: { getItem: () => null, setItem: () => {} },
  navigator: {},
  addEventListener: () => {},
  removeEventListener: () => {},
  matchMedia: () => ({ matches: false, addEventListener: () => {} }),
  document: {
    documentElement: new DomEl('html'),
    activeElement: null,
    head: new DomEl('head'),
    body: rootDoc,
    contains: () => true,
    createElement: tag => new DomEl(tag),
    createElementNS: (_ns, tag) => new DomEl(tag),
    createTextNode: s => new TextNode(s),
    addEventListener: () => {},
    getElementById: id => ensureEl(id),
    querySelector: sel => sel.startsWith('#') ? ensureEl(sel.slice(1)) : rootDoc.querySelector(sel),
    querySelectorAll: sel => rootDoc.querySelectorAll(sel),
  },
  window: null,
};
sandbox.window = sandbox;
sandbox.chrome = {
  webview: {
    postMessage: msg => posted.push(msg),
    addEventListener: (_type, fn) => hostListeners.push(fn),
  },
};

const webUiDir = {{JsonSerializer.Serialize(webUiDir)}};
vm.runInNewContext(fs.readFileSync(path.join(webUiDir, 'text-surfaces.js'), 'utf8'), sandbox);
vm.runInNewContext(fs.readFileSync(path.join(webUiDir, 'workbench.js'), 'utf8'), sandbox);

const emitFromHost = data => hostListeners.forEach(fn => fn({ data }));
const flushFrames = () => {
  while (sandbox._rafs.length > 0) {
    const q = sandbox._rafs.splice(0, sandbox._rafs.length);
    q.forEach(fn => fn());
  }
};

// 1. Init with 1 engine + source text
emitFromHost({
  type: 'init',
  theme: 'dark',
  sources: [{ tag: 'auto', displayName: '自动' }],
  targets: [{ tag: 'zh-CN', displayName: '简中' }],
  styles: [{ Id: 'faithful', Name: '忠实', Enabled: true }],
  activeStyleId: 'faithful',
  engines: [{ Key: 'Profile:p1', Kind: 'Profile', Id: 'p1', Name: 'GPT-5', Enabled: true, IsConfigured: true, IsAvailable: true, SupportsSummary: true }],
  activeEngineKey: 'Profile:p1',
  wbRoutes: 1,
});
ensureEl('wbSrcInput', 'textarea').value = 'Hello world';
ensureEl('wbSrcInput').dispatchEvent({ type: 'input' });

// 2. Run translation and test incremental stream deltas avoid replaceChildren once started.
ensureEl('wbRunBtn').dispatchEvent({ type: 'click' });
const translateMsg = posted.find(m => typeof m.source === 'string' && !m.type);
assert(translateMsg, 'expected translation postMessage');
const reqId = translateMsg.requestId;

emitFromHost({
  Lane: 0,
  Delta: '你好',
  Offset: 0,
  TotalLength: 2,
  Seq: 1,
  Running: true,
  RequestId: reqId,
  Meta: { Label: 'GPT-5', Detail: '', BrandKey: 'openai', SupportsSummary: true, ProfileId: 'p1' },
});
flushFrames();

const laneText = rootDoc.querySelector('.res-card .lane-text');
assert(laneText && laneText.textContent === '你好', 'first delta must render');
const replaceCallsAfterFirst = laneText.replaceChildrenCalls;

emitFromHost({ Lane: 0, Delta: '，世界', Offset: 2, TotalLength: 5, Seq: 2, Running: true, RequestId: reqId });
emitFromHost({ Lane: 0, Delta: '！', Offset: 5, TotalLength: 6, Seq: 3, Running: true, RequestId: reqId });
flushFrames();
assert.strictEqual(laneText.textContent, '你好，世界！', 'incremental deltas in same frame and next frame must concatenate cleanly');
assert.strictEqual(laneText.replaceChildrenCalls, replaceCallsAfterFirst, 'streaming text updates must use appendData without replaceChildren');

// Offset gap must trigger resyncStream without corrupting current text.
emitFromHost({ Lane: 0, Delta: 'bad-gap', Offset: 99, TotalLength: 106, Seq: 4, Running: true, RequestId: reqId });
flushFrames();
assert(posted.some(m => m.type === 'resyncStream' && m.lane === 0 && m.requestId === reqId), 'offset gap must trigger resyncStream');
assert.strictEqual(laneText.textContent, '你好，世界！', 'gapped delta must not corrupt accumulated display');

// Finish translation
emitFromHost({
  type: 'translationResult',
  requestId: reqId,
  results: [{ Label: 'GPT-5', Text: '你好，世界！', Error: null, BrandKey: 'openai', SupportsSummary: true, ProfileId: 'p1' }],
});

// 3. Test summary lifecycle (Item 14): click summarize -> stream delta -> error preserves partial; edit cancels via cancelSummary.
const sumBtn = rootDoc.querySelector('.res-card .lane-sum-btn');
sumBtn.dispatchEvent({ type: 'click' });
const sumMsg1 = posted.filter(m => m.type === 'summarize').pop();
assert(sumMsg1, 'clicking summarize must post summarize');
emitFromHost({ type: 'summaryDelta', targetKey: 'lane:0', requestId: sumMsg1.requestId, delta: '要点一：', offset: 0, totalLength: 4, seq: 1 });
flushFrames();
emitFromHost({ type: 'summaryDelta', targetKey: 'lane:0', requestId: sumMsg1.requestId, delta: '核心逻辑。', offset: 4, totalLength: 9, seq: 2 });
flushFrames();
// Send a gap -> expects resyncSummary
emitFromHost({ type: 'summaryDelta', targetKey: 'lane:0', requestId: sumMsg1.requestId, delta: 'lost', offset: 99, totalLength: 103, seq: 3 });
flushFrames();
assert(posted.some(m => m.type === 'resyncSummary' && m.targetKey === 'lane:0' && m.requestId === sumMsg1.requestId), 'summary offset gap must trigger resyncSummary');

// Terminal error with empty text must keep streamed partial text!
emitFromHost({ type: 'summaryResult', targetKey: 'lane:0', requestId: sumMsg1.requestId, text: '', error: 'upstream interrupted' });
const noteBox = rootDoc.querySelector('.res-card .lane-note');
assert(noteBox.textContent.includes('要点一：核心逻辑。') && noteBox.textContent.includes('upstream interrupted'),
  'summaryResult error must preserve streamed partial summary text alongside error');

// Re-init card and test edit cancelling an active summary cleanly.
emitFromHost({
  type: 'init',
  theme: 'dark',
  sources: [{ tag: 'auto', displayName: '自动' }],
  targets: [{ tag: 'zh-CN', displayName: '简中' }],
  styles: [{ Id: 'faithful', Name: '忠实', Enabled: true }],
  activeStyleId: 'faithful',
  engines: [{ Key: 'Profile:p1', Kind: 'Profile', Id: 'p1', Name: 'GPT-5', Enabled: true, IsConfigured: true, IsAvailable: true, SupportsSummary: true }],
  activeEngineKey: 'Profile:p1',
  wbRoutes: 1,
});
ensureEl('wbSrcInput').value = 'Another source';
ensureEl('wbSrcInput').dispatchEvent({ type: 'input' });
ensureEl('wbRunBtn').dispatchEvent({ type: 'click' });
const req2 = posted.filter(m => typeof m.source === 'string' && !m.type).pop().requestId;
emitFromHost({ type: 'translationResult', requestId: req2, results: [{ Label: 'GPT-5', Text: '另一段译文', Error: null, SupportsSummary: true, ProfileId: 'p1' }] });
rootDoc.querySelector('.res-card .lane-sum-btn').dispatchEvent({ type: 'click' });
const sumMsg2 = posted.filter(m => m.type === 'summarize').pop();
ensureEl('wbSrcInput').value = 'Edited while summarizing';
ensureEl('wbSrcInput').dispatchEvent({ type: 'input' });
assert(posted.some(m => m.type === 'cancelSummary' && m.targetKey === 'lane:0' && m.requestId === sumMsg2.requestId),
  'editing source while summary is active must post cancelSummary with exact targetKey and requestId');
console.log('WEBUI_HARNESS_PASS');
""";

        File.WriteAllText(scriptPath, harnessJs, Encoding.UTF8);
        try
        {
            var psi = new ProcessStartInfo("node", $"\"{scriptPath}\"")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var proc = Process.Start(psi)!;
            var stdout = await proc.StandardOutput.ReadToEndAsync();
            var stderr = await proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync();
            Assert(proc.ExitCode == 0 && stdout.Contains("WEBUI_HARNESS_PASS", StringComparison.Ordinal),
                $"WebUI JS harness failed (exit={proc.ExitCode}):\n{stdout}\n{stderr}");
        }
        finally
        {
            try { File.Delete(scriptPath); } catch { }
        }
    }
}
