using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Illogic
{
    // Live voice effects: records the microphone, runs the voice chain and plays the result into the
    // output device, normally VB-CABLE's "CABLE Input". Apps then choose "CABLE Output" as their
    // microphone. With no output device it only measures, which drives the level meters.
    // Two audio threads do the work; the UI talks to it through SetParams and TakeMeters.
    sealed class VoiceEngine
    {
        readonly string micId, outId;
        readonly VoiceChain chain;
        readonly AudioRing ring = new AudioRing();
        VoiceParams pending;
        volatile bool stop;
        int failed;
        Thread micThread, outThread;
        float inPeak, outPeak;     // largest sample since the last TakeMeters call
        float levelPeak;           // largest input sample since the last TakeLevel call
        float viewPeak;            // largest input sample since the last TakeViewPeak call (the tray's big meter)
        volatile bool clipped;     // an input sample reached full scale since the last TakeLevel call
        volatile bool removeNoise, noiseChanged = true;

        // Raised once if a device fails or disappears, on an audio thread.
        public event Action<string> Failed;

        public VoiceEngine(string micId, string outId, VoiceParams p, bool removeNoise)
        {
            this.micId = micId; this.outId = outId;
            chain = new VoiceChain(p);
            this.removeNoise = removeNoise;
        }

        public bool Sending { get { return outId != null; } }

        public void SetParams(VoiceParams p) { Interlocked.Exchange(ref pending, p.Clone()); }

        // Windows' AI noise removal on the microphone, before the voice chain. Other apps that
        // record from the same microphone don't change.
        public void SetNoiseRemoval(bool on) { removeNoise = on; noiseChanged = true; }

        public void Start()
        {
            micThread = new Thread(MicLoop) { IsBackground = true, Name = "Voice microphone" };
            micThread.Start();
            if (outId != null)
            {
                outThread = new Thread(OutLoop) { IsBackground = true, Name = "Voice output" };
                outThread.Start();
            }
        }

        public void Stop()
        {
            stop = true;
            foreach (var t in new[] { micThread, outThread })
                if (t != null && t != Thread.CurrentThread) t.Join(1000);
        }

        // Peak levels in dBFS and the largest reductions in dB since the last call.
        public void TakeMeters(out float inDb, out float outDb, out float compDb, out float deEssDb)
        {
            inDb = ToDb(inPeak); outDb = ToDb(outPeak);
            inPeak = outPeak = 0;
            chain.TakeReduction(out compDb, out deEssDb);
        }

        // The microphone's peak in dBFS, and whether it clipped, since the last call. The automatic
        // level reads these, apart from the meters.
        public void TakeLevel(out float peakDb, out bool clip)
        {
            peakDb = ToDb(levelPeak); levelPeak = 0;
            clip = clipped; clipped = false;
        }

        // The input's loudest moment since the last call, in dBFS, for the larger meter the tray opens.
        public float TakeViewPeak() { float p = viewPeak; viewPeak = 0; return ToDb(p); }

        public static float ToDb(float peak) { return peak <= 1e-5f ? -100 : (float)(20 * Math.Log10(peak)); }

        public static float Peak(float[] buf, int offset, int n)
        {
            float pk = 0;
            for (int i = offset; i < offset + n; i++) { float a = Math.Abs(buf[i]); if (a > pk) pk = a; }
            return pk;
        }

        void MicLoop()
        {
            IntPtr boost = Audio.BoostThread();
            AudioStream mic = null;
            try
            {
                mic = new AudioStream(micId, true, 1, 20);
                var buf = new float[Audio.Rate];
                mic.Start();
                while (!stop)
                {
                    mic.Wait(200);      // after a timeout, Read still checks that the device is there
                    if (noiseChanged)
                    {
                        noiseChanged = false;
                        bool on = removeNoise, ok = mic.RemoveNoise(on);
                        if (on) Log.Write(ok ? "Noise removal on" : "Noise removal isn't available for this microphone");
                    }
                    int n;
                    while (!stop && (n = mic.Read(buf, 0)) > 0)
                    {
                        var p = Interlocked.Exchange(ref pending, null);
                        if (p != null) chain.Configure(p);
                        float pk = Peak(buf, 0, n);
                        if (pk > inPeak) inPeak = pk;
                        if (pk > levelPeak) levelPeak = pk;
                        if (pk > viewPeak) viewPeak = pk;
                        if (pk >= 0.999f) clipped = true;
                        chain.Process(buf, 0, n);
                        pk = Peak(buf, 0, n);
                        if (pk > outPeak) outPeak = pk;
                        if (outId != null) ring.Write(buf, n);
                    }
                }
            }
            catch (Exception ex) { Fail(ex); }
            finally
            {
                if (mic != null) mic.Dispose();
                Audio.UnboostThread(boost);
            }
        }

        void OutLoop()
        {
            IntPtr boost = Audio.BoostThread();
            AudioStream spk = null;
            try
            {
                spk = new AudioStream(outId, false, 2, 20);
                var mono = new float[Audio.Rate];
                var stereo = new float[2 * Audio.Rate];
                spk.Write(stereo, spk.Space);       // start from silence
                spk.Start();
                while (!stop)
                {
                    spk.Wait(200);
                    int space = Math.Min(spk.Space, mono.Length);
                    if (space <= 0) continue;
                    ring.Read(mono, space);
                    for (int i = 0; i < space; i++) stereo[2 * i] = stereo[2 * i + 1] = mono[i];
                    spk.Write(stereo, space);
                }
            }
            catch (Exception ex) { Fail(ex); }
            finally
            {
                if (spk != null) spk.Dispose();
                Audio.UnboostThread(boost);
            }
        }

        void Fail(Exception ex)
        {
            stop = true;
            if (Interlocked.Exchange(ref failed, 1) != 0) return;
            Log.Write("Voice effects stopped: " + ex.Message);
            var h = Failed;
            if (h != null) h(Describe(ex));
        }

        public static string Describe(Exception ex)
        {
            var c = ex as COMException;
            if (c != null)
            {
                switch ((uint)c.ErrorCode)
                {
                    case 0x88890004: return "A sound device was disconnected.";
                    case 0x8889000A: return "Another app is using the device exclusively.";
                    case 0x80070490: return "The sound device wasn't found.";
                }
            }
            return ex.Message;
        }
    }

    // Carries samples from the microphone's clock to the output device's clock. The two clocks
    // drift apart slowly, so the reader resamples by up to 0.3% to keep about 20 ms buffered: the
    // delay stays short and the output never runs dry. One writer thread, one reader thread.
    sealed class AudioRing
    {
        readonly float[] buf = new float[1 << 16];
        const int Mask = (1 << 16) - 1;
        const int Target = Audio.Rate / 50;        // 20 ms
        long head, tail;                           // samples written; oldest sample still needed
        double pos, fillAvg;                       // reader only
        bool priming = true;

        public void Write(float[] src, int n)
        {
            long h = Volatile.Read(ref head), t = Volatile.Read(ref tail);
            if (h + n - t > buf.Length - 8) return;      // the reader has stalled: drop rather than overwrite
            for (int i = 0; i < n; i++) buf[(h + i) & Mask] = src[i];
            Volatile.Write(ref head, h + n);
        }

        public void Read(float[] dst, int n)
        {
            long h = Volatile.Read(ref head);
            double fill = h - pos;
            if (priming)
            {
                if (fill < Target + n) { Array.Clear(dst, 0, n); return; }
                priming = false;
                pos = h - Target - n; fill = Target + n; fillAvg = fill;
            }
            if (fill > 6 * Target + n) { pos = h - Target - n; fill = Target + n; }   // far behind: skip ahead
            fillAvg += (fill - fillAvg) * 0.02;
            double ratio = 1 + Math.Max(-0.003, Math.Min(0.003, 0.006 * (fillAvg - Target - n) / Target));
            for (int i = 0; i < n; i++)
            {
                long k = (long)pos;
                if (k + 2 >= h)
                {
                    // Ran dry: fill with silence and wait until there's enough buffered again.
                    Array.Clear(dst, i, n - i);
                    priming = true;
                    break;
                }
                double t = pos - k;
                float xm1 = buf[(k - 1) & Mask], x0 = buf[k & Mask], x1 = buf[(k + 1) & Mask], x2 = buf[(k + 2) & Mask];
                // 4-point cubic Hermite interpolation.
                double c1 = 0.5 * (x1 - xm1), c2 = xm1 - 2.5 * x0 + 2 * x1 - 0.5 * x2, c3 = 0.5 * (x2 - xm1) + 1.5 * (x0 - x1);
                dst[i] = (float)(((c3 * t + c2) * t + c1) * t + x0);
                pos += ratio;
            }
            Volatile.Write(ref tail, (long)pos - 2);
        }
    }

    // "Test my voice": records a few seconds into memory (never to disk). When the microphone offers
    // Windows' AI noise removal, a second stream records the same moment with it on, so playback
    // can switch noise removal on and off without recording again.
    sealed class ClipRecorder
    {
        volatile bool cancel;
        float peak;

        public float TakePeak() { float p = peak; peak = 0; return p; }
        public void Cancel() { cancel = true; }

        // done(clip, clean, error) runs on the recording thread. clean is the copy with noise
        // removal, or null when the microphone doesn't offer it. Both are null when cancelled or failed.
        public ClipRecorder(string micId, int seconds, Action<float[], float[], string> done)
        {
            var t = new Thread(delegate ()
            {
                float[] clip = new float[seconds * Audio.Rate], clean = null;
                string error = null;
                IntPtr boost = Audio.BoostThread();
                AudioStream mic = null, cleanMic = null;
                try
                {
                    mic = new AudioStream(micId, true, 1, 20);
                    mic.RemoveNoise(false);
                    try
                    {
                        cleanMic = new AudioStream(micId, true, 1, 20);
                        if (cleanMic.RemoveNoise(true))
                        {
                            clean = new float[clip.Length];
                            // Windows applies the change within about 300 ms: start once it has.
                            for (int i = 0; i < 20 && !cleanMic.RemovingNoise; i++) Thread.Sleep(50);
                        }
                        else { cleanMic.Dispose(); cleanMic = null; }
                    }
                    catch { if (cleanMic != null) cleanMic.Dispose(); cleanMic = null; }
                    var tmp = new float[Audio.Rate];
                    int got = 0, gotClean = 0;
                    if (cleanMic != null) cleanMic.Start();
                    mic.Start();
                    while (got < clip.Length && !cancel)
                    {
                        mic.Wait(200);
                        int n;
                        while (got < clip.Length && (n = mic.Read(tmp, 0)) > 0)
                        {
                            int c = Math.Min(n, clip.Length - got);
                            Array.Copy(tmp, 0, clip, got, c);
                            float pk = VoiceEngine.Peak(tmp, 0, c);
                            if (pk > peak) peak = pk;
                            got += c;
                        }
                        // Both streams run on the same device clock, so draining the second one
                        // whenever the first has data keeps them in step.
                        if (cleanMic != null)
                            while (gotClean < clean.Length && (n = cleanMic.Read(tmp, 0)) > 0)
                            {
                                int c = Math.Min(n, clean.Length - gotClean);
                                Array.Copy(tmp, 0, clean, gotClean, c);
                                gotClean += c;
                            }
                    }
                    // Collect the last few milliseconds of the copy with noise removal.
                    for (int i = 0; i < 10 && cleanMic != null && gotClean < clean.Length && !cancel; i++)
                    {
                        Thread.Sleep(10);
                        int n;
                        while (gotClean < clean.Length && (n = cleanMic.Read(tmp, 0)) > 0)
                        {
                            int c = Math.Min(n, clean.Length - gotClean);
                            Array.Copy(tmp, 0, clean, gotClean, c);
                            gotClean += c;
                        }
                    }
                    if (cancel) clip = clean = null;
                }
                catch (Exception ex) { error = VoiceEngine.Describe(ex); clip = clean = null; }
                finally
                {
                    if (cleanMic != null) cleanMic.Dispose();
                    if (mic != null) mic.Dispose();
                    Audio.UnboostThread(boost);
                }
                done(clip, clean, error);
            }) { IsBackground = true, Name = "Voice test recording" };
            t.Start();
        }
    }

    // The test clip's sound, block by block. It loops the clip and runs the voice effects on it all
    // the time, so the effects' state is always warm. Switching between the effects and the
    // original, or noise removal on and off, blends over 10 ms, and new settings apply from the
    // next block. The original is always the clip without noise removal.
    // Fill runs on one thread; Effects, Clean and SetParams may be used from any thread.
    sealed class ClipMixer
    {
        const int Fade = Audio.Rate / 200;          // 5 ms fade at each end of the clip, so the loop doesn't click
        readonly float[] clip, clean;               // clean: the copy with noise removal, or null
        readonly VoiceChain chain;
        VoiceParams pending;
        volatile bool effects, useClean;
        double mix, cleanMix;                       // 0 = original, 1 = effects; 0 = clip, 1 = clean
        int at;
        float[] wet = new float[0];
        float inPeak, outPeak, compDb, deEssDb;     // largest since the last TakeMeters call

        public ClipMixer(float[] recording, float[] cleanRecording, VoiceParams p, bool effects, bool removeNoise)
        {
            clip = Faded(recording);
            if (cleanRecording != null) clean = Faded(cleanRecording);
            chain = new VoiceChain(p);
            this.effects = effects;
            mix = effects ? 1 : 0;
            useClean = removeNoise;
            cleanMix = removeNoise && clean != null ? 1 : 0;
        }

        static float[] Faded(float[] recording)
        {
            var c = (float[])recording.Clone();
            int f = Math.Min(Fade, c.Length / 2);
            for (int i = 0; i < f; i++)
            {
                float g = (float)i / f;
                c[i] *= g;
                c[c.Length - 1 - i] *= g;
            }
            return c;
        }

        public bool Effects { get { return effects; } set { effects = value; } }

        // Whether the effects start from the copy with noise removal. Without that copy, it changes nothing.
        public bool Clean { get { return useClean; } set { useClean = value; } }

        public void SetParams(VoiceParams p) { Interlocked.Exchange(ref pending, p.Clone()); }

        // Levels in dBFS and reductions in dB since the last call. The reductions are 0 while the
        // original plays.
        public void TakeMeters(out float inDb, out float outDb, out float comp, out float deEss)
        {
            inDb = VoiceEngine.ToDb(inPeak); outDb = VoiceEngine.ToDb(outPeak); comp = compDb; deEss = deEssDb;
            inPeak = outPeak = compDb = deEssDb = 0;
        }

        public void Fill(float[] dst, int n)
        {
            if (wet.Length < n) wet = new float[n];
            double cleanTarget = useClean && clean != null ? 1 : 0, cleanStep = 1.0 / (2 * Fade);
            for (int i = 0; i < n; i++)
            {
                dst[i] = clip[at];
                if (cleanMix < cleanTarget) cleanMix = Math.Min(cleanTarget, cleanMix + cleanStep);
                else if (cleanMix > cleanTarget) cleanMix = Math.Max(cleanTarget, cleanMix - cleanStep);
                wet[i] = cleanMix == 0 ? clip[at] : (float)(cleanMix * clean[at] + (1 - cleanMix) * clip[at]);
                if (++at == clip.Length) at = 0;
            }
            var p = Interlocked.Exchange(ref pending, null);
            if (p != null) chain.Configure(p);
            chain.Process(wet, 0, n);
            float c, e;
            chain.TakeReduction(out c, out e);

            float pin = VoiceEngine.Peak(dst, 0, n);
            double target = effects ? 1 : 0, step = 1.0 / (2 * Fade);
            for (int i = 0; i < n; i++)
            {
                if (mix < target) mix = Math.Min(target, mix + step);
                else if (mix > target) mix = Math.Max(target, mix - step);
                dst[i] = (float)(mix * wet[i] + (1 - mix) * dst[i]);
            }
            float pout = VoiceEngine.Peak(dst, 0, n);
            if (pin > inPeak) inPeak = pin;
            if (pout > outPeak) outPeak = pout;
            if (effects)
            {
                if (c > compDb) compDb = c;
                if (e > deEssDb) deEssDb = e;
            }
        }
    }

    // Plays a test clip through Windows' default speakers or headphones, over and over until it's
    // stopped. The effects run live (see ClipMixer), so a change is heard straight away.
    sealed class ClipPlayer
    {
        volatile bool stop;
        public readonly ClipMixer Mixer;

        public void Stop() { stop = true; }

        // done(error) runs on the playback thread when playback is stopped or fails.
        public ClipPlayer(float[] clip, float[] clean, VoiceParams p, bool effects, bool removeNoise, Action<string> done)
        {
            Mixer = new ClipMixer(clip, clean, p, effects, removeNoise);
            var t = new Thread(delegate ()
            {
                string error = null;
                IntPtr boost = Audio.BoostThread();
                AudioStream spk = null;
                try
                {
                    AudioDevice dev = Audio.Default(false);
                    if (dev == null) throw new Exception("There's no speaker or headphone to play on.");
                    spk = new AudioStream(dev.Id, false, 2, 40);
                    var mono = new float[Audio.Rate];
                    var stereo = new float[2 * Audio.Rate];
                    bool started = false;
                    while (!stop)
                    {
                        if (started) spk.Wait(200);
                        int n = Math.Min(spk.Space, mono.Length);
                        if (n > 0)
                        {
                            Mixer.Fill(mono, n);
                            for (int i = 0; i < n; i++) stereo[2 * i] = stereo[2 * i + 1] = mono[i];
                            spk.Write(stereo, n);
                        }
                        if (!started) { spk.Start(); started = true; }
                    }
                }
                catch (Exception ex) { error = VoiceEngine.Describe(ex); }
                finally
                {
                    if (spk != null) spk.Dispose();
                    Audio.UnboostThread(boost);
                }
                done(error);
            }) { IsBackground = true, Name = "Voice test playback" };
            t.Start();
        }
    }
}
