using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SessionCTRL.App.Controls;
using SessionCTRL.App.Services;
using SessionCTRL.App.ViewModels;
using SessionCTRL.Core.Models;
using SessionCTRL.Infrastructure.Transfers;

namespace SessionCTRL.App.Views;

public partial class MainWindow : Window
{
    private const string ExplorerDragFormat = "SessionCTRL.ExplorerNodes";
    private const string TabDragFormat = "SessionCTRL.Tab";
    private const string DetachedTabDragFormat = "SessionCTRL.DetachedTab";

    private readonly MainViewModel _vm;
    private readonly Dictionary<TabViewModel, DetachedWindow> _detached = new();
    private bool _syncingExplorerSelection;
    private ToastWindow? _toasts;
    private LockWindow? _lockWindow;
    private bool _closingConfirmed;
    private bool _closeInProgress;
    private bool _exitRequested;
    private bool _tabDroppedInStrip;
    private Point _dragStart;
    private object? _dragCandidate;
    private readonly DispatcherTimer _treeAutoScrollTimer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
    private ScrollViewer? _treeScroll;
    private double _treeScrollStep;
    private Adorner? _treeInsertionAdorner;
    private TreeViewItem? _treeInsertionItem;
    private bool _treeInsertionAfter;
    private bool _pendingMaximize;
    private Rect _boundsBeforeFullScreen;
    private WindowState _stateBeforeFullScreen;

    public MainWindow(MainViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
        _treeAutoScrollTimer.Tick += (_, _) => TickTreeAutoScroll();

        vm.FocusQuickConnectRequested += (_, _) => FocusQuickConnect();
        vm.FocusSearchRequested += (_, _) => Dispatcher.BeginInvoke(() => { ExplorerSearch.Focus(); ExplorerSearch.SelectAll(); }, DispatcherPriority.Input);
        vm.PaletteRequested += (_, _) => ShowPalette();
        vm.FullScreenRequested += (_, on) => ApplyFullScreen(on);
        vm.DetachRequested += (_, r) => { var m = _pendingFullScreen; _pendingFullScreen = null; OpenDetached(r, m); };
        vm.CaptureDetachedWindow = tab => _detached.TryGetValue(tab, out var w) ? w.CapturePlacement() : null;
        vm.SessionFullScreenRequested += (_, r) => OnSessionFullScreen(r);
        vm.ActiveDetachedTab = () => _detached.Values.FirstOrDefault(w => w.IsActive)?.Tab;
        vm.RestartRequested += (_, _) => Restart();
        vm.ExitRequested += (_, _) => { _exitRequested = true; Close(); };
        vm.RestoreRequested += (_, _) => { if (Dispatcher.CheckAccess()) RestoreWindowFromTrayOrActivate(); else Dispatcher.BeginInvoke(RestoreWindowFromTrayOrActivate); };
        vm.ActivateTabRequested += (_, tab) => Dispatcher.BeginInvoke(() => ActivateTabWindow(tab));
        vm.PropertyChanged += OnVmPropertyChanged;
        vm.DetachedTabs.CollectionChanged += (_, _) => CloseOrphanedDetachedWindows();
        vm.Hub.Lock.LockChanged += (_, locked) => Dispatcher.BeginInvoke(() => ApplyLock(locked));
        vm.Hub.Tray.RestoreRequested += (_, _) => Dispatcher.BeginInvoke(RestoreFromTray);
        vm.Hub.Tray.ExitRequested += (_, _) => Dispatcher.BeginInvoke(() => { RestoreFromTray(); _exitRequested = true; Close(); });
        vm.Hub.Settings.Changed += (_, _) => Dispatcher.BeginInvoke(SyncTrayVisibility);
        vm.Templates.CollectionChanged += (_, _) => BuildTemplatesMenu();

        ApplyUiModeLayout();
        BuildTemplatesMenu();

        SourceInitialized += (_, _) => { EnableRoundedCorners(); HookWindowMessages(); };
        vm.Hub.Theme.ThemeChanged += (_, _) => Dispatcher.BeginInvoke(ApplySidePalette);
        ApplySidePalette();
        Loaded += (_, _) =>
        {
            if (_pendingMaximize) { _pendingMaximize = false; WindowState = WindowState.Maximized; }
            _toasts = new ToastWindow(this, vm.Notify);
            if (vm.Hub.Lock.IsLocked) ApplyLock(true);
            SyncTrayVisibility();
        };
        StateChanged += OnWindowStateChanged;
    }

