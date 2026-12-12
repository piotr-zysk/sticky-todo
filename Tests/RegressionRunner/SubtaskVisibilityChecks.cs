using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using StickyTodo;

static partial class Program
{
    static void CheckSubtaskVisibility() => WithCleanStorage(() =>
    {
        var previous = Backup(Storage.SettingsPath);
        var parent = new TaskItem { Title = "Visibility parent", UpdatedAt = Baseline };
        var child = new TaskItem { Title = "Visibility child", ParentId = parent.Id, UpdatedAt = Baseline };
        parent.Children.Add(child);
        var key = parent.Id.ToString("N");
        MainWindow? main = null;
        try
        {
            File.WriteAllText(Storage.SettingsPath, $"""
                detailsAutoSaveIntervalSeconds: 0
                taskWindowSubtaskVisibility:
                  {parent.Id:D}: false
                  {child.Id:N}: true
                  invalid-id: false
                  {Guid.Empty:N}: false
                """);
            var settings = Storage.LoadSettings();
            Check(settings.TaskWindowSubtaskVisibility.Count == 1 && !settings.TaskWindowSubtaskVisibility[key],
                "list visibility normalizes GUIDs and stores only valid hidden entries");
            var copy = settings.Copy();
            copy.TaskWindowSubtaskVisibility.Clear();
            Check(settings.TaskWindowSubtaskVisibility.ContainsKey(key), "list visibility settings are deep copied");
            var dialog = new SettingsWindow(settings, _ => { });
            try
            {
                Invoke<object?>(dialog, "Reset_Click", dialog, new RoutedEventArgs());
                Check(dialog.Settings.TaskWindowSubtaskVisibility.ContainsKey(key), "Reset all preserves list visibility");
            }
            finally { dialog.Close(); }
            Check(Storage.LoadSettings().TaskWindowSubtaskVisibility.ContainsKey(key), "cancelling settings preserves list visibility");

            Storage.SaveTasks(new[] { parent });
            main = new MainWindow(enableGoogle: false);
            main.Show();
            var root = MainTasks(main).Single();
            Invoke<object?>(main, "OpenDetails", root);
            Invoke<object?>(main, "OpenDetails", root.Children.Single());
            var note = Notes(main)[parent.Id];
            var childNote = Notes(main)[child.Id];
            var view = Find<TaskListControl>(note, "ChildView");
            var count = Find<TextBlock>(note, "SubtasksCount");
            var toggle = Find<Button>(note, "SubtasksButton");
            Check(!view.IsVisible && count.IsVisible && count.Text == "1" &&
                  Find<TaskListControl>(childNote, "ChildView").IsVisible, "list visibility is independent per task and defaults visible");
            var originalYaml = File.ReadAllText(Storage.TasksPath);
            var editor = Find<TextBox>(note, "Editor");
            editor.Text = "Unsaved visibility notes";
            PumpDispatcher(TimeSpan.FromMilliseconds(20));
            var width = note.Width;
            var textHeight = note.Height;
            for (var mode = 0; mode < 3; mode++)
            {
                Check(!view.IsVisible, "text mode leaves a hidden list hidden");
                var hiddenHeight = note.Height;
                Click(note, "SubtasksButton");
                PumpDispatcher(TimeSpan.FromMilliseconds(20));
                Check(view.IsVisible && view.ActualHeight >= 24 && Find<ListBox>(view, "TaskList").ActualHeight >= 24 &&
                      !count.IsVisible && note.Height > hiddenHeight && note.Width == width,
                    "showing the list adds row height independently in every text mode");
                Click(note, "SubtasksButton");
                PumpDispatcher(TimeSpan.FromMilliseconds(20));
                Check(!view.IsVisible && Math.Abs(note.Height - hiddenHeight) < 1,
                    "hiding the list restores its prior height in every text mode");
                if (mode == 2)
                    Check(Math.Abs(note.Height - (Find<FrameworkElement>(note, "HeaderBar").ActualHeight + 2)) < 1,
                        "both hidden panes leave exactly the header and border");
                CycleTaskWindow(note);
            }
            Check(editor.Text == "Unsaved visibility notes" && note.Height == textHeight && root.UpdatedAt == Baseline &&
                  File.ReadAllText(Storage.TasksPath) == originalYaml && !File.Exists(Storage.DetailsPath(root.Id)),
                "visibility and text switches preserve unsaved notes, dimensions, metadata, and timestamps");
            Click(note, "CopyButton");
            Check(Clipboard.GetText().Contains("- Visibility child"), "Copy includes subtasks while their list is hidden");

            Click(note, "SubtasksButton");
            CycleTaskWindow(note);
            PumpDispatcher(TimeSpan.FromMilliseconds(20));
            Check(view.ActualHeight >= 24 && Find<ListBox>(view, "TaskList").ActualHeight >= 24,
                "revealing the list and immediately switching to Markdown restores the list viewport");
            CycleTaskWindow(note);
            CycleTaskWindow(note);
            Click(note, "SubtasksButton");

            Click(note, "AddChildButton");
            PumpDispatcher(TimeSpan.FromMilliseconds(20));
            var title = Find<TextBox>(view, "NewTitle");
            Check(view.IsVisible && title.IsVisible && title.IsKeyboardFocused &&
                  !Storage.LoadSettings().TaskWindowSubtaskVisibility.ContainsKey(key), "plus reveals, remembers, and focuses the add form");
            title.Text = "Unfinished draft";
            Click(note, "SubtasksButton");
            Check(!view.IsVisible && toggle.IsKeyboardFocused, "hiding the list also hides its add form and restores header focus");
            Click(note, "AddChildButton");
            Check(title.IsVisible && title.Text == "Unfinished draft" && title.IsKeyboardFocused,
                "plus restores an already-open draft rather than toggling it closed");
            Click(note, "AddChildButton");
            Click(note, "SubtasksButton");
            CycleTaskWindow(note);
            CycleTaskWindow(note);
            var typed = new TextCompositionEventArgs(Keyboard.PrimaryDevice,
                new TextComposition(InputManager.Current, toggle, "N"))
            {
                RoutedEvent = TextCompositionManager.PreviewTextInputEvent
            };
            toggle.Focus();
            toggle.RaiseEvent(typed);
            Check(typed.Handled && view.IsVisible && title.IsVisible && title.Text == "N",
                "typing in a header-only window reveals the list and seeds the add form");
            Click(note, "AddChildButton");
            Click(note, "SubtasksButton");

            var stored = File.ReadAllText(Storage.SettingsPath);
            using (var locked = new FileStream(Storage.SettingsPath, FileMode.Open, FileAccess.Read, FileShare.None))
                ExpectFailure<TargetInvocationException>(() => Invoke<object?>(main, "SaveTaskWindowSubtaskVisibility", parent.Id, true),
                    "list visibility write fails while settings are locked");
            Check(!view.IsVisible && File.ReadAllText(Storage.SettingsPath) == stored, "failed preference save preserves stored and visible state");
            note.IsSyncing = true;
            Click(note, "SubtasksButton");
            Click(note, "AddChildButton");
            Check(!view.IsVisible, "sync guards visibility and add actions");
            note.IsSyncing = false;

            note.Close();
            Invoke<object?>(main, "OpenDetails", root);
            Check(!Find<TaskListControl>(Notes(main)[root.Id], "ChildView").IsVisible, "hidden list survives reopening its window");
            main.Close();
            main = new MainWindow(enableGoogle: false);
            main.Show();
            root = MainTasks(main).Single();
            Invoke<object?>(main, "OpenDetails", root);
            note = Notes(main)[root.Id];
            Check(!Find<TaskListControl>(note, "ChildView").IsVisible && !Find<FrameworkElement>(note, "DetailsPane").IsVisible,
                "independent list and text visibility survive application restart");

            var moved = root.Children.Single();
            Invoke<object?>(main, "CutTask", moved);
            Invoke<object?>(main, "PasteCutTask", main, null);
            Check(Find<TextBlock>(note, "SubtasksCount").Text == "0", "moving a child out refreshes the hidden count");
            Invoke<object?>(main, "CutTask", moved);
            Click(note, "PasteButton");
            Check(Find<TextBlock>(note, "SubtasksCount").Text == "1" && !Find<TaskListControl>(note, "ChildView").IsVisible,
                "pasting into a hidden list updates its count without revealing it");
            Click(note, "SubtasksButton");
            moved.IsEditingTitle = true;
            moved.EditTitle = "Committed before hiding";
            Click(note, "SubtasksButton");
            Check(!moved.IsEditingTitle && moved.Title == "Committed before hiding" &&
                  Storage.LoadTasks().Single().Children.Single().Title == moved.Title, "hiding commits and persists an active row editor");
        }
        finally
        {
            main?.Close();
            Restore(Storage.SettingsPath, previous);
        }
        CheckSubtaskVisibilityRebinding();
    });

