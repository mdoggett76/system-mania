using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace SystemMania;

public enum MessageBoxButton { OK, OKCancel, YesNo }
public enum MessageBoxImage { Error, Question, Warning, Information }
public enum MessageBoxResult { None, OK, Cancel, Yes, No }

/// <summary>A message or a question in the app's own look. Closing it with the cross or Escape is the cautious answer.</summary>
public class MessageBox : ManiaWindow
{
    private MessageBoxResult _result;

    private MessageBox(string text, string title, MessageBoxButton buttons, MessageBoxImage image, MessageBoxResult standard)
    {
        Title = title;
        SizeToContent = SizeToContent.WidthAndHeight;
        MinWidth = 340;
        MaxWidth = 620;
        MaxHeight = 760;
        CanResize = false;
        ShowInTaskbar = false;
        _result = buttons switch { MessageBoxButton.YesNo => MessageBoxResult.No, MessageBoxButton.OKCancel => MessageBoxResult.Cancel, _ => MessageBoxResult.OK };

        var (mark, colour) = image switch
        {
            MessageBoxImage.Error => ("✕", "Bad"), MessageBoxImage.Warning => ("▲", "Warn"),
            MessageBoxImage.Question => ("?", "Accent"), _ => ("i", "Accent"),
        };
        var sign = Ui.Text(mark, 24, true, colour);
        sign.Width = 40;
        sign.VerticalAlignment = VerticalAlignment.Top;
        var words = new SelectableTextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 13, LineHeight = 19, Margin = new Thickness(0, 4, 0, 0) };
        words.UseResource(TextBlock.ForegroundProperty, "Ink");
        words.UseResource(SelectableTextBlock.SelectionBrushProperty, "SelectionBg");
        var top = new DockPanel { Margin = new Thickness(24, 20, 24, 20) };
        DockPanel.SetDock(sign, Dock.Left);
        top.Children.Add(sign);
        top.Children.Add(Ui.Scroll(words));

        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var answers = buttons switch
        {
            MessageBoxButton.YesNo => new[] { (MessageBoxResult.Yes, "Yes"), (MessageBoxResult.No, "No") },
            MessageBoxButton.OKCancel => new[] { (MessageBoxResult.OK, "OK"), (MessageBoxResult.Cancel, "Cancel") },
            _ => new[] { (MessageBoxResult.OK, "OK") },
        };
        if (standard == MessageBoxResult.None) standard = answers[0].Item1;
        Button? first = null;
        foreach (var (result, label) in answers)
        {
            var button = Ui.Button(label, () => { _result = result; Close(); }, primary: result == standard);
            button.Margin = default;
            button.MinWidth = 84;
            button.IsDefault = result == standard;
            button.IsCancel = result is MessageBoxResult.No or MessageBoxResult.Cancel || answers.Length == 1;
            if (result == standard) first = button;
            row.Children.Add(button);
        }
        var bar = new Border { Child = row, Padding = new Thickness(20, 12, 20, 12), BorderThickness = new Thickness(0, 1, 0, 0) };
        bar.UseResource(Border.BackgroundProperty, "Surface");
        bar.UseResource(Border.BorderBrushProperty, "Line");
        var layout = new DockPanel();
        DockPanel.SetDock(bar, Dock.Bottom);
        layout.Children.Add(bar);
        layout.Children.Add(top);
        Content = layout;
        Opened += (_, _) => first?.Focus(NavigationMethod.Tab);
    }

    /// <summary>Shows the message and waits for the answer.</summary>
    /// <param name="standard">The answer Enter gives; the first button when it is left out.</param>
    public static async Task<MessageBoxResult> ShowAsync(Window? owner, string text, string title, MessageBoxButton buttons,
        MessageBoxImage image, MessageBoxResult standard = MessageBoxResult.None)
    {
        var box = new MessageBox(text, title, buttons, image, standard);
        await box.ShowOver(owner);
        return box._result;
    }
}
