using System.IO;
using System.Windows;

namespace SafeOps.Desktop;

public partial class CtrlZUndoDialog : Window
{
    public CtrlZUndoDialog(OwnedUndoPreview preview)
    {
        InitializeComponent();
        OperationText.Text = GetDialogTitle(preview);
        MessageText.Text = CompactVisibleMessage(preview.Message);
        DetailsText.Text = preview.Details;
    }

    public static bool Confirm(Window owner, OwnedUndoPreview preview)
    {
        var dialog = new CtrlZUndoDialog(preview)
        {
            Owner = owner
        };

        return dialog.ShowDialog() == true;
    }

    private void RejectButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private void RunUndoButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }

    private static string GetDialogTitle(OwnedUndoPreview preview)
    {
        int separator = preview.Message.IndexOf(':', StringComparison.Ordinal);
        string title = separator > 0 ? preview.Message[..separator] : $"Undo Safe {preview.Operation}";
        return title.EndsWith("?", StringComparison.Ordinal) ? title : $"{title}?";
    }

    private static string CompactVisibleMessage(string message)
    {
        var builder = new System.Text.StringBuilder(message.Length);
        int index = 0;
        while (index < message.Length)
        {
            int start = message.IndexOf('"', index);
            if (start < 0)
            {
                builder.Append(message[index..]);
                break;
            }

            int end = message.IndexOf('"', start + 1);
            if (end < 0)
            {
                builder.Append(message[index..]);
                break;
            }

            builder.Append(message[index..(start + 1)]);
            builder.Append(ShortenPath(message[(start + 1)..end]));
            builder.Append('"');
            index = end + 1;
        }

        return builder.ToString();
    }

    private static string ShortenPath(string value)
    {
        if (!Path.IsPathFullyQualified(value))
        {
            return value;
        }

        char[] separators = ['\\', '/'];
        string[] parts = value.Split(separators, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length <= 4)
        {
            return value;
        }

        string separator = value.Contains('\\', StringComparison.Ordinal) ? "\\" : "/";
        return "..." + separator + string.Join(separator, parts.TakeLast(3));
    }
}
