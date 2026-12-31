using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace N1XLaunch;

/// <summary>The box that asks a question, with its text fields.</summary>
public partial class MainWindow
{
    public void Tell(string title, string text) { if (_asking == null) _ = Ask(title, text, "OK"); }

    /// <summary>Shows a question and returns the index of the button used, or -1 for Esc.</summary>
    Task<int> Ask(string title, string text, params string[] buttons)
    {
        if (_asking != null) return Task.FromResult(-1);
        AskTitle.Text = title;
        AskText.Text = text;
        AskText.Visibility = text == "" ? Visibility.Collapsed : Visibility.Visible;
        AskButtons.Children.Clear();
        for (int i = 0; i < buttons.Length; i++)
        {
            if (buttons[i] == "") continue;
            int n = i;
            var b = new Button { Content = buttons[i], Margin = new(8, 0, 0, 0), IsDefault = i == 0 };
            if (i == 0) b.Style = (Style)FindResource("Primary");
            b.Click += (_, _) => Answer(n);
            AskButtons.Children.Add(b);
        }
        Overlay.Visibility = Visibility.Visible;
        UIElement first = Fields.Children.OfType<TextBox>().FirstOrDefault() ?? (UIElement)AskButtons.Children[0];
        Dispatcher.BeginInvoke(() => first.Focus(), DispatcherPriority.Input);
        return (_asking = new()).Task;
    }

    void Answer(int n)
    {
        var asked = _asking;
        _asking = null; // first, because the code that waits for the answer may ask the next question at once
        Overlay.Visibility = Visibility.Collapsed;
        asked?.SetResult(n);
    }

    TextBox Field(string label, string value)
    {
        var box = new TextBox { Text = value };
        System.Windows.Automation.AutomationProperties.SetName(box, label);
        Fields.Children.Add(new TextBlock
        {
            Text = label,
            Foreground = (Brush)FindResource("Dim"),
            Margin = new(0, 10, 0, 4),
            TextWrapping = TextWrapping.Wrap,
        });
        Fields.Children.Add(box);
        return box;
    }

    static bool ReadPort(TextBox? box, out int port)
    {
        port = 0;
        if (box == null || box.Text.Trim() == "") return true;
        if (Tool.ParsePort(box.Text) is not { } valid)
        {
            PortError(box);
            return false;
        }
        port = valid;
        return true;
    }

    static void PortError(TextBox box)
    {
        box.BorderBrush = (Brush)App.Current.Resources["Bad"];
        box.ToolTip = "Enter a number from 1 to 65535";
    }
}
