using System.Security.Cryptography;
using System.Text;

namespace YomiagePlayer.Core.Cache;

/// <summary>
/// ライブラリ一覧タイル用の縮小済み画像(JPEG)のディスクキャッシュ。
/// キーは 元画像パス + 更新日時 + サイズ + 縮小幅 のSHA256なので、画像を差し替えたり
/// タイルサイズを変えたりすれば自動的に別エントリになる(古いエントリは残るが1件数KB)。
/// 書き込みは TranscriptionCache と同じく .tmp → rename の原子的置換。
/// </summary>
public class ThumbnailCache(string cacheDir)
{
    public ThumbnailCache() : this(AppPaths.Thumbnails) { }

    /// <summary>この元画像・縮小幅に対応するキャッシュファイルのパス。元画像が無ければnull。</summary>
    public string? PathFor(string sourceImagePath, int pixelWidth)
    {
        var info = new FileInfo(sourceImagePath);
        if (!info.Exists) return null;

        var key = $"{sourceImagePath.ToLowerInvariant()}|{info.LastWriteTimeUtc.Ticks}|{info.Length}|{pixelWidth}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return Path.Combine(cacheDir, Convert.ToHexStringLower(hash)[..32] + ".jpg");
    }

    /// <summary>キャッシュ済みなら縮小画像のパス、未生成なら null。</summary>
    public string? TryGetPath(string sourceImagePath, int pixelWidth)
        => PathFor(sourceImagePath, pixelWidth) is { } path && File.Exists(path) ? path : null;

    /// <summary>縮小画像を保存する。保存できなかった場合(ディスク不調等)は黙って諦める。</summary>
    public void Save(string sourceImagePath, int pixelWidth, byte[] jpegBytes)
    {
        if (PathFor(sourceImagePath, pixelWidth) is not { } path) return;
        try
        {
            Directory.CreateDirectory(cacheDir);
            var tmp = path + ".tmp";
            File.WriteAllBytes(tmp, jpegBytes);
            File.Move(tmp, path, overwrite: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
