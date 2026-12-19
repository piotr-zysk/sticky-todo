using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace StickyTodo;

public static class Choices
{
    public static readonly int[] Hours = Enumerable.Range(0, 24).ToArray();
    public static readonly int[] Minutes = Enumerable.Range(0, 12).Select(i => i * 5).ToArray();
}

public partial class MainWindow : Window
{
    readonly ObservableCollection<TaskItem> _tasks = new();
    readonly Dictionary<Guid, DetailsWindow> _detailsWindows = new();
    readonly Dictionary<Guid, DetailsSaveSession> _detailsSessions = new();
    TimerWindow? _timerWindow;
    readonly Dictionary<Guid, (double Width, double DetailsHeight)> _taskWindowSizes = new();
    AppearanceSettings _settings = new();
    readonly DispatcherTimer _overdueTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    const double BaseMinWidth = 320;
    double _zoom = 1, _unzoomedWidth = double.NaN, _appliedWidth = double.NaN;
    bool _applyingZoom;
    readonly GoogleConnection? _google;
    readonly Func<IDriveTransport>? _driveTransportFactory;
    bool _syncInProgress, _closeInProgress, _allowClose, _placingDetails, _detailsPlacementPending;
    Guid? _cutTaskId;
    internal AppearanceSettings Settings => _settings;
    internal Func<TaskItem, int, bool>? CompletionConfirmation { get; set; }
    IEnumerable<TaskItem> AllTasks => TaskTree.Flatten(_tasks);

    public string AppVersion => typeof(MainWindow).Assembly.GetName().Version?.ToString(3)
                                ?? throw new InvalidOperationException("The app assembly version is missing.");

    public MainWindow(bool enableGoogle = true, GoogleConnection? google = null, Func<IDriveTransport>? driveTransportFactory = null)
    {
        InitializeComponent();
        VersionText.Text = AppVersion;
        _driveTransportFactory = driveTransportFactory;
        if (enableGoogle)
        {
            _google = google ?? new GoogleConnection();
            _google.Changed += UpdateSyncStatus;
        }
        UpdateSyncStatus();
        _settings = Storage.LoadSettings();
        ApplyAppearance(_settings);
        foreach (var t in Storage.LoadTasks()) Attach(t, false);
        TaskView.Configure(this, _tasks);
        _tasks.CollectionChanged += (_, _) =>
        {
            UpdateListHeight();
            Dispatcher.BeginInvoke(UpdateListHeight, DispatcherPriority.Loaded);
        };
        _overdueTimer.Tick += (_, _) => { foreach (var t in AllTasks) t.RefreshOverdue(); };
        _overdueTimer.Start();
        Closing += OnClosing;
        LocationChanged += (_, _) => ScheduleDetailsPlacement();
        UpdateListHeight();
    }

    void UpdateListHeight()
    {
        TaskView.UpdateListHeight();
    }

