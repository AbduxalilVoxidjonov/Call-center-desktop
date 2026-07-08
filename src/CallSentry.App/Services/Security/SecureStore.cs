using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CallSentry.App.Models;
using CallSentry.App.Services.Contracts;
using Serilog;

namespace CallSentry.App.Services.Security;

/// <summary>
/// Persists non-secret <see cref="AppConfig"/> as plain JSON, and secrets DPAPI-encrypted
/// (CurrentUser scope) in a separate file under %LOCALAPPDATA%\CallSentry\.
/// </summary>
public class SecureStore : ISecureStore
{
    private static readonly JsonSerializerOptions ConfigJsonOptions = new()
    {
        WriteIndented = true
    };

    private static readonly JsonSerializerOptions SecretsJsonOptions = new();

    private readonly string _dataDirectory;
    private readonly string _configPath;
    private readonly string _secretsPath;
    private readonly object _sync = new();

    public SecureStore()
    {
        _dataDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CallSentry");

        _configPath = Path.Combine(_dataDirectory, "config.json");
        _secretsPath = Path.Combine(_dataDirectory, "secrets.dat");

        EnsureDataDirectory();
    }

    private void EnsureDataDirectory()
    {
        try
        {
            Directory.CreateDirectory(_dataDirectory);
        }
        catch (IOException ex)
        {
            Log.Error(ex, "SecureStore: failed to create data directory {Directory}", _dataDirectory);
        }
        catch (UnauthorizedAccessException ex)
        {
            Log.Error(ex, "SecureStore: access denied creating data directory {Directory}", _dataDirectory);
        }
    }

    public void SaveConfig(AppConfig config)
    {
        lock (_sync)
        {
            try
            {
                var json = JsonSerializer.Serialize(config, ConfigJsonOptions);
                File.WriteAllText(_configPath, json, Encoding.UTF8);
            }
            catch (IOException ex)
            {
                Log.Error(ex, "SecureStore: failed to save config to {Path}", _configPath);
            }
            catch (UnauthorizedAccessException ex)
            {
                Log.Error(ex, "SecureStore: access denied saving config to {Path}", _configPath);
            }
        }
    }

    public AppConfig? LoadConfig()
    {
        lock (_sync)
        {
            try
            {
                if (!File.Exists(_configPath))
                {
                    return null;
                }

                var json = File.ReadAllText(_configPath, Encoding.UTF8);
                return JsonSerializer.Deserialize<AppConfig>(json, ConfigJsonOptions);
            }
            catch (IOException ex)
            {
                Log.Error(ex, "SecureStore: failed to load config from {Path}", _configPath);
                return null;
            }
            catch (UnauthorizedAccessException ex)
            {
                Log.Error(ex, "SecureStore: access denied loading config from {Path}", _configPath);
                return null;
            }
            catch (JsonException ex)
            {
                Log.Error(ex, "SecureStore: config file {Path} contains invalid JSON", _configPath);
                return null;
            }
        }
    }

    public void SaveSecret(string key, string plaintext)
    {
        lock (_sync)
        {
            try
            {
                var secrets = LoadSecretsDictionary();

                var plainBytes = Encoding.UTF8.GetBytes(plaintext);
                var protectedBytes = ProtectedData.Protect(plainBytes, optionalEntropy: null, DataProtectionScope.CurrentUser);
                secrets[key] = Convert.ToBase64String(protectedBytes);

                WriteSecretsDictionary(secrets);
            }
            catch (IOException ex)
            {
                Log.Error(ex, "SecureStore: failed to save secret {Key}", key);
            }
            catch (UnauthorizedAccessException ex)
            {
                Log.Error(ex, "SecureStore: access denied saving secret {Key}", key);
            }
            catch (CryptographicException ex)
            {
                Log.Error(ex, "SecureStore: failed to encrypt secret {Key}", key);
            }
        }
    }

    public string? LoadSecret(string key)
    {
        lock (_sync)
        {
            try
            {
                var secrets = LoadSecretsDictionary();
                if (!secrets.TryGetValue(key, out var encoded))
                {
                    return null;
                }

                try
                {
                    var protectedBytes = Convert.FromBase64String(encoded);
                    var plainBytes = ProtectedData.Unprotect(protectedBytes, optionalEntropy: null, DataProtectionScope.CurrentUser);
                    return Encoding.UTF8.GetString(plainBytes);
                }
                catch (Exception ex) when (ex is CryptographicException or FormatException)
                {
                    // Corrupted data, or DPAPI blob from a different Windows user profile/machine.
                    Log.Error(ex, "SecureStore: failed to decrypt secret {Key}", key);
                    return null;
                }
            }
            catch (IOException ex)
            {
                Log.Error(ex, "SecureStore: failed to load secret {Key}", key);
                return null;
            }
            catch (UnauthorizedAccessException ex)
            {
                Log.Error(ex, "SecureStore: access denied loading secret {Key}", key);
                return null;
            }
        }
    }

    public void ClearSecret(string key)
    {
        lock (_sync)
        {
            try
            {
                var secrets = LoadSecretsDictionary();
                if (!secrets.Remove(key))
                {
                    return;
                }

                if (secrets.Count == 0)
                {
                    if (File.Exists(_secretsPath))
                    {
                        File.Delete(_secretsPath);
                    }
                }
                else
                {
                    WriteSecretsDictionary(secrets);
                }
            }
            catch (IOException ex)
            {
                Log.Error(ex, "SecureStore: failed to clear secret {Key}", key);
            }
            catch (UnauthorizedAccessException ex)
            {
                Log.Error(ex, "SecureStore: access denied clearing secret {Key}", key);
            }
        }
    }

    private Dictionary<string, string> LoadSecretsDictionary()
    {
        try
        {
            if (!File.Exists(_secretsPath))
            {
                return new Dictionary<string, string>();
            }

            var json = File.ReadAllText(_secretsPath, Encoding.UTF8);
            var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(json, SecretsJsonOptions);
            return dict ?? new Dictionary<string, string>();
        }
        catch (JsonException ex)
        {
            Log.Error(ex, "SecureStore: secrets file {Path} contains invalid JSON; starting fresh", _secretsPath);
            return new Dictionary<string, string>();
        }
    }

    private void WriteSecretsDictionary(Dictionary<string, string> secrets)
    {
        var json = JsonSerializer.Serialize(secrets, SecretsJsonOptions);
        File.WriteAllText(_secretsPath, json, Encoding.UTF8);
    }
}
