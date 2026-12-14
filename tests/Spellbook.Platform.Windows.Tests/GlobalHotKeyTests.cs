using Spellbook.Platform.Windows.HotKeys;
using Xunit;

namespace Spellbook.Platform.Windows.Tests;

/// <summary>グローバルホットキーのテスト。</summary>
/// <remarks>
/// キーの押下そのものは自動化できないため手動確認へ回す。
/// ここでは登録・解除・重複登録の失敗を確認する。
/// </remarks>
public sealed class GlobalHotKeyTests
{
    /// <summary>他のアプリと衝突しにくい組み合わせをテスト用に使う。</summary>
    private static HotKeyBinding TestBinding =>
        new(HotKeyModifiers.Control | HotKeyModifiers.Alt | HotKeyModifiers.Shift, 0x77 /* F8 */);

    [Fact]
    public void Default_IsCtrlAltSpace()
    {
        Assert.Equal(HotKeyModifiers.Control | HotKeyModifiers.Alt, HotKeyBinding.Default.Modifiers);
        Assert.Equal(HotKeyBinding.VK_SPACE, HotKeyBinding.Default.VirtualKey);
    }

    [Fact]
    public void Register_Succeeds()
    {
        using var window = new MessageWindow();
        using var hotKey = new GlobalHotKey(window);

        Assert.True(hotKey.Register(TestBinding));
        Assert.True(hotKey.IsRegistered);
        Assert.Equal(TestBinding, hotKey.Current);
    }

    [Fact]
    public void Unregister_ReleasesTheKey()
    {
        using var window = new MessageWindow();
        using var hotKey = new GlobalHotKey(window);
        hotKey.Register(TestBinding);

        hotKey.Unregister();

        Assert.False(hotKey.IsRegistered);
        Assert.Null(hotKey.Current);

        // 解除できていれば同じキーを登録し直せる。
        using var another = new GlobalHotKey(window);
        Assert.True(another.Register(TestBinding));
    }

    [Fact]
    public void DuplicateRegistration_FailsAndKeepsThePreviousBinding()
    {
        // 失敗したら旧登録へ戻す。
        using var window = new MessageWindow();
        using var first = new GlobalHotKey(window);
        Assert.True(first.Register(TestBinding));

        using var secondWindow = new MessageWindow();
        using var second = new GlobalHotKey(secondWindow);
        var fallback = new HotKeyBinding(HotKeyModifiers.Control | HotKeyModifiers.Alt, 0x78 /* F9 */);
        Assert.True(second.Register(fallback));

        // 既に押さえられているキーへの変更は失敗し、元の割り当てが残る。
        Assert.False(second.Register(TestBinding));
        Assert.Equal(fallback, second.Current);
        Assert.True(second.IsRegistered);
    }

    [Fact]
    public void Register_ReplacesThePreviousBinding()
    {
        using var window = new MessageWindow();
        using var hotKey = new GlobalHotKey(window);
        hotKey.Register(TestBinding);

        var replacement = new HotKeyBinding(HotKeyModifiers.Control | HotKeyModifiers.Shift, 0x79 /* F10 */);
        Assert.True(hotKey.Register(replacement));
        Assert.Equal(replacement, hotKey.Current);

        // 旧割り当ては解放されている。
        using var other = new GlobalHotKey(window);
        Assert.True(other.Register(TestBinding));
    }

    [Theory]
    [InlineData(HotKeyModifiers.None, 0x41)]                 // 修飾キーなしの単独キー
    [InlineData(HotKeyModifiers.Win, 0x41)]                  // Win 単独
    [InlineData(HotKeyModifiers.Control, 0)]                 // キーコードなし
    public void InvalidBindings_AreRejectedWithoutCallingWin32(HotKeyModifiers modifiers, uint virtualKey)
    {
        using var window = new MessageWindow();
        using var hotKey = new GlobalHotKey(window);

        Assert.False(new HotKeyBinding(modifiers, virtualKey).IsAssignableAsGlobal());
        Assert.False(hotKey.Register(new HotKeyBinding(modifiers, virtualKey)));
        Assert.False(hotKey.IsRegistered);
    }

