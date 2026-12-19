using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace StickyTodo;

public partial class SettingsWindow : Window
{
    readonly Action<AppearanceSettings> _preview;
    bool _updating;
    readonly GoogleConnection? _google;
    CancellationTokenSource? _signInCancellation;
    public AppearanceSettings Settings { get; private set; }

    public SettingsWindow(AppearanceSettings settings, Action<AppearanceSettings> preview, GoogleConnection? google = null)
    {
        _google = google;
        Settings = settings.Copy();
        _preview = preview;
        InitializeComponent();
        SetControls();
        UpdateGoogleControls();
        Closing += (_, _) => _signInCancellation?.Cancel();
    }

    void UpdateGoogleControls()
    {
        GoogleStatus.Text = _google?.ConnectionError ?? (_google?.IsSignedIn == true ? $"Signed in: {_google.Account}"
            : _google?.HasConfiguration == true ? "Ready to sign in." : "Import Google Desktop app credentials to enable sign-in.");
        ImportGoogleButton.IsEnabled = _google != null && !_google.IsSignedIn;
        GoogleSignInButton.IsEnabled = _google?.HasConfiguration == true && !_google.IsSignedIn;
        GoogleSignOutButton.Visibility = _google?.IsSignedIn == true ? Visibility.Visible : Visibility.Collapsed;
    }

    void ImportGoogle_Click(object sender, RoutedEventArgs e)
    {
        var picker = new Microsoft.Win32.OpenFileDialog { Filter = "Google client credentials (*.json)|*.json", Title = "Import Google Desktop app credentials" };
        if (picker.ShowDialog(this) != true) return;
        try { _google!.ImportCredentials(picker.FileName); UpdateGoogleControls(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Google configuration", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    async void GoogleSignIn_Click(object sender, RoutedEventArgs e)
    {
        GoogleActions.IsEnabled = false;
        GoogleStatus.Text = "Complete sign-in in your browser…";
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        _signInCancellation = cancellation;
        try { await _google!.SignInAsync(cancellation.Token); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Google sign-in failed", MessageBoxButton.OK, MessageBoxImage.Error); }
        finally
        {
            _signInCancellation = null;
            GoogleActions.IsEnabled = true;
            UpdateGoogleControls();
        }
    }

    async void GoogleSignOut_Click(object sender, RoutedEventArgs e)
    {
        try { await _google!.SignOutAsync(); UpdateGoogleControls(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Google sign-out failed", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    void GoogleHelp_Click(object sender, RoutedEventArgs e) => MessageBox.Show(this,
        "1. Open console.cloud.google.com and create or select a project.\n" +
        "2. Enable Google Drive API.\n" +
        "3. Configure Google Auth Platform (consent screen). If publishing status is Testing, add your Google account as a test user.\n" +
        "4. Create an OAuth client with application type Desktop app, and download its JSON.\n" +
        "5. Import that JSON here, then sign in. Use the same JSON and Google account on each computer.\n\n" +
        "Testing-mode authorizations may expire after seven days. Sign in again if required.\n\n" +
        "Sync runs from the header button and on close. Completed tasks sync without details.",
        "Google Drive setup", MessageBoxButton.OK, MessageBoxImage.Information);

    void SetControls()
    {
        _updating = true;
        var color = (Color)ColorConverter.ConvertFromString(Settings.BackgroundColor);
        RedSlider.Value = color.R;
        GreenSlider.Value = color.G;
        BlueSlider.Value = color.B;
        HexColor.Text = Settings.BackgroundColor;
        ColorPreview.Background = new SolidColorBrush(color);
        RefreshRecentColors();
        OpacitySlider.Value = Settings.Opacity * 100;
        DeleteRetentionSeconds.Text = Settings.ItemDeleteRetentionSeconds.ToString(CultureInfo.InvariantCulture);
        MaxItemsToDisplay.Text = Settings.MaxItemsToDisplay.ToString(CultureInfo.InvariantCulture);
        DetailsAutoSaveIntervalSeconds.Text = Settings.DetailsAutoSaveIntervalSeconds.ToString(CultureInfo.InvariantCulture);
        BoldHighPriority.IsChecked = Settings.BoldHighPriority;
        ZoomSlider.Value = Settings.ZoomPercent;
        _updating = false;
        UpdateValidation();
    }

    void Color_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updating || !IsInitialized) return;
        Settings.BackgroundColor = $"#{(byte)RedSlider.Value:X2}{(byte)GreenSlider.Value:X2}{(byte)BlueSlider.Value:X2}";
        SetColorControls();
        UpdateValidation();
        _preview(Settings);
    }

    void Hex_Changed(object sender, TextChangedEventArgs e)
    {
        if (_updating || !IsInitialized) return;
        var value = HexColor.Text;
        bool valid = value.Length == 7 && value[0] == '#' &&
            uint.TryParse(value.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _);
        UpdateValidation();
        if (!valid) return;
        Settings.BackgroundColor = value.ToUpperInvariant();
        SetColorControls();
        _preview(Settings);
    }

    void Opacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updating || !IsInitialized) return;
        Settings.Opacity = OpacitySlider.Value / 100;
        UpdateValidation();
        _preview(Settings);
    }

    void SetColorControls()
    {
        _updating = true;
        var color = (Color)ColorConverter.ConvertFromString(Settings.BackgroundColor);
        RedSlider.Value = color.R;
        GreenSlider.Value = color.G;
        BlueSlider.Value = color.B;
        HexColor.Text = Settings.BackgroundColor;
        ColorPreview.Background = new SolidColorBrush(color);
        _updating = false;
    }

    void NumericSettings_Changed(object sender, TextChangedEventArgs e)
    {
        if (_updating || !IsInitialized) return;
        bool valid = TryReadNumericSettings(out var retention, out var maxItems, out var autoSaveInterval);
        UpdateValidation();
        if (!valid) return;
        Settings.ItemDeleteRetentionSeconds = retention;
        Settings.MaxItemsToDisplay = maxItems;
        Settings.DetailsAutoSaveIntervalSeconds = autoSaveInterval;
        _preview(Settings);
    }

    void BoldHighPriority_Changed(object sender, RoutedEventArgs e)
    {
        if (_updating || !IsInitialized) return;
        Settings.BoldHighPriority = BoldHighPriority.IsChecked == true;
        UpdateValidation();
        _preview(Settings);
    }

    void Zoom_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updating || !IsInitialized) return;
        Settings.ZoomPercent = (int)ZoomSlider.Value;
        _preview(Settings);
    }

