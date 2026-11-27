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

        // Raised once if a device fails or disappears, on an audio thread.
        public event Action<string> Failed;

        public VoiceEngine(string micId, string outId, VoiceParams p)
        {
            this.micId = micId; this.outId = outId;
            chain = new VoiceChain(p);
        }

        public bool Sending { get { return outId != null; } }

        public void SetParams(VoiceParams p) { Interlocked.Exchange(ref pending, p.Clone()); }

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
                    int n;
                    while (!stop && (n = mic.Read(buf, 0)) > 0)
                    {
                        var p = Interlocked.Exchange(ref pending, null);
                        if (p != null) chain.Configure(p);
                        float pk = Peak(buf, 0, n);
                        if (pk > inPeak) inPeak = pk;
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

    // "Test my voice": records a few seconds into memory (never to disk).
    sealed class ClipRecorder
    {
        volatile bool cancel;
        float peak;

        public float TakePeak() { float p = peak; peak = 0; return p; }
        public void Cancel() { cancel = true; }

        // done(clip, error) runs on the recording thread. The clip is null when cancelled or failed.
        public ClipRecorder(string micId, int seconds, Action<float[], string> done)
        {
            var t = new Thread(delegate ()
            {
                float[] clip = new float[seconds * Audio.Rate];
                string error = null;
                IntPtr boost = Audio.BoostThread();
                AudioStream mic = null;
                try
                {
                    mic = new AudioStream(micId, true, 1, 20);
                    var tmp = new float[Audio.Rate];
                    int got = 0;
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
                    }
                    if (cancel) clip = null;
                }
                catch (Exception ex) { error = VoiceEngine.Describe(ex); clip = null; }
                finally
                {
                    if (mic != null) mic.Dispose();
                    Audio.UnboostThread(boost);
                }
                done(clip, error);
            }) { IsBackground = true, Name = "Voice test recording" };
            t.Start();
        }
    }

    // Plays a mono clip through Windows' default speakers or headphones.
    sealed class ClipPlayer
    {
        volatile bool stop;
        float peak;

        public float TakePeak() { float p = peak; peak = 0; return p; }
        public void Stop() { stop = true; }

        // done(error) runs on the playback thread when the clip ends, is stopped or fails.
        public ClipPlayer(float[] clip, Action<string> done)
        {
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
                    var stereo = new float[2 * Audio.Rate];
                    int at = 0;
                    bool started = false;
                    while (!stop)
                    {
                        if (started) spk.Wait(200);
                        int space = Math.Min(spk.Space, Audio.Rate);
                        int n = Math.Min(space, clip.Length - at);
                        if (n <= 0)
                        {
                            if (at >= clip.Length && space >= spk.BufferFrames) break;   // everything has played
                            if (!started) { spk.Start(); started = true; }
                            continue;
                        }
                        for (int i = 0; i < n; i++) stereo[2 * i] = stereo[2 * i + 1] = clip[at + i];
                        float pk = VoiceEngine.Peak(clip, at, n);
                        if (pk > peak) peak = pk;
                        spk.Write(stereo, n);
                        at += n;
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
