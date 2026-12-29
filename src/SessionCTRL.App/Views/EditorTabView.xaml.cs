using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SessionCTRL.App.ViewModels;

namespace SessionCTRL.App.Views;

/// <summary>Hosts the Text editor workspace tab: toolbar, file tabs, status bar and the WebView2 editor page.</summary>
public partial class EditorTabView : UserControl
{
    private TextEditorViewModel? _vm;

    public EditorTabView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach(DataContext as TextEditorViewModel);
        IsVisibleChanged += (_, _) =>
        {
            if (_vm != null && IsVisible) _vm.CheckExternalChange();
        };
    }

    private void Attach(TextEditorViewModel? vm)
    {
        _vm = vm;
    }

    private void OnDocTabClose(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: EditorDocumentViewModel doc } && DataContext is TextEditorViewModel vm)
            vm.CloseFileCommand.Execute(doc);
    }

    /// <summary>Lets the mouse wheel scroll the horizontal file-tab strip instead of doing nothing.</summary>
    private void OnDocStripWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is ScrollViewer sv && e.Delta != 0)
        {
            sv.ScrollToHorizontalOffset(sv.HorizontalOffset - Math.Sign(e.Delta) * 60);
            e.Handled = true;
        }
    }
}
