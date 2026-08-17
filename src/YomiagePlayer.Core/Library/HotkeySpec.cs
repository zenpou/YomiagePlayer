namespace YomiagePlayer.Core.Library;

/// <summary>
/// 「Ctrl+Alt+B」形式のホットキー表記のパース/整形。
/// Win32のRegisterHotKeyへ渡す修飾子とキー名に分解するところまでを担当し、
/// キー名→仮想キーコードの変換はWPF層(GlobalHotkey)が行う——Coreを
/// プラットフォーム非依存に保つため。
/// </summary>
public sealed record HotkeySpec(bool Ctrl, bool Alt, bool Shift, bool Win, string Key)
{
    /// <summary>
    /// 既定のホットキー。Ctrl+Shift+B(VS Codeのビルド)やCtrl+Alt+B(実機で他アプリが
    /// 登録済みだった)を避け、左手だけで押せてグローバル登録が空いていた組み合わせ。
    /// </summary>
    public const string Default = "Ctrl+Alt+Z";

    public bool HasModifier => Ctrl || Alt || Shift || Win;

    /// <summary>
    /// 修飾子なし単独で登録してよいキーか(F1〜F24 / Pause / ScrollLockのみ)。
    /// 英数キーを単独でグローバル登録すると他アプリの文字入力を丸ごと奪ってしまう。
    /// </summary>
    public bool CanStandAlone =>
        (Key.Length >= 2 && char.ToUpperInvariant(Key[0]) == 'F' && Key[1..].All(char.IsAsciiDigit))
        || Key.Equals("Pause", StringComparison.OrdinalIgnoreCase)
        || Key.Equals("Scroll", StringComparison.OrdinalIgnoreCase);

    public bool IsValid => HasModifier || CanStandAlone;

    /// <summary>空文字/空白は「ホットキー無効」を意味するのでfalseを返す(エラーではない)。</summary>
    public static bool TryParse(string? text, out HotkeySpec? spec)
    {
        spec = null;
        if (string.IsNullOrWhiteSpace(text)) return false;

        bool ctrl = false, alt = false, shift = false, win = false;
        string? key = null;
        foreach (var token in text.Split(
            '+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (token.ToLowerInvariant())
            {
                case "ctrl" or "control": ctrl = true; break;
                case "alt": alt = true; break;
                case "shift": shift = true; break;
                case "win" or "windows": win = true; break;
                default:
                    if (key is not null) return false; // 非修飾キーが2つ以上
                    key = Normalize(token);
                    break;
            }
        }
        if (key is null) return false;

        var candidate = new HotkeySpec(ctrl, alt, shift, win, key);
        if (!candidate.IsValid) return false;
        spec = candidate;
        return true;
    }

    public override string ToString()
    {
        var parts = new List<string>(5);
        if (Ctrl) parts.Add("Ctrl");
        if (Alt) parts.Add("Alt");
        if (Shift) parts.Add("Shift");
        if (Win) parts.Add("Win");
        parts.Add(Key);
        return string.Join('+', parts);
    }

    /// <summary>"b"→"B"、"f12"→"F12"、"pause"→"Pause"。WPFのKey列挙名と揃える。</summary>
    private static string Normalize(string token)
        => token.Length == 1
            ? token.ToUpperInvariant()
            : char.ToUpperInvariant(token[0]) + token[1..].ToLowerInvariant();
}
