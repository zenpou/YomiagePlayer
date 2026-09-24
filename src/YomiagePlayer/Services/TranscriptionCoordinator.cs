using System.IO;
using Serilog;
using YomiagePlayer.Core.Cache;
using YomiagePlayer.Core.Library;
using YomiagePlayer.Core.Models;
using YomiagePlayer.Core.Transcription;
using YomiagePlayer.ViewModels;

namespace YomiagePlayer.Services;

/// <summary>
/// 「メディアを開く → キャッシュ探索 → (未命中なら)抽出+文字起こし → 歌詞パネルへ反映」
/// を束ねる中核オーケストレータ。
/// - 解析はTranscriptionQueue(同時1件)経由。曲を切り替えても進行中ジョブは完走しキャッシュされる
/// - UI反映は「現在表示中の曲」のジョブのみ(キーで判定)
/// </summary>
public sealed class TranscriptionCoordinator : IDisposable
{
    private readonly TranscriptionCache _cache;
    private readonly TranscriptionQueue _queue;
    private readonly IAudioExtractorService _extractor;
    private readonly ITranscriberFactory _transcriberFactory;
    private readonly ModelDownloader _downloader;
    private readonly SettingsStore _settings;
    private readonly LyricsViewModel _lyricsVm;
    private readonly Action<Action> _uiInvoke;

    // キャッシュ読み込み時の再適用用。フィルタ改善前に保存されたキャッシュも再解析なしで掃除される
    private readonly HallucinationFilter _filter = new();

    private readonly object _transcriberLock = new();
    private (WhisperModel Model, ITranscriber Instance)? _transcriber;

    /// <summary>実行中ジョブの途中経過。後から同じ曲が開かれたとき既出セグメントを流し込むために保持する。</summary>
    private sealed class LiveJob(string key)
    {
        public string Key { get; } = key;
        public List<TranscriptSegment> Segments { get; } = [];
        public double DurationSec { get; set; }
    }

    // 表示対象キーの切り替えとUI更新の発行を直列化するロック。_currentKey/_liveはこの下でのみ触る
    private readonly object _uiLock = new();
    private volatile string? _currentKey;
    private LiveJob? _live;

    public TranscriptionCoordinator(
        TranscriptionCache cache,
        TranscriptionQueue queue,
        IAudioExtractorService extractor,
        ITranscriberFactory transcriberFactory,
        ModelDownloader downloader,
        SettingsStore settings,
        LyricsViewModel lyricsVm,
        Action<Action> uiInvoke)
    {
        _cache = cache;
        _queue = queue;
        _extractor = extractor;
        _transcriberFactory = transcriberFactory;
        _downloader = downloader;
        _settings = settings;
        _lyricsVm = lyricsVm;
        _uiInvoke = uiInvoke;
    }

    private WhisperModel CurrentModel
    {
        get
        {
            WhisperModelInfo.TryParse(_settings.Load().Model, out var model);
            return model;
        }
    }

    public Task OnMediaChangedAsync(string mediaPath) => HandleAsync(mediaPath, force: false);

