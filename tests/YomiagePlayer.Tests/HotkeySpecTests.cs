using YomiagePlayer.Core.Library;

namespace YomiagePlayer.Tests;

public class HotkeySpecTests
{
    [Fact]
    public void TryParse_ModifiersAndKey()
    {
        Assert.True(HotkeySpec.TryParse("Ctrl+Alt+B", out var spec));
        Assert.True(spec!.Ctrl);
        Assert.True(spec.Alt);
        Assert.False(spec.Shift);
        Assert.False(spec.Win);
        Assert.Equal("B", spec.Key);
    }

    [Theory]
    [InlineData("ctrl + alt + b")]
    [InlineData("CONTROL+ALT+B")]
    [InlineData("Alt+Ctrl+b")]
    public void TryParse_IsCaseAndOrderAndSpaceInsensitive(string text)
    {
        Assert.True(HotkeySpec.TryParse(text, out var spec));
        Assert.Equal("Ctrl+Alt+B", spec!.ToString());
    }

    [Fact]
    public void ToString_RoundTrips()
    {
        Assert.True(HotkeySpec.TryParse("Win+Shift+F12", out var spec));
        Assert.Equal("Shift+Win+F12", spec!.ToString());
        Assert.True(HotkeySpec.TryParse(spec.ToString(), out var again));
        Assert.Equal(spec, again);
    }

    [Theory]
    [InlineData("F12")]
    [InlineData("Pause")]
    [InlineData("Scroll")]
    public void TryParse_AllowsStandaloneFunctionAndSpecialKeys(string text)
    {
        Assert.True(HotkeySpec.TryParse(text, out var spec));
        Assert.False(spec!.HasModifier);
        Assert.True(spec.CanStandAlone);
    }

    [Theory]
    [InlineData("B")]        // 英字単独: 他アプリの文字入力を奪ってしまう
    [InlineData("D1")]       // 数字キー単独も同じ
    [InlineData("Escape")]
    public void TryParse_RejectsStandaloneOrdinaryKeys(string text)
    {
        Assert.False(HotkeySpec.TryParse(text, out var spec));
        Assert.Null(spec);
    }

    [Theory]
    [InlineData(null)]       // 未設定 = 機能無効
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Ctrl+Alt")] // 修飾子だけ
    [InlineData("Ctrl+A+B")] // 非修飾キーが2つ
    public void TryParse_RejectsIncompleteInput(string? text)
    {
        Assert.False(HotkeySpec.TryParse(text, out var spec));
        Assert.Null(spec);
    }

    [Fact]
    public void Default_IsParsableAndNeedsNoModifierCheck()
    {
        Assert.True(HotkeySpec.TryParse(HotkeySpec.Default, out var spec));
        Assert.True(spec!.IsValid);
    }
}
