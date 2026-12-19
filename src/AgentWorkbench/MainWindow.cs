using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Reflection;
using System.Windows;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Interop;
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

    // The window class's background brush, which Windows paints with before WPF
    // draws. Left as the class default it is the system window colour: white on
    // a light Windows theme, which is the flash seen while the window is first
    // composed (and again when a child HWND rebuilds its surface). Owned here
    // so it lives as long as the window.
    private const int GCLP_HBRBACKGROUND = -10;

    [DllImport("user32.dll", EntryPoint = "SetClassLongPtrW", SetLastError = true)]
    private static extern IntPtr SetClassLongPtr(IntPtr hWnd, int index, IntPtr value);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateSolidBrush(uint color);

    private static readonly IntPtr DarkClassBrush = CreateSolidBrush(0x00202020);

    // DWMWA_CLOAK composes a window without drawing it. A window's first shown
    // frame is whatever the desktop had on its area, which is the white flash
    // at startup; cloaked while it draws, then uncloaked, it appears with its
    // own frame already composed. (dwmapi, Windows 8 and later.)
    private const int DWMWA_CLOAK = 13;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private static void Cloak(IntPtr handle, bool cloaked)
    {
        var value = cloaked ? 1 : 0;
        if (DwmSetWindowAttribute(handle, DWMWA_CLOAK, ref value, sizeof(int)) != 0)
        {
            // An older desktop without cloaking: shown uncloaked, which is the
            // flash this avoids, but nothing is lost by trying.
            Log.Info("window cloaking is not available");
        }
    }

    private readonly string url;
    private readonly string host;
    private readonly int port;
    private readonly WebView2 web;
    private readonly Grid fallback;
    private readonly Grid root;
    // Whether the control is in the tree; it joins only when revealed, so its
    // HWND is created then and the repaint it forces cannot expose the window
    // background over the splash (an HwndHost rebuilds the surface it draws on).
    private bool attached;
    // The splash is swapped for the page once, when the page reports it painted.
    private bool revealed;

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

        // Opaque and dark, and visible from the start. This window stays hidden
        // until the page is ready, so the browser surface has nothing to draw
        // over while it starts; hiding and showing the control would make it
        // rebuild that surface as this window appears, which is a white frame.
        web = new WebView2
        {
            DefaultBackgroundColor = System.Drawing.Color.FromArgb(32, 32, 32),
        };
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

        root = new Grid();
        root.Children.Add(fallback);
        Content = root;
    }

    // PaintClassBackgroundDark gives the window class the app's own background,
    // so a frame Windows paints itself is the app's colour rather than white.
    private void PaintClassBackgroundDark()
    {
        if (DarkClassBrush == IntPtr.Zero)
        {
            return;
        }
        var handle = new WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero)
        {
            SetClassLongPtr(handle, GCLP_HBRBACKGROUND, DarkClassBrush);
        }
    }

    // ShowPainted creates the window's handle, paints the class background dark
    // and finishes the first layout before the window is ever shown. A window
    // shown with its first frame still pending is filled with the class brush —
    // the system window colour, white on a light theme — which is the flash at
    // startup. With the handle created first the brush is already ours, and the
    // layout pass means the first visible frame is the splash, not a blank one.
    //
    // The window is laid out and rendered while hidden (WPF composes a hidden
    // window's visual tree), then shown where it belongs. It is not moved off
    // screen and back: moving it back makes the desktop compose it again, and
    // that composition is the frame with no content yet, which reads as white.
    public void ShowPainted()
    {
        var handle = new WindowInteropHelper(this).EnsureHandle();
        if (handle != IntPtr.Zero && DarkClassBrush != IntPtr.Zero)
        {
            SetClassLongPtr(handle, GCLP_HBRBACKGROUND, DarkClassBrush);
        }
        // Cloaked from the moment it has a handle: this window may be shown
        // (WebView2 wants its control laid out in a shown window), and cloaked
        // it composes without appearing, so the splash stands alone on screen.
        Cloak(handle, true);
        // Layout now, while still hidden, so the first frame shown has the
        // splash in it rather than an empty window.
        root.Measure(new Size(Width, Height));
        root.Arrange(new Rect(0, 0, Width, Height));
        root.UpdateLayout();
        // Shown cloaked: WebView2's control is in a shown window while it
        // starts, and the white window its browser process puts up lands on a
        // cloaked one, so nothing of it is seen.
        Show();
        Dispatcher.Invoke(
            System.Windows.Threading.DispatcherPriority.Render,
            new Action(() => { }));
        // A separate splash window stands in while this one stays hidden. This
        // window is not shown until the page is ready: WebView2's browser
        // process puts a white window on screen while it starts, and it covers
        // this window's own splash no matter how that splash is drawn (the
        // surface is a child window, so WPF's opacity and transforms do not
        // reach it). Nothing of this window is on screen then, so nothing can
        // be covered.
        SplashWindow.ShowStanding();
        _ = Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Background,
            new Action(() => _ = Load()));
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
        // The page normally reports within a second; this only covers a page
        // that never reports at all, so it is short: waiting longer than the
        // page needs is what makes startup feel slow.
        RevealAfterPage(TimeSpan.FromSeconds(3));
        try
        {
            if (web.CoreWebView2 == null)
            {
                var folder = Path.Combine(Paths.DataDir, UserDataFolderName);
                Directory.CreateDirectory(folder);
                // The control must be in the tree for its environment to be
                // created, but behind the splash, so the surface it rebuilds
                // is covered by the splash's own opaque background.
                attach();
                // Created on the UI thread: WebView2 needs an STA thread, and
                // creating it on a pool thread fails with RPC_E_CHANGED_MODE.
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
                        RevealApp();
                        fallback.Visibility = Visibility.Visible;
                        Log.Error($"the page failed to load: {e.WebErrorStatus}");
                    }
                    // Success is left to the page: it reports when it has
                    // connected and painted its real screen. Revealing on the
                    // document alone showed the connecting card, which reads as
                    // a second loading screen after the splash. A page that never
                    // reports is covered by RevealAfterPage's timeout.
                };
                // The page reports itself painted; only then is it shown, so the
                // white browser surface never flashes over the splash and only
                // one loading screen (the native one) is ever seen.
                core.WebMessageReceived += (_, e) =>
                {
                    string message;
                    try
                    {
                        message = e.TryGetWebMessageAsString();
                    }
                    catch (Exception ex)
                    {
                        // Not a string message: log it rather than lose the
                        // signal silently, since the splash waits on it.
                        Log.Info("page message was not a string: " + ex.Message);
                        return;
                    }
                    Log.Info("page message: " + message);
                    if (message == "app-ready" && RevealApp())
                    {
                        Log.Info("page ready; showing it");
                        // Granted after the page is shown: clearing an earlier
                        // denial is not worth a moment of a blank startup.
                        GrantNotifications(core);
                    }
                };
            }
            web.Source = new Uri(url);
        }
        catch (Exception ex)
        {
            RevealApp();
            fallback.Visibility = Visibility.Visible;
            Log.Error("WebView2: " + ex.Message);
        }
    }

    // GrantNotifications clears an earlier denial of desktop notifications for
    // the page's origin, so the switch in Settings works without a prompt.
    private void GrantNotifications(CoreWebView2 core)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await core.Profile.SetPermissionStateAsync(
                    CoreWebView2PermissionKind.Notifications,
                    new Uri(url).GetLeftPart(UriPartial.Authority),
                    CoreWebView2PermissionState.Allow).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Info("notification permission: " + ex.Message);
            }
        });
    }

    // RevealApp swaps the splash for the page, once.
    private bool RevealApp()
    {
        if (revealed)
        {
            return false;
        }
        revealed = true;
        // The page is ready and this window has been composing cloaked, with
        // the finished page on it. Uncloaking shows that frame as it is: there
        // is no first frame to fill, so nothing blank appears. The splash
        // closes a moment later, over content rather than over nothing.
        root.Measure(new Size(Width, Height));
        root.Arrange(new Rect(0, 0, Width, Height));
        root.UpdateLayout();
        Dispatcher.Invoke(
            System.Windows.Threading.DispatcherPriority.Render,
            new Action(() => { }));
        Cloak(new WindowInteropHelper(this).Handle, false);
        Activate();
        var closer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(120),
        };
        closer.Tick += (_, _) =>
        {
            closer.Stop();
            SplashWindow.CloseStanding();
        };
        closer.Start();
        return true;
    }

    // attach puts the control under the splash (behind it in z-order), where
    // its startup repaint is hidden: the splash draws an opaque background over
    // the whole window, so a rebuilt browser surface cannot show through.
    private void attach()
    {
        if (attached)
        {
            return;
        }
        attached = true;
        root.Children.Insert(0, web);
    }

    // RevealAfterPage covers a page that never reports: after the timeout the
    // splash gives way anyway, so a broken page still reaches the user.
    private void RevealAfterPage(TimeSpan limit)
    {
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = limit };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (RevealApp())
            {
                Log.Info("page did not report ready; shown after the timeout");
            }
        };
        timer.Start();
    }

    protected override void OnClosed(EventArgs e)
    {
        SplashWindow.CloseStanding();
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
    private static readonly Brush BackgroundBrush = Frozen(new SolidColorBrush(Color.FromRgb(32, 32, 32)));
    private static readonly Brush BorderBrush = Frozen(new SolidColorBrush(Color.FromRgb(64, 64, 64)));

    public static Brush Background => BackgroundBrush;

    public static Brush Foreground => Brushes.White;

    public static Brush Muted => Brushes.Gray;

    public static Brush Border => BorderBrush;

    private static SolidColorBrush Frozen(SolidColorBrush brush)
    {
        brush.Freeze();
        return brush;
    }
}
