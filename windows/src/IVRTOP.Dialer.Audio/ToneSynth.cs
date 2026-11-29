using System.Text;

namespace IVRTOP.Dialer.Audio;

/// <summary>
/// Generates the app's own ringtones and keypad tones as 16-bit PCM WAV - no third-party sound
/// assets (and therefore no sound licensing). Tones use short attack/release envelopes to avoid clicks.
/// </summary>
public static class ToneSynth
{
    public const int SampleRate = 44100;

    public static readonly IReadOnlyDictionary<string, string> Ringtones = new Dictionary<string, string>
    {
        ["default"] = "IVRTOP Classic",
        ["soft"] = "Soft Chime",
        ["pulse"] = "Business Pulse",
        ["call-waiting"] = "Call waiting",
    };

    private static readonly Dictionary<char, (double Low, double High)> Dtmf = new()
    {
        ['1'] = (697, 1209), ['2'] = (697, 1336), ['3'] = (697, 1477),
        ['4'] = (770, 1209), ['5'] = (770, 1336), ['6'] = (770, 1477),
        ['7'] = (852, 1209), ['8'] = (852, 1336), ['9'] = (852, 1477),
        ['*'] = (941, 1209), ['0'] = (941, 1336), ['#'] = (941, 1477),
    };

    public static byte[] KeypadTone(char key, int ms = 110)
    {
        if (!Dtmf.TryGetValue(key, out var f)) return [];
        var n = SampleRate * ms / 1000;
        var s = new short[n];
        for (var i = 0; i < n; i++)
        {
            var t = (double)i / SampleRate;
            var v = 0.18 * (Math.Sin(2 * Math.PI * f.Low * t) + Math.Sin(2 * Math.PI * f.High * t));
            s[i] = (short)(v * Envelope(i, n, 4) * short.MaxValue);
        }
        return Wav(s);
    }

    /// <summary>One loop period of a ringtone (the player loops it).</summary>
    public static byte[] Ringtone(string id) => id switch
    {
        "soft" => Sequence([(659.25, 988.0, 260), (0, 0, 80), (783.99, 1174.66, 420), (0, 0, 2200)], 0.22),
        "pulse" => Sequence([(440, 480, 400), (0, 0, 200), (440, 480, 400), (0, 0, 2000)], 0.25),
        "call-waiting" => Sequence([(440, 0, 200), (0, 0, 150), (440, 0, 200), (0, 0, 5000)], 0.15),
        _ => Sequence([(523.25, 659.25, 180), (0, 0, 60), (659.25, 783.99, 180), (0, 0, 60), (783.99, 1046.5, 320), (0, 0, 2000)], 0.24),
    };

    private static byte[] Sequence((double F1, double F2, int Ms)[] parts, double amp)
    {
        var samples = new List<short>();
        foreach (var (f1, f2, ms) in parts)
        {
            var n = SampleRate * ms / 1000;
            for (var i = 0; i < n; i++)
            {
                if (f1 == 0) { samples.Add(0); continue; }
                var t = (double)i / SampleRate;
                var v = Math.Sin(2 * Math.PI * f1 * t) + (f2 > 0 ? 0.6 * Math.Sin(2 * Math.PI * f2 * t) : 0);
                v += 0.15 * Math.Sin(2 * Math.PI * f1 * 2 * t); // a little warmth
                samples.Add((short)(amp * v / 1.75 * Envelope(i, n, 12) * short.MaxValue));
            }
        }
        return Wav(samples.ToArray());
    }

    private static double Envelope(int i, int n, int rampMs)
    {
        var ramp = SampleRate * rampMs / 1000;
        if (i < ramp) return (double)i / ramp;
        if (i > n - ramp) return Math.Max(0, (double)(n - i) / ramp);
        return 1;
    }

    private static byte[] Wav(short[] samples)
    {
        using var ms = new MemoryStream(44 + samples.Length * 2);
        using var w = new BinaryWriter(ms, Encoding.ASCII);
        w.Write("RIFF"u8); w.Write(36 + samples.Length * 2); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(SampleRate); w.Write(SampleRate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(samples.Length * 2);
        foreach (var s in samples) w.Write(s);
        return ms.ToArray();
    }
}
