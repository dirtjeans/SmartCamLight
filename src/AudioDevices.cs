using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace Illogic
{
    // A Windows audio endpoint: a microphone or a playback device.
    class AudioDevice
    {
        public readonly string Id, Name;
        public AudioDevice(string id, string name) { Id = id; Name = name; }
        public override string ToString() { return Name; }
        public override bool Equals(object obj) { var d = obj as AudioDevice; return d != null && d.Id == Id; }
        public override int GetHashCode() { return Id.GetHashCode(); }

        // VB-CABLE: apps record from "CABLE Output", so the voice effects play into "CABLE Input".
        public bool IsCableInput { get { return Name.IndexOf("CABLE Input", StringComparison.OrdinalIgnoreCase) >= 0; } }
        public bool IsCableOutput { get { return Name.IndexOf("CABLE Output", StringComparison.OrdinalIgnoreCase) >= 0; } }
    }

    // Windows Core Audio (WASAPI) in shared mode. Every stream runs at 48 kHz in 32-bit float, and
    // Windows converts to and from each device's own format.
    static class Audio
    {
        public const int Rate = 48000;

        public static List<AudioDevice> List(bool capture)
        {
            var list = new List<AudioDevice>();
            IMMDeviceEnumerator en = null;
            IMMDeviceCollection col = null;
            try
            {
                en = NewEnumerator();
                en.EnumAudioEndpoints(capture ? 1 : 0, 1 /* DEVICE_STATE_ACTIVE */, out col);
                uint n;
                col.GetCount(out n);
                for (uint i = 0; i < n; i++)
                {
                    IMMDevice d;
                    col.Item(i, out d);
                    try { list.Add(Describe(d)); }
                    finally { Marshal.ReleaseComObject(d); }
                }
            }
            catch (Exception ex) { Log.Write("Audio device list failed: " + ex.Message); }
            finally
            {
                if (col != null) Marshal.ReleaseComObject(col);
                if (en != null) Marshal.ReleaseComObject(en);
            }
            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
            return list;
        }

        // The device Windows uses by default, or null when there is none.
        public static AudioDevice Default(bool capture)
        {
            IMMDeviceEnumerator en = null;
            try
            {
                en = NewEnumerator();
                IMMDevice d;
                en.GetDefaultAudioEndpoint(capture ? 1 : 0, 0 /* eConsole */, out d);
                try { return Describe(d); }
                finally { Marshal.ReleaseComObject(d); }
            }
            catch { return null; }
            finally { if (en != null) Marshal.ReleaseComObject(en); }
        }

        // Windows' own level (0-100) and mute for a device: the "Volume" in Sound settings. On mics
        // with analog gain knobs, such as the classic Yeti, this is the only level software can set.
        public static bool GetLevel(string id, out int percent, out bool muted)
        {
            percent = 0; muted = false;
            IAudioEndpointVolume v = null;
            try
            {
                v = EndpointVolume(id);
                float f;
                v.GetMasterVolumeLevelScalar(out f);
                percent = (int)Math.Round(f * 100);
                v.GetMute(out muted);
                return true;
            }
            catch { return false; }
            finally { if (v != null) Marshal.ReleaseComObject(v); }
        }

        public static void SetLevel(string id, int percent)
        {
            IAudioEndpointVolume v = null;
            try
            {
                v = EndpointVolume(id);
                Guid ctx = Guid.Empty;
                v.SetMasterVolumeLevelScalar(Math.Max(0, Math.Min(100, percent)) / 100f, ref ctx);
            }
            catch (Exception ex) { Log.Write("Setting the device level failed: " + ex.Message); }
            finally { if (v != null) Marshal.ReleaseComObject(v); }
        }

        // Windows' input or output level in dB, with the range the device allows. hardware is true when
        // the device itself applies the level rather than Windows.
        public static bool GetLevelDb(string id, out float db, out float minDb, out float maxDb, out bool hardware)
        {
            db = minDb = maxDb = 0; hardware = false;
            IAudioEndpointVolume v = null;
            try
            {
                v = EndpointVolume(id);
                float step;
                uint mask;
                v.GetMasterVolumeLevel(out db);
                v.GetVolumeRange(out minDb, out maxDb, out step);
                v.QueryHardwareSupport(out mask);
                hardware = (mask & 1) != 0;
                return true;
            }
            catch { return false; }
            finally { if (v != null) Marshal.ReleaseComObject(v); }
        }

        public static void SetLevelDb(string id, float db)
        {
            IAudioEndpointVolume v = null;
            try
            {
                v = EndpointVolume(id);
                float minDb, maxDb, step;
                v.GetVolumeRange(out minDb, out maxDb, out step);
                Guid ctx = Guid.Empty;
                v.SetMasterVolumeLevel(Math.Max(minDb, Math.Min(maxDb, db)), ref ctx);
            }
            catch (Exception ex) { Log.Write("Setting the device level failed: " + ex.Message); }
            finally { if (v != null) Marshal.ReleaseComObject(v); }
        }

        public static void SetMute(string id, bool mute)
        {
            IAudioEndpointVolume v = null;
            try
            {
                v = EndpointVolume(id);
                Guid ctx = Guid.Empty;
                v.SetMute(mute, ref ctx);
            }
            catch (Exception ex) { Log.Write("Muting the device failed: " + ex.Message); }
            finally { if (v != null) Marshal.ReleaseComObject(v); }
        }

        static IAudioEndpointVolume EndpointVolume(string id)
        {
            IMMDeviceEnumerator en = NewEnumerator();
            IMMDevice d = null;
            try
            {
                en.GetDevice(id, out d);
                Guid iid = typeof(IAudioEndpointVolume).GUID;
                object o;
                d.Activate(ref iid, 23, IntPtr.Zero, out o);
                return (IAudioEndpointVolume)o;
            }
            finally
            {
                if (d != null) Marshal.ReleaseComObject(d);
                Marshal.ReleaseComObject(en);
            }
        }

        // Whether a microphone offers Windows' AI noise removal (see AudioStream.RemoveNoise). The
        // first check per microphone opens a stream without starting it, so no audio is read.
        public static bool CanRemoveNoise(string id)
        {
            bool ok;
            lock (noiseRemoval) if (noiseRemoval.TryGetValue(id, out ok)) return ok;
            try { using (var s = new AudioStream(id, true, 1, 20)) ok = s.CanRemoveNoise; }
            catch { ok = false; }
            lock (noiseRemoval) noiseRemoval[id] = ok;
            return ok;
        }

        static readonly Dictionary<string, bool> noiseRemoval = new Dictionary<string, bool>();

        internal static IMMDeviceEnumerator NewEnumerator()
        {
            return (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")));
        }

        static AudioDevice Describe(IMMDevice d)
        {
            string id;
            d.GetId(out id);
            string name = id;
            IPropertyStore ps = null;
            try
            {
                d.OpenPropertyStore(0 /* STGM_READ */, out ps);
                var key = new PropertyKey { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };   // PKEY_Device_FriendlyName
                PropVariant pv;
                ps.GetValue(ref key, out pv);
                if (pv.vt == 31 /* VT_LPWSTR */ && pv.p != IntPtr.Zero) name = Marshal.PtrToStringUni(pv.p);
                PropVariantClear(ref pv);
            }
            catch { }
            finally { if (ps != null) Marshal.ReleaseComObject(ps); }
            return new AudioDevice(id, name);
        }

        // WAVEFORMATEX for 48 kHz IEEE float. Free with Marshal.FreeHGlobal.
        internal static IntPtr FloatFormat(int channels)
        {
            IntPtr p = Marshal.AllocHGlobal(18);
            Marshal.WriteInt16(p, 0, 3);                          // WAVE_FORMAT_IEEE_FLOAT
            Marshal.WriteInt16(p, 2, (short)channels);
            Marshal.WriteInt32(p, 4, Rate);
            Marshal.WriteInt32(p, 8, Rate * 4 * channels);
            Marshal.WriteInt16(p, 12, (short)(4 * channels));
            Marshal.WriteInt16(p, 14, 32);
            Marshal.WriteInt16(p, 16, 0);
            return p;
        }

        // Asks Windows to schedule the calling thread as audio work, so it isn't starved when the PC is busy.
        public static IntPtr BoostThread()
        {
            int index = 0;
            try { return AvSetMmThreadCharacteristics("Pro Audio", ref index); }
            catch { return IntPtr.Zero; }
        }

        public static void UnboostThread(IntPtr h)
        {
            if (h != IntPtr.Zero) try { AvRevertMmThreadCharacteristics(h); } catch { }
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct PropertyKey { public Guid fmtid; public int pid; }

        // PROPVARIANT: 16 bytes on 32-bit Windows, 24 on 64-bit.
        [StructLayout(LayoutKind.Sequential)]
        internal struct PropVariant { public ushort vt; ushort r1, r2, r3; public IntPtr p; IntPtr p2; }

        [DllImport("ole32.dll")] static extern int PropVariantClear(ref PropVariant pv);
        [DllImport("avrt.dll", CharSet = CharSet.Unicode)] static extern IntPtr AvSetMmThreadCharacteristics(string task, ref int index);
        [DllImport("avrt.dll")] static extern bool AvRevertMmThreadCharacteristics(IntPtr h);
    }

    // One shared-mode stream to or from a device. Event driven: Wait() returns when the device has
    // data to read or room to write. Create, use and dispose it on one thread.
    sealed class AudioStream : IDisposable
    {
        const int AUTOCONVERTPCM = unchecked((int)0x80000000), SRC_DEFAULT_QUALITY = 0x08000000, EVENTCALLBACK = 0x00040000;

        public readonly bool Capture;
        public readonly int Channels, BufferFrames;
        IMMDeviceEnumerator en;
        IMMDevice dev;
        IAudioClient client;
        IAudioCaptureClient cap;
        IAudioRenderClient ren;
        IAudioEffectsManager fx;       // capture only, and only on Windows 11 versions that have it
        readonly AutoResetEvent ready = new AutoResetEvent(false);

        // AUDIO_EFFECT_TYPE_DEEP_NOISE_SUPPRESSION: Windows' AI noise removal, part of Voice Clarity.
        static readonly Guid DeepNoiseSuppression = new Guid("6f64add0-8211-11e2-8c70-2c27d7f001fa");

        public AudioStream(string deviceId, bool capture, int channels, int bufferMs)
        {
            Capture = capture; Channels = channels;
            try
            {
                en = Audio.NewEnumerator();
                en.GetDevice(deviceId, out dev);
                Guid iid = typeof(IAudioClient).GUID;
                object o;
                dev.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out o);
                client = (IAudioClient)o;
                IntPtr fmt = Audio.FloatFormat(channels);
                try { client.Initialize(0 /* shared */, AUTOCONVERTPCM | SRC_DEFAULT_QUALITY | EVENTCALLBACK, bufferMs * 10000L, 0, fmt, IntPtr.Zero); }
                finally { Marshal.FreeHGlobal(fmt); }
                client.SetEventHandle(ready.SafeWaitHandle.DangerousGetHandle());
                uint frames;
                client.GetBufferSize(out frames);
                BufferFrames = (int)frames;
                Guid sid = capture ? typeof(IAudioCaptureClient).GUID : typeof(IAudioRenderClient).GUID;
                object svc;
                client.GetService(ref sid, out svc);
                if (capture) cap = (IAudioCaptureClient)svc; else ren = (IAudioRenderClient)svc;
                if (capture)
                {
                    try
                    {
                        Guid fid = typeof(IAudioEffectsManager).GUID;
                        object f;
                        client.GetService(ref fid, out f);
                        fx = (IAudioEffectsManager)f;
                    }
                    catch { fx = null; }
                }
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Start() { client.Start(); }

        // Whether Windows' AI noise removal can be switched for this stream.
        public bool CanRemoveNoise { get { int state; return NoiseRemovalState(out state); } }

        // Whether it's on. A change applies within about a third of a second, so this lags RemoveNoise.
        public bool RemovingNoise { get { int state; return NoiseRemovalState(out state) && state == 1; } }

        // Switches Windows' AI noise removal for this stream only: other apps recording from the
        // same microphone don't change. Returns false when the microphone doesn't offer it.
        public bool RemoveNoise(bool on)
        {
            if (!CanRemoveNoise) return false;
            try { fx.SetAudioEffectState(DeepNoiseSuppression, on ? 1 : 0); return true; }
            catch (Exception ex) { Log.Write("Switching noise removal failed: " + ex.Message); return false; }
        }

        // Reads the stream's effect list: whether noise removal can be switched, and its state.
        bool NoiseRemovalState(out int state)
        {
            state = 0;
            if (fx == null) return false;
            IntPtr list = IntPtr.Zero;
            try
            {
                uint n;
                fx.GetAudioEffects(out list, out n);
                for (int i = 0; i < n; i++)
                {
                    // AUDIO_EFFECT: GUID id, BOOL canSetState, AUDIO_EFFECT_STATE state.
                    var e = new IntPtr(list.ToInt64() + i * 24);
                    if ((Guid)Marshal.PtrToStructure(e, typeof(Guid)) != DeepNoiseSuppression) continue;
                    state = Marshal.ReadInt32(e, 20);
                    return Marshal.ReadInt32(e, 16) != 0;
                }
                return false;
            }
            catch { return false; }
            finally { if (list != IntPtr.Zero) Marshal.FreeCoTaskMem(list); }
        }

        public bool Wait(int ms) { return ready.WaitOne(ms); }

        // Copies the next captured packet into dst at offset (interleaved samples). Returns the
        // number of frames, or 0 when no packet is waiting.
        public int Read(float[] dst, int offset)
        {
            uint next;
            cap.GetNextPacketSize(out next);
            if (next == 0) return 0;
            IntPtr data; uint frames; int flags; ulong pos, qpc;
            cap.GetBuffer(out data, out frames, out flags, out pos, out qpc);
            int n = Math.Min((int)frames * Channels, dst.Length - offset);
            if ((flags & 2) != 0 || data == IntPtr.Zero) Array.Clear(dst, offset, n);   // AUDCLNT_BUFFERFLAGS_SILENT
            else Marshal.Copy(data, dst, offset, n);
            cap.ReleaseBuffer(frames);
            return n / Channels;
        }

        // Frames that can be written now without blocking.
        public int Space
        {
            get
            {
                uint pad;
                client.GetCurrentPadding(out pad);
                return BufferFrames - (int)pad;
            }
        }

        public void Write(float[] src, int frames)
        {
            if (frames <= 0) return;
            IntPtr data;
            ren.GetBuffer((uint)frames, out data);
            Marshal.Copy(src, 0, data, frames * Channels);
            ren.ReleaseBuffer((uint)frames, 0);
        }

        public void Dispose()
        {
            if (client != null) try { client.Stop(); } catch { }
            if (cap != null) { Marshal.ReleaseComObject(cap); cap = null; }
            if (ren != null) { Marshal.ReleaseComObject(ren); ren = null; }
            if (fx != null) { Marshal.ReleaseComObject(fx); fx = null; }
            if (client != null) { Marshal.ReleaseComObject(client); client = null; }
            if (dev != null) { Marshal.ReleaseComObject(dev); dev = null; }
            if (en != null) { Marshal.ReleaseComObject(en); en = null; }
            ready.Dispose();
        }
    }

    // ---------------- COM interfaces (Core Audio) ----------------

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        void EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        void GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        void GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        void RegisterEndpointNotificationCallback(IntPtr client);
        void UnregisterEndpointNotificationCallback(IntPtr client);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection
    {
        void GetCount(out uint count);
        void Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        void Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        void OpenPropertyStore(int access, out IPropertyStore store);
        void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        void GetState(out int state);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out Audio.PropertyKey key);
        void GetValue(ref Audio.PropertyKey key, out Audio.PropVariant value);
        void SetValue(ref Audio.PropertyKey key, ref Audio.PropVariant value);
        void Commit();
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioClient
    {
        void Initialize(int shareMode, int streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr sessionGuid);
        void GetBufferSize(out uint frames);
        void GetStreamLatency(out long latency);
        void GetCurrentPadding(out uint frames);
        void IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
        void GetMixFormat(out IntPtr format);
        void GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        void Start();
        void Stop();
        void Reset();
        void SetEventHandle(IntPtr handle);
        void GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolume
    {
        void RegisterControlChangeNotify(IntPtr notify);
        void UnregisterControlChangeNotify(IntPtr notify);
        void GetChannelCount(out uint count);
        void SetMasterVolumeLevel(float db, ref Guid context);
        void SetMasterVolumeLevelScalar(float level, ref Guid context);
        void GetMasterVolumeLevel(out float db);
        void GetMasterVolumeLevelScalar(out float level);
        void SetChannelVolumeLevel(uint channel, float db, ref Guid context);
        void SetChannelVolumeLevelScalar(uint channel, float level, ref Guid context);
        void GetChannelVolumeLevel(uint channel, out float db);
        void GetChannelVolumeLevelScalar(uint channel, out float level);
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        void GetVolumeStepInfo(out uint step, out uint count);
        void VolumeStepUp(ref Guid context);
        void VolumeStepDown(ref Guid context);
        void QueryHardwareSupport(out uint mask);
        void GetVolumeRange(out float minDb, out float maxDb, out float incrementDb);
    }

    [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioCaptureClient
    {
        void GetBuffer(out IntPtr data, out uint frames, out int flags, out ulong devicePosition, out ulong qpcPosition);
        void ReleaseBuffer(uint frames);
        void GetNextPacketSize(out uint frames);
    }

    [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioRenderClient
    {
        void GetBuffer(uint frames, out IntPtr data);
        void ReleaseBuffer(uint frames, int flags);
    }

    // The audio effects Windows applies to one stream, some of which an app may switch (Windows 11 22H2 and later).
    [ComImport, Guid("4460B3AE-4B44-4527-8676-7548A8ACD260"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEffectsManager
    {
        void RegisterAudioEffectsChangedNotificationCallback(IntPtr client);
        void UnregisterAudioEffectsChangedNotificationCallback(IntPtr client);
        void GetAudioEffects(out IntPtr effects, out uint count);      // CoTaskMem array of AUDIO_EFFECT
        void SetAudioEffectState(Guid effectId, int state);
    }
}
