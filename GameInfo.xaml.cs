using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace SaveDrop;

public partial class GameInfo : UserControl
{
    // Allow crossing the small gap between the icon and the popup.
    private readonly DispatcherTimer close = new() { Interval = TimeSpan.FromMilliseconds(150) };

    public GameInfo()
    {
        InitializeComponent();
        close.Tick += (_, _) => Hide();
        Unloaded += (_, _) => Hide();
        IsVisibleChanged += (_, _) => { if (!IsVisible) Hide(); };
    }

    private void Open(object sender, MouseEventArgs e)
    {
        close.Stop();
        Tip.IsOpen = true;
    }

    private void Leave(object sender, RoutedEventArgs e) => close.Start();

    private void Info_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        close.Stop();
        Tip.IsOpen = Info.IsMouseOver || !Tip.IsOpen;
    }

    private void Hide_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        Hide();
    }

    private void KeyPressed(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || !Tip.IsOpen) return;
        e.Handled = true;
        Hide();
    }

    private void Hide()
    {
        close.Stop();
        Tip.IsOpen = false;
    }
}
