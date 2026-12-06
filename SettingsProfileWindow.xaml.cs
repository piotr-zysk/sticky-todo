using System.Windows;
using System.Windows.Controls;

namespace StickyTodo;

public partial class SettingsProfileWindow : Window
{
    readonly bool _save;
    readonly HashSet<string> _titles;

    internal string ProfileTitle => (ProfileSelector.SelectedItem as ComboBoxItem)?.Tag as string ?? NewTitle.Text.Trim();
    internal bool Overwrite => _save && ProfileSelector.SelectedIndex > 0;

    internal SettingsProfileWindow(IEnumerable<string> titles, bool save)
    {
        _save = save;
        var orderedTitles = titles.OrderBy(title => title, StringComparer.CurrentCultureIgnoreCase).ToList();
        _titles = new(orderedTitles, StringComparer.OrdinalIgnoreCase);
        InitializeComponent();
        Title = save ? "Save profile" : "Load profile";
        ProfileLabel.Content = save ? "Create or overwrite a profile" : "Profile";
        if (save) ProfileSelector.Items.Add(new ComboBoxItem { Content = "Create a new profile" });
        foreach (var title in orderedTitles)
            ProfileSelector.Items.Add(new ComboBoxItem { Content = title, Tag = title });

        ProfileSelector.SelectedIndex = save ? 0 : -1;
        Loaded += (_, _) =>
        {
            if (_save) NewTitle.Focus();
            else ProfileSelector.Focus();
        };
        UpdateControls();
    }

    void Selection_Changed(object sender, SelectionChangedEventArgs e) => UpdateControls();

    void Title_Changed(object sender, TextChangedEventArgs e) => UpdateControls();

    void UpdateControls()
    {
        if (!IsInitialized) return;
        bool create = _save && !Overwrite;
        bool duplicate = create && _titles.Contains(ProfileTitle);
        NewTitlePanel.Visibility = create ? Visibility.Visible : Visibility.Collapsed;
        DuplicateTitle.Visibility = duplicate ? Visibility.Visible : Visibility.Collapsed;
        ConfirmButton.Content = _save ? Overwrite ? "Overwrite" : "Save" : "Load";
        ConfirmButton.IsEnabled = create ? ProfileTitle.Length > 0 && !duplicate : ProfileSelector.SelectedIndex >= 0;
    }

    void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
