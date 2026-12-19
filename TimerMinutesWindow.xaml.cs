using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace StickyTodo;

public partial class TimerMinutesWindow : Window
{
    public int Minutes { get; private set; }

    public TimerMinutesWindow(int minutes)
    {
        InitializeComponent();
        Minutes = minutes;
        MinutesBox.Text = minutes.ToString();
        Loaded += (_, _) => { MinutesBox.Focus(); MinutesBox.SelectAll(); };
    }

    static bool TryParse(string text, out int value) =>
        int.TryParse(text, out value) && value is >= TimerSession.MinMinutes and <= TimerSession.MaxMinutes;

    void Minutes_PreviewTextInput(object sender, TextCompositionEventArgs e) => e.Handled = !e.Text.All(char.IsAsciiDigit);

    void Minutes_TextChanged(object sender, TextChangedEventArgs e)
    {
        var valid = TryParse(MinutesBox.Text, out _);
        SaveButton.IsEnabled = valid;
        MinutesError.Visibility = valid ? Visibility.Collapsed : Visibility.Visible;
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!TryParse(MinutesBox.Text, out var value)) return;
        Minutes = value;
        DialogResult = true;
    }
}
