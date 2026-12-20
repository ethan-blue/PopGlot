using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text.Json;
using PopGlot.Windows.Services;

namespace PopGlot.Windows.PureTests;

internal static class PerformanceOptimizationTests
{
    private static void True(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    private static void Equal<T>(T expected, T actual, string message = "")
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"{message}: expected <{expected}>, got <{actual}>.");
        }
    }

    public static void GlossaryStoreCacheAndRevision(string root)
    {
        var previousRoot = StoragePaths.RootOverride;
        var dir = Path.Combine(root, $"perf-glossary-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            StoragePaths.RootOverride = dir;
            GlossaryStore.InvalidateCacheForTests();

            // Missing file caches empty list and does not bump revision on repeat reads.
            var empty1 = GlossaryStore.Load();
            var revAfterMissing = GlossaryStore.Revision;
            var empty2 = GlossaryStore.Load();
            Equal(0, empty1.Count, "missing glossary should return empty");
            True(ReferenceEquals(empty1, empty2), "repeat load of missing glossary should reuse cached empty list");
            Equal(revAfterMissing, GlossaryStore.Revision, "cache hit must not bump glossary revision");

            // Save updates cache immediately and bumps revision.
            var saved = GlossaryStore.Save([new GlossaryEntry("latency", "延迟", false, true)]);
            var revAfterSave = GlossaryStore.Revision;
            True(revAfterSave > revAfterMissing, "Save must bump glossary revision");
            var hit1 = GlossaryStore.Load();
            var hit2 = GlossaryStore.Load();
            True(ReferenceEquals(saved, hit1) && ReferenceEquals(hit1, hit2),
                "subsequent loads after Save must hit in-memory cache without re-reading");
            Equal(revAfterSave, GlossaryStore.Revision, "cache hit after Save must keep revision stable");

            // External file modification invalidates cache and bumps revision.
            // Invalidation is watcher-assisted (zero-syscall renders), so the
            // notification is asynchronous: wait for it, bounded, and fail
            // loudly if the watcher never reports the change.
            var externalPayload = JsonSerializer.Serialize(new[]
            {
                new GlossaryEntry("latency", "延迟", false, true),
                new GlossaryEntry("throughput", "吞吐量", false, true),
            });
            var dirtyBeforeWrite = GlossaryStore.DirtyMarkCount;
            File.WriteAllText(GlossaryStore.FilePath, externalPayload);
            File.SetLastWriteTimeUtc(GlossaryStore.FilePath, DateTime.UtcNow.AddSeconds(5));
            True(SpinWait.SpinUntil(() => GlossaryStore.DirtyMarkCount > dirtyBeforeWrite, TimeSpan.FromSeconds(3)),
                "watcher must mark the glossary dirty after an external rewrite");
            var reloaded = GlossaryStore.Load();
            Equal(2, reloaded.Count, "external rewrite must invalidate glossary cache");
            True(GlossaryStore.Revision > revAfterSave, "external reload must bump glossary revision");

            // External deletion invalidates cache.
            var revBeforeDelete = GlossaryStore.Revision;
            var dirtyBeforeDelete = GlossaryStore.DirtyMarkCount;
            File.Delete(GlossaryStore.FilePath);
            True(SpinWait.SpinUntil(() => GlossaryStore.DirtyMarkCount > dirtyBeforeDelete, TimeSpan.FromSeconds(3)),
                "watcher must mark the glossary dirty after an external delete");
            var afterDelete = GlossaryStore.Load();
            Equal(0, afterDelete.Count, "external delete must invalidate glossary cache");
            True(GlossaryStore.Revision > revBeforeDelete, "external delete must bump glossary revision");

            // Unchanged file under a live watcher: repeated renders do ZERO
            // filesystem work (no File.Exists, no stat) — same instance,
            // stable revision.
            var revClean = GlossaryStore.Revision;
            var clean1 = GlossaryStore.Load();
            var clean2 = GlossaryStore.Load();
            True(ReferenceEquals(clean1, clean2), "clean watcher-backed loads must reuse the cached list");
            Equal(revClean, GlossaryStore.Revision, "clean watcher-backed loads must not bump revision");
        }
        finally
        {
            StoragePaths.RootOverride = previousRoot;
            GlossaryStore.InvalidateCacheForTests();
        }
    }

    public static void CustomTranslationApiCacheAndRevision(string root)
    {
        var previousRoot = StoragePaths.RootOverride;
        var dir = Path.Combine(root, $"perf-custom-api-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            StoragePaths.RootOverride = dir;
            CustomTranslationApi.InvalidateCacheForTests();

            // Missing store caches empty result.
            var empty1 = CustomTranslationApi.LoadStore();
            var empty2 = CustomTranslationApi.LoadStore();
            Equal(0, empty1.Items.Count, "missing custom API store should be empty");
            True(ReferenceEquals(empty1, empty2), "repeat LoadStore on missing files should hit cache");

            // SaveEntry updates cache immediately and bumps revision.
            var rev0 = CustomTranslationApi.Revision;
            var saved = CustomTranslationApi.SaveEntry(new CustomTranslationApiOptions(
                Name: "Fast Endpoint",
                Endpoint: "https://translate.example.com/v1",
                Id: "fast-1"), setActive: true);
            var rev1 = CustomTranslationApi.Revision;
            True(rev1 > rev0, "SaveEntry must bump CustomTranslationApi.Revision");
            var loaded1 = CustomTranslationApi.LoadStore();
            var loaded2 = CustomTranslationApi.LoadStore();
            True(ReferenceEquals(loaded1, loaded2), "LoadStore after SaveEntry must reuse cached store");
            Equal(1, loaded1.Items.Count, "saved entry must be present");
            Equal(saved.Id, loaded1.ActiveId, "saved entry must be active");

            // External rewrite of list file invalidates cache.
            var listPath = Path.Combine(StoragePaths.CoreConfigDirectory, "custom-translation-api-list.json");
            var externalStore = new CustomTranslationApiStore(
                "ext-2",
                [
                    new CustomTranslationApiOptions(Name: "External A", Endpoint: "https://a.example.com/t", Id: "ext-1"),
                    new CustomTranslationApiOptions(Name: "External B", Endpoint: "https://b.example.com/t", Id: "ext-2"),
                ]);
            File.WriteAllText(listPath, JsonSerializer.Serialize(externalStore));
            File.SetLastWriteTimeUtc(listPath, DateTime.UtcNow.AddSeconds(5));
            var reloaded = CustomTranslationApi.LoadStore();
            Equal(2, reloaded.Items.Count, "external rewrite must invalidate custom API cache");
            Equal("ext-2", reloaded.ActiveId, "external active id must reload");

            // DeleteEntry updates cache immediately and bumps revision.
            var revBeforeDelete = CustomTranslationApi.Revision;
            var deletedStore = CustomTranslationApi.DeleteEntry("ext-1");
            Equal(1, deletedStore.Items.Count, "DeleteEntry should return store with item removed");
            True(CustomTranslationApi.Revision > revBeforeDelete, "DeleteEntry must bump revision");
            var afterDelete1 = CustomTranslationApi.LoadStore();
            var afterDelete2 = CustomTranslationApi.LoadStore();
            Equal(1, afterDelete1.Items.Count, "deleted entry must be removed from cache");
            True(ReferenceEquals(afterDelete1, afterDelete2), "LoadStore after DeleteEntry must stay cached");
        }
        finally
        {
            StoragePaths.RootOverride = previousRoot;
            CustomTranslationApi.InvalidateCacheForTests();
        }
    }

    public static async Task OcrBitmapPoolSingleDecodeAndScaleCacheAsync()
    {
        byte[] pngBytes;
        using (var bmp = new Bitmap(24, 12, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.White);
                g.FillRectangle(Brushes.Black, 2, 2, 20, 8);
            }
            using var ms = new MemoryStream();
            bmp.Save(ms, ImageFormat.Png);
            pngBytes = ms.ToArray();
        }

        var pool = new WindowsOcrService.OcrBitmapPool(pngBytes);
        try
        {
            var bmp1a = await pool.GetScaledBitmapAsync(1, CancellationToken.None);
            var bmp1b = await pool.GetScaledBitmapAsync(1, CancellationToken.None);
            True(ReferenceEquals(bmp1a, bmp1b), "repeated 1x requests must reuse cached SoftwareBitmap");
            Equal(1, pool.DecodeCount, "1x scale must decode only once");
            Equal(24, bmp1a.PixelWidth, "1x width must match source");
            Equal(12, bmp1a.PixelHeight, "1x height must match source");

            var bmp2a = await pool.GetScaledBitmapAsync(2, CancellationToken.None);
            var bmp2b = await pool.GetScaledBitmapAsync(2, CancellationToken.None);
            True(ReferenceEquals(bmp2a, bmp2b), "repeated 2x requests must reuse cached SoftwareBitmap");
            Equal(2, pool.DecodeCount, "2x scale must decode once without re-decoding 1x");
            Equal(48, bmp2a.PixelWidth, "2x width must be doubled");
            Equal(24, bmp2a.PixelHeight, "2x height must be doubled");
        }
        finally
        {
            pool.Dispose();
        }

        var threwDisposed = false;
        try
        {
            await pool.GetScaledBitmapAsync(1, CancellationToken.None);
        }
        catch (ObjectDisposedException)
        {
            threwDisposed = true;
        }
        True(threwDisposed, "disposed OcrBitmapPool must reject further bitmap requests");
    }

    public static async Task ClipboardSignalWakesImmediatelyAsync()
    {
        var wait1 = ClipboardSelectionService.WaitForClipboardChangedAsync();
        True(!wait1.IsCompleted, "fresh clipboard signal must start pending");

        ClipboardSelectionService.NotifyClipboardChanged();
        var completed = await Task.WhenAny(wait1, Task.Delay(500));
        True(ReferenceEquals(completed, wait1) && wait1.IsCompletedSuccessfully,
            "NotifyClipboardChanged must wake waiting task immediately");

        var wait2 = ClipboardSelectionService.WaitForClipboardChangedAsync();
        True(!ReferenceEquals(wait1, wait2) && !wait2.IsCompleted,
            "after wakeup, subsequent waiters must receive a fresh pending signal");
    }

    public static void AllManagedPInvokeEntryPointsResolveCleanly()
    {
        var assembly = typeof(App).Assembly;
        var checkedCount = 0;
        foreach (var type in assembly.GetTypes())
        {
            if (type.DeclaringType == typeof(CoreBridge))
            {
                continue;
            }
            foreach (var method in type.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static))
            {
                if ((method.Attributes & System.Reflection.MethodAttributes.PinvokeImpl) == 0)
                {
                    continue;
                }
                if (!Environment.Is64BitProcess && method.Name.Contains("Ptr64", StringComparison.Ordinal))
                {
                    continue;
                }
                System.Runtime.InteropServices.Marshal.Prelink(method);
                checkedCount++;
            }
        }
        True(checkedCount >= 40, $"expected to prelink all Win32 & FFI P/Invoke stubs, prelinked {checkedCount}");
    }

    public static void ThemeIdempotenceAndWebUiAutoEnablePolicy()
    {
        var prevHc = ThemeService.HighContrastTestOverride;
        var prevDisable = Environment.GetEnvironmentVariable("POPGLOT_DISABLE_WEBVIEW2");
        var prevEnable = Environment.GetEnvironmentVariable("POPGLOT_ENABLE_WEBVIEW2");
        var events = 0;
        EventHandler handler = (_, _) => events++;
        ThemeService.ThemeChanged += handler;
        try
        {
            ThemeService.HighContrastTestOverride = false;
            ThemeService.Apply(ThemePreference.Dark);
            events = 0;

            // Repeating the already-resolved theme must be a no-op with zero ThemeChanged broadcasts.
            ThemeService.Apply(ThemePreference.Dark);
            ThemeService.ApplyResolved();
            Equal(0, events, "applying an unchanged theme must not emit redundant ThemeChanged events");

            // Actual Dark -> Light -> Dark transitions must emit once per transition.
            ThemeService.Apply(ThemePreference.Light);
            Equal(1, events, "Dark -> Light must emit ThemeChanged once");
            True(!ThemeService.IsDark, "Light preference resolves IsDark=false");

            ThemeService.Apply(ThemePreference.Light);
            Equal(1, events, "repeating Light must not emit redundant ThemeChanged");

            ThemeService.Apply(ThemePreference.Dark);
            Equal(2, events, "Light -> Dark must emit ThemeChanged once");
            True(ThemeService.IsDark, "Dark preference resolves IsDark=true");

            // HighContrast dictionary helper restores mutable brushes cleanly.
            var dict = new System.Windows.ResourceDictionary();
            ThemeService.ApplyHighContrastOverrides(dict);
            True(dict["ShadowBrush"] is System.Windows.Media.SolidColorBrush { IsFrozen: false } sb &&
                 sb.Color == System.Windows.Media.Colors.Transparent,
                "ShadowBrush in high contrast must remain a mutable SolidColorBrush");

            // Headless test process without App.Current must not auto-enable WebView2 unless forced.
            Environment.SetEnvironmentVariable("POPGLOT_DISABLE_WEBVIEW2", null);
            Environment.SetEnvironmentVariable("POPGLOT_ENABLE_WEBVIEW2", null);
            True(!CompactWebUiHost.ShouldAutoEnableByDefault(),
                "headless test host without PopGlot.Windows.App must not auto-spawn WebView2");

            Environment.SetEnvironmentVariable("POPGLOT_ENABLE_WEBVIEW2", "1");
            True(CompactWebUiHost.ShouldAutoEnableByDefault(),
                "POPGLOT_ENABLE_WEBVIEW2=1 explicitly opts into WebView2");

            Environment.SetEnvironmentVariable("POPGLOT_DISABLE_WEBVIEW2", "1");
            True(!CompactWebUiHost.ShouldAutoEnableByDefault(),
                "POPGLOT_DISABLE_WEBVIEW2=1 always wins over POPGLOT_ENABLE_WEBVIEW2=1");
        }
        finally
        {
            ThemeService.ThemeChanged -= handler;
            ThemeService.HighContrastTestOverride = prevHc;
            Environment.SetEnvironmentVariable("POPGLOT_DISABLE_WEBVIEW2", prevDisable);
            Environment.SetEnvironmentVariable("POPGLOT_ENABLE_WEBVIEW2", prevEnable);
        }
    }
}
