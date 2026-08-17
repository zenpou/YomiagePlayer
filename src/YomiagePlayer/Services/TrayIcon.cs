using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace YomiagePlayer.Services;

/// <summary>
/// 通知領域(タスクトレイ)アイコン。Shell_NotifyIconの薄いラッパー。
/// WinForms(UseWindowsForms)や追加パッケージを使わずP/Invokeで直接実装しているのは、
/// 自己完結配布のサイズを増やさないため(scripts/publish.ps1の削り込みと同じ理由)。
/// 左クリック/ダブルクリックでコールバックを呼ぶ。
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private const int WmTrayCallback = 0x8001; // WM_APP + 1
    private const int WmLButtonUp = 0x0202;
    private const int WmLButtonDblClk = 0x0203;

    private const uint NimAdd = 0x0;
    private const uint NimModify = 0x1;
    private const uint NimDelete = 0x2;

    private const uint NifMessage = 0x01;
    private const uint NifIcon = 0x02;
    private const uint NifTip = 0x04;

    /// <summary>.NETのapphostが埋め込むアプリアイコンのリソースID。IDI_APPLICATIONと同値。</summary>
    private const int AppIconResourceId = 32512;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint dwMessage, ref NotifyIconData data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadIcon(IntPtr hInstance, IntPtr lpIconName);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    private readonly HwndSource _source;
    private readonly Action _onClick;
    private NotifyIconData _data;
    private bool _visible;

    public TrayIcon(Window window, Action onClick)
    {
        _onClick = onClick;
        var handle = new WindowInteropHelper(window).EnsureHandle();
        _source = HwndSource.FromHwnd(handle)
            ?? throw new InvalidOperationException("ウィンドウハンドルを取得できませんでした");
        _source.AddHook(WndProc);

        _data = new NotifyIconData
        {
            cbSize = Marshal.SizeOf<NotifyIconData>(),
            hWnd = handle,
            uID = 1,
            uFlags = NifMessage | NifIcon | NifTip,
            uCallbackMessage = WmTrayCallback,
            hIcon = LoadAppIcon(),
            szTip = "",
            szInfo = "",
            szInfoTitle = "",
        };
    }

    public bool IsVisible => _visible;

    /// <summary>
    /// アイコンを表示する(既に表示済みならツールチップだけ更新)。表示できたらtrue。
    /// tipには再生中のファイル名など中身が分かる文字列を入れないこと——
    /// 隠している最中にホバーされたら意味がなくなる。
    /// </summary>
    public bool Show(string tip)
    {
        _data.szTip = tip.Length > 127 ? tip[..127] : tip;
        if (Shell_NotifyIcon(_visible ? NimModify : NimAdd, ref _data))
            _visible = true;
        return _visible;
    }

    public void Hide()
    {
        if (!_visible) return;
        Shell_NotifyIcon(NimDelete, ref _data);
        _visible = false;
    }

    /// <summary>exeに埋め込まれたアプリアイコン。取れなければWindows既定のアプリアイコンで代用する。</summary>
    private static IntPtr LoadAppIcon()
    {
        // MAKEINTRESOURCE相当: リソースIDをそのままポインタ値として渡す
        var id = new IntPtr(AppIconResourceId);
        var icon = LoadIcon(GetModuleHandle(null), id);
        return icon != IntPtr.Zero ? icon : LoadIcon(IntPtr.Zero, id);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmTrayCallback)
        {
            var mouseMsg = lParam.ToInt32() & 0xFFFF;
            if (mouseMsg is WmLButtonUp or WmLButtonDblClk)
            {
                handled = true;
                _onClick();
            }
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        Hide();
        _source.RemoveHook(WndProc);
    }
}
