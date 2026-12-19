using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace AgentWorkbench;

// MainWindow is the page's frame: a WebView2 on the client's own address, a
// title bar in the window's colour, and the two things a desktop shell owes a
// web app — a way in when the page fails to load, and a refresh that keeps the
// page's state.
//
// The window owns nothing else: no menu, no toolbar, no navigation. The page
// is the product (README: "a local-first web workbench"), and the shell's job
// is to make it feel native on Windows 11: system caption colours, the app
// icon, per-monitor DPI from app.manifest, and the WebView2 user data folder
// kept beside the client's data so cookies and caches survive updates.
internal sealed class MainWindow : Window
{
    private const string UserDataFolderName = "webview2";

    private readonly string url;
    private readonly string host;
    private readonly int port;
    private readonly WebView2 web;
    private readonly Grid fallback;

    public MainWindow(string url, string host, int port)
    {
        this.url = url;
        this.host = host;
        this.port = port;
        Title = "Agent Workbench";
        Width = 1280;
        Height = 860;
        MinWidth = 720;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Theme.Background;
        TryIcon();

        // Transparent until the page paints: the WPF system-coloured background
        // shows through, matching the static first-paint screen in index.html.
        web = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.Transparent };
        fallback = new Grid { Visibility = Visibility.Collapsed };
        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(40) };
        stack.Children.Add(new TextBlock
        {
            Text = "The page did not load",
            FontSize = 22,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.Foreground,
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        stack.Children.Add(new TextBlock
        {
            Text = url,
            FontFamily = new FontFamily("Consolas"),
            Margin = new Thickness(0, 8, 0, 16),
            Foreground = Theme.Muted,
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        var retry = new Button { Content = "Try again", Padding = new Thickness(18, 6, 18, 6), HorizontalAlignment = HorizontalAlignment.Center };
        retry.Click += (_, _) => _ = Load();
        stack.Children.Add(retry);
        fallback.Children.Add(stack);

        var root = new Grid();
        root.Children.Add(web);
        root.Children.Add(fallback);
        Content = root;

        Loaded += (_, _) => _ = Load();
    }

    private void TryIcon()
    {
        try
        {
            var uri = new Uri("pack://application:,,,/Assets/app.ico");
            Icon = BitmapFrame.Create(uri);
        }
        catch (Exception)
        {
            // No icon in a trimmed build: the default one is fine.
        }
    }

    // Load starts the WebView2 environment once and navigates to the page.
    // The user data folder is beside the client's data, so a new version keeps
    // the page's storage (WebView2 runtime state) and an update does not look
    // like a fresh install.
    private async Task Load()
    {
        fallback.Visibility = Visibility.Collapsed;
        try
        {
            if (web.CoreWebView2 == null)
            {
                var folder = Path.Combine(Paths.DataDir, UserDataFolderName);
                Directory.CreateDirectory(folder);
                var env = await CoreWebView2Environment.CreateAsync(null, folder).ConfigureAwait(true);
                await web.EnsureCoreWebView2Async(env).ConfigureAwait(true);
                var core = web.CoreWebView2 ?? throw new InvalidOperationException("WebView2 did not start");
                core.Settings.AreDevToolsEnabled = true;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.IsSwipeNavigationEnabled = false;
                // Desktop notifications: the page asks for permission when the
                // switch is turned on. WebView2 denies it unless the host allows
                // it, and a denial is remembered in the profile, so allow it for
                // this page's origin and clear an earlier denial.
                core.PermissionRequested += (_, e) =>
                {
                    if (e.PermissionKind == CoreWebView2PermissionKind.Notifications)
                    {
                        e.State = CoreWebView2PermissionState.Allow;
                        e.Handled = true;
                    }
                };
                try
                {
                    await core.Profile.SetPermissionStateAsync(
                        CoreWebView2PermissionKind.Notifications,
                        new Uri(url).GetLeftPart(UriPartial.Authority),
                        CoreWebView2PermissionState.Allow).ConfigureAwait(true);
                }
                catch (Exception ex)
                {
                    Log.Info("notification permission: " + ex.Message);
                }
                // A new window goes to the browser, not to a second frame with
                // no title bar of its own.
                core.NewWindowRequested += (_, e) =>
                {
                    e.Handled = true;
                    Process.Start(new ProcessStartInfo(e.Uri) { UseShellExecute = true });
                };
                core.NavigationCompleted += (_, e) =>
                {
                    if (!e.IsSuccess)
                    {
                        fallback.Visibility = Visibility.Visible;
                        Log.Error($"the page failed to load: {e.WebErrorStatus}");
                    }
                };
            }
            web.Source = new Uri(url);
        }
        catch (Exception ex)
        {
            fallback.Visibility = Visibility.Visible;
            Log.Error("WebView2: " + ex.Message);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        Log.Info("window closed");
        base.OnClosed(e);
        Application.Current.Shutdown();
    }
}

// Theme reads the Windows app theme once, for the window's own background: the
// page paints itself (web/src/themes.css), and only the strip a WPF window
// shows before the WebView2 has painted needs a colour that matches.
internal static class Theme
{
    public static Brush Background => SystemColors.WindowBrush;

    public static Brush Foreground => SystemColors.WindowTextBrush;

    public static Brush Muted => SystemColors.GrayTextBrush;
}
