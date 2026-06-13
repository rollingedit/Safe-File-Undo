using System.Windows;

namespace SafeOps.Desktop;

public partial class ProgressWindow : Window
{
    public ProgressWindow(string title, string detail)
    {
        InitializeComponent();
        TitleText.Text = title;
        DetailText.Text = detail;
    }
}