    bool TryReadNumericSettings(out int retention, out int maxItems, out int autoSaveInterval)
    {
        bool validRetention = int.TryParse(DeleteRetentionSeconds.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out retention) && retention >= 0;
        bool validMaxItems = int.TryParse(MaxItemsToDisplay.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out maxItems) && maxItems is >= 1 and <= 100;
        bool validAutoSave = int.TryParse(DetailsAutoSaveIntervalSeconds.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out autoSaveInterval) && autoSaveInterval is >= 0 and <= 3600;
        return validRetention && validMaxItems && validAutoSave;
    }

    void UpdateValidation()
    {
        bool validColor = HexColor.Text.Length == 7 && HexColor.Text[0] == '#' &&
            uint.TryParse(HexColor.Text.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _);
        bool validRetention = int.TryParse(DeleteRetentionSeconds.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var retention) && retention >= 0;
        bool validMaxItems = int.TryParse(MaxItemsToDisplay.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var maxItems) && maxItems is >= 1 and <= 100;
        bool validAutoSave = int.TryParse(DetailsAutoSaveIntervalSeconds.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var autoSaveInterval) && autoSaveInterval is >= 0 and <= 3600;
        ColorError.Visibility = validColor ? Visibility.Collapsed : Visibility.Visible;
        RetentionError.Visibility = validRetention ? Visibility.Collapsed : Visibility.Visible;
        MaxItemsError.Visibility = validMaxItems ? Visibility.Collapsed : Visibility.Visible;
        AutoSaveIntervalError.Visibility = validAutoSave ? Visibility.Collapsed : Visibility.Visible;
        SaveButton.IsEnabled = validColor && validRetention && validMaxItems && validAutoSave;
        SaveProfileButton.IsEnabled = SaveButton.IsEnabled;
    }

