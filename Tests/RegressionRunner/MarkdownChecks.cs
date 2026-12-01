using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Navigation;
using StickyTodo;

static partial class Program
{
    static string MarkdownText(FlowDocument document) => new TextRange(document.ContentStart, document.ContentEnd).Text;

    static IEnumerable<TextElement> MarkdownElements(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            if (child is TextElement element) yield return element;
            foreach (var nested in MarkdownElements(child)) yield return nested;
        }
    }

    static void CheckMarkdownRendering()
    {
        var opened = new List<Uri>();
        var document = MarkdownDetailsRenderer.Render("""
            # Heading

            **bold** and *italic*, ~~removed~~, `inline code`, &amp; Unicode Żółć.

            > A quotation

            3. Third
            4. Fourth
               - Nested

            - [x] Done
            - [ ] Pending

            | Left | Right |
            | :--- | ---: |
            | Value | **Two** |

            ```csharp
            Console.WriteLine("hello");
            ```

            ---

            [Web](https://example.com/path) [File](file:///C:/test.txt) [Script](javascript:alert)
            ![Image description](https://example.com/image.png)

            <script>alert('literal')</script>

            Inline <b>HTML</b>.
            """, Brushes.White, opened.Add);
        var text = MarkdownText(document);
        var elements = MarkdownElements(document).ToList();
        Check(text.Contains("Heading") && !text.Contains("# Heading") &&
              elements.OfType<Paragraph>().Any(p => p.FontSize == 26), "Markdown headings are formatted");
        Check(elements.OfType<Span>().Any(s => s.FontWeight == FontWeights.Bold) &&
              elements.OfType<Span>().Any(s => s.FontStyle == FontStyles.Italic) &&
              elements.OfType<Span>().Any(s => s.TextDecorations.Contains(TextDecorations.Strikethrough[0])),
              "Markdown emphasis and strikethrough are formatted");
        Check(text.Contains("& Unicode Żółć") && elements.OfType<Run>().Any(r => r.Text == "inline code" && r.FontFamily.Source == "Consolas"),
              "Markdown preserves Unicode, decodes entities, and formats inline code");
        Check(elements.OfType<Section>().Any() && elements.OfType<System.Windows.Documents.List>().Any(l => l.StartIndex == 3) &&
              elements.OfType<System.Windows.Documents.List>().Count() == 3, "quotes and nested/ordered lists are rendered");
        Check(elements.OfType<Run>().Any(r => r.Text == "☑ ") && elements.OfType<Run>().Any(r => r.Text == "☐ ") &&
              text.Contains("Done") && text.Contains("Pending"), "task checkboxes are rendered as read-only text");
        Check(elements.OfType<Table>().Single().RowGroups[0].Rows.Count == 2 &&
              elements.OfType<TableCell>().Any(c => c.TextAlignment == TextAlignment.Right), "Markdown tables include rows and column alignment");
        Check(elements.OfType<Paragraph>().Any(p => p.FontFamily.Source == "Consolas") && text.Contains("Console.WriteLine"),
              "fenced code is rendered literally in a monospace font");
        Check(text.Contains("<script>alert('literal')</script>") && text.Contains("<b>HTML</b>"), "raw HTML is displayed literally");
        Check(text.Contains("Image description") && !elements.OfType<InlineUIContainer>().Any(), "images use descriptions without loading resources");
        var link = elements.OfType<Hyperlink>().Single();
        Check(opened.Count == 0 && link.NavigateUri.AbsoluteUri == "https://example.com/path" && link.Foreground == Brushes.White,
              "only web links are interactive, inherit foreground, and do not open during rendering");
        link.RaiseEvent(new RequestNavigateEventArgs(link.NavigateUri, "") { RoutedEvent = Hyperlink.RequestNavigateEvent });
        Check(opened.Single() == link.NavigateUri, "explicit link navigation uses the browser callback");
        Check(MarkdownText(MarkdownDetailsRenderer.Render("", Brushes.Black)).Trim() == "", "empty Markdown renders without placeholder content");
        Check(MarkdownText(MarkdownDetailsRenderer.Render("**unfinished [link](", Brushes.Black)).Contains("unfinished"),
              "unfinished Markdown remains readable");
        var longCode = MarkdownDetailsRenderer.Render("```\n" + new string('W', 250) + "\n```", Brushes.Black);
        Check(longCode.MinPageWidth > 1000, "long code requests enough document width to scroll horizontally");
    }

    static void CheckMarkdownWindow()
    {
        var task = new TaskItem { Title = "Markdown title", UpdatedAt = Baseline };
        var writes = new List<string>();
        var session = new DetailsSaveSession("Original", writes.Add) { AutoSaveIntervalSeconds = 0 };
        var note = new DetailsWindow(task, session);
        try
        {
            note.Show();
            PumpDispatcher(TimeSpan.FromMilliseconds(20));
            var editor = Find<TextBox>(note, "Editor");
            var preview = Find<FlowDocumentScrollViewer>(note, "MarkdownPreview");
            var children = Find<TaskListControl>(note, "ChildView");
            var icon = Find<System.Windows.Shapes.Path>(note, "ViewIcon");
            var editorIcon = icon.Data;
            Check(editor.IsVisible && children.IsVisible &&
                  editor.TranslatePoint(new Point(), note).Y >= children.TranslatePoint(new Point(), note).Y + children.ActualHeight - 1,
                  "details opens with subtasks above the standard editor");
            var header = Find<FrameworkElement>(note, "HeaderBar");
            var pane = Find<FrameworkElement>(note, "DetailsPane");
            Check(children.ActualHeight == 0 &&
                  Math.Abs(pane.TranslatePoint(new Point(), note).Y - header.TranslatePoint(new Point(), note).Y - header.ActualHeight) < 1 &&
                  Math.Abs(pane.ActualHeight + pane.Margin.Bottom - 133) < 1,
                  "an empty list leaves the half-height details pane flush with the header");
            editor.SelectAll();
            editor.SelectedText = "# Unsaved heading\n\n**bold**";
            editor.Select(2, 7);
            var width = note.Width;
            var height = note.Height;
            CycleTaskWindow(note);
            var markdownIcon = icon.Data;
            Check(preview.IsVisible && children.IsVisible && !editor.IsVisible && !ReferenceEquals(editorIcon, markdownIcon) &&
                  MarkdownText(preview.Document).Contains("Unsaved heading"), "preview renders live unsaved source");
            Check(session.IsDirty && writes.Count == 0 && task.UpdatedAt == Baseline && note.Width == width && note.Height == height,
                  "preview does not save, timestamp, or resize the text window");
            Find<Button>(note, "CopyButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(Clipboard.GetText() == task.Title + "\n\n" + editor.Text, "preview Copy retains original Markdown source");
            CycleTaskWindow(note);
            Check(children.IsVisible && !preview.IsVisible && !editor.IsVisible && !Find<Button>(note, "CopyButton").IsVisible &&
                  !ReferenceEquals(icon.Data, editorIcon) && !ReferenceEquals(icon.Data, markdownIcon) && note.Width == width && note.Height < height,
                  "subtasks-only uses its own icon and fits the list");
            CycleTaskWindow(note);
            Check(note.Width == width && note.Height == height && editor.IsVisible && ReferenceEquals(icon.Data, editorIcon),
                  "the cycle restores the editor and dimensions");
            Check(editor.SelectedText == "Unsaved" && editor.CanUndo && editor.Text.Contains("**bold**"),
                  "returning to standard mode preserves source, selection, and undo history");
            editor.Undo();
            Check(editor.Text == "Original", "source edits can still be undone after viewing Markdown");
            editor.Redo();
            CycleTaskWindow(note);
            note.Flush();
            var refreshed = new TaskItem { Id = task.Id, Title = "Remote title", UpdatedAt = Baseline.AddDays(1) };
            note.RefreshTask(refreshed, "## Remote heading");
            Check(preview.IsVisible && MarkdownText(preview.Document).Contains("Remote heading") &&
                  !session.IsDirty && writes.Count == 1 && refreshed.UpdatedAt == Baseline.AddDays(1),
                  "sync refresh updates the preview and preserves mode without a local edit");
            note.ApplyAppearance(Brushes.Black, Brushes.Gray, Brushes.White, 0.8, 1.5);
            Check(preview.Document.Foreground == Brushes.White && note.Opacity == 0.8 &&
                  Find<DockPanel>(note, "RootPanel").LayoutTransform is ScaleTransform { ScaleX: 1.5 },
                  "Markdown preview receives appearance and zoom");
            note.SetCompletionState(true, false);
            CycleTaskWindow(note);
            CycleTaskWindow(note);
            Check(editor.IsReadOnly && !children.IsEnabled, "switching from preview preserves completion locking");
        }
        finally { note.Close(); }
    }

    static void CycleTaskWindow(DetailsWindow note) =>
        Find<Button>(note, "ViewButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    static void CheckTaskWindowModes() => WithCleanStorage(() =>
    {
        var previous = Backup(Storage.SettingsPath);
        var parent = new TaskItem { Title = "Parent with notes" };
        var child = new TaskItem { Title = "Child with notes", ParentId = parent.Id };
        parent.Children.Add(child);
        var parentKey = parent.Id.ToString("N");
        var childKey = child.Id.ToString("N");
        MainWindow? main = null;
        try
        {
            File.WriteAllText(Storage.SettingsPath, $"""
                maxItemsToDisplay: 2
                taskWindowModes:
                  {parent.Id:D}: markdown
                  {childKey}: unknown
                  invalid-id: subtasksOnly
                """);
            var settings = Storage.LoadSettings();
            Check(settings.MaxItemsToDisplay == 2 && settings.TaskWindowModes.Count == 1 &&
                  settings.TaskWindowModes[parentKey] == "markdown", "invalid mode entries leave valid preferences and settings intact");
            var copy = settings.Copy();
            copy.TaskWindowModes.Clear();
            Check(settings.TaskWindowModes.ContainsKey(parentKey), "settings copies own their mode preferences");
            var dialog = new SettingsWindow(settings, _ => { });
            try
            {
                Invoke<object?>(dialog, "Reset_Click", dialog, new RoutedEventArgs());
                Check(dialog.Settings.TaskWindowModes.ContainsKey(parentKey), "Reset all preserves task window preferences");
            }
            finally { dialog.Close(); }

            Storage.SaveTasks(new[] { parent });
            main = new MainWindow(enableGoogle: false);
            main.Show();
            var root = MainTasks(main).Single();
            Invoke<object?>(main, "OpenDetails", root);
            Invoke<object?>(main, "OpenDetails", root.Children.Single());
            var note = Notes(main)[root.Id];
            var childNote = Notes(main)[child.Id];
            Check(Find<FlowDocumentScrollViewer>(note, "MarkdownPreview").IsVisible && Find<TextBox>(childNote, "Editor").IsVisible,
                  "a task uses its saved mode and an invalid child preference defaults to the editor");

            var oldSettings = File.ReadAllText(Storage.SettingsPath);
            var modeType = typeof(DetailsWindow).Assembly.GetType("StickyTodo.TaskWindowMode")!;
            using (var locked = new FileStream(Storage.SettingsPath, FileMode.Open, FileAccess.Read, FileShare.None))
                ExpectFailure<TargetInvocationException>(() => Invoke<object?>(main, "SaveTaskWindowMode", parent.Id,
                    Enum.Parse(modeType, "SubtasksOnly")), "writing the mode while settings are locked");
            Check(File.ReadAllText(Storage.SettingsPath) == oldSettings, "a failed mode save preserves the stored settings");
            PumpDispatcher(TimeSpan.FromMilliseconds(20));
            var defaultWidth = note.ActualWidth;
            var defaultHeight = note.ActualHeight;
            note.Width = Math.Max(note.MinWidth, defaultWidth - 160);
            typeof(DetailsWindow).GetField("_detailsHeight", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(note, 190d);
            PumpDispatcher(TimeSpan.FromMilliseconds(20));
            var resizedWidth = note.ActualWidth;
            var resizedHeight = note.ActualHeight;
            Check(resizedWidth < defaultWidth && resizedHeight > defaultHeight, "the task window has a custom size");
            Find<Button>(note, "AddChildButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            note.Close();
            Invoke<object?>(main, "OpenDetails", root);
            note = Notes(main)[root.Id];
            PumpDispatcher(TimeSpan.FromMilliseconds(20));
            Check(Math.Abs(note.ActualWidth - resizedWidth) < 1 && Math.Abs(note.ActualHeight - resizedHeight) < 1 &&
                  Math.Abs(childNote.ActualWidth - defaultWidth) < 1, "reopening restores that task's size without the temporary add form");
            Check(Find<FlowDocumentScrollViewer>(note, "MarkdownPreview").IsVisible, "a failed save preserves the in-memory preference");
            CycleTaskWindow(note);
            CycleTaskWindow(childNote);
            var savedModes = Storage.LoadSettings().TaskWindowModes;
            Check(savedModes[parentKey] == "subtasksOnly" && savedModes[childKey] == "markdown", "retry saves independent modes");

            main.Close();
            main = new MainWindow(enableGoogle: false);
            main.Show();
            root = MainTasks(main).Single();
            Invoke<object?>(main, "OpenDetails", root);
            Invoke<object?>(main, "OpenDetails", root.Children.Single());
            note = Notes(main)[root.Id];
            Check(!Find<FrameworkElement>(note, "DetailsPane").IsVisible &&
                  Find<FlowDocumentScrollViewer>(Notes(main)[child.Id], "MarkdownPreview").IsVisible,
                  "parent and child modes survive reopening the application");

            CycleTaskWindow(note);
            Check(Find<TextBox>(note, "Editor").IsVisible && !Storage.LoadSettings().TaskWindowModes.ContainsKey(parentKey),
                  "returning to the editor clears only that task's saved preference");
            PumpDispatcher(TimeSpan.FromMilliseconds(20));
            Check(Math.Abs(note.ActualWidth - defaultWidth) < 1 && Math.Abs(note.ActualHeight - defaultHeight) < 1,
                  "a new app session restores the default task window size");
            var originalHeight = note.ActualHeight;
            var childView = Find<TaskListControl>(note, "ChildView");
            var list = Find<ListBox>(childView, "TaskList");
            root.Children.Add(new TaskItem { Title = "Second row", ParentId = root.Id });
            PumpDispatcher(TimeSpan.FromMilliseconds(20));
            Check(note.ActualHeight > originalHeight && list.ActualHeight > 24, "the combined window grows when more rows are shown");
            var twoRowHeight = note.ActualHeight;
            root.Children.Add(new TaskItem { Title = "Overflow row", ParentId = root.Id });
            PumpDispatcher(TimeSpan.FromMilliseconds(20));
            Check(note.ActualHeight == twoRowHeight && ScrollViewer.GetVerticalScrollBarVisibility(list) == ScrollBarVisibility.Auto,
                  "rows beyond the display limit scroll within the list");
            var add = Find<Button>(note, "AddChildButton");
            var details = Find<FrameworkElement>(note, "DetailsPane");
            var detailsHeight = details.ActualHeight;
            var addPanel = Find<FrameworkElement>(childView, "AddPanel");
            add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(note.Height > twoRowHeight, "opening Add subtask reserves the extra height immediately");
            PumpDispatcher(TimeSpan.FromMilliseconds(20));
            var formHeight = addPanel.ActualHeight;
            Check(formHeight > 0 && Math.Abs(note.ActualHeight - twoRowHeight - formHeight) < 1 &&
                  Math.Abs(details.ActualHeight - detailsHeight) < 1,
                  "the window grows by the form's height without squeezing the details pane");
            add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpDispatcher(TimeSpan.FromMilliseconds(20));
            Check(Math.Abs(note.ActualHeight - twoRowHeight) < 1 && Math.Abs(details.ActualHeight - detailsHeight) < 1,
                  "closing the form restores the previous window height");

            var header = Find<FrameworkElement>(note, "HeaderBar");
            var workArea = WindowPlacement.WorkArea(main);
            var availableHeight = workArea.Height - header.ActualHeight - note.BorderThickness.Top - note.BorderThickness.Bottom;
            var preferredDetails = availableHeight - formHeight - 12;
            typeof(DetailsWindow).GetField("_detailsHeight", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(note, preferredDetails);
            Invoke<object?>(note, "UpdateWindowSize");
            CycleTaskWindow(note); // The same sizing rules also apply to the Markdown pane.
            PumpDispatcher(TimeSpan.FromMilliseconds(20));
            detailsHeight = details.ActualHeight;
            twoRowHeight = note.ActualHeight;
            add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpDispatcher(TimeSpan.FromMilliseconds(20));
            Check(Math.Abs(note.ActualHeight - workArea.Height) < 1 && Math.Abs(details.ActualHeight - detailsHeight) < 1 &&
                  Math.Abs(addPanel.ActualHeight - formHeight) < 1 && list.ActualHeight < 24,
                  "at the screen limit, the list gives up rows before the Markdown pane loses height");
            add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpDispatcher(TimeSpan.FromMilliseconds(20));
            Check(Math.Abs(note.ActualHeight - twoRowHeight) < 1 && list.ActualHeight > 24,
                  "closing the form restores the visible rows");
        }
        finally
        {
            main?.Close();
            Restore(Storage.SettingsPath, previous);
        }
    });
}