    static void CheckSubtaskVisibilityRebinding()
    {
        var task = new TaskItem { Title = "Count and rebind", UpdatedAt = Baseline };
        var writes = new List<string>();
        var session = new DetailsSaveSession("Source", writes.Add) { AutoSaveIntervalSeconds = 0 };
        var note = new DetailsWindow(task, session);
        try
        {
            note.Show();
            Click(note, "SubtasksButton");
            var badge = Find<TextBlock>(note, "SubtasksCount");
            Check(badge.Text == "0", "empty hidden list shows zero");
            for (var i = 1; i <= 10; i++)
            {
                task.Children.Add(new TaskItem { Title = $"Child {i}", ParentId = task.Id });
                Check(badge.Text == (i > 9 ? "9+" : i.ToString()), "hidden count updates immediately and caps at 9+");
            }
            task.Children[0].Children.Add(new TaskItem { Title = "Grandchild", ParentId = task.Children[0].Id });
            Check(badge.Text == "9+" && AutomationProperties.GetName(Find<Button>(note, "SubtasksButton")).Contains("10 subtasks"),
                "accessible count is exact and excludes nested descendants");
            task.Children[0].IsDone = true;
            Check(badge.Text == "9+", "checked children remain counted until removed");
            task.Children.RemoveAt(0);
            Check(badge.Text == "9", "removal updates the hidden badge");
            var refreshed = new TaskItem { Id = task.Id, Title = "Rebound", UpdatedAt = Baseline };
            note.RefreshTask(refreshed, "Remote");
            Check(badge.Text == "0" && !Find<TaskListControl>(note, "ChildView").IsVisible, "sync rebind preserves hidden state and refreshes count");
            refreshed.Children.Add(new TaskItem { Title = "Remote child", ParentId = refreshed.Id });
            Check(badge.Text == "1", "badge subscribes to the replacement collection");
            task.Children.Clear();
            Check(badge.Text == "1", "badge detaches from the old collection");

            CycleTaskWindow(note);
            CycleTaskWindow(note);
            foreach (var zoom in new[] { 0.5, 1.0, 1.5 })
            {
                note.ApplyAppearance(System.Windows.Media.Brushes.Black, System.Windows.Media.Brushes.Gray,
                    System.Windows.Media.Brushes.White, 1, zoom);
                PumpDispatcher(TimeSpan.FromMilliseconds(20));
                Check(Math.Abs(note.Height - (32 * zoom + 2)) < 1 && note.Height <= WindowPlacement.WorkArea(note).Height,
                    "header-only sizing respects zoom and work area");
                var header = Find<FrameworkElement>(note, "HeaderBar");
                Check(header.ActualWidth >= 7 * 30, "header buttons fit at every zoom");
            }
            Check(writes.Count == 0 && refreshed.UpdatedAt == Baseline, "visibility and rebinding cause no details writes or timestamps");
            note.Close();
            refreshed.Children.Clear();
            Check(badge.Text == "1", "closing detaches the count subscription");
        }
        finally { if (note.IsVisible) note.Close(); }
    }
}
