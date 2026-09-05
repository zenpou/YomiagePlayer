# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Commands

```powershell
dotnet build                                   # build everything (WinExe + Core + Tests)
dotnet test                                    # run all xUnit tests
dotnet test --filter "FullyQualifiedName~ContentHasher"   # run one test class
dotnet run --project src/YomiagePlayer         # run the app
src\YomiagePlayer\bin\Debug\net10.0-windows\YomiagePlayer.exe "C:\path\to\file.mp3"  # run built exe, optionally with a file to open immediately
```

VS Code から実行する場合は `.vscode/` の設定を使う: **F5**(「YomiagePlayer (デバッグ)」)でビルド→デバッグ実行、
`Ctrl+Shift+B` でビルド、テストは `test` タスク。どのタスクも先に `kill-app`(実行中インスタンスの停止)を挟む。

Before rebuilding, stop a running instance first (`Stop-Process -Name YomiagePlayer -Force`) — the WPF exe locks `YomiagePlayer.Core.dll` and the build fails with MSB3027/MSB3021 otherwise.

ffmpeg is not bundled in git. `tools/ffmpeg/ffmpeg.exe` and `ffprobe.exe` (LGPL build from BtbN/FFmpeg-Builds, see `tools/ffmpeg/README.md`) must be present locally for audio extraction to work; `FfmpegConfig.ConfigureFromRepoTools` walks up from the exe directory looking for `tools/ffmpeg`.

Test fixtures live in `tests/fixtures/` (`tone-1s.wav`/`tone-1s.mp4` generated via ffmpeg sine source, `speech-ja.wav` generated via `System.Speech` SAPI TTS for real Japanese-recognition testing).

## Architecture

Three projects: `src/YomiagePlayer.Core` (platform-agnostic logic, no WPF/LibVLC references), `src/YomiagePlayer` (WPF app: Views/ViewModels/Services), `tests/YomiagePlayer.Tests`.

### End-to-end flow

`MainWindow.FilesOpened` → files go into the playlist → `PlaylistViewModel.PlayRequested` → `MainWindow.PlayFile` starts LibVLC playback immediately and raises `MediaChanged` → `TranscriptionCoordinator.OnMediaChangedAsync` takes over:

1. Compute a fast content hash (`ContentHasher.ComputeKey`: SHA256 of `fileSize + first 1MB + last 1MB` — not a full-file hash, so it stays fast on large video files and survives renames/moves).
2. `TranscriptionCache.TryLoad(hash, model)` — cache file is `{hash}-{model}.json` under `%AppData%\YomiagePlayer\cache\`. Cache hit → segments load into the lyrics pane immediately, no re-analysis.
3. Cache miss → job goes into `TranscriptionQueue` (always 1 concurrent job, LIFO priority — a newly-opened track jumps ahead of anything still queued). User-initiated jobs (`OnMediaChangedAsync`/`ReanalyzeAsync`) enqueue with `preempt: true`, which cancels whatever job is currently *running* (via a per-running-job linked `CancellationTokenSource`, not the queue's shutdown token) so analysis switches to the newly-opened track immediately instead of waiting for the old one to finish; the preempted job's partial work is discarded (not cached). Background idle-prefetch jobs (`EnsureAnalyzedAsync`) enqueue with `preempt: false` (default) so they never interrupt each other or a user job. The job: `AudioExtractor` (ffmpeg → 16kHz mono WAV, cancellation kills the ffmpeg process via `CancellableThrough(ct)`) → `WhisperTranscriber.TranscribeAsync` (Whisper.net, streams `TranscriptSegment`s via `IAsyncEnumerable`, cancellation observed between segments) → each segment passes `HallucinationFilter` before being pushed to `LyricsViewModel.AddSegment` (streaming display, not wait-for-completion) → on completion, `TranscriptionCache.Save` writes atomically (`.tmp` → `File.Move` with overwrite).
4. UI updates are gated on `_currentKey == key` inside `TranscriptionCoordinator` — this is how a background/superseded job's completion avoids clobbering whatever track the user is currently looking at. The gate is evaluated *at dispatch time under `_uiLock`*, never inside the dispatched closure: `_uiInvoke` is `Dispatcher.BeginInvoke` (async), so a closure that re-checks the key on the UI thread can land in the panel of a track the user switched to in the meantime. The same lock guards `_live`, the running job's partial segments: because `TranscriptionQueue` makes a same-key `Enqueue` *join* the running job instead of starting a second one, a track that idle-prefetch already started analyzing would otherwise display "from the middle" (only the segments emitted after the join) — `SetCurrentKey` backfills what the live job already produced.

`IdleAnalysisService` runs on a timer and, whenever `TranscriptionQueue.IsIdle`, first tries the current playlist's upcoming tracks (in list order, ahead of the whole-library scan), then walks the registered library folders pre-analyzing one not-yet-cached file per tick via `TranscriptionCoordinator.EnsureAnalyzedAsync` (cache-only side effect, never touches the lyrics VM). Any user-initiated `OnMediaChangedAsync` still jumps the queue ahead of these background jobs *and* preempts one if it's already running (see above). A per-session `_visited` set avoids rescanning; `LibraryViewModel.FoldersChanged` resets it.

### Playback ↔ lyrics sync

`PlaybackService` wraps a single `LibVLC`/`MediaPlayer` and re-raises its events (`PositionChanged`, `LengthKnown`, `MediaEnded`, `PlayingChanged`) — these fire from VLC's own thread, so every subscriber (`MainWindow`, `PlaybackViewModel`) must marshal to the UI thread itself (`Dispatcher.BeginInvoke`); `PlaybackService` does not do this for you.

libVLC ignores `Time` writes while `Stopped`/`Ended`. `PlaybackService.SeekTo` handles this by stashing the target as `_pendingSeek` and restarting playback off the threadpool (`Player.Stop()` + `Player.Play()` inside a VLC callback would deadlock, hence `ThreadPool.QueueUserWorkItem`); the pending seek is applied when the `Playing` event fires. This is why clicking a lyric line works even when the player was stopped.

`LyricsViewModel.UpdatePosition` looks up the active segment via `SegmentLocator.FindIndex` (binary search over `Start`-sorted segments, half-open `[Start, End)` intervals — gaps between segments correctly return `-1`/no highlight rather than sticking on the previous line). `IsPositionAheadOfAnalysis` flags when playback has moved past everything transcribed so far (still-`Analyzing` state only) so the UI can show an "analyzing this part" banner instead of silently showing nothing.

### Hallucination mitigation

Whisper reliably hallucinates in silence/non-speech-heavy audio (this app's primary ASMR use case), most visibly by emitting bracketed annotations. `HallucinationFilter.ShouldDrop` strips `(...)`/`（...）`/`[...]`/`【...】` spans and drops the segment if nothing else remains (so a bare `(笑)` segment is dropped, but `そうなんだ(笑)` is kept), plus drops short (<2s) exact repeats of the previous segment (repeat-loop detection) while leaving longer repeats alone (could be a legitimate chorus). Whisper.net 1.9.1 has no VAD builder API, so the mitigation is text-based post-filtering plus `WithNoContext()`/`WithNoSpeechThreshold`/`WithEntropyThreshold` on the `WhisperProcessorBuilder` — there is no actual VAD pre-pass.

### DI wiring

`App.xaml.cs` builds a flat `ServiceCollection` — nearly everything is a singleton, including `TranscriptionCoordinator` and `TranscriptionQueue`, so there is exactly one queue/cache/coordinator for the process lifetime. `TranscriptionCoordinator` takes its UI-thread marshaling callback (`Action<Action> uiInvoke`) as a constructor parameter specifically so it can be unit-tested with a synchronous inline invoker (see `TranscriptionCoordinatorTests`) instead of requiring a real Dispatcher.

`ITranscriberFactory`/`IAudioExtractorService` exist purely so `TranscriptionCoordinator` and `IdleAnalysisService` can be tested with fakes — production only ever wires `WhisperTranscriberFactory`/`AudioExtractor`.

### Namespace collision gotcha

`YomiagePlayer.Core` (this project's own root namespace) collides with `LibVLCSharp.Shared.Core` (the static class with `Core.Initialize()`). Always fully qualify as `LibVLCSharp.Shared.Core.Initialize()`.

### ボスが来たモード (panic hide)

`PanicModeService` (wired in `App.xaml.cs` *after* `window.Show()`, because it needs a real HWND) turns one global hotkey into: mute → pause → hide window → tray icon. Four non-obvious constraints:

- **`Hide()` only — never touch `Window.ShowInTaskbar`.** A hidden WPF window already drops out of the taskbar *and* Alt+Tab, and assigning `ShowInTaskbar` can make WPF recreate the native handle, which would break both the `VideoView` child HWND and the `HwndSource` message hooks that the hotkey and tray icon depend on. Verified: the HWND is identical before and after a hide/restore cycle.
- **Tray icon is raw `Shell_NotifyIcon` P/Invoke** (`TrayIcon`), not `System.Windows.Forms.NotifyIcon` or Hardcodet — `UseWindowsForms` would add WinForms assemblies to the self-contained publish that `scripts/publish.ps1` works hard to keep small. Note Windows 11 files a newly-registered tray icon into the *overflow* flyout by default; the user has to drag it out once to see it on the taskbar. The tooltip is deliberately just `"YomiagePlayer"` — never the track name.
- **The hotkey can fail to register.** `RegisterHotKey` returns false with Win32 error 1409 when another app already owns the combination (this happened with the original `Ctrl+Alt+B` default on the dev machine, hence the current `HotkeySpec.Default` of `Ctrl+Alt+Z`). `GlobalHotkey.LastError` is surfaced as a message in the settings window instead of failing silently. `HotkeySpec` (Core, testable) also refuses to register an unmodified ordinary key — a bare letter registered globally swallows that key in every other app.
- **Restore does not resume playback**, and `IdleAnalysisService.Pause()` only stops the timer — a Whisper job already running is left to finish, since cancelling discards its partial work and the whole file would need re-analysis.

### ライブラリのサムネイル表示

`LibraryPane` はヘッダーのトグルで「フォルダ名のリスト」と「表紙画像のグリッド」を切り替える
(`LibraryViewModel.IsGridView`、`AppSettings.LibraryGridView` で永続化)。実測1,342フォルダの
ライブラリを前提にしているため、次が前提条件:

- 代表画像の探索は `ArtworkLocator.FindFolderCover` (フォルダ直下・非再帰)。一覧用なので
  `FindDirectoryImages` の祖先遡り・再帰探索は使わない。fanza-downloader が生成する
  `thumbnail.jpg` が作品フォルダ直下にあるため、全1,342件がこの1回の列挙で当たる。
- `ThumbnailLoader` は必ず `DecodePixelWidth` を指定して縮小デコードする。指定しないと
  1枚あたり数MB(1200x1600のJPEGで約7.7MB)のビットマップになり、数百件でメモリを食い潰す。
  縮小結果は `%AppData%\YomiagePlayer\cache\thumbs\` にJPEGでキャッシュ(実測1枚約11KB、
  コールド5.4ms/枚 → ウォーム0.9ms/枚)。
- `WrapPanel` はUI仮想化しないので全コンテナが実体化する。重いのは画像なので、
  `LibraryPane.RefreshVisibleThumbnails` が表示範囲(±2行)のタイルだけ読み込み、範囲外は
  `ReleaseThumbnail` で捨てる。表示範囲はスクロール位置からの算術計算で求めているため、
  **`GridItemTemplate` のタイル寸法と `TileWidth`/`TileHeight` 定数は必ず一致させること**。

### Atomic writes

Both `TranscriptionCache.Save` and `SettingsStore.Save` write to `{path}.tmp` then `File.Move(tmp, final, overwrite: true)` — this is deliberate (crash-safety for long-running transcriptions and cheap settings writes alike); don't replace with a direct `File.WriteAllText`.

### Airspace (LibVLCSharp.WPF)

`VideoView.Content` in `MainWindow.xaml` renders as a separate floating HWND overlaid on the video, not a real WPF child — confirmed via `PrintWindow` capture during the Task-11 spike (see `docs/plans/2026-07-08-spike-notes.md`). Drag&drop and overlay controls must be attached to *both* the outer `Window` and the `VideoView.Content` root, not just one.

### PowerShell + Japanese text

Don't use PowerShell (`Get-Content`/`Set-Content`) to bulk-edit source files containing Japanese text — PS 5.1 misreads BOM-less UTF-8 as ANSI and corrupts it silently. Use the Edit/Write tools instead. (This happened once and required restoring 4 test files from git.)

The same corruption hits `.ps1` scripts themselves: Windows PowerShell 5.1 parses a BOM-less UTF-8 script using the system codepage, and Japanese text can corrupt into byte sequences that break tokenization (not just cosmetic mojibake — `scripts/publish.ps1` failed to parse at all until Japanese comments/messages were replaced with ASCII). Keep `.ps1` files ASCII-only unless you add a UTF-8 BOM.

### Distributable build

`scripts/publish.ps1` runs `dotnet publish --self-contained` for a single RID (default win-x64) as a **single-file** build (`PublishSingleFile` + `IncludeNativeLibrariesForSelfExtract` + `DebugType=embedded`) into `dist/<rid>/YomiagePlayer/`, and zips that folder so the archive unpacks to a single version-less `YomiagePlayer/` directory. Single-file is what keeps the ~300 managed/runtime DLLs out of the top level: the exe contains the runtime and every managed assembly, the .NET/WPF native DLLs are extracted to `%TEMP%\.net\YomiagePlayer\` on first start, and the top level is just `YomiagePlayer.exe`, `THIRD-PARTY-NOTICES.md`, and the `ffmpeg/`, `libvlc/<rid>/`, `runtimes/` folders (the script prints this layout and warns if anything else is loose there). LibVLC and Whisper.net natives stay on disk because both locate them relative to `AppContext.BaseDirectory` (Whisper.net probes `runtimes/<rid>` from `AppDomain.BaseDirectory`; `PlaybackService` passes `libvlc/win-<arch>` under `AppContext.BaseDirectory` to `Core.Initialize` explicitly, since `Assembly.Location` is empty in a single-file bundle). Do not set `IncludeAllContentForSelfExtract` — that would pull those folders into the bundle too. After publishing, the script deletes the native-file trees for every *other* architecture. This pruning is necessary because LibVLCSharp copies `libvlc/{win-x64,win-x86,win-arm64}/` unconditionally (the script also turns off the other arches via the package's `VlcWindows*Enabled` switches, the prune is the safety net) and Whisper.net.Runtime.* copies `runtimes/{<rid>,cuda/<rid>,vulkan/<rid>}/` for win/linux/macos unconditionally — a RID-specific publish does not filter these on its own (verified: an unpruned publish is ~870MB). The script also copies `tools/ffmpeg/*.exe` into `ffmpeg/` (matching `FfmpegConfig.Configure`'s exe-adjacent lookup in `App.xaml.cs`) and `docs/licenses/THIRD-PARTY-NOTICES.md` into the output root (matching `SettingsViewModel.LoadLicensesText`'s exe-adjacent lookup). The Whisper model itself is never bundled — it's downloaded post-install via the Settings window.

## Design docs

`docs/plans/` has the full design doc, implementation plan (task-by-task with exact test code), a Fable-model architecture review and its resolution, spike notes, and integration-checklist results — read these before making structural changes, they contain the reasoning behind decisions summarized above.
