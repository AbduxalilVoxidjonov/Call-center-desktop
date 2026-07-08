using NAudio.Wave;

namespace CallSentry.App.Services.Sip;

/// <summary>
/// Captures a call's G.711 RTP payloads to a single 8kHz mono 16-bit PCM WAV file.
/// RTP receive callbacks can arrive on a thread-pool thread at any time, including
/// concurrently with the call-ending code disposing this sink, so all access to the
/// underlying <see cref="WaveFileWriter"/> is guarded by <see cref="_writeLock"/>.
/// </summary>
public sealed class CallRecordingSink : IDisposable
{
    private readonly object _writeLock = new();
    private WaveFileWriter? _writer;
    private bool _disposed;

    public string FilePath { get; }

    public CallRecordingSink(string filePath)
    {
        FilePath = filePath;
        var directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var format = new WaveFormat(8000, 16, 1);
        _writer = new WaveFileWriter(filePath, format);
    }

    /// <summary>
    /// Decodes whichever of the remote/local G.711 payloads are present for this ~20ms frame
    /// and writes the resulting PCM16 samples to the WAV file. If both sides are present they
    /// are summed sample-by-sample (clamped to the short range); if only one side is present
    /// it is written directly.
    /// </summary>
    public void WriteFrame(byte[]? remoteG711Payload, byte[]? localG711Payload, bool isPcma)
    {
        short[]? remotePcm = remoteG711Payload is { Length: > 0 }
            ? Decode(remoteG711Payload, isPcma)
            : null;

        short[]? localPcm = localG711Payload is { Length: > 0 }
            ? Decode(localG711Payload, isPcma)
            : null;

        short[] mixed;
        if (remotePcm is not null && localPcm is not null)
        {
            int len = Math.Min(remotePcm.Length, localPcm.Length);
            mixed = new short[len];
            for (int i = 0; i < len; i++)
            {
                int sum = remotePcm[i] + localPcm[i];
                mixed[i] = (short)Math.Clamp(sum, short.MinValue, short.MaxValue);
            }
        }
        else if (remotePcm is not null)
        {
            mixed = remotePcm;
        }
        else if (localPcm is not null)
        {
            mixed = localPcm;
        }
        else
        {
            return;
        }

        var bytes = new byte[mixed.Length * 2];
        for (int i = 0; i < mixed.Length; i++)
        {
            var sampleBytes = BitConverter.GetBytes(mixed[i]); // little-endian on this platform
            bytes[i * 2] = sampleBytes[0];
            bytes[i * 2 + 1] = sampleBytes[1];
        }

        lock (_writeLock)
        {
            if (_disposed)
            {
                return;
            }
            _writer?.Write(bytes, 0, bytes.Length);
        }
    }

    private static short[] Decode(byte[] payload, bool isPcma) =>
        isPcma ? G711Codec.DecodeALawToPcm16(payload) : G711Codec.DecodeMuLawToPcm16(payload);

    /// <summary>Flushes and finalizes the WAV header. Safe to call multiple times.</summary>
    public void Dispose()
    {
        lock (_writeLock)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;

            try
            {
                _writer?.Flush();
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Error flushing call recording WAV file {FilePath}", FilePath);
            }

            try
            {
                _writer?.Dispose();
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Error closing call recording WAV file {FilePath}", FilePath);
            }
            finally
            {
                _writer = null;
            }
        }
    }
}
