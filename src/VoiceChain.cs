using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;

namespace Illogic
{
    // Voice effect settings. Whole numbers so they store simply: levels in dB, frequencies in Hz,
    // times in ms. The defaults are the Natural preset.
    class VoiceParams
    {
        public int LowCutHz = 80, LowCutSlope = 12;                  // slope in dB per octave: 12 or 18
        public int GateDb = -50, GateRatio = 2, GateRangeDb = 8;     // downward expander, 1:GateRatio
        public int DePop = 50;                                       // 0-100
        public int MudHz = 350, MudDb = -2;
        public int CompThresholdDb = -22, CompRatio10 = 20, CompAttackMs = 10, CompReleaseMs = 120;
        public int BassHz = 120, BassDb = 0;
        public int PresenceHz = 3500, PresenceDb = 1;
        public int AirHz = 12000, AirDb = 0;
        public int DeEssHz = 6500, DeEssDb = 3;                      // largest reduction
        public int OutputDb = 0, CeilingDb = -3;

        public const int GateOff = -80;

        static readonly FieldInfo[] fields = typeof(VoiceParams).GetFields(BindingFlags.Public | BindingFlags.Instance);

        static readonly Dictionary<string, int[]> ranges = new Dictionary<string, int[]>
        {
            { "LowCutHz", new[] { 0, 200 } }, { "LowCutSlope", new[] { 12, 18 } },
            { "GateDb", new[] { GateOff, -20 } }, { "GateRatio", new[] { 2, 4 } }, { "GateRangeDb", new[] { 0, 20 } },
            { "DePop", new[] { 0, 100 } },
            { "MudHz", new[] { 150, 600 } }, { "MudDb", new[] { -8, 4 } },
            { "CompThresholdDb", new[] { -40, 0 } }, { "CompRatio10", new[] { 10, 100 } },
            { "CompAttackMs", new[] { 1, 50 } }, { "CompReleaseMs", new[] { 20, 500 } },
            { "BassHz", new[] { 60, 250 } }, { "BassDb", new[] { -6, 9 } },
            { "PresenceHz", new[] { 2000, 6000 } }, { "PresenceDb", new[] { -6, 9 } },
            { "AirHz", new[] { 8000, 16000 } }, { "AirDb", new[] { -6, 9 } },
            { "DeEssHz", new[] { 3000, 10000 } }, { "DeEssDb", new[] { 0, 12 } },
            { "OutputDb", new[] { -12, 12 } }, { "CeilingDb", new[] { -6, 0 } },
        };

        public VoiceParams Clone() { return (VoiceParams)MemberwiseClone(); }

        public bool Same(VoiceParams o)
        {
            foreach (var f in fields) if ((int)f.GetValue(this) != (int)f.GetValue(o)) return false;
            return true;
        }

        public int Get(string name) { return (int)typeof(VoiceParams).GetField(name).GetValue(this); }

        public void Set(string name, int value)
        {
            var f = typeof(VoiceParams).GetField(name);
            if (f == null) return;
            int[] r;
            if (ranges.TryGetValue(name, out r)) value = Math.Max(r[0], Math.Min(r[1], value));
            f.SetValue(this, value);
        }

        public void Set(string name, string value)
        {
            int n;
            if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) Set(name, n);
        }

        public void Write(StringBuilder sb, string prefix)
        {
            foreach (var f in fields) sb.AppendLine(prefix + f.Name + "=" + ((int)f.GetValue(this)).ToString(CultureInfo.InvariantCulture));
        }

        // Presets from published broadcast, podcast and streaming practice (NPR, Sound On Sound,
        // iZotope, Waves, OBS, SoundGirls). Natural suits calls, where the meeting app also levels
        // the voice. Blue never published the numbers behind its own presets.
        public static readonly string[] PresetNames =
        {
            "Natural", "Broadcast", "Warm radio", "Bright podcast",
            "Streaming", "Smooth", "Higher voice", "Late night", "Noisy room",
        };

