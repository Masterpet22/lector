using System.IO.Compression;
using System.Text;
using NebulaReader.Models;
using NebulaReader.Services;
using SkiaSharp;
using Xunit;

namespace NebulaReader.Tests;

public class PhaseThreeOptimizationTests
{
    private static SKBitmap CreateSolidBitmap(int width, int height, SKColor color)
    {
        var bmp = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(color);
        return bmp;
    }

    [Fact]
    public async Task PageCacheService_TryDrawPage_DoesNotHoldLockAndKeepsBitmapsAliveDuringConcurrentEvictionAndFittedSwap()
    {
        using var cache = new PageCacheService(maxCachedBytes: 64L * 1024 * 1024, createGpuImage: false);
        cache.StoreBitmapInRange("book-1", 0, CreateSolidBitmap(400, 400, SKColors.Purple), 0, 5);
        cache.SetFittedBitmap("book-1", 0, CreateSolidBitmap(200, 200, SKColors.Cyan), fittedWidthPx: 200);

        using var enteredDraw = new ManualResetEventSlim(false);
        using var releaseDraw = new ManualResetEventSlim(false);
        SKColor? pixelBeforeEvict = null;
        SKColor? pixelAfterEvict = null;
        SKImage? receivedImage = null;

        var drawTask = Task.Factory.StartNew(() =>
        {
            var drawn = cache.TryDrawPage("book-1", 0, preferredFitWidthPx: 200, (image, bitmap) =>
            {
                receivedImage = image;
                pixelBeforeEvict = bitmap.GetPixel(10, 10);
                enteredDraw.Set();
                Assert.True(releaseDraw.Wait(TimeSpan.FromSeconds(5)));
                // Even after concurrent fitted replacement and page eviction, the pinned bitmap must stay valid.
                Assert.NotEqual(IntPtr.Zero, bitmap.Handle);
                pixelAfterEvict = bitmap.GetPixel(10, 10);
            });
            Assert.True(drawn);
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        Assert.True(enteredDraw.Wait(TimeSpan.FromSeconds(5)));

        // Must complete immediately without deadlocking against TryDrawPage!
        var concurrentOpTask = Task.Factory.StartNew(() =>
        {
            Assert.True(cache.ContainsPage("book-1", 0));
            cache.SetFittedBitmap("book-1", 0, CreateSolidBitmap(200, 200, SKColors.Yellow), fittedWidthPx: 200);
            cache.StoreBitmapInRange("book-1", 2, CreateSolidBitmap(200, 200, SKColors.Green), 1, 5);
            cache.EvictOutsideRange("book-1", 1, 5);
            Assert.False(cache.ContainsPage("book-1", 0));
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        var completedInTime = await Task.WhenAny(concurrentOpTask, Task.Delay(TimeSpan.FromSeconds(3))) == concurrentOpTask;
        Assert.True(completedInTime, "PageCacheService held its internal lock across drawAction.");
        await concurrentOpTask;

        releaseDraw.Set();
        await drawTask;

        Assert.Null(receivedImage);
        Assert.Equal(SKColors.Cyan, pixelBeforeEvict);
        Assert.Equal(SKColors.Cyan, pixelAfterEvict);
    }

    [Fact]
    public void PageCacheService_EnforcesMemoryBudgetInBytesAndSkipsGpuImageWhenDisabled()
    {
        // Each 200x200 Rgba8888 bitmap is 160,000 bytes.
        const long singlePageBytes = 200L * 200L * 4L;
        using var cpuCache = new PageCacheService(maxCachedBytes: singlePageBytes * 2 + 1024, createGpuImage: false);

        cpuCache.StoreBitmapInRange("b1", 0, CreateSolidBitmap(200, 200, SKColors.Red), 0, 10);
        Assert.Equal(singlePageBytes, cpuCache.CurrentCachedBytes);

        cpuCache.StoreBitmapInRange("b1", 1, CreateSolidBitmap(200, 200, SKColors.Green), 0, 10);
        Assert.Equal(singlePageBytes * 2, cpuCache.CurrentCachedBytes);

        // Storing page 5 exceeds budget -> farthest page (0) must be evicted while page 5 and page 1 remain.
        cpuCache.StoreBitmapInRange("b1", 5, CreateSolidBitmap(200, 200, SKColors.Blue), 0, 10);
        Assert.True(cpuCache.CurrentCachedBytes <= cpuCache.MaxCachedBytes);
        Assert.True(cpuCache.ContainsPage("b1", 5));
        Assert.True(cpuCache.ContainsPage("b1", 1));
        Assert.False(cpuCache.ContainsPage("b1", 0));

        // When createGpuImage is true, SKImage is created and accounted in memory budget.
        using var gpuCache = new PageCacheService(maxCachedBytes: singlePageBytes * 10, createGpuImage: true);
        gpuCache.StoreBitmapInRange("b1", 0, CreateSolidBitmap(200, 200, SKColors.Orange), 0, 5);
        Assert.Equal(singlePageBytes * 2, gpuCache.CurrentCachedBytes);
        SKImage? drawnImg = null;
        Assert.True(gpuCache.TryDrawPage("b1", 0, null, (img, _) => drawnImg = img));
        Assert.NotNull(drawnImg);
    }

    [Fact]
    public void ThumbnailLruCache_PromotesOnReadAndEvictsByEntriesAndBytes()
    {
        var cache = new ThumbnailLruCache(maxEntries: 3, maxBytes: 100);

        cache.Set(0, new byte[30]);
        cache.Set(1, new byte[30]);
        cache.Set(2, new byte[30]);
        Assert.Equal(3, cache.Count);
        Assert.Equal(90, cache.CurrentBytes);

        // Touch page 0 so page 1 becomes least recently used.
        Assert.True(cache.TryGet(0, out var hit0));
        Assert.Equal(30, hit0.Length);

        // Adding page 3 exceeds both count (3) and byte budget (100) -> evicts page 1.
        cache.Set(3, new byte[30]);
        Assert.Equal(3, cache.Count);
        Assert.True(cache.CurrentBytes <= 100);
        Assert.True(cache.TryGet(0, out _));
        Assert.False(cache.TryGet(1, out _));
        Assert.True(cache.TryGet(2, out _));
        Assert.True(cache.TryGet(3, out _));

        // Oversized item is ignored cleanly.
        cache.Set(99, new byte[200]);
        Assert.False(cache.TryGet(99, out _));

        cache.Clear();
        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.CurrentBytes);
    }

    [Fact]
    public async Task AsyncRenderPriorityGate_PausesBackgroundWorkWithoutPollingAndResumesOnDispose()
    {
        var gate = new AsyncRenderPriorityGate();
        await gate.WaitForIdleAsync();
        Assert.Equal(0, gate.ActiveCount);

        var scope1 = gate.EnterHighPriority();
        var scope2 = gate.EnterHighPriority();
        Assert.Equal(2, gate.ActiveCount);

        var waiter = gate.WaitForIdleAsync();
        Assert.False(waiter.IsCompleted);

        scope1.Dispose();
        Assert.Equal(1, gate.ActiveCount);
        Assert.False(waiter.IsCompleted);

        // Cancellable waiter must cancel cleanly while active renders continue.
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(40));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gate.WaitForIdleAsync(cts.Token));

        scope2.Dispose();
        Assert.Equal(0, gate.ActiveCount);

        var finished = await Task.WhenAny(waiter, Task.Delay(TimeSpan.FromSeconds(2))) == waiter;
        Assert.True(finished);
        await waiter;
    }

    [Fact]
    public void SolidArchiveDiskCache_CachesSequentiallyEnforcesBudgetAndDeletesTempDirOnDispose()
    {
        var rootDir = Path.Combine(Path.GetTempPath(), $"nebula_solid_test_{Guid.NewGuid():N}");
        string cacheDir;
        try
        {
            using (var cache = new SolidArchiveDiskCache(maxCachedBytes: 250, baseDirectory: rootDir))
            {
                cacheDir = cache.DirectoryPath;
                Assert.True(Directory.Exists(cacheDir));

                var data0 = Enumerable.Repeat((byte)0x11, 100).ToArray();
                var data1 = Enumerable.Repeat((byte)0x22, 100).ToArray();
                var data2 = Enumerable.Repeat((byte)0x33, 100).ToArray();

                using var mem0 = cache.Store(0, new MemoryStream(data0), returnMemoryCopy: true);
                Assert.NotNull(mem0);
                Assert.Equal(data0, mem0!.ToArray());

                Assert.Null(cache.Store(1, new MemoryStream(data1), returnMemoryCopy: false));
                Assert.Equal(2, cache.Count);
                Assert.Equal(200, cache.CurrentBytes);

                // Read page 0 to promote it as MRU, making page 1 the oldest.
                Assert.True(cache.TryOpenRead(0, out var read0));
                using (read0)
                {
                    Assert.Equal(data0, read0!.ToArray());
                }

                // Store page 2 (total would be 300 > 250) -> page 1 must be evicted from memory and disk.
                using var mem2 = cache.Store(2, new MemoryStream(data2), returnMemoryCopy: true);
                Assert.Equal(data2, mem2!.ToArray());
                Assert.True(cache.CurrentBytes <= 250);
                Assert.True(cache.TryOpenRead(0, out var read0Again));
                read0Again?.Dispose();
                Assert.False(cache.TryOpenRead(1, out _));
                Assert.False(File.Exists(Path.Combine(cacheDir, "page_1.bin")));
            }

            Assert.False(Directory.Exists(cacheDir));
        }
        finally
        {
            if (Directory.Exists(rootDir))
            {
                Directory.Delete(rootDir, recursive: true);
            }
        }
    }

    [Fact]
    public void ReadingTextStyle_SeparatesFontFaceFromThemeCssInPdfAdaptiveAndEpubHtml()
    {
        var fontsDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..",
            "NebulaReader", "Resources", "Fonts"));
        var previousLoader = TextFontCatalog.FontAssetLoader;
        try
        {
            TextFontCatalog.FontAssetLoader = name => File.ReadAllBytes(Path.Combine(fontsDir, name));

            var prefs = new BookReaderPreferences
            {
                TextFontFamily = TextFontFamily.Literata,
                TextFontPercent = 120,
                TextNightMode = true
            };

            var fontFaceCss = ReadingTextStyle.BuildFontFaceCss(prefs);
            var themeCss = ReadingTextStyle.BuildThemeAndTypeCss(prefs);

            Assert.Contains("@font-face{font-family:'Literata';", fontFaceCss);
            Assert.Contains("base64,", fontFaceCss);
            Assert.DoesNotContain("@font-face", themeCss);
            Assert.DoesNotContain("base64,", themeCss);
            Assert.Contains("font-family:'Literata'", themeCss);
            Assert.Contains("#121018", themeCss);
            Assert.Equal(fontFaceCss + themeCss, ReadingTextStyle.BuildCss(prefs));
            Assert.Equal(string.Empty, ReadingTextStyle.BuildFontFaceCss(prefs, fixedLayout: true));

            // PDF adaptable emits two independent style blocks.
            var pdfPage = new PdfTextPage(1, 595, 842,
                [new PdfTextElement("Prueba de estilos separados.", 40, 700, 500, 730)], []);
            var pdfHtml = PdfAdaptiveHtmlBuilder.Build(pdfPage, prefs);
            Assert.Contains("<style id='nebula-font-face'>@font-face{font-family:'Literata';", pdfHtml);
            Assert.Contains("<style id='nebula-reader-style'>", pdfHtml);
            var readerStyleStart = pdfHtml.IndexOf("<style id='nebula-reader-style'>", StringComparison.Ordinal);
            var readerStyleSection = pdfHtml[readerStyleStart..];
            Assert.DoesNotContain("@font-face", readerStyleSection);

            // EPUB emits two independent style blocks as well.
            using var epub = new EpubBookSource("Prueba", CreateMinimalEpubStream());
            var epubHtml = epub.BuildChapterHtml(0, prefs);
            Assert.Contains("id=\"nebula-font-face\"", epubHtml);
            Assert.Contains("id=\"nebula-reader-style\"", epubHtml);
            var epubReaderIdx = epubHtml.IndexOf("id=\"nebula-reader-style\"", StringComparison.Ordinal);
            Assert.DoesNotContain("@font-face", epubHtml[epubReaderIdx..]);
        }
        finally
        {
            TextFontCatalog.FontAssetLoader = previousLoader;
        }
    }

    private static MemoryStream CreateMinimalEpubStream()
    {
        var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteZipText(zip, "mimetype", "application/epub+zip");
            WriteZipText(zip, "META-INF/container.xml",
                """
                <?xml version="1.0" encoding="UTF-8"?>
                <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
                  <rootfiles>
                    <rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/>
                  </rootfiles>
                </container>
                """);
            WriteZipText(zip, "OEBPS/content.opf",
                """
                <?xml version="1.0" encoding="UTF-8"?>
                <package xmlns="http://www.idpf.org/2007/opf" version="3.0">
                  <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
                    <dc:title>EPUB Prueba</dc:title>
                  </metadata>
                  <manifest>
                    <item id="ch1" href="ch1.xhtml" media-type="application/xhtml+xml"/>
                  </manifest>
                  <spine>
                    <itemref idref="ch1"/>
                  </spine>
                </package>
                """);
            WriteZipText(zip, "OEBPS/ch1.xhtml",
                """
                <?xml version="1.0" encoding="UTF-8"?>
                <html xmlns="http://www.w3.org/1999/xhtml">
                  <head><title>Capítulo 1</title></head>
                  <body><p>Hola mundo en Nebula Reader.</p></body>
                </html>
                """);
        }
        ms.Position = 0;
        return ms;
    }

    private static void WriteZipText(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name);
        using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
        writer.Write(content);
    }
}
