namespace CallSentry.App.Models;

/// <summary>
/// Non-secret application configuration, persisted as plain JSON via ISecureStore.
/// Secrets (auth token, gateway SMS password) are stored separately via ISecureStore.SaveSecret,
/// DPAPI-encrypted, never written into this object's serialized form.
/// </summary>
public class AppConfig
{
    public string ServerUrl { get; set; } = "";
    public string Login { get; set; } = "";
    public string AgentId { get; set; } = "";
    public string WsUrl { get; set; } = "";

    public int SipListenPort { get; set; } = 5060;

    public string GatewayHost { get; set; } = "";
    public int GatewayHttpPort { get; set; } = 80;
    public string GatewaySmsUsername { get; set; } = "";

    public bool AutoStartWithWindows { get; set; } = true;
    public bool StartMinimized { get; set; } = true;
    public ThemeMode Theme { get; set; } = ThemeMode.System;

    public bool IsLoggedIn => !string.IsNullOrEmpty(AgentId) && !string.IsNullOrEmpty(ServerUrl);
}
