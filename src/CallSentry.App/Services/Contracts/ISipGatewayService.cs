using CallSentry.App.Models;

namespace CallSentry.App.Services.Contracts;

/// <summary>
/// SIP UAS/UAC + lightweight registrar for the GSM-to-VoIP gateway (e.g. GoIP).
/// The gateway REGISTERs to this app (app listens on SipListenPort); incoming calls
/// arrive as INVITE from the gateway, outgoing calls are originated as INVITE to the
/// gateway's registered contact. Audio is G.711 (PCMU/PCMA); every call's RTP is
/// captured to a WAV file under RecordingDirectory\{callId}.wav.
/// </summary>
public interface ISipGatewayService
{
    event Action<CallRecord>? CallStateChanged;
    event Action<SipRegistrationState>? RegistrationStateChanged;

    SipRegistrationState RegistrationState { get; }
    CallRecord? CurrentCall { get; }
    string RecordingDirectory { get; set; }

    Task StartAsync(int listenPort);
    Task StopAsync();

    /// <summary>Originates an outbound call (click-to-call from a WS "dial" command). Returns false if a call is already active or the gateway isn't registered.</summary>
    Task<bool> DialAsync(string number);

    Task AnswerAsync();
    Task HangupAsync();
}
