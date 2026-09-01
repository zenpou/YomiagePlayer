using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using YomiagePlayer.Core.Cache;
using YomiagePlayer.Core.Library;

namespace YomiagePlayer.Services;

/// <summary>
/// ライブラリのフォルダ代表画像を、一覧タイル用の縮小ビットマップとして読み込む。
/// 1000件規模の登録フォルダを前提にしているため、次の3点が要:
///  - DecodePixelWidth を指定して縮小デコードする。指定しないと1枚あたり数MB
///    (1200x1600のJPEGで約7.7MB)のビットマップになり、数百件でメモリを食い潰す。
///  - 縮小結果をJPEGでディスクキャッシュし、2回目以降は元画像のデコード自体を省く。
///  - 同時デコード数を絞り、スクロール中でもUIスレッドとディスクを詰まらせない。
/// 生成したビットマップは Freeze 済みなので、そのままUIスレッドへ渡してよい。
/// </summary>
public sealed class ThumbnailLoader(ThumbnailCache cache, int pixelWidth = 200)
{
    private readonly SemaphoreSlim _gate = new(3);

    /// <summary>フォルダの代表画像を縮小して返す。画像が無い/読めない場合は null。</summary>
    public async Task<ImageSource?> LoadAsync(string folderPath)
    {
        await _gate.WaitAsync().ConfigureAwait(true);
        try
        {
            return await Task.Run(() => Load(folderPath)).ConfigureAwait(true);
        }
        finally
        {
            _gate.Release();
        }
    }

    private ImageSource? Load(string folderPath)
    {
        if (ArtworkLocator.FindFolderCover(folderPath) is not { } source) return null;

        if (cache.TryGetPath(source, pixelWidth) is { } cached
            && ReadBytes(cached) is { } cachedBytes
            && Decode(cachedBytes, decodeWidth: 0) is { } hit)
            return hit;

        if (ReadBytes(source) is not { } bytes) return null;
        var bmp = Decode(bytes, pixelWidth);
        if (bmp is null) return null;

        if (Encode(bmp) is { } jpeg)
            cache.Save(source, pixelWidth, jpeg);
        return bmp;
    }

    private static byte[]? ReadBytes(string path)
    {
        try { return File.ReadAllBytes(path); }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    /// <summary>decodeWidth&gt;0 なら縮小デコード。壊れた画像・未対応形式は null。</summary>
    private static BitmapSource? Decode(byte[] bytes, int decodeWidth)
    {
        try
        {
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            if (decodeWidth > 0) bmp.DecodePixelWidth = decodeWidth;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze(); // バックグラウンドスレッド生成のためUIスレッドへ渡す前に必須
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static byte[]? Encode(BitmapSource bmp)
    {
        try
        {
            var encoder = new JpegBitmapEncoder { QualityLevel = 80 };
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            return ms.ToArray();
        }
        catch
        {
            // キャッシュできなくても表示自体は続行できるので握り潰す
            return null;
        }
    }
}
