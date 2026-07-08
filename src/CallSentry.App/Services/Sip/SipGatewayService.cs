using System.Net;
using System.Net.Sockets;
using System.Text;
using CallSentry.App.Models;
using CallSentry.App.Services.Contracts;
using Serilog;
using SIPSorcery.Net;
using SIPSorcery.SIP;
using SIPSorcery.SIP.App;
using SIPSorceryMedia.Abstractions;

namespace CallSentry.App.Services.Sip;

/// <summary>
/// SIP registrar + UAS/UAC for a GSM-to-VoIP gateway (e.g. GoIP) that registers to this app.
/// Talks directly to SIPSorcery's <see cref="SIPTransport"/> and <see cref="RTPSession"/> at
/// the raw request/response and RTP-packet level (no SIPUserAgent, no SIPSorceryMedia device
/// packages) since this app only ever needs to record G.711 audio, never play or capture it
/// through a local sound device.
///
/// v1 SIMPLIFICATION: no SIP digest authentication challenge is issued for REGISTER, and any
/// endpoint that registers is trusted as "the gateway" (a trusted-LAN assumption). Production
/// hardening should add SIP digest auth and/or a gateway-IP allow-list before exposing this
/// listener beyond an isolated LAN segment.
/// </summary>
public sealed class SipGatewayService : ISipGatewayService
{
    private const int RtpFrameBytes = 160; // 20ms @ 8kHz, 1 byte/sample for G.711
    private const int RtpFrameDurationMs = 20;

    private SIPTransport? _sipTransport;
    private SIPUDPChannel? _udpChannel;
    private int _listenPort;

    private string _recordingDirectory = DefaultRecordingDirectory();

    // ---- registration state ----
    private readonly object _regLock = new();
    private SipRegistrationState _registrationState = SipRegistrationState.Unregistered;
    private SIPEndPoint? _gatewayRemoteEndPoint;
    private SIPURI? _gatewayContactUri;
    private System.Threading.Timer? _registrationExpiryTimer;

    // ---- current call / dialog state ----
    private readonly object _callLock = new();
    private CallRecord? _currentCall;
    private RTPSession? _rtpSession;
    private CallRecordingSink? _recordingSink;
    private System.Threading.Timer? _keepAliveTimer;
    private bool _negotiatedIsPcma;
    private string? _dialogCallId;

    // Inbound (UAS) dialog state.
    private SIPRequest? _uasIncomingInvite;
    private string? _localTagUas;

    // Outbound (UAC) dialog state.
    private SIPRequest? _uacOutgoingInvite;
    private SIPEndPoint? _uacTargetEndPoint;
    private TaskCompletionSource<SIPResponse>? _uacFinalResponseTcs;
    private SIPToHeader? _uacAnsweredToHeader;
    private SIPURI? _uacAnsweredContactUri;

    public event Action<CallRecord>? CallStateChanged;
    public event Action<SipRegistrationState>? RegistrationStateChanged;

    public SipRegistrationState RegistrationState => _registrationState;

    public CallRecord? CurrentCall => _currentCall;

    public string RecordingDirectory
    {
        get
        {
            Directory.CreateDirectory(_recordingDirectory);
            return _recordingDirectory;
        }
        set
        {
            _recordingDirectory = value;
            Directory.CreateDirectory(_recordingDirectory);
        }
    }

    private static string DefaultRecordingDirectory() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CallSentry", "call_recordings");

    // =====================================================================
    // Start / stop
    // =====================================================================

    public Task StartAsync(int listenPort)
    {
        _listenPort = listenPort;

        _sipTransport = new SIPTransport();
        _udpChannel = new SIPUDPChannel(IPAddress.Any, listenPort);
        _sipTransport.AddSIPChannel(_udpChannel);

        _sipTransport.SIPTransportRequestReceived += OnRequestReceivedAsync;
        _sipTransport.SIPTransportResponseReceived += OnResponseReceivedAsync;

        Log.Information("SIP gateway listener started on UDP :{Port}", listenPort);
        return Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        try
        {
            if (_currentCall != null)
            {
                try
                {
                    await HangupAsync();
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "Error hanging up active call while stopping SIP transport");
                }
            }

            _registrationExpiryTimer?.Dispose();
            _registrationExpiryTimer = null;
            _keepAliveTimer?.Dispose();
            _keepAliveTimer = null;

            if (_sipTransport != null)
            {
                _sipTransport.SIPTransportRequestReceived -= OnRequestReceivedAsync;
                _sipTransport.SIPTransportResponseReceived -= OnResponseReceivedAsync;
                _sipTransport.Shutdown();
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error stopping SIP transport");
        }
    }

