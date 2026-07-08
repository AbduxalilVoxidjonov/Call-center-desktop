using System.Windows;
using System.Windows.Controls;

namespace CallSentry.App.Views;

/// <summary>DataContext is a HistoryViewModel, assigned by ShellWindow's constructor.</summary>
public partial class HistoryView : UserControl
{
    public HistoryView()
    {
        InitializeComponent();
    }

    private void PlayButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            RecordingPlayer.Play();
        }
        catch
        {
            // No recording loaded / unsupported codec — nothing to do beyond staying silent here.
        }
    }

    private void PauseButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            RecordingPlayer.Pause();
        }
        catch
        {
            // No recording loaded — ignore.
        }
    }
}
