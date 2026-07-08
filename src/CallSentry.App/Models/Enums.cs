namespace CallSentry.App.Models;

public enum CallDirection
{
    Inbound,
    Outbound
}

public enum CallLifecycleState
{
    Idle,
    Ringing,
    Dialing,
    InCall,
    Ended
}

public enum ConnectionState
{
    Disconnected,
    Connecting,
    Connected,
    Error
}

public enum SipRegistrationState
{
    Unregistered,
    Registering,
    Registered,
    Failed
}

public enum SyncStatus
{
    Pending,
    Synced,
    Failed
}

public enum ThemeMode
{
    Light,
    Dark,
    System
}

public enum ServiceRunState
{
    Stopped,
    Starting,
    Running,
    Stopping
}
