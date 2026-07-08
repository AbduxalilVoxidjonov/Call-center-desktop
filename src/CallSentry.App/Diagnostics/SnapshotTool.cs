using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CallSentry.App.Common;
using CallSentry.App.Models;
using CallSentry.App.Services;
using CallSentry.App.Services.Data;
using CallSentry.App.Services.Networking;
using CallSentry.App.Services.Security;
using CallSentry.App.ViewModels;
using CallSentry.App.Views;

namespace CallSentry.App.Diagnostics;

/// <summary>
/// TEMPORARY dev-only tool: renders the app's windows/views to PNG files entirely
/// off-screen (Measure/Arrange/RenderTargetBitmap on the logical content, no HWND or
/// visible desktop needed) so layout/theme bugs can be inspected without an attached
/// interactive session. Not part of the shipped app — invoked only via `--snapshot`.
/// Safe to delete once no longer needed for debugging.
/// </summary>
public static class SnapshotTool
{
    public static void Run()
    {
        var app = new Application();
        var outDir = Path.Combine(AppContext.BaseDirectory, "snapshots");
        Directory.CreateDirectory(outDir);

        var db = new AppDatabase();
        db.InitializeAsync().GetAwaiter().GetResult();
        var secureStore = new SecureStore();

        foreach (var themeName in new[] { "Light", "Dark" })
        {
            app.Resources.MergedDictionaries.Clear();
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("Themes/Styles.xaml", UriKind.Relative) });
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"Themes/Colors.{themeName}.xaml", UriKind.Relative) });

            var loginVm = new LoginViewModel(new ApiClient(), secureStore);
            var login = new LoginWindow(loginVm);
            RenderToPng(login, 460, 540, Path.Combine(outDir, $"login_{themeName}.png"));

            var appState = new AppState();
            var shellVm = new ShellViewModel();
            var dashVm = new DashboardViewModel(appState);
            var histVm = new HistoryViewModel(db);
            var setVm = new SettingsViewModel(secureStore, appState);

            var shell = new ShellWindow(shellVm, dashVm, histVm, setVm);
            PumpDispatcher();

            shellVm.SelectedTab = ShellTab.Dashboard;
            PumpDispatcher();
            RenderToPng(shell, 1180, 720, Path.Combine(outDir, $"shell_dashboard_{themeName}.png"));

            shellVm.SelectedTab = ShellTab.History;
            PumpDispatcher();
            RenderToPng(shell, 1180, 720, Path.Combine(outDir, $"shell_history_{themeName}.png"));

            shellVm.SelectedTab = ShellTab.Settings;
            PumpDispatcher();
            RenderToPng(shell, 1180, 720, Path.Combine(outDir, $"shell_settings_{themeName}.png"));

            // Also render the Shell at the app's MinWidth/MinHeight to check narrow-window wrapping.
            shellVm.SelectedTab = ShellTab.Dashboard;
            PumpDispatcher();
            RenderToPng(shell, 900, 600, Path.Combine(outDir, $"shell_dashboard_narrow_{themeName}.png"));
        }

        Console.WriteLine($"Snapshots written to {outDir}");
    }

    /// <summary>
    /// Flushes pending Dispatcher operations (binding updates, layout invalidation) down to
    /// Background priority. Needed because this tool never calls Application.Run(), so the
    /// normal message loop that would otherwise process these automatically never runs.
    /// </summary>
    private static void PumpDispatcher()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static void RenderToPng(Window window, double width, double height, string path)
    {
        var content = (FrameworkElement)window.Content;
        content.Measure(new Size(width, height));
        content.Arrange(new Rect(0, 0, width, height));
        content.UpdateLayout();

        var rtb = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32);

        // window.Content rendering alone skips the Window's own Background paint (that's
        // drawn by the Window/chrome itself when actually shown) — draw it as a base layer
        // here so the snapshot matches what a real running window looks like.
        var backgroundVisual = new DrawingVisual();
        using (var dc = backgroundVisual.RenderOpen())
        {
            dc.DrawRectangle(window.Background, null, new Rect(0, 0, width, height));
        }
        rtb.Render(backgroundVisual);
        rtb.Render(content);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