    // =====================================================================
    // Incoming SIP request dispatch
    // =====================================================================

    private async Task OnRequestReceivedAsync(SIPEndPoint localSipEndPoint, SIPEndPoint remoteEndPoint, SIPRequest sipRequest)
    {
        try
        {
            switch (sipRequest.Method)
            {
                case SIPMethodsEnum.REGISTER:
                    await HandleRegisterAsync(remoteEndPoint, sipRequest);
                    break;

                case SIPMethodsEnum.INVITE:
                    await HandleInviteAsync(remoteEndPoint, sipRequest);
                    break;

                case SIPMethodsEnum.ACK:
                    HandleAck(sipRequest);
                    break;

                case SIPMethodsEnum.BYE:
                    await HandleByeAsync(sipRequest);
                    break;

                case SIPMethodsEnum.CANCEL:
                    await HandleCancelAsync(sipRequest);
                    break;

                case SIPMethodsEnum.OPTIONS:
                    // Many GSM gateways send periodic OPTIONS as a keepalive/health-check; a
                    // plain 200 OK is all that's required.
                    await _sipTransport!.SendResponseAsync(
                        SIPResponse.GetResponse(sipRequest, SIPResponseStatusCodesEnum.Ok, null));
                    break;

                default:
                    await _sipTransport!.SendResponseAsync(
                        SIPResponse.GetResponse(sipRequest, SIPResponseStatusCodesEnum.MethodNotAllowed, null));
                    break;
            }
        }
        catch (Exception ex)
        {
            // A single malformed/unexpected SIP message must never take down the transport
            // loop or the app - log and move on.
            Log.Error(ex, "Unhandled error processing incoming SIP {Method} request from {RemoteEndPoint}",
                sipRequest?.Method, remoteEndPoint);
        }
    }

    // =====================================================================
    // REGISTER (registrar)
    // =====================================================================

    private async Task HandleRegisterAsync(SIPEndPoint remoteEndPoint, SIPRequest sipRequest)
    {
        var contactHeader = sipRequest.Header.Contact?.FirstOrDefault();

        if (contactHeader == null)
        {
            // A REGISTER with no Contact header is a "fetch current bindings" query. v1 does
            // not track/return a full binding set - just acknowledge without changing state.
            await _sipTransport!.SendResponseAsync(
                SIPResponse.GetResponse(sipRequest, SIPResponseStatusCodesEnum.Ok, null));
            return;
        }

        long expires;
        if (contactHeader.Expires >= 0)
        {
            expires = contactHeader.Expires;
        }
        else if (sipRequest.Header.Expires > 0)
        {
            expires = sipRequest.Header.Expires;
        }
        else
        {
            expires = 3600;
        }

        var okResponse = SIPResponse.GetResponse(sipRequest, SIPResponseStatusCodesEnum.Ok, null);
        var responseContact = new SIPContactHeader(contactHeader.ContactName, contactHeader.ContactURI)
        {
            Expires = expires
        };
        okResponse.Header.Contact = new List<SIPContactHeader> { responseContact };
        okResponse.Header.Expires = expires;
        okResponse.Header.CSeqMethod = SIPMethodsEnum.REGISTER;

        await _sipTransport!.SendResponseAsync(okResponse);

        lock (_regLock)
        {
            _gatewayRemoteEndPoint = remoteEndPoint;
            _gatewayContactUri = contactHeader.ContactURI;
        }

        if (expires <= 0)
        {
            _registrationExpiryTimer?.Dispose();
            _registrationExpiryTimer = null;
            SetRegistrationState(SipRegistrationState.Unregistered);
            Log.Information("Gateway at {RemoteEndPoint} de-registered", remoteEndPoint);
            return;
        }

        SetRegistrationState(SipRegistrationState.Registered);

        _registrationExpiryTimer?.Dispose();
        _registrationExpiryTimer = new System.Threading.Timer(
            _ =>
            {
                Log.Warning("SIP gateway registration lapsed without a refresh");
                SetRegistrationState(SipRegistrationState.Unregistered);
            },
            null,
            TimeSpan.FromSeconds(expires),
            Timeout.InfiniteTimeSpan);

        Log.Information("Gateway registered from {RemoteEndPoint}, contact {Contact}, expires {Expires}s",
            remoteEndPoint, contactHeader.ContactURI, expires);
    }

