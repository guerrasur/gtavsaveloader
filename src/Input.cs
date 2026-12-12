using System;
using System.IO;
using System.Media;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Saveloader
{
    enum PadKey { None, Up, Down, Left, Right, Accept, Back, PrevTab, NextTab }

    // XInput through the DLL that ships with Windows; no external dependencies.
    class Gamepad
    {
        [StructLayout(LayoutKind.Sequential)]
        struct XState { public uint Packet; public ushort Buttons; public byte LT, RT; public short LX, LY, RX, RY; }

        [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")] static extern int Get14(int i, out XState s);
        [DllImport("xinput9_1_0.dll", EntryPoint = "XInputGetState")] static extern int Get910(int i, out XState s);

        int api = 0; // 0 = 1_4, 1 = 9_1_0, 2 = none
        PadKey held = PadKey.None;
        DateTime heldSince, lastRepeat;

        bool Read(out XState st)
        {
            st = new XState();
            for (int i = 0; i < 4; i++)
            {
                try
                {
                    int r = api == 0 ? Get14(i, out st) : api == 1 ? Get910(i, out st) : 1;
                    if (r == 0) return true;
                }
                catch (DllNotFoundException) { api++; i--; if (api > 1) { api = 2; return false; } }
                catch (EntryPointNotFoundException) { api++; i--; if (api > 1) { api = 2; return false; } }
            }
            return false;
        }

        static PadKey Map(XState s)
        {
            const int T = 16000;
            ushort b = s.Buttons;
            if ((b & 0x1000) != 0) return PadKey.Accept;
            if ((b & 0x2000) != 0) return PadKey.Back;
            if ((b & 0x0100) != 0) return PadKey.PrevTab;
            if ((b & 0x0200) != 0) return PadKey.NextTab;
            if ((b & 0x0001) != 0 || s.LY > T) return PadKey.Up;
            if ((b & 0x0002) != 0 || s.LY < -T) return PadKey.Down;
            if ((b & 0x0004) != 0 || s.LX < -T) return PadKey.Left;
            if ((b & 0x0008) != 0 || s.LX > T) return PadKey.Right;
            return PadKey.None;
        }

        // Called every ~16 ms; returns a key on press and on auto-repeat for directions.
        public PadKey Poll()
        {
            if (api == 2) return PadKey.None;
            XState st;
            if (!Read(out st))
            {
                held = PadKey.None;
                return PadKey.None;
            }
            PadKey k = Map(st);
            DateTime now = DateTime.Now;
            if (k != held)
            {
                held = k; heldSince = now; lastRepeat = now;
                return k;
            }
            bool dir = k == PadKey.Up || k == PadKey.Down || k == PadKey.Left || k == PadKey.Right;
            if (dir && (now - heldSince).TotalMilliseconds > 380 && (now - lastRepeat).TotalMilliseconds > 110)
            {
                lastRepeat = now;
                return k;
            }
            return PadKey.None;
        }
    }

    class Sfx
    {
        SoundPlayer move, select;

        public Sfx()
        {
            move = Load("move_sound.wav");
            select = Load("select_sound.wav");
        }

        static SoundPlayer Load(string res)
        {
            try
            {
                Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(res);
                if (s == null) return null;
                var p = new SoundPlayer(s);
                p.Load();
                return p;
            }
            catch { return null; }
        }

        public static bool Enabled = true;
        static void Play(SoundPlayer p) { if (p == null || !Enabled) return; try { p.Play(); } catch { } }
        public void Move() { Play(move); }
        public void Select() { Play(select); }
    }
}
