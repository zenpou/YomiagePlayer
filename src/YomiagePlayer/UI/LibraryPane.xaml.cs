using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using YomiagePlayer.Services;
using YomiagePlayer.ViewModels;

namespace YomiagePlayer.UI;

public partial class LibraryPane : UserControl
{
    // グリッドのタイル寸法。LibraryPane.xaml の GridItemTemplate と一致させること
    private const double TileWidth = 106;
    private const double TileHeight = 146;

    // リスト表示時の高さ上限(左ペインをプレイリストと分け合うため)。
    // グリッド表示では解除し、MainWindow側で行を伸ばす
    private const double ListMaxHeight = 260;

    // 表示範囲の上下に先読み/保持しておく行数(スクロールしてから読み始めると間に合わないため)
    private const int OverscanRows = 2;

    private ScrollViewer? _scroll;

    private LibraryViewModel? Vm => DataContext as LibraryViewModel;

    public LibraryPane()
    {
        InitializeComponent();

        DataContextChanged += (_, _) =>
        {
            if (Vm is not { } vm) return;
            var view = CollectionViewSource.GetDefaultView(vm.Folders);
            view.Filter = o => o is LibraryFolder f
                && (string.IsNullOrEmpty(vm.SearchText)
                    || f.DisplayName.Contains(vm.SearchText, StringComparison.OrdinalIgnoreCase));
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(LibraryViewModel.SearchText))
                {
                    view.Refresh();
                    // 絞り込みで並び順が変わるので、表示範囲を計算し直す
                    QueueThumbnailRefresh();
                }
                else if (e.PropertyName == nameof(LibraryViewModel.IsGridView))
                {
                    ApplyViewMode();
                }
            };
            ApplyViewMode();
        };

        Loaded += (_, _) => ApplyViewMode();
    }

    private void ApplyViewMode()
    {
        if (Vm is not { } vm) return;
        MaxHeight = vm.IsGridView ? double.PositiveInfinity : ListMaxHeight;

        if (!vm.IsGridView)
        {
            // リストへ戻したら画像は全て捨てる(次にグリッドへ戻した時に読み直す)
            foreach (var folder in vm.Folders)
                vm.ReleaseThumbnail(folder);
            return;
        }
        QueueThumbnailRefresh();
    }

    /// <summary>レイアウト確定後に表示範囲を計算する(切り替え直後はScrollViewerの寸法が未確定)。</summary>
    private void QueueThumbnailRefresh() =>
        Dispatcher.BeginInvoke(RefreshVisibleThumbnails, DispatcherPriority.Loaded);

    private void List_ScrollChanged(object sender, ScrollChangedEventArgs e) => RefreshVisibleThumbnails();

    /// <summary>
    /// 表示範囲(＋前後数行)のタイルだけサムネイルを読み込み、範囲外は解放する。
    /// タイルのコンテナはVirtualizingWrapPanelが表示範囲分だけ生成するが、
    /// 画像の読み込み・解放はここで管理する。タイルが固定寸法なので表示範囲は
    /// スクロール位置から算出でき、1000件でもインデックス計算だけで済む。
    /// </summary>
    private void RefreshVisibleThumbnails()
    {
        if (Vm is not { IsGridView: true } vm) return;
        _scroll ??= FindScrollViewer(List);
        if (_scroll is not { ViewportHeight: > 0 } scroll) return;

        var items = CollectionViewSource.GetDefaultView(vm.Folders).Cast<LibraryFolder>().ToList();
        if (items.Count == 0) return;

        var columns = Math.Max(1, (int)(scroll.ViewportWidth / TileWidth));
        var firstRow = Math.Max(0, (int)(scroll.VerticalOffset / TileHeight) - OverscanRows);
        var rows = (int)Math.Ceiling(scroll.ViewportHeight / TileHeight) + OverscanRows * 2;
        var first = firstRow * columns;
        var last = Math.Min(items.Count - 1, first + rows * columns - 1);

        for (var i = 0; i < items.Count; i++)
        {
            if (i >= first && i <= last)
                vm.EnsureThumbnail(items[i]);
            else
                vm.ReleaseThumbnail(items[i]);
        }
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer sv) return sv;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            if (FindScrollViewer(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        }
        return null;
    }

    private void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var folders = FolderPicker.PickFolders();
        if (folders.Count > 0)
            Vm?.AddFolders(folders);
    }

    private void List_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // ダブルクリック=置換投入、Shift+ダブルクリック=追加投入
        if (List.SelectedItem is LibraryFolder folder)
            Vm?.OpenFolder(folder, append: Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
    }

    private void OpenReplace_Click(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is LibraryFolder folder)
            Vm?.OpenFolder(folder, append: false);
    }

    private void OpenAppend_Click(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is LibraryFolder folder)
            Vm?.OpenFolder(folder, append: true);
    }

    private void RemoveFolder_Click(object sender, RoutedEventArgs e) =>
        Vm?.RemoveFolders(List.SelectedItems.OfType<LibraryFolder>());

    private void List_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete) return;
        Vm?.RemoveFolders(List.SelectedItems.OfType<LibraryFolder>());
        e.Handled = true;
    }

    private void OpenInExplorer_Click(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is LibraryFolder folder)
            ExplorerLauncher.OpenFolder(folder.Path);
    }
}