    private void SetRegistrationState(SipRegistrationState state)
    {
        bool changed;
        lock (_regLock)
        {
            changed = _registrationState != state;
            _registrationState = state;
        }
        if (changed)
        {
            RegistrationStateChanged?.Invoke(state);
        }
    }

    // =====================================================================
    // Inbound call (UAS side)
    // =====================================================================

    private async Task HandleInviteAsync(SIPEndPoint remoteEndPoint, SIPRequest sipRequest)
    {
        bool alreadyOnACall;
        lock (_callLock)
        {
            alreadyOnACall = _currentCall != null;
        }

        if (alreadyOnACall)
        {
            await _sipTransport!.SendResponseAsync(
                SIPResponse.GetResponse(sipRequest, SIPResponseStatusCodesEnum.BusyHere, null));
            return;
        }

        // Prefer P-Asserted-Identity for the real calling party when the gateway supplies it,
        // falling back to the From header URI.
        string? paiUser = sipRequest.Header.PassertedIdentity?.FirstOrDefault()?.URI?.User;
        string fromUser = sipRequest.Header.From?.FromURI?.User ?? "unknown";
        string callerNumber = !string.IsNullOrWhiteSpace(paiUser) ? paiUser! : fromUser;

        var call = new CallRecord
        {
            Direction = CallDirection.Inbound,
            RemoteNumber = callerNumber,
            StartedAt = DateTimeOffset.UtcNow,
            State = CallLifecycleState.Ringing
        };

        string localTag = Guid.NewGuid().ToString("N").Substring(0, 8);

        lock (_callLock)
        {
            _currentCall = call;
            _uasIncomingInvite = sipRequest;
            _localTagUas = localTag;
            _dialogCallId = sipRequest.Header.CallId;
        }

        Log.Information("Incoming call from {Number}", callerNumber);
        CallStateChanged?.Invoke(call);

        var ringing = SIPResponse.GetResponse(sipRequest, SIPResponseStatusCodesEnum.Ringing, null);
        ringing.Header.To.ToTag = localTag;
        await _sipTransport!.SendResponseAsync(ringing);
    }

    public async Task AnswerAsync()
    {
        SIPRequest? invite;
        CallRecord? call;
        string? localTag;
        lock (_callLock)
        {
            invite = _uasIncomingInvite;
            call = _currentCall;
            localTag = _localTagUas;
        }

        if (invite == null || call == null || call.State != CallLifecycleState.Ringing)
        {
            Log.Warning("AnswerAsync called with no ringing inbound call to answer");
            return;
        }

        try
        {
            var remoteSdp = SDP.ParseSDPDescription(invite.Body);

            var rtpSession = new RTPSession(false, false, false);
            rtpSession.addTrack(new MediaStreamTrack(new[]
            {
                SDPWellKnownMediaFormatsEnum.PCMU,
                SDPWellKnownMediaFormatsEnum.PCMA
            }));

            var setResult = rtpSession.SetRemoteDescription(SdpType.offer, remoteSdp);
            if (setResult != SetDescriptionResultEnum.OK)
            {
                Log.Error("Failed to negotiate SDP for inbound call: {Result}", setResult);
                await _sipTransport!.SendResponseAsync(
                    SIPResponse.GetResponse(invite, SIPResponseStatusCodesEnum.NotAcceptable, null));
                rtpSession.Dispose();
                FinalizeCallAsEnded();
                return;
            }

            var answerSdp = rtpSession.CreateAnswer(null);
            bool isPcma = IsAnswerPcma(answerSdp);

            rtpSession.OnRtpPacketReceived += (_, mediaType, packet) =>
                OnAudioRtpPacketReceived(mediaType, packet, isPcma);

            await rtpSession.Start();

            lock (_callLock)
            {
                _rtpSession = rtpSession;
                _negotiatedIsPcma = isPcma;
            }

            var okResponse = SIPResponse.GetResponse(invite, SIPResponseStatusCodesEnum.Ok, null);
            okResponse.Header.To.ToTag = localTag;
            okResponse.Header.ContentType = "application/sdp";
            var body = answerSdp.ToString();
            okResponse.Body = body;
            okResponse.Header.ContentLength = Encoding.UTF8.GetByteCount(body);

            var localSipEndPoint = invite.LocalSIPEndPoint
                ?? new SIPEndPoint(SIPProtocolsEnum.udp, IPAddress.Any, _listenPort);
            var contactUri = new SIPURI(SIPSchemesEnum.sip, localSipEndPoint);
            okResponse.Header.Contact = new List<SIPContactHeader> { new SIPContactHeader(null, contactUri) };

            await _sipTransport!.SendResponseAsync(okResponse);

            Log.Information("Answered inbound call from {Number}; awaiting ACK", call.RemoteNumber);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error answering inbound call");
        }
    }

