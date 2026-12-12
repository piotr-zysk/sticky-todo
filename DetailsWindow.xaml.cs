using System.ComponentModel;
using System.Collections.Specialized;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Threading;

namespace StickyTodo;

public partial class DetailsWindow : Window
{
    const double BaseMinWidth = 320, MinDetailsHeight = 73;
    static readonly Geometry EditorIcon = Geometry.Parse("M 2,12 L 3,8 10,1 14,5 7,12 Z M 8,3 L 12,7");
    static readonly Geometry MarkdownIcon = Geometry.Parse("M 1,11 V 3 L 5,7 9,3 V 11 M 14,3 V 11 M 11,8 L 14,11 17,8");
    static readonly Geometry HiddenTextIcon = Geometry.Parse("M 2,2 H 14 M 8,2 V 14 M 5,14 H 11 M 1,1 L 15,15");

    readonly DetailsSaveSession _session;
    readonly MainWindow? _coordinator;
    readonly DispatcherTimer _saveTimer = new();
    bool _replacing, _sizeUpdatePending, _resizingHeight;
    double _zoom = 1, _baseWidth = 800, _appliedWidth = double.NaN;
    double _detailsHeight = 133;
    double _listHeight;
    double HeaderAndBorderHeight => HeaderBar.Height * _zoom + BorderThickness.Top + BorderThickness.Bottom;
    internal (double Width, double DetailsHeight) PreferredSize => (_baseWidth, _detailsHeight);
    public bool IsSyncing { get; set; }
    public bool IsDocked { get; private set; } = true;
    public Action? PlacementRequested { get; set; }
    TaskWindowMode _mode;
    bool _subtasksVisible = true;

    public DetailsWindow(TaskItem task, DetailsSaveSession session) : this(task, session, null) { }

