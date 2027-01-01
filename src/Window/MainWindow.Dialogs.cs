using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace N1XLaunch;

/// <summary>The box that asks a question, with its text fields.</summary>
public partial class MainWindow
{
    /// <summary>What the keyboard was on before the question.</summary>
    IInputElement? _before;

    public void Tell(string title, string text) { if (_asking == null) _ = Ask(title, text, "OK"); }

    /// <summary>Like Tell, but waits until no question is open, for something that must not be missed.</summary>
    Task TellNext(string title, string text) => AskNext(title, text, "OK");

    /// <summary>Like Ask, but waits until no question is open. For a question after other work, when a message can have opened.</summary>
    async Task<int> AskNext(string title, string text, params string[] buttons)
    {
        // Several can wait for the same question. The first one to go on opens the next, so the others look again.
        while (_asking is { } open) await open.Task;
        return await Ask(title, text, buttons);
    }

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
        _before = FocusManager.GetFocusedElement(this);
        var boxes = Fields.Children.OfType<TextBox>().ToList();
        UIElement first = boxes.Find(b => b.ToolTip != null) ?? boxes.FirstOrDefault() ?? (UIElement)AskButtons.Children[0]; // one with a mistake
        // A screen reader only reads what gets the focus. A field with a mistake has that as its tooltip, which it reads instead.
        foreach (var box in boxes) AutomationProperties.SetHelpText(box, "");
        if (first is not TextBox { ToolTip: not null }) AutomationProperties.SetHelpText(first, $"{title}\n{text}".Trim());
        Dispatcher.BeginInvoke(() =>
        {
            AskScroll.Focusable = AskScroll.ScrollableHeight > 0; // so that the keyboard can scroll a long text
            first.Focus();
        }, DispatcherPriority.Input);
        return (_asking = new()).Task;
    }

    void Answer(int n)
    {
        var asked = _asking;
        _asking = null; // first, because the code that waits for the answer may ask the next question at once
        Overlay.Visibility = Visibility.Collapsed;
        _before?.Focus(); // so that the keyboard goes on from the same button
        asked?.SetResult(n);
    }

    TextBox Field(string label, string value)
    {
        var box = new TextBox { Text = value };
        AutomationProperties.SetName(box, label);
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

    bool ReadPort(TextBox? box, out int port, bool required = false)
    {
        port = 0;
        if (box == null) return true;
        bool empty = box.Text.Trim() == "";
        int? number = Tool.ParsePort(box.Text);
        bool valid = empty ? !required : number != null;
        Mark(box, valid ? null : "Enter a number from 1 to 65535.");
        port = number ?? 0;
        return valid;
    }

    /// <summary>Shows below a field what is wrong with it. Null when it is right. Screen readers read the tooltip.</summary>
    void Mark(TextBox box, string? mistake)
    {
        int below = Fields.Children.IndexOf(box) + 1;
        if (box.ToolTip != null) Fields.Children.RemoveAt(below);
        box.ToolTip = mistake;
        if (mistake == null)
        {
            box.ClearValue(Control.BorderBrushProperty);
            return;
        }
        var bad = (Brush)FindResource("Bad");
        box.BorderBrush = bad;
        Fields.Children.Insert(below, new TextBlock { Text = mistake, Foreground = bad, Margin = new(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap });
    }
}
