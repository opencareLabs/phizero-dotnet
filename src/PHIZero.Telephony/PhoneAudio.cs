namespace PHIZero.Telephony;

/// <summary>Audio helpers for phone streams: G.711 mu-law (Twilio, 8 kHz) and 16-bit PCM (ACS, 16 or 24 kHz).</summary>
public static class PhoneAudio
{
    const int Bias = 0x84, Clip = 32635;

    /// <summary>G.711 mu-law byte to a 16-bit sample.</summary>
    public static short MuLawToLinear(byte u)
    {
        u = (byte)~u;
        int t = ((u & 0x0F) << 3) + Bias;
        t <<= (u & 0x70) >> 4;
        return (short)((u & 0x80) != 0 ? Bias - t : t - Bias);
    }

    /// <summary>A 16-bit sample to G.711 mu-law.</summary>
    public static byte LinearToMuLaw(short sample)
    {
        int s = sample;
        int sign = (s >> 8) & 0x80;
        if (sign != 0) s = -s;
        if (s > Clip) s = Clip;
        s += Bias;
        int exponent = 7;
        for (int mask = 0x4000; (s & mask) == 0 && exponent > 0; mask >>= 1) exponent--;
        int mantissa = (s >> (exponent + 3)) & 0x0F;
        return (byte)~(sign | (exponent << 4) | mantissa);
    }

    public static short[] DecodeMuLaw(ReadOnlySpan<byte> data)
    {
        var o = new short[data.Length];
        for (int i = 0; i < data.Length; i++) o[i] = MuLawToLinear(data[i]);
        return o;
    }

    public static byte[] EncodeMuLaw(ReadOnlySpan<short> pcm)
    {
        var o = new byte[pcm.Length];
        for (int i = 0; i < pcm.Length; i++) o[i] = LinearToMuLaw(pcm[i]);
        return o;
    }

    /// <summary>Little-endian 16-bit PCM bytes to samples.</summary>
    public static short[] FromPcm16(ReadOnlySpan<byte> data)
    {
        var o = new short[data.Length / 2];
        for (int i = 0; i < o.Length; i++) o[i] = (short)(data[2 * i] | (data[2 * i + 1] << 8));
        return o;
    }

    public static byte[] ToPcm16(ReadOnlySpan<short> pcm)
    {
        var o = new byte[pcm.Length * 2];
        for (int i = 0; i < pcm.Length; i++) { o[2 * i] = (byte)pcm[i]; o[2 * i + 1] = (byte)(pcm[i] >> 8); }
        return o;
    }

    /// <summary>Float samples (-1..1, as Kokoro gives them) to 16-bit.</summary>
    public static short[] FromFloat(ReadOnlySpan<float> audio)
    {
        var o = new short[audio.Length];
        for (int i = 0; i < audio.Length; i++) o[i] = (short)Math.Round(Math.Clamp(audio[i], -1f, 1f) * 32767);
        return o;
    }

    /// <summary>Linear-interpolation resampling (e.g. Kokoro's 24 kHz to a phone line's 8 kHz).</summary>
    // shortcut: no low-pass filter before going down, so some aliasing; fine for speech on a phone
    // line, upgrade to a windowed-sinc resampler if music or wide-band audio must pass.
    public static short[] Resample(ReadOnlySpan<short> pcm, int from, int to)
    {
        if (from <= 0 || to <= 0) throw new ArgumentOutOfRangeException(nameof(from), "sample rates must be > 0");
        if (from == to || pcm.Length == 0) return pcm.ToArray();
        var n = (int)((long)pcm.Length * to / from);
        var o = new short[n];
        double step = (double)from / to;
        for (int i = 0; i < n; i++)
        {
            double x = i * step;
            int a = (int)x;
            int b = Math.Min(a + 1, pcm.Length - 1);
            double f = x - a;
            o[i] = (short)Math.Round(pcm[a] * (1 - f) + pcm[b] * f);
        }
        return o;
    }
}
