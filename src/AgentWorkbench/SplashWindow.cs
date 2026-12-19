using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AgentWorkbench;

// SplashWindow stands in for the main window while WebView2 starts.
//
// The main window cannot show its own splash then: WebView2's browser process
// puts a plain white window on screen while it starts, and that window covers
// anything the main window draws, because the browser surface and the white
// window that precedes it are child windows WPF cannot paint over, make
// transparent or move out of the way. Keeping the main window hidden until the
// page is ready is the only way that white never shows.
internal sealed class SplashWindow : Window
{
    private static SplashWindow? standing;

    private SplashWindow()
    {
        Title = "Agent Workbench";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Width = 360;
        Height = 200;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Theme.Background;
        Content = Build();
    }

    private static StackPanel Build()
    {
        var panel = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        try
        {
            panel.Children.Add(new Image
            {
                Source = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/app.png")),
                Width = 56,
                Height = 56,
            });
        }
        catch (Exception)
        {
            // No icon in a trimmed build: the text alone is enough.
        }
        panel.Children.Add(new TextBlock
        {
            Text = "Agent Workbench",
            Foreground = Theme.Foreground,
            FontSize = 17,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 12, 0, 10),
        });
        panel.Children.Add(new ProgressBar
        {
            IsIndeterminate = true,
            Width = 150,
            Height = 3,
            Foreground = Theme.Muted,
            Background = Theme.Border,
            BorderThickness = new Thickness(0),
        });
        return panel;
    }

    // ShowStanding shows the splash window, replacing any earlier one. It takes
    // no owner: an owned window is hidden with its owner, and the owner here is
    // hidden on purpose until the page is ready.
    public static void ShowStanding()
    {
        CloseStanding();
        var window = new SplashWindow();
        standing = window;
        window.Show();
    }

    // CloseStanding closes the splash window, if one stands.
    public static void CloseStanding()
    {
        if (standing == null)
        {
            return;
        }
        var window = standing;
        standing = null;
        try
        {
            window.Close();
        }
        catch (InvalidOperationException)
        {
            // Already closing: nothing left to do.
        }
    }
}
