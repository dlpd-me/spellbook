using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Spellbook.Platform.Windows.Interop;

namespace Spellbook.Platform.Windows.HotKeys;

/// <summary>修飾キー（<c>RegisterHotKey</c> の <c>fsModifiers</c>）。</summary>
[Flags]
public enum HotKeyModifiers : uint
{
    None = 0x0000,
    Alt = 0x0001,
    Control = 0x0002,
    Shift = 0x0004,
    Win = 0x0008,

    /// <summary>押しっぱなしでの繰り返しを抑止する。</summary>
    NoRepeat = 0x4000,
}

/// <summary>ホットキーの割り当て。</summary>
/// <param name="Modifiers">修飾キー。</param>
/// <param name="VirtualKey">仮想キーコード。</param>
public readonly record struct HotKeyBinding(HotKeyModifiers Modifiers, uint VirtualKey)
{
    /// <summary>既定は <c>Ctrl + Alt + Space</c>。</summary>
    public static HotKeyBinding Default { get; } =
        new(HotKeyModifiers.Control | HotKeyModifiers.Alt, VK_SPACE);

    public const uint VK_SPACE = 0x20;

    /// <summary>修飾キーを 1 つ以上含むか。</summary>
    public bool HasModifier =>
        (Modifiers & (HotKeyModifiers.Alt | HotKeyModifiers.Control | HotKeyModifiers.Shift | HotKeyModifiers.Win)) != 0;

    /// <summary>グローバルホットキーとして割り当ててよいか。</summary>
    public bool IsAssignableAsGlobal()
    {
        if (VirtualKey == 0 || !HasModifier)
        {
            return false;
        }

        // Win キー単独の修飾は OS の予約と衝突しやすい。
        var modifiersWithoutFlags = Modifiers & ~HotKeyModifiers.NoRepeat;
        return modifiersWithoutFlags != HotKeyModifiers.Win;
    }
}

/// <summary>ホットキーを登録できなかった理由。</summary>
public enum HotKeyFailure
{
    None = 0,

    /// <summary>割り当てられない組み合わせ（修飾キーなし、<c>Win</c> 単独など）。</summary>
    NotAssignable,

    /// <summary>
    /// 他のアプリケーションが同じキーを使用している（<c>ERROR_HOTKEY_ALREADY_REGISTERED</c>）。
    /// </summary>
    AlreadyInUse,

    /// <summary>その他の登録失敗。</summary>
    RegistrationFailed,
}

/// <param name="Succeeded">登録できたか。</param>
/// <param name="Failure">失敗の理由。</param>
/// <param name="NativeErrorCode">Win32 のエラーコード。ログへ併記する。</param>
/// <param name="RestoredPrevious">失敗したため直前の割り当てへ戻したか。</param>
public sealed record HotKeyRegistrationResult(
    bool Succeeded,
    HotKeyFailure Failure,
    int NativeErrorCode,
    bool RestoredPrevious);

