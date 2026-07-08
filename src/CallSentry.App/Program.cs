using System.Net.NetworkInformation;
using System.Windows;
using CallSentry.App.Common;
using CallSentry.App.Logging;
using CallSentry.App.Models;
using CallSentry.App.Services;
using CallSentry.App.Services.Commands;
using CallSentry.App.Services.Contracts;
using CallSentry.App.Services.Data;
using CallSentry.App.Services.Networking;
using CallSentry.App.Services.Security;
using CallSentry.App.Services.Sip;
using CallSentry.App.Services.Sms;
using CallSentry.App.Services.Sync;
using CallSentry.App.ViewModels;
using CallSentry.App.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;

namespace CallSentry.App;

/// <summary>
/// Composition root. Builds the DI container, wires SIP/WebSocket/sync events into
/// AppState, and manages the Login -> Shell(+tray) window lifecycle. No App.xaml is
/// used — the WPF Application is constructed and run entirely from code so startup
/// (config load, DI, theme resolution, session restore) can all happen before any
/// window is shown.
/// </summary>
public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        if (args.Contains("--snapshot"))
        {
            Diagnostics.SnapshotTool.Run();
            return;
        }

        using var singleInstanceMutex = new Mutex(initiallyOwned: true, "CallSentry.Desktop.SingleInstance", out var createdNew);
        if (!createdNew)
        {
            // Another instance is already running (and already owns the tray icon, SIP
            // listener port, etc.) — surface it instead of silently spawning a second one.
            MessageBox.Show(
                "CallSentry Desktop allaqachon ishlab turibdi (tray ikonkasini tekshiring).",
                "CallSentry Desktop",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        LoggingSetup.Configure();
        Log.Information("=== CallSentry Desktop starting ===");

        try
        {
            RunApp();
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Fatal error during startup");
        }
        finally
        {
            Log.CloseAndFlush();
        }
    }

    private static void RunApp()
    {
        using var host = Host.CreateDefaultBuilder()
            .ConfigureServices((_, services) =>
            {
                services.AddSingleton<AppState>();
                services.AddSingleton<ISecureStore, SecureStore>();
                services.AddSingleton<ICallDatabase, AppDatabase>();
                services.AddSingleton<IApiClient, ApiClient>();
                services.AddSingleton<IWebSocketClient, WebSocketClient>();
                services.AddSingleton<ISipGatewayService, SipGatewayService>();
                services.AddSingleton<ISmsGatewayClient, GoIpSmsGatewayClient>();
                services.AddSingleton<ICommandDispatcher, CommandDispatcher>();
                services.AddSingleton<CallSyncOrchestrator>();
                services.AddSingleton<OfflineQueueService>();
                services.AddHostedService(sp => sp.GetRequiredService<OfflineQueueService>());

                services.AddTransient<LoginViewModel>();
                services.AddTransient<ShellViewModel>();
                services.AddTransient<DashboardViewModel>();
                services.AddTransient<HistoryViewModel>();
                services.AddTransient<SettingsViewModel>();

                services.AddTransient<LoginWindow>();
                services.AddTransient<ShellWindow>();
            })
            .Build();

        host.Start();

        var db = host.Services.GetRequiredService<ICallDatabase>();
        db.InitializeAsync().GetAwaiter().GetResult();

        // Resolve eagerly so its constructor subscribes to SIP call-state events right away.
        host.Services.GetRequiredService<CallSyncOrchestrator>();

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("Themes/Styles.xaml", UriKind.Relative)
        });

        var secureStore = host.Services.GetRequiredService<ISecureStore>();
        var appState = host.Services.GetRequiredService<AppState>();
        var ws = host.Services.GetRequiredService<IWebSocketClient>();
        var sip = host.Services.GetRequiredService<ISipGatewayService>();
        var dispatcher = host.Services.GetRequiredService<ICommandDispatcher>();

        var startupConfig = secureStore.LoadConfig() ?? new AppConfig();
        ThemeManager.ApplyTheme(startupConfig.Theme);

        ws.CommandReceived += command => _ = SafeHandleCommandAsync(dispatcher, command);
        ws.StateChanged += state => app.Dispatcher.BeginInvoke(() =>
        {
            appState.WsState = state;
            appState.RaiseHealthChanged();
            AddDiagnostic(appState, $"WebSocket: {state}");
        });

        sip.RegistrationStateChanged += state => app.Dispatcher.BeginInvoke(() =>
        {
            appState.SipState = state;
            appState.RaiseHealthChanged();
            AddDiagnostic(appState, $"SIP registratsiya: {state}");
        });

        sip.CallStateChanged += call => app.Dispatcher.BeginInvoke(() =>
        {
            AddDiagnostic(appState, $"Qo'ng'iroq {call.RemoteNumber} ({call.Direction}): {call.State}");
        });

        // Windows network-state changes should shortcut the WS reconnect backoff immediately.
        NetworkChange.NetworkAvailabilityChanged += (_, _) => ws.NotifyNetworkAvailable();
        NetworkChange.NetworkAddressChanged += (_, _) => ws.NotifyNetworkAvailable();

        appState.ServiceState = ServiceRunState.Running;

        var sipPort = startupConfig.SipListenPort > 0 ? startupConfig.SipListenPort : 5060;
        _ = SafeStartSipAsync(sip, sipPort);

        ShellWindow? shellWindow = null;
        TrayService? trayService = null;
        var shuttingDown = false;

        void ExitApp()
        {
            if (shuttingDown) return;
            shuttingDown = true;

            Log.Information("Exiting (user requested)");
            shellWindow?.AllowRealExit();
            trayService?.Dispose();

            // The whole process is about to terminate — never block the UI thread waiting
            // for network cleanup (SIP BYE, WS close, a possibly in-flight sync HTTP call)
            // to finish gracefully. Let it race in the background with a short grace period;
            // the app closes immediately either way instead of appearing to hang on exit.
            var cleanupTask = Task.Run(async () =>
            {
                try
                {
                    await Task.WhenAll(sip.StopAsync(), ws.DisconnectAsync(), host.StopAsync());
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "Error during background cleanup on exit (ignored, exiting anyway)");
                }
            });
            _ = Task.WhenAny(cleanupTask, Task.Delay(TimeSpan.FromSeconds(2)));

            app.Shutdown();
        }

        void StartSession(AppConfig config)
        {
            appState.IsLoggedIn = true;
            appState.AgentDisplayName = string.IsNullOrEmpty(config.AgentId) ? config.Login : config.AgentId;

            var token = secureStore.LoadSecret(SecretKeys.AuthToken);
            if (!string.IsNullOrEmpty(token) && !string.IsNullOrEmpty(config.WsUrl))
            {
                _ = ws.ConnectAsync(config.WsUrl, token);
            }
            else
            {
                Log.Warning("StartSession: missing token or wsUrl, WebSocket will not connect");
            }

            shellWindow = host.Services.GetRequiredService<ShellWindow>();
            shellWindow.ExitRequested += ExitApp;

            trayService = new TrayService(appState, shellWindow, ExitApp);

            if (!config.StartMinimized)
            {
                shellWindow.Show();
            }
        }

        void ShowLogin()
        {
            var loginWindow = host.Services.GetRequiredService<LoginWindow>();
            loginWindow.LoginSucceeded += (_, _) =>
            {
                var freshConfig = secureStore.LoadConfig() ?? new AppConfig();
                loginWindow.Close();
                StartSession(freshConfig);
            };
            loginWindow.Show();
        }

        // A server-pushed "logout" WS command (see CommandDispatcher) flips IsLoggedIn to
        // false without exiting the app — tear down the session and show Login again so the
        // background service keeps running and is ready for the next sign-in (spec 4.7).
        appState.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(AppState.IsLoggedIn) || appState.IsLoggedIn || shuttingDown)
            {
                return;
            }

            app.Dispatcher.BeginInvoke(() =>
            {
                trayService?.Dispose();
                trayService = null;
                if (shellWindow != null)
                {
                    shellWindow.AllowRealExit();
                    shellWindow.Close();
                    shellWindow = null;
                }
                ShowLogin();
            });
        };

        var hasSavedSession = startupConfig.IsLoggedIn && !string.IsNullOrEmpty(secureStore.LoadSecret(SecretKeys.AuthToken));
        if (hasSavedSession)
        {
            StartSession(startupConfig);
        }
        else
        {
            ShowLogin();
        }

        app.Run();
    }

    private static async Task SafeHandleCommandAsync(ICommandDispatcher dispatcher, WsIncomingCommand command)
    {
        try
        {
            await dispatcher.HandleAsync(command);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Unhandled error dispatching WS command {Action}", command.Action);
        }
    }

    private static async Task SafeStartSipAsync(ISipGatewayService sip, int port)
    {
        try
        {
            await sip.StartAsync(port);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to start SIP gateway listener on port {Port}", port);
        }
    }

    private static void AddDiagnostic(AppState appState, string message)
    {
        appState.RecentDiagnostics.Insert(0, $"{DateTime.Now:HH:mm:ss} — {message}");
        while (appState.RecentDiagnostics.Count > 200)
        {
            appState.RecentDiagnostics.RemoveAt(appState.RecentDiagnostics.Count - 1);
        }
        Log.Debug("{Diagnostic}", message);
    }
}
