using System.Windows;
using System.Windows.Input;
using YomiagePlayer.Core.Library;
using YomiagePlayer.ViewModels;

namespace YomiagePlayer.UI;

public partial class SettingsWindow : Window
{
    private readonly SettingsViewModel _vm;

    public SettingsWindow(SettingsViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;
    }

    /// <summary>
    /// ホットキー入力欄。押されたキーの組み合わせをそのまま設定値にする
    /// (文字を打ち込ませるとタイプミスで登録失敗する)。
    /// </summary>
    private void PanicHotkeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true; // Tab/Space等がフォーカス移動やスクロールに使われないように全部食う

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.None or Key.ImeProcessed or Key.DeadCharProcessed) return;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return; // 修飾キー単独は待つ

        var mods = Keyboard.Modifiers;
        var spec = new HotkeySpec(
            Ctrl: mods.HasFlag(ModifierKeys.Control),
            Alt: mods.HasFlag(ModifierKeys.Alt),
            Shift: mods.HasFlag(ModifierKeys.Shift),
            Win: mods.HasFlag(ModifierKeys.Windows),
            Key: key.ToString());

        // 英数キー単独などはグローバル登録すると他アプリの入力を奪うので受け付けない
        if (!spec.IsValid) return;
        _vm.PanicHotkey = spec.ToString();
    }

    private void ClearPanicHotkey_Click(object sender, RoutedEventArgs e)
        => _vm.PanicHotkey = "";
}
