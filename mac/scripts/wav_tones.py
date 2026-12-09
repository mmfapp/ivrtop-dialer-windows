"""wav_tones.py - level of given tones in a WAV file (engine tests [19] echo cancellation, [20] call recording).

    python3 -I mac/scripts/wav_tones.py FILE.wav [--last SECONDS] [--skip-last SECONDS] FREQ [FREQ ...]
    python3 -I mac/scripts/wav_tones.py FILE.wav --info
    python3 -I mac/scripts/wav_tones.py FILE.wav --dtmf

--info prints "seconds=S rate=R channels=C complete=1|0": complete=1 when the header's data size matches the file
(the recorder wrote the sizes when it stopped).
--dtmf prints the DTMF digits heard in the file (engine test [21], in-band DTMF), e.g. "159#": 40 ms blocks, a digit
when its row and column tones are both above -35 dBFS and 10 dB above the other rows and columns, for 2 blocks or more.

Prints one line "FREQ LEVEL" per frequency: the tone's level in dBFS (0 = a full-scale sine) over the last SECONDS of
the file (default 3), or of the part before the last --skip-last seconds, measured with the Goertzel algorithm. 16-bit PCM only; channels are averaged.
"""
import math
import struct
import sys
import wave


def tone_levels(path, freqs, last, skip=0.0):
    with wave.open(path, 'rb') as w:
        if w.getsampwidth() != 2:
            raise SystemExit('16-bit PCM only')
        rate, ch, n = w.getframerate(), w.getnchannels(), w.getnframes()
        end = max(0, n - int(rate * skip))
        take = min(end, int(rate * last))
        w.setpos(end - take)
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


def goertzel_db(mono, rate, f):
    k = 2.0 * math.cos(2.0 * math.pi * f / rate)
    s1 = s2 = 0.0
    for x in mono:
        s1, s2 = x + k * s1 - s2, s1
    power = s1 * s1 + s2 * s2 - k * s1 * s2
    amp = 2.0 * math.sqrt(max(power, 0.0)) / len(mono)
    return 20.0 * math.log10(amp) if amp > 1e-10 else -200.0


def dtmf_digits(path):
    rows, cols, keys = [697, 770, 852, 941], [1209, 1336, 1477, 1633], ['123A', '456B', '789C', '*0#D']
    with wave.open(path, 'rb') as w:
        rate, ch = w.getframerate(), w.getnchannels()
        raw = w.readframes(w.getnframes())
    vals = struct.unpack('<%dh' % (len(raw) // 2), raw)
    mono = [sum(vals[i:i + ch]) / ch / 32768.0 for i in range(0, len(vals) - ch + 1, ch)]
    block = int(rate * 0.04)
    seen = []
    for start in range(0, len(mono) - block + 1, block):
        part = mono[start:start + block]
        r = sorted(((goertzel_db(part, rate, f), i) for i, f in enumerate(rows)), reverse=True)
        c = sorted(((goertzel_db(part, rate, f), i) for i, f in enumerate(cols)), reverse=True)
        ok = r[0][0] > -35 and c[0][0] > -35 and r[0][0] - r[1][0] >= 10 and c[0][0] - c[1][0] >= 10
        seen.append(keys[r[0][1]][c[0][1]] if ok else None)
    out, prev, run = [], None, 0
    for d in seen + [None]:
        if d == prev:
            run += 1
            continue
        if prev is not None and run >= 2:
            out.append(prev)
        prev, run = d, 1
    return ''.join(out)


def wav_info(path):
    import os
    with wave.open(path, 'rb') as w:
        rate, ch, n, width = w.getframerate(), w.getnchannels(), w.getnframes(), w.getsampwidth()
    complete = os.path.getsize(path) == 44 + n * ch * width
    return 'seconds=%.2f rate=%d channels=%d complete=%d' % (n / rate if rate else 0.0, rate, ch, int(complete))


def main(argv):
    last = 3.0
    args = argv[1:]
    if len(args) == 2 and args[1] == '--info':
        print(wav_info(args[0]))
        return
    if len(args) == 2 and args[1] == '--dtmf':
        print(dtmf_digits(args[0]))
        return
    if '--last' in args:
        i = args.index('--last')
        last = float(args[i + 1])
        del args[i:i + 2]
    skip = 0.0
    if '--skip-last' in args:
        i = args.index('--skip-last')
        skip = float(args[i + 1])
        del args[i:i + 2]
    if len(args) < 2:
        raise SystemExit(__doc__)
    for f, level in tone_levels(args[0], [float(a) for a in args[1:]], last, skip):
        print('%g %.1f' % (f, level))


if __name__ == '__main__':
    main(sys.argv)
