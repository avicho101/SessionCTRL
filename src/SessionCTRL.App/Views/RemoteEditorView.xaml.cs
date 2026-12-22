using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.Highlighting;
using SessionCTRL.App.Services;
using SessionCTRL.App.ViewModels;

namespace SessionCTRL.App.Views;

/// <summary>Hosts the AvalonEdit surface of a <see cref="RemoteEditorViewModel"/>.</summary>
public partial class RemoteEditorView : UserControl
{
    private RemoteEditorViewModel? _vm;
    private bool _syncing;

    public RemoteEditorView()
    {
        InitializeComponent();
        ConfigureEditor();
        Editor.TextChanged += OnEditorTextChanged;
        DataContextChanged += (_, _) => Attach(DataContext as RemoteEditorViewModel);
    }

    private void ConfigureEditor()
    {
        Editor.Options.ConvertTabsToSpaces = false;
        Editor.Options.IndentationSize = 4;
        Editor.Options.HighlightCurrentLine = true;
        Editor.Options.EnableHyperlinks = false;
        Editor.Options.EnableEmailHyperlinks = false;
        Editor.Options.ShowEndOfLine = false;
        Editor.Options.ShowSpaces = false;
        Editor.Options.ShowTabs = false;
        ApplyEditorTheme();
    }

    /// <summary>Uses the same light-blue "mist" code surface as the PowerShell script editor so highlighting stays readable in both themes.</summary>
    private void ApplyEditorTheme()
    {
        Editor.Background = new SolidColorBrush(Color.FromRgb(0xDD, 0xE9, 0xF4));
        Editor.Foreground = new SolidColorBrush(Color.FromRgb(0x16, 0x20, 0x2B));
        Editor.LineNumbersForeground = new SolidColorBrush(Color.FromRgb(0x6C, 0x80, 0x97));
        Editor.TextArea.SelectionBrush = new SolidColorBrush(Color.FromArgb(0x90, 0x5B, 0x9B, 0xD5));
        Editor.TextArea.SelectionForeground = null;
        Editor.TextArea.TextView.CurrentLineBackground = new SolidColorBrush(Color.FromRgb(0xCF, 0xE0, 0xF0));
        Editor.TextArea.TextView.CurrentLineBorder = new Pen(new SolidColorBrush(Color.FromRgb(0xB7, 0xCF, 0xE4)), 1);
    }

    private void Attach(RemoteEditorViewModel? vm)
    {
        if (_vm != null) _vm.PropertyChanged -= OnVmChanged;
        _vm = vm;
        if (_vm != null)
        {
            _vm.PropertyChanged += OnVmChanged;
            if (_vm.IsLoaded) ApplyLoaded();
        }
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_vm == null) return;
        if (e.PropertyName == nameof(RemoteEditorViewModel.IsLoaded) && _vm.IsLoaded) ApplyLoaded();
    }

    private void ApplyLoaded()
    {
        if (_vm == null) return;
        _syncing = true;
        try
        {
            if (Editor.Text != _vm.Text) Editor.Text = _vm.Text;
            var (definition, _) = EditorSyntax.ForFile(_vm.FileName, _vm.Text.Length > 400 ? _vm.Text[..400] : _vm.Text);
            Editor.SyntaxHighlighting = definition;
            Editor.CaretOffset = 0;
            Editor.ScrollToHome();
        }
        finally { _syncing = false; }
        Editor.Focus();
    }

    private void OnEditorTextChanged(object? sender, EventArgs e)
    {
        if (_syncing || _vm == null || !_vm.IsLoaded) return;
        _vm.Text = Editor.Text;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_vm == null) return;
        if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (_vm.CanSave) _vm.SaveCommand.Execute(null);
            e.Handled = true;
        }
    }
}
