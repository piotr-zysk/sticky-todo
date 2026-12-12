using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using StickyTodo;

static partial class Program
{
    static void CheckOverdueAncestors()
    {
        var root = new TaskItem { Title = "Root" };
        var parent = new TaskItem { Title = "Parent", ParentId = root.Id };
        var leaf = new TaskItem { Title = "Leaf", ParentId = parent.Id };
        var sibling = new TaskItem { Title = "Sibling", ParentId = root.Id };
        root.Children.Add(parent);
        root.Children.Add(sibling);
        parent.Children.Add(leaf);
        parent.SetDue(DateTime.Today.AddDays(2), null);
        var rootTimestamp = root.UpdatedAt;
        var parentDue = parent.DueSerialized;
        int notifications = 0;
        root.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TaskItem.IsOverdueInSubtree)) notifications++;
        };
        Check(!root.IsOverdueInSubtree, "future and absent deadlines do not color ancestors");
        leaf.SetDue(DateTime.Today.AddDays(-1), null);
        Check(leaf.IsOverdue && parent.IsOverdueInSubtree && root.IsOverdueInSubtree && notifications > 0,
            "overdue leaf notifies and colors every ancestor");
        Check(!root.IsOverdue && !parent.IsOverdue && !sibling.IsOverdueInSubtree,
            "inherited overdue state leaves parent deadlines and unrelated siblings alone");
        leaf.SetDue(DateTime.Today.AddDays(1), null);
        Check(!root.IsOverdueInSubtree, "postponing a deadline clears ancestor coloring");
        leaf.SetDue(DateTime.Today.AddDays(-1), new TimeSpan(9, 0, 0));
        leaf.IsDone = true;
        Check(!root.IsOverdueInSubtree, "checked overdue leaf stops contributing during undo delay");
        leaf.IsDone = false;
        Check(root.IsOverdueInSubtree, "undo restores overdue contribution");
        parent.IsDone = true;
        Check(!root.IsOverdueInSubtree && !parent.IsOverdueInSubtree,
            "checked ancestor suppresses its entire subtree");
        parent.IsDone = false;
        Check(root.IsOverdueInSubtree, "undoing ancestor completion restores overdue descendants");
        // Only the explicit completion changes above should have touched the parent.
        var parentTimestamp = parent.UpdatedAt;
        sibling.SetDue(DateTime.Today.AddDays(-1), null);
        leaf.SetDue(null, null);
        Check(root.IsOverdueInSubtree && !parent.IsOverdueInSubtree,
            "remaining overdue sibling keeps shared ancestors red");
        sibling.SetDue(null, null);
        Check(!root.IsOverdueInSubtree, "clearing the final overdue deadline clears ancestor coloring");
        leaf.SetDue(DateTime.Today.AddDays(-1), null);
        parent.Children.Remove(leaf);
        sibling.Children.Add(leaf);
        Check(!parent.IsOverdueInSubtree && sibling.IsOverdueInSubtree && root.IsOverdueInSubtree,
            "moving an overdue subtree updates its old and new ancestor chains");
        sibling.Children.Clear();
        Check(!root.IsOverdueInSubtree, "collection reset removes overdue contribution");
        notifications = 0;
        leaf.RefreshOverdue();
        Check(notifications == 0, "reset detaches removed child notifications");
        parent.Children.Add(leaf);
        parent.Children[0] = new TaskItem { Title = "Replacement" };
        Check(!root.IsOverdueInSubtree, "replacing an overdue child clears its contribution");
        notifications = 0;
        leaf.RefreshOverdue();
        Check(notifications == 0, "replacement detaches the old child");
        parent.Children[0] = leaf;
        leaf.SetDue(DateTime.Today.AddDays(1), null);
        notifications = 0;
        leaf.RefreshOverdue();
        Check(notifications > 0 && !root.IsOverdueInSubtree,
            "deadline refresh propagates through the replacement hierarchy");
        Check(root.UpdatedAt == rootTimestamp && parent.UpdatedAt == parentTimestamp &&
              root.DueSerialized == null && parent.DueSerialized == parentDue,
            "inherited coloring and refresh never mutate ancestor timestamps or deadlines");
    }

    static void CheckOverdueAncestorWindows() => WithCleanStorage(() =>
    {
        var previousSettings = Backup(Storage.SettingsPath);
        MainWindow? main = null;
        try
        {
            Storage.SaveSettings(new AppearanceSettings { ItemDeleteRetentionSeconds = 60 });
            var root = new TaskItem { Title = "Root" };
            var parent = new TaskItem { Title = "Parent", ParentId = root.Id };
            var leaf = new TaskItem { Title = "Leaf", ParentId = parent.Id };
            parent.SetDue(DateTime.Today.AddDays(2), null);
            parent.Children.Add(leaf);
            root.Children.Add(parent);
            Storage.SaveTasks(new[] { root });
            main = new MainWindow(enableGoogle: false);
            main.Show();
            root = MainTasks(main).Single();
            parent = root.Children.Single();
            leaf = parent.Children.Single();
            Invoke<object?>(main, "OpenDetails", root);
            Invoke<object?>(main, "OpenDetails", parent);
            var rootNote = Notes(main)[root.Id];
            var parentNote = Notes(main)[parent.Id];
            PumpDispatcher(TimeSpan.FromMilliseconds(50));

            TextBlock RowText(FrameworkElement window, TaskItem task, bool due = false)
            {
                var list = Find<ListBox>(window, "TaskList");
                list.UpdateLayout();
                var row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(task);
                var presenter = VisualChild<ContentPresenter>(row)!;
                var name = due ? "DueHost" : "TaskTitle";
                var element = (FrameworkElement)list.ItemTemplate.FindName(name, presenter);
                return due ? ((Grid)element).Children.OfType<TextBlock>().Single() : (TextBlock)element;
            }
            bool Red(FrameworkElement window, TaskItem task, bool due = false) =>
                RowText(window, task, due).Foreground is SolidColorBrush brush && brush.Color == Colors.Red;

            leaf.SetDue(DateTime.Today.AddDays(-1), null);
            PumpDispatcher(TimeSpan.FromMilliseconds(30));
            Check(Red(main, root) && Red(rootNote, parent) && Red(parentNote, leaf),
                "main and nested window titles render red for an overdue descendant");
            Check(!Red(main, root, true) && !Red(rootNote, parent, true) && Red(parentNote, leaf, true),
                "due-date text is red only for the task with its own overdue deadline");
            Click(parentNote, "SubtasksButton");
            PumpDispatcher(TimeSpan.FromMilliseconds(20));
            Check(Red(main, root) && Red(rootNote, parent), "hidden subtask list keeps ancestor warning visible");

            SetCompletionAnswer(main, (_, _) => true);
            parent.IsDone = true;
            PumpDispatcher(TimeSpan.FromMilliseconds(20));
            Check(!Red(main, root) && RowText(rootNote, parent).Foreground is SolidColorBrush { Color: var color } && color == Colors.Gray,
                "checked parent stays gray and suppresses inherited warning during undo");
            parent.IsDone = false;
            PumpDispatcher(TimeSpan.FromMilliseconds(20));
            Check(Red(main, root) && Red(rootNote, parent), "completion undo restores red ancestor titles");

            var incoming = Storage.LoadSnapshot();
            incoming.Tasks.Single(t => t.Id == leaf.Id).Due = null;
            Invoke<object?>(main, "ApplySyncedTasks", incoming);
            var reboundRoot = MainTasks(main).Single();
            var reboundParent = reboundRoot.Children.Single();
            PumpDispatcher(TimeSpan.FromMilliseconds(30));
            Check(!Red(main, reboundRoot) && !Red(rootNote, reboundParent),
                "sync rebinding removes obsolete inherited coloring in open windows");
            var reboundLeaf = reboundParent.Children.Single();
            reboundLeaf.SetDue(DateTime.Today.AddDays(-1), null);
            PumpDispatcher(TimeSpan.FromMilliseconds(20));
            Check(Red(main, reboundRoot) && Red(rootNote, reboundParent),
                "rebound descendants propagate overdue coloring");
            leaf.SetDue(null, null);
            PumpDispatcher(TimeSpan.FromMilliseconds(20));
            Check(Red(main, reboundRoot), "obsolete pre-sync objects cannot change rebound row coloring");

            reboundLeaf.SetDue(DateTime.Today.AddDays(1), null);
            PumpDispatcher(TimeSpan.FromMilliseconds(20));
            var deadline = DateTime.Now.AddMilliseconds(200);
            reboundLeaf.SetDue(deadline.Date, deadline.TimeOfDay);
            var timestamp = reboundLeaf.UpdatedAt;
            var yaml = File.ReadAllText(Storage.TasksPath);
            PumpDispatcher(TimeSpan.FromMilliseconds(300));
            reboundLeaf.RefreshOverdue();
            PumpDispatcher(TimeSpan.FromMilliseconds(20));
            Check(Red(main, reboundRoot) && Red(rootNote, reboundParent),
                "deadline passing followed by the timer refresh turns ancestor titles red");
            Check(reboundLeaf.UpdatedAt == timestamp && File.ReadAllText(Storage.TasksPath) == yaml,
                "timer-driven coloring does not write storage or advance timestamps");
        }
        finally
        {
            main?.Close();
            Restore(Storage.SettingsPath, previousSettings);
        }
    });
}
