using System.IO;
using YomiagePlayer.Core.Cache;

namespace YomiagePlayer.Tests;

public class ThumbnailCacheTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
    private readonly ThumbnailCache _cache;

    public ThumbnailCacheTests()
    {
        Directory.CreateDirectory(_dir);
        _cache = new ThumbnailCache(Path.Combine(_dir, "thumbs"));
    }

    private string CreateSource(string name = "cover.jpg", string content = "original")
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void PathFor_MissingSource_ReturnsNull()
        => Assert.Null(_cache.PathFor(Path.Combine(_dir, "nope.jpg"), 200));

    [Fact]
    public void SaveThenTryGetPath_ReturnsSavedBytes()
    {
        var source = CreateSource();

        Assert.Null(_cache.TryGetPath(source, 200));
        _cache.Save(source, 200, [1, 2, 3]);

        var cached = _cache.TryGetPath(source, 200);
        Assert.NotNull(cached);
        Assert.Equal<byte[]>([1, 2, 3], File.ReadAllBytes(cached));
    }

    [Fact]
    public void TryGetPath_DifferentPixelWidth_IsSeparateEntry()
    {
        var source = CreateSource();
        _cache.Save(source, 200, [1]);

        Assert.NotNull(_cache.TryGetPath(source, 200));
        Assert.Null(_cache.TryGetPath(source, 400));
    }

    [Fact]
    public void TryGetPath_SourceRewritten_InvalidatesEntry()
    {
        var source = CreateSource();
        _cache.Save(source, 200, [1]);
        var before = _cache.PathFor(source, 200);

        // 中身とサイズが変われば別キーになる(更新日時の粒度に依存させない)
        File.WriteAllText(source, "replaced image");

        Assert.NotEqual(before, _cache.PathFor(source, 200));
        Assert.Null(_cache.TryGetPath(source, 200));
    }

    public void Dispose()
    {
        GC.SuppressFinalize(this);
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }
}
