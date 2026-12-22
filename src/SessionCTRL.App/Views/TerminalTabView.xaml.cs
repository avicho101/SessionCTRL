using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SessionCTRL.App.ViewModels;
using SessionCTRL.Core.Connections;

namespace SessionCTRL.App.Views;

/// <summary>Renders a terminal tab's pane tree (nested splits) with one WebView2 terminal per pane.</summary>
public partial class TerminalTabView : UserControl
{
    private TerminalTabViewModel? _vm;
    private readonly Dictionary<TerminalPaneViewModel, Border> _frames = new();

    public TerminalTabView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (_vm != null) _vm.PropertyChanged -= OnVmChanged;
            _vm = DataContext as TerminalTabViewModel;
            if (_vm != null) _vm.PropertyChanged += OnVmChanged;
            Rebuild();
        };
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TerminalTabViewModel.Root)) Rebuild();
        else if (e.PropertyName == nameof(TerminalTabViewModel.ActivePane)) UpdateActive();
        else if (e.PropertyName == nameof(TabViewModel.IsSelected) && _vm?.IsSelected == true)
            Dispatcher.BeginInvoke(() => _vm?.ActivePane.Surface?.FocusTerminal(), System.Windows.Threading.DispatcherPriority.Input);
    }

    private void Rebuild()
    {
        _frames.Clear();
        PaneHost.Content = _vm == null ? null : Build(_vm.Root);
        UpdateActive();
    }

    private UIElement Build(PaneNode node)
    {
        switch (node)
        {
            case PaneLeaf leaf:
            {
                var terminal = new TerminalControl { DataContext = leaf.Pane };
                var frame = new Border { BorderThickness = new Thickness(_vm!.Panes.Count() > 1 ? 1 : 0), Child = terminal, Tag = leaf.Pane };
                frame.PreviewMouseDown += (_, _) => { if (_vm != null) _vm.ActivePane = leaf.Pane; };
                _frames[leaf.Pane] = frame;
                return frame;
            }
            case PaneSplit split:
            {
                var g = new Grid();
                var splitter = new GridSplitter { ResizeBehavior = GridResizeBehavior.PreviousAndNext, Focusable = false };
                if (split.Vertical)
                {
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 120 });
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 120 });
                    splitter.Width = 5;
                    splitter.HorizontalAlignment = HorizontalAlignment.Stretch;
                    Grid.SetColumn(splitter, 1);
                    var a = Build(split.First); var b = Build(split.Second);
                    Grid.SetColumn((FrameworkElement)a, 0); Grid.SetColumn((FrameworkElement)b, 2);
                    g.Children.Add(a); g.Children.Add(splitter); g.Children.Add(b);
                }
                else
                {
                    g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 80 });
                    g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 80 });
                    splitter.Height = 5;
                    splitter.VerticalAlignment = VerticalAlignment.Stretch;
                    splitter.HorizontalAlignment = HorizontalAlignment.Stretch;
                    Grid.SetRow(splitter, 1);
                    var a = Build(split.First); var b = Build(split.Second);
                    Grid.SetRow((FrameworkElement)a, 0); Grid.SetRow((FrameworkElement)b, 2);
                    g.Children.Add(a); g.Children.Add(splitter); g.Children.Add(b);
                }
                return g;
            }
            default:
                return new Grid();
        }
    }

    private void UpdateActive()
    {
        if (_vm == null) return;
        var multi = _frames.Count > 1;
        foreach (var (pane, frame) in _frames)
        {
            frame.BorderThickness = new Thickness(multi ? 1 : 0);
            frame.BorderBrush = multi && pane == _vm.ActivePane ? (Brush)FindResource("Brush.Accent") : (Brush)FindResource("Brush.Border");
        }
        if (_vm.IsSelected) _vm.ActivePane.Surface?.FocusTerminal();
    }

    private void OnFullScreenMenu(object sender, ContextMenuEventArgs e)
    {
        if (_vm != null) DisplayMenus.Fill(sender, e, m => _vm.FullScreenCommand.Execute(m), () => _vm.FullScreenAllDisplaysCommand.Execute(null));
    }

    // ---------------------------------------------------------------- drag & drop upload

    private bool CanDropFiles(DragEventArgs e) => _vm?.Connection.Status.State == ConnectionState.Connected && e.Data.GetDataPresent(DataFormats.FileDrop);

    private void OnFileDragOver(object sender, DragEventArgs e)
    {
        var ok = CanDropFiles(e);
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        if (_vm != null && ok) _vm.IsFileDragOver = true;
        e.Handled = true;
    }

    private void OnFileDragLeave(object sender, DragEventArgs e)
    {
        if (_vm != null) _vm.IsFileDragOver = false;
    }

    private void OnFileDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (_vm == null) return;
        _vm.IsFileDragOver = false;
        if (_vm.Connection.Status.State != ConnectionState.Connected) return;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files) _vm.ActivePane.UploadDroppedFiles(files);
    }
}