    private void HandleAck(SIPRequest ackRequest)
    {
        try
        {
            CallRecord? call;
            RTPSession? rtpSession;
            bool isPcma;
            string? dialogCallId;

            lock (_callLock)
            {
                call = _currentCall;
                rtpSession = _rtpSession;
                isPcma = _negotiatedIsPcma;
                dialogCallId = _dialogCallId;
            }

            if (call == null || call.Direction != CallDirection.Inbound || call.State != CallLifecycleState.Ringing)
            {
                return; // Not awaiting an ACK right now.
            }

            if (dialogCallId == null || ackRequest.Header.CallId != dialogCallId)
            {
                return; // ACK for a different/stale dialog.
            }

            lock (_callLock)
            {
                call.State = CallLifecycleState.InCall;
                call.AnsweredAt = DateTimeOffset.UtcNow;
            }

            if (rtpSession != null)
            {
                StartKeepAliveTimer(rtpSession, isPcma);
            }

            CallStateChanged?.Invoke(call);
            Log.Information("Inbound call from {Number} is now active (ACK received)", call.RemoteNumber);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error handling ACK");
        }
    }

    // =====================================================================
    // Outbound call (UAC side)
    // =====================================================================

    public async Task<bool> DialAsync(string number)
    {
        SIPEndPoint? gatewayEndPoint;
        SIPURI? gatewayContact;

        lock (_regLock)
        {
            if (_registrationState != SipRegistrationState.Registered)
            {
                return false;
            }
            gatewayEndPoint = _gatewayRemoteEndPoint;
            gatewayContact = _gatewayContactUri;
        }

        lock (_callLock)
        {
            if (_currentCall != null)
            {
                return false;
            }
        }

        if (gatewayEndPoint == null)
        {
            return false;
        }

        try
        {
            string gatewayHost = gatewayContact?.Host ?? gatewayEndPoint.Address.ToString();
            var targetUri = new SIPURI(number, gatewayHost, null);

            var localIp = GetLocalIpForRemote(gatewayEndPoint.Address);
            var localSipEndPoint = new SIPEndPoint(SIPProtocolsEnum.udp, localIp, _listenPort);
            var localUri = new SIPURI("callsentry", $"{localIp}:{_listenPort}", null);

            string fromTag = Guid.NewGuid().ToString("N").Substring(0, 8);
            string callId = Guid.NewGuid().ToString();

            var from = new SIPFromHeader("CallSentry", localUri, fromTag);
            var to = new SIPToHeader(null, targetUri, null);

            var inviteRequest = SIPRequest.GetRequest(SIPMethodsEnum.INVITE, targetUri, to, from);
            inviteRequest.Header.CallId = callId;
            inviteRequest.Header.CSeq = 1;
            inviteRequest.Header.CSeqMethod = SIPMethodsEnum.INVITE;
            inviteRequest.Header.MaxForwards = 70;
            inviteRequest.Header.Contact = new List<SIPContactHeader> { new SIPContactHeader(null, localUri) };
            inviteRequest.Header.Vias = new SIPViaSet();
            inviteRequest.Header.Vias.PushViaHeader(new SIPViaHeader(localSipEndPoint, CreateBranch()));

            var rtpSession = new RTPSession(false, false, false);
            rtpSession.addTrack(new MediaStreamTrack(new[]
            {
                SDPWellKnownMediaFormatsEnum.PCMU,
                SDPWellKnownMediaFormatsEnum.PCMA
            }));

            var offerSdp = rtpSession.CreateOffer(localIp);
            var offerBody = offerSdp.ToString();
            inviteRequest.Header.ContentType = "application/sdp";
            inviteRequest.Body = offerBody;
            inviteRequest.Header.ContentLength = Encoding.UTF8.GetByteCount(offerBody);

            var call = new CallRecord
            {
                Direction = CallDirection.Outbound,
                RemoteNumber = number,
                StartedAt = DateTimeOffset.UtcNow,
                State = CallLifecycleState.Dialing
            };

            var finalResponseTcs = new TaskCompletionSource<SIPResponse>(TaskCreationOptions.RunContinuationsAsynchronously);

            lock (_callLock)
            {
                _currentCall = call;
                _uacOutgoingInvite = inviteRequest;
                _uacTargetEndPoint = gatewayEndPoint;
                _uacFinalResponseTcs = finalResponseTcs;
                _dialogCallId = callId;
                _rtpSession = rtpSession;
            }

            CallStateChanged?.Invoke(call);

            await _sipTransport!.SendRequestAsync(gatewayEndPoint, inviteRequest);

            Log.Information("Dialing {Number} via gateway {GatewayEndPoint}", number, gatewayEndPoint);

            // Fire-and-forget dial timeout watchdog; DialAsync itself returns as soon as the
            // INVITE has been handed to the transport, since the interface contract is "the
            // dial was initiated", not "the call was answered" (that's reported via events).
            _ = WatchForDialTimeoutAsync(call, callId);

            return true;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error dialing {Number}", number);
            FinalizeCallAsEnded();
            return false;
        }
    }