        public static VoiceParams Preset(string name)
        {
            var p = new VoiceParams();
            switch (name)
            {
                case "Broadcast":
                    p.LowCutHz = 90; p.LowCutSlope = 18; p.GateDb = -45; p.GateRatio = 3; p.GateRangeDb = 12;
                    p.MudHz = 300; p.MudDb = -4;
                    p.CompThresholdDb = -28; p.CompRatio10 = 40; p.CompAttackMs = 5; p.CompReleaseMs = 100;
                    p.BassHz = 120; p.BassDb = 4; p.PresenceHz = 4000; p.PresenceDb = 3; p.AirHz = 10000; p.AirDb = 4;
                    p.DeEssHz = 6500; p.DeEssDb = 6; p.CeilingDb = -1;
                    break;
                case "Warm radio":
                    p.LowCutHz = 70; p.LowCutSlope = 12; p.GateDb = -45; p.GateRatio = 3; p.GateRangeDb = 12;
                    p.MudHz = 350; p.MudDb = -2;
                    p.CompThresholdDb = -30; p.CompRatio10 = 50; p.CompAttackMs = 5; p.CompReleaseMs = 80;
                    p.BassHz = 150; p.BassDb = 6; p.PresenceHz = 3000; p.PresenceDb = -1; p.AirHz = 10000; p.AirDb = -4;
                    p.DeEssHz = 6000; p.DeEssDb = 4; p.CeilingDb = -1;
                    break;
                case "Bright podcast":
                    // A 100 Hz low cut keeps deep voices full; presence stays at +4 to avoid harshness.
                    p.LowCutHz = 100; p.LowCutSlope = 18; p.GateDb = -45; p.GateRatio = 3; p.GateRangeDb = 12;
                    p.MudHz = 250; p.MudDb = -4;
                    p.CompThresholdDb = -26; p.CompRatio10 = 30; p.CompAttackMs = 10; p.CompReleaseMs = 100;
                    p.BassHz = 120; p.BassDb = -2; p.PresenceHz = 4500; p.PresenceDb = 4; p.AirHz = 10000; p.AirDb = 6;
                    p.DeEssHz = 7000; p.DeEssDb = 8; p.CeilingDb = -1;
                    break;
                case "Streaming":
                    // Cuts through game audio: fast, firm compression and a tight gate for keyboard noise
                    // (OBS's expander and compressor guides).
                    p.LowCutHz = 100; p.LowCutSlope = 18; p.DePop = 60; p.GateDb = -40; p.GateRatio = 4; p.GateRangeDb = 18;
                    p.MudHz = 300; p.MudDb = -3;
                    p.CompThresholdDb = -24; p.CompRatio10 = 60; p.CompAttackMs = 3; p.CompReleaseMs = 60;
                    p.BassHz = 120; p.BassDb = -1; p.PresenceHz = 3000; p.PresenceDb = 5; p.AirHz = 12000; p.AirDb = 1;
                    p.DeEssHz = 6000; p.DeEssDb = 6; p.CeilingDb = -1;
                    break;
                case "Smooth":
                    // For harsh or sibilant voices: a dip in the 3-5 kHz harsh zone (Waves, iZotope) and a
                    // deep de-esser starting low (Apple's sibilance ranges).
                    p.LowCutHz = 80; p.LowCutSlope = 12; p.DePop = 40; p.GateDb = -50; p.GateRatio = 2; p.GateRangeDb = 8;
                    p.MudHz = 300; p.MudDb = -1;
                    p.CompThresholdDb = -24; p.CompRatio10 = 30; p.CompAttackMs = 5; p.CompReleaseMs = 120;
                    p.BassHz = 150; p.BassDb = 2; p.PresenceHz = 3500; p.PresenceDb = -3; p.AirHz = 10000; p.AirDb = -2;
                    p.DeEssHz = 5000; p.DeEssDb = 10; p.CeilingDb = -1;
                    break;
                case "Higher voice":
                    // Keeps the body of a higher voice (fundamental about 160-300 Hz, SoundGirls): warmth
                    // at 200 Hz, air rather than upper-mid presence, and de-essing higher up.
                    p.LowCutHz = 100; p.LowCutSlope = 12; p.DePop = 40; p.GateDb = -50; p.GateRatio = 2; p.GateRangeDb = 10;
                    p.MudHz = 450; p.MudDb = -2;
                    p.CompThresholdDb = -24; p.CompRatio10 = 30; p.CompAttackMs = 8; p.CompReleaseMs = 120;
                    p.BassHz = 200; p.BassDb = 2; p.PresenceHz = 4000; p.PresenceDb = -1; p.AirHz = 12000; p.AirDb = 3;
                    p.DeEssHz = 7500; p.DeEssDb = 6; p.CeilingDb = -1;
                    break;
                case "Late night":
                    // Late-night FM: deep lows with some sparkle on top (the Yeti 2's "Smile" EQ) and heavy,
                    // slow levelling. The strong de-popper offsets the bass boost.
                    p.LowCutHz = 60; p.LowCutSlope = 12; p.DePop = 70; p.GateDb = -50; p.GateRatio = 2; p.GateRangeDb = 10;
                    p.MudHz = 400; p.MudDb = -3;
                    p.CompThresholdDb = -34; p.CompRatio10 = 60; p.CompAttackMs = 10; p.CompReleaseMs = 250;
                    p.BassHz = 100; p.BassDb = 8; p.PresenceHz = 3000; p.PresenceDb = 1; p.AirHz = 12000; p.AirDb = 3;
                    p.DeEssHz = 6000; p.DeEssDb = 6; p.CeilingDb = -1;
                    break;
                case "Noisy room":
                    // Fans, PC noise and traffic: a steep low cut, a deep gate between words, and light
                    // compression, since every dB of compression raises the noise too (Sound On Sound).
                    p.LowCutHz = 140; p.LowCutSlope = 18; p.DePop = 50; p.GateDb = -38; p.GateRatio = 4; p.GateRangeDb = 20;
                    p.MudHz = 300; p.MudDb = -3;
                    p.CompThresholdDb = -20; p.CompRatio10 = 20; p.CompAttackMs = 10; p.CompReleaseMs = 100;
                    p.BassHz = 120; p.BassDb = 0; p.PresenceHz = 3000; p.PresenceDb = 3; p.AirHz = 10000; p.AirDb = -3;
                    p.DeEssHz = 6500; p.DeEssDb = 4; p.OutputDb = 2; p.CeilingDb = -1;
                    break;
            }
            return p;
        }