    // =================================================================== layout

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.ExplorerVisible): ApplyExplorerLayout(); break;
            case nameof(MainViewModel.BottomPanelOpen): ApplyBottomLayout(); break;
            case nameof(MainViewModel.IsSimpleUi): ApplyUiModeLayout(); break;
            case nameof(MainViewModel.QuickConnectHint):
            case nameof(MainViewModel.QuickConnectError):
            case nameof(MainViewModel.QuickSuggestionsOpen): UpdateQuickHint(); break;
            case nameof(MainViewModel.QuickConnectText): QuickSuggestionList.SelectedIndex = -1; UpdateQuickHint(); break;
            case nameof(MainViewModel.SelectedTab): OnSelectedTabChanged(); break;
        }
    }

    private void ApplyUiModeLayout()
    {
        ApplyExplorerLayout();
        ApplyBottomLayout();
        if (!_vm.IsFullScreen)
            StatusBar.Visibility = _vm.IsSimpleUi ? Visibility.Collapsed : Visibility.Visible;
        Title = _vm.IsSimpleUi ? "SessionCTRL - Simple UI" : "SessionCTRL";
    }

    private void ApplyExplorerLayout()
    {
        var show = _vm.ExplorerVisible && !_vm.IsFullScreen && !_vm.IsSimpleUi;
        ExplorerColumn.Width = show ? new GridLength(Math.Clamp(_vm.ExplorerWidth, 200, 700)) : new GridLength(0);
        ExplorerPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        ExplorerSplitter.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyBottomLayout()
    {
        var open = _vm.BottomPanelOpen && !_vm.IsFullScreen && !_vm.IsSimpleUi;
        BottomRow.Height = open ? new GridLength(Math.Clamp(_vm.BottomPanelHeight, 120, 800)) : new GridLength(0);
    }

    private void OnExplorerSplitterDragged(object sender, DragCompletedEventArgs e)
    {
        _vm.ExplorerWidth = ExplorerColumn.ActualWidth;
        if (_vm.ExplorerWidth < 120) { _vm.ExplorerWidth = 290; _vm.ExplorerVisible = false; }
        _vm.SaveWorkspace();
    }

    private void OnBottomSplitterDragged(object sender, DragCompletedEventArgs e)
    {
        _vm.BottomPanelHeight = BottomRow.ActualHeight;
        _vm.SaveWorkspace();
    }

    private void OnBottomTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, sender) || sender is not TabControl tc) return;
        if (tc.SelectedIndex == 2) _vm.Activity.Reload();
        else if (tc.SelectedIndex == 1) _vm.Tunnels.Refresh();
    }

    /// <summary>Applies the saved window placement after <see cref="MainViewModel.RestoreWorkspace"/> loaded the workspace.</summary>
    public void ApplySavedBounds() => ApplyBounds(_vm.Workspace);

    private void ApplyBounds(WorkspaceState w)
    {
        WindowStartupLocation = WindowStartupLocation.Manual;
        var width = double.IsFinite(w.WindowWidth) && w.WindowWidth > 0 ? Math.Max(MinWidth, w.WindowWidth) : Width;
        var height = double.IsFinite(w.WindowHeight) && w.WindowHeight > 0 ? Math.Max(MinHeight, w.WindowHeight) : Height;
        var monitors = Monitors.All();

        // Find the work area (screen minus taskbar) of the saved monitor; restored windows are clamped into it
        // so the status bar and bottom panel can never end up under the taskbar or off-screen.
        Rect work = default;
        if (monitors.Count > 0 && double.IsFinite(w.WindowLeft) && double.IsFinite(w.WindowTop))
        {
            var saved = new Rect(w.WindowLeft, w.WindowTop, width, height);
            MonitorInfo? best = null;
            var bestArea = 0.0;
            foreach (var m in monitors)
            {
                var dip = ToDip(m.Bounds, m.Scale);
                var hit = Rect.Intersect(saved, dip);
                var area = hit.IsEmpty ? 0 : hit.Width * hit.Height;
                if (area > bestArea) { bestArea = area; best = m; }
            }
            if (best != null)
                work = ToDip(best.WorkArea.Width > 0 ? best.WorkArea : best.Bounds, best.Scale);
        }
        if (work.IsEmpty) work = SystemParameters.WorkArea;

        width = Math.Min(width, work.Width);
        height = Math.Min(height, work.Height);
        Width = width;
        Height = height;

        if (double.IsFinite(w.WindowLeft) && double.IsFinite(w.WindowTop))
        {
            Left = Math.Clamp(w.WindowLeft, work.Left, Math.Max(work.Left, work.Right - width));
            Top = Math.Clamp(w.WindowTop, work.Top, Math.Max(work.Top, work.Bottom - height));
        }
        else
        {
            Left = work.Left + Math.Max(0, (work.Width - width) / 2);
            Top = work.Top + Math.Max(0, (work.Height - height) / 2);
        }
        _pendingMaximize = w.WindowMaximized;
        if (_pendingMaximize && IsLoaded) { _pendingMaximize = false; WindowState = WindowState.Maximized; }
    }

    private static Rect ToDip(Int32Rect rect, double scale)
        => new(rect.X / scale, rect.Y / scale, rect.Width / scale, rect.Height / scale);

    private void CaptureBounds()
    {
        var w = _vm.Workspace;
        var b = _vm.IsFullScreen ? _boundsBeforeFullScreen : WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (b.IsEmpty || !double.IsFinite(b.Width)) return;
        w.WindowLeft = b.Left;
        w.WindowTop = b.Top;
        w.WindowWidth = b.Width;
        w.WindowHeight = b.Height;
        w.WindowMaximized = _vm.IsFullScreen ? _stateBeforeFullScreen == WindowState.Maximized : WindowState == WindowState.Maximized;
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        // The window fills the work area exactly when maximized (WM_GETMINMAXINFO), so no border inset is needed.
        RootBorder.BorderThickness = WindowState == WindowState.Maximized || _vm.IsFullScreen ? new Thickness(0) : new Thickness(1);
        RootBorder.BorderBrush = WindowState == WindowState.Maximized ? Brushes.Transparent : (Brush)FindResource("Brush.BorderStrong");
        MaxIcon.Data = (Geometry)FindResource(WindowState == WindowState.Maximized ? "Icon.Restore" : "Icon.Maximize");
        if (WindowState == WindowState.Maximized) Dispatcher.BeginInvoke(FitMaximizedToWorkArea, DispatcherPriority.Loaded);
        if (WindowState == WindowState.Minimized && _vm.Hub.Settings.Current.MinimizeToTray) HideToTray();
    }

    private ResourceDictionary? _sidePalette;

    /// <summary>Mixed color schemes give the title bar, explorer and status bar their own palette.</summary>
    private void ApplySidePalette()
    {
        var side = _vm.Hub.Theme.SidePalette;
        if (ReferenceEquals(side, _sidePalette)) return;
        foreach (var element in new FrameworkElement[] { TitleBar, ExplorerPanel, StatusBar })
        {
            if (_sidePalette != null) element.Resources.MergedDictionaries.Remove(_sidePalette);
            if (side != null) element.Resources.MergedDictionaries.Add(side);
        }
        _sidePalette = side;
    }

    private void EnableRoundedCorners()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int pref = 2; // DWMWCP_ROUND (Windows 11; ignored elsewhere)
            DwmSetWindowAttribute(hwnd, 33, ref pref, sizeof(int));
        }
        catch { /* not supported on Windows 10 */ }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    // =================================================================== maximize bounds

    private const int WM_GETMINMAXINFO = 0x0024;
    private const int WM_SETTINGCHANGE = 0x001A;
    private const int WM_DISPLAYCHANGE = 0x007E;

    private void HookWindowMessages()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
    }

    /// <summary>Keeps a maximized window exactly on its display's work area (above the taskbar).</summary>
    private void FitMaximizedToWorkArea()
    {
        if (WindowState != WindowState.Maximized || _vm.IsFullScreen) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || Monitors.WorkAreaOf(hwnd) is not { } area) return;
        var work = area.Work;
        var current = Monitors.BoundsOf(this);
        if (current.X == work.X && current.Y == work.Y && current.Width == work.Width && current.Height == work.Height) return;
        Monitors.Place(this, work);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_GETMINMAXINFO && Monitors.WorkAreaOf(hwnd) is { } area)
        {
            // WindowChrome maximises a borderless window to the whole monitor, which hides the status bar under
            // the taskbar. Maximise to exactly the display's work area instead (no overhang or fixed border
            // compensation), so the status bar and bottom panel stay visible on every display and DPI.
            var mon = area.Monitor;
            var work = area.Work;
            var info = Marshal.PtrToStructure<MINMAXINFO>(lParam);
            info.ptMaxPosition.X = work.X - mon.X;
            info.ptMaxPosition.Y = work.Y - mon.Y;
            info.ptMaxSize.X = work.Width;
            info.ptMaxSize.Y = work.Height;
            Marshal.StructureToPtr(info, lParam, false);
        }
        else if ((msg == WM_SETTINGCHANGE || msg == WM_DISPLAYCHANGE) && WindowState == WindowState.Maximized && !_vm.IsFullScreen)
        {
            // Taskbar size/position or display layout changed while maximized: refit after the message settles.
            Dispatcher.BeginInvoke(FitMaximizedToWorkArea, DispatcherPriority.Background);
        }
        return IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved, ptMaxSize, ptMaxPosition, ptMinTrackSize, ptMaxTrackSize;
    }

    // =================================================================== caption buttons

    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaximize(object sender, RoutedEventArgs e)
    {
        if (_vm.IsFullScreen) { _vm.SetFullScreen(false); return; }
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }
    private void OnCloseButton(object sender, RoutedEventArgs e) => Close();

    private void OnTitleDragHandleMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (e.ClickCount == 2)
        {
            if (_vm.IsFullScreen) _vm.SetFullScreen(false);
            else WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            e.Handled = true;
            return;
        }
        if (e.ButtonState != MouseButtonState.Pressed) return;
        try
        {
            if (WindowState == WindowState.Maximized)
            {
                // Dragging a maximized window restores it under the pointer, like the native title bar.
                var mouse = e.GetPosition(this);
                var ratio = ActualWidth > 0 ? Math.Clamp(mouse.X / ActualWidth, 0, 1) : 0.5;
                var screen = PointToScreen(mouse);
                var dpi = VisualTreeHelper.GetDpi(this);
                WindowState = WindowState.Normal;
                Left = screen.X / dpi.DpiScaleX - ActualWidth * ratio;
                Top = screen.Y / dpi.DpiScaleY - Math.Min(mouse.Y, 24);
            }
            DragMove();
        }
        catch (InvalidOperationException) { }
        e.Handled = true;
    }
    private void OnExit(object sender, RoutedEventArgs e) => _vm.RequestExit();

    // =================================================================== full screen

    private void ApplyFullScreen(bool on)
    {
        if (on)
        {
            _stateBeforeFullScreen = WindowState;
            _boundsBeforeFullScreen = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            TitleBar.Visibility = Visibility.Collapsed;
            StatusBar.Visibility = Visibility.Collapsed;
            var monitor = Monitors.Of(this);
            WindowState = WindowState.Normal;
            if (monitor != null) Monitors.Cover(this, monitor); // physical pixels: exact on any scaling and monitor
            RootBorder.BorderThickness = new Thickness(0);
            _vm.Notify.Info("Full screen", "Press F11 to leave full screen.");
        }
        else
        {
            TitleBar.Visibility = Visibility.Visible;
            StatusBar.Visibility = _vm.IsSimpleUi ? Visibility.Collapsed : Visibility.Visible;
            if (!_boundsBeforeFullScreen.IsEmpty)
            {
                Left = _boundsBeforeFullScreen.Left; Top = _boundsBeforeFullScreen.Top;
                Width = _boundsBeforeFullScreen.Width; Height = _boundsBeforeFullScreen.Height;
            }
            WindowState = _stateBeforeFullScreen;
            OnWindowStateChanged(null, EventArgs.Empty);
        }
        ApplyExplorerLayout();
        ApplyBottomLayout();
    }

    [DllImport("user32.dll")] private static extern bool EnableWindow(IntPtr hwnd, bool enable);

    // =================================================================== keyboard

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;

        if (key == Key.Escape && _vm.IsFullScreen && Keyboard.FocusedElement is not TextBox) { /* Esc belongs to the remote session; F11 leaves full screen */ }

        var gesture = GestureText.Format(Keyboard.Modifiers, key);
        if (gesture == null) return;

        // Let text boxes keep their editing keys, and keep plain keys (no Ctrl/Alt/F-key) for typing.
        var focused = Keyboard.FocusedElement;
        if (focused is TextBox or PasswordBox or ComboBox)
        {
            if (GestureText.TextEditingGestures.Contains(gesture) || !GestureText.IsGlobal(gesture)) return;
        }
        // Lists and trees use Ctrl+arrows / Home / End etc. themselves; only steal true global gestures.
        if (!GestureText.IsGlobal(gesture)) return;

        if (_vm.Hub.Commands.TryExecute(gesture)) e.Handled = true;
    }

    // =================================================================== quick connect

    private void FocusQuickConnect()
    {
        if (_vm.IsFullScreen) _vm.SetFullScreen(false);
        Dispatcher.BeginInvoke(() => { QuickConnectBox.Focus(); QuickConnectBox.SelectAll(); }, DispatcherPriority.Input);
    }

    private void OnFocusQuickConnect(object sender, RoutedEventArgs e) => FocusQuickConnect();

    private void OnQuickConnectKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (QuickSuggestionList.SelectedItem is QuickConnectSuggestion suggestion)
            {
                AcceptQuickSuggestion(suggestion);
            }
            else if (Keyboard.Modifiers == ModifierKeys.Shift) _vm.QuickConnectAndSaveCommand.Execute(null);
            else _vm.QuickConnectCommand.Execute(null);
            e.Handled = true;
            UpdateQuickHint();
        }
        else if (e.Key == Key.Down)
        {
            MoveQuickSuggestion(1);
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            MoveQuickSuggestion(-1);
            e.Handled = true;
        }
        else if (e.Key == Key.Tab && QuickSuggestionList.SelectedItem is QuickConnectSuggestion suggestion)
        {
            // Tab completes the highlighted suggestion into the box instead of connecting right away.
            _vm.QuickConnectText = suggestion.Session?.Name ?? suggestion.Text;
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _vm.QuickConnectText = "";
            _vm.CloseQuickSuggestions();
            QuickConnectPopup.IsOpen = false;
            QuickSuggestionList.SelectedIndex = -1;
            _vm.SelectedTab?.Focus();
            e.Handled = true;
        }
    }

    private void MoveQuickSuggestion(int delta)
    {
        if (!_vm.QuickSuggestionsOpen || _vm.QuickSuggestions.Count == 0) return;
        var count = _vm.QuickSuggestions.Count;
        var index = QuickSuggestionList.SelectedIndex;
        var next = index < 0 ? (delta > 0 ? 0 : -1) : Math.Clamp(index + delta, -1, count - 1);
        QuickSuggestionList.SelectedIndex = next;
        if (next >= 0) QuickSuggestionList.ScrollIntoView(_vm.QuickSuggestions[next]);
        QuickConnectPopup.IsOpen = true;
    }

    private void AcceptQuickSuggestion(QuickConnectSuggestion suggestion)
    {
        QuickSuggestionList.SelectedIndex = -1;
        QuickConnectPopup.IsOpen = false;
        _vm.AcceptQuickSuggestion(suggestion);
        UpdateQuickHint();
    }

    private void OnQuickSuggestionMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext is not QuickConnectSuggestion suggestion) return;
        AcceptQuickSuggestion(suggestion);
        e.Handled = true;
    }

    private void OnQuickConnectGotFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        _vm.OpenQuickSuggestions();
        UpdateQuickHint();
    }

    private void OnQuickConnectLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        QuickConnectPopup.IsOpen = false;
        QuickSuggestionList.SelectedIndex = -1;
    }

    private void UpdateQuickHint()
    {
        // The popup is a separate HWND, so it can float over terminal and RDP surfaces.
        var hasSuggestions = _vm.QuickSuggestionsOpen && _vm.QuickSuggestions.Count > 0;
        QuickConnectPopup.IsOpen = QuickConnectBox.IsKeyboardFocusWithin && (hasSuggestions || _vm.QuickConnectHint != null || _vm.QuickConnectError != null);
        if (!QuickConnectPopup.IsOpen) QuickSuggestionList.SelectedIndex = -1;
    }

    // =================================================================== new menu

    private void OnNewMenu(object sender, RoutedEventArgs e)
    {
        NewMenu.PlacementTarget = NewButton;
        NewMenu.Placement = PlacementMode.Bottom;
        NewMenu.IsOpen = true;
    }

    private void OnToolsMenu(object sender, RoutedEventArgs e)
    {
        ToolsMenu.PlacementTarget = ToolsButton;
        ToolsMenu.Placement = PlacementMode.Bottom;
        ToolsMenu.IsOpen = true;
    }

    private void BuildTemplatesMenu()
    {
        TemplatesMenu.Items.Clear();
        if (_vm.Templates.Count == 0)
        {
            TemplatesMenu.Items.Add(new MenuItem { Header = "No templates yet. Use “Save as template” on a session.", IsEnabled = false });
            return;
        }
        foreach (var t in _vm.Templates)
        {
            var item = new MenuItem { Header = t.Name };
            Ui.SetIcon(item, MenuIcon("Icon.Template"));
            var template = t;
            var use = new MenuItem { Header = "New session from this template" };
            Ui.SetIcon(use, MenuIcon("Icon.Plus"));
            use.Click += (_, _) => _vm.NewSession(null, template);
            var edit = new MenuItem { Header = "Edit template…" };
            Ui.SetIcon(edit, MenuIcon("Icon.Edit"));
            edit.Click += (_, _) => _vm.EditSession(template.Id);
            var del = new MenuItem { Header = "Delete template…" };
            Ui.SetIcon(del, MenuIcon("Icon.Trash"));
            del.Click += (_, _) => _vm.DeleteTemplate(template);
            item.Items.Add(use);
            item.Items.Add(edit);
            item.Items.Add(del);
            TemplatesMenu.Items.Add(item);
        }
    }

    private static Geometry? MenuIcon(string key) => Application.Current?.TryFindResource(key) as Geometry;

    private void OnNewSessionDefault(object sender, RoutedEventArgs e) => _vm.NewSession(null);
    private void OnNewSsh(object sender, RoutedEventArgs e) => _vm.NewSession(ConnectionProtocol.Ssh);
    private void OnNewRdp(object sender, RoutedEventArgs e) => _vm.NewSession(ConnectionProtocol.Rdp);
    private void OnNewSftp(object sender, RoutedEventArgs e) => _vm.NewSession(ConnectionProtocol.Sftp);
    private void OnNewFolder(object sender, RoutedEventArgs e) => RunCommand("folder.new");
    private void OnImport(object sender, RoutedEventArgs e) => _vm.ImportCommand.Execute(null);
    private void OnImportPutty(object sender, RoutedEventArgs e) => _vm.ImportPuttyCommand.Execute(null);
    private void OnImportMobaXterm(object sender, RoutedEventArgs e) => _vm.ImportMobaXtermCommand.Execute(null);
    private void OnExport(object sender, RoutedEventArgs e) => _vm.ExportCommand.Execute(null);
    private void OnExportAll(object sender, RoutedEventArgs e) => RunCommand("session.exportall");
    private void OnOpenSnippets(object sender, RoutedEventArgs e) => _vm.OpenSnippetsTabCommand.Execute(null);
    private void OnOpenPowerShell(object sender, RoutedEventArgs e) => _vm.OpenPowerShellTabCommand.Execute(null);
    private void OnOpenShortcuts(object sender, RoutedEventArgs e) => _vm.OpenShortcutsTabCommand.Execute(null);
    private void OnOpenBrowser(object sender, RoutedEventArgs e) => _vm.OpenBrowserTab();
    private void OnOpenTextEditor(object sender, RoutedEventArgs e) => _vm.OpenTextEditor();
    private void OnNewTextFile(object sender, RoutedEventArgs e) => _vm.NewTextFile();
    private void OnOpenServices(object sender, RoutedEventArgs e) => _vm.OpenServicesTabCommand.Execute(null);
    private void OnOpenAdUserStatus(object sender, RoutedEventArgs e) => _vm.OpenAdUserStatus();
    private void OnOpenPing(object sender, RoutedEventArgs e) => _vm.OpenPingTabCommand.Execute(null);
    private void OnOpenNetworkTools(object sender, RoutedEventArgs e) => _vm.OpenNetworkToolsTabCommand.Execute(null);
    private void OnOpenUsbBootable(object sender, RoutedEventArgs e) => _vm.OpenUsbBootable();
    private void OnOpenFolderSync(object sender, RoutedEventArgs e) => _vm.OpenFolderSyncToolCommand.Execute(null);
    private void OnOpenStart(object sender, RoutedEventArgs e) => RunCommand("open.start");
    private void OnSwitchToSimpleUi(object sender, RoutedEventArgs e) => _vm.SwitchToSimpleUi();
    private void OnOpenTftp(object sender, RoutedEventArgs e) => RunCommand("open.tftp");
    private void OnOpenSmbCopy(object sender, RoutedEventArgs e) => RunCommand("open.smbcopy");
    private void OnOpenLogs(object sender, RoutedEventArgs e) => RunCommand("open.logs");
    private void OnOpenArchiveManager(object sender, RoutedEventArgs e) => RunCommand("open.archive");
    private void OnOpenVault(object sender, RoutedEventArgs e) => _vm.OpenVaultTabCommand.Execute(null);

    private void RunCommand(string id)
    {
        var c = _vm.Hub.Commands.Find(id);
        if (c != null && c.CanExecute()) c.Execute();
    }

    // =================================================================== explorer

    private ExplorerViewModel Explorer => _vm.Explorer;

    private void OnTreeSelectionChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is not ExplorerNode n || _syncingExplorerSelection) return;
        Explorer.SelectedNode = n;
        // Only the clicked row expands its details: clear selections in the quick lists.
        _syncingExplorerSelection = true;
        try
        {
            if (FavoritesList.SelectedItem != null) FavoritesList.SelectedItem = null;
            if (RecentList.SelectedItem != null) RecentList.SelectedItem = null;
            if (ResultsList.SelectedItem != null) ResultsList.SelectedItem = null;
        }
        finally { _syncingExplorerSelection = false; }
        ResetQuickListHeight(FavoritesList);
        ResetQuickListHeight(RecentList);
        if (n is SessionNode)
        {
            // The clicked row expands its details below; keep the whole expanded row visible in the tree.
            Dispatcher.BeginInvoke(() =>
            {
                foreach (var item in FindVisualChildren<TreeViewItem>(Tree))
                {
                    if (item.IsSelected) { item.BringIntoView(); break; }
                }
            }, DispatcherPriority.Background);
        }
    }

    private void OnQuickListSelection(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingExplorerSelection || sender is not ListBox list) return;
        if (list.SelectedItem is not SessionNode n)
        {
            ResetQuickListHeight(list);
            return;
        }
        Explorer.SelectedNode = n;
        _syncingExplorerSelection = true;
        try
        {
            ClearTreeSelection();
            if (!ReferenceEquals(list, FavoritesList) && FavoritesList.SelectedItem != null) FavoritesList.SelectedItem = null;
            if (!ReferenceEquals(list, RecentList) && RecentList.SelectedItem != null) RecentList.SelectedItem = null;
            if (ResultsList.SelectedItem != null) ResultsList.SelectedItem = null;
        }
        finally { _syncingExplorerSelection = false; }
        if (!ReferenceEquals(list, FavoritesList)) ResetQuickListHeight(FavoritesList);
        if (!ReferenceEquals(list, RecentList)) ResetQuickListHeight(RecentList);
        // The selected quick row expands with larger type; give the list enough room for its full details
        // and keep the whole expanded row visible.
        Dispatcher.BeginInvoke(() =>
        {
            FitQuickListHeight(list, n);
            list.ScrollIntoView(n);
        }, DispatcherPriority.Background);
    }

    private void OnResultsListSelection(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingExplorerSelection || ResultsList.SelectedItem is not SessionNode) return;
        _syncingExplorerSelection = true;
        try
        {
            ClearTreeSelection();
            if (FavoritesList.SelectedItem != null) FavoritesList.SelectedItem = null;
            if (RecentList.SelectedItem != null) RecentList.SelectedItem = null;
        }
        finally { _syncingExplorerSelection = false; }
        ResetQuickListHeight(FavoritesList);
        ResetQuickListHeight(RecentList);
    }

    private void ResetQuickListHeight(ListBox list)
        => list.SetResourceReference(FrameworkElement.MaxHeightProperty, "ExplorerQuickMaxHeight");

    private void FitQuickListHeight(ListBox list, SessionNode node)
    {
        if (list.ItemContainerGenerator.ContainerFromItem(node) is not FrameworkElement container) return;
        list.UpdateLayout();
        var normal = Convert.ToDouble(FindResource("ExplorerQuickMaxHeight"));
        list.MaxHeight = Math.Max(normal, Math.Ceiling(container.ActualHeight + 28));
        list.UpdateLayout();
    }

    private void ClearTreeSelection()
    {
        foreach (var item in FindVisualChildren<TreeViewItem>(Tree))
        {
            if (item.IsSelected) item.IsSelected = false;
        }
    }

    private static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d != null && d is not T) d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as T;
    }

    private static ExplorerNode? NodeFromEvent(object? source) => (FindAncestor<TreeViewItem>(source as DependencyObject)?.DataContext) as ExplorerNode
                                                                ?? (FindAncestor<ListBoxItem>(source as DependencyObject)?.DataContext) as ExplorerNode;

    private SessionNode? CurrentSessionNode(object? source = null)
    {
        if (source is FrameworkElement { DataContext: SessionNode s }) return s;
        return Explorer.IsFiltering ? Explorer.SelectedResult : Explorer.SelectedNode as SessionNode;
    }

    private void OnExplorerDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (NodeFromEvent(e.OriginalSource) is SessionNode s && _vm.Hub.Store.GetSession(s.Session.Id) is { } session)
        {
            _vm.ActivateSession(session);
            e.Handled = true;
        }
    }

    private void OnExplorerKey(object sender, KeyEventArgs e)
    {
        var node = sender is ListBox lb ? lb.SelectedItem as ExplorerNode : Explorer.SelectedNode;
        if (node is SessionNode && sender is ListBox) Explorer.SelectedNode = node;
        switch (e.Key)
        {
            case Key.Enter when node is SessionNode s && Keyboard.Modifiers == ModifierKeys.None:
                if (Explorer.SelectedSessions.Count > 1) _vm.ConnectSelected();
                else if (_vm.Hub.Store.GetSession(s.Session.Id) is { } session) _vm.ActivateSession(session);
                e.Handled = true;
                break;
            case Key.Enter when node is FolderNode f:
                f.IsExpanded = !f.IsExpanded;
                e.Handled = true;
                break;
            case Key.F2 when node != null:
                _vm.Hub.Fire(_vm.RenameSelectedAsync);
                e.Handled = true;
                break;
            case Key.Delete when node != null:
                RunCommand("session.delete");
                e.Handled = true;
                break;
            case Key.Space when node is SessionNode sn && Keyboard.Modifiers == ModifierKeys.Control:
                sn.IsMultiSelected = !sn.IsMultiSelected;
                e.Handled = true;
                break;
            case Key.Escape:
                Explorer.ClearMultiSelection();
                break;
        }
    }

    private void OnClearExplorerFilters(object sender, RoutedEventArgs e)
    {
        Explorer.ClearFilters();
        ExplorerSearch.Focus();
    }

    private void OnExplorerSearchKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (Explorer.SearchText.Length > 0) Explorer.SearchText = "";
            else _vm.SelectedTab?.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Down)
        {
            if (Explorer.IsFiltering && ResultsList.Items.Count > 0)
            {
                ResultsList.SelectedIndex = Math.Max(0, ResultsList.SelectedIndex);
                (ResultsList.ItemContainerGenerator.ContainerFromIndex(ResultsList.SelectedIndex) as ListBoxItem)?.Focus();
            }
            else Tree.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && Explorer.IsFiltering)
        {
            var first = Explorer.SelectedResult ?? Explorer.Results.FirstOrDefault();
            if (first != null && _vm.Hub.Store.GetSession(first.Session.Id) is { } s) _vm.ActivateSession(s);
            e.Handled = true;
        }
    }

    private void OnTreeMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(Tree);
        var node = NodeFromEvent(e.OriginalSource);
        _dragCandidate = node;
        if (node is SessionNode s && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            // Ctrl+click toggles multi-selection (for bulk edit, connect, move and delete).
            if (Explorer.SelectedNode is SessionNode current && current != s && !Explorer.SelectedSessions.Skip(1).Any()) current.IsMultiSelected = true;
            s.IsMultiSelected = !s.IsMultiSelected;
            e.Handled = true;
        }
        else if (node != null && !Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && node is SessionNode { IsMultiSelected: false })
        {
            Explorer.ClearMultiSelection();
        }
    }

    protected override void OnPreviewMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseRightButtonDown(e);
        // Select the tree item under the pointer so its context menu acts on it.
        if (FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject) is { } item && FindAncestor<TreeView>(item) == Tree)
        {
            item.IsSelected = true;
            item.Focus();
        }
    }

    private void OnTreeMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragCandidate is not ExplorerNode node) return;
        var pos = e.GetPosition(Tree);
        if (Math.Abs(pos.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(pos.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _dragCandidate = null;
        object payload = node is SessionNode sn
            ? (sn.IsMultiSelected ? Explorer.SelectedSessions.Select(s => s.Id).ToArray() : new[] { sn.Session.Id })
            : (object)((FolderNode)node).Folder.Id;
        var data = new DataObject(ExplorerDragFormat, payload);
        try
        {
            DragDrop.DoDragDrop(Tree, data, DragDropEffects.Move);
        }
        finally
        {
            StopTreeAutoScroll();
            ClearTreeInsertionAdorner();
        }
    }

    private void OnTreeDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(ExplorerDragFormat))
        {
            e.Effects = DragDropEffects.None;
            StopTreeAutoScroll();
            ClearTreeInsertionAdorner();
            e.Handled = true;
            return;
        }
        e.Effects = DragDropEffects.Move;
        UpdateTreeAutoScroll(e);
        UpdateTreeInsertionAdorner(e);
        e.Handled = true;
    }

    private void OnTreeDragLeave(object sender, DragEventArgs e)
    {
        // DragLeave also bubbles from child rows while the pointer is still inside the explorer; only
        // stop auto-scrolling and hide the insertion line once the pointer really left the tree area.
        var pos = e.GetPosition(TreeArea);
        if (pos.X < -2 || pos.Y < -2 || pos.X > TreeArea.ActualWidth + 2 || pos.Y > TreeArea.ActualHeight + 2)
        {
            StopTreeAutoScroll();
            ClearTreeInsertionAdorner();
        }
    }

    private void UpdateTreeAutoScroll(DragEventArgs e)
    {
        _treeScroll ??= FindVisualChild<ScrollViewer>(Tree);
        var sv = _treeScroll;
        if (sv == null || sv.ScrollableHeight <= 0.5)
        {
            StopTreeAutoScroll();
            return;
        }
        var step = ExplorerDragAutoScroll.Step(e.GetPosition(Tree).Y, Tree.ActualHeight, sv.VerticalOffset, sv.ScrollableHeight);
        _treeScrollStep = step;
        if (Math.Abs(step) > 0.01)
        {
            if (!_treeAutoScrollTimer.IsEnabled) _treeAutoScrollTimer.Start();
        }
        else StopTreeAutoScroll();
    }

    private void TickTreeAutoScroll()
    {
        var sv = _treeScroll;
        if (sv == null || _treeScrollStep == 0)
        {
            StopTreeAutoScroll();
            return;
        }
        var target = Math.Clamp(sv.VerticalOffset + _treeScrollStep, 0, sv.ScrollableHeight);
        if (Math.Abs(target - sv.VerticalOffset) < 0.01)
        {
            StopTreeAutoScroll();
            return;
        }
        sv.ScrollToVerticalOffset(target);
    }

    private void StopTreeAutoScroll()
    {
        _treeScrollStep = 0;
        if (_treeAutoScrollTimer.IsEnabled) _treeAutoScrollTimer.Stop();
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) return match;
            if (FindVisualChild<T>(child) is { } nested) return nested;
        }
        return null;
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var nested in FindVisualChildren<T>(child)) yield return nested;
        }
    }

    /// <summary>Shows an accent insertion line above or below the session row under the pointer while dragging.</summary>
    private void UpdateTreeInsertionAdorner(DragEventArgs e)
    {
        var item = FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject);
        if (e.Data.GetData(ExplorerDragFormat) is not Guid[]
            || item == null || !ReferenceEquals(FindAncestor<TreeView>(item), Tree)
            || item.DataContext is not SessionNode)
        {
            ClearTreeInsertionAdorner();
            return;
        }
        var after = e.GetPosition(item).Y > item.ActualHeight / 2;
        if (ReferenceEquals(_treeInsertionItem, item) && _treeInsertionAfter == after && _treeInsertionAdorner != null) return;
        ClearTreeInsertionAdorner();
        var layer = AdornerLayer.GetAdornerLayer(item);
        if (layer == null) return;
        var adorner = new TreeInsertionAdorner(item, after);
        layer.Add(adorner);
        _treeInsertionAdorner = adorner;
        _treeInsertionItem = item;
        _treeInsertionAfter = after;
    }

    private void ClearTreeInsertionAdorner()
    {
        if (_treeInsertionAdorner != null)
        {
            try { AdornerLayer.GetAdornerLayer(_treeInsertionAdorner.AdornedElement)?.Remove(_treeInsertionAdorner); } catch (Exception) { }
        }
        _treeInsertionAdorner = null;
        _treeInsertionItem = null;
    }

    private sealed class TreeInsertionAdorner : Adorner
    {
        private readonly bool _after;

        public TreeInsertionAdorner(UIElement adornedElement, bool after) : base(adornedElement)
        {
            _after = after;
            IsHitTestVisible = false;
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (AdornedElement is not FrameworkElement element) return;
            var width = element.ActualWidth;
            var height = element.ActualHeight;
            if (width < 16 || height < 4) return;
            var brush = (TryFindResource("Brush.Accent") as Brush) ?? Brushes.DodgerBlue;
            var pen = new Pen(brush, 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            var y = _after ? height - 1.5 : 1.5;
            dc.DrawLine(pen, new Point(10, y), new Point(Math.Max(12, width - 8), y));
            dc.DrawEllipse(brush, null, new Point(8, y), 3, 3);
            dc.DrawEllipse(brush, null, new Point(Math.Max(8, width - 6), y), 3, 3);
        }
    }

    private void OnTreeDrop(object sender, DragEventArgs e)
    {
        StopTreeAutoScroll();
        ClearTreeInsertionAdorner();
        if (!e.Data.GetDataPresent(ExplorerDragFormat)) return;
        var payload = e.Data.GetData(ExplorerDragFormat);
        var target = NodeFromEvent(e.OriginalSource);
        var item = FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject);
        var anchorSessionId = target is SessionNode sn ? sn.Session.Id : (Guid?)null;
        var after = item != null && anchorSessionId != null && e.GetPosition(item).Y > item.ActualHeight / 2;
        Guid? folderId = target switch { FolderNode f => f.Folder.Id, SessionNode s => s.Session.FolderId, _ => null };
        DropExplorerPayload(payload, folderId, anchorSessionId, after);
        e.Handled = true;
    }

    private void OnTreeDropRoot(object sender, DragEventArgs e)
    {
        StopTreeAutoScroll();
        ClearTreeInsertionAdorner();
        if (e.Handled || !e.Data.GetDataPresent(ExplorerDragFormat)) return;
        DropExplorerPayload(e.Data.GetData(ExplorerDragFormat), null, null, false);
        e.Handled = true;
    }

    private void DropExplorerPayload(object? payload, Guid? folderId, Guid? anchorSessionId = null, bool afterAnchor = false)
    {
        try
        {
            switch (payload)
            {
                case Guid[] sessions: _vm.DropSessions(sessions, folderId, anchorSessionId, afterAnchor); break;
                case Guid folder when folder != folderId: _vm.MoveFolder(folder, folderId); break;
            }
        }
        catch (InvalidOperationException ex)
        {
            _vm.Notify.Warning("Can't move there", ex.Message);
        }
    }

    // ----- explorer context menus

    private ExplorerNode? MenuNode(object sender) => (sender as FrameworkElement)?.DataContext as ExplorerNode;

    private void SelectForMenu(object sender)
    {
        if (MenuNode(sender) is { } n && Explorer.SelectedNode != n) Explorer.SelectedNode = n;
    }

    private Session? MenuSession(object sender) => MenuNode(sender) is SessionNode s ? _vm.Hub.Store.GetSession(s.Session.Id) : null;

    private void OnMenuConnect(object sender, RoutedEventArgs e)
    {
        SelectForMenu(sender);
        if (Explorer.SelectedSessions.Count > 1) _vm.ConnectSelected();
        else if (MenuSession(sender) is { } s) _vm.Connect(s);
    }
    private void OnMenuWakePc(object sender, RoutedEventArgs e)
    {
        SelectForMenu(sender);
        if (MenuSession(sender) is { } s) _vm.WakeAndConnect(s);
    }
    private void OnMenuOpenTerminal(object sender, RoutedEventArgs e)
    {
        if (MenuSession(sender) is not { } s) return;
        if (s.Protocol == ConnectionProtocol.Rdp) { _vm.Connect(s); return; }
        _vm.Connect(s, forceTerminal: true);
    }
    private void OnMenuOpenFiles(object sender, RoutedEventArgs e) { if (MenuSession(sender) is { } s) _vm.OpenFiles(s); }

    private void OnMenuRemotePowerShell(object sender, RoutedEventArgs e)
    {
        if (MenuSession(sender) is not { } s) return;
        var elevated = string.Equals((sender as FrameworkElement)?.Tag as string, "elevated", StringComparison.OrdinalIgnoreCase);
        _vm.OpenRemotePowerShell(s, elevated);
    }

    private void OnMenuServices(object sender, RoutedEventArgs e)
    {
        if (MenuSession(sender) is { } s) _vm.OpenServices(s);
    }

    private void OnMenuPing(object sender, RoutedEventArgs e)
    {
        if (MenuSession(sender) is { } s) _vm.OpenPing(s.Host);
    }
    private void OnMenuEdit(object sender, RoutedEventArgs e) { SelectForMenu(sender); _vm.EditSelected(); }
    private void OnMenuRename(object sender, RoutedEventArgs e) { SelectForMenu(sender); _vm.Hub.Fire(_vm.RenameSelectedAsync); }
    private void OnMenuDuplicate(object sender, RoutedEventArgs e) { SelectForMenu(sender); RunCommand("session.duplicate"); }
    private void OnMenuFavorite(object sender, RoutedEventArgs e) { if (MenuSession(sender) is { } s) _vm.ToggleFavorite(s); }
    private void OnMenuSaveTemplate(object sender, RoutedEventArgs e) { if (MenuSession(sender) is { } s) _vm.SaveAsTemplate(s); }
    private void OnMenuDelete(object sender, RoutedEventArgs e) { SelectForMenu(sender); RunCommand("session.delete"); }
    private void OnMenuExportRdp(object sender, RoutedEventArgs e) { if (MenuSession(sender) is { } s) _vm.Hub.Fire(() => _vm.ExportRdpAsync(s), "Export failed"); }

    private void OnMenuBulkEdit(object sender, RoutedEventArgs e)
    {
        SelectForMenu(sender);
        if (Explorer.SelectedSessions.Count < 2) { _vm.Notify.Info("Select several sessions first", "Ctrl+click sessions in the explorer, then choose Bulk edit."); return; }
        RunCommand("session.bulkedit");
    }

    private void OnMenuExportSsh(object sender, RoutedEventArgs e)
    {
        SelectForMenu(sender);
        var list = Explorer.SelectedSessions.Where(s => s.Protocol != ConnectionProtocol.Rdp).ToList();
        if (list.Count == 0) { _vm.Notify.Info("Nothing to export", "OpenSSH config export covers SSH and SFTP sessions."); return; }
        _vm.Hub.Fire(() => _vm.ExportOpenSshAsync(list), "Export failed");
    }

    private void OnMenuCopyAddress(object sender, RoutedEventArgs e)
    {
        if (MenuSession(sender) is not { } s) return;
        var user = _vm.Hub.Settings.Resolve(s).Username;
        var text = (user != null && s.Protocol != ConnectionProtocol.Rdp ? user + "@" : "") + (s.Port is { } p ? $"{s.Host}:{p}" : s.Host);
        try { Clipboard.SetText(text); _vm.Notify.Success("Copied", text); } catch { /* clipboard busy */ }
    }

    private void OnMenuNewSessionHere(object sender, RoutedEventArgs e) { SelectForMenu(sender); _vm.NewSession(null); }
    private void OnMenuNewSubfolder(object sender, RoutedEventArgs e) { SelectForMenu(sender); RunCommand("folder.new"); }

    private void OnMenuConnectAll(object sender, RoutedEventArgs e)
    {
        if (MenuNode(sender) is not FolderNode f) return;
        var ids = new HashSet<Guid>(_vm.Hub.Store.GetDescendantFolderIds(f.Folder.Id));
        var sessions = _vm.Hub.Store.Sessions.Where(s => s.FolderId is { } id && ids.Contains(id)).ToList();
        if (sessions.Count == 0) { _vm.Notify.Info("This folder has no sessions"); return; }
        _vm.Hub.Fire(async () =>
        {
            if (sessions.Count > 3 && !await _vm.Hub.Dialogs.ConfirmAsync($"Connect to {sessions.Count} sessions?", "Each session opens in its own tab.", "Connect")) return;
            foreach (var s in sessions.Take(25)) _vm.Connect(s);
            if (sessions.Count > 25) _vm.Notify.Info("Opened the first 25 sessions");
        });
    }

    // =================================================================== tab strip

    private void OnSelectedTabChanged()
    {
        if (_vm.SelectedTab is not { } tab) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (TabList.ItemContainerGenerator.ContainerFromItem(tab) is FrameworkElement c) c.BringIntoView();
            if (!QuickConnectBox.IsKeyboardFocusWithin && !ExplorerSearch.IsKeyboardFocusWithin) tab.Focus();
        }, DispatcherPriority.Background);
    }

    private static TabViewModel? TabOf(object sender) => (sender as FrameworkElement)?.DataContext as TabViewModel;

    private void OnTabClose(object sender, RoutedEventArgs e)
    {
        if (TabOf(sender) is { } t) _vm.CloseTabCommand.Execute(t);
        e.Handled = true;
    }

    private void OnTabQuickReconnect(object sender, RoutedEventArgs e)
    {
        if (TabOf(sender) is { } t) _vm.ReconnectTab(t);
        e.Handled = true;
    }

    private void OnTabMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle && TabOf(sender) is { } t) { _vm.CloseTabCommand.Execute(t); e.Handled = true; }
    }

    private void OnTabMenuClose(object sender, RoutedEventArgs e) { if (TabOf(sender) is { } t) _vm.CloseTabCommand.Execute(t); }
    private void OnTabMenuCloseOthers(object sender, RoutedEventArgs e) { if (TabOf(sender) is { } t) _vm.CloseOtherTabsCommand.Execute(t); }
    private void OnTabMenuReopenClosed(object sender, RoutedEventArgs e) => _vm.ReopenClosedTab();
    private void OnTabReopenClosed(object sender, RoutedEventArgs e) => _vm.ReopenClosedTab();
    private void OnTabMenuPin(object sender, RoutedEventArgs e) { if (TabOf(sender) is { } t) _vm.TogglePinTab(t); }
    private void OnTabMenuDuplicate(object sender, RoutedEventArgs e)
    {
        if (TabOf(sender) is var t && (t is BrowserTabViewModel || t is { Session: not null, IsConnectionTab: true })) _vm.Duplicate(t!);
        else _vm.Notify.Info("This tab can't be duplicated", "Connection and browser tabs can be duplicated.");
    }
    private void OnTabMenuDetach(object sender, RoutedEventArgs e)
    {
        if (TabOf(sender) is { CanDetach: true } t) _vm.MoveToNewWindow(t);
        else _vm.Notify.Info("This tab can't be detached", "Session, browser and connection tabs can move into their own window; tool tabs stay in the main window.");
    }

    private void OnTabMenuFullScreen(object sender, RoutedEventArgs e)
    {
        if (TabOf(sender) is { CanSessionFullScreen: true } t) _vm.ShowSessionFullScreen(t, null);
    }

    /// <summary>Fills the "Full screen on" submenu with the current displays when the tab menu opens.</summary>
    private void OnTabMenuOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu || (menu.PlacementTarget as FrameworkElement)?.DataContext is not TabViewModel tab) return;
        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            var tag = item.Tag as string;
            if (tag is "detach" or "fullscreen") item.IsEnabled = tag == "detach" ? tab.CanDetach : tab.CanSessionFullScreen;
            if (tag == "reopen") item.IsEnabled = _vm.CanReopenClosedTab;
            if (tag == "pin") item.Header = tab.IsPinned ? "Unpin tab" : "Pin tab";
            if (tag != "displays") continue;
            item.Items.Clear();
            var monitors = Monitors.All();
            item.Visibility = tab.CanSessionFullScreen && monitors.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            foreach (var m in monitors)
            {
                var monitor = m;
                var sub = new MenuItem { Header = m.Label, InputGestureText = m.Description };
                sub.Click += (_, _) => _vm.ShowSessionFullScreen(tab, monitor);
                item.Items.Add(sub);
            }
            if (monitors.Count > 1 && FullScreenArea.AllDisplays() is { } all)
            {
                item.Items.Add(new Separator());
                var sub = new MenuItem { Header = "All displays (extended)", InputGestureText = all.Description };
                sub.Click += (_, _) => _vm.ShowSessionFullScreenAllDisplays(tab);
                item.Items.Add(sub);
            }
        }
    }
    private void OnTabMenuEdit(object sender, RoutedEventArgs e)
    {
        if (TabOf(sender)?.Session is { } s) _vm.EditSession(s.Id);
        else _vm.Notify.Info("This tab has no saved session");
    }

    private void OnTabListMenu(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = PlacementMode.Bottom };
        var order = new[] { TabCategory.Rdp, TabCategory.SshScp, TabCategory.Web, TabCategory.Tools };
        foreach (var category in order)
        {
            var tabs = _vm.Tabs.Where(t => t.Category == category).ToList();
            if (tabs.Count == 0) continue;
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem
            {
                Header = $"{tabs[0].CategoryLabel} ({tabs.Count})",
                IsEnabled = false,
                FontWeight = FontWeights.SemiBold,
            });
            foreach (var t in tabs)
            {
                var tab = t;
                var item = new MenuItem { Header = t.Title, IsChecked = t == _vm.SelectedTab };
                Ui.SetIcon(item, MenuIcon(t.IconKey));
                item.Click += (_, _) => _vm.SelectedTab = tab;
                menu.Items.Add(item);
            }
        }
        if (menu.Items.Count > 0) menu.Items.Add(new Separator());
        var lastClosed = _vm.LastClosedTabTitle;
        var reopen = new MenuItem
        {
            Header = string.IsNullOrWhiteSpace(lastClosed) ? "Reopen closed tab" : $"Reopen closed tab ({lastClosed})",
            IsEnabled = _vm.CanReopenClosedTab,
            InputGestureText = "Ctrl+Shift+T",
        };
        Ui.SetIcon(reopen, MenuIcon("Icon.Refresh"));
        reopen.Click += (_, _) => _vm.ReopenClosedTab();
        menu.Items.Add(reopen);
        menu.IsOpen = true;
    }

    private void OnTabStripWheel(object sender, MouseWheelEventArgs e)
    {
        TabScroller.ScrollToHorizontalOffset(TabScroller.HorizontalOffset - e.Delta / 2.0);
        e.Handled = true;
    }

    private void OnTabMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(TabList);
        _dragCandidate = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext as TabViewModel;
        if (FindAncestor<ButtonBase>(e.OriginalSource as DependencyObject) != null) _dragCandidate = null;
    }

    private void OnTabMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragCandidate is not TabViewModel tab) return;
        var pos = e.GetPosition(TabList);
        if (Math.Abs(pos.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance * 2 &&
            Math.Abs(pos.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance * 2) return;
        _dragCandidate = null;
        _tabDroppedInStrip = false;
        DragDrop.DoDragDrop(TabList, new DataObject(TabDragFormat, tab), DragDropEffects.Move);
        // Let go outside the tab strip: a session or browser tab tears off into its own window at the pointer.
        if (_tabDroppedInStrip || !tab.CanDetach || !_vm.Tabs.Contains(tab)) return;
        var cursor = System.Windows.Forms.Cursor.Position;
        var stripTopLeft = TabStrip.PointToScreen(new Point(0, 0));
        var stripBottomRight = TabStrip.PointToScreen(new Point(TabStrip.ActualWidth, TabStrip.ActualHeight));
        var inside = cursor.X >= stripTopLeft.X - 24 && cursor.X <= stripBottomRight.X + 24 &&
                     cursor.Y >= stripTopLeft.Y - 24 && cursor.Y <= stripBottomRight.Y + 24;
        if (!inside) TearOffTab(tab, cursor);
    }

    /// <summary>Detaches a tab that was dragged out of the strip, placing the new window where the pointer was released.</summary>
    private void TearOffTab(TabViewModel tab, System.Drawing.Point cursorPixels)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var left = cursorPixels.X / dpi.DpiScaleX - 140;
        var top = cursorPixels.Y / dpi.DpiScaleY - 18;
        _vm.MoveToNewWindow(tab, placement: new DetachedWindowState { Left = left, Top = top, Width = 1000, Height = 660 });
    }

    private void OnTabDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(TabDragFormat) || e.Data.GetDataPresent(DetachedTabDragFormat))
        {
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
        }
    }

    private void OnTabDrop(object sender, DragEventArgs e)
    {
        // A detached window's tab dragged back onto the strip reattaches at the drop position.
        if (e.Data.GetData(DetachedTabDragFormat) is TabViewModel detached && _vm.DetachedTabs.Contains(detached))
        {
            var targetDetached = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext as TabViewModel;
            var at = targetDetached != null && _vm.Tabs.Contains(targetDetached) ? _vm.Tabs.IndexOf(targetDetached) : _vm.Tabs.Count;
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
            _vm.DockBack(detached, at);
            return;
        }
        if (e.Data.GetData(TabDragFormat) is not TabViewModel tab) return;
        _tabDroppedInStrip = true;
        var target = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext as TabViewModel;
        var from = _vm.Tabs.IndexOf(tab);
        var to = target == null ? _vm.Tabs.Count - 1 : _vm.Tabs.IndexOf(target);
        if (from >= 0 && to >= 0 && from != to) _vm.MoveTab(tab, to);
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
    }

    /// <summary>Accepts a detached tab dragged anywhere over the main window (outside the tab strip it docks at the end).</summary>
    private void OnWindowDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DetachedTabDragFormat)) return;
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
    }

    private void OnWindowDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DetachedTabDragFormat) is not TabViewModel detached || !_vm.DetachedTabs.Contains(detached)) return;
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
        _vm.DockBack(detached, _vm.Tabs.Count);
    }

    // =================================================================== bottom panel rows

    private static T? Ctx<T>(object sender) where T : class => (sender as FrameworkElement)?.DataContext as T;

    private void OnTransferPause(object sender, RoutedEventArgs e) => _vm.Transfers.PauseCommand.Execute(Ctx<TransferJob>(sender));
    private void OnTransferResume(object sender, RoutedEventArgs e) => _vm.Transfers.ResumeCommand.Execute(Ctx<TransferJob>(sender));
    private void OnTransferRetry(object sender, RoutedEventArgs e) => _vm.Transfers.RetryCommand.Execute(Ctx<TransferJob>(sender));
    private void OnTransferCancel(object sender, RoutedEventArgs e) => _vm.Transfers.CancelCommand.Execute(Ctx<TransferJob>(sender));
    private void OnTransferReveal(object sender, RoutedEventArgs e) => _vm.Transfers.RevealLocalCommand.Execute(Ctx<TransferJob>(sender));
    private void OnTransferCopyError(object sender, RoutedEventArgs e) => _vm.Transfers.CopyErrorCommand.Execute(Ctx<TransferJob>(sender));

    private void OnTunnelStart(object sender, RoutedEventArgs e) => _vm.Tunnels.StartCommand.Execute(Ctx<TunnelRow>(sender));
    private void OnTunnelStop(object sender, RoutedEventArgs e) => _vm.Tunnels.StopCommand.Execute(Ctx<TunnelRow>(sender));
    private void OnTunnelCopy(object sender, RoutedEventArgs e) => _vm.Tunnels.CopyAddressCommand.Execute(Ctx<TunnelRow>(sender));
    private void OnTunnelRemove(object sender, RoutedEventArgs e) => _vm.Tunnels.RemoveCommand.Execute(Ctx<TunnelRow>(sender));

    private void OnActivityCopy(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Parent: ContextMenu { PlacementTarget: ListView lv } } && lv.SelectedItem is ActivityRow row)
            _vm.Activity.CopyRowCommand.Execute(row);
    }

    // =================================================================== palette, detach, lock, tray

    private void ShowPalette()
    {
        if (_vm.IsLocked) return;
        var palette = new CommandPaletteWindow(this, _vm);
        palette.Show();
    }

    private DetachedWindow OpenDetached(DetachRequest request, FullScreenArea? fullScreenOn = null)
    {
        var tab = request.Tab;
        if (_detached.TryGetValue(tab, out var existing)) return existing;
        var w = new DetachedWindow(_vm, tab, request.ReturnIndex);
        _detached[tab] = w;
        w.Closed += (_, _) => _detached.Remove(tab);
        if (fullScreenOn != null) w.EnterFullScreen(fullScreenOn);
        else if (request.Placement != null) ApplySavedDetachedPlacement(w, request.Placement);
        else PlaceNearMainWindow(w);
        w.Show();
        BringToFront(w);
        return w;
    }

    /// <summary>Restores a detached window's saved position and size, keeping it reachable on the current displays.</summary>
    private static void ApplySavedDetachedPlacement(Window w, DetachedWindowState p)
    {
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        var vl = SystemParameters.VirtualScreenLeft;
        var vt = SystemParameters.VirtualScreenTop;
        var vw = SystemParameters.VirtualScreenWidth;
        var vh = SystemParameters.VirtualScreenHeight;
        var width = double.IsFinite(p.Width) ? Math.Clamp(p.Width, w.MinWidth, Math.Max(w.MinWidth, vw)) : Math.Min(1000, vw);
        var height = double.IsFinite(p.Height) ? Math.Clamp(p.Height, w.MinHeight, Math.Max(w.MinHeight, vh)) : Math.Min(660, vh);
        var left = double.IsFinite(p.Left) ? p.Left : vl + Math.Max(0, (vw - width) / 2);
        var top = double.IsFinite(p.Top) ? p.Top : vt + Math.Max(0, (vh - height) / 2);
        left = Math.Clamp(left, vl, Math.Max(vl, vl + vw - Math.Min(width, 220)));
        top = Math.Clamp(top, vt, Math.Max(vt, vt + vh - 60));
        w.Width = width;
        w.Height = height;
        w.Left = left;
        w.Top = top;
        if (p.Maximized) w.WindowState = WindowState.Maximized;
    }

    /// <summary>Keeps a newly detached window in front of the main window and anything else covering it.</summary>
    private static void BringToFront(Window w)
    {
        void Raise()
        {
            if (!w.IsVisible) return;
            if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
            w.Activate();
            w.Topmost = true;
            w.Topmost = false;
            w.Activate();
            w.Focus();
        }
        Raise();
        w.Dispatcher.BeginInvoke(Raise, DispatcherPriority.ApplicationIdle);
    }

    /// <summary>New detached windows open over the main window, slightly offset, fully inside the desktop.</summary>
    private void PlaceNearMainWindow(Window w)
    {
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        var b = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        if (b.IsEmpty || !double.IsFinite(b.Left) || !double.IsFinite(b.Top) || b.Width < 100 || b.Height < 100)
        {
            w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            return;
        }
        var vl = SystemParameters.VirtualScreenLeft;
        var vt = SystemParameters.VirtualScreenTop;
        var vr = vl + SystemParameters.VirtualScreenWidth;
        var vb = vt + SystemParameters.VirtualScreenHeight;
        var width = Math.Min(Math.Max(640, Math.Min(b.Width - 80, 1280)), Math.Max(640, vr - vl));
        var height = Math.Min(Math.Max(420, Math.Min(b.Height - 80, 860)), Math.Max(420, vb - vt));
        var left = b.Left + 60 + _detached.Count * 24;
        var top = b.Top + 60 + _detached.Count * 24;
        w.Width = width;
        w.Height = height;
        w.Left = Math.Clamp(left, vl, Math.Max(vl, vr - width));
        w.Top = Math.Clamp(top, vt, Math.Max(vt, vb - height));
    }

    private void OnSessionFullScreen(SessionFullScreenRequest r)
    {
        var tab = r.Tab;
        if (r.AllDisplays)
        {
            if (FullScreenArea.AllDisplays() is not { } all) return;
            if (_detached.TryGetValue(tab, out var spanning))
            {
                if (spanning.WindowState == WindowState.Minimized) spanning.WindowState = WindowState.Normal;
                spanning.EnterFullScreen(all);
                return;
            }
            if (_vm.Tabs.IndexOf(tab) < 0) return;
            _pendingFullScreen = all;
            _vm.MoveToNewWindow(tab, returnOnFullScreenExit: true);
            return;
        }
        if (r.Monitor == null)
        {
            if (_detached.TryGetValue(tab, out var fs)) fs.ExitFullScreen();
            return;
        }
        // The monitor that shows the tab now: the detached window's, or the main window's for a tab.
        var monitor = r.CurrentMonitor
            ? (_detached.TryGetValue(tab, out var cur) ? Monitors.Of(cur) : Monitors.Of(this))
            : r.Monitor;
        if (monitor == null) return;
        var area = FullScreenArea.ForMonitor(monitor);
        if (_detached.TryGetValue(tab, out var window))
        {
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.EnterFullScreen(area);
            return;
        }
        // A tab in the main window: show it in a borderless window of its own; leaving full screen puts it back.
        var index = _vm.Tabs.IndexOf(tab);
        if (index < 0) return;
        _pendingFullScreen = area;
        _vm.MoveToNewWindow(tab, returnOnFullScreenExit: true);
    }

    private FullScreenArea? _pendingFullScreen;

    private void CloseOrphanedDetachedWindows()
    {
        foreach (var (tab, w) in _detached.ToList())
            if (!_vm.DetachedTabs.Contains(tab)) w.CloseWithoutPrompt();
    }

    private void ApplyLock(bool locked)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (locked)
        {
            if (_lockWindow != null) return;
            if (_vm.IsFullScreen) _vm.SetFullScreen(false);
            foreach (var w in _detached.Values) w.Hide();
            _lockWindow = new LockWindow(this, _vm);
            _lockWindow.Closed += (_, _) => _lockWindow = null;
            _lockWindow.Show();
            // Disable the main window and every child HWND (terminal, RDP) until unlocked.
            if (hwnd != IntPtr.Zero) EnableWindow(hwnd, false);
        }
        else
        {
            if (hwnd != IntPtr.Zero) EnableWindow(hwnd, true);
            _lockWindow?.CloseUnlocked();
            _lockWindow = null;
            foreach (var w in _detached.Values) w.Show();
            Activate();
            _vm.SelectedTab?.Focus();
        }
    }

    private void HideToTray()
    {
        _vm.Hub.Tray.Show();
        Hide();
        foreach (var w in _detached.Values) w.Hide();
    }

    private void RestoreFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        foreach (var w in _detached.Values) if (!_vm.IsLocked) w.Show();
        Activate();
        SyncTrayVisibility();
    }

    /// <summary>Shows the tray icon when the setting is on (or the tray is needed to bring the window back).</summary>
    private void SyncTrayVisibility()
    {
        var s = _vm.Hub.Settings.Current;
        var hidden = Visibility != Visibility.Visible;
        if (s.ShowTrayIcon || hidden || s.MinimizeToTray || s.CloseToTray) _vm.Hub.Tray.Show();
        else _vm.Hub.Tray.Hide();
    }

    /// <summary>Brings the main window back from the tray, the taskbar or behind other windows.</summary>
    private void RestoreWindowFromTrayOrActivate()
    {
        if (Visibility != Visibility.Visible) RestoreFromTray();
        else if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Activate();
    }

    /// <summary>Activates a tab wherever it lives: selects it in the main window or brings its detached window forward.</summary>
    private void ActivateTabWindow(TabViewModel tab)
    {
        if (_detached.TryGetValue(tab, out var w))
        {
            if (!w.IsVisible) w.Show();
            BringToFront(w);
            return;
        }
        RestoreWindowFromTrayOrActivate();
        if (_vm.Tabs.Contains(tab)) _vm.SelectedTab = tab;
        tab.Focus();
    }

    // =================================================================== closing

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_closingConfirmed) return;
        e.Cancel = true;
        if (!_exitRequested && _vm.Hub.Settings.Current.CloseToTray)
        {
            HideToTray();
            _vm.Hub.Tray.Notify("SessionCTRL is still running", "Open it from the notification area. Right-click the icon to exit.");
            return;
        }
        _exitRequested = false;
        if (_closeInProgress) return;
        _closeInProgress = true;
        try
        {
            if (Visibility != Visibility.Visible) RestoreFromTray();
            if (_vm.IsLocked) { _vm.Notify.Info("Unlock SessionCTRL to exit"); return; }
            if (!await _vm.ConfirmExitAsync()) return;
            CaptureBounds();
            _vm.SaveWorkspace();
            await _vm.ShutdownAsync();
            _closingConfirmed = true;
            foreach (var w in _detached.Values.ToList()) w.CloseWithoutPrompt();
            _toasts?.Close();
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            _vm.Hub.Log.Error("shutdown", "Exit failed: " + ex.Message);
            _closingConfirmed = true;
            Application.Current.Shutdown();
        }
        finally
        {
            _closeInProgress = false;
        }
    }

    /// <summary>Exit from the lock screen: closes every connection without unlocking or further prompts.</summary>
    public void ForceExit()
    {
        _vm.Hub.Fire(async () =>
        {
            CaptureBounds();
            _vm.SaveWorkspace();
            await _vm.ShutdownAsync();
            _closingConfirmed = true;
            foreach (var w in _detached.Values.ToList()) w.CloseWithoutPrompt();
            Application.Current.Shutdown();
        });
    }

    private void Restart()
    {
        // Used after restoring a backup or moving the data folder; the user already confirmed.
        _vm.Hub.Fire(async () =>
        {
            CaptureBounds();
            _vm.SaveWorkspace();
            await _vm.ShutdownAsync();
            _closingConfirmed = true;
            foreach (var w in _detached.Values.ToList()) w.CloseWithoutPrompt();
            ((App)Application.Current).Restart();
        });
    }
}