    private async Task WatchForDialTimeoutAsync(CallRecord call, string callId)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(60));

            bool stillDialing;
            lock (_callLock)
            {
                stillDialing = _currentCall == call && _dialogCallId == callId
                    && call.State == CallLifecycleState.Dialing;
            }

            if (stillDialing)
            {
                Log.Warning("Outbound call to {Number} timed out waiting for an answer; cancelling", call.RemoteNumber);
                await HangupAsync();
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error in dial timeout watchdog");
        }
    }

    private async Task OnResponseReceivedAsync(SIPEndPoint localSipEndPoint, SIPEndPoint remoteEndPoint, SIPResponse sipResponse)
    {
        try
        {
            string? dialogCallId;
            TaskCompletionSource<SIPResponse>? tcs;

            lock (_callLock)
            {
                dialogCallId = _dialogCallId;
                tcs = _uacFinalResponseTcs;
            }

            if (dialogCallId == null || sipResponse.Header.CallId != dialogCallId)
            {
                return; // Not a response to our currently tracked outbound INVITE.
            }

            if (sipResponse.Header.CSeqMethod != SIPMethodsEnum.INVITE)
            {
                return; // Responses to our own BYE/CANCEL don't need special handling for v1.
            }

            if (sipResponse.StatusCode < 200)
            {
                return; // Provisional (100/180/183) - nothing to do yet.
            }

            lock (_callLock)
            {
                _uacFinalResponseTcs = null;
            }
            tcs?.TrySetResult(sipResponse);

            if (sipResponse.StatusCode is >= 200 and < 300)
            {
                await HandleOutboundCallAnsweredAsync(sipResponse);
            }
            else
            {
                Log.Information("Outbound call failed/rejected: {Status} {Reason}",
                    sipResponse.StatusCode, sipResponse.ReasonPhrase);
                await SendNonSuccessAckAsync(sipResponse);
                FinalizeCallAsEnded();
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Unhandled error processing incoming SIP response from {RemoteEndPoint}", remoteEndPoint);
        }
    }

    private async Task HandleOutboundCallAnsweredAsync(SIPResponse okResponse)
    {
        RTPSession? rtpSession;
        CallRecord? call;
        SIPRequest? invite;
        SIPEndPoint? targetEndPoint;

        lock (_callLock)
        {
            rtpSession = _rtpSession;
            call = _currentCall;
            invite = _uacOutgoingInvite;
            targetEndPoint = _uacTargetEndPoint;
        }

        if (rtpSession == null || call == null || invite == null || targetEndPoint == null)
        {
            return;
        }

        try
        {
            var answerSdp = SDP.ParseSDPDescription(okResponse.Body);
            var setResult = rtpSession.SetRemoteDescription(SdpType.answer, answerSdp);
            bool isPcma = setResult == SetDescriptionResultEnum.OK && IsAnswerPcma(answerSdp);

            rtpSession.OnRtpPacketReceived += (_, mediaType, packet) =>
                OnAudioRtpPacketReceived(mediaType, packet, isPcma);

            await rtpSession.Start();

            var ackTargetUri = okResponse.Header.Contact?.FirstOrDefault()?.ContactURI ?? invite.URI;
            var ackRequest = SIPRequest.GetRequest(SIPMethodsEnum.ACK, ackTargetUri);
            ackRequest.Header.CallId = invite.Header.CallId;
            ackRequest.Header.CSeq = invite.Header.CSeq;
            ackRequest.Header.CSeqMethod = SIPMethodsEnum.ACK;
            ackRequest.Header.From = invite.Header.From;
            ackRequest.Header.To = okResponse.Header.To;
            ackRequest.Header.MaxForwards = 70;
            ackRequest.Header.Vias = invite.Header.Vias;

            await _sipTransport!.SendRequestAsync(targetEndPoint, ackRequest);

            lock (_callLock)
            {
                _negotiatedIsPcma = isPcma;
                _uacAnsweredToHeader = okResponse.Header.To;
                _uacAnsweredContactUri = ackTargetUri;
                call.State = CallLifecycleState.InCall;
                call.AnsweredAt = DateTimeOffset.UtcNow;
            }

            StartKeepAliveTimer(rtpSession, isPcma);
            CallStateChanged?.Invoke(call);

            Log.Information("Outbound call to {Number} answered", call.RemoteNumber);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error completing outbound call answer handshake");
        }
    }

    private async Task SendNonSuccessAckAsync(SIPResponse response)
    {
        try
        {
            SIPRequest? invite;
            SIPEndPoint? targetEndPoint;
            lock (_callLock)
            {
                invite = _uacOutgoingInvite;
                targetEndPoint = _uacTargetEndPoint;
            }

            if (invite == null || targetEndPoint == null)
            {
                return;
            }

            var ackRequest = SIPRequest.GetRequest(SIPMethodsEnum.ACK, invite.URI);
            ackRequest.Header.CallId = invite.Header.CallId;
            ackRequest.Header.CSeq = invite.Header.CSeq;
            ackRequest.Header.CSeqMethod = SIPMethodsEnum.ACK;
            ackRequest.Header.From = invite.Header.From;
            ackRequest.Header.To = response.Header.To;
            ackRequest.Header.MaxForwards = 70;
            ackRequest.Header.Vias = invite.Header.Vias;

            await _sipTransport!.SendRequestAsync(targetEndPoint, ackRequest);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error sending ACK for a non-2xx final response");
        }
    }

    // =====================================================================
    // BYE / CANCEL (either direction)
    // =====================================================================

    private async Task HandleByeAsync(SIPRequest byeRequest)
    {
        try
        {
            await _sipTransport!.SendResponseAsync(
                SIPResponse.GetResponse(byeRequest, SIPResponseStatusCodesEnum.Ok, null));

            bool isOurDialog;
            lock (_callLock)
            {
                isOurDialog = _currentCall != null && _dialogCallId != null
                    && byeRequest.Header.CallId == _dialogCallId;
            }

            if (isOurDialog)
            {
                Log.Information("Remote party ended the call (BYE)");
                FinalizeCallAsEnded();
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error handling BYE");
        }
    }

    private async Task HandleCancelAsync(SIPRequest cancelRequest)
    {
        try
        {
            await _sipTransport!.SendResponseAsync(
                SIPResponse.GetResponse(cancelRequest, SIPResponseStatusCodesEnum.Ok, null));

            SIPRequest? invite;
            string? localTag;
            lock (_callLock)
            {
                invite = _uasIncomingInvite;
                localTag = _localTagUas;
            }

            if (invite != null && cancelRequest.Header.CallId == invite.Header.CallId)
            {
                var terminated = SIPResponse.GetResponse(invite, SIPResponseStatusCodesEnum.RequestTerminated, null);
                terminated.Header.To.ToTag = localTag;
                await _sipTransport!.SendResponseAsync(terminated);

                Log.Information("Inbound call cancelled by caller before it was answered");
                FinalizeCallAsEnded();
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error handling CANCEL");
        }
    }

    public async Task HangupAsync()
    {
        CallRecord? call;
        lock (_callLock)
        {
            call = _currentCall;
        }
        if (call == null)
        {
            return;
        }

        try
        {
            if (call.State == CallLifecycleState.InCall)
            {
                await SendByeForCurrentDialogAsync(call);
            }
            else if (call.Direction == CallDirection.Outbound
                     && call.State is CallLifecycleState.Dialing or CallLifecycleState.Ringing)
            {
                await SendCancelForOutboundInviteAsync();
            }
            else if (call.Direction == CallDirection.Inbound && call.State == CallLifecycleState.Ringing)
            {
                // Rejecting an inbound call that hasn't been answered yet means sending a
                // final rejection response to the original INVITE transaction (486 Busy Here),
                // NOT a CANCEL - CANCEL is only meaningful when sent by the party that issued
                // the INVITE (the gateway/caller), which we are not in this direction.
                await SendBusyRejectionForInboundInviteAsync();
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error hanging up current call");
        }
        finally
        {
            FinalizeCallAsEnded();
        }
    }

    private async Task SendByeForCurrentDialogAsync(CallRecord call)
    {
        SIPEndPoint? targetEndPoint;
        SIPURI? targetUri;
        SIPFromHeader? from;
        SIPToHeader? to;
        string? callId;
        int cseq;

        lock (_callLock)
        {
            callId = _dialogCallId;

            if (call.Direction == CallDirection.Inbound)
            {
                targetEndPoint = _uasIncomingInvite?.RemoteSIPEndPoint;
                targetUri = _uasIncomingInvite?.Header.Contact?.FirstOrDefault()?.ContactURI ?? _uasIncomingInvite?.URI;
                from = _uasIncomingInvite == null
                    ? null
                    : new SIPFromHeader(null, _uasIncomingInvite.URI, _localTagUas);
                to = _uasIncomingInvite == null
                    ? null
                    : new SIPToHeader(null, _uasIncomingInvite.Header.From.FromURI, _uasIncomingInvite.Header.From.FromTag);
                cseq = 1; // First in-dialog request we originate as the (former) UAS.
            }
            else
            {
                targetEndPoint = _uacTargetEndPoint;
                targetUri = _uacAnsweredContactUri ?? _uacOutgoingInvite?.URI;
                from = _uacOutgoingInvite?.Header.From;
                to = _uacAnsweredToHeader ?? _uacOutgoingInvite?.Header.To;
                cseq = 2; // Our INVITE used CSeq 1.
            }
        }

        if (targetEndPoint == null || targetUri == null || from == null || to == null || callId == null)
        {
            Log.Warning("Cannot send BYE: dialog state is incomplete");
            return;
        }

        var bye = SIPRequest.GetRequest(SIPMethodsEnum.BYE, targetUri);
        bye.Header.CallId = callId;
        bye.Header.From = from;
        bye.Header.To = to;
        bye.Header.CSeq = cseq;
        bye.Header.CSeqMethod = SIPMethodsEnum.BYE;
        bye.Header.MaxForwards = 70;
        bye.Header.Vias = new SIPViaSet();

        var localIp = GetLocalIpForRemote(targetEndPoint.Address);
        bye.Header.Vias.PushViaHeader(new SIPViaHeader(new SIPEndPoint(SIPProtocolsEnum.udp, localIp, _listenPort), CreateBranch()));

        await _sipTransport!.SendRequestAsync(targetEndPoint, bye);
    }

    private async Task SendCancelForOutboundInviteAsync()
    {
        SIPRequest? invite;
        SIPEndPoint? targetEndPoint;
        lock (_callLock)
        {
            invite = _uacOutgoingInvite;
            targetEndPoint = _uacTargetEndPoint;
        }

        if (invite == null || targetEndPoint == null)
        {
            return;
        }

        var cancel = SIPRequest.GetRequest(SIPMethodsEnum.CANCEL, invite.URI);
        cancel.Header.CallId = invite.Header.CallId;
        cancel.Header.From = invite.Header.From;
        cancel.Header.To = invite.Header.To;
        cancel.Header.CSeq = invite.Header.CSeq;
        cancel.Header.CSeqMethod = SIPMethodsEnum.CANCEL;
        cancel.Header.MaxForwards = 70;
        cancel.Header.Vias = invite.Header.Vias; // CANCEL must reuse the INVITE's branch/Via.

        await _sipTransport!.SendRequestAsync(targetEndPoint, cancel);
    }

    private async Task SendBusyRejectionForInboundInviteAsync()
    {
        SIPRequest? invite;
        string? localTag;
        lock (_callLock)
        {
            invite = _uasIncomingInvite;
            localTag = _localTagUas;
        }

        if (invite == null)
        {
            return;
        }

        var busy = SIPResponse.GetResponse(invite, SIPResponseStatusCodesEnum.BusyHere, null);
        busy.Header.To.ToTag = localTag;
        await _sipTransport!.SendResponseAsync(busy);
    }

    // =====================================================================
    // Call finalization
    // =====================================================================

    private void FinalizeCallAsEnded()
    {
        CallRecord? call;
        RTPSession? rtpSession;
        CallRecordingSink? sink;
        System.Threading.Timer? keepAlive;

        lock (_callLock)
        {
            call = _currentCall;
            rtpSession = _rtpSession;
            sink = _recordingSink;
            keepAlive = _keepAliveTimer;

            _rtpSession = null;
            _recordingSink = null;
            _keepAliveTimer = null;
            _uasIncomingInvite = null;
            _localTagUas = null;
            _uacOutgoingInvite = null;
            _uacTargetEndPoint = null;
            _uacFinalResponseTcs = null;
            _uacAnsweredToHeader = null;
            _uacAnsweredContactUri = null;
            _dialogCallId = null;
            _negotiatedIsPcma = false;
            // _currentCall is intentionally left set until after CallStateChanged fires below.
        }

        if (call == null)
        {
            return;
        }

        keepAlive?.Dispose();

        try
        {
            rtpSession?.Close("call ended");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error closing RTP session");
        }

        try
        {
            rtpSession?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error disposing RTP session");
        }

        sink?.Dispose();

        var now = DateTimeOffset.UtcNow;
        call.EndedAt = now;
        call.DurationSec = call.AnsweredAt.HasValue
            ? (int)(now - call.AnsweredAt.Value).TotalSeconds
            : 0;
        call.RecordingPath = sink?.FilePath;
        call.State = CallLifecycleState.Ended;

        CallStateChanged?.Invoke(call);

        lock (_callLock)
        {
            _currentCall = null;
        }
    }

    // =====================================================================
    // RTP audio
    // =====================================================================

    private void OnAudioRtpPacketReceived(SDPMediaTypesEnum mediaType, RTPPacket packet, bool defaultIsPcma)
    {
        try
        {
            if (mediaType != SDPMediaTypesEnum.audio || packet?.Payload is not { Length: > 0 })
            {
                return;
            }

            // Payload type 0 = PCMU, 8 = PCMA per the static G.711 assignments we always offer;
            // anything else (unexpected) falls back to the codec negotiated for this call.
            bool isPcma = packet.Header.PayloadType switch
            {
                0 => false,
                8 => true,
                _ => defaultIsPcma
            };

            CallRecordingSink? sink;
            CallRecord? call;
            lock (_callLock)
            {
                call = _currentCall;
                sink = _recordingSink;
                if (sink == null && call != null)
                {
                    var path = Path.Combine(RecordingDirectory, call.LocalId + ".wav");
                    sink = new CallRecordingSink(path);
                    _recordingSink = sink;
                }
            }

            sink?.WriteFrame(packet.Payload, null, isPcma);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error processing received RTP audio packet");
        }
    }

    private void StartKeepAliveTimer(RTPSession rtpSession, bool isPcma)
    {
        byte silenceByte = isPcma ? G711Codec.SilenceByteALaw : G711Codec.SilenceByteMuLaw;
        var silenceFrame = new byte[RtpFrameBytes];
        Array.Fill(silenceFrame, silenceByte);

        // This app is a passive recorder, not an IVR: it never needs to originate meaningful
        // audio, only send a steady stream of G.711 comfort-noise/silence frames to keep the
        // RTP media path alive and satisfy gateways that expect bidirectional audio.
        var timer = new System.Threading.Timer(
            _ =>
            {
                try
                {
                    if (!rtpSession.IsClosed)
                    {
                        rtpSession.SendAudio(RtpFrameBytes, silenceFrame);
                    }
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "Error sending RTP keepalive frame");
                }
            },
            null,
            TimeSpan.Zero,
            TimeSpan.FromMilliseconds(RtpFrameDurationMs));

        lock (_callLock)
        {
            _keepAliveTimer?.Dispose();
            _keepAliveTimer = timer;
        }
    }

    private static bool IsAnswerPcma(SDP answerSdp)
    {
        var audioAnnouncement = answerSdp.Media.FirstOrDefault(m => m.Media == SDPMediaTypesEnum.audio);
        var format = audioAnnouncement?.MediaFormats.Values.FirstOrDefault();
        return format?.ID == 8;
    }

    private static string CreateBranch() => "z9hG4bK" + Guid.NewGuid().ToString("N");

    private static IPAddress GetLocalIpForRemote(IPAddress remoteAddress)
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect(remoteAddress, 5060);
            return ((IPEndPoint)socket.LocalEndPoint!).Address;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not determine local IP for {RemoteAddress}; falling back to loopback", remoteAddress);
            return IPAddress.Loopback;
        }
    }
}
