// Shrinks a PCM WAV for embedding: mono, 16-bit, 44.1 kHz, trailing silence trimmed, short fade-out.
// Usage: wavshrink <in.wav> <out.wav>
using System;
using System.IO;

static class WavShrink
{
    static int Main(string[] a)
    {
        byte[] d = File.ReadAllBytes(a[0]);
        int ch = 0, rate = 0, bits = 0, fmt = 0, dataOff = -1, dataLen = 0;
        int p = 12;
        while (p + 8 <= d.Length)
        {
            string id = System.Text.Encoding.ASCII.GetString(d, p, 4);
            int len = BitConverter.ToInt32(d, p + 4);
            if (id == "fmt ") { fmt = BitConverter.ToInt16(d, p + 8); ch = BitConverter.ToInt16(d, p + 10); rate = BitConverter.ToInt32(d, p + 12); bits = BitConverter.ToInt16(d, p + 22); }
            if (id == "data") { dataOff = p + 8; dataLen = Math.Min(len, d.Length - dataOff); break; }
            p += 8 + len + (len & 1);
        }
        if ((fmt != 1 && fmt != -2) || dataOff < 0 || (bits != 16 && bits != 24 && bits != 32)) { Console.Error.WriteLine("formato no soportado: fmt=" + fmt + " bits=" + bits); return 1; }
        int bps = bits / 8, frames = dataLen / (bps * ch);
        var mono = new double[frames];
        for (int f = 0; f < frames; f++)
        {
            double s = 0;
            for (int c = 0; c < ch; c++)
            {
                int o = dataOff + (f * ch + c) * bps;
                int v = bits == 16 ? BitConverter.ToInt16(d, o) << 16 : bits == 24 ? (d[o] << 8 | d[o + 1] << 16 | d[o + 2] << 24) : BitConverter.ToInt32(d, o);
                s += v / 2147483648.0;
            }
            mono[f] = s / ch;
        }
        const int outRate = 44100;
        int outFrames = (int)((long)frames * outRate / rate);
        var res = new double[outFrames];
        for (int i = 0; i < outFrames; i++)
        {
            double x = (double)i * rate / outRate; int i0 = (int)x; double t = x - i0;
            double s0 = mono[Math.Min(i0, frames - 1)], s1 = mono[Math.Min(i0 + 1, frames - 1)];
            res[i] = s0 + (s1 - s0) * t;
        }
        int end = outFrames;
        while (end > 0 && Math.Abs(res[end - 1]) < 0.0015) end--; // about -56 dBFS
        end = Math.Min(outFrames, end + outRate / 50);
        int fade = Math.Min(end, outRate / 100);
        for (int i = 0; i < fade; i++) res[end - 1 - i] *= (double)i / fade;

        using (var w = new BinaryWriter(File.Create(a[1])))
        {
            w.Write("RIFF".ToCharArray()); w.Write(36 + end * 2); w.Write("WAVE".ToCharArray());
            w.Write("fmt ".ToCharArray()); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(outRate); w.Write(outRate * 2); w.Write((short)2); w.Write((short)16);
            w.Write("data".ToCharArray()); w.Write(end * 2);
            for (int i = 0; i < end; i++) w.Write((short)Math.Max(-32768, Math.Min(32767, Math.Round(res[i] * 32767))));
        }
        Console.WriteLine(Path.GetFileName(a[1]) + ": " + d.Length + " -> " + new FileInfo(a[1]).Length + " bytes, " + (end * 1000 / outRate) + " ms");
        return 0;
    }
}
