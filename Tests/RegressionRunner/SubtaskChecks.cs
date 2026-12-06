using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using StickyTodo;
using YamlDotNet.RepresentationModel;

static partial class Program
{
    static List<YamlMappingNode> ReadArchivedTasks(string path, Guid rootId)
    {
        using var reader = File.OpenText(path);
        var yaml = new YamlStream();
        yaml.Load(reader);
        var trees = ((YamlSequenceNode)yaml.Documents.Single().RootNode).Children.Cast<YamlMappingNode>();
        var tree = trees.Single(node => Guid.Parse(node["rootId"].ToString()) == rootId);
        return ((YamlSequenceNode)tree["tasks"]).Children.Cast<YamlMappingNode>().ToList();
    }

    static Guid ArchivedId(YamlMappingNode node) => Guid.Parse(node["task"]["id"].ToString());

    static void CheckSubtaskStorage() => WithCleanStorage(() =>
    {
        if (string.Equals(Path.GetFileNameWithoutExtension(Environment.ProcessPath), "dotnet", StringComparison.OrdinalIgnoreCase))
            Check(Path.GetDirectoryName(Storage.TasksDirectory) == Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),
                "shared-host execution stores data beside the managed app, not beside dotnet.exe");
        var root = new TaskItem { Title = "Root", UpdatedAt = Baseline };
        var child = new TaskItem { ParentId = root.Id, Title = "Private child title", UpdatedAt = Baseline.AddSeconds(1) };
        var grandchild = new TaskItem { ParentId = child.Id, Title = "Grandchild", UpdatedAt = Baseline.AddSeconds(2) };
        var sibling = new TaskItem { ParentId = root.Id, Title = "Sibling", IsHigh = true, UpdatedAt = Baseline.AddSeconds(3) };
        var moved = new TaskItem { ParentId = sibling.Id, Title = "Moved away from sibling" };
        var friday = new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.FromHours(1));
        var archivePath = Path.Combine(Storage.TasksDirectory, "task-archive-20261228.yaml");
        root.Children.Add(child);
        root.Children.Add(sibling);
        child.Children.Add(grandchild);
        sibling.Children.Add(moved);
        sibling.SetDue(new DateTime(2027, 2, 3), new TimeSpan(9, 15, 0));
        Storage.SaveTasks(new[] { root });
        Storage.SaveDetails(child.Id, "Private text");
        Storage.SaveDetails(grandchild.Id, "Nested text");
        Storage.SaveDetails(moved.Id, "Moved note");
        var loaded = Storage.LoadTasks().Single();
        Check(loaded.Id == root.Id && loaded.Children.Select(t => t.Id).SequenceEqual(new[] { child.Id, sibling.Id }) &&
              loaded.Children[0].Children.Single().Id == grandchild.Id, "recursive YAML preserves identities, parents and sibling order");
        Check(loaded.HasSubtasks && loaded.Children[0].HasDetails && loaded.Children[1].IsHigh &&
              loaded.Children[1].DueTime == new TimeSpan(9, 15, 0), "subtasks retain details, priority and due time");
        Storage.SaveTaskDetails(child, "New private text", new[] { root });
        Check(child.UpdatedAt > Baseline.AddSeconds(1) && root.UpdatedAt == Baseline &&
              TaskTree.Flatten(Storage.LoadTasks()).Single(t => t.Id == child.Id).UpdatedAt == child.UpdatedAt,
              "child text advances only its own persisted timestamp");

        var previousYaml = File.ReadAllText(Storage.TasksPath);
        using (var locked = new FileStream(Storage.DetailsPath(grandchild.Id), FileMode.Open, FileAccess.Read, FileShare.Read))
            ExpectStorageFailure(() => Storage.CompleteTask(root, new[] { root }, friday));
        Storage.InitializeTaskStorage();
        Check(File.ReadAllText(Storage.TasksPath) == previousYaml && !File.Exists(archivePath) && !File.Exists(Storage.CompletionsPath) &&
              !File.Exists(Storage.DeletionsPath) && Storage.LoadDetails(child.Id) == "New private text" &&
              Storage.LoadDetails(grandchild.Id) == "Nested text", "failed recursive completion rolls back metadata, markers and text");