    public DetailsWindow(TaskItem task, DetailsSaveSession session, MainWindow? coordinator)
    {
        InitializeComponent();
        DataContext = task;
        _coordinator = coordinator;
        _subtasksVisible = coordinator?.Settings.AreTaskWindowSubtasksVisible(task.Id) ?? true;
        ChildView.Visibility = _subtasksVisible ? Visibility.Visible : Visibility.Collapsed;
        task.Children.CollectionChanged += Children_CollectionChanged;
        UpdateSubtasksButton();
        if (coordinator?.GetTaskWindowSize(task.Id) is { } size)
            (_baseWidth, _detailsHeight) = size;
        SettingsButton.IsEnabled = coordinator != null;
        AddChildButton.IsEnabled = coordinator != null;
        if (coordinator != null) ChildView.Configure(coordinator, task.Children, task.Id);
        ChildView.PreferredHeightChanged += ScheduleSizeUpdate;
        ChildView.AddPanelVisibilityChanged += UpdateWindowSize;
        _session = session;
        Editor.Text = session.Text;
        var insertTimestamp = new RoutedCommand();
        Editor.InputBindings.Add(new KeyBinding(insertTimestamp, Key.D, ModifierKeys.Control));
        Editor.CommandBindings.Add(new CommandBinding(insertTimestamp, (_, e) =>
        {
            if (IsSyncing || Editor.IsReadOnly || !Editor.IsEnabled || _mode != TaskWindowMode.Editor) return;
            var start = Editor.SelectionStart;
            var timestamp = DateTime.Now.ToString("[yyyy-MM-dd HH:mm]", CultureInfo.InvariantCulture);
            Editor.SelectedText = timestamp;
            Editor.Select(start + timestamp.Length, 0);
            e.Handled = true;
        }, (_, e) =>
        {
            e.CanExecute = !IsSyncing && !Editor.IsReadOnly && Editor.IsEnabled && _mode == TaskWindowMode.Editor;
            e.Handled = true;
        }));
        task.HasDetails = !string.IsNullOrWhiteSpace(session.Text);
        Editor.TextChanged += (_, _) =>
        {
            if (_replacing) return;
            _session.Edit(Editor.Text);
            ((TaskItem)DataContext).HasDetails = !string.IsNullOrWhiteSpace(_session.Text);
            SaveAndSchedule();
        };
        _saveTimer.Tick += (_, _) => SaveAndSchedule();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            if (ChildView.IsKeyboardFocusWithin && ChildView.HasActiveEditor) return;
            e.Handled = true;
            Close();
        };
        Closing += OnClosing;
        Closed += (_, _) =>
        {
            _saveTimer.Stop();
            ChildView.Detach();
            ((TaskItem)DataContext).Children.CollectionChanged -= Children_CollectionChanged;
        };
        Loaded += (_, _) =>
        {
            UpdateWindowSize();
            if (_mode == TaskWindowMode.SubtasksOnly)
            {
                if (!_subtasksVisible || !ChildView.MoveFocus(new TraversalRequest(FocusNavigationDirection.First))) SubtasksButton.Focus();
            }
            else if (_mode == TaskWindowMode.Markdown) MarkdownPreview.Focus();
            else Editor.Focus();
        };
        PreviewMouseDown += ChildView.Window_PreviewMouseDown;
        PreviewTextInput += (_, e) =>
        {
            if (_coordinator != null && ChildView.IsEnabled &&
                (_mode == TaskWindowMode.SubtasksOnly || ChildView.IsKeyboardFocusWithin) &&
                Keyboard.FocusedElement is not System.Windows.Controls.TextBox &&
                !string.IsNullOrEmpty(e.Text) && !char.IsControl(e.Text[0]))
            {
                if (!_subtasksVisible && !TrySetSubtasksVisible(true)) return;
                ChildView.Window_PreviewTextInput(this, e);
            }
        };
        Deactivated += (_, _) => CommitTaskEdits();
        SizeChanged += (_, e) =>
        {
            if (e.WidthChanged && Math.Abs(e.NewSize.Width - _appliedWidth) > 0.5)
            {
                _baseWidth = e.NewSize.Width / _zoom;
                ScheduleSizeUpdate();
            }
            if (IsDocked) PlacementRequested?.Invoke();
        };
        LocationChanged += (_, _) => ScheduleSizeUpdate();
        SetMode(coordinator?.Settings.GetTaskWindowMode(task.Id) ?? TaskWindowMode.Editor);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ((HwndSource)PresentationSource.FromVisual(this)).AddHook((IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
        {
            const int WM_NCHITTEST = 0x0084, WM_SIZING = 0x0214, WM_EXITSIZEMOVE = 0x0232;
            if (msg == WM_SIZING && _mode != TaskWindowMode.SubtasksOnly && (int)wParam is >= 3 and <= 8)
                _resizingHeight = true;
            if (msg == WM_EXITSIZEMOVE && _resizingHeight)
            {
                _resizingHeight = false;
                _detailsHeight = Math.Max(MinDetailsHeight, (Height - HeaderAndBorderHeight - _listHeight) / _zoom);
                ScheduleSizeUpdate();
            }
            if (msg == WM_NCHITTEST && _mode == TaskWindowMode.SubtasksOnly)
            {
                var x = PointFromScreen(new Point((short)((long)lParam & 0xFFFF), 0)).X;
                handled = true;
                return (IntPtr)(x < 5 ? 10 : x > ActualWidth - 5 ? 11 : 1);
            }
            return IntPtr.Zero;
        });
    }

    public void MoveTo(Point point)
    {
        Left = point.X;
        Top = point.Y;
    }

    public void CommitTaskEdits() => ChildView.CommitAllEdits();

    public void SetCompletionState(bool blocked, bool pending)
    {
        Editor.IsReadOnly = blocked;
        ChildView.IsEnabled = !blocked && !pending;
        AddChildButton.IsEnabled = _coordinator != null && !blocked && !pending;
        SettingsButton.IsEnabled = _coordinator != null && !blocked && !pending;
    }

