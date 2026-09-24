using YomiagePlayer.Core.Models;
using YomiagePlayer.Core.Transcription;

namespace YomiagePlayer.Tests;

public class HallucinationFilterTests
{
    private readonly HallucinationFilter _f = new();

    [Theory]
    [InlineData("ご視聴ありがとうございました")]
    [InlineData("ご視聴ありがとうございました。")]
    [InlineData(" チャンネル登録お願いします ")]
    [InlineData("ご清聴ありがとうございました")]
    public void KnownPhrases_Dropped(string text)
        => Assert.True(_f.ShouldDrop(new(0, 2, text), null));

    [Theory]
    [InlineData("今日はいい天気ですね")]
    [InlineData("ありがとうって言ってくれた")] // 定型句を含むが前方一致しない
    public void NormalText_Kept(string text)
        => Assert.False(_f.ShouldDrop(new(0, 2, text), null));

    [Fact]
    public void ShortRepeat_Dropped()
    {
        var prev = new TranscriptSegment(0, 1.5, "そうそう");
        var cur = new TranscriptSegment(1.5, 3.0, "そうそう");
        Assert.True(_f.ShouldDrop(cur, prev));
    }

    [Fact]
    public void LongRepeat_Kept() // 歌のサビ等、長い正当な繰り返しは残す
    {
        var prev = new TranscriptSegment(0, 5, "ラララ君と歩いた夏の日");
        var cur = new TranscriptSegment(5, 10, "ラララ君と歩いた夏の日");
        Assert.False(_f.ShouldDrop(cur, prev));
    }

    [Fact]
    public void LongRepeat_BeyondRunLimit_Dropped()
    {
        // 実データ(medium, 576ファイル)で残っていた反復ループは1セグメントちょうど2秒が大半で、
        // 「2秒未満」の条件をすり抜けていた。長さに関係なく連続回数で打ち切る
        var prev = new TranscriptSegment(4, 6, "お前は一人で何をしてるの");
        var cur = new TranscriptSegment(6, 8, "お前は一人で何をしてるの");
        Assert.True(_f.ShouldDrop(cur, prev, previousRunLength: 3));
    }

    [Fact]
    public void LongRepeat_WithinRunLimit_Kept()
    {
        var prev = new TranscriptSegment(5, 10, "ラララ君と歩いた夏の日");
        var cur = new TranscriptSegment(10, 15, "ラララ君と歩いた夏の日");
        Assert.False(_f.ShouldDrop(cur, prev, previousRunLength: 2));
    }

    [Fact]
    public void Apply_CapsConsecutiveRepeatsAtThree()
    {
        var segs = Enumerable.Range(0, 10)
            .Select(i => new TranscriptSegment(i * 2, i * 2 + 2, "耳をなめ回す下の感触"))
            .Append(new TranscriptSegment(20, 22, "こんにちは"))
            .Append(new TranscriptSegment(22, 24, "耳をなめ回す下の感触"))
            .ToList();

        var kept = _f.Apply(segs).ToList();

        Assert.Equal([0, 2, 4, 20, 22], kept.Select(s => s.Start));
    }

    [Fact]
    public void Apply_RunCountIgnoresAnnotationAndPunctuation()
    {
        List<TranscriptSegment> segs =
        [
            new(0, 2, "はい。"),
            new(2, 4, "はい"),
            new(4, 6, "はい(笑)"),
            new(6, 8, "はい!"),
        ];

        Assert.Equal(3, _f.Apply(segs).Count());
    }

    [Fact]
    public void Apply_DropsSameSegmentsAsShouldDrop()
    {
        List<TranscriptSegment> segs =
        [
            new(0, 1, "(笑)"),
            new(1, 3, "ご視聴ありがとうございました"),
            new(3, 4.5, "そうそう"),
            new(4.5, 6, "そうそう"),
            new(6, 8, "今日はいい天気ですね"),
        ];

        Assert.Equal(["そうそう", "今日はいい天気ですね"], _f.Apply(segs).Select(s => s.Text));
    }

    [Fact]
    public void DifferentText_AfterPrevious_Kept()
    {
        var prev = new TranscriptSegment(0, 1.5, "こんにちは");
        var cur = new TranscriptSegment(1.5, 3.0, "こんばんは");
        Assert.False(_f.ShouldDrop(cur, prev));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("…")]
    [InlineData("。。。")]
    public void EmptyOrSymbolOnly_Dropped(string text)
        => Assert.True(_f.ShouldDrop(new(0, 1, text), null));

    [Theory]
    [InlineData("(笑)")]
    [InlineData("（笑）")]
    [InlineData("(笑)(笑)")]
    [InlineData("（拍手）")]
    [InlineData("[音楽]")]
    [InlineData("【咀嚼音】")]
    [InlineData("♪〜")]
    [InlineData(" (笑) ")]
    public void AnnotationOnlySegment_Dropped(string text)
        => Assert.True(_f.ShouldDrop(new(0, 1, text), null));

    [Theory]
    [InlineData("そうなんだ(笑)")]
    [InlineData("面白いですね（笑）本当に")]
    public void TextWithInlineAnnotation_Kept(string text)
        => Assert.False(_f.ShouldDrop(new(0, 2, text), null));
}
