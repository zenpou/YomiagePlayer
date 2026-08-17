using System.Windows;
using Serilog;
using YomiagePlayer.Core.Library;

namespace YomiagePlayer.Services;

/// <summary>
/// 「ボスが来た」モード。グローバルホットキー一発で
/// ミュート → 一時停止 → ウィンドウ完全非表示(タスクバー/Alt+Tabからも消える)
/// → トレイアイコンのみ表示、まで行う。
/// 解除は同じホットキーかトレイアイコンのクリック。解除しても再生は再開しない
/// (ボスがまだ近くにいる状況で音が鳴り出す事故を防ぐため)。
/// </summary>
public sealed class PanicModeService : IDisposable
{
    private readonly Window _window;
    private readonly PlaybackService _playback;
    private readonly IdleAnalysisService _idle;
    private readonly GlobalHotkey _hotkey;
    private readonly TrayIcon _tray;

    /// <summary>隠す前に表示されていた所有ウィンドウ(設定ダイアログ等)。解除時に戻す。</summary>
    private readonly List<Window> _hiddenOwned = [];

    public bool IsPanicked { get; private set; }

    public PanicModeService(Window window, PlaybackService playback, IdleAnalysisService idle)
    {
        _window = window;
        _playback = playback;
        _idle = idle;
        // WM_HOTKEY/トレイのコールバックはウィンドウのメッセージループ=UIスレッドで届くため、
        // Dispatcherへのマーシャリングは不要(反応を1フレームでも遅らせたくない)
        _hotkey = new GlobalHotkey(window, Toggle);
        _tray = new TrayIcon(window, Restore);
    }

    /// <summary>直近のホットキー登録失敗のWin32エラー。1409は他アプリが同じキーを登録済み。</summary>
    public int LastHotkeyError => _hotkey.LastError;

    /// <summary>設定のホットキー文字列を登録し直す。空文字/解釈不能なら無効化。登録できたらtrue。</summary>
    public bool TryApply(string? hotkeyText)
    {
        HotkeySpec.TryParse(hotkeyText, out var spec);
        return _hotkey.Rebind(spec);
    }

    public void Toggle()
    {
        if (IsPanicked) Restore();
        else Panic();
    }

    /// <summary>隠す。音を先に止める——画面より音のほうが先にバレる。</summary>
    public void Panic()
    {
        if (IsPanicked) return;
        IsPanicked = true;

        _playback.IsMuted = true;
        _playback.Pause();

        _hiddenOwned.Clear();
        foreach (Window owned in _window.OwnedWindows)
        {
            if (!owned.IsVisible) continue;
            owned.Visibility = Visibility.Hidden;
            _hiddenOwned.Add(owned);
        }
        // Hide()だけでタスクバーからもAlt+Tabからも消える。ShowInTaskbarを書き換えると
        // WPFがHWNDを作り直すことがあり、VideoViewとメッセージフックが壊れるので触らない。
        _window.Hide();

        _idle.Pause();
        // ツールチップに再生中のファイル名を出さないこと(ホバーされたら隠した意味がなくなる)
        if (!_tray.Show("YomiagePlayer"))
            Log.Warning("通知領域アイコンを表示できませんでした。復帰手段はホットキーのみになります");
        Log.Information("ボスが来たモード: 有効");
    }

    public void Restore()
    {
        if (!IsPanicked) return;
        IsPanicked = false;

        _tray.Hide();
        _window.Show();
        foreach (var owned in _hiddenOwned) owned.Visibility = Visibility.Visible;
        _hiddenOwned.Clear();
        if (_window.WindowState == WindowState.Minimized)
            _window.WindowState = WindowState.Normal;
        _window.Activate();

        _idle.Resume();
        _playback.IsMuted = false; // 一時停止は解除しない(再生は手動で再開)
        Log.Information("ボスが来たモード: 解除");
    }

    public void Dispose()
    {
        _hotkey.Dispose();
        _tray.Dispose();
    }
}