    void Settings_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (!IsSyncing && SettingsButton.IsEnabled)
            _coordinator?.ShowWindowSettings(this, (TaskItem)DataContext);
    }

    void AddChild_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (IsSyncing || !AddChildButton.IsEnabled) return;
        if (!_subtasksVisible)
        {
            if (TrySetSubtasksVisible(true)) ChildView.ShowAddPanel();
        }
        else ChildView.ToggleAddPanel();
    }

    void Subtasks_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (!IsSyncing) TrySetSubtasksVisible(!_subtasksVisible);
    }

    bool TrySetSubtasksVisible(bool visible)
    {
        try
        {
            if (!visible) CommitTaskEdits();
            _coordinator?.SaveTaskWindowSubtaskVisibility(((TaskItem)DataContext).Id, visible);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not remember the subtask list visibility.\n\n{ex.Message}", "Save failed", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        if (!visible && ChildView.IsKeyboardFocusWithin) SubtasksButton.Focus();
        _subtasksVisible = visible;
        ChildView.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        UpdateSubtasksButton();
        UpdateWindowSize();
        return true;
    }

    void Children_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        UpdateSubtasksButton();
        ScheduleSizeUpdate();
    }

    void UpdateSubtasksButton()
    {
        var count = ((TaskItem)DataContext).Children.Count;
        SubtasksIcon.Visibility = _subtasksVisible ? Visibility.Visible : Visibility.Collapsed;
        SubtasksCount.Visibility = _subtasksVisible ? Visibility.Collapsed : Visibility.Visible;
        SubtasksCount.Text = count > 9 ? "9+" : count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var description = $"{(_subtasksVisible ? "Hide" : "Show")} subtask list ({count} {(count == 1 ? "subtask" : "subtasks")})";
        SubtasksButton.ToolTip = description;
        AutomationProperties.SetName(SubtasksButton, description);
    }

    internal void SetPasteState(bool visible, bool enabled)
    {
        PasteButton.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        PasteButton.IsEnabled = enabled;
    }

    void Paste_Click(object sender, RoutedEventArgs e) => _coordinator?.PasteCutTask(this, (TaskItem)DataContext);

    void View_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (IsSyncing) return;
        var next = _mode switch
        {
            TaskWindowMode.Editor => TaskWindowMode.Markdown,
            TaskWindowMode.Markdown => TaskWindowMode.SubtasksOnly,
            _ => TaskWindowMode.Editor
        };
        try { _coordinator?.SaveTaskWindowMode(((TaskItem)DataContext).Id, next); }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not remember the task window view.\n\n{ex.Message}", "Save failed", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        SetMode(next);
        ViewButton.Focus();
    }

    void SetMode(TaskWindowMode mode)
    {
        _mode = mode;
        DetailsPane.Visibility = mode == TaskWindowMode.SubtasksOnly ? Visibility.Collapsed : Visibility.Visible;
        Editor.Visibility = mode == TaskWindowMode.Editor ? Visibility.Visible : Visibility.Collapsed;
        MarkdownPreview.Visibility = mode == TaskWindowMode.Markdown ? Visibility.Visible : Visibility.Collapsed;
        CopyButton.Visibility = DetailsPane.Visibility;
        var (icon, description) = mode switch
        {
            TaskWindowMode.Editor => (EditorIcon, "Text editor. Switch to Markdown preview"),
            TaskWindowMode.Markdown => (MarkdownIcon, "Markdown preview. Hide details text"),
            _ => (HiddenTextIcon, "Details text hidden. Switch to text editor")
        };
        ViewIcon.Data = icon;
        ViewButton.ToolTip = description;
        AutomationProperties.SetName(ViewButton, description);
        if (mode == TaskWindowMode.Markdown) RenderMarkdown();
        UpdateWindowSize();
    }

    void RenderMarkdown() => MarkdownPreview.Document = MarkdownDetailsRenderer.Render(Editor.Text, Foreground);

    void SaveAndSchedule()
    {
        _saveTimer.Stop();
        try { _session.Save(); }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not save task details. Your text is still open.\n\n{ex.Message}", "Save failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        if (_session.IsDirty && !_session.IsDiscarded && _session.SaveDelay is { } delay)
        {
            _saveTimer.Interval = delay > TimeSpan.Zero ? delay : TimeSpan.FromSeconds(_session.AutoSaveIntervalSeconds);
            _saveTimer.Start();
        }
    }

    public void RescheduleAutoSave() => SaveAndSchedule();

    public void Flush() => _session.Save(force: true);

    public void RefreshTask(TaskItem task, string text)
    {
        _saveTimer.Stop();
        _session.Replace(text);
        ((TaskItem)DataContext).Children.CollectionChanged -= Children_CollectionChanged;
        DataContext = task;
        task.Children.CollectionChanged += Children_CollectionChanged;
        UpdateSubtasksButton();
        if (_coordinator != null) ChildView.Configure(_coordinator, task.Children, task.Id);
        task.HasDetails = !string.IsNullOrWhiteSpace(text);
        _replacing = true;
        try { Editor.Text = text; }
        finally { _replacing = false; }
        if (_mode == TaskWindowMode.Markdown) RenderMarkdown();
    }

    public void DiscardAndClose()
    {
        _session.Discard();
        _saveTimer.Stop();
        Close();
    }

    void OnClosing(object? sender, CancelEventArgs e)
    {
        if (IsSyncing) { e.Cancel = true; return; }
        try { CommitTaskEdits(); Flush(); }
        catch (Exception ex)
        {
            e.Cancel = true;
            MessageBox.Show(this, $"Could not save task details. The note will stay open so you can retry.\n\n{ex.Message}", "Save failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    void Copy_Click(object sender, RoutedEventArgs e)
    {
        var task = (TaskItem)DataContext;
        var text = new StringBuilder(task.Title).Append("\n\n");
        if (task.HasSubtasks)
        {
            var pending = new Stack<(TaskItem Task, int Depth)>();
            foreach (var child in task.Children.Reverse()) pending.Push((child, 0));
            while (pending.TryPop(out var item))
            {
                text.Append(' ', item.Depth * 2).Append("- ").Append(item.Task.Title).Append('\n');
                foreach (var child in item.Task.Children.Reverse()) pending.Push((child, item.Depth + 1));
            }
            text.Append('\n');
        }
        text.Append(Editor.Text);
        try { Clipboard.SetText(text.ToString(), TextDataFormat.UnicodeText); }
        catch (System.Runtime.InteropServices.ExternalException ex)
        {
            MessageBox.Show(this, $"Could not copy task details. Another application may be using the clipboard.\n\n{ex.Message}", "Copy failed", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    public void ApplyAppearance(Brush background, Brush header, Brush foreground, double opacity, double zoom = 1)
    {
        Background = background;
        HeaderBar.Background = header;
        Foreground = foreground;
        if (_mode == TaskWindowMode.Markdown) RenderMarkdown();
        ChildView.ApplyAppearance(background, foreground, _coordinator?.Settings.BoldHighPriority ?? false);
        Opacity = opacity;
        if (zoom != _zoom)
        {
            _zoom = zoom;
            Zoom.Apply(RootPanel, zoom);
        }
        UpdateWindowSize();
    }

    void ScheduleSizeUpdate()
    {
        if (_sizeUpdatePending) return;
        _sizeUpdatePending = true;
        Dispatcher.BeginInvoke(() =>
        {
            _sizeUpdatePending = false;
            if (IsLoaded) UpdateWindowSize();
        }, DispatcherPriority.Loaded);
    }

    void UpdateWindowSize()
    {
        var area = WindowPlacement.WorkArea(IsDocked && Owner != null ? Owner : this);
        var borderWidth = BorderThickness.Left + BorderThickness.Right;
        _appliedWidth = Zoom.Fit(Math.Max(BaseMinWidth, _baseWidth), _zoom, area.Width);
        MinWidth = Zoom.Fit(BaseMinWidth, _zoom, area.Width);
        MaxWidth = area.Width;
        Width = _appliedWidth;
        MaxHeight = area.Height;

        var chromeHeight = HeaderAndBorderHeight;
        var subtasksOnly = _mode == TaskWindowMode.SubtasksOnly;
        var addHeight = _subtasksVisible ? ChildView.MeasureAddPanelHeight(Math.Max(0, Width - borderWidth) / _zoom) : 0;
        var minimumBase = subtasksOnly ? chromeHeight : chromeHeight + MinDetailsHeight * _zoom;
        var preferredRows = _subtasksVisible ? ChildView.PreferredRowsHeight : 0;
        // At the work-area limit, the add form can use the visible rows' space before taking space from details.
        var reservedListHeight = addHeight > 0 ? addHeight : Math.Min(TaskListControl.RowHeight, preferredRows);
        var baseHeight = subtasksOnly ? chromeHeight : Math.Min(chromeHeight + _detailsHeight * _zoom,
            Math.Max(minimumBase, area.Height - reservedListHeight * _zoom));
        var rowBudget = (area.Height - baseHeight) / _zoom - addHeight;
        var rowsHeight = Math.Clamp(rowBudget, 0, preferredRows);
        ChildView.SetRowsHeight(rowsHeight);
        ChildView.Height = addHeight + rowsHeight;
        _listHeight = (addHeight + rowsHeight) * _zoom;
        MinHeight = Math.Min(area.Height, minimumBase + _listHeight);
        if (!_resizingHeight) Height = Math.Min(area.Height, baseHeight + _listHeight);
    }

    void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source)
            for (var element = source; element != null; element = VisualTreeHelper.GetParent(element))
                if (element is System.Windows.Controls.Primitives.ButtonBase) return;
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            IsDocked = false;
            DragMove();
        }
    }

    void Close_Click(object sender, RoutedEventArgs e) { e.Handled = true; Close(); }
}
