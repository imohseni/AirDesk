using System.Windows;

namespace PopCornAirplay;

public partial class RecognitionDialog : Window
{
    public string Token => TokenBox.Password.Trim();
    public bool Automatic => AutoBox.IsChecked == true;
    public bool RequestNow { get; private set; }
    public RecognitionDialog(string token, bool automatic) {
        InitializeComponent(); TokenBox.Password = token; AutoBox.IsChecked = automatic;
    }
    private void Complete(bool identify) {
        if (Automatic && Token.Length == 0) { ErrorText.Text = "Enter your AudD token to enable automatic identification."; return; }
        RequestNow = identify;
        DialogResult = true;
    }
    private void Approve(object sender, RoutedEventArgs e) => Complete(false);
    private void Identify(object sender, RoutedEventArgs e) => Complete(true);
}
