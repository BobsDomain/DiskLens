using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DiskLens.App.Services;
using DiskLens.App.ViewModels;
using DiskLens.Core.Model;

namespace DiskLens.App;

public partial class MainWindow : Window
{
    public MainViewModel ViewModel { get; }

    public MainWindow()
    {
        InitializeComponent();
        ViewModel = new MainViewModel(new WpfUiServices(this));
        DataContext = ViewModel;
        Chart.NodeActivated += (_, node) => ViewModel.NavigateTo(node.IsDirectory ? node : node.Parent!);
        Chart.NodeClicked += (_, node) => ViewModel.NavigateTo(node);
        var v = typeof(MainWindow).Assembly.GetName().Version;
        if (v != null) Title += $"  {v.Major}.{v.Minor}.{v.Build}";
        if (ViewModel.IsElevated) Title += "  (Administrator)";
    }

    // ------------------------------------------------------------------ path box

    private void PathBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ViewModel.StartScan(PathBox.Text);
            e.Handled = true;
        }
    }

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && sender is TextBox tb)
        {
            tb.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            ViewModel.SearchCommand.Execute(null);
            e.Handled = true;
        }
    }

    // ------------------------------------------------------------------ tree

    private void TreeItem_Selected(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is TreeViewItem item)
        {
            item.BringIntoView();
            e.Handled = true;
        }
    }

    private void Tree_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        // select the item under the mouse so the context menu acts on it
        var item = FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject);
        if (item != null)
        {
            item.IsSelected = true;
            item.Focus();
        }
    }

    private void Tree_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete && Tree.SelectedItem is NodeViewModel n)
        {
            ViewModel.DeleteItemCommand.Execute(n);
            e.Handled = true;
        }
    }

    // ------------------------------------------------------------------ grids

    private void Grid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not DataGrid grid) return;
        // ignore double-clicks on headers / scrollbars
        if (FindAncestor<DataGridRow>(e.OriginalSource as DependencyObject) == null) return;
        var node = NodeFrom(grid.SelectedItem);
        if (node == null) return;
        if (node.IsDirectory) ViewModel.NavigateTo(node);
        else ViewModel.OpenItemCommand.Execute(node);
    }

    private void Grid_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not DataGrid grid) return;
        var node = NodeFrom(grid.SelectedItem);
        if (node == null) return;
        if (e.Key == Key.Delete) { ViewModel.DeleteItemCommand.Execute(node); e.Handled = true; }
        else if (e.Key == Key.Enter)
        {
            if (node.IsDirectory) ViewModel.NavigateTo(node); else ViewModel.OpenItemCommand.Execute(node);
            e.Handled = true;
        }
    }

    // ------------------------------------------------------------------ context menu

    private object? MenuTarget(object sender)
    {
        if (sender is not MenuItem mi) return null;
        var menu = FindLogicalMenu(mi);
        var target = menu?.PlacementTarget;
        return target switch
        {
            DataGrid dg => dg.SelectedItem,
            TreeView tv => tv.SelectedItem,
            FrameworkElement fe => fe.DataContext,
            _ => null,
        };
    }

    private static ContextMenu? FindLogicalMenu(MenuItem mi)
    {
        DependencyObject? d = mi;
        while (d != null && d is not System.Windows.Controls.ContextMenu) d = LogicalTreeHelper.GetParent(d) ?? (d is Visual ? VisualTreeHelper.GetParent(d) : null);
        return d as System.Windows.Controls.ContextMenu;
    }

    private void Menu_Open(object sender, RoutedEventArgs e) => ViewModel.OpenItemCommand.Execute(MenuTarget(sender));
    private void Menu_Explore(object sender, RoutedEventArgs e) => ViewModel.ExploreItemCommand.Execute(MenuTarget(sender));
    private void Menu_CopyPath(object sender, RoutedEventArgs e) => ViewModel.CopyPathCommand.Execute(MenuTarget(sender));
    private void Menu_Properties(object sender, RoutedEventArgs e) => ViewModel.PropertiesCommand.Execute(MenuTarget(sender));
    private void Menu_ScanHere(object sender, RoutedEventArgs e) => ViewModel.ScanFolderCommand.Execute(MenuTarget(sender));
    private void Menu_Delete(object sender, RoutedEventArgs e) => ViewModel.DeleteItemCommand.Execute(MenuTarget(sender));
    private void Menu_Navigate(object sender, RoutedEventArgs e)
    {
        var target = MenuTarget(sender);
        if (target is ChangeRow cr && ViewModel.Result != null)
        {
            var n = cr.Path == "(root)" ? ViewModel.Result.Root : ViewModel.Result.Root.FindRelative(cr.Path);
            if (n != null) ViewModel.NavigateTo(n.IsDirectory ? n : n.Parent!);
            return;
        }
        ViewModel.NavigateCommand.Execute(target);
    }

    // ------------------------------------------------------------------ helpers

    private static FsNode? NodeFrom(object? item) => item switch
    {
        FileRow r => r.Node,
        DuplicateRow d => d.Node,
        NodeViewModel n => n.Node,
        _ => null,
    };

    private static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d != null)
        {
            if (d is T t) return t;
            d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }
}
