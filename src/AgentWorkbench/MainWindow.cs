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

    // Windows paints the area of a window with this before WPF draws it, so it
    // follows the theme: a white class brush on a light desktop, #202020 on a
    // dark one.
    private static readonly IntPtr DarkClassBrush = CreateSolidBrush(Theme.BackgroundArgb & 0x00FFFFFFu);

    // DWMWA_CLOAK composes a window without drawing it. A window's first shown
    // frame is whatever the desktop had on its area, which is the white flash
    // at startup; cloaked while it draws, then uncloaked, it appears with its
    // own frame already composed. (dwmapi, Windows 8 and later.)
    private const int DWMWA_CLOAK = 13;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    // DWMWA_EXTENDED_FRAME_BOUNDS is where Windows says the visible frame ends;
    // the window's own bounds include a few pixels of invisible resize border
    // on each side, so the resizable edge sits a little outside what the eye
    // reads as the frame.
    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out RECT value, int size);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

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
    // The limit on a page that never reports, so a retry replaces it.
    private System.Windows.Threading.DispatcherTimer? revealTimer;
    // The last frame inset told to the page, so a resize that does not change
    // it does not run another script.
    private int toldInset = -1;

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
            DefaultBackgroundColor = Theme.IsLightTheme
                ? System.Drawing.Color.FromArgb(255, 255, 255)
                : System.Drawing.Color.FromArgb(32, 32, 32),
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
        // A cold start reads every tool's session records for the first time,
        // which measured 5.3 seconds on a disk that had not been read yet, so a
        // short limit here is what used to open the main window on a page still
        // showing its connecting card: two loading screens. This limit is only
        // for a page that has stopped answering at all.
        RevealAfterPage(TimeSpan.FromSeconds(20));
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
                    // The page names the step it is on before it is ready, so
                    // the splash says what the wait is for rather than only
                    // that something is happening.
                    if (message.StartsWith("stage:", StringComparison.Ordinal))
                    {
                        SplashWindow.SetStage(message["stage:".Length..]);
                        return;
                    }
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
        // The profile is read here, on the UI thread: CoreWebView2 members may
        // only be touched from it, and reading Profile inside the task below
        // threw "can only be accessed from the UI thread", so the grant never
        // happened.
        var profile = core.Profile;
        var origin = new Uri(url).GetLeftPart(UriPartial.Authority);
        _ = Task.Run(async () =>
        {
            try
            {
                await profile.SetPermissionStateAsync(
                    CoreWebView2PermissionKind.Notifications,
                    origin,
                    CoreWebView2PermissionState.Allow).ConfigureAwait(false);
            }
            catch (NotImplementedException)
            {
                // E_NOTIMPL: this SDK's SetPermissionStateAsync is a stub that
                // throws when the installed runtime does not provide the
                // interface. A harmless version gap, not an error — the
                // PermissionRequested handler above still allows the first
                // request, and this grant only forgoes clearing an older
                // denial. No log line: it would repeat on every start.
            }
            catch (InvalidCastException)
            {
                // An older runtime surfaces the same gap as E_NOINTERFACE.
            }
            catch (COMException ex) when ((uint)ex.HResult == 0x80004002)
            {
                // E_NOINTERFACE, the same expected gap as above.
            }
            catch (Exception ex)
            {
                Log.Error("notification permission: " + ex.Message);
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
        // The page reported: the limit on a page that never reports is done.
        revealTimer?.Stop();
        revealTimer = null;
        // The page is ready and this window has been composing cloaked, with
        // the finished page on it. Uncloaking shows that frame as it is: there
        // is no first frame to fill, so nothing blank appears. The splash
        // closes a moment later, over content rather than over nothing.
        root.Measure(new Size(Width, Height));
        root.Arrange(new Rect(0, 0, Width, Height));
        root.UpdateLayout();
        TellFrameInset();
        Dispatcher.Invoke(
            System.Windows.Threading.DispatcherPriority.Render,
            new Action(() => { }));
        Cloak(new WindowInteropHelper(this).Handle, false);
        Activate();
        SizeChanged -= OnFrameSizeChanged;
        SizeChanged += OnFrameSizeChanged;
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

    // RevealAfterPage covers a page that never reports.
    //
    // It does not open the main window. Opening it on a page that has not
    // reported shows whatever the page has, which is its connecting card: the
    // second loading screen this splash exists to prevent. Instead the splash
    // says the start is stalled and offers a retry, so there is still one
    // screen, and it is still the native one.
    private void RevealAfterPage(TimeSpan limit)
    {
        // A retry runs Load again: the previous limit is replaced, not added to.
        revealTimer?.Stop();
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = limit };
        revealTimer = timer;
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (revealTimer == timer)
            {
                revealTimer = null;
            }
            if (revealed)
            {
                return;
            }
            Log.Info("page did not report ready; offering a retry on the splash");
            SplashWindow.ShowProblem("The workbench is taking too long to start.", () =>
            {
                // A retry after the failure path: the window is still hidden,
                // so this is a fresh start rather than a reload of a shown page.
                _ = Load();
            });
        };
        timer.Start();
    }

    // OnFrameSizeChanged re-measures the frame inset after the window's
    // dimensions change: maximized it is zero, and back in a window it is the
    // resize border again.
    private void OnFrameSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        TellFrameInset();
    }

    // TellFrameInset hands the page the pixels of invisible resize border on
    // its left and right edges, as --frame-inset-x, so a layout that keeps a
    // margin against the window's edge (the top bar's last button) can add
    // them and still read as inset. The page's innerWidth is the client area,
    // which is this much narrower than the frame the eye sees: without the
    // value the 16px it asks for looked like 9px, flush against the border.
    private void TellFrameInset()
    {
        if (web?.CoreWebView2 == null)
        {
            return;
        }
        var inset = FrameInsetX();
        if (inset == toldInset)
        {
            return;
        }
        toldInset = inset;
        var css = "document.documentElement.style.setProperty('--frame-inset-x', '" + inset + "px')";
        _ = web.CoreWebView2.ExecuteScriptAsync(css);
    }

    // FrameInsetX is how far the resize border sits outside the visible frame
    // on one side, in device-independent pixels. Maximized and full screen the
    // border is off screen, so it is zero.
    private int FrameInsetX()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero
            || WindowState == WindowState.Maximized
            || GetWindowRect(handle, out var outer) == false
            || DwmGetWindowAttribute(handle, DWMWA_EXTENDED_FRAME_BOUNDS, out var visible, Marshal.SizeOf<RECT>()) != 0)
        {
            return 0;
        }
        var px = Math.Max(0, visible.Left - outer.Left);
        var source = PresentationSource.FromVisual(this);
        var scale = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        return (int)Math.Round(px / scale);
    }

    protected override void OnClosed(EventArgs e)
    {
        SplashWindow.CloseStanding();
        Log.Info("window closed");
        base.OnClosed(e);
        Application.Current.Shutdown();
    }
}

