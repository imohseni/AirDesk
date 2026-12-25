using System.Windows;

namespace PopCornAirplay;

public partial class AlignTimeDialog : Window
{
    public double Position { get; private set; }
    public AlignTimeDialog() { InitializeComponent(); TimeBox.SelectAll(); TimeBox.Focus(); }
    private void Apply(object sender, RoutedEventArgs e) {
        if (MusicRecognition.ParseTimecode(TimeBox.Text.Trim()) is not double seconds) {
            ErrorLabel.Text = "Enter a time such as 1:35 or 1:02:30."; return;
        }
        Position = seconds; DialogResult = true;
    }
}