    /// <summary>
    /// UIに触れないバックグラウンド解析(アイドル時のライブラリ事前解析用)。
    /// 解析を実行したらtrue、キャッシュ済み・モデル未DL・失敗ならfalse。
    /// </summary>
    public async Task<bool> EnsureAnalyzedAsync(string mediaPath)
    {
        var model = CurrentModel;
        if (!_downloader.IsDownloaded(model)) return false;

        string key;
        try
        {
            key = await Task.Run(() => ContentHasher.ComputeKey(mediaPath)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "バックグラウンド解析: ハッシュ計算失敗 {Path}", mediaPath);
            return false;
        }

        if (_cache.TryLoad(key, model.Id(), out _)) return false;

        try
        {
            await _queue.Enqueue(key, ct => RunJobAsync(mediaPath, key, model, ct))
                .ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "バックグラウンド解析失敗: {Path}", mediaPath);
            return false;
        }
    }

    /// <summary>右クリック「再解析」。キャッシュを消して解析し直す。</summary>
    public Task ReanalyzeAsync(string mediaPath) => HandleAsync(mediaPath, force: true);

    /// <summary>
    /// 表示対象がkeyのままの場合だけUI更新を発行する。判定と発行をロック下で行うのが要点——
    /// UI更新は非同期(Dispatcher.BeginInvoke)なので、キー判定をクロージャの中で行うと
    /// 「発行済み・未実行」の更新が切り替え後のパネルに紛れ込む。発行するか否かは発行時点で決める。
    /// </summary>
    private void InvokeIfCurrent(string key, Action action)
    {
        lock (_uiLock)
        {
            if (_currentKey == key) _uiInvoke(action);
        }
    }

    /// <summary>新しいメディアを開いた。表示対象を未確定に戻して歌詞パネルを空にする。</summary>
    private void BeginNewMedia()
    {
        lock (_uiLock)
        {
            _currentKey = null;
            _uiInvoke(() => _lyricsVm.Reset(0));
        }
    }

    /// <summary>
    /// 表示対象キーを確定する。そのキーのジョブが既に実行中(アイドル先読みなど)なら、
    /// 合流より前に出力済みのセグメントを歌詞パネルへ流し込む。
    /// キューは同一キーの実行中ジョブに合流する(重複解析の抑止)ため、これがないと
    /// 先読みで既に消化済みの冒頭部分が表示されず「解析が途中から」になる。
    /// </summary>
    private void SetCurrentKey(string key)
    {
        lock (_uiLock)
        {
            _currentKey = key;
            if (_live is not { } live || live.Key != key) return;

            var duration = live.DurationSec;
            var backfill = live.Segments.ToList();
            _uiInvoke(() =>
            {
                if (duration > 0) _lyricsVm.SetDuration(duration);
                foreach (var seg in backfill)
                    _lyricsVm.AddSegment(seg);
            });
        }
    }

    private async Task HandleAsync(string mediaPath, bool force)
    {
        var model = CurrentModel;
        BeginNewMedia();

        string key;
        try
        {
            key = await Task.Run(() => ContentHasher.ComputeKey(mediaPath)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "ハッシュ計算失敗: {Path}", mediaPath);
            _uiInvoke(() => _lyricsVm.MarkFailed("ファイルを読み取れませんでした"));
            return;
        }
        SetCurrentKey(key);

        if (force)
            _cache.Delete(key, model.Id());

        if (_cache.TryLoad(key, model.Id(), out var cached))
        {
            var segments = _filter.Apply(cached!.Segments).ToList();
            InvokeIfCurrent(key, () => _lyricsVm.LoadAll(segments));
            return;
        }

        if (!_downloader.IsDownloaded(model))
        {
            InvokeIfCurrent(key, () => _lyricsVm.MarkFailed(
                $"モデル({model.Id()})が未ダウンロードです。設定画面からダウンロードしてください。"));
            return;
        }

        try
        {
            // preempt: true — 実行中の別ジョブ(古いトラックの解析やアイドル先読み)があれば
            // 即キャンセルし、ユーザーが今開いたこのトラックの解析にすぐ移行する
            await _queue.Enqueue(key, ct => RunJobAsync(mediaPath, key, model, ct), preempt: true)
                .ConfigureAwait(false);
            InvokeIfCurrent(key, _lyricsVm.MarkReady);
        }
        catch (OperationCanceledException)
        {
            // アプリ終了・キュー破棄。UIはそのまま
        }
        catch (Exception ex)
        {
            Log.Error(ex, "文字起こし失敗: {Path}", mediaPath);
            InvokeIfCurrent(key, () => _lyricsVm.MarkFailed(ex is AudioExtractionException
                ? "音声を抽出できませんでした"
                : "文字起こしに失敗しました"));
        }
    }

    private async Task<TranscriptionResult> RunJobAsync(
        string mediaPath, string key, WhisperModel model, CancellationToken ct)
    {
        var wavPath = await _extractor.ExtractWavAsync(mediaPath, ct).ConfigureAwait(false);
        var live = new LiveJob(key);
        try
        {
            // 16kHz mono 16bit PCM: 32000 bytes/秒(ヘッダ44byteは誤差として無視)
            var durationSec = new FileInfo(wavPath).Length / 32000.0;
            live.DurationSec = durationSec;
            lock (_uiLock)
            {
                // 途中経過の公開とUI発行はセットでロック下に置く。
                // これ以降このジョブに合流したHandleAsyncはSetCurrentKeyで既出分を拾える
                _live = live;
                if (_currentKey == key) _uiInvoke(() => _lyricsVm.SetDuration(durationSec));
            }

            var transcriber = GetTranscriber(model);
            await foreach (var seg in transcriber.TranscribeAsync(wavPath, ct).ConfigureAwait(false))
            {
                lock (_uiLock)
                {
                    live.Segments.Add(seg);
                    if (_currentKey == key) _uiInvoke(() => _lyricsVm.AddSegment(seg));
                }
            }

            var result = new TranscriptionResult
            {
                SourceFileName = Path.GetFileName(mediaPath),
                HashKey = key,
                Model = model.Id(),
                DurationSec = durationSec,
                Segments = live.Segments,
            };
            _cache.Save(result);
            Log.Information("解析完了: {File} ({Count}セグメント)", result.SourceFileName, live.Segments.Count);
            return result;
        }
        finally
        {
            lock (_uiLock)
            {
                if (ReferenceEquals(_live, live)) _live = null;
            }
            AudioExtractor.DeleteWav(wavPath);
        }
    }

    private ITranscriber GetTranscriber(WhisperModel model)
    {
        lock (_transcriberLock)
        {
            if (_transcriber is { } t && t.Model == model)
                return t.Instance;
            _transcriber?.Instance.Dispose();
            var created = _transcriberFactory.Create(model);
            _transcriber = (model, created);
            return created;
        }
    }

    public async Task ShutdownAsync()
    {
        await _queue.ShutdownAsync().ConfigureAwait(false);
        Dispose();
    }

    public void Dispose()
    {
        lock (_transcriberLock)
        {
            _transcriber?.Instance.Dispose();
            _transcriber = null;
        }
    }
}

public class WhisperTranscriberFactory(ModelDownloader downloader, HallucinationFilter filter)
    : ITranscriberFactory
{
    public ITranscriber Create(WhisperModel model)
        => new WhisperTranscriber(downloader.PathFor(model), filter);
}
