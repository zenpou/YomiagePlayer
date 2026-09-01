using System.IO;
using YomiagePlayer.Core.Library;

namespace YomiagePlayer.Tests;

/// <summary>ライブラリ一覧タイル用の代表画像選択(ArtworkLocator.FindFolderCover)。</summary>
public class FolderCoverTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

    public FolderCoverTests() => Directory.CreateDirectory(_dir);

    private string Create(string relativePath)
    {
        var path = Path.Combine(_dir, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, [0x89, 0x50, 0x4E, 0x47]);
        return path;
    }

    [Fact]
    public void PrefersThumbnailOverOtherImages()
    {
        Create("sample-001.jpg");
        var expected = Create("thumbnail.jpg");

        Assert.Equal(expected, ArtworkLocator.FindFolderCover(_dir));
    }

    [Fact]
    public void FallsBackToFirstImageByName()
    {
        Create("z.jpg");
        var expected = Create("a.png");

        Assert.Equal(expected, ArtworkLocator.FindFolderCover(_dir));
    }

    [Fact]
    public void IgnoresNonImagesAndSubfolders()
    {
        Create("track.mp3");
        Create("mp3/cover.jpg"); // サブフォルダは見に行かない(一覧のI/Oを抑えるため)

        Assert.Null(ArtworkLocator.FindFolderCover(_dir));
    }

    [Fact]
    public void MissingFolder_ReturnsNull()
        => Assert.Null(ArtworkLocator.FindFolderCover(Path.Combine(_dir, "nope")));

    public void Dispose()
    {
        GC.SuppressFinalize(this);
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }
}
