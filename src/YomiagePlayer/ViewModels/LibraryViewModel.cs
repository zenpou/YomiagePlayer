using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YomiagePlayer.Services;

namespace YomiagePlayer.ViewModels;

public partial class LibraryFolder(string path) : ObservableObject
{
    public string Path { get; } = path;
    public string DisplayName { get; } = System.IO.Path.GetFileName(
        path.TrimEnd(System.IO.Path.DirectorySeparatorChar)) is { Length: > 0 } name ? name : path;

    /// <summary>グリッド表示用のサムネイル。表示範囲に入ったときだけ読み込み、外れたら解放する。</summary>
    [ObservableProperty]
    private ImageSource? _thumbnail;

    /// <summary>読み込み要求済み(読み込み中を含む)。表示範囲外へ出たらfalseへ戻す。</summary>
    internal bool ThumbnailRequested;
}

public partial class LibraryViewModel(ThumbnailLoader? thumbnails = null) : ObservableObject
{
    public ObservableCollection<LibraryFolder> Folders { get; } = [];

    /// <summary>登録フォルダ一覧を絞り込む検索文字列(部分一致)。空なら全件表示。</summary>
    [ObservableProperty]
    private string _searchText = string.Empty;

    /// <summary>一覧の表示形式。true=サムネイルのグリッド、false=フォルダ名のリスト。</summary>
    [ObservableProperty]
    private bool _isGridView;

    /// <summary>フォルダ内のメディアをプレイリストへ投入する要求(replace=置換/追加)。</summary>
    public event Action<IReadOnlyList<string>, bool>? FilesRequested;

    public event Action? FoldersChanged;

    public void SetFolders(IEnumerable<string> paths)
    {
        Folders.Clear();
        foreach (var p in paths.Where(Directory.Exists))
            Folders.Add(new LibraryFolder(p));
    }

    public IEnumerable<string> FolderPaths => Folders.Select(f => f.Path);

    public void AddFolder(string path) => AddFolders([path]);

    public void AddFolders(IEnumerable<string> paths)
    {
        var added = false;
        foreach (var path in paths)
        {
            if (Folders.Any(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase)))
                continue;
            Folders.Add(new LibraryFolder(path));
            added = true;
        }
        if (added)
            FoldersChanged?.Invoke();
    }

    [RelayCommand]
    private void RemoveFolder(LibraryFolder folder) => RemoveFolders([folder]);

    public void RemoveFolders(IEnumerable<LibraryFolder> folders)
    {
        var removed = false;
        foreach (var folder in folders.ToList())
            removed |= Folders.Remove(folder);
        if (removed)
            FoldersChanged?.Invoke();
    }

    /// <summary>
    /// タイルが表示範囲に入ったときに呼ぶ。多重要求は無視する。
    /// 読み込みはバックグラウンドで、完了時にまだ表示範囲内なら反映する。
    /// </summary>
    public void EnsureThumbnail(LibraryFolder folder)
    {
        if (thumbnails is null || folder.ThumbnailRequested) return;
        folder.ThumbnailRequested = true;
        _ = LoadThumbnailAsync(folder);
    }

    private async Task LoadThumbnailAsync(LibraryFolder folder)
    {
        var image = await thumbnails!.LoadAsync(folder.Path);
        // 待っている間にスクロールで表示範囲から外れていたら捨てる(解放済みの枠を復活させない)
        if (folder.ThumbnailRequested) folder.Thumbnail = image;
    }

    /// <summary>表示範囲から外れたタイルの画像を解放する(1000件規模でも常駐メモリを一定に保つ)。</summary>
    public void ReleaseThumbnail(LibraryFolder folder)
    {
        folder.ThumbnailRequested = false;
        folder.Thumbnail = null;
    }

    public void OpenFolder(LibraryFolder folder, bool append)
    {
        if (!Directory.Exists(folder.Path)) return;
        var files = MainWindow.EnumerateMediaFiles(folder.Path);
        if (files.Count > 0)
            FilesRequested?.Invoke(files, !append);
    }
}
