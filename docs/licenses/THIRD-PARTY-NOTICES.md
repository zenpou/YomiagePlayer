# サードパーティライセンス表記

YomiagePlayerは以下のオープンソースソフトウェアを利用しています。

## LibVLC / LibVLCSharp
- ライセンス: LGPL 2.1
- https://www.videolan.org/ / https://github.com/videolan/libvlcsharp
- libvlcは動的リンクで利用しており、LGPL 2.1の条件に従い差し替え可能です。

## ffmpeg (LGPLビルド)
- ライセンス: LGPL 2.1+
- https://ffmpeg.org/
- BtbN FFmpeg-Builds (win64-lgpl) のバイナリを音声抽出・変換に利用しています。
- ソースコードは https://github.com/BtbN/FFmpeg-Builds から入手できます。

## Whisper.net / whisper.cpp
- ライセンス: MIT
- https://github.com/sandrohanea/whisper.net / https://github.com/ggerganov/whisper.cpp

## Whisperモデル (OpenAI)
- ライセンス: MIT
- https://github.com/openai/whisper
- ggml変換版モデルを https://huggingface.co/ggerganov/whisper.cpp から取得します。

## FFMpegCore
- ライセンス: MIT
- https://github.com/rosenbjerg/FFMpegCore

## CommunityToolkit.Mvvm
- ライセンス: MIT
- https://github.com/CommunityToolkit/dotnet

## gong-wpf-dragdrop
- ライセンス: BSD 3-Clause
- https://github.com/punker76/gong-wpf-dragdrop

## VirtualizingWrapPanel
- ライセンス: MIT
- https://github.com/sbaeumlisberger/VirtualizingWrapPanel

## Serilog
- ライセンス: Apache 2.0
- https://serilog.net/

## TagLibSharp
- ライセンス: LGPL 2.1
- https://github.com/mono/taglib-sharp
- 音声ファイルのメタデータ(埋め込みアートワーク)読み取りに利用しています。動的リンクで利用しており、LGPL 2.1の条件に従い差し替え可能です。