    // Resizing by the user makes WPF drop SizeToContent; restore it so the height keeps following the items.
    void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Remember user resizes in unzoomed units so previewing a large zoom and returning keeps the width.
        if (e.WidthChanged && !_applyingZoom && !(Math.Abs(e.NewSize.Width - _appliedWidth) < 1)) _unzoomedWidth = e.NewSize.Width / _zoom;
        if (SizeToContent != SizeToContent.Height)
            Dispatcher.BeginInvoke(() => SizeToContent = SizeToContent.Height, DispatcherPriority.Loaded);
        ScheduleDetailsPlacement();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ((HwndSource)PresentationSource.FromVisual(this)).AddHook(LockVerticalResize);
    }

    // Only the left/right edges resize the window (WindowChrome's own resize border is disabled).
    IntPtr LockVerticalResize(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_NCHITTEST = 0x0084, HTCLIENT = 1, HTLEFT = 10, HTRIGHT = 11, EdgeWidth = 5;
        if (msg != WM_NCHITTEST) return IntPtr.Zero;
        int x = (short)((long)lParam & 0xFFFF);
        var local = PointFromScreen(new Point(x, 0)).X;
        handled = true;
        if (local < EdgeWidth) return (IntPtr)HTLEFT;
        if (local > ActualWidth - EdgeWidth) return (IntPtr)HTRIGHT;
        return (IntPtr)HTCLIENT;
    }

    void Attach(TaskItem t, bool top)
    {
        Register(t);
        if (top) _tasks.Insert(0, t); else _tasks.Add(t);
    }

    void Register(TaskItem task)
    {
        foreach (var item in TaskTree.Flatten(new[] { task }))
        {
            item.PropertyChanged += OnItemChanged;
            item.ConfirmCompletion = ConfirmTaskCompletion;
        }
    }

    internal void AddTask(TaskItem task, bool top)
    {
        if (task.ParentId is not { } parentId) { Attach(task, top); return; }
        var parent = AllTasks.Single(t => t.Id == parentId);
        if (parent.IsDone || parent.IsBlocked) throw new InvalidOperationException("This task is pending completion.");
        Register(task);
        if (top) parent.Children.Insert(0, task); else parent.Children.Add(task);
    }

    internal void CutTask(TaskItem task)
    {
        if (_syncInProgress || _closeInProgress || task.IsDone || task.IsBlocked || !AllTasks.Contains(task)) return;
        _cutTaskId = task.Id;
        UpdatePasteButtons();
    }

    void UpdatePasteButtons()
    {
        var task = _cutTaskId.HasValue ? AllTasks.FirstOrDefault(t => t.Id == _cutTaskId) : null;
        _cutTaskId = task?.Id;
        PasteButton.Visibility = task == null ? Visibility.Collapsed : Visibility.Visible;
        PasteButton.IsEnabled = task is { IsDone: false, IsBlocked: false };
        var subtree = task == null ? null : TaskTree.Flatten(new[] { task }).Select(t => t.Id).ToHashSet();
        foreach (var note in _detailsWindows.Values)
        {
            var parent = (TaskItem)note.DataContext;
            note.SetPasteState(task != null, PasteButton.IsEnabled && !parent.IsDone && !parent.IsBlocked &&
                !subtree!.Contains(parent.Id));
        }
    }

    void Paste_Click(object sender, RoutedEventArgs e) => PasteCutTask(this, null);

    internal void PasteCutTask(Window owner, TaskItem? parent)
    {
        if (_syncInProgress || _closeInProgress || !_cutTaskId.HasValue) return;
        var tasks = AllTasks.ToDictionary(t => t.Id);
        if (!tasks.TryGetValue(_cutTaskId.Value, out var task) || task.IsDone || task.IsBlocked) return;
        if (parent != null && (tasks.GetValueOrDefault(parent.Id) != parent || parent.IsDone || parent.IsBlocked ||
            TaskTree.Flatten(new[] { task }).Contains(parent))) return;

        var source = task.ParentId is { } id ? tasks[id].Children : _tasks;
        var destination = parent?.Children ?? _tasks;
        var oldIndex = source.IndexOf(task);
        var sameList = source == destination;
        var parentId = parent?.Id;
        // Older descendants would be treated as stale by sync under a restored destination ancestor.
        DateTimeOffset? destinationCutoff = null;
        for (var ancestor = sameList ? null : parent; ancestor != null;
             ancestor = ancestor.ParentId is { } ancestorId ? tasks[ancestorId] : null)
        {
            if (ancestor.SubtasksDeletedAt is { } cutoff && (destinationCutoff == null || cutoff > destinationCutoff))
                destinationCutoff = cutoff;
        }
        HashSet<TaskItem> refreshedDescendants;
        DateTimeOffset updatedAt;
        try
        {
            CommitAllEdits();
            var timestamp = destinationCutoff is { } cutoff && cutoff > task.UpdatedAt ? cutoff : task.UpdatedAt;
            updatedAt = sameList ? timestamp : TaskItem.NextTimestamp(timestamp);
            refreshedDescendants = destinationCutoff is { } barrier
                ? TaskTree.Flatten(task.Children).Where(t => t.UpdatedAt <= barrier).ToHashSet()
                : [];
            if (!sameList || oldIndex != source.Count - 1)
                Storage.SaveTaskMove(_tasks, task, parentId, updatedAt, refreshedDescendants);
        }
        catch (Exception ex)
        {
            MessageBox.Show(owner, $"Could not move the task. Please retry.\n\n{ex.Message}",
                "Move failed", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        if (sameList)
        {
            if (oldIndex != source.Count - 1) source.Move(oldIndex, source.Count - 1);
        }
        else
        {
            source.RemoveAt(oldIndex);
            task.ApplyMove(parentId, updatedAt);
            foreach (var descendant in refreshedDescendants) descendant.UpdatedAt = updatedAt;
            destination.Add(task);
            RefreshWindowAppearance();
        }
        _cutTaskId = null;
        RefreshCompletionLocks();
    }

    bool ConfirmTaskCompletion(TaskItem task)
    {
        if (task.IsBlocked) return false;
        CommitAllEdits();
        var count = TaskTree.Flatten(task.Children).Count(t => !t.IsDone);
        return count == 0 || (CompletionConfirmation?.Invoke(task, count) ??
            MessageBox.Show(this,
                $"\"{task.Title}\" has {count} unfinished subtask(s), including nested subtasks. After the undo delay, the task and its subtasks will leave the active list, and their full tree and notes will be saved to the weekly archive.\n\nComplete this task?",
                "Unfinished subtasks", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                MessageBoxResult.No) == MessageBoxResult.Yes);
    }

    void RefreshCompletionLocks()
    {
        var all = AllTasks.ToDictionary(t => t.Id);
        foreach (var task in all.Values)
        {
            var parentId = task.ParentId;
            var blocked = false;
            while (parentId is { } id)
            {
                var parent = all[id];
                blocked |= parent.IsDone;
                parentId = parent.ParentId;
            }
            task.IsBlocked = blocked;
            if (blocked) task.RemoveTimer?.Stop();
            else if (task.IsDone && task.RemoveTimer != null && !task.RemoveTimer.IsEnabled) task.RemoveTimer.Start();
            if (_detailsWindows.TryGetValue(task.Id, out var note)) note.SetCompletionState(blocked, task.IsDone);
        }
        UpdatePasteButtons();
    }

    void Save() => Storage.SaveTasks(_tasks);
    internal void SaveAll() => Save();
    internal void ShowDetails(TaskItem task) => OpenDetails(task);

    void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not TaskItem t) return;
        switch (e.PropertyName)
        {
            case nameof(TaskItem.IsDone):
                Save();
                if (t.IsDone)
                {
                    var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(_settings.ItemDeleteRetentionSeconds) };
                    timer.Tick += (_, _) =>
                    {
                        if (t.IsBlocked || _syncInProgress) return;
                        timer.Stop();
                        t.RemoveTimer = null;
                        Complete(t);
                    };
                    t.RemoveTimer = timer;
                    timer.Start();
                }
                else
                {
                    t.RemoveTimer?.Stop();
                    t.RemoveTimer = null;
                }
                RefreshCompletionLocks();
                break;
            case nameof(TaskItem.Title):
            case nameof(TaskItem.IsHigh):
            case nameof(TaskItem.DueDate):
            case nameof(TaskItem.DueTime):
                Save();
                break;
        }
    }

    void Complete(TaskItem t)
    {
        if (!AllTasks.Contains(t) || t.IsBlocked) return;
        try
        {
            var removed = TaskTree.Flatten(new[] { t }).ToList();
            Storage.CompleteTask(t, _tasks, DateTimeOffset.Now, id =>
                _detailsSessions.TryGetValue(id, out var session) && session.IsDirty ? session.Text : null);
            foreach (var item in removed)
            {
                item.RemoveTimer?.Stop();
                item.RemoveTimer = null;
                if (_detailsSessions.Remove(item.Id, out var session)) session.Discard();
                if (_detailsWindows.TryGetValue(item.Id, out var note)) note.DiscardAndClose();
                item.PropertyChanged -= OnItemChanged;
                item.ConfirmCompletion = null;
            }
            if (t.ParentId is { } parentId) AllTasks.Single(item => item.Id == parentId).Children.Remove(t);
            else _tasks.Remove(t);
            RefreshCompletionLocks();
        }
        catch (Exception ex)
        {
            t.IsDone = false;
            MessageBox.Show(this, $"Could not complete the task. Please retry.\n\n{ex.Message}", "Task completion failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    void PrepareLocalForSync()
    {
        CommitAllEdits();
        foreach (var session in _detailsSessions.Values) session.Save(force: true);
        foreach (var t in AllTasks.Where(x => x.IsDone && !x.IsBlocked).ToList())
        {
            t.RemoveTimer?.Stop();
            Complete(t);
            if (AllTasks.Contains(t)) throw new System.IO.IOException("Could not complete a checked task.");
        }
        Save();
    }

    async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_allowClose) return;
        e.Cancel = true;
        if (_syncInProgress || _closeInProgress) return;
        _closeInProgress = true;
        try
        {
            PrepareLocalForSync(); // Local failures must never offer "Close anyway".
            if (_google?.IsSignedIn == true)
            {
                while (true)
                {
                    try { await SynchronizeAsync(); break; }
                    catch (Exception ex) when (ex is not SyncLocalSaveException)
                    {
                        var dialog = new SyncFailureWindow(FriendlySyncError(ex), _zoom) { Owner = this };
                        dialog.ShowDialog();
                        if (dialog.Choice == SyncFailureChoice.Retry) continue;
                        if (dialog.Choice == SyncFailureChoice.CloseAnyway) break;
                        return;
                    }
                }
            }
            foreach (var note in _detailsWindows.Values.ToList()) note.Close();
            if (_detailsWindows.Count > 0) return;
            _overdueTimer.Stop();
            if (_google != null) _google.Changed -= UpdateSyncStatus;
            _allowClose = true;
            // Avoid recursively closing the window from within its first Closing event.
            _ = Dispatcher.BeginInvoke(Close);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not save local tasks. The application will stay open so you can retry.\n\n{ex.Message}",
                "Save failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { _closeInProgress = false; }
    }

    void UpdateSyncStatus()
    {
        SyncButton.Visibility = _google?.IsSignedIn == true ? Visibility.Visible : Visibility.Collapsed;
        SyncButton.Content = _syncInProgress ? "…" : "↻";
        SyncButton.IsEnabled = !_syncInProgress;
        SyncButton.ToolTip = _syncInProgress ? "Syncing with Google Drive…"
            : _google?.LastSync is { } last ? $"Last synced: {last.ToLocalTime():yyyy-MM-dd HH:mm:ss}" : "Never synced";
    }

    async void Sync_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_syncInProgress || _closeInProgress || _google?.IsSignedIn != true) return;
        try
        {
            PrepareLocalForSync();
            await SynchronizeAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Sync failed. Local changes are retained.\n\n{FriendlySyncError(ex)}",
                "Google Drive sync", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    static string FriendlySyncError(Exception ex) => ex is OperationCanceledException
        ? "Google sync timed out. Check your internet connection and retry."
        : ex is Google.Apis.Auth.OAuth2.Responses.TokenResponseException
            ? "Google authorization could not be refreshed. Sign out and sign in again in Settings." : ex.Message;

    sealed class SyncLocalSaveException(Exception inner) : System.IO.IOException(
        "Could not read or save local sync data. Please retry. " + inner.Message, inner);

    async Task SynchronizeAsync(IDriveTransport? transport = null)
    {
        if (_syncInProgress) throw new InvalidOperationException("A sync is already running.");
        _syncInProgress = true;
        RootDock.IsEnabled = false;
        var timers = AllTasks.Where(t => t.RemoveTimer?.IsEnabled == true).Select(t => t.RemoveTimer!).ToList();
        foreach (var timer in timers) timer.Stop();
        foreach (var note in _detailsWindows.Values) { note.IsSyncing = true; note.IsEnabled = false; }
        UpdateSyncStatus();
        try
        {
            SyncSnapshot local;
            try { local = Storage.LoadSnapshot(); }
            catch (Exception ex) { throw new SyncLocalSaveException(ex); }
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            transport ??= _driveTransportFactory?.Invoke();
            using var drive = transport == null ? _google!.CreateService() : null;
            var merged = await SyncEngine.MergeAndUploadAsync(local, transport ?? new GoogleDriveTransport(drive!), timeout.Token);
            try { Storage.ApplySnapshot(merged); }
            catch (Exception ex) { throw new SyncLocalSaveException(ex); }
            ApplySyncedTasks(merged);
            _google?.RecordSuccess();
        }
        finally
        {
            foreach (var note in _detailsWindows.Values) { note.IsSyncing = false; note.IsEnabled = true; }
            foreach (var task in AllTasks.Where(t => t.IsDone && !t.IsBlocked && t.RemoveTimer != null)) task.RemoveTimer!.Start();
            RootDock.IsEnabled = true;
            _syncInProgress = false;
            UpdateSyncStatus();
            UpdatePasteButtons();
        }
    }

    void ApplySyncedTasks(SyncSnapshot snapshot)
    {
        foreach (var task in AllTasks) { task.PropertyChanged -= OnItemChanged; task.ConfirmCompletion = null; task.RemoveTimer?.Stop(); }
        _tasks.Clear();
        var items = snapshot.Tasks.Where(t => !t.CompletedAt.HasValue).Select(record =>
        {
            var task = Storage.ToTask(record);
            task.HasDetails = !string.IsNullOrWhiteSpace(record.Details);
            return task;
        });
        foreach (var root in TaskTree.Build(items)) Attach(root, false);
        var active = AllTasks.ToDictionary(t => t.Id);
        foreach (var pair in _detailsWindows.ToList())
        {
            if (!active.ContainsKey(pair.Key))
            {
                pair.Value.IsSyncing = false;
                pair.Value.DiscardAndClose();
                _detailsSessions.Remove(pair.Key);
            }
        }
        foreach (var pair in _detailsSessions.ToList())
        {
            if (!active.TryGetValue(pair.Key, out var task)) { pair.Value.Discard(); _detailsSessions.Remove(pair.Key); continue; }
            var text = snapshot.Tasks.Single(t => t.Id == pair.Key).Details;
            pair.Value.Replace(text);
            if (_detailsWindows.TryGetValue(pair.Key, out var note)) note.RefreshTask(task, text);
        }
        RefreshWindowAppearance();
        RefreshCompletionLocks();
    }

    void OpenDetails(TaskItem task)
    {
        if (_detailsWindows.TryGetValue(task.Id, out var existing))
        {
            existing.Close();
            return;
        }
        try
        {
            Save(); // Persist identity before creating any details file.
            if (!_detailsSessions.TryGetValue(task.Id, out var session))
            {
                var id = task.Id;
                session = new DetailsSaveSession(Storage.LoadDetails(id), text =>
                    Storage.SaveTaskDetails(AllTasks.Single(t => t.Id == id), text, _tasks))
                {
                    AutoSaveIntervalSeconds = _settings.DetailsAutoSaveIntervalSeconds
                };
                _detailsSessions.Add(task.Id, session);
            }
            var note = new DetailsWindow(task, session, this) { Owner = this, WindowStartupLocation = WindowStartupLocation.Manual };
            ApplyWindowAppearance(note, task);
            _detailsWindows.Add(task.Id, note);
            note.SetCompletionState(task.IsBlocked, task.IsDone);
            UpdatePasteButtons();
            note.Closed += (_, _) =>
            {
                _taskWindowSizes[task.Id] = note.PreferredSize;
                _detailsWindows.Remove(task.Id);
            };
            note.PlacementRequested = ReplaceDockedDetails;
            note.Loaded += (_, _) => Dispatcher.BeginInvoke(ReplaceDockedDetails, DispatcherPriority.Loaded);
            PlaceDetails(note);
            note.Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not open task details.\n\n{ex.Message}", "Details unavailable", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    internal (double Width, double DetailsHeight)? GetTaskWindowSize(Guid taskId) =>
        _taskWindowSizes.TryGetValue(taskId, out var size) ? size : null;

    void ScheduleDetailsPlacement()
    {
        if (_detailsPlacementPending) return;
        _detailsPlacementPending = true;
        Dispatcher.BeginInvoke(() =>
        {
            _detailsPlacementPending = false;
            ReplaceDockedDetails();
        }, DispatcherPriority.Background);
    }

    void PlaceDetails(DetailsWindow note)
    {
        var occupied = _detailsWindows.Values.Where(w => w != note && w.IsDocked).Select(WindowRect).ToList();
        if (_timerWindow is { IsDocked: true } timer) occupied.Add(WindowRect(timer));
        note.MoveTo(WindowPlacement.Place(WindowRect(this), DetailsSize(note), WindowPlacement.WorkArea(this), occupied));
    }

    void ReplaceDockedDetails()
    {
        if (_placingDetails) return;
        _placingDetails = true;
        try
        {
            var anchor = WindowRect(this);
            var workArea = WindowPlacement.WorkArea(this);
            var occupied = new List<Rect>();
            foreach (var note in _detailsWindows.Values)
            {
                if (!note.IsDocked) continue;
                var size = DetailsSize(note);
                var point = WindowPlacement.Place(anchor, size, workArea, occupied);
                note.MoveTo(point);
                occupied.Add(new Rect(point, size));
            }
            if (_timerWindow is { IsDocked: true } timer)
                timer.MoveTo(WindowPlacement.Place(anchor, DetailsSize(timer), workArea, occupied));
        }
        finally { _placingDetails = false; }
    }

    static Size DetailsSize(Window note)
    {
        if (note.ActualWidth > 0 && note.ActualHeight > 0) return new Size(note.ActualWidth, note.ActualHeight);
        return new Size(note.Width, note.Height);
    }

    static Rect WindowRect(Window window) => new(window.Left, window.Top, window.ActualWidth, window.ActualHeight);

    static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d != null)
        {
            if (d is T t) return t;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    void TitleBar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<Button>(e.OriginalSource as DependencyObject) != null) return;
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    void Close_Click(object sender, RoutedEventArgs e) => Close();

    void ApplyAppearance(AppearanceSettings settings)
    {
        _settings = settings;
        Color color;
        try { color = (Color)ColorConverter.ConvertFromString(settings.BackgroundColor); }
        catch { color = Color.FromRgb(249, 237, 181); }
        color.A = 255;
        settings.BackgroundColor = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        settings.Opacity = double.IsFinite(settings.Opacity) ? Math.Clamp(settings.Opacity, 0.2, 1) : 1;
        Background = new SolidColorBrush(color);
        HeaderBar.Background = new SolidColorBrush(Color.FromRgb(
            (byte)(color.R * 0.95), (byte)(color.G * 0.95), (byte)(color.B * 0.95)));
        var foreground = new SolidColorBrush(ColorHelper.ForegroundFor(color));
        Foreground = foreground;
        Resources["TaskForeground"] = foreground;
        Resources["AppBackground"] = Background;
        Resources["HighPriorityFontWeight"] = settings.BoldHighPriority ? FontWeights.Bold : FontWeights.Normal;
        TaskView.ApplyAppearance(Background, Foreground, settings.BoldHighPriority);
        Opacity = settings.Opacity;
        ApplyZoom(settings.ZoomPercent / 100.0);
        _timerWindow?.ApplyAppearance(Background, HeaderBar.Background, Foreground, Opacity, _zoom);
        RefreshWindowAppearance();
        foreach (var pair in _detailsSessions.ToList())
        {
            if (pair.Value.AutoSaveIntervalSeconds == settings.DetailsAutoSaveIntervalSeconds) continue;
            pair.Value.AutoSaveIntervalSeconds = settings.DetailsAutoSaveIntervalSeconds;
            if (_detailsWindows.TryGetValue(pair.Key, out var note)) note.RescheduleAutoSave();
        }
        UpdateListHeight();
    }

    string ResolveWindowColor(TaskItem task, bool inherit = false)
    {
        var tasks = AllTasks.ToDictionary(t => t.Id);
        var current = inherit ? task.ParentId : task.Id;
        var visited = new HashSet<Guid>();
        while (current is { } id && visited.Add(id))
        {
            if (_settings.WindowBackgroundColors.TryGetValue(id.ToString("N"), out var value) && ColorHelper.Normalize(value) is { } color)
                return color;
            current = tasks.TryGetValue(id, out var item) ? item.ParentId : null;
        }
        return _settings.BackgroundColor;
    }

    void Timer_Click(object sender, RoutedEventArgs e)
    {
        if (_timerWindow != null)
        {
            _timerWindow.Close();
            return;
        }
        var timer = new TimerWindow(_settings.TimerMinutes, SaveTimerMinutes) { Owner = this, WindowStartupLocation = WindowStartupLocation.Manual };
        _timerWindow = timer;
        timer.ApplyAppearance(Background, HeaderBar.Background, Foreground, Opacity, _zoom);
        timer.Closed += (_, _) => { if (_timerWindow == timer) _timerWindow = null; };
        timer.PlacementRequested = ReplaceDockedDetails;
        timer.Loaded += (_, _) => Dispatcher.BeginInvoke(ReplaceDockedDetails, DispatcherPriority.Loaded);
        var occupied = _detailsWindows.Values.Where(w => w.IsDocked).Select(WindowRect).ToList();
        timer.MoveTo(WindowPlacement.Place(WindowRect(this), new Size(timer.Width, timer.Height), WindowPlacement.WorkArea(this), occupied));
        timer.Show();
    }

    void SaveTimerMinutes(int minutes)
    {
        if (_settings.TimerMinutes == minutes) return;
        try
        {
            var candidate = _settings.Copy();
            candidate.TimerMinutes = minutes;
            Storage.SaveSettings(candidate);
            _settings.TimerMinutes = minutes;
        }
        catch { /* the timer length is a convenience; keep the timer usable if settings cannot be written */ }
    }

    void ApplyWindowAppearance(DetailsWindow note, TaskItem task)
    {
        var value = ResolveWindowColor(task);
        if (value == _settings.BackgroundColor)
        {
            note.ApplyAppearance(Background, HeaderBar.Background, Foreground, Opacity, _zoom);
            return;
        }
        var color = (Color)ColorConverter.ConvertFromString(value);
        var background = new SolidColorBrush(color);
        var header = new SolidColorBrush(Color.FromRgb((byte)(color.R * 0.95), (byte)(color.G * 0.95), (byte)(color.B * 0.95)));
        note.ApplyAppearance(background, header, new SolidColorBrush(ColorHelper.ForegroundFor(color)), Opacity, _zoom);
    }

    void RefreshWindowAppearance()
    {
        foreach (var note in _detailsWindows.Values)
            ApplyWindowAppearance(note, (TaskItem)note.DataContext);
    }

    internal void SaveTaskWindowMode(Guid id, TaskWindowMode mode)
    {
        var candidate = _settings.Copy();
        var key = id.ToString("N");
        if (mode == TaskWindowMode.Editor) candidate.TaskWindowModes.Remove(key);
        else candidate.TaskWindowModes[key] = mode == TaskWindowMode.Markdown ? "markdown" : "subtasksOnly";
        Storage.SaveSettings(candidate);
        _settings.TaskWindowModes = candidate.TaskWindowModes;
    }

    internal void SaveTaskWindowSubtaskVisibility(Guid id, bool visible)
    {
        var candidate = _settings.Copy();
        var key = id.ToString("N");
        if (visible) candidate.TaskWindowSubtaskVisibility.Remove(key);
        else candidate.TaskWindowSubtaskVisibility[key] = false;
        Storage.SaveSettings(candidate);
        _settings.TaskWindowSubtaskVisibility = candidate.TaskWindowSubtaskVisibility;
    }

    internal void ShowWindowSettings(DetailsWindow owner, TaskItem task)
    {
        if (_syncInProgress || _closeInProgress || task.IsBlocked || task.IsDone) return;
        var original = _settings;
        var key = task.Id.ToString("N");
        AppearanceSettings Candidate(string? color)
        {
            var candidate = original.Copy();
            if (color == null) candidate.WindowBackgroundColors.Remove(key);
            else candidate.WindowBackgroundColors[key] = color;
            return candidate;
        }
        var dialog = new WindowColorSettingsWindow(
            original.WindowBackgroundColors.GetValueOrDefault(key), ResolveWindowColor(task, inherit: true),
            color => ApplyAppearance(Candidate(color)),
            color =>
            {
                var candidate = Candidate(color);
                Storage.SaveSettings(candidate);
                ApplyAppearance(candidate);
            }) { Owner = owner };
        try
        {
            if (dialog.ShowDialog() == true) return;
        }
        finally
        {
            if (dialog.DialogResult != true) ApplyAppearance(original);
        }
    }

    void ApplyZoom(double zoom)
    {
        if (double.IsNaN(_unzoomedWidth)) _unzoomedWidth = (double.IsNaN(Width) ? ActualWidth : Width) / _zoom;
        if (zoom == _zoom && !double.IsNaN(_appliedWidth)) return;
        _zoom = zoom;
        Zoom.Apply(RootDock, zoom);
        // While SizeToContent is active a shown window ignores Width changes, and a transform change alone does not
        // refit the height. Resize manually, then re-arm SizeToContent. MinWidth changes resize the window
        // synchronously, so those intermediate sizes must not be recorded as user resizes.
        _applyingZoom = true;
        try
        {
            SizeToContent = SizeToContent.Manual;
            double available = SystemParameters.WorkArea.Width;
            MinWidth = Zoom.Fit(BaseMinWidth, zoom, available);
            Width = _appliedWidth = Math.Max(MinWidth, Zoom.Fit(_unzoomedWidth, zoom, available));
            SizeToContent = SizeToContent.Height;
        }
        finally { _applyingZoom = false; }
    }

    void Settings_Click(object sender, RoutedEventArgs e)
    {
        CommitAllEdits();
        var originalSettings = _settings;
        var dialog = new SettingsWindow(_settings, ApplyAppearance, _google) { Owner = this };
        _settings = dialog.ShowDialog() == true ? dialog.Settings : originalSettings;
        ApplyAppearance(_settings);
    }

    void CommitAllEdits()
    {
        TaskView.CommitAllEdits();
        foreach (var note in _detailsWindows.Values) note.CommitTaskEdits();
    }
    void Window_PreviewMouseDown(object sender, MouseButtonEventArgs e) => TaskView.Window_PreviewMouseDown(sender, e);
    void Window_PreviewTextInput(object sender, TextCompositionEventArgs e) => TaskView.Window_PreviewTextInput(sender, e);
    void Window_Deactivated(object? sender, EventArgs e) => CommitAllEdits();
    void AddToggle_Click(object sender, RoutedEventArgs e) => TaskView.ToggleAddPanel();
}
