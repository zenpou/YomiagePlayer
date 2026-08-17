using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using YomiagePlayer.Core.Library;

namespace YomiagePlayer.Services;

/// <summary>
/// Win32 RegisterHotKey によるグローバルホットキー。アプリが非フォーカスでも、
/// ウィンドウが非表示でも発火する(ウィンドウを隠している間こそ効いてほしいので必須)。
/// HWNDが必要なため、対象Windowのハンドル確定後に生成すること。
/// </summary>
public sealed class GlobalHotkey : IDisposable
{
    private const int WmHotkey = 0x0312;

    /// <summary>プロセス内で一意ならID値は任意。</summary>
    private const int HotkeyId = 0xB055;

    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModWin = 0x0008;

    /// <summary>押しっぱなしでWM_HOTKEYが連発するのを防ぐ(トグル動作が暴れるため)。</summary>
    private const uint ModNoRepeat = 0x4000;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private readonly HwndSource _source;
    private readonly Action _onPressed;
    private bool _registered;

    /// <summary>直近のRegisterHotKey失敗時のWin32エラー。1409は他アプリが同じキーを登録済み。</summary>
    public int LastError { get; private set; }

    public GlobalHotkey(Window window, Action onPressed)
    {
        _onPressed = onPressed;
        var handle = new WindowInteropHelper(window).EnsureHandle();
        _source = HwndSource.FromHwnd(handle)
            ?? throw new InvalidOperationException("ウィンドウハンドルを取得できませんでした");
        _source.AddHook(WndProc);
    }

    /// <summary>現在登録できているか。</summary>
    public bool IsRegistered => _registered;

    /// <summary>
    /// ホットキーを登録し直す。specがnull(=無効)なら解除のみ行う。
    /// 他アプリが同じ組み合わせを先に取っているとRegisterHotKeyは失敗するため、
    /// 成否を返して呼び出し側からユーザーに知らせられるようにしている。
    /// </summary>
    public bool Rebind(HotkeySpec? spec)
    {
        if (_registered)
        {
            UnregisterHotKey(_source.Handle, HotkeyId);
            _registered = false;
        }
        if (spec is null) return false;
        if (!Enum.TryParse<Key>(spec.Key, ignoreCase: true, out var key)) return false;

        var vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        if (vk == 0) return false;

        var mods = ModNoRepeat;
        if (spec.Alt) mods |= ModAlt;
        if (spec.Ctrl) mods |= ModControl;
        if (spec.Shift) mods |= ModShift;
        if (spec.Win) mods |= ModWin;

        _registered = RegisterHotKey(_source.Handle, HotkeyId, mods, vk);
        LastError = _registered ? 0 : Marshal.GetLastWin32Error();
        return _registered;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && wParam.ToInt32() == HotkeyId)
        {
            handled = true;
            _onPressed();
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_registered)
        {
            UnregisterHotKey(_source.Handle, HotkeyId);
            _registered = false;
        }
        _source.RemoveHook(WndProc);
    }
}