// Theme reads the Windows app theme, for the window's own background and the
// splash: the page paints itself (web/src/themes.css, which follows
// prefers-color-scheme), and only what WPF draws before the WebView2 has
// painted needs a colour that matches it. Read from the same source the page's
// media query ends up on — HKCU\...\Themes\Personalize AppsUseLightTheme — so
// the splash and the page agree in both themes, and a light desktop no longer
// gets a dark splash with a near-black progress track under the icon.
internal static class Theme
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string AppsUseLightThemeValue = "AppsUseLightTheme";

    // Dark: #202020 behind #ffffff text, #a0a0a0 muted, #404040 lines.
    // Light: #ffffff behind #1a1a1a text, #6b6b6b muted, #d8d8d8 lines.
    private static readonly Brush DarkBackgroundBrush = Frozen(new SolidColorBrush(Color.FromRgb(32, 32, 32)));
    private static readonly Brush DarkBorderBrush = Frozen(new SolidColorBrush(Color.FromRgb(64, 64, 64)));
    private static readonly Brush DarkForegroundBrush = Frozen(new SolidColorBrush(Color.FromRgb(255, 255, 255)));
    private static readonly Brush DarkMutedBrush = Frozen(new SolidColorBrush(Color.FromRgb(160, 160, 160)));

    private static readonly Brush LightBackgroundBrush = Frozen(new SolidColorBrush(Color.FromRgb(255, 255, 255)));
    private static readonly Brush LightBorderBrush = Frozen(new SolidColorBrush(Color.FromRgb(216, 216, 216)));
    private static readonly Brush LightForegroundBrush = Frozen(new SolidColorBrush(Color.FromRgb(26, 26, 26)));
    private static readonly Brush LightMutedBrush = Frozen(new SolidColorBrush(Color.FromRgb(107, 107, 107)));

    private static readonly bool IsLight = ReadAppsLightTheme();

    // IsLightTheme is the same answer the page's matchMedia gets: a light
    // Windows app theme when AppsUseLightTheme is 1 (its default when absent).
    public static bool IsLightTheme => IsLight;

    public static Brush Background => IsLight ? LightBackgroundBrush : DarkBackgroundBrush;

    public static Brush Foreground => IsLight ? LightForegroundBrush : DarkForegroundBrush;

    public static Brush Muted => IsLight ? LightMutedBrush : DarkMutedBrush;

    public static Brush Border => IsLight ? LightBorderBrush : DarkBorderBrush;

    // BackgroundArgb is Background as the 0xAARRGGBB the WebView2 default
    // colour and the window class brush want.
    public static uint BackgroundArgb =>
        IsLight ? 0xFFFFFFFFu : 0xFF202020u;

    private static bool ReadAppsLightTheme()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            var value = key?.GetValue(AppsUseLightThemeValue);
            // Absent is Windows' own default: apps light.
            return value is not int i || i != 0;
        }
        catch (Exception)
        {
            // A policy that blocks the key, or a stripped hive: dark is what
            // the workbench's own page defaults to.
            return false;
        }
    }

    private static SolidColorBrush Frozen(SolidColorBrush brush)
    {
        brush.Freeze();
        return brush;
    }
}
