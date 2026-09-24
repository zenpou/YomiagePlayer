using System.Text.RegularExpressions;
using YomiagePlayer.Core.Models;

namespace YomiagePlayer.Core.Transcription;

/// <summary>
/// Whisperの無音ハルシネーション対策のテキストベースフィルタ。
/// 無音・非音声区間で生成されがちな定型句、短時間の同文反復、
/// 空・記号のみのセグメントを破棄する。
/// no_speech_prob等の確率ベースの対策はWhisper呼び出し側パラメータで行う。
/// </summary>
public class HallucinationFilter
{
    // 実サンプルでの検証結果に応じて追加していく
    private static readonly string[] KnownPhrases =
    [
        "ご視聴ありがとうございました",
        "ご清聴ありがとうございました",
        "チャンネル登録",
        "最後までご視聴",
        "おやすみなさい。おやすみなさい。",
        "字幕視聴ありがとうございました",
    ];

    private const double RepeatMaxDurationSec = 2.0;

    // 同文の連続はこの回数まで残す。Whisperの反復ループは1セグメントちょうど2秒で
    // 数百回続くことがあり(実データ576ファイルで全セグメントの7.8%)、
    // 長さの条件だけでは止まらない。3回までならサビ等の正当な繰り返しは残る
    private const int MaxConsecutiveRepeats = 3;

    // (笑) （拍手） [音楽] 【咀嚼音】等、無音・非音声区間でWhisperが生成しがちな注釈
    private static readonly Regex BracketedAnnotation =
        new(@"[（(\[【][^）)\]】]*[）)\]】]", RegexOptions.Compiled);

    /// <summary>
    /// セグメント列を先頭から順に判定し、残すものだけを返す。
    /// キャッシュ読み込み時の再適用にも使う(判定は冪等なので、現行フィルタを通した列は変わらない)。
    /// </summary>
    public IEnumerable<TranscriptSegment> Apply(IEnumerable<TranscriptSegment> segments)
    {
        TranscriptSegment? prev = null;
        var runLength = 0;
        foreach (var s in segments)
        {
            if (ShouldDrop(s, prev, runLength)) continue;
            runLength = RunLengthAfter(s, prev, runLength);
            prev = s;
            yield return s;
        }
    }

    /// <summary>
    /// <paramref name="kept"/> を残した後の同文連続回数。
    /// <paramref name="previous"/> は直前に残したセグメント、<paramref name="previousRunLength"/> はその時点の連続回数。
    /// </summary>
    public static int RunLengthAfter(TranscriptSegment kept, TranscriptSegment? previous, int previousRunLength)
        => previous is not null && SameText(kept, previous) ? previousRunLength + 1 : 1;

    /// <param name="previous">直前に残したセグメント</param>
    /// <param name="previousRunLength">
    /// <paramref name="previous"/> を含めて同じ文が何回連続して残っているか(<see cref="RunLengthAfter"/>)
    /// </param>
    public bool ShouldDrop(TranscriptSegment segment, TranscriptSegment? previous, int previousRunLength = 1)
    {
        // 括弧書き注釈を除いて何も残らないセグメントは非音声とみなす
        // (「そうなんだ(笑)」のような本文中の注釈は残る)
        var withoutAnnotations = BracketedAnnotation.Replace(segment.Text, "");
        var normalized = Normalize(withoutAnnotations);

        if (normalized.Length == 0)
            return true;

        if (KnownPhrases.Any(p => normalized.StartsWith(Normalize(p), StringComparison.Ordinal)))
            return true;

        // 短時間の同文反復 = 繰り返しループ。長い反復は歌のサビ等の可能性があるので、
        // 連続回数の上限までは残す
        if (previous is not null
            && normalized == NormalizeWithoutAnnotations(previous.Text)
            && (segment.End - segment.Start < RepeatMaxDurationSec
                || previousRunLength >= MaxConsecutiveRepeats))
            return true;

        return false;
    }

    private static bool SameText(TranscriptSegment a, TranscriptSegment b)
        => NormalizeWithoutAnnotations(a.Text) == NormalizeWithoutAnnotations(b.Text);

    private static string NormalizeWithoutAnnotations(string text)
        => Normalize(BracketedAnnotation.Replace(text, ""));

    private static string Normalize(string text)
    {
        var chars = text.Where(c => !char.IsWhiteSpace(c) && (char.IsLetterOrDigit(c) || c > 0x3040))
            .Where(c => !char.IsPunctuation(c) && !char.IsSymbol(c));
        return new string(chars.ToArray());
    }
}
