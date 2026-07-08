namespace CallSentry.App.Services.Sip;

/// <summary>
/// From-scratch implementation of the standard ITU-T G.711 companding algorithms
/// (mu-law and A-law) for 8kHz mono 16-bit linear PCM audio. These are the classic,
/// widely published reference algorithms (the same bit-twiddling used by the
/// original Sun/CCITT g711.c and reproduced in countless telephony stacks since) -
/// there is no proprietary or licensed code involved.
/// </summary>
public static class G711Codec
{
    // ---- mu-law ----

    private const int MuLawBias = 0x84; // 132, the bias added before segment/exponent lookup
    private const int MuLawClip = 32635;

    /// <summary>The idle-channel / comfort-noise byte for a silent mu-law sample (encodes linear 0).</summary>
    public static byte SilenceByteMuLaw => 0xFF;

    /// <summary>The idle-channel / comfort-noise byte for a silent A-law sample (encodes linear 0).</summary>
    public static byte SilenceByteALaw => 0xD5;

    public static byte[] EncodePcm16ToMuLaw(ReadOnlySpan<short> pcm)
    {
        var result = new byte[pcm.Length];
        for (int i = 0; i < pcm.Length; i++)
        {
            result[i] = LinearToMuLawSample(pcm[i]);
        }
        return result;
    }

    public static short[] DecodeMuLawToPcm16(ReadOnlySpan<byte> ulaw)
    {
        var result = new short[ulaw.Length];
        for (int i = 0; i < ulaw.Length; i++)
        {
            result[i] = MuLawToLinearSample(ulaw[i]);
        }
        return result;
    }

    private static byte LinearToMuLawSample(short sampleIn)
    {
        int sign = (sampleIn >> 8) & 0x80;
        int sample = sign != 0 ? -(int)sampleIn : sampleIn;
        if (sample > MuLawClip)
        {
            sample = MuLawClip;
        }
        sample += MuLawBias;

        int exponent = 7;
        for (int i = 0; i < MuLawSegmentTable.Length; i++)
        {
            if (sample <= MuLawSegmentTable[i])
            {
                exponent = i;
                break;
            }
        }

        int mantissa = (sample >> (exponent + 3)) & 0x0F;
        int ulawByte = ~(sign | (exponent << 4) | mantissa);
        return (byte)ulawByte;
    }

    // Full 8-segment table for the classic algorithm (sample already has BIAS added,
    // range is effectively 13 bits: 0..8159+BIAS).
    private static readonly int[] MuLawSegmentTable =
    {
        0x00FF, 0x01FF, 0x03FF, 0x07FF, 0x0FFF, 0x1FFF, 0x3FFF, 0x7FFF
    };

    private static short MuLawToLinearSample(byte ulawByteIn)
    {
        int ulawByte = ~ulawByteIn & 0xFF;
        int sign = ulawByte & 0x80;
        int exponent = (ulawByte >> 4) & 0x07;
        int mantissa = ulawByte & 0x0F;

        int sample = ((mantissa << 3) + MuLawBias) << exponent;
        sample -= MuLawBias;

        return (short)(sign != 0 ? -sample : sample);
    }

    // ---- A-law ----

    private const int ALawSignBit = 0x80;
    private const int ALawQuantMask = 0x0F;
    private const int ALawSegShift = 4;
    private const int ALawSegMask = 0x70;

    private static readonly short[] ALawSegmentEnd =
    {
        0x1F, 0x3F, 0x7F, 0xFF, 0x1FF, 0x3FF, 0x7FF, 0xFFF
    };

    public static byte[] EncodePcm16ToALaw(ReadOnlySpan<short> pcm)
    {
        var result = new byte[pcm.Length];
        for (int i = 0; i < pcm.Length; i++)
        {
            result[i] = LinearToALawSample(pcm[i]);
        }
        return result;
    }

    public static short[] DecodeALawToPcm16(ReadOnlySpan<byte> alaw)
    {
        var result = new short[alaw.Length];
        for (int i = 0; i < alaw.Length; i++)
        {
            result[i] = ALawToLinearSample(alaw[i]);
        }
        return result;
    }

    private static byte LinearToALawSample(short sampleIn)
    {
        int pcmVal = sampleIn >> 3;
        int mask;
        if (pcmVal >= 0)
        {
            mask = 0xD5;
        }
        else
        {
            mask = 0x55;
            pcmVal = -pcmVal - 1;
        }

        int seg = SearchSegment(pcmVal, ALawSegmentEnd);

        byte aVal;
        if (seg >= ALawSegmentEnd.Length)
        {
            aVal = (byte)(0x7F ^ mask);
        }
        else
        {
            aVal = (byte)(seg << ALawSegShift);
            aVal |= (byte)(seg < 2
                ? (pcmVal >> 1) & ALawQuantMask
                : (pcmVal >> seg) & ALawQuantMask);
            aVal = (byte)(aVal ^ mask);
        }

        return aVal;
    }

    private static int SearchSegment(int val, short[] table)
    {
        for (int i = 0; i < table.Length; i++)
        {
            if (val <= table[i])
            {
                return i;
            }
        }
        return table.Length;
    }

    private static short ALawToLinearSample(byte aValIn)
    {
        int aVal = aValIn ^ 0x55;

        int t = (aVal & ALawQuantMask) << 4;
        int seg = (aVal & ALawSegMask) >> ALawSegShift;

        switch (seg)
        {
            case 0:
                t += 8;
                break;
            case 1:
                t += 0x108;
                break;
            default:
                t += 0x108;
                t <<= seg - 1;
                break;
        }

        return (short)((aVal & ALawSignBit) != 0 ? t : -t);
    }
}