        // The preset these settings match, or null when they have been changed.
        public string PresetName()
        {
            foreach (string n in PresetNames) if (Same(Preset(n))) return n;
            return null;
        }
    }

    // Transposed direct form II biquad (RBJ Audio EQ Cookbook), in double precision so that low
    // frequencies stay accurate at 48 kHz.
    sealed class Biquad
    {
        double b0 = 1, b1, b2, a1, a2, z1, z2;
        public bool Active;

        public double Run(double x)
        {
            double y = b0 * x + z1;
            z1 = b1 * x - a1 * y + z2;
            z2 = b2 * x - a2 * y;
            return y;
        }

        // Clears values too small to matter, which would otherwise decay into slow denormals.
        public void Flush() { if (Math.Abs(z1) < 1e-25) z1 = 0; if (Math.Abs(z2) < 1e-25) z2 = 0; }

        public void Off() { Active = false; z1 = z2 = 0; }

        void Set(double B0, double B1, double B2, double A0, double A1, double A2)
        {
            b0 = B0 / A0; b1 = B1 / A0; b2 = B2 / A0; a1 = A1 / A0; a2 = A2 / A0;
            Active = true;
        }

        static double W(double f) { return 2 * Math.PI * Math.Min(f, Audio.Rate * 0.45) / Audio.Rate; }

        public void HighPass(double f, double q)
        {
            double w = W(f), c = Math.Cos(w), al = Math.Sin(w) / (2 * q);
            Set((1 + c) / 2, -(1 + c), (1 + c) / 2, 1 + al, -2 * c, 1 - al);
        }

        public void LowPass(double f, double q)
        {
            double w = W(f), c = Math.Cos(w), al = Math.Sin(w) / (2 * q);
            Set((1 - c) / 2, 1 - c, (1 - c) / 2, 1 + al, -2 * c, 1 - al);
        }

        // Band-pass with 0 dB gain at the centre.
        public void BandPass(double f, double q)
        {
            double w = W(f), c = Math.Cos(w), al = Math.Sin(w) / (2 * q);
            Set(al, 0, -al, 1 + al, -2 * c, 1 - al);
        }

        public void Peak(double f, double q, double db)
        {
            if (db == 0) { Off(); return; }
            double w = W(f), c = Math.Cos(w), al = Math.Sin(w) / (2 * q), A = Math.Pow(10, db / 40);
            Set(1 + al * A, -2 * c, 1 - al * A, 1 + al / A, -2 * c, 1 - al / A);
        }

        public void HighShelf(double f, double db)
        {
            if (db == 0) { Off(); return; }
            double w = W(f), c = Math.Cos(w), A = Math.Pow(10, db / 40), s2 = 2 * Math.Sqrt(A) * Math.Sin(w) / Math.Sqrt(2);
            Set(A * ((A + 1) + (A - 1) * c + s2), -2 * A * ((A - 1) + (A + 1) * c), A * ((A + 1) + (A - 1) * c - s2),
                (A + 1) - (A - 1) * c + s2, 2 * ((A - 1) - (A + 1) * c), (A + 1) - (A - 1) * c - s2);
        }
    }

    // Linkwitz-Riley 4th-order crossover. The two bands are in phase and add up to the input (with
    // only a phase shift), so turning one band down is a clean, frequency-selective cut.
    sealed class Crossover
    {
        readonly Biquad lp1 = new Biquad(), lp2 = new Biquad(), hp1 = new Biquad(), hp2 = new Biquad();

        public void Set(double f)
        {
            double q = Math.Sqrt(0.5);
            lp1.LowPass(f, q); lp2.LowPass(f, q); hp1.HighPass(f, q); hp2.HighPass(f, q);
        }

        public void Split(double x, out double low, out double high)
        {
            low = lp2.Run(lp1.Run(x));
            high = hp2.Run(hp1.Run(x));
        }

        public void Flush() { lp1.Flush(); lp2.Flush(); hp1.Flush(); hp2.Flush(); }
    }

    // The voice effects, in broadcast order: low cut, de-popper, noise gate, mud cut, compressor,
    // tone (bass, presence, air), de-esser, output level and a look-ahead limiter. The de-esser
    // comes after the tone controls so that it also tames sibilance the presence and air boosts add.
    // Mono, 48 kHz. Not thread-safe: each audio thread has its own chain.
    sealed class VoiceChain
    {
        const double Fs = Audio.Rate;
        const double DbToLn = 0.11512925464970229;     // ln(10) / 20
        const int Look = 72;                            // limiter look-ahead: 1.5 ms
        const double RefPeakDb = -12;                   // the input peak level makeup gain is set for

        readonly Biquad hp = new Biquad(), mud = new Biquad(), bass = new Biquad(), presence = new Biquad(), air = new Biquad(),
            sibBand = new Biquad(), popLowDet = new Biquad(), popRestDet = new Biquad();
        readonly Crossover popSplit = new Crossover(), sibSplit = new Crossover();
        bool hpOn, hp1On;
        double hp1Coef, hp1X, hp1Y;                     // first-order section that makes the low cut 18 dB/oct

        bool popOn;
        double popRatio, popLowEnv, popRestEnv, popGain = 1;

        bool gateOn;
        double gateT, gateRatio, gateRange, gateEnv, gateGainDb;
        int gateHold;

        bool compOn;
        double cT, cR, cAtt, cRel, cY1, cYl, makeupDb;
        const double Knee = 6;

        bool deEssOn;
        double deEssMax, sibEnv, fullEnv, deEssGr;
        const double DeEssThreshold = 0.3;              // sibilant band's share of the level where reduction starts

        double outGain = 1, ceiling = 1, limGain = 1, limPeak;
        int limAge;
        readonly double[] la = new double[Look + 1];
        int laPos;

        // Fixed time constants.
        static readonly double env1 = Coef(0.5), env30 = Coef(30), gainRel40 = Coef(40), popRel = Coef(60),
            gateEnvAtt = Coef(1), gateEnvRel = Coef(60), gateOpen = Coef(2), gateClose = Coef(200),
            limAtt = Math.Exp(-5.0 / Look), limRel = Coef(80);
        static readonly int gateHoldSamples = (int)(0.05 * Fs);

        // Largest compressor and de-esser reductions, in dB, since the last TakeReduction call.
        float compPeakGr, deEssPeakGr;

        public VoiceChain(VoiceParams p) { Configure(p); }

        static double Coef(double ms) { return Math.Exp(-1.0 / (ms * 0.001 * Fs)); }

        public void Configure(VoiceParams p)
        {
            hpOn = p.LowCutHz > 0;
            if (hpOn)
            {
                hp1On = p.LowCutSlope >= 18;
                // A third-order Butterworth high-pass is a first-order section plus a second-order one with Q = 1.
                hp.HighPass(p.LowCutHz, hp1On ? 1.0 : Math.Sqrt(0.5));
                hp1Coef = Math.Exp(-2 * Math.PI * p.LowCutHz / Fs);
            }
            else hp.Off();

            popOn = p.DePop > 0;
            popRatio = Math.Pow(4, 1 - p.DePop / 100.0);     // allowed low-to-rest ratio: 4 (gentle) to 1 (strong)
            popLowDet.LowPass(100, Math.Sqrt(0.5));
            popRestDet.HighPass(200, Math.Sqrt(0.5));
            popSplit.Set(150);

            gateOn = p.GateDb > VoiceParams.GateOff && p.GateRangeDb > 0;
            gateT = p.GateDb; gateRatio = p.GateRatio; gateRange = p.GateRangeDb;
            if (!gateOn) gateGainDb = 0;

            mud.Peak(p.MudHz, 1.4, p.MudDb);

            compOn = p.CompRatio10 > 10 && p.CompThresholdDb < 0;
            cT = p.CompThresholdDb; cR = p.CompRatio10 / 10.0;
            cAtt = Coef(p.CompAttackMs); cRel = Coef(p.CompReleaseMs);
            makeupDb = compOn ? RefPeakDb - Curve(RefPeakDb) : 0;   // auto makeup: peaks at the reference level keep their level
            if (!compOn) cY1 = cYl = 0;

            // A broad bell rather than a shelf: a shelf would put most of its boost below the low cut.
            bass.Peak(p.BassHz, 0.8, p.BassDb);
            presence.Peak(p.PresenceHz, 1.0, p.PresenceDb);
            air.HighShelf(p.AirHz, p.AirDb);

            deEssOn = p.DeEssDb > 0;
            deEssMax = p.DeEssDb;
            sibBand.BandPass(p.DeEssHz, 1.5);
            sibSplit.Set(p.DeEssHz * 0.7);
            if (!deEssOn) deEssGr = 0;

            outGain = Math.Exp(p.OutputDb * DbToLn);
            ceiling = Math.Exp(p.CeilingDb * DbToLn);
        }

        // The compressor's static curve: output level for an input level, with a soft knee.
        double Curve(double xg)
        {
            double over = xg - cT;
            if (2 * over < -Knee) return xg;
            if (2 * Math.Abs(over) <= Knee) { double k = over + Knee / 2; return xg + (1 / cR - 1) * k * k / (2 * Knee); }
            return cT + over / cR;
        }

        static double Follow(double env, double x, double att, double rel)
        {
            return x > env ? x + (env - x) * att : x + (env - x) * rel;
        }

        public void TakeReduction(out float compDb, out float deEssDb)
        {
            compDb = compPeakGr; deEssDb = deEssPeakGr;
            compPeakGr = deEssPeakGr = 0;
        }

        public void Process(float[] buf, int offset, int count)
        {
            for (int i = offset; i < offset + count; i++)
            {
                double x = buf[i];
                if (!(Math.Abs(x) <= 1e6)) x = 0;   // a NaN or infinity from a driver would stay in the filters for good

                if (hpOn)
                {
                    if (hp1On) { hp1Y = hp1Coef * (hp1Y + x - hp1X); hp1X = x; x = hp1Y; }
                    x = hp.Run(x);
                }

                // De-popper: when the band below 120 Hz suddenly outweighs the rest (a "p" or "b"
                // burst), turn that band down for a moment. Ordinary speech is left alone.
                if (popOn)
                {
                    popLowEnv = Follow(popLowEnv, Math.Abs(popLowDet.Run(x)), env1, popRel);
                    popRestEnv = Follow(popRestEnv, Math.Abs(popRestDet.Run(x)), env1, popRel);
                    double target = 1, low, rest;
                    if (popLowEnv > 0.03 && popLowEnv > popRatio * popRestEnv) target = popRatio * popRestEnv / popLowEnv;
                    popGain = target < popGain ? target + (popGain - target) * env1 : target + (popGain - target) * popRel;
                    popSplit.Split(x, out low, out rest);
                    x = rest + popGain * low;
                }

                // Noise gate (downward expander): below the threshold, quiet sounds get quieter, by
                // at most the range. Opens fast, holds briefly, closes slowly.
                if (gateOn)
                {
                    gateEnv = Follow(gateEnv, Math.Abs(x), gateEnvAtt, gateEnvRel);
                    double lvl = 20 * Math.Log10(gateEnv + 1e-9), target = 0;
                    if (lvl >= gateT) gateHold = gateHoldSamples;
                    else if (gateHold > 0) gateHold--;
                    else target = Math.Max(-gateRange, (lvl - gateT) * (gateRatio - 1));
                    gateGainDb = target > gateGainDb ? target + (gateGainDb - target) * gateOpen : target + (gateGainDb - target) * gateClose;
                    if (gateGainDb < -0.01) x *= Math.Exp(gateGainDb * DbToLn);
                }

                if (mud.Active) x = mud.Run(x);

                // Compressor: feed-forward, soft knee, smooth decoupled peak detector (Giannoulis,
                // Massberg and Reiss, 2012), with automatic makeup gain.
                if (compOn)
                {
                    double xg = 20 * Math.Log10(Math.Abs(x) + 1e-9);
                    double xl = xg - Curve(xg);
                    cY1 = Math.Max(xl, cRel * cY1 + (1 - cRel) * xl);
                    cYl = cAtt * cYl + (1 - cAtt) * cY1;
                    if (cYl > compPeakGr) compPeakGr = (float)cYl;
                    x *= Math.Exp((makeupDb - cYl) * DbToLn);
                }

                if (bass.Active) x = bass.Run(x);
                if (presence.Active) x = presence.Run(x);
                if (air.Active) x = air.Run(x);

                // De-esser: when the sibilance band carries a large share of the level, turn down
                // everything above it, by at most the set amount.
                if (deEssOn)
                {
                    double s = sibBand.Run(x), target = 0, low, high;
                    sibEnv = Follow(sibEnv, Math.Abs(s), env1, env30);
                    fullEnv = Follow(fullEnv, Math.Abs(x), env1, env30);
                    if (sibEnv > 0.003)
                    {
                        double share = sibEnv / (fullEnv + 1e-9);
                        if (share > DeEssThreshold) target = Math.Min(deEssMax, 30 * Math.Log10(share / DeEssThreshold));
                    }
                    deEssGr = target > deEssGr ? target + (deEssGr - target) * env1 : target + (deEssGr - target) * gainRel40;
                    if (deEssGr > deEssPeakGr) deEssPeakGr = (float)deEssGr;
                    sibSplit.Split(x, out low, out high);
                    x = low + (deEssGr > 0.01 ? Math.Exp(-deEssGr * DbToLn) : 1) * high;
                }

                x *= outGain;

                // Look-ahead limiter: the output is delayed by 1.5 ms, so the gain can come down
                // before a peak arrives instead of clipping it.
                double ax = Math.Abs(x);
                double delayed = la[laPos];
                la[laPos] = x;
                if (ax >= limPeak) { limPeak = ax; limAge = 0; }
                else if (++limAge > Look)
                {
                    // The loudest sample has left the window: find the loudest one still in it.
                    limPeak = 0; limAge = 0;
                    for (int k = 0; k <= Look; k++)
                    {
                        double a = Math.Abs(la[(laPos - k + Look + 1) % (Look + 1)]);
                        if (a > limPeak) { limPeak = a; limAge = k; }
                    }
                }
                laPos = (laPos + 1) % (Look + 1);
                double want = limPeak > ceiling ? ceiling / limPeak : 1;
                limGain = want < limGain ? want + (limGain - want) * limAtt : want + (limGain - want) * limRel;
                double y = delayed * limGain;
                if (y > ceiling) y = ceiling; else if (y < -ceiling) y = -ceiling;
                buf[i] = (float)y;
            }

            hp.Flush(); mud.Flush(); bass.Flush(); presence.Flush(); air.Flush(); sibBand.Flush();
            popLowDet.Flush(); popRestDet.Flush(); popSplit.Flush(); sibSplit.Flush();
            // The level followers decay toward zero in silence (a muted mic sends zeros) and would
            // end up as denormals, which are slow on some processors.
            hp1Y = Tiny(hp1Y); popLowEnv = Tiny(popLowEnv); popRestEnv = Tiny(popRestEnv); gateEnv = Tiny(gateEnv);
            cY1 = Tiny(cY1); cYl = Tiny(cYl); sibEnv = Tiny(sibEnv); fullEnv = Tiny(fullEnv); deEssGr = Tiny(deEssGr);
        }

        static double Tiny(double v) { return Math.Abs(v) < 1e-25 ? 0 : v; }
    }
}