    void DefaultColor_Click(object sender, RoutedEventArgs e)
    {
        Settings.BackgroundColor = new AppearanceSettings().BackgroundColor;
        SetColorControls();
        UpdateValidation();
        _preview(Settings);
    }

    static readonly ControlTemplate BareTextBoxTemplate = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(
        "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='TextBox'>" +
        "<ScrollViewer x:Name='PART_ContentHost' Focusable='False' HorizontalScrollBarVisibility='Hidden' VerticalScrollBarVisibility='Hidden'/>" +
        "</ControlTemplate>");

    void RefreshRecentColors()
    {
        RecentColorsPanel.Children.Clear();
        RecentColorsPanel.ColumnDefinitions.Clear();
        for (int i = 0; i < ColorHelper.MaxRecent * 2 - 1; i++)
            RecentColorsPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = i % 2 == 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(6) });
        int index = 0;
        RecentColorsPanel.Visibility = Settings.RecentColors.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        foreach (var hex in Settings.RecentColors)
        {
            var color = (Color)ColorConverter.ConvertFromString(hex);
            var text = new TextBox
            {
                Text = hex,
                IsReadOnly = true,
                Template = BareTextBoxTemplate,
                FocusVisualStyle = null,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Foreground = new SolidColorBrush(ColorHelper.ForegroundFor(color)),
                Padding = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            System.Windows.Automation.AutomationProperties.SetName(text, "Recent color " + hex);
            var box = new Border
            {
                Background = new SolidColorBrush(color),
                BorderBrush = Brushes.Gray,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(4, 5, 4, 5),
                Cursor = System.Windows.Input.Cursors.Hand,
                Tag = hex,
                Child = text
            };
            box.PreviewMouseLeftButtonUp += RecentColor_Click;
            Grid.SetColumn(box, index++ * 2);
            RecentColorsPanel.Children.Add(box);
        }
    }

    void RecentColor_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is not Border { Tag: string hex, Child: TextBox text } || text.SelectionLength > 0) return;
        Settings.BackgroundColor = hex;
        SetColorControls();
        UpdateValidation();
        _preview(Settings);
    }

    void Reset_Click(object sender, RoutedEventArgs e)
    {
        Settings = new()
        {
            RecentColors = Settings.RecentColors,
            WindowBackgroundColors = Settings.WindowBackgroundColors,
            TaskWindowModes = Settings.TaskWindowModes,
            TaskWindowSubtaskVisibility = Settings.TaskWindowSubtaskVisibility,
            TimerMinutes = Settings.TimerMinutes
        };
        SetControls();
        _preview(Settings);
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!SaveButton.IsEnabled) return;
        Settings.RecentColors = ColorHelper.Remember(Settings.RecentColors, Settings.BackgroundColor);
        try { Storage.SaveSettings(Settings); }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not save settings: {ex.Message}", "Settings", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        DialogResult = true;
    }

    void SaveProfile_Click(object sender, RoutedEventArgs e) => EditProfile(save: true);

    void LoadProfile_Click(object sender, RoutedEventArgs e) => EditProfile(save: false);

    void EditProfile(bool save)
    {
        string caption = save ? "Save profile" : "Load profile";
        try
        {
            var profiles = Storage.LoadSettingsProfiles();
            if (!save && profiles.Count == 0)
            {
                MessageBox.Show(this, "No settings profiles have been saved.", caption, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var dialog = new SettingsProfileWindow(profiles.Keys, save) { Owner = this };
            if (dialog.ShowDialog() != true) return;

            if (save)
            {
                Storage.SaveSettingsProfile(dialog.ProfileTitle, Settings, dialog.Overwrite);
                return;
            }

            if (!Storage.LoadSettingsProfiles().TryGetValue(dialog.ProfileTitle, out var profile))
                throw new System.IO.IOException($"The profile '{dialog.ProfileTitle}' no longer exists.");

            profile?.ApplyTo(Settings);
            SetControls();
            _preview(Settings);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, caption, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