        Storage.CompleteTask(child, new[] { root }, friday);
        root.Children.Remove(child);
        var snapshot = Storage.LoadSnapshot();
        Check(snapshot.Tasks.Select(t => t.Id).ToHashSet().SetEquals(new[] { root.Id, sibling.Id, moved.Id }) &&
              snapshot.Tasks.All(t => !t.CompletedAt.HasValue) && snapshot.Deletions.Count == 2,
              "completing a subtask syncs only its content-free deletion markers");
        Check(!File.Exists(Storage.DetailsPath(child.Id)) && !File.Exists(Storage.DetailsPath(grandchild.Id)) &&
              !File.ReadAllText(Storage.DeletionsPath).Contains("Private"), "deletion markers retain no task content");

        var archived = ReadArchivedTasks(archivePath, root.Id);
        Check(archived.Select(ArchivedId).SequenceEqual(new[] { root.Id, child.Id, grandchild.Id, sibling.Id, moved.Id }) &&
              archived[1]["details"].ToString() == "New private text" && archived[2]["details"].ToString() == "Nested text" &&
              archived[3]["task"]["due"].ToString() == "2027-02-03 09:15" &&
              !archived[0].Children.ContainsKey(new YamlScalarNode("removedAt")),
              "child completion saves the whole root tree, with notes, metadata and removal state");
        var originalRemoval = archived[1]["removedAt"].ToString();
        var archiveBeforeFailure = File.ReadAllText(archivePath);

        root.Title = "Updated root";
        sibling.Title = "Updated sibling";
        // Reparent within the same tree before the next capture.
        sibling.Children.Remove(moved);
        Invoke<object?>(moved, "ApplyMove", root.Id, TaskItem.NextTimestamp(moved.UpdatedAt));
        root.Children.Add(moved);
        Storage.SaveTasks(new[] { root });
        Storage.SaveDetails(sibling.Id, "Updated sibling note");

