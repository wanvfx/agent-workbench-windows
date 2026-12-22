using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace AgentWorkbench;

// SplashWindow stands in for the main window while WebView2 starts.
//
// The main window cannot show its own splash then: WebView2's browser process
// puts a plain white window on screen while it starts, and that window covers
// anything the main window draws, because the browser surface and the white
// window that precedes it are child windows WPF cannot paint over, make
// transparent or move out of the way. Keeping the main window hidden until the
// page is ready is the only way that white never shows.
//
// Everything the app takes to start therefore happens on this window, and only
// on this window: the page reports its stages here (SetStage), and a page that
// stops answering is reported here too (ShowProblem) rather than by opening the
// main window early. Two loading screens — this one, then the page's own
// connecting card — was the old behaviour when a cold start outran a short
// timeout.
internal sealed class SplashWindow : Window
{
    private static SplashWindow? standing;

    // The progress bar's own colours, frozen once. The bar is 3px high, so its
    // track is what is seen most of the time: it is the line under the icon and
    // has to read as a line, not as a dark shadow. Theme.Border (64,64,64) sat
    // only two steps off the dark splash's (32,32,32) and vanished into it —
    // the black bar under the icon. Track and mover are now a clear step away
    // from the background in both themes.
    // Contrast against the splash: dark track 4.0, dark mover 9.7; light track
    // 1.4, light mover 6.9. On dark the track has to carry the line (the mover
    // is only there while it passes), on light the mover does.
    private static readonly Brush DarkTrack = Frozen(Color.FromRgb(125, 125, 125));
    private static readonly Brush DarkMover = Frozen(Color.FromRgb(205, 205, 205));
    private static readonly Brush LightTrack = Frozen(Color.FromRgb(216, 216, 216));
    private static readonly Brush LightMover = Frozen(Color.FromRgb(90, 90, 90));

    // The controls the stage and the problem change, on the standing window.
    private TextBlock? stageText;
    private ProgressBar? bar;
    private TextBlock? title;
    private Grid? retryRow;
    private Action? retry;

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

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

    private StackPanel Build()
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
                // The mark as vectors, in this theme's palette (BrandMark). The
                // bitmap it replaces had one palette and its bench was
                // invisible on the dark splash. 64 is 16 x 4: the design's 16
                // pixel square scales by a whole number, so its pixel edges
                // stay on the device grid instead of being resampled.
                Source = BrandMark.Image,
                Width = 64,
                Height = 64,
            });
        }
        catch (Exception)
        {
            // No icon in a trimmed build: the text alone is enough.
        }
        title = new TextBlock
        {
            Text = "Agent Workbench",
            Foreground = Theme.Foreground,
            FontSize = 17,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 12, 0, 10),
        };
        panel.Children.Add(title);
        bar = new ProgressBar
        {
            IsIndeterminate = true,
            Width = 150,
            Height = 3,
            // See DarkTrack and the notes above it: the page's own border
            // colour was the black bar.
            Foreground = Theme.IsLightTheme ? LightMover : DarkMover,
            Background = Theme.IsLightTheme ? LightTrack : DarkTrack,
            BorderThickness = new Thickness(0),
        };
        panel.Children.Add(bar);
        // What the start is doing now: the page reports each stage. A cold
        // start waits for the session list, which can run for seconds on a
        // disk that has not been read yet, and a silent bar reads as a hang.
        stageText = new TextBlock
        {
            Text = Stages.Opening,
            Foreground = Theme.Muted,
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 10, 0, 0),
            // A fixed height keeps the mark from moving as the word changes.
            MinHeight = 16,
        };
        panel.Children.Add(stageText);
        // Shown only when the start stops answering (ShowProblem): a line, then
        // a button. Collapsed, it takes no room, so the loading state is what
        // the window is until something goes wrong.
        retryRow = new Grid { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 8, 0, 0) };
        var retryButton = new Button
        {
            Content = "Try again",
            Padding = new Thickness(16, 5, 16, 5),
            HorizontalAlignment = HorizontalAlignment.Center,
            Background = Theme.IsLightTheme ? LightTrack : DarkTrack,
            Foreground = Theme.Foreground,
            BorderThickness = new Thickness(0),
        };
        retryButton.Click += (_, _) => OnRetry();
        retryRow.Children.Add(retryButton);
        panel.Children.Add(retryRow);
        return panel;
    }

    private void OnRetry()
    {
        // Back to looking like a start in progress, then hand it to whoever
        // started the load.
        ShowStage(Stages.Opening);
        var again = retry;
        retry = null;
        again?.Invoke();
    }

    // ShowStage tells the page which step it is on. Only the text changes: the
    // bar stays indeterminate, because a real fraction of a start it does not
    // own would be a guess.
    public static void SetStage(string stage)
    {
        var window = standing;
        if (window == null)
        {
            return;
        }
        window.Dispatcher.BeginInvoke(
            DispatcherPriority.Normal,
            new Action(() => window.ShowStage(stage)));
    }

    private void ShowStage(string stage)
    {
        if (stageText != null)
        {
            stageText.Text = stage;
        }
        if (retryRow != null)
        {
            retryRow.Visibility = Visibility.Collapsed;
        }
        if (bar != null)
        {
            bar.Visibility = Visibility.Visible;
            bar.IsIndeterminate = true;
        }
        if (title != null)
        {
            title.Text = "Agent Workbench";
        }
    }

    // ShowProblem is a start that has stopped answering. The splash stays, the
    // bar goes, and a retry appears: the main window is not opened, so what the
    // page shows behind it is never mistaken for a second loading screen.
    public static void ShowProblem(string message, Action onRetry)
    {
        var window = standing;
        if (window == null)
        {
            return;
        }
        window.Dispatcher.BeginInvoke(
            DispatcherPriority.Normal,
            new Action(() =>
            {
                if (window.stageText != null)
                {
                    window.stageText.Text = message;
                }
                if (window.bar != null)
                {
                    window.bar.Visibility = Visibility.Collapsed;
                }
                if (window.title != null)
                {
                    window.title.Text = "Agent Workbench";
                }
                if (window.retryRow != null)
                {
                    window.retryRow.Visibility = Visibility.Visible;
                }
                window.retry = onRetry;
            }));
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

// Stages are the words the splash shows. The page reports them as it connects,
// so what the wait is for is on screen rather than implied.
internal static class Stages
{
    public const string Opening = "Starting…";
    public const string Connecting = "Connecting to the workbench…";
    public const string Sessions = "Reading your sessions…";
    public const string Painting = "Opening the workbench…";
}
