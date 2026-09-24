using System.IO;
using System.Runtime.CompilerServices;
using YomiagePlayer.Core.Cache;
using YomiagePlayer.Core.Library;
using YomiagePlayer.Core.Models;
using YomiagePlayer.Core.Transcription;
using YomiagePlayer.Services;
using YomiagePlayer.ViewModels;

namespace YomiagePlayer.Tests;

public class TranscriptionCoordinatorTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
    private readonly string _mediaFile;
    private readonly TranscriptionCache _cache;
    private readonly LyricsViewModel _lyricsVm = new();

    public TranscriptionCoordinatorTests()
    {
        Directory.CreateDirectory(_dir);
        _mediaFile = Path.Combine(_dir, "test.mp3");
        File.WriteAllBytes(_mediaFile, new byte[2048]);
        _cache = new TranscriptionCache(Path.Combine(_dir, "cache"));
    }

    private sealed class FakeExtractor(
        string dir, bool fail = false, string? blockPath = null, TaskCompletionSource? started = null)
        : IAudioExtractorService
    {
        public async Task<string> ExtractWavAsync(string mediaPath, CancellationToken ct)
        {
            if (fail) throw new AudioExtractionException("no audio");
            if (mediaPath == blockPath)
            {
                started?.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct); // preemptでキャンセルされるまで「解析中」を模擬
            }
            var wav = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".wav");
            File.WriteAllBytes(wav, new byte[32000 * 10]); // 10秒相当
            return wav;
        }
    }

    private sealed class FakeTranscriber(IReadOnlyList<TranscriptSegment> segments) : ITranscriber
    {
        public async IAsyncEnumerable<TranscriptSegment> TranscribeAsync(
            string wavPath, [EnumeratorCancellation] CancellationToken ct = default)
        {
            foreach (var s in segments)
            {
                await Task.Yield();
                yield return s;
            }
        }

        public void Dispose() { }
    }

    private sealed class FakeTranscriberFactory(IReadOnlyList<TranscriptSegment> segments) : ITranscriberFactory
    {
        public int CreateCount;

        public ITranscriber Create(WhisperModel model)
        {
            CreateCount++;
            return new FakeTranscriber(segments);
        }
    }

    /// <summary>1件目を出したあとgateが開くまで止まる。解析途中の状態を作るため。</summary>
    private sealed class GatedTranscriber(
        IReadOnlyList<TranscriptSegment> segments, TaskCompletionSource firstEmitted, Task gate) : ITranscriber
    {
        public async IAsyncEnumerable<TranscriptSegment> TranscribeAsync(
            string wavPath, [EnumeratorCancellation] CancellationToken ct = default)
        {
            yield return segments[0];
            firstEmitted.TrySetResult();
            await gate.WaitAsync(ct);
            foreach (var s in segments.Skip(1))
                yield return s;
        }

        public void Dispose() { }
    }

    private sealed class GatedTranscriberFactory(
        IReadOnlyList<TranscriptSegment> segments, TaskCompletionSource firstEmitted, Task gate)
        : ITranscriberFactory
    {
        public ITranscriber Create(WhisperModel model) => new GatedTranscriber(segments, firstEmitted, gate);
    }

    private TranscriptionCoordinator Create(
        IReadOnlyList<TranscriptSegment>? segments = null,
        bool extractFails = false,
        bool modelDownloaded = true)
    {
        segments ??= [new(0, 3, "こんにちは"), new(3, 6, "テストです")];
        var settingsFile = Path.Combine(_dir, "settings.json");
        var settings = new SettingsStore(settingsFile);
        // IsDownloadedはファイル存在で判定するため、DL済みを装うにはダミーファイルを置く
        var modelsDir = Path.Combine(_dir, "models");
        var downloader = new ModelDownloader(new System.Net.Http.HttpClient(), modelsDir);
        if (modelDownloaded)
        {
            Directory.CreateDirectory(modelsDir);
            File.WriteAllText(downloader.PathFor(WhisperModel.Medium), "dummy");
        }
        return new TranscriptionCoordinator(
            _cache,
            new TranscriptionQueue(),
            new FakeExtractor(_dir, extractFails),
            new FakeTranscriberFactory(segments),
            downloader,
            settings,
            _lyricsVm,
            uiInvoke: a => a());
    }

    [Fact]
    public async Task CacheMiss_StreamsSegmentsAndSavesCache()
    {
        var c = Create();
        await c.OnMediaChangedAsync(_mediaFile);

        Assert.Equal(LyricsState.Ready, _lyricsVm.State);
        Assert.Equal(2, _lyricsVm.Rows.Count);
        var key = ContentHasher.ComputeKey(_mediaFile);
        Assert.True(_cache.TryLoad(key, "medium", out var saved));
        Assert.Equal(2, saved!.Segments.Count);
        Assert.Equal(10.0, saved.DurationSec, precision: 1);
    }

    [Fact]
    public async Task CacheHit_LoadsWithoutTranscribing()
    {
        var key = ContentHasher.ComputeKey(_mediaFile);
        _cache.Save(new TranscriptionResult
        {
            SourceFileName = "test.mp3",
            HashKey = key,
            Model = "medium",
            Segments = [new(0, 1, "キャッシュ済み")],
        });

        var c = Create();
        await c.OnMediaChangedAsync(_mediaFile);

        Assert.Equal(LyricsState.Ready, _lyricsVm.State);
        Assert.Single(_lyricsVm.Rows);
        Assert.Equal("キャッシュ済み", _lyricsVm.Rows[0].Text);
    }

    [Fact]
    public async Task CacheHit_CapsRepeatLoopsSavedBeforeTheRunLimit()
    {
        // 反復上限の導入前に保存されたキャッシュも、再解析なしで読み込み時に掃除する
        var key = ContentHasher.ComputeKey(_mediaFile);
        _cache.Save(new TranscriptionResult
        {
            SourceFileName = "test.mp3",
            HashKey = key,
            Model = "medium",
            Segments = [.. Enumerable.Range(0, 6).Select(i => new TranscriptSegment(i * 2, i * 2 + 2, "ループ"))],
        });

        var c = Create();
        await c.OnMediaChangedAsync(_mediaFile);

        Assert.Equal(3, _lyricsVm.Rows.Count);
    }

    [Fact]
    public async Task ExtractionFailure_MarksFailed()
    {
        var c = Create(extractFails: true);
        await c.OnMediaChangedAsync(_mediaFile);
        Assert.Equal(LyricsState.Failed, _lyricsVm.State);
        Assert.Contains("音声を抽出できません", _lyricsVm.ErrorMessage);
    }

    [Fact]
    public async Task ModelNotDownloaded_MarksFailedWithGuidance()
    {
        var c = Create(modelDownloaded: false);
        await c.OnMediaChangedAsync(_mediaFile);
        Assert.Equal(LyricsState.Failed, _lyricsVm.State);
        Assert.Contains("未ダウンロード", _lyricsVm.ErrorMessage);
    }

    [Fact]
    public async Task Reanalyze_IgnoresExistingCache()
    {
        var key = ContentHasher.ComputeKey(_mediaFile);
        _cache.Save(new TranscriptionResult
        {
            SourceFileName = "test.mp3",
            HashKey = key,
            Model = "medium",
            Segments = [new(0, 1, "古い結果")],
        });

        var c = Create(segments: [new(0, 2, "新しい結果")]);
        await c.ReanalyzeAsync(_mediaFile);

        Assert.Single(_lyricsVm.Rows);
        Assert.Equal("新しい結果", _lyricsVm.Rows[0].Text);
        Assert.True(_cache.TryLoad(key, "medium", out var saved));
        Assert.Equal("新しい結果", saved!.Segments[0].Text);
    }

    [Fact]
    public async Task MediaSwitchDuringAnalysis_PreemptsOldJobAndSwitchesImmediately()
    {
        // 1曲目の解析(抽出)が実際に走り出している状態を作ってから2曲目に切り替える。
        // 1曲目はキャッシュ完了を待たずに即キャンセルされ、2曲目の解析にすぐ移行するはず
        var media2 = Path.Combine(_dir, "second.mp3");
        File.WriteAllBytes(media2, new byte[4096]);

        var settings = new SettingsStore(Path.Combine(_dir, "settings.json"));
        var modelsDir = Path.Combine(_dir, "models");
        var downloader = new ModelDownloader(new System.Net.Http.HttpClient(), modelsDir);
        Directory.CreateDirectory(modelsDir);
        File.WriteAllText(downloader.PathFor(WhisperModel.Medium), "dummy");

        var started = new TaskCompletionSource();
        var segments = new List<TranscriptSegment> { new(0, 3, "こんにちは"), new(3, 6, "テストです") };
        var c = new TranscriptionCoordinator(
            _cache,
            new TranscriptionQueue(),
            new FakeExtractor(_dir, blockPath: _mediaFile, started: started),
            new FakeTranscriberFactory(segments),
            downloader,
            settings,
            _lyricsVm,
            uiInvoke: a => a());

        var t1 = c.OnMediaChangedAsync(_mediaFile);
        await started.Task; // 1曲目の抽出(=解析)が実行中になるまで待つ

        var t2 = c.OnMediaChangedAsync(media2);
        await Task.WhenAll(t1, t2);

        // 1曲目は完走前にキャンセルされ、キャッシュされない
        Assert.False(_cache.TryLoad(ContentHasher.ComputeKey(_mediaFile), "medium", out _));
        // 2曲目はすぐに解析されキャッシュされる
        Assert.True(_cache.TryLoad(ContentHasher.ComputeKey(media2), "medium", out _));
        // UIは2曲目の内容のみ
        Assert.Equal(2, _lyricsVm.Rows.Count);
    }

    [Fact]
    public async Task OpeningTrackAlreadyBeingPrefetched_BackfillsSegmentsEmittedBeforeJoin()
    {
        // アイドル先読みで解析中の曲をユーザーが開くと、キューは重複解析を避けて
        // 同一キーの実行中ジョブに合流する。合流より前に出ていたセグメントも
        // 歌詞パネルに載ること(「解析が途中から」にならない)
        var settings = new SettingsStore(Path.Combine(_dir, "settings.json"));
        var modelsDir = Path.Combine(_dir, "models");
        var downloader = new ModelDownloader(new System.Net.Http.HttpClient(), modelsDir);
        Directory.CreateDirectory(modelsDir);
        File.WriteAllText(downloader.PathFor(WhisperModel.Medium), "dummy");

        var firstEmitted = new TaskCompletionSource();
        var gate = new TaskCompletionSource();
        var segments = new List<TranscriptSegment> { new(0, 3, "先読み中に出た行"), new(3, 6, "合流後に出た行") };
        var c = new TranscriptionCoordinator(
            _cache,
            new TranscriptionQueue(),
            new FakeExtractor(_dir),
            new GatedTranscriberFactory(segments, firstEmitted, gate.Task),
            downloader,
            settings,
            _lyricsVm,
            uiInvoke: a => a());

        var prefetch = c.EnsureAnalyzedAsync(_mediaFile); // UIに触れないバックグラウンド解析
        await firstEmitted.Task;
        Assert.Empty(_lyricsVm.Rows); // 先読み中は歌詞パネルに出さない

        var open = c.OnMediaChangedAsync(_mediaFile); // ユーザーが同じ曲を開く=実行中ジョブに合流
        await Task.Delay(200); // 合流(ハッシュ計算→キー確定)が済むまでの猶予
        gate.SetResult();
        await Task.WhenAll(prefetch, open);

        Assert.Equal(LyricsState.Ready, _lyricsVm.State);
        Assert.Equal(2, _lyricsVm.Rows.Count);
        Assert.Equal("先読み中に出た行", _lyricsVm.Rows[0].Text);
        Assert.Equal("合流後に出た行", _lyricsVm.Rows[1].Text);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }
}
