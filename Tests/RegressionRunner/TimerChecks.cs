using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using StickyTodo;

static partial class Program
{
    static void CheckTimer()
    {
        var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var session = new TimerSession(() => now) { Minutes = 2 };
        int finished = 0;
        session.Finished += () => finished++;
        Check(session.State == TimerState.Idle && session.Remaining == TimeSpan.FromMinutes(2), "timer starts idle showing the full duration");

        session.Start();
        now += TimeSpan.FromSeconds(30);
        session.Tick();
        Check(session.State == TimerState.Running && session.Remaining == TimeSpan.FromSeconds(90), "running timer counts down");

        session.Pause();
        now += TimeSpan.FromMinutes(10);
        session.Tick();
        Check(session.State == TimerState.Paused && session.Remaining == TimeSpan.FromSeconds(90) && finished == 0, "paused timer holds its remaining time");
        session.Resume();
        now += TimeSpan.FromSeconds(60);
        session.Tick();
        Check(session.Remaining == TimeSpan.FromSeconds(30) && Math.Abs(session.Progress - 0.75) < 0.001, "resumed timer continues from the paused value");

        now += TimeSpan.FromSeconds(40);
        session.Tick();
        Check(session.State == TimerState.Overtime && finished == 1 && session.Overtime == TimeSpan.FromSeconds(10), "timer finishes once and counts up from zero past the deadline");
        now += TimeSpan.FromSeconds(5);
        session.Tick();
        Check(session.Overtime == TimeSpan.FromSeconds(15) && finished == 1, "overtime keeps counting without repeating the signal");

        session.Start();
        Check(session.State == TimerState.Running && session.Remaining == TimeSpan.FromMinutes(2) && finished == 1, "starting after overtime restarts the full countdown");
        session.Minutes = 0;
        Check(session.Minutes == 1, "timer minutes clamp to the lower bound");
        session.Minutes = 9999;
        Check(session.Minutes == 180, "timer minutes clamp to the upper bound");

        Check(TimerSession.ColorFor(0) == TimerSession.PaleGreen && TimerSession.ColorFor(1) == TimerSession.Red, "timer colors run from pale green to red");
        Check(TimerSession.ColorFor(0.25) == TimerSession.Green && TimerSession.ColorFor(0.5) == TimerSession.Yellow && TimerSession.ColorFor(0.75) == TimerSession.Orange, "timer darkens to green, is yellow at half time, then orange");
        var mid = TimerSession.ColorFor(0.375);
        Check(mid.R > TimerSession.Green.R && mid.R < TimerSession.Yellow.R, "timer colors blend gradually between stops");

        CheckTimerWindow();
        CheckTimerSettings();
    }

    static void CheckTimerWindow()
    {
        var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var session = new TimerSession(() => now);
        int sounds = 0;
        var saved = new List<int>();
        var window = new TimerWindow(1, saved.Add, () => sounds++, session);
        try
        {
            var action = (Button)window.FindName("ActionButton");
            var text = (TextBlock)window.FindName("TimeText");
            var minutes = (Button)window.FindName("MinutesButton");
            var label = (TextBlock)window.FindName("MinutesLabel");
            Check((string)action.Content == "Start focus time" && text.Text == "01:00" && label.Text == "1 min focus", "timer window starts idle");
            Check(window.Background is SolidColorBrush { Color: var idle } && idle == Colors.White, "timer window launches white");
            window.SetMinutes(5);
            Check(label.Text == "5 min focus" && saved.SequenceEqual(new[] { 5 }), "changing minutes updates the label and is saved");
            action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(session.Minutes == 5 && (string)action.Content == "Pause" && text.Text == "05:00", "starting uses the chosen minutes");
            Check(!minutes.IsEnabled, "minutes are locked while counting");
            window.SetMinutes(9);
            Check(session.Minutes == 5, "minutes cannot change while counting");
            Check(window.Background is SolidColorBrush { Color: var c } && c == TimerSession.ColorFor(0), "countdown starts green");
            now += TimeSpan.FromMinutes(2.5);
            session.Tick();
            action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check((string)action.Content == "Resume" && session.State == TimerState.Paused, "pause changes the button to Resume");
            action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            now += TimeSpan.FromMinutes(3);
            session.Tick();
            window.ApplyAppearance(Brushes.Khaki, Brushes.Khaki, Brushes.Black, 1);
            Check(session.State == TimerState.Overtime && sounds == 1 && (string)action.Content == "Start focus time" &&
                  window.Background is SolidColorBrush { Color: var w } && w == Colors.White && text.Text == "00:30",
                "finishing plays the sound once, turns the window white, and counts up");
            Check(minutes.IsEnabled, "minutes unlock after the timer finishes");
        }
        finally { window.Close(); }
    }

    static void CheckTimerSettings()
    {
        var path = Storage.SettingsPath;
        var backup = Backup(path);
        try
        {
            Check(new AppearanceSettings().TimerMinutes == 25, "timer length defaults to 25 minutes");
            Storage.SaveSettings(new AppearanceSettings { TimerMinutes = 45 });
            var loaded = Storage.LoadSettings();
            Check(loaded.TimerMinutes == 45 && File.ReadAllText(path).Contains("timerMinutes: 45"), "timer length persists under a camelCase key");
            Check(loaded.Copy().TimerMinutes == 45, "settings copies keep the timer length");
            File.WriteAllText(path, "timerMinutes: 500\n");
            Check(Storage.LoadSettings().TimerMinutes == 180, "out-of-range stored timer lengths clamp");
            File.WriteAllText(path, "opacity: 0.9\n");
            Check(Storage.LoadSettings().TimerMinutes == 25, "settings without a timer length use the default");
        }
        finally { Restore(path, backup); }
    }
}