    [Theory]
    [InlineData(HotKeyModifiers.Control)]
    [InlineData(HotKeyModifiers.Alt)]
    [InlineData(HotKeyModifiers.Shift)]
    [InlineData(HotKeyModifiers.Control | HotKeyModifiers.Alt)]
    [InlineData(HotKeyModifiers.Control | HotKeyModifiers.Win)]
    public void BindingsWithModifier_AreAssignable(HotKeyModifiers modifiers) =>
        Assert.True(new HotKeyBinding(modifiers, 0x41).IsAssignableAsGlobal());

    [Fact]
    public void Conflict_IsReportedAsAlreadyInUse()
    {
        // 他アプリが同じキーを使っている場合を、設定画面で出し分けられるようにする。
        using var window = new MessageWindow();
        using var owner = new GlobalHotKey(window);
        Assert.True(owner.Register(TestBinding));

        using var otherWindow = new MessageWindow();
        using var challenger = new GlobalHotKey(otherWindow);

        var result = challenger.TryRegister(TestBinding);

        Assert.False(result.Succeeded);
        Assert.Equal(HotKeyFailure.AlreadyInUse, result.Failure);

        // ERROR_HOTKEY_ALREADY_REGISTERED。
        Assert.Equal(1409, result.NativeErrorCode);
        Assert.False(result.RestoredPrevious);
    }

    [Fact]
    public void Conflict_RestoresThePreviousBindingAndReportsIt()
    {
        using var window = new MessageWindow();
        using var owner = new GlobalHotKey(window);
        owner.Register(TestBinding);

        using var otherWindow = new MessageWindow();
        using var challenger = new GlobalHotKey(otherWindow);
        var fallback = new HotKeyBinding(HotKeyModifiers.Control | HotKeyModifiers.Alt, 0x78 /* F9 */);
        challenger.Register(fallback);

        var result = challenger.TryRegister(TestBinding);

        Assert.Equal(HotKeyFailure.AlreadyInUse, result.Failure);
        Assert.True(result.RestoredPrevious);
        Assert.Equal(fallback, challenger.Current);
    }

    [Theory]
    [InlineData(HotKeyModifiers.None, 0x41u)]
    [InlineData(HotKeyModifiers.Win, 0x41u)]
    public void UnassignableBinding_IsReportedSeparately(HotKeyModifiers modifiers, uint virtualKey)
    {
        // 衝突ではなく「そもそも割り当てられない」ことを区別する。表示する文言が違う。
        using var window = new MessageWindow();
        using var hotKey = new GlobalHotKey(window);

        var result = hotKey.TryRegister(new HotKeyBinding(modifiers, virtualKey));

        Assert.Equal(HotKeyFailure.NotAssignable, result.Failure);
        Assert.Equal(0, result.NativeErrorCode);
    }

    [Fact]
    public void Success_ReportsNoFailure()
    {
        using var window = new MessageWindow();
        using var hotKey = new GlobalHotKey(window);

        var result = hotKey.TryRegister(TestBinding);

        Assert.True(result.Succeeded);
        Assert.Equal(HotKeyFailure.None, result.Failure);
        Assert.Equal(0, result.NativeErrorCode);
    }

    [Fact]
    public void Dispose_UnregistersTheKey()
    {
        using var window = new MessageWindow();

        var hotKey = new GlobalHotKey(window);
        hotKey.Register(TestBinding);
        hotKey.Dispose();

        using var another = new GlobalHotKey(window);
        Assert.True(another.Register(TestBinding));
    }

    [Fact]
    public void Dispose_IsIdempotent()
    {
        using var window = new MessageWindow();
        var hotKey = new GlobalHotKey(window);
        hotKey.Register(TestBinding);

        hotKey.Dispose();
        hotKey.Dispose();
    }
}
