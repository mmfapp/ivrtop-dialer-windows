"""wav_tones.py - level of given tones in a WAV file (engine test [19], echo cancellation).

    python3 -I mac/scripts/wav_tones.py FILE.wav [--last SECONDS] FREQ [FREQ ...]

Prints one line "FREQ LEVEL" per frequency: the tone's level in dBFS (0 = a full-scale sine) over the last SECONDS of
the file (default 3), measured with the Goertzel algorithm. 16-bit PCM only; channels are averaged.
"""
import math
import struct
import sys
import wave


def tone_levels(path, freqs, last):
    with wave.open(path, 'rb') as w:
        if w.getsampwidth() != 2:
            raise SystemExit('16-bit PCM only')
        rate, ch, n = w.getframerate(), w.getnchannels(), w.getnframes()
        take = min(n, int(rate * last))
        w.setpos(n - take)
        raw = w.readframes(take)
    vals = struct.unpack('<%dh' % (len(raw) // 2), raw)
    mono = [sum(vals[i:i + ch]) / ch / 32768.0 for i in range(0, len(vals) - ch + 1, ch)]
    out = []
    for f in freqs:
        if not mono:
            out.append((f, -200.0))
            continue
        k = 2.0 * math.cos(2.0 * math.pi * f / rate)
        s1 = s2 = 0.0
        for x in mono:
            s1, s2 = x + k * s1 - s2, s1
        power = s1 * s1 + s2 * s2 - k * s1 * s2
        amp = 2.0 * math.sqrt(max(power, 0.0)) / len(mono)   # amplitude of the sine, 1.0 = full scale
        out.append((f, 20.0 * math.log10(amp) if amp > 1e-10 else -200.0))
    return out


def main(argv):
    last = 3.0
    args = argv[1:]
    if '--last' in args:
        i = args.index('--last')
        last = float(args[i + 1])
        del args[i:i + 2]
    if len(args) < 2:
        raise SystemExit(__doc__)
    for f, level in tone_levels(args[0], [float(a) for a in args[1:]], last):
        print('%g %.1f' % (f, level))


if __name__ == '__main__':
    main(sys.argv)
