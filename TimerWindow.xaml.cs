using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace StickyTodo;

public partial class TimerWindow : Window
{
    const double BaseMinWidth = 320;
    static readonly Brush WhiteHeader = new SolidColorBrush(Color.FromRgb(0xF2, 0xF2, 0xF2)), DarkForeground = new SolidColorBrush(ColorHelper.ForegroundFor(Colors.White));
    readonly TimerSession _session;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    readonly Action<int>? _saveMinutes;
    double _zoom = 1, _baseWidth = 800, _appliedWidth = double.NaN;
    bool _sizeUpdatePending;

    public bool IsDocked { get; private set; } = true;
    public Action? PlacementRequested { get; set; }
    public TimerSession Session => _session;

    public TimerWindow() : this(TimerSession.DefaultMinutes, null) { }

    public TimerWindow(int minutes, Action<int>? saveMinutes, Action? playSound = null, TimerSession? session = null)
    {
        InitializeComponent();
        _session = session ?? new TimerSession();
        _session.Minutes = minutes;
        _saveMinutes = saveMinutes;
        var sound = playSound ?? (() => System.Media.SystemSounds.Exclamation.Play());
        _session.Finished += () => sound();
        _timer.Tick += (_, _) => { _session.Tick(); Refresh(); };
        _timer.Start();
        Closed += (_, _) => { _timer.Stop(); _session.Stop(); };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Close();
        };
        SizeChanged += (_, e) =>
        {
            if (e.WidthChanged && Math.Abs(e.NewSize.Width - _appliedWidth) > 0.5)
            {
                _baseWidth = e.NewSize.Width / _zoom;
                ScheduleSizeUpdate();
            }
            if (IsDocked) PlacementRequested?.Invoke();
        };
        Loaded += (_, _) => UpdateWindowSize();
        Refresh();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ((HwndSource)PresentationSource.FromVisual(this)).AddHook((IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
        {
            const int WM_NCHITTEST = 0x0084;
            if (msg != WM_NCHITTEST) return IntPtr.Zero;
            // Height follows the content; only the left and right edges resize.
            var x = PointFromScreen(new Point((short)((long)lParam & 0xFFFF), 0)).X;
            handled = true;
            return (IntPtr)(x < 5 ? 10 : x > ActualWidth - 5 ? 11 : 1);
        });
    }

    public void MoveTo(Point point)
    {
        Left = point.X;
        Top = point.Y;
    }

    public void ApplyAppearance(Brush background, Brush header, Brush foreground, double opacity, double zoom = 1)
    {
        // The timer owns its colors (white when idle, gradient while counting), so only opacity and zoom follow the app.
        Opacity = opacity;
        if (zoom != _zoom)
        {
            _zoom = zoom;
            Zoom.Apply(RootPanel, zoom);
        }
        Refresh();
        UpdateWindowSize();
    }

    void ScheduleSizeUpdate()
    {
        if (_sizeUpdatePending) return;
        _sizeUpdatePending = true;
        Dispatcher.BeginInvoke(() => { _sizeUpdatePending = false; if (IsLoaded) UpdateWindowSize(); }, DispatcherPriority.Loaded);
    }

    void UpdateWindowSize()
    {
        var area = WindowPlacement.WorkArea(IsDocked && Owner != null ? Owner : this);
        _appliedWidth = Zoom.Fit(Math.Max(BaseMinWidth, _baseWidth), _zoom, area.Width);
        // A shown SizeToContent window ignores Width changes and does not refit after a transform change,
        // so switch to Manual, resize, then re-arm height fitting.
        SizeToContent = SizeToContent.Manual;
        MinWidth = Zoom.Fit(BaseMinWidth, _zoom, area.Width);
        MaxWidth = area.Width;
        Width = _appliedWidth;
        SizeToContent = SizeToContent.Height;
    }

    static string Format(TimeSpan span)
    {
        var total = (int)Math.Ceiling(span.TotalSeconds);
        return $"{total / 60:00}:{total % 60:00}";
    }

    void Refresh()
    {
        var state = _session.State;
        TimeText.Text = Format(state == TimerState.Overtime ? TimeSpan.FromSeconds(Math.Floor(_session.Overtime.TotalSeconds)) : _session.Remaining);
        ActionButton.Content = state switch
        {
            TimerState.Running => "Pause",
            TimerState.Paused => "Resume",
            _ => "Start focus time"
        };
        MinutesButton.IsEnabled = state is TimerState.Idle or TimerState.Overtime;
        MinutesLabel.Text = $"{_session.Minutes} min focus";
        Brush background = Brushes.White, header = WhiteHeader, foreground = DarkForeground;
        if (state is TimerState.Running or TimerState.Paused)
        {
            var color = TimerSession.ColorFor(_session.Progress);
            background = new SolidColorBrush(color);
            header = new SolidColorBrush(Color.FromRgb((byte)(color.R * 0.95), (byte)(color.G * 0.95), (byte)(color.B * 0.95)));
            foreground = new SolidColorBrush(ColorHelper.ForegroundFor(color));
        }
        Background = background;
        HeaderBar.Background = header;
        Foreground = foreground;
    }

    void Minutes_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_session.State is TimerState.Running or TimerState.Paused) return;
        var dialog = new TimerMinutesWindow(_session.Minutes) { Owner = this };
        if (dialog.ShowDialog() == true) SetMinutes(dialog.Minutes);
    }

    // Applies and persists a new focus length; ignored while a countdown is active.
    public void SetMinutes(int minutes)
    {
        if (_session.State is TimerState.Running or TimerState.Paused) return;
        _session.Minutes = minutes;
        _saveMinutes?.Invoke(_session.Minutes);
        Refresh();
    }

    void Action_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        switch (_session.State)
        {
            case TimerState.Running: _session.Pause(); break;
            case TimerState.Paused: _session.Resume(); break;
            default:
                _session.Start();
                break;
        }
        Refresh();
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
