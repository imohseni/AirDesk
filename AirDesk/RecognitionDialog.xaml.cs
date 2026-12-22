using System.Windows;

namespace AirDesk;

public partial class RecognitionDialog : Window
{
    public string Token => TokenBox.Password.Trim();
    public bool Automatic => AutoBox.IsChecked == true;
    public bool RequestNow { get; private set; }
    public RecognitionDialog(string token, bool automatic) {
        InitializeComponent(); TokenBox.Password = token; AutoBox.IsChecked = automatic;
    }
    private void Approve(object sender, RoutedEventArgs e) {
        if (Automatic && Token.Length == 0) { ErrorText.Text = "Enter your AudD token to enable automatic identification."; return; }
        DialogResult = true;
    }
    private void Identify(object sender, RoutedEventArgs e) {
        RequestNow = true; Approve(sender, e);
    }
}
