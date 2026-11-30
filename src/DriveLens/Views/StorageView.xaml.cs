using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using DriveLens.Controls;
using DriveLens.Core;
using DriveLens.Core.Scan;
using DriveLens.Infrastructure;
using DriveLens.ViewModels;
using Microsoft.Win32;

namespace DriveLens.Views;

public partial class StorageView : UserControl
{
    private StorageViewModel? _viewModel;
    private bool _treeHadFocus;

    public StorageView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach(DataContext as StorageViewModel);
        Map.HoverChanged += OnMapHover;
        Map.BlockClicked += OnMapClicked;
        Map.BlockActivated += OnMapActivated;
    }

    private void Attach(StorageViewModel? viewModel)
    {
        if (ReferenceEquals(_viewModel, viewModel)) return;
        if (_viewModel != null)
        {
            _viewModel.RowsResetting -= OnRowsResetting;
            _viewModel.RowsReset -= OnRowsReset;
            _viewModel.ViewChanged -= UpdateSortArrows;
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.ActivityChanged -= UpdateSelectionBar;
        }
        _viewModel = viewModel;
        if (viewModel != null)
        {
            viewModel.RowsResetting += OnRowsResetting;
            viewModel.RowsReset += OnRowsReset;
            viewModel.ViewChanged += UpdateSortArrows;
            viewModel.PropertyChanged += OnViewModelPropertyChanged;
            viewModel.ActivityChanged += UpdateSelectionBar;
        }
        UpdateSortArrows();
        UpdateMapPlacement();
        UpdateSelectionBar();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(StorageViewModel.MapVisible)) UpdateMapPlacement();
        if (e.PropertyName is nameof(StorageViewModel.Tab) or nameof(StorageViewModel.Selected)
            or nameof(StorageViewModel.ShowSearchResults))
        {
            UpdateSelectionBar();
        }
    }

    private TreeModel? Tree => _viewModel?.Selected?.Tree;

    // --- keeping keyboard focus across row refreshes -------------------------------------

    private void OnRowsResetting() => _treeHadFocus = TreeList.IsKeyboardFocusWithin;

    private void OnRowsReset()
    {
        if (!_treeHadFocus) return;
        _treeHadFocus = false;
        // The refresh rebuilt the row containers; once layout has run, put focus back on the selected row.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(FocusSelectedRow));
    }

    private void FocusSelectedRow()
    {
        if (TreeList.SelectedItem is { } item &&
            TreeList.ItemContainerGenerator.ContainerFromItem(item) is ListBoxItem container)
        {
            container.Focus();
        }
        else
        {
            TreeList.Focus();
        }
    }

    // --- sorting -------------------------------------------------------------------------

    private void OnSortClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel == null || sender is not Button { Tag: string tag }) return;
        if (Enum.TryParse(tag, out SortColumn column)) _viewModel.SortBy(column);
    }

    private void UpdateSortArrows()
    {
        var arrows = new (SortColumn Column, TextBlock Arrow)[]
        {
            (SortColumn.Name, SortName), (SortColumn.Share, SortShare), (SortColumn.Size, SortSize),
            (SortColumn.Allocated, SortAllocated), (SortColumn.Files, SortFiles),
            (SortColumn.Folders, SortFolders), (SortColumn.Modified, SortModified),
        };
        foreach (var (column, arrow) in arrows)
        {
            bool active = _viewModel != null && _viewModel.SortColumn == column;
            arrow.Text = !active ? "" : _viewModel!.Descending ? "" : "";
        }
    }

    // --- tree interaction ------------------------------------------------------------------

    private void OnTwistyClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TreeRow row } && Tree is { } tree)
        {
            tree.Selected = row;
            _ = tree.ToggleAsync(row);
        }
        e.Handled = true;
    }

    private void OnTreeRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (sender is not ListBoxItem { DataContext: TreeRow row } || Tree is not { } tree) return;
        if (IsInsideButton(e.OriginalSource as DependencyObject)) return;   // the arrow handles its own clicks

        if (row.CanExpand) _ = tree.ToggleAsync(row);
        else if (row.IsFile) Shell.ShowInExplorer(row.FullPath, true);
        e.Handled = true;
    }

    private void OnTreeKeyDown(object sender, KeyEventArgs e)
    {
        if (Tree is not { } tree || TreeList.SelectedItem is not TreeRow row) return;

        switch (e.Key)
        {
            case Key.Right:
                if (row.CanExpand && !row.IsExpanded) _ = tree.ToggleAsync(row);
                else if (row.IsExpanded) SelectRowAt(TreeList.SelectedIndex + 1);
                e.Handled = true;
                break;

            case Key.Left:
                if (row.IsExpanded) _ = tree.ToggleAsync(row);
                else if (row.Parent != null) SelectRow(row.Parent);
                e.Handled = true;
                break;

            case Key.Enter:
            case Key.Space:
                if (row.CanExpand) _ = tree.ToggleAsync(row);
                else if (row.IsFile && e.Key == Key.Enter) Shell.ShowInExplorer(row.FullPath, true);
                e.Handled = true;
                break;

            case Key.C when Keyboard.Modifiers == ModifierKeys.Control:
                Shell.CopyText(row.FullPath);
                e.Handled = true;
                break;

            case Key.Delete:
                _ = DeleteSelectionAsync();
                e.Handled = true;
                break;
        }
    }

    private void SelectRowAt(int index)
    {
        if (index >= 0 && index < TreeList.Items.Count && TreeList.Items[index] is TreeRow row) SelectRow(row);
    }

    private void SelectRow(TreeRow row)
    {
        TreeList.SelectedItem = row;
        TreeList.ScrollIntoView(row);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(FocusSelectedRow));
    }

    // --- treemap -----------------------------------------------------------------------------

    /// <summary>Above this width the map sits beside the list; below it, underneath.</summary>
    private const double SideBySideWidth = 1500;

    private void OnFoldersHostSizeChanged(object sender, SizeChangedEventArgs e) => UpdateMapPlacement();

    private void UpdateMapPlacement()
    {
        var star = new GridLength(1, GridUnitType.Star);
        var none = new GridLength(0);

        if (_viewModel is not { MapVisible: true })
        {
            MapPane.Visibility = Visibility.Collapsed;
            TreeColumn.Width = star;
            MapColumn.Width = none;
            TreeBand.Height = star;
            MapBand.Height = none;
            return;
        }

        MapPane.Visibility = Visibility.Visible;
        double width = FoldersHost.ActualWidth;
        if (width >= SideBySideWidth)
        {
            // The list keeps what its columns need; the map takes everything left over.
            TreeColumn.Width = new GridLength(Math.Clamp(width - 620, 900, 1460));
            MapColumn.Width = star;
            TreeBand.Height = star;
            MapBand.Height = none;
            Grid.SetColumn(MapPane, 1);
            Grid.SetRow(MapPane, 0);
            MapPane.Margin = new Thickness(8, 8, 14, 12);
        }
        else
        {
            TreeColumn.Width = star;
            MapColumn.Width = none;
            TreeBand.Height = new GridLength(3, GridUnitType.Star);
            MapBand.Height = new GridLength(2, GridUnitType.Star);
            Grid.SetColumn(MapPane, 0);
            Grid.SetRow(MapPane, 1);
            MapPane.Margin = new Thickness(14, 4, 14, 10);
        }
    }

    private void OnMapHover(MapHit? hover)
    {
        if (hover is not { } hit)
        {
            MapHoverText.Visibility = Visibility.Collapsed;
            MapTitleText.Visibility = Visibility.Visible;
            MapDetailText.Text = "Click a block to find it in the list, double-click to map it";
            return;
        }

        string path = hit.Node.FullPath;
        MapHoverText.Text = hit.Kind switch
        {
            MapBlockKind.Files => (hit.Count == 1 ? "1 file in " : $"{Fmt.Count(hit.Count)} files in ") + path,
            MapBlockKind.Rest => $"{Fmt.Count(hit.Count)} smaller items in {path}",
            _ => path,
        };
        MapDetailText.Text = $"{Treemap.FormatValue(hit.Value, _viewModel?.Metric ?? Metric.Size)}, {Fmt.Percent(hit.Share)} of this map";
        MapTitleText.Visibility = Visibility.Collapsed;
        MapHoverText.Visibility = Visibility.Visible;
    }

    /// <summary>Clicking a block finds that folder in the list.</summary>
    private void OnMapClicked(MapHit hit)
    {
        if (Tree?.Reveal(hit.Node) is not { } row) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => TreeList.ScrollIntoView(row)));
    }

    /// <summary>Double-clicking a block redraws the map for just that folder.</summary>
    private void OnMapActivated(MapHit hit) => _viewModel?.Selected?.MapFolder(hit.Node);

    private void OnMapUp(object sender, RoutedEventArgs e) => _viewModel?.Selected?.MapParent();

    private void OnMapSelected(object sender, RoutedEventArgs e)
    {
        if (Tree?.Selected is { } row) _viewModel?.Selected?.MapFolder(row.Node);
    }

    // --- the other lists ---------------------------------------------------------------------

    private void OnPathRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (sender is ListBoxItem { DataContext: IPathItem item }) Shell.ShowInExplorer(item.FullPath, item.IsFile);
    }

    private void OnPathListKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not ListBox { SelectedItem: IPathItem item }) return;
        if (e.Key == Key.Enter)
        {
            Shell.ShowInExplorer(item.FullPath, item.IsFile);
            e.Handled = true;
        }
        else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Shell.CopyText(item.FullPath);
            e.Handled = true;
        }
        else if (e.Key == Key.Delete)
        {
            _ = DeleteSelectionAsync();
            e.Handled = true;
        }
    }

    /// <summary>Right-clicking a row selects it first, so the menu acts on what was clicked.</summary>
    private void OnRowRightDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBoxItem item) return;
        if (!item.IsSelected)
        {
            // Clicking outside the current selection replaces it, as in File Explorer.
            (ItemsControl.ItemsControlFromItemContainer(item) as ListBox)?.UnselectAll();
            item.IsSelected = true;
        }
        item.Focus();
    }

    // --- context menu ------------------------------------------------------------------------

    private static IPathItem? MenuItemTarget(object sender)
    {
        var menu = sender as ContextMenu ?? (sender as MenuItem)?.Parent as ContextMenu;
        return (menu?.PlacementTarget as ListBox)?.SelectedItem as IPathItem;
    }

    private void OnMenuOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu) return;
        var target = MenuItemTarget(menu);
        foreach (var entry in menu.Items.OfType<MenuItem>())
        {
            entry.IsEnabled = entry.Tag switch
            {
                "FolderOnly" => target is { IsFile: false },
                "Delete" => target is { CanDelete: true } && _viewModel?.Selected?.CanDelete == true,
                _ => target != null,
            };
        }
    }

    private void OnMenuDelete(object sender, RoutedEventArgs e) => _ = DeleteSelectionAsync();

    private void OnMenuOpen(object sender, RoutedEventArgs e)
    {
        if (MenuItemTarget(sender) is { } item) Shell.ShowInExplorer(item.FullPath, item.IsFile);
    }

    private void OnMenuCopy(object sender, RoutedEventArgs e)
    {
        if (MenuItemTarget(sender) is { } item) Shell.CopyText(item.FullPath);
    }

    private void OnMenuProperties(object sender, RoutedEventArgs e)
    {
        if (MenuItemTarget(sender) is { } item) Shell.ShowProperties(item.FullPath);
    }

    private void OnMenuScanFolder(object sender, RoutedEventArgs e)
    {
        if (_viewModel == null || MenuItemTarget(sender) is not { IsFile: false } item) return;
        if (_viewModel.AddFolder(item.FullPath) != null) _viewModel.Tab = StorageTab.Folders;
    }

    // --- search --------------------------------------------------------------------------------

    private void OnViewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
    }

    private void OnSearchBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            _viewModel?.ClearQuery();
            TreeList.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Down && _viewModel?.ShowSearchResults == true && SearchList.Items.Count > 0)
        {
            // Arrow down steps from the box into the results.
            if (SearchList.SelectedIndex < 0) SearchList.SelectedIndex = 0;
            SearchList.UpdateLayout();
            (SearchList.ItemContainerGenerator.ContainerFromIndex(SearchList.SelectedIndex) as ListBoxItem)?.Focus();
            e.Handled = true;
        }
    }

    private void OnClearSearch(object sender, RoutedEventArgs e)
    {
        _viewModel?.ClearQuery();
        SearchBox.Focus();
    }

    private void OnSearchRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && sender is ListBoxItem { DataContext: SearchHit hit }) ShowInFolderList(hit);
    }

    private void OnSearchListKeyDown(object sender, KeyEventArgs e)
    {
        if (SearchList.SelectedItem is not SearchHit hit) return;
        switch (e.Key)
        {
            case Key.Enter:
                ShowInFolderList(hit);
                e.Handled = true;
                break;
            case Key.C when Keyboard.Modifiers == ModifierKeys.Control:
                Shell.CopyText(hit.FullPath);
                e.Handled = true;
                break;
            case Key.Delete:
                _ = DeleteSelectionAsync();
                e.Handled = true;
                break;
            case Key.Escape:
                _viewModel?.ClearQuery();
                TreeList.Focus();
                e.Handled = true;
                break;
        }
    }

    /// <summary>Leaves the search and opens the folder tree at a result.</summary>
    private void ShowInFolderList(SearchHit hit)
    {
        if (_viewModel == null) return;
        DirNode home = hit.Home;
        _viewModel.ClearQuery();
        if (Tree?.Reveal(home) is not { } row) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            TreeList.ScrollIntoView(row);
            FocusSelectedRow();
        }));
    }

    // --- selection bar and deleting ----------------------------------------------------------

    /// <summary>The rows selected on whichever tab is showing.</summary>
    private List<IPathItem> CurrentItems()
    {
        var items = new List<IPathItem>();
        switch (_viewModel?.Tab)
        {
            case StorageTab.Folders:
                if (_viewModel.ShowSearchResults) items.AddRange(SearchList.SelectedItems.OfType<IPathItem>());
                else if (TreeList.SelectedItem is IPathItem row) items.Add(row);
                break;
            case StorageTab.Largest:
                items.AddRange(LargestList.SelectedItems.OfType<IPathItem>());
                break;
            case StorageTab.Empty:
                items.AddRange(EmptyList.SelectedItems.OfType<IPathItem>());
                break;
        }
        return items;
    }

    private void OnListSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateSelectionBar();

    private void UpdateSelectionBar()
    {
        var items = CurrentItems();
        SelectionText.Text = items.Count switch
        {
            0 => "",
            1 => items[0].FullPath,
            _ => $"{Fmt.Count(items.Count)} items selected",
        };
        RevealButton.IsEnabled = items.Count == 1;
        DeleteButton.IsEnabled = _viewModel?.Selected?.CanDelete == true &&
                                 items.Count > 0 && items.All(item => item.CanDelete);
    }

    private void OnRevealClick(object sender, RoutedEventArgs e)
    {
        var items = CurrentItems();
        if (items.Count == 1) Shell.ShowInExplorer(items[0].FullPath, items[0].IsFile);
    }

    private void OnDeleteClick(object sender, RoutedEventArgs e) => _ = DeleteSelectionAsync();

    /// <summary>Checks the selection against the safety rules, asks, and only then deletes.</summary>
    private async Task DeleteSelectionAsync()
    {
        var target = _viewModel?.Selected;
        var window = Window.GetWindow(this);
        if (target is not { CanDelete: true } || window == null) return;

        var items = CurrentItems().Where(item => item.CanDelete).ToList();
        if (items.Count == 0) return;

        foreach (var item in items)
        {
            if (!item.IsFile && DeleteRules.WhyProtected(item.FullPath) is { } reason)
            {
                ConfirmDialog.Tell(window, "This folder can't be deleted from here", item.FullPath + "\n\n" + reason);
                return;
            }
        }

        bool permanent = target.DeletesPermanently;
        int folders = items.Count(item => !item.IsFile);
        int files = items.Count - folders;
        string what = items.Count == 1 ? (folders == 1 ? "this folder" : "this file")
            : files == 0 ? $"these {Fmt.Count(folders)} folders"
            : folders == 0 ? $"these {Fmt.Count(files)} files"
            : $"these {Fmt.Count(items.Count)} items";
        string heading = permanent ? $"Permanently delete {what}?" : $"Move {what} to the Recycle Bin?";

        long size = 0, fileCount = 0, subfolders = 0;
        foreach (var item in items)
        {
            if (item.TargetFolder is { } folder)
            {
                size += folder.Size;
                fileCount += folder.Files;
                subfolders += folder.Dirs;
            }
            else if (item.TargetFile is { } file)
            {
                size += file.Size;
                fileCount++;
            }
        }

        bool single = items.Count == 1;
        string contents;
        if (fileCount == 0)
        {
            contents = !single ? "None of them hold any files."
                : subfolders == 0 ? "It's empty."
                : subfolders == 1 ? "It holds no files, just 1 empty subfolder."
                : $"It holds no files, just {Fmt.Count(subfolders)} empty subfolders.";
        }
        else if (folders == 0)
        {
            contents = single ? $"{Fmt.Bytes(size)}." : $"{Fmt.Bytes(size)} in total.";
        }
        else
        {
            contents = $"{Fmt.Bytes(size)} in {(fileCount == 1 ? "1 file" : Fmt.Count(fileCount) + " files")}"
                       + (subfolders == 0 ? "." : subfolders == 1 ? " and 1 subfolder." : $" and {Fmt.Count(subfolders)} subfolders.");
        }
        string afterwards = permanent
            ? "Network locations have no Recycle Bin, so this can't be undone."
            : single ? "You can restore it from the Recycle Bin if you change your mind."
            : "You can restore them from the Recycle Bin if you change your mind.";

        string? caution = items.Any(item => DeleteRules.IsInSystemArea(item.FullPath))
            ? "This is inside a folder that Windows or your installed apps look after. Deleting things here can stop them working."
            : null;

        bool confirmed = ConfirmDialog.Ask(window, heading, items.Select(item => item.FullPath).ToList(),
            contents + " " + afterwards, caution, permanent ? "Delete permanently" : "Move to Recycle Bin",
            irreversible: permanent);
        if (!confirmed) return;

        await target.DeleteAsync(items, new WindowInteropHelper(window).Handle);
        UpdateSelectionBar();
    }

    // --- sidebar -----------------------------------------------------------------------------

    private void OnAddFolder(object sender, RoutedEventArgs e)
    {
        if (_viewModel == null) return;
        if (DriveLens.Core.Sample.SampleData.Enabled)
        {
            ConfirmDialog.Tell(Window.GetWindow(this), "Showing sample data",
                "DriveLens was started with --demo, so it only shows made-up drives. Start it normally to scan a real folder.");
            return;
        }
        var dialog = new OpenFolderDialog { Title = "Choose a folder to scan", Multiselect = false };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        if (_viewModel.AddFolder(dialog.FolderName) != null) _viewModel.Tab = StorageTab.Folders;
    }

    private void OnRemoveTarget(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ScanTarget target }) _viewModel?.Remove(target);
        e.Handled = true;
    }

    private static bool IsInsideButton(DependencyObject? source)
    {
        while (source != null)
        {
            if (source is Button) return true;
            if (source is ListBoxItem) return false;
            source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
        }
        return false;
    }
}