/// <summary>
/// グローバルホットキーの登録。
/// </summary>
/// <remarks>
/// <para>
/// <c>RegisterHotKey</c> / <c>UnregisterHotKey</c> は**登録したスレッドからしか解除できない**ため、
/// すべて <see cref="MessageWindow.Invoke(Action)"/> を通してメッセージスレッド上で実行する。
/// </para>
/// <para>登録に失敗しても起動は継続する。トレイからは常に開ける。</para>
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed class GlobalHotKey : IDisposable
{
    /// <summary><c>RegisterHotKey</c> に渡す ID。プロセス内で一意なら何でもよい。</summary>
    public const int HotKeyId = 0xA001;

    private readonly MessageWindow _messageWindow;
    private readonly ILogger _logger;
    private bool _registered;
    private bool _disposed;

    public GlobalHotKey(MessageWindow messageWindow, ILogger<GlobalHotKey>? logger = null)
    {
        _messageWindow = messageWindow ?? throw new ArgumentNullException(nameof(messageWindow));
        _logger = logger ?? NullLogger<GlobalHotKey>.Instance;

        _messageWindow.HotKeyPressed += OnHotKeyPressed;
    }

    /// <summary>ホットキーが押された。</summary>
    public event Action? Pressed;

    /// <summary>現在登録されている割り当て。未登録なら <c>null</c>。</summary>
    public HotKeyBinding? Current { get; private set; }

    public bool IsRegistered => _registered;

    /// <summary>
    /// 登録する。既に登録済みなら解除してから登録し、失敗したら**元の登録へ戻す**。
    /// </summary>
    /// <returns>登録できたか。</returns>
    public bool Register(HotKeyBinding binding) => TryRegister(binding).Succeeded;

    /// <summary>
    /// 登録する。既に登録済みなら解除してから登録し、失敗したら**元の登録へ戻す**。
    /// </summary>
    /// <remarks>
    /// 失敗の理由を返すのは、設定画面でホットキーの登録失敗の知らせを出し分けるため。
    /// **他アプリとの衝突を検知できるのは、相手も <c>RegisterHotKey</c> を使っている場合に限る。**
    /// 低レベルキーボードフック（<c>WH_KEYBOARD_LL</c>）でキーを横取りするアプリが相手だと、
    /// 登録自体は成功するのに押下が届かない。この場合はここでは検知できない。
    /// </remarks>
    public HotKeyRegistrationResult TryRegister(HotKeyBinding binding)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!binding.IsAssignableAsGlobal())
        {
            _logger.LogInformation("グローバルホットキーとして割り当てられない組み合わせです。");
            return new HotKeyRegistrationResult(false, HotKeyFailure.NotAssignable, 0, RestoredPrevious: false);
        }

        var previous = Current;

        Unregister();

        var error = TryRegisterCore(binding);
        if (error == 0)
        {
            Current = binding;
            _registered = true;
            return new HotKeyRegistrationResult(true, HotKeyFailure.None, 0, RestoredPrevious: false);
        }

        var failure = error == ErrorHotKeyAlreadyRegistered
            ? HotKeyFailure.AlreadyInUse
            : HotKeyFailure.RegistrationFailed;

        _logger.LogWarning(
            "ホットキーの登録に失敗しました（NativeErrorCode={Code}、{Failure}）。", error, failure);

        // 失敗したら旧登録へ戻す。戻せなくても起動は継続する。
        var restored = false;
        if (previous is { } restore && TryRegisterCore(restore) == 0)
        {
            Current = restore;
            _registered = true;
            restored = true;
        }

        return new HotKeyRegistrationResult(false, failure, error, restored);
    }

    /// <summary><c>ERROR_HOTKEY_ALREADY_REGISTERED</c>。</summary>
    private const int ErrorHotKeyAlreadyRegistered = 1409;

    public void Unregister()
    {
        if (!_registered)
        {
            return;
        }

        _messageWindow.Invoke(() => NativeMethods.UnregisterHotKey(_messageWindow.Handle, HotKeyId));
        _registered = false;
        Current = null;
    }

    /// <summary>登録を試みる。成功なら 0、失敗なら Win32 のエラーコードを返す。</summary>
    private int TryRegisterCore(HotKeyBinding binding) =>
        _messageWindow.Invoke(() =>
        {
            // 押しっぱなしの繰り返しは要らない。
            var modifiers = (uint)(binding.Modifiers | HotKeyModifiers.NoRepeat);

            return NativeMethods.RegisterHotKey(_messageWindow.Handle, HotKeyId, modifiers, binding.VirtualKey)
                ? 0
                : Marshal.GetLastWin32Error();
        });

    private void OnHotKeyPressed(int id)
    {
        if (id == HotKeyId)
        {
            Pressed?.Invoke();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _messageWindow.HotKeyPressed -= OnHotKeyPressed;

        try
        {
            Unregister();
        }
        catch (ObjectDisposedException)
        {
        }
        catch (InvalidOperationException)
        {
        }

        _disposed = true;
    }
}
