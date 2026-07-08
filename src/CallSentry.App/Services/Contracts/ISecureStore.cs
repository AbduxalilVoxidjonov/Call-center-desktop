using CallSentry.App.Models;

namespace CallSentry.App.Services.Contracts;

/// <summary>
/// Persists non-secret config as plain JSON on disk, and secrets (auth token,
/// gateway SMS password, etc.) DPAPI-encrypted (CurrentUser scope) in a separate file.
/// Implementations must never write secret values into the plain config file.
/// </summary>
public interface ISecureStore
{
    void SaveConfig(AppConfig config);
    AppConfig? LoadConfig();

    void SaveSecret(string key, string plaintext);
    string? LoadSecret(string key);
    void ClearSecret(string key);
}

public static class SecretKeys
{
    public const string AuthToken = "auth_token";
    public const string GatewaySmsPassword = "gateway_sms_password";
}
