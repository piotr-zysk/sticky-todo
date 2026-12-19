using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using StickyTodo;

static partial class Program
{
    [STAThread]
    static int Main()
    {
        try
        {
            _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            CheckSettingsDefaultsAndBounds();
            CheckSettingsPersistence();
            CheckSettingsDialog();
            CheckSettingsProfiles();
            CheckDueTextFormatting();
            CheckOverdueAncestors();
            CheckOverdueAncestorWindows();
            CheckAddTaskDates();
            WithCleanStorage(CheckTaskRenderingAndTimers);
            CheckDetailsSaving();
            CheckConfigurableAutoSave();
            CheckDetailsCopy();
            CheckDetailsTimestamp();
            CheckMarkdownRendering();
            CheckMarkdownWindow();
            CheckTaskWindowModes();
            CheckSubtaskVisibility();
            CheckDetailsIndicatorsAndSettings();
            CheckDetailsFileFailures();
            CheckTaskStorageMigration();
            WithCleanStorage(CheckDetailsWindows);
            CheckDetailsPlacement();
            CheckSyncTimestampsAndStorage();
            CheckSyncRemovalArchive();
            CheckTaskMerging();
            CheckSyncEngine();
            CheckSyncWindows();
            CheckProtectedTokens();
            CheckDriveTransport();
            CheckGoogleConnectionAndClose();
            CheckSubtaskStorage();
            CheckSubtaskMerging();
            CheckSubtaskWindows();
            CheckTaskMoves();
            CheckWindowColors();
            CheckTimer();
            Console.WriteLine("All regression checks passed.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    static void CheckSettingsDefaultsAndBounds()
    {
        var settings = new AppearanceSettings();
        Check(settings.ItemDeleteRetentionSeconds == 5, "default retention is 5 seconds");
        Check(settings.MaxItemsToDisplay == 10, "default display limit is 10");
        Check(settings.DetailsAutoSaveIntervalSeconds == 60, "default details autosave interval is 60 seconds");
        Check(!settings.BoldHighPriority, "bold high-priority titles default off");

        settings.ItemDeleteRetentionSeconds = -1;
        settings.MaxItemsToDisplay = 0;
        Check(settings.ItemDeleteRetentionSeconds == 0, "negative retention is clamped to zero");
        Check(settings.MaxItemsToDisplay == 1, "display limit is clamped to at least one");
        settings.MaxItemsToDisplay = 101;
        Check(settings.MaxItemsToDisplay == 100, "display limit is clamped to at most 100");
        settings.DetailsAutoSaveIntervalSeconds = -1;
        Check(settings.DetailsAutoSaveIntervalSeconds == 0, "negative autosave intervals clamp to disabled");
        settings.DetailsAutoSaveIntervalSeconds = 3601;
        Check(settings.DetailsAutoSaveIntervalSeconds == 3600, "autosave interval is clamped to one hour");

        Check(new AppearanceSettings().ZoomPercent == 100, "default zoom is 100%");
        foreach (var (input, expected) in new[] { (0, 50), (-50, 50), (20, 50), (123, 123), (200, 150), (9999, 150), (110, 110) })
        {
            settings.ZoomPercent = input;
            Check(settings.ZoomPercent == expected, $"zoom {input}% clamps to {expected}%");
        }
    }

    static void CheckDueTextFormatting()
    {
        var now = new DateTime(2026, 1, 1, 12, 30, 0);
        var noDue = new TaskItem { Title = "No due date" };
        Check(noDue.FormatDueText(now) == "+ date", "tasks without due dates show the add-date prompt");

        var dateOnly = new TaskItem { Title = "Date only" };
        dateOnly.SetDue(now.Date, null);
        Check(dateOnly.FormatDueText(now) == "2026-01-01", "tasks without a due time display only the date");

        var tomorrow = now.AddHours(12);
        var timedSoon = new TaskItem { Title = "Due tomorrow" };
        timedSoon.SetDue(tomorrow.Date, tomorrow.TimeOfDay);
        Check(timedSoon.FormatDueText(now) == "00:30", "timed tasks due tomorrow within 24 hours display only the time");

        var justUnder24Hours = now.AddHours(24).AddTicks(-1);
        timedSoon.SetDue(justUnder24Hours.Date, justUnder24Hours.TimeOfDay);
        Check(timedSoon.FormatDueText(now) == "12:29", "timed tasks just under 24 hours away display only the time");

        var exactly24Hours = now.AddHours(24);
        timedSoon.SetDue(exactly24Hours.Date, exactly24Hours.TimeOfDay);
        Check(timedSoon.FormatDueText(now) == "2026-01-02", "timed tasks exactly 24 hours away display only the date");

        var beyond24Hours = now.AddHours(25);
        timedSoon.SetDue(beyond24Hours.Date, beyond24Hours.TimeOfDay);
        Check(timedSoon.FormatDueText(now) == "2026-01-02", "timed tasks more than 24 hours away display only the date");

        var overdue = now.AddMinutes(-1);
        timedSoon.SetDue(overdue.Date, overdue.TimeOfDay);
        Check(timedSoon.FormatDueText(now) == "12:29", "overdue timed tasks display only the time");

        var beforeRefresh = timedSoon.UpdatedAt;
        var serializedDue = timedSoon.DueSerialized;
        bool dueTextRaised = false;
        timedSoon.PropertyChanged += (_, args) => dueTextRaised |= args.PropertyName == nameof(TaskItem.DueText);
        timedSoon.RefreshOverdue();
        Check(dueTextRaised, "due refresh raises the displayed text notification");
        Check(timedSoon.UpdatedAt == beforeRefresh && timedSoon.DueSerialized == serializedDue,
            "display refresh does not change task timestamps or serialized due values");

        var dueSoon = DateTime.Now.AddHours(1);
        timedSoon.SetDue(dueSoon.Date, dueSoon.TimeOfDay);
        Check(timedSoon.DueText == dueSoon.ToString("HH:mm"), "DueText displays only the time for a timed task within 24 hours");
    }

    static void CheckAddTaskDates()
    {
        var paths = new[] { Storage.SettingsPath, Storage.TasksPath };
        var backups = paths.Select(Backup).ToArray();
        MainWindow? window = null;
        try
        {
            Storage.SaveTasks(Array.Empty<TaskItem>());
            window = new MainWindow(enableGoogle: false);
            window.Show();
            PumpDispatcher(TimeSpan.FromMilliseconds(10));

            var tasks = (ObservableCollection<TaskItem>)typeof(MainWindow)
                .GetField("_tasks", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            var taskView = Find<TaskListControl>(window, "TaskView");
            var addNew = typeof(TaskListControl).GetMethod("AddNew", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var title = Find<TextBox>(window, "NewTitle");
            var date = Find<DatePicker>(window, "NewDate");
            var time = Find<TextBox>(window, "NewTime");
            void Add(string taskTitle, bool top, DateTime? selectedDate = null, string timeText = "")
            {
                title.Text = taskTitle;
                date.SelectedDate = selectedDate;
                time.Text = timeText;
                addNew.Invoke(taskView, new object[] { top });
            }

            var today = DateTime.Today;
            Add("Top default date", true);
            Check(tasks.Single(task => task.Title == "Top default date").DueDate == today &&
                  Storage.LoadTasks().Single(task => task.Title == "Top default date").DueDate == today,
                "top insertion defaults to and persists today's date");

            var explicitDate = today.AddDays(3);
            Add("Top explicit date", true, explicitDate, "8:15");
            var explicitTask = tasks.Single(task => task.Title == "Top explicit date");
            Check(explicitTask.DueDate == explicitDate && explicitTask.DueTime == new TimeSpan(8, 15, 0) &&
                  Storage.LoadTasks().Single(task => task.Title == "Top explicit date").DueDate == explicitDate,
                "top insertion preserves an explicitly selected date and persists it");

            var topTimeText = DateTime.Now.TimeOfDay > TimeSpan.FromMinutes(1)
                ? DateTime.Now.AddMinutes(-1).ToString("HH:mm")
                : "00:00";
            TaskItem.TryParseTime(topTimeText, out var topTime);
            Add("Top time without date", true, timeText: topTimeText);
            var topTimedTask = tasks.Single(task => task.Title == "Top time without date");
            Check(topTimedTask.DueDate == today && topTimedTask.DueTime == topTime &&
                  Storage.LoadTasks().Single(task => task.Title == "Top time without date").DueDate == today,
                "top time-only input uses today's date instead of shifting a past time to tomorrow");

            Add("Bottom without date", false);
            Check(tasks.Single(task => task.Title == "Bottom without date").DueDate == null &&
                  Storage.LoadTasks().Single(task => task.Title == "Bottom without date").DueDate == null,
                "bottom insertion without a date remains undated");

            title.Text = "Bottom Enter time";
            date.SelectedDate = null;
            time.Text = "00:00";
            var now = DateTime.Now;
            var expectedBottomDate = now.Date.AddDays(TimeSpan.Zero < now.TimeOfDay ? 1 : 0);
            var enter = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, Key.Enter)
            {
                RoutedEvent = Keyboard.PreviewKeyDownEvent
            };
            typeof(TaskListControl).GetMethod("AddPanel_PreviewKeyDown", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(taskView, new object[] { Find<Border>(window, "AddPanel"), enter });
            var bottomTimedTask = tasks.Single(task => task.Title == "Bottom Enter time");
            Check(enter.Handled && bottomTimedTask.DueDate == expectedBottomDate && bottomTimedTask.DueTime == TimeSpan.Zero &&
                  Storage.LoadTasks().Single(task => task.Title == "Bottom Enter time").DueDate == expectedBottomDate,
                "Enter keeps bottom time-only next-occurrence inference and persists the date");

            int countBeforeInvalid = tasks.Count;
            Add("   ", true);
            Check(tasks.Count == countBeforeInvalid, "blank titles do not add tasks");
            Add("Invalid time", true, timeText: "25:00");
            Check(tasks.Count == countBeforeInvalid && Find<TextBlock>(window, "AddError").Visibility == Visibility.Visible,
                "invalid times are rejected without adding tasks");
        }
        finally
        {
            window?.Close();
            for (int i = 0; i < paths.Length; i++) Restore(paths[i], backups[i]);
        }
    }

    static void CheckSettingsPersistence()
    {
        string path = Storage.SettingsPath;
        string legacyPath = Path.Combine(Path.GetDirectoryName(path)!, "settings.yaml");
        var previous = Backup(path);
        var previousLegacy = Backup(legacyPath);
        try
        {
            Restore(path, null);
            File.WriteAllText(legacyPath, "backgroundColor: '#AABBCC'\nopacity: 0.8\n");
            var migrated = Storage.LoadSettings();
            Check(migrated.BackgroundColor == "#AABBCC" && Math.Abs(migrated.Opacity - 0.8) < 0.001 &&
                  File.Exists(path) && !File.Exists(legacyPath), "legacy settings.yaml migrates to _settings.yaml");

            File.WriteAllText(path, "backgroundColor: '#AABBCC'\nopacity: 0.8\n");
            var legacy = Storage.LoadSettings();
            Check(legacy.ItemDeleteRetentionSeconds == 5 && legacy.MaxItemsToDisplay == 10 && !legacy.BoldHighPriority && legacy.DetailsAutoSaveIntervalSeconds == 60,
                "settings missing new keys use backward-compatible defaults");

            var saved = new AppearanceSettings
            {
                ItemDeleteRetentionSeconds = 0,
                MaxItemsToDisplay = 37,
                DetailsAutoSaveIntervalSeconds = 3600,
                BoldHighPriority = true
            };
            Storage.SaveSettings(saved);
            var loaded = Storage.LoadSettings();
            Check(loaded.ItemDeleteRetentionSeconds == 0 && loaded.MaxItemsToDisplay == 37 && loaded.BoldHighPriority && loaded.DetailsAutoSaveIntervalSeconds == 3600,
                "settings survive YAML save and load");
            saved.DetailsAutoSaveIntervalSeconds = 0;
            Storage.SaveSettings(saved);
            Check(Storage.LoadSettings().DetailsAutoSaveIntervalSeconds == 0 && File.ReadAllText(path).Contains("detailsAutoSaveIntervalSeconds: 0"),
                "disabled autosave persists with the camelCase settings key");
            File.WriteAllText(path, "detailsAutoSaveIntervalSeconds: -10\n");
            Check(Storage.LoadSettings().DetailsAutoSaveIntervalSeconds == 0, "negative YAML autosave intervals clamp to zero");
            File.WriteAllText(path, "detailsAutoSaveIntervalSeconds: 9999\n");
            Check(Storage.LoadSettings().DetailsAutoSaveIntervalSeconds == 3600, "excessive YAML autosave intervals clamp to one hour");
            Check(Storage.LoadSettings().ZoomPercent == 100, "settings missing zoom default to 100%");
            Storage.SaveSettings(new AppearanceSettings { ZoomPercent = 140 });
            Check(Storage.LoadSettings().ZoomPercent == 140 && File.ReadAllText(path).Contains("zoomPercent: 140"), "zoom persists with the camelCase settings key");
            File.WriteAllText(path, "zoomPercent: 237\n");
            Check(Storage.LoadSettings().ZoomPercent == 150, "out-of-range YAML zoom clamps to 150");
        }
        finally
        {
            Restore(path, previous);
            Restore(legacyPath, previousLegacy);
        }
    }

    static void CheckSettingsDialog()
    {
        var original = new AppearanceSettings
        {
            ItemDeleteRetentionSeconds = 8,
            MaxItemsToDisplay = 20,
            DetailsAutoSaveIntervalSeconds = 120,
            ZoomPercent = 150
        };
        int previews = 0;
        var dialog = new SettingsWindow(original, _ => previews++);
        Check(!ReferenceEquals(original, dialog.Settings), "dialog edits a copied settings object");
        Check(dialog.Settings.ItemDeleteRetentionSeconds == 8 && dialog.Settings.MaxItemsToDisplay == 20 && dialog.Settings.DetailsAutoSaveIntervalSeconds == 120,
            "dialog copies the configured values");
        Check(Find<Button>(dialog, "SaveButton").IsEnabled, "valid settings enable Save");

        var retention = Find<TextBox>(dialog, "DeleteRetentionSeconds");
        var maxItems = Find<TextBox>(dialog, "MaxItemsToDisplay");
        retention.Text = "-1";
        Check(!Find<Button>(dialog, "SaveButton").IsEnabled, "negative retention disables Save");
        maxItems.Text = "101";
        Check(!Find<Button>(dialog, "SaveButton").IsEnabled, "out-of-range display limit disables Save");
        retention.Text = "0";
        Check(!Find<Button>(dialog, "SaveButton").IsEnabled, "all numeric fields must be valid before Save is enabled");
        maxItems.Text = "100";
        Check(Find<Button>(dialog, "SaveButton").IsEnabled, "boundary values are accepted");
        Check(dialog.Settings.ItemDeleteRetentionSeconds == 0 && dialog.Settings.MaxItemsToDisplay == 100,
            "valid numeric changes update the dialog settings");
        var autoSaveInterval = Find<TextBox>(dialog, "DetailsAutoSaveIntervalSeconds");
        foreach (var invalid in new[] { "", "abc", "1.5", "-1", "3601" })
        {
            autoSaveInterval.Text = invalid;
            Check(!Find<Button>(dialog, "SaveButton").IsEnabled && Find<TextBlock>(dialog, "AutoSaveIntervalError").Visibility == Visibility.Visible,
                $"invalid autosave interval '{invalid}' shows an error and disables Save");
            Check(dialog.Settings.DetailsAutoSaveIntervalSeconds == 120, "invalid intervals do not change the last valid setting");
        }
        foreach (var valid in new[] { 0, 1, 3600 })
        {
            autoSaveInterval.Text = valid.ToString();
            Check(Find<Button>(dialog, "SaveButton").IsEnabled && dialog.Settings.DetailsAutoSaveIntervalSeconds == valid &&
                  Find<TextBlock>(dialog, "AutoSaveIntervalError").Visibility == Visibility.Collapsed, "valid autosave boundaries update settings and clear validation");
        }

        Find<CheckBox>(dialog, "BoldHighPriority").IsChecked = true;
        Check(dialog.Settings.BoldHighPriority && previews > 0, "bold preference updates and previews");
        Find<TextBox>(dialog, "HexColor").Text = "#GGGGGG";
        Check(!Find<Button>(dialog, "SaveButton").IsEnabled, "invalid color disables Save");
        Find<TextBox>(dialog, "HexColor").Text = "#112233";
        Check(Find<Button>(dialog, "SaveButton").IsEnabled, "valid color restores Save when numeric fields are valid");

        var zoom = Find<Slider>(dialog, "ZoomSlider");
        Check(zoom.Minimum == 50 && zoom.Maximum == 150 && zoom.Value == 150, "zoom slider spans 50-150 and shows the configured zoom");
        Check(Find<Grid>(dialog, "RootGrid").LayoutTransform == System.Windows.Media.Transform.Identity && dialog.Width == 760,
            "settings window ignores the configured zoom");
        int previewsBeforeZoom = previews;
        zoom.Value = 50;
        Check(dialog.Settings.ZoomPercent == 50 && previews > previewsBeforeZoom, "choosing a zoom updates and previews it");
        Check(Find<Grid>(dialog, "RootGrid").LayoutTransform == System.Windows.Media.Transform.Identity && dialog.Width == 760,
            "settings window stays at 100% while previewing zoom");
        zoom.Value = 87;
        Check(dialog.Settings.ZoomPercent == 87, "any whole zoom percentage can be chosen");
        zoom.Value = 50;
        dialog.Show();
        PumpDispatcher(TimeSpan.FromMilliseconds(200));
        double halfZoomHeight = dialog.ActualHeight;
        zoom.Value = 100;
        PumpDispatcher(TimeSpan.FromMilliseconds(200));
        Check(Math.Abs(dialog.ActualHeight - halfZoomHeight) < 1, $"settings window height ignores zoom changes ({halfZoomHeight} -> {dialog.ActualHeight})");
        var settingsScroll = (ScrollViewer)dialog.Content;
        Check(settingsScroll.ExtentWidth <= settingsScroll.ViewportWidth + 1, $"settings content wraps to the window width ({settingsScroll.ExtentWidth} vs {settingsScroll.ViewportWidth})");

        Find<Button>(dialog, "ResetButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(dialog.Settings.ItemDeleteRetentionSeconds == 5 && dialog.Settings.MaxItemsToDisplay == 10 &&
              !dialog.Settings.BoldHighPriority && dialog.Settings.DetailsAutoSaveIntervalSeconds == 60 && autoSaveInterval.Text == "60" &&
              dialog.Settings.ZoomPercent == 100 && zoom.Value == 100, "Reset all restores the new defaults");
        Check(original.ItemDeleteRetentionSeconds == 8 && original.MaxItemsToDisplay == 20 && original.DetailsAutoSaveIntervalSeconds == 120 &&
              original.ZoomPercent == 150, "dialog edits do not mutate the original settings");
        dialog.Close();

        var recent = new List<string>();
        foreach (var c in new[] { "#111111", "#222222", "#333333", "#444444", "#555555", "#666666", "#333333" })
            recent = ColorHelper.Remember(recent, c);
        Check(string.Join(",", recent) == "#333333,#666666,#555555,#444444", "recent colors keep 4 unique, most recent first");

        var recentDialog = new SettingsWindow(new AppearanceSettings { BackgroundColor = "#102030", RecentColors = new() { "#FFFFFF", "#000000" } }, _ => { });
        var recentPanel = Find<Grid>(recentDialog, "RecentColorsPanel");
        var boxes = recentPanel.Children.OfType<Border>().ToList();
        var firstText = (TextBox)boxes[0].Child;
        var secondText = (TextBox)boxes[1].Child;
        Check(boxes.Count == 2 && firstText.Text == "#FFFFFF" && ((System.Windows.Media.SolidColorBrush)boxes[0].Background).Color == System.Windows.Media.Colors.White &&
              ((System.Windows.Media.SolidColorBrush)secondText.Foreground).Color == System.Windows.Media.Colors.White, "recent color boxes show text, background and contrasting foreground");
        boxes[1].RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
            { RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent });
        Check(recentDialog.Settings.BackgroundColor == "#000000", "clicking a recent color box applies it");
        recentDialog.Close();
    }

    static void CheckTaskRenderingAndTimers()
    {
        var paths = new[] { Storage.SettingsPath, Storage.TasksPath };
        var previousFiles = paths.Select(Backup).ToArray();
        MainWindow? window = null;
        try
        {
            Storage.SaveSettings(new AppearanceSettings { MaxItemsToDisplay = 2 });
            Storage.SaveTasks(Array.Empty<TaskItem>());
            window = new MainWindow(enableGoogle: false);

            var displayedVersion = Find<TextBlock>(window, "VersionText").Text;
            var assemblyVersion = typeof(MainWindow).Assembly.GetName().Version;
            Check(assemblyVersion is not null && displayedVersion == assemblyVersion.ToString(3) &&
                  displayedVersion.Split('.').Length == 3 && displayedVersion.Split('.').All(part => int.TryParse(part, out _)),
                "main header displays the three-part app assembly version");

            var tasks = (ObservableCollection<TaskItem>)typeof(MainWindow)
                .GetField("_tasks", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            var attach = typeof(MainWindow).GetMethod("Attach", BindingFlags.Instance | BindingFlags.NonPublic)!;
            for (int i = 0; i < 4; i++) attach.Invoke(window, new object[] { new TaskItem { Title = $"Task {i}" }, false });

            var preview = new AppearanceSettings { MaxItemsToDisplay = 2, ItemDeleteRetentionSeconds = 30, BoldHighPriority = true };
            ApplySettings(window, preview);
            Check(Find<ListBox>(window, "TaskList").Height == 48, "display count preview controls the visible list height");
            Check((FontWeight)window.Resources["HighPriorityFontWeight"] == FontWeights.Bold,
                "bold preference previews the high-priority font weight");
            CheckPriorityTemplate(window);
            CheckDueTodayButton(window);

            preview.MaxItemsToDisplay = 1;
            preview.BoldHighPriority = false;
            ApplySettings(window, preview);
            Check(Find<ListBox>(window, "TaskList").Height == 24, "minimum list display limit is reflected in its height");
            Check((FontWeight)window.Resources["HighPriorityFontWeight"] == FontWeights.Normal,
                "disabling bold previews the normal font weight");

            preview.ZoomPercent = 50;
            ApplySettings(window, preview);
            Check(Find<DockPanel>(window, "RootDock").LayoutTransform is System.Windows.Media.ScaleTransform { ScaleX: 0.5, ScaleY: 0.5 } &&
                  window.Width == 400 && window.MinWidth == 160, "zoom scales the main window content and width");
            Check(Find<ListBox>(window, "TaskList").Height == 24, "zoom keeps list height in unscaled row units");
            preview.ZoomPercent = 100;
            ApplySettings(window, preview);
            Check(window.Width == 800 && window.MinWidth == 320, "returning to 100% restores the original width");
            window.Show();
            var rootDock = Find<DockPanel>(window, "RootDock");
            foreach (var zoomPercent in new[] { 150, 50, 130, 100 })
            {
                preview.ZoomPercent = zoomPercent;
                ApplySettings(window, preview);
                PumpDispatcher(TimeSpan.FromMilliseconds(200));
                double expected = rootDock.ActualHeight * zoomPercent / 100 + window.BorderThickness.Top + window.BorderThickness.Bottom;
                Check(Math.Abs(window.ActualHeight - expected) < 2, $"main window height follows {zoomPercent}% zoom ({window.ActualHeight} vs {expected})");
                Check(Math.Abs(window.ActualWidth - Math.Min(8 * zoomPercent, SystemParameters.WorkArea.Width)) < 2, $"main window width follows {zoomPercent}% zoom ({window.ActualWidth})");
            }

            var syncButton = Find<Button>(window, "SyncButton");
            foreach (var (background, expected) in new[] { ("#202020", Colors.White), ("#F9EDB5", Color.FromRgb(53, 50, 37)) })
            {
                preview.BackgroundColor = background;
                ApplySettings(window, preview);
                Check(syncButton.Foreground is SolidColorBrush { Color: var c } && c == expected, $"header icons contrast with {background} background");
            }

            var undo = new TaskItem { Title = "Undo completion" };
            attach.Invoke(window, new object[] { undo, false });
            undo.IsDone = true;
            var timer = undo.RemoveTimer;
            Check(timer?.Interval == TimeSpan.FromSeconds(30), "completion timer uses the configured retention");
            undo.IsDone = false;
            Check(undo.RemoveTimer == null && timer is { IsEnabled: false }, "undo stops the pending deletion timer");

            var expiring = new TaskItem { Title = "Expired completion" };
            attach.Invoke(window, new object[] { expiring, false });
            ApplySettings(window, new AppearanceSettings { ItemDeleteRetentionSeconds = 1, MaxItemsToDisplay = 10 });
            expiring.IsDone = true;
            PumpDispatcher(TimeSpan.FromSeconds(3));
            Check(!tasks.Contains(expiring), "completed task is removed when its retention expires");
        }
        finally
        {
            window?.Close();
            for (int i = 0; i < paths.Length; i++) Restore(paths[i], previousFiles[i]);
        }
    }

    static void ApplySettings(MainWindow window, AppearanceSettings settings) =>
        typeof(MainWindow).GetMethod("ApplyAppearance", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, new object[] { settings });

    static void CheckDetailsSaving()
    {
        var now = DateTimeOffset.UtcNow;
        var writes = new List<string>();
        var session = new DetailsSaveSession("", writes.Add, () => now);
        session.Save(true);
        Check(writes.Count == 0, "untouched notes do not save");
        session.Edit("First\nŻółć ☁");
        session.Save();
        Check(writes.Count == 1, "first edit saves immediately");
        for (int i = 0; i < 59; i++)
        {
            now = now.AddSeconds(1);
            session.Edit($"Text {i}");
            session.Save();
        }
        Check(writes.Count == 1 && session.IsDirty, "continuous edits are throttled");
        now = now.AddSeconds(1);
        session.Save();
        Check(writes.Count == 2 && writes[^1] == "Text 58", "pending text saves at minute boundary");
        session.Edit("Close");
        session.Save(true);
        Check(writes[^1] == "Close", "closing bypasses throttle");
        session.Edit("Reopened");
        session.Save();
        Check(session.IsDirty && writes.Count == 3, "same session retains throttle across reopen");
        session.Discard();
        session.Save(true);
        Check(writes.Count == 3, "discarded sessions cannot recreate deleted notes");

        var failing = new DetailsSaveSession("", _ => throw new IOException("Test failure"), () => now);
        failing.Edit("Keep me");
        try { failing.Save(true); } catch (IOException) { }
        Check(failing.IsDirty && failing.Text == "Keep me", "failed writes retain unsaved text");
    }

    static void CheckTaskStorageMigration()
    {
        var root = Path.Combine(Path.GetTempPath(), "StickyTodo-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "tasks.yaml"), "[]");
            File.WriteAllText(Path.Combine(root, "task-archive.yaml"), "[]");
            Storage.InitializeTaskStorage(root);
            Check(!File.Exists(Path.Combine(root, "tasks.yaml")) && File.Exists(Path.Combine(root, "tasks", "tasks.yaml")), "legacy tasks move to subfolder");
            Check(File.ReadAllText(Path.Combine(root, "task-archive.yaml")) == "[]" &&
                  !File.Exists(Path.Combine(root, "tasks", "task-archive.yaml")), "legacy archive is left in place");
            Storage.InitializeTaskStorage(root);
            File.WriteAllText(Path.Combine(root, "tasks.yaml"), "legacy");
            bool conflict = false;
            try { Storage.InitializeTaskStorage(root); } catch (IOException) { conflict = true; }
            Check(conflict && File.ReadAllText(Path.Combine(root, "tasks.yaml")) == "legacy" && File.ReadAllText(Path.Combine(root, "tasks", "tasks.yaml")) == "[]", "migration conflicts preserve both files");
        }
        finally { Directory.Delete(root, true); }
    }

    static void CheckDetailsFileFailures()
    {
        var id = Guid.NewGuid();
        var path = Storage.DetailsPath(id);
        try
        {
            Storage.SaveDetails(id, "Original\nŻółć ☁");
            using (var locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                bool readFailed = false, deleteFailed = false, saveFailed = false;
                try { Storage.LoadDetails(id); } catch (IOException) { readFailed = true; }
                try { Storage.DeleteDetails(id); } catch (IOException) { deleteFailed = true; }
                var session = new DetailsSaveSession("Original\nŻółć ☁", text => Storage.SaveDetails(id, text));
                session.Edit("Pending replacement");
                try { session.Save(true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { saveFailed = true; }
                Check(readFailed && deleteFailed && saveFailed && session.IsDirty, "locked files surface failures and preserve pending text");
            }
            Check(Storage.LoadDetails(id) == "Original\nŻółć ☁", "failed replacement preserves the original file");
            Storage.SaveDetails(id, "");
            Check(File.Exists(path) && Storage.LoadDetails(id) == "", "clearing details persists an empty file");
        }
        finally
        {
            Storage.DeleteDetails(id);
            File.Delete(path + ".tmp");
        }
    }

    static void CheckDetailsWindows()
    {
        var paths = new[] { Storage.TasksPath, Storage.SettingsPath };
        var backups = paths.Select(Backup).ToArray();
        var noteIds = new List<Guid>();
        MainWindow? main = null;
        try
        {
            File.WriteAllText(Storage.TasksPath, "- title: Same\n- title: Same\n");
            var loaded = Storage.LoadTasks();
            noteIds.AddRange(loaded.Select(t => t.Id));
            Check(loaded[0].Id != loaded[1].Id && loaded.All(t => t.Id != Guid.Empty), "legacy tasks receive distinct IDs");
            Check(Storage.LoadTasks().Select(t => t.Id).SequenceEqual(loaded.Select(t => t.Id)), "assigned IDs are persisted");
            loaded[0].Title = "Renamed";
            Storage.SaveDetails(loaded[0].Id, "Unicode Żółć ☁\nSecond line");
            Storage.SaveTasks(loaded.AsEnumerable().Reverse());
            Check(Storage.LoadTasks()[1].Id == loaded[0].Id && Storage.LoadDetails(loaded[0].Id).Contains("Second line"), "rename and reorder preserve details");
            main = new MainWindow(enableGoogle: false);
            main.Show();
            var tasks = (ObservableCollection<TaskItem>)typeof(MainWindow).GetField("_tasks", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(main)!;
            var open = typeof(MainWindow).GetMethod("OpenDetails", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var windows = (Dictionary<Guid, DetailsWindow>)typeof(MainWindow).GetField("_detailsWindows", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(main)!;
            var task = tasks[0];
            open.Invoke(main, new object[] { task });
            var note = windows[task.Id];
            Check(note.ResizeMode == ResizeMode.CanResize && note.MinWidth == 320 && note.MinHeight >= 100 && note.MinHeight < note.Height,
                  "combined notes support resizing with room for the list and the editor");
            open.Invoke(main, new object[] { task });
            Check(windows.Count == 0 && !note.IsVisible, "clicking the same task again closes its window");
            open.Invoke(main, new object[] { task });
            note = windows[task.Id];
            open.Invoke(main, new object[] { tasks[1] });
            Check(windows.Count == 2, "different tasks can have notes open simultaneously");
            windows[tasks[1].Id].Close();
            task.Title = "Live title";
            Check(note.Title == "Live title", "note title follows task title");
            var editor = Find<TextBox>(note, "Editor");
            editor.Text = "First edit";
            editor.Text = "Pending edit\nŻółć";
            Check(Storage.LoadDetails(task.Id) == "First edit", "window throttles subsequent edits");
            note.Close();
            Check(Storage.LoadDetails(task.Id) == "Pending edit\nŻółć" && windows.Count == 0, "note close flushes pending text and unregisters window");
            open.Invoke(main, new object[] { task });
            editor = Find<TextBox>(windows[task.Id], "Editor");
            editor.Text = "Escape edit";
            editor.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(editor)!, 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            Check(Storage.LoadDetails(task.Id) == "Escape edit" && windows.Count == 0, "Escape closes the note and flushes pending text");
            open.Invoke(main, new object[] { task });
            note = windows[task.Id];
            ApplySettings(main, new AppearanceSettings { Opacity = 0.8 });
            Check(note.Opacity == 0.8 && note.Background == main.Background, "notes follow appearance changes");
            Find<TextBox>(note, "Editor").Text = "Shutdown save";
            task.IsDone = true;
            task.IsDone = false;
            Check(File.Exists(Storage.DetailsPath(task.Id)), "undo retains the details file");
            main.Close();
            Check(Storage.LoadDetails(task.Id) == "Shutdown save", "application close flushes notes");
            main = new MainWindow(enableGoogle: false);
            main.Show();
            windows = (Dictionary<Guid, DetailsWindow>)typeof(MainWindow).GetField("_detailsWindows", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(main)!;
            Check(windows.Count == 0, "notes are not reopened automatically on startup");
            tasks = (ObservableCollection<TaskItem>)typeof(MainWindow).GetField("_tasks", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(main)!;
            task = tasks.Single(t => t.Id == task.Id);
            open.Invoke(main, new object[] { task });
            Find<TextBox>(windows[task.Id], "Editor").Text = "Immediate first edit";
            Find<TextBox>(windows[task.Id], "Editor").Text = "Pending at completion";
            task.IsDone = true;
            main.Close();
            Check(!File.Exists(Storage.DetailsPath(task.Id)), "final completion removes details even with an open note");
        }
        finally
        {
            main?.Close();
            foreach (var id in noteIds) Storage.DeleteDetails(id);
            for (int i = 0; i < paths.Length; i++) Restore(paths[i], backups[i]);
        }
    }

    static void CheckPriorityTemplate(MainWindow window)
    {
        var template = (DataTemplate)Find<TaskListControl>(window, "TaskView").FindResource("TaskTemplate");
        var root = (FrameworkElement)template.LoadContent();
        var taskGrid = (Grid)root;
        var detailsButton = (Button)root.FindName("DetailsButton")!;
        var titleHost = (Grid)root.FindName("TaskTitleHost")!;
        var dueColumn = taskGrid.ColumnDefinitions[Grid.GetColumn((Grid)root.FindName("DueHost")!)];
        var title = (TextBlock)root.FindName("TaskTitle")!;
        Check(Grid.GetColumn(detailsButton) < Grid.GetColumn(titleHost),
            "details button appears before the task title");
        Check(taskGrid.ColumnDefinitions[Grid.GetColumn(titleHost)].Width == new GridLength(1, GridUnitType.Star),
            "task title retains the flexible column");
        var highTrigger = title.Style.Triggers.OfType<DataTrigger>().Single(trigger =>
            trigger.Binding is Binding binding && binding.Path?.Path == nameof(TaskItem.IsHigh));
        Check(string.Equals(highTrigger.Value?.ToString(), "True", StringComparison.OrdinalIgnoreCase) && highTrigger.Setters.OfType<Setter>().Any(setter => setter.Property == TextBlock.FontWeightProperty),
            "high-priority titles have a conditional font-weight setter");
        Check(dueColumn.Width == GridLength.Auto && dueColumn.MinWidth == 0,
            "due column sizes to its content without a wide minimum");
    }

    static void CheckDueTodayButton(MainWindow window)
    {
        var template = (DataTemplate)Find<TaskListControl>(window, "TaskView").FindResource("TaskTemplate");
        var root = (FrameworkElement)template.LoadContent();
        Check(Find<Button>(root, "DueTodayButton").Content?.ToString() == "Today",
            "existing task date picker includes a Today button");

        var task = new TaskItem { Title = "Today button" };
        task.EditDate = DateTime.Today.AddDays(2);
        task.EditHour = 14;
        task.EditMinute = 35;
        task.IsEditingDue = true;
        var todayButton = Find<Button>(root, "DueTodayButton");
        todayButton.DataContext = task;
        todayButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(task.EditDate == DateTime.Today && task.EditHour == 14 && task.EditMinute == 35 && !task.IsEditingDue,
            "Today changes the picker date, preserves the selected time, and closes the picker");
    }

    static void PumpDispatcher(TimeSpan timeout)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = timeout };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    static T Find<T>(FrameworkElement element, string name) where T : class =>
        (element.FindName(name) ?? (element.FindName("TaskView") as FrameworkElement)?.FindName(name) ?? (element.FindName("ChildView") as FrameworkElement)?.FindName(name)) as T ?? throw new InvalidOperationException($"Could not find {name}.");

    static byte[]? Backup(string path) => File.Exists(path) ? File.ReadAllBytes(path) : null;

    static void Restore(string path, byte[]? content)
    {
        if (content == null)
        {
            if (File.Exists(path)) File.Delete(path);
        }
        else
        {
            File.WriteAllBytes(path, content);
        }
    }

    static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException($"Regression check failed: {description}");
    }
}