        using (var locked = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            ExpectStorageFailure(() => Storage.CompleteTask(sibling, new[] { root }, friday.AddDays(1)));
        Check(File.ReadAllText(archivePath) == archiveBeforeFailure &&
              Storage.LoadTasks().Single().Children.Any(t => t.Id == sibling.Id) &&
              Storage.LoadDetails(sibling.Id) == "Updated sibling note",
              "an unwritable weekly archive leaves the active tree and prior archive intact");

        Storage.CompleteTask(sibling, new[] { root }, friday.AddDays(1));
        root.Children.Remove(sibling);
        Storage.CompleteTask(root, new[] { root }, friday.AddDays(2));
        snapshot = Storage.LoadSnapshot();
        Check(snapshot.Tasks.Count == 1 && snapshot.Tasks[0].Id == root.Id && snapshot.Tasks[0].CompletedAt.HasValue &&
              snapshot.Tasks[0].Details == "" && snapshot.Deletions.Count == 4 && Storage.LoadTasks().Count == 0,
              "only the completed root record and content-free child markers are available to sync");
        archived = ReadArchivedTasks(archivePath, root.Id);
        Check(archived.Select(ArchivedId).SequenceEqual(new[] { root.Id, moved.Id, sibling.Id, child.Id, grandchild.Id }) &&
              archived[0]["task"]["title"].ToString() == "Updated root" &&
              Guid.Parse(archived[1]["task"]["parentId"].ToString()) == root.Id &&
              archived[1]["details"].ToString() == "Moved note" && archived[2]["details"].ToString() == "Updated sibling note" &&
              archived[2]["task"]["title"].ToString() == "Updated sibling" &&
              archived[3]["removedAt"].ToString() == originalRemoval,
              "weekly merge refreshes present tasks and keeps previously removed descendants and their notes");

        var sundayArchive = File.ReadAllText(archivePath);
        var mondayTask = new TaskItem { Title = "Monday task" };
        Storage.SaveTasks(new[] { mondayTask });
        Storage.CompleteTask(mondayTask, new[] { mondayTask }, friday.AddDays(3));
        Check(File.ReadAllText(archivePath) == sundayArchive &&
              ReadArchivedTasks(Path.Combine(Storage.TasksDirectory, "task-archive-20270104.yaml"), mondayTask.Id).Count == 1,
              "Monday starts a new weekly file and leaves the previous file unchanged");

        var restoredRoot = Record(root.Id, "Restored root", 10);
        restoredRoot.UpdatedAt = TaskItem.NextTimestamp(snapshot.Tasks[0].UpdatedAt);
        var remote = Snapshot(restoredRoot);
        remote.Deletions = snapshot.Deletions;
        Storage.ApplySnapshot(remote);
        loaded = Storage.LoadTasks().Single();
        Check(!loaded.HasSubtasks && loaded.Children.Count == 0 && !File.ReadAllText(Storage.TasksPath).Contains("children"),
              "an empty child collection has no persisted list representation");
    });

    static void CheckTaskMoves() => WithCleanStorage(() =>
    {
        var settings = Backup(Storage.SettingsPath);
        MainWindow? main = null;
        try
        {
            Storage.SaveSettings(new AppearanceSettings { DetailsAutoSaveIntervalSeconds = 0 });
            var task = new TaskItem { Title = "Move me", UpdatedAt = Baseline };
            var child = new TaskItem { Title = "Child", ParentId = task.Id, UpdatedAt = Baseline };
            var sibling = new TaskItem { Title = "Sibling", ParentId = task.Id, UpdatedAt = Baseline };
            var target = new TaskItem { Title = "Destination", UpdatedAt = Baseline };
            var existing = new TaskItem { Title = "Existing", ParentId = target.Id, UpdatedAt = Baseline };
            task.Children.Add(child);
            task.Children.Add(sibling);
            target.Children.Add(existing);
            Storage.SaveTasks(new[] { task, target });
            Storage.SaveDetails(child.Id, "Saved note");
            var beforeMove = Storage.LoadSnapshot();
            main = new MainWindow(enableGoogle: false);
            main.Show();
            var roots = MainTasks(main);
            task = roots[0];
            target = roots[1];
            child = task.Children[0];
            existing = target.Children[0];
            Invoke<object?>(main, "OpenDetails", task);
            Invoke<object?>(main, "OpenDetails", child);
            var taskWindow = Notes(main)[task.Id];
            var childWindow = Notes(main)[child.Id];
            var editor = Find<TextBox>(childWindow, "Editor");
            editor.Text = "Pending note";
            var mainPaste = Find<Button>(main, "PasteButton");
            var taskPaste = Find<Button>(taskWindow, "PasteButton");
            var childPaste = Find<Button>(childWindow, "PasteButton");
            Check(mainPaste.Visibility == Visibility.Collapsed, "Paste starts hidden");

            void Cut(Window window, TaskItem item)
            {
                var list = Find<ListBox>(window, "TaskList");
                list.UpdateLayout();
                var row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(item);
                var menu = row.ContextMenu;
                menu.PlacementTarget = row;
                menu.IsOpen = true;
                PumpDispatcher(TimeSpan.FromMilliseconds(40));
                try
                {
                    var cut = (MenuItem)menu.Items[0];
                    Check(Equals(cut.Header, "Cut (to move)") && cut.IsEnabled,
                          "the row context menu offers Cut for an active task");
                    cut.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                }
                finally { menu.IsOpen = false; }
            }

            Cut(main, task);
            Check(roots.SequenceEqual(new[] { task, target }) && mainPaste.IsEnabled &&
                  taskPaste.IsVisible && childPaste.IsVisible && !taskPaste.IsEnabled && !childPaste.IsEnabled,
                  "cut leaves the task in place and shows Paste while blocking cyclic moves");
            childPaste.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(roots[0] == task && mainPaste.IsVisible, "a cyclic paste leaves the remembered task available");
            Invoke<object?>(main, "OpenDetails", target);
            var targetWindow = Notes(main)[target.Id];
            var targetPaste = Find<Button>(targetWindow, "PasteButton");
            Check(targetPaste.IsVisible && targetPaste.IsEnabled, "windows opened after Cut can paste");
            targetPaste.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(roots.SequenceEqual(new[] { target }) && target.Children.SequenceEqual(new[] { existing, task }) &&
                  task.ParentId == target.Id && task.UpdatedAt > Baseline && child.ParentId == task.Id && child.UpdatedAt == Baseline,
                  "paste appends the same subtree and timestamps the changed parent");
            Check(mainPaste.Visibility == Visibility.Collapsed && taskPaste.Visibility == Visibility.Collapsed &&
                  childPaste.Visibility == Visibility.Collapsed && targetPaste.Visibility == Visibility.Collapsed &&
                  ReferenceEquals(Notes(main)[child.Id], childWindow) && editor.Text == "Pending note",
                  "all Paste buttons disappear and the open descendant keeps its pending text");
            var saved = Storage.LoadTasks().Single();
            Check(saved.Children.Select(t => t.Id).SequenceEqual(new[] { existing.Id, task.Id }) &&
                  saved.Children[1].Children.Select(t => t.Id).SequenceEqual(new[] { child.Id, sibling.Id }) &&
                  Storage.LoadDetails(child.Id) == "Saved note", "disk retains destination order, descendants and saved details");
            var merged = TaskMerge.Merge(beforeMove, Storage.LoadSnapshot());
            Check(merged.Tasks.Single(t => t.Id == task.Id).ParentId == target.Id &&
                  merged.Tasks.Single(t => t.Id == child.Id).ParentId == task.Id,
                  "the changed parent wins against an older sync snapshot");

            Cut(targetWindow, existing);
            targetPaste.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(target.Children.SequenceEqual(new[] { task, existing }) && existing.UpdatedAt == Baseline &&
                  Storage.LoadTasks().Single().Children.Last().Id == existing.Id, "same-list paste persists local sibling order");
            Cut(targetWindow, task);
            mainPaste.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(roots.SequenceEqual(new[] { target, task }) && task.ParentId == null && task.Children[0] == child,
                  "the main header moves a subtask back to the bottom of the root list");
            target.SubtasksDeletedAt = Baseline;
            target.Touch();
            existing.Touch();
            Cut(main, task);
            targetPaste.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var movedSnapshot = Storage.LoadSnapshot();
            merged = TaskMerge.Merge(movedSnapshot, movedSnapshot);
            Check(child.UpdatedAt > Baseline && merged.Tasks.Any(t => t.Id == child.Id && t.ParentId == task.Id),
                  "sync retains older descendants deliberately moved below an ancestor with deletion history");
            childWindow.Close();
            Check(Storage.LoadDetails(child.Id) == "Pending note", "the moved editor still saves through the original session");
        }
        finally
        {
            main?.Close();
            PumpDispatcher(TimeSpan.FromMilliseconds(30));
            Restore(Storage.SettingsPath, settings);
        }
    });

    static SyncTask ChildRecord(Guid id, Guid parentId, string title, int seconds = 0)
    {
        var task = Record(id, title, seconds);
        task.ParentId = parentId;
        return task;
    }

    static void CheckSubtaskMerging()
    {
        var root = Record(Guid.NewGuid(), "Root");
        var child = ChildRecord(Guid.NewGuid(), root.Id, "Child", 1);
        var sibling = ChildRecord(Guid.NewGuid(), root.Id, "Sibling", 1);
        var grandchild = ChildRecord(Guid.NewGuid(), child.Id, "Grandchild", 1);
        var localChild = ChildRecord(child.Id, root.Id, "Edited child", 2);
        var remoteSibling = ChildRecord(sibling.Id, root.Id, "Edited sibling", 3);
        var merged = TaskMerge.Merge(Snapshot(root, localChild, sibling), Snapshot(root, child, remoteSibling));
        Check(merged.Tasks.Single(t => t.Id == child.Id).Title == "Edited child" &&
              merged.Tasks.Single(t => t.Id == sibling.Id).Title == "Edited sibling", "independent child edits merge independently");

        var completion = Snapshot(Record(root.Id, root.Title, 4, completed: true));
        completion.Deletions = new[] { child, sibling, grandchild }.Select(t => new TaskDeletion
        {
            Id = t.Id, ParentId = t.ParentId!.Value, DeletedAt = Baseline.AddSeconds(4)
        }).ToList();
        var stale = Snapshot(root, child, sibling, grandchild);
        merged = TaskMerge.Merge(completion, stale);
        Check(merged.Tasks.Count == 1 && merged.Tasks.Single().CompletedAt.HasValue && merged.Deletions.Count == 3,
              "stale children cannot resurrect a completed tree");

        var newer = ChildRecord(grandchild.Id, child.Id, "New offline edit", 5);
        foreach (var reverse in new[] { false, true })
        {
            var edited = Snapshot(root, child, sibling, newer);
            merged = reverse ? TaskMerge.Merge(edited, completion) : TaskMerge.Merge(completion, edited);
            Check(merged.Tasks.Select(t => t.Id).ToHashSet().SetEquals(new[] { root.Id, child.Id, grandchild.Id }) &&
                  merged.Tasks.All(t => !t.CompletedAt.HasValue) && merged.Deletions.Single().Id == sibling.Id,
                  "newer grandchild restores only the needed ancestor chain in either merge direction");
            Check(merged.Tasks.Single(t => t.Id == root.Id).Details == root.Details &&
                  merged.Tasks.Single(t => t.Id == child.Id).UpdatedAt > newer.UpdatedAt,
                  "restored ancestors use available active content and advance their timestamps");
            var again = TaskMerge.Merge(merged, completion);
            Check(again.Tasks.Count == 3 && again.Deletions.Count == 1, "restoration survives another sync with stale completion");
            var oldUnknown = ChildRecord(Guid.NewGuid(), root.Id, "Old third-computer child", 2);
            var thirdRoot = Record(root.Id, "Later third-computer title");
            thirdRoot.UpdatedAt = merged.Tasks.Single(t => t.Id == root.Id).UpdatedAt.AddMinutes(1);
            again = TaskMerge.Merge(merged, Snapshot(thirdRoot, oldUnknown));
            Check(again.Tasks.Count == 3 && again.Deletions.Any(d => d.Id == oldUnknown.Id) &&
                  again.Tasks.Single(t => t.Id == root.Id).Title == thirdRoot.Title,
                  "restored ancestors preserve deletion history even after a later title edit from a third computer");
        }

        // A task added offline was unknown when the other computer completed its ancestor.
        var unknown = ChildRecord(Guid.NewGuid(), root.Id, "Offline addition", 3);
        merged = TaskMerge.Merge(completion, Snapshot(root, unknown));
        Check(merged.Tasks.Count == 1 && merged.Deletions.Any(d => d.Id == unknown.Id), "older offline additions are deleted with their ancestor");
        unknown.UpdatedAt = Baseline.AddSeconds(6);
        merged = TaskMerge.Merge(completion, Snapshot(root, unknown));
        Check(merged.Tasks.Count == 2 && merged.Tasks.All(t => !t.CompletedAt.HasValue), "newer offline additions preserve their ancestor");

        var deletedChild = Snapshot(root);
        deletedChild.Deletions.Add(new TaskDeletion { Id = child.Id, ParentId = root.Id, DeletedAt = Baseline.AddSeconds(4) });
        var revivedChild = ChildRecord(child.Id, root.Id, "Newer child edit", 5);
        merged = TaskMerge.Merge(deletedChild, Snapshot(root, revivedChild));
        merged = TaskMerge.Merge(merged, Snapshot(root, child, grandchild));
        Check(merged.Tasks.Any(t => t.Id == child.Id) && merged.Tasks.All(t => t.Id != grandchild.Id) &&
              merged.Deletions.Any(d => d.Id == grandchild.Id), "a child edit winning its own deletion retains history against older unknown grandchildren");

        var version1 = Snapshot(root);
        version1.Version = 1;
        Check(TaskMerge.Merge(version1, Snapshot()).Version == 2, "version-1 root data upgrades during merge");
        var json = JsonSerializer.Serialize(merged);
        JsonSerializer.Deserialize<SyncSnapshot>(json)!.Validate();
        var orphan = ChildRecord(Guid.NewGuid(), Guid.NewGuid(), "Orphan");
        ExpectFailure<InvalidDataException>(() => Snapshot(orphan).Validate(), "orphan child");
        var cycleA = ChildRecord(Guid.NewGuid(), child.Id, "Cycle A");
        var cycleB = ChildRecord(child.Id, cycleA.Id, "Cycle B");
        ExpectFailure<InvalidDataException>(() => Snapshot(cycleA, cycleB).Validate(), "cyclic hierarchy");
        var completedChild = ChildRecord(child.Id, root.Id, "Invalid completed child");
        completedChild.CompletedAt = Baseline.UtcDateTime;
        completedChild.Details = "";
        ExpectFailure<InvalidDataException>(() => Snapshot(root, completedChild).Validate(), "archived subtask");
        var duplicateMarker = Snapshot(root, child);
        duplicateMarker.Deletions.Add(new TaskDeletion { Id = child.Id, ParentId = root.Id, DeletedAt = Baseline });
        ExpectFailure<InvalidDataException>(duplicateMarker.Validate, "active and deleted duplicate identity");
    }

    static ObservableCollection<TaskItem> MainTasks(MainWindow main) =>
        (ObservableCollection<TaskItem>)typeof(MainWindow).GetField("_tasks", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(main)!;

    static Dictionary<Guid, DetailsWindow> Notes(MainWindow main) =>
        (Dictionary<Guid, DetailsWindow>)typeof(MainWindow).GetField("_detailsWindows", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(main)!;

    static void SetCompletionAnswer(MainWindow main, Func<TaskItem, int, bool> answer) =>
        typeof(MainWindow).GetProperty("CompletionConfirmation", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(main, answer);

    static T? VisualChild<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T result) return result;
            if (VisualChild<T>(child) is { } nested) return nested;
        }
        return null;
    }

    static void CheckSubtaskWindows() => WithCleanStorage(() =>
    {
        var settings = Backup(Storage.SettingsPath);
        MainWindow? main = null;
        try
        {
            Storage.SaveSettings(new AppearanceSettings { DetailsAutoSaveIntervalSeconds = 0, ItemDeleteRetentionSeconds = 30 });
            Storage.SaveTasks(new[] { new TaskItem { Title = "Parent", UpdatedAt = Baseline } });
            main = new MainWindow(enableGoogle: false);
            main.Show();
            var root = MainTasks(main).Single();
            Invoke<object?>(main, "OpenDetails", root);
            var note = Notes(main)[root.Id];
            var view = Find<TaskListControl>(note, "ChildView");
            Check(Grid.GetColumn(Find<Button>(note, "CopyButton")) < Grid.GetColumn(Find<Button>(note, "ViewButton")),
                  "text header places Copy before the list switch");
            var originalYaml = File.ReadAllText(Storage.TasksPath);
            var editor = Find<TextBox>(note, "Editor");
            editor.Text = "Pending parent text";
            var width = note.Width;
            var height = note.Height;
            CycleTaskWindow(note);
            CycleTaskWindow(note);
            PumpDispatcher(TimeSpan.FromMilliseconds(20));
            Check(view.IsVisible && !editor.IsVisible && !root.HasSubtasks && root.UpdatedAt == Baseline &&
                  File.ReadAllText(Storage.TasksPath) == originalYaml && !File.Exists(Storage.DetailsPath(root.Id)),
                  "opening an empty child list creates no list, text write or timestamp change");
            CycleTaskWindow(note);
            Check(editor.Text == "Pending parent text" && note.Width == width && note.Height == height,
                  "switching back restores editor text and dimensions");
            CycleTaskWindow(note);
            CycleTaskWindow(note);
            var viewButton = Find<Button>(note, "ViewButton");
            var typed = new TextCompositionEventArgs(Keyboard.PrimaryDevice,
                new TextComposition(InputManager.Current, viewButton, "C"))
            {
                RoutedEvent = TextCompositionManager.PreviewTextInputEvent
            };
            viewButton.RaiseEvent(typed);
            PumpDispatcher(TimeSpan.FromMilliseconds(20));
            var newTitle = Find<TextBox>(view, "NewTitle");
            Check(typed.Handled && newTitle.IsVisible && newTitle.Text == "C" && root.Children.Count == 0,
                  "typing from the header in subtasks-only mode starts the add form even when the list is empty");
            Find<Button>(note, "AddChildButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpDispatcher(TimeSpan.FromMilliseconds(20));
            var detailsPane = Find<FrameworkElement>(note, "DetailsPane");
            Check(view.Margin.Right == detailsPane.Margin.Right &&
                  Math.Abs(view.ActualWidth - (note.ActualWidth - 7)) < 2,
                  "child-list and details panes share a right inset");
            var listWidth = note.Width;
            var zoomSettings = Storage.LoadSettings();
            zoomSettings.ZoomPercent = 150;
            ApplySettings(main, zoomSettings);
            PumpDispatcher(TimeSpan.FromMilliseconds(20));
            Check(Math.Abs(note.ActualWidth - Math.Min(listWidth * 1.5, SystemParameters.WorkArea.Width)) < 2,
                  "list view scales its width during live zoom rather than collapsing to its minimum width");
            ApplySettings(main, Storage.LoadSettings());
            PumpDispatcher(TimeSpan.FromMilliseconds(20));
            Find<TextBox>(view, "NewTitle").Text = "Child";
            Invoke<object?>(view, "AddNew", true);
            var child = root.Children.Single();
            Check(child.ParentId == root.Id && child.DueDate == DateTime.Today && root.HasSubtasks &&
                  Find<ListBox>(view, "TaskList").Items.Count == 1, "shared add behavior creates a dated child on top");
            root.Title = "Renamed parent";
            Check(note.Title == root.Title, "details title follows parent edits");
            var template = (DataTemplate)Find<TaskListControl>(main, "TaskView").FindResource("TaskTemplate");
            var row = (FrameworkElement)template.LoadContent();
            row.DataContext = root;
            PumpDispatcher(TimeSpan.FromMilliseconds(10));
            var listIcon = Find<System.Windows.Shapes.Path>(row, "SubtasksIndicator");
            var textIcon = Find<System.Windows.Shapes.Path>(row, "DetailsIcon");
            var plusIcon = Find<TextBlock>(row, "AddDetailsIcon");
            Check(listIcon.Visibility == Visibility.Visible && textIcon.Visibility == Visibility.Collapsed &&
                  plusIcon.Visibility == Visibility.Collapsed && listIcon.Parent is Grid iconHost &&
                  ReferenceEquals(Find<Button>(row, "DetailsButton").Content, iconHost),
                  "a parent with text and subtasks shows only the list icon inside its details button");
            root.HasDetails = false;
            PumpDispatcher(TimeSpan.FromMilliseconds(10));
            Check(listIcon.Visibility == Visibility.Visible && textIcon.Visibility == Visibility.Collapsed && plusIcon.Visibility == Visibility.Collapsed,
                  "a parent without text still shows only the list icon rather than a plus");
            root.HasDetails = true;

            var parentContainer = (ListBoxItem)Find<ListBox>(main, "TaskList").ItemContainerGenerator.ContainerFromItem(root);
            var parentButton = VisualChild<Button>(parentContainer)!;
            parentButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(!note.IsVisible && Notes(main).Count == 0 && Storage.LoadDetails(root.Id) == "Pending parent text",
                  "clicking the list icon again closes the existing text window and saves pending text");
            parentButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            note = Notes(main)[root.Id];
            editor = Find<TextBox>(note, "Editor");
            view = Find<TaskListControl>(note, "ChildView");
            Check(!editor.IsVisible && !Find<FlowDocumentScrollViewer>(note, "MarkdownPreview").IsVisible && view.IsVisible,
                  "clicking the list icon opens the remembered subtasks-only mode");

            Invoke<object?>(main, "OpenDetails", child);
            var childNote = Notes(main)[child.Id];
            Check(Find<TextBox>(childNote, "Editor").IsVisible, "an unconfigured child opens with its editor");
            Find<TextBox>(childNote, "Editor").Text = "Pending child text";
            var grandchild = new TaskItem { ParentId = child.Id, Title = "Grandchild" };
            Invoke<object?>(main, "AddTask", grandchild, false);
            Invoke<object?>(main, "Save");
            CycleTaskWindow(childNote);
            PumpDispatcher(TimeSpan.FromMilliseconds(20));
            var childContainer = (ListBoxItem)Find<ListBox>(view, "TaskList").ItemContainerGenerator.ContainerFromItem(child);
            VisualChild<Button>(childContainer)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(!Notes(main).ContainsKey(child.Id) && Storage.LoadDetails(child.Id) == "Pending child text",
                  "nested list icons toggle existing windows closed and save pending text");
            VisualChild<Button>(childContainer)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            childNote = Notes(main)[child.Id];
            Check(Find<FlowDocumentScrollViewer>(childNote, "MarkdownPreview").IsVisible &&
                  Find<TextBox>(childNote, "Editor").Text == "Pending child text",
                  "nested list icons reopen in the child's independent Markdown mode");
            int warnings = 0;
            SetCompletionAnswer(main, (_, count) => { warnings++; Check(count == 2, "confirmation counts unfinished descendants recursively"); return false; });
            var beforeCancel = root.UpdatedAt;
            root.IsDone = true;
            Check(!root.IsDone && root.RemoveTimer == null && root.UpdatedAt == beforeCancel && warnings == 1,
                  "cancelled completion leaves the parent unchecked without advancing its timestamp");
            var mainList = Find<ListBox>(main, "TaskList");
            var rootRow = (ListBoxItem)mainList.ItemContainerGenerator.ContainerFromItem(root);
            var checkbox = VisualChild<CheckBox>(rootRow)!;
            checkbox.SetCurrentValue(CheckBox.IsCheckedProperty, true);
            PumpDispatcher(TimeSpan.FromMilliseconds(20));
            Check(checkbox.IsChecked == false && !root.IsDone && warnings == 2,
                  "cancelling through the bound checkbox also restores its visual unchecked state");
            SetCompletionAnswer(main, (_, _) => true);
            root.IsDone = true;
            Check(child.IsBlocked && grandchild.IsBlocked && Find<TextBox>(childNote, "Editor").IsReadOnly && !view.IsEnabled,
                  "confirmed completion locks descendant rows and editors during undo delay");
            root.IsDone = false;
            Check(!child.IsBlocked && !grandchild.IsBlocked && !Find<TextBox>(childNote, "Editor").IsReadOnly && view.IsEnabled,
                  "undo restores descendant editing");
            SetCompletionAnswer(main, (_, _) => throw new InvalidOperationException("All descendants are checked; no warning is needed."));
            grandchild.IsDone = true;
            var grandchildTimer = grandchild.RemoveTimer!;
            child.IsDone = true;
            var childTimer = child.RemoveTimer!;
            root.IsDone = true;
            Check(!grandchildTimer.IsEnabled && !childTimer.IsEnabled, "parent completion pauses existing descendant timers");
            root.IsDone = false;
            Check(childTimer.IsEnabled && !grandchildTimer.IsEnabled, "undo resumes the nearest checked child while its own descendants stay paused");
            child.IsDone = false;
            Check(grandchildTimer.IsEnabled, "undoing the child resumes its grandchild timer");
            grandchild.IsDone = false;
            SetCompletionAnswer(main, (_, _) => true);

            // Sync refresh must preserve selected modes and rebind existing nested windows/sessions.
            Invoke<object?>(main, "PrepareLocalForSync");
            var incoming = Storage.LoadSnapshot();
            incoming.Tasks.Single(t => t.Id == child.Id).Title = "Synced child";
            incoming.Tasks.Single(t => t.Id == child.Id).UpdatedAt = DateTimeOffset.UtcNow.AddMinutes(1);
            var drive = new FakeDrive(incoming) { Hold = new TaskCompletionSource() };
            var syncing = Invoke<Task>(main, "SynchronizeAsync", drive);
            Check(!note.IsEnabled && !childNote.IsEnabled, "sync disables windows at every depth");
            drive.Hold.SetResult();
            FinishOnDispatcher(syncing);
            root = MainTasks(main).Single();
            child = root.Children.Single();
            Check(!Find<TextBox>(note, "Editor").IsVisible && Find<FlowDocumentScrollViewer>(childNote, "MarkdownPreview").IsVisible &&
                  childNote.Title == "Synced child" &&
                  ReferenceEquals(Find<ListBox>(view, "TaskList").ItemsSource, root.Children),
                  "sync rebinds open child lists and nested details without changing view");
            var completionSettings = Storage.LoadSettings();
            completionSettings.ItemDeleteRetentionSeconds = 0;
            ApplySettings(main, completionSettings);
            Find<TextBox>(note, "Editor").Text = "Unsaved parent at completion";
            Find<TextBox>(childNote, "Editor").Text = "Unsaved child at completion";
            Check(!Directory.GetFiles(Storage.TasksDirectory, "task-archive-*.yaml").Any(),
                  "undo and a sync without removals create no weekly archive");
            child.IsDone = true;
            PumpDispatcher(TimeSpan.FromMilliseconds(50));
            Check(!root.HasSubtasks && root.Children.Count == 0 && !Notes(main).ContainsKey(child.Id),
                  "the completion timer removes the child and its descendants and closes nested windows");
            var archived = ReadArchivedTasks(Directory.GetFiles(Storage.TasksDirectory, "task-archive-*.yaml").Single(), root.Id);
            Check(archived.Single(t => ArchivedId(t) == root.Id)["details"].ToString() == "Unsaved parent at completion" &&
                  archived.Single(t => ArchivedId(t) == child.Id)["details"].ToString() == "Unsaved child at completion" &&
                  Storage.LoadDetails(root.Id) == "Pending parent text",
                  "timer completion archives dirty notes with autosave disabled, including a task that stays active");
            row.DataContext = root;
            PumpDispatcher(TimeSpan.FromMilliseconds(10));
            Check(Find<System.Windows.Shapes.Path>(row, "SubtasksIndicator").Visibility == Visibility.Collapsed &&
                  textIcon.Visibility == Visibility.Visible && plusIcon.Visibility == Visibility.Collapsed &&
                  Storage.LoadSnapshot().Tasks.All(t => !t.CompletedAt.HasValue),
                  "removing the last child restores the text bubble without creating a completed root record");
            note.Close();
            Invoke<object?>(main, "OpenDetails", root);
            Check(!Find<TextBox>(Notes(main)[root.Id], "Editor").IsVisible &&
                  !Find<FlowDocumentScrollViewer>(Notes(main)[root.Id], "MarkdownPreview").IsVisible,
                  "the parent retains its mode after losing all children");
        }
        finally
        {
            if (main != null) { main.Close(); PumpDispatcher(TimeSpan.FromMilliseconds(20)); }
            Restore(Storage.SettingsPath, settings);
        }
    });
}
