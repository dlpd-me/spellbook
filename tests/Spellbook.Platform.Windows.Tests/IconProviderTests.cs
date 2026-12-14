using System.Diagnostics;
using Spellbook.Platform.Windows.Icons;
using Xunit;

namespace Spellbook.Platform.Windows.Tests;

/// <summary>アイコン取得のテスト。</summary>
public sealed class IconProviderTests
{
    [Theory]
    [InlineData("txt")]
    [InlineData("exe")]
    [InlineData("docx")]
    public void GetForExtension_ReturnsBgraBitmap(string extension)
    {
        var provider = new IconProvider();

        var icon = provider.GetForExtension(extension);

        Assert.NotNull(icon);
        Assert.True(icon.Width > 0);
        Assert.True(icon.Height > 0);
        Assert.Equal(icon.Width * icon.Height * 4, icon.Bgra.Length);
    }

    [Fact]
    public void GetForFolder_ReturnsBitmap()
    {
        var provider = new IconProvider();

        var icon = provider.GetForFolder();

        Assert.NotNull(icon);
        Assert.Equal(icon.Width * icon.Height * 4, icon.Bgra.Length);
    }

    [Fact]
    public void GetForExtension_NormalizesTheKey()
    {
        // 拡張子は小文字・ドットなしで 1 エントリ。
        var provider = new IconProvider();

        provider.GetForExtension("txt");
        provider.GetForExtension("TXT");
        provider.GetForExtension(".txt");
        provider.GetForExtension(".TXT");

        Assert.Equal(1, provider.CachedCount);
    }

    [Fact]
    public void SameExtension_IsCached()
    {
        var provider = new IconProvider();

        var first = provider.GetForExtension("txt");
        var second = provider.GetForExtension("txt");

        // キャッシュから同じインスタンスが返ること。
        Assert.Same(first, second);
        Assert.Equal(1, provider.CachedCount);
    }

    [Fact]
    public void FolderAndExtension_AreSeparateEntries()
    {
        var provider = new IconProvider();

        provider.GetForFolder();
        provider.GetForExtension("txt");

        Assert.Equal(2, provider.CachedCount);
    }

    [Fact]
    public void UnknownExtension_StillReturnsTheGenericIcon()
    {
        var provider = new IconProvider();

        // 実ファイルへ触れないため、存在しない拡張子でも既定のアイコンが返る。
        Assert.NotNull(provider.GetForExtension("zzunlikelyextension"));
    }

    [Fact]
    public void Cache_IsCappedAtCapacity()
    {
        var provider = new IconProvider();

        for (var i = 0; i < IconProvider.CacheCapacity + 50; i++)
        {
            provider.GetForExtension($"ext{i:D4}");
        }

        Assert.Equal(IconProvider.CacheCapacity, provider.CachedCount);
    }

    [Fact]
    public void Clear_EmptiesTheCache()
    {
        var provider = new IconProvider();
        provider.GetForExtension("txt");
        provider.GetForFolder();

        provider.Clear();

        Assert.Equal(0, provider.CachedCount);
    }

    [Fact]
    public void RepeatedLoads_DoNotLeakHandles()
    {
        // HICON を層外へ出さず即座に解放しているため、
        // 何度取得してもハンドルと GDI オブジェクトが増え続けないこと。
        var provider = new IconProvider();
        using var process = Process.GetCurrentProcess();

        // 計測前に一度走らせて、初期化に伴う増加を除く。
        for (var i = 0; i < 50; i++)
        {
            provider.Clear();
            provider.GetForExtension("txt");
            provider.GetForFolder();
        }

        process.Refresh();
        var handlesBefore = process.HandleCount;
        var gdiBefore = GetGdiObjectCount(process);

        for (var i = 0; i < 400; i++)
        {
            provider.Clear();
            provider.GetForExtension("txt");
            provider.GetForFolder();
        }

        process.Refresh();
        var handlesAfter = process.HandleCount;
        var gdiAfter = GetGdiObjectCount(process);

        // 800 回分のアイコン取得で、ハンドルが比例して増えていないこと。
        Assert.True(
            handlesAfter - handlesBefore < 100,
            $"ハンドルが増え続けている: {handlesBefore} -> {handlesAfter}");

        Assert.True(
            gdiAfter - gdiBefore < 100,
            $"GDI オブジェクトが増え続けている: {gdiBefore} -> {gdiAfter}");
    }

    [Fact]
    public void ConcurrentAccess_IsSafe()
    {
        var provider = new IconProvider();

        Parallel.For(0, 200, i =>
        {
            provider.GetForExtension(i % 2 == 0 ? "txt" : "docx");
            provider.GetForFolder();
        });

        Assert.Equal(3, provider.CachedCount);
    }

    /// <summary>プロセスの GDI オブジェクト数。</summary>
    private static int GetGdiObjectCount(Process process) =>
        GetGuiResources(process.Handle, 0);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetGuiResources(IntPtr hProcess, int uiFlags);
}
