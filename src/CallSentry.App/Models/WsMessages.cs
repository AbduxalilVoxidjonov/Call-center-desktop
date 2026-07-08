using System.Text.Json.Serialization;

namespace CallSentry.App.Models;

/// <summary>
/// Server -> client command envelope. All fields are optional because the
/// backend sends a different subset depending on "action". Matches the
/// Android app's WebSocketClient.kt incoming message shape exactly.
/// </summary>
public class WsIncomingCommand
{
    [JsonPropertyName("action")]
    public string? Action { get; set; } // dial | ping | logout | config_update | send_sms

    [JsonPropertyName("commandId")]
    public string? CommandId { get; set; }

    [JsonPropertyName("number")]
    public string? Number { get; set; }

    [JsonPropertyName("to")]
    public string? To { get; set; }

    [JsonPropertyName("text")]
    public string? Text { get; set; }

    [JsonPropertyName("config")]
    public Dictionary<string, object>? Config { get; set; }
}

public class WsAckMessage
{
    [JsonPropertyName("type")]
    public string Type { get; } = "ack";

    [JsonPropertyName("commandId")]
    public string CommandId { get; set; } = "";

    [JsonPropertyName("status")]
    public string Status { get; set; } = "done"; // done | failed
}

public class WsPresenceMessage
{
    [JsonPropertyName("type")]
    public string Type { get; } = "presence";

    [JsonPropertyName("agentId")]
    public string AgentId { get; set; } = "";

    [JsonPropertyName("online")]
    public bool Online { get; set; }
}

public class LoginResult
{
    public string Token { get; set; } = "";
    public string AgentId { get; set; } = "";
    public string WsUrl { get; set; } = "";
}

public class CallEventType
{
    public const string Ringing = "ringing";
    public const string Answered = "answered";
    public const string Ended = "ended";
}
