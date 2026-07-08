using Serilog;
using Serilog.Events;

namespace CallSentry.App.Logging;

/// <summary>
/// Configures the global Serilog logger. Callers must NEVER log AppConfig secrets, JWT/auth
/// tokens, or SMS gateway passwords in plaintext — use a redacted placeholder like "***" instead
/// if such values ever need mentioning in a log message.
/// </summary>
public static class LoggingSetup
{
    public static void Configure()
    {
        var logDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CallSentry",
            "logs");

        var logFilePath = Path.Combine(logDirectory, "log-.txt");

#if DEBUG
        const LogEventLevel minimumLevel = LogEventLevel.Debug;
#else
        const LogEventLevel minimumLevel = LogEventLevel.Information;
#endif

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Is(minimumLevel)
            .Enrich.FromLogContext()
            .WriteTo.Debug()
            .WriteTo.File(
                path: logFilePath,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                shared: true)
            .CreateLogger();
    }
}
