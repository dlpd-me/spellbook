using Spellbook.Core.Settings;

namespace Spellbook.App;

/// <summary>
/// 実行中の設定の現在値を持つ入れ物。
/// </summary>
/// <remarks>
/// <para>
/// 設定画面はウィンドウを閉じるたびに <see cref="ViewModels.SettingsViewModel"/> ごと捨てられ、
/// 次に開いたときに作り直される。作り直しの元が**起動時に読んだ設定**だと、
/// 直前に変更した内容が画面へ出ないうえ、そこから 1 つでも変更すると
/// 起動時の値ごと保存され、**前回の変更がファイルから消える**。
/// </para>
/// <para>
/// そのため現在値はここに集め、保存する側（設定画面・初回ポップアップ）が更新し、
/// 作り直す側はここから読む。DI へ 1 つだけ登録して共有する。
/// </para>
/// <para>
/// 触るのは UI スレッドだけ。設定の保存は利用者の操作からしか起こらない。
/// </para>
/// </remarks>
public sealed class SettingsState
{
    private Settings _current;

    public SettingsState(Settings initial)
    {
        ArgumentNullException.ThrowIfNull(initial);
        _current = initial;
    }

    /// <summary>現在の設定。保存に成功したかどうかに関わらず、アプリが持っている値。</summary>
    public Settings Current
    {
        get => _current;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _current = value;
        }
    }
}
