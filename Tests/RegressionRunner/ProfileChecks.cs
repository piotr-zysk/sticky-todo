using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using StickyTodo;

static partial class Program
{
    static void CheckSettingsProfiles()
    {
        string path = Storage.SettingsPath;
        var previous = Backup(path);
        try
        {
            var active = new AppearanceSettings
            {
                BackgroundColor = "#ABCDEF",
                RecentColors = ["#FFFFFF"],
                WindowBackgroundColors = new() { [Guid.NewGuid().ToString("N")] = "#223344" },
                TaskWindowModes = new() { [Guid.NewGuid().ToString("N")] = "markdown" },
                TaskWindowSubtaskVisibility = new() { [Guid.NewGuid().ToString("N")] = false },
                BoldHighPriority = true,
                ItemDeleteRetentionSeconds = 12,
                DetailsAutoSaveIntervalSeconds = 100
            };
            File.WriteAllText(path, "{}");
            Storage.SaveSettings(active);
            var draft = new AppearanceSettings
            {
                BackgroundColor = "#112233", Opacity = 0.7, ZoomPercent = 125, BoldHighPriority = false,
                ItemDeleteRetentionSeconds = 0, MaxItemsToDisplay = 30, DetailsAutoSaveIntervalSeconds = 0
            };

            Storage.SaveSettingsProfile(" Focus ", draft, overwrite: false);
            var captured = Storage.LoadSettingsProfiles()["Focus"]!;
            Check(captured.BackgroundColor == "#112233" && captured.Opacity == 0.7 && captured.ZoomPercent == 125 &&
                  captured.BoldHighPriority == false && captured.ItemDeleteRetentionSeconds == 0 &&
                  captured.MaxItemsToDisplay == 30 && captured.DetailsAutoSaveIntervalSeconds == 0,
                "new profiles round-trip every setting including false and zero");
            var afterCapture = Storage.LoadSettings();
            Check(afterCapture.BackgroundColor == active.BackgroundColor && afterCapture.RecentColors.SequenceEqual(active.RecentColors) &&
                  afterCapture.WindowBackgroundColors.SequenceEqual(active.WindowBackgroundColors) &&
                  afterCapture.TaskWindowModes.SequenceEqual(active.TaskWindowModes) &&
                  afterCapture.TaskWindowSubtaskVisibility.SequenceEqual(active.TaskWindowSubtaskVisibility), "saving a profile leaves active settings intact");

            var removedKeys = new[] { "    backgroundColor:", "    zoomPercent:", "    maxItemsToDisplay:" };
            var lines = File.ReadAllLines(path).Where(line => !removedKeys.Any(key => line.StartsWith(key, StringComparison.Ordinal)));
            File.WriteAllLines(path, lines);
            var partial = Storage.LoadSettingsProfiles()["Focus"]!;
            Check(partial.BackgroundColor == null && partial.ZoomPercent == null && partial.MaxItemsToDisplay == null,
                "removing fields from profile YAML leaves them absent");
            var loaded = active.Copy();
            partial.ApplyTo(loaded);
            Check(loaded.TaskWindowSubtaskVisibility.SequenceEqual(active.TaskWindowSubtaskVisibility),
                "loading a profile preserves per-task list visibility");
            Check(loaded.BackgroundColor == "#ABCDEF" && loaded.ZoomPercent == 100 && loaded.MaxItemsToDisplay == 10 &&
                  loaded.Opacity == 0.7 && !loaded.BoldHighPriority && loaded.ItemDeleteRetentionSeconds == 0 &&
                  loaded.DetailsAutoSaveIntervalSeconds == 0, "partial profile changes only included fields");

            Storage.SaveSettingsProfile("Focus", active, overwrite: true);
            Storage.SaveSettings(afterCapture);
            var overwritten = Storage.LoadSettingsProfiles()["Focus"]!;
            Check(overwritten.BackgroundColor == null && overwritten.ZoomPercent == null && overwritten.MaxItemsToDisplay == null &&
                  overwritten.Opacity == 1 && overwritten.BoldHighPriority == true && overwritten.ItemDeleteRetentionSeconds == 12 &&
                  overwritten.DetailsAutoSaveIntervalSeconds == 100, "overwrite and ordinary settings saves preserve current partial profiles");

            CheckProfileDialogs(active);
        }
        finally { Restore(path, previous); }
    }

    static void CheckProfileDialogs(AppearanceSettings active)
    {
        AppearanceSettings? preview = null;
        var settings = new SettingsWindow(active, current => preview = current);
        settings.Show();
        Click(settings, "ResetButton");
        SelectProfile(settings, "SaveProfileButton", profile =>
        {
            var title = Find<TextBox>(profile, "NewTitle");
            var confirm = Find<Button>(profile, "ConfirmButton");
            title.Text = " focus ";
            Check(!confirm.IsEnabled, "save profile blocks a duplicate title");
            title.Text = "Desk";
            Check(confirm.IsEnabled, "save profile accepts a new title");
        });
        Check(Storage.LoadSettingsProfiles()["Desk"]!.BackgroundColor == new AppearanceSettings().BackgroundColor,
            "save profile captures Settings draft after Reset all");

        Find<TextBox>(settings, "HexColor").Text = "#334455";
        SelectProfile(settings, "LoadProfileButton", profile =>
        {
            var selector = Find<ComboBox>(profile, "ProfileSelector");
            Check(!Find<Button>(profile, "ConfirmButton").IsEnabled, "load profile requires a selection");
            selector.SelectedIndex = 1;
        });
        Check(preview is { BackgroundColor: "#334455", BoldHighPriority: true, ItemDeleteRetentionSeconds: 12 } &&
              Storage.LoadSettings().BackgroundColor == active.BackgroundColor, "load profile previews included fields with draft values as fallback");
        settings.Close();
        Check(Storage.LoadSettings().BackgroundColor == active.BackgroundColor && Storage.LoadSettingsProfiles().ContainsKey("Desk"),
            "closing Settings drops the preview and keeps a separately saved profile");

        var reopened = new SettingsWindow(Storage.LoadSettings(), _ => { });
        reopened.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            SelectProfile(reopened, "SaveProfileButton", profile => Find<ComboBox>(profile, "ProfileSelector").SelectedIndex = 2);
            SelectProfile(reopened, "LoadProfileButton", profile => Find<ComboBox>(profile, "ProfileSelector").SelectedIndex = 0);
            Click(reopened, "SaveButton");
        });
        Check(reopened.ShowDialog() == true && Storage.LoadSettings().BackgroundColor == new AppearanceSettings().BackgroundColor &&
              Storage.LoadSettingsProfiles()["Focus"]!.BackgroundColor == null,
            "reopened settings can overwrite a partial profile and persist a loaded profile");
    }

    static void SelectProfile(SettingsWindow settings, string button, Action<SettingsProfileWindow> select)
    {
        settings.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            var profile = Application.Current.Windows.OfType<SettingsProfileWindow>().Single(window => window.IsVisible);
            try
            {
                select(profile);
                Click(profile, "ConfirmButton");
            }
            finally { if (profile.IsVisible) profile.Close(); }
        });
        Click(settings, button);
    }

    static void Click(FrameworkElement window, string button) =>
        Find<Button>(window, button).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
}
