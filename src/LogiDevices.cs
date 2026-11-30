using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows.Forms;

namespace Illogic
{
    // A mouse or keyboard paired with the Unifying receiver: what it supports and its current values.
    // The manager's worker thread owns the live objects; the UI only ever sees copies.
    class LogiDevice
    {
        public int Slot;
        public string Wpid = "", Name = "";
        public int Kind;                    // receiver's device kind: 1 keyboard, 2 mouse, 3 numpad, 8 trackball, 9 touchpad
        public bool Online, Ready;          // Ready: features have been read at least once
        public int Protocol;                // HID++ major version (1 = old device without features)

        public int Battery = -1;            // percent, -1 unknown
        // Most of these devices report only a few steps (100, 50, 20 and 5% on the MX Master 3 and
        // K860), so Battery is the top of a range and this is its bottom; -1 when Battery is exact.
        public int BatteryFloor = -1;
        public int Charge;                  // 0 discharging, 1 charging, 2 full

        public int[] DpiList;               // null: no DPI control
        public int Dpi;

        public bool HasSmartShift, SmartShiftOn;
        public int SmartShiftThreshold = 10;   // wheel speed at which it frees, 1 (easy) to 254

        public bool HasInvert, Inverted;       // main wheel direction
        public bool HasThumb, ThumbInverted;   // thumb wheel direction

        public bool HasFnLock, FnStandard;     // FnStandard: F1-F12 act as standard keys, Fn gives media keys

        public int KeysSupported, KeysDisabled;   // 0x4521 bit field: 1 Caps Lock, 2 Num Lock, 4 Scroll Lock, 8 Insert, 0x10 Windows key

        // Key layouts the keyboard can switch between (0x4531), such as Windows and Mac: the
        // keyboard's own platform numbers and their names. Null: it has no choice.
        public int[] LayoutIds;
        public string[] LayoutNames;
        public int Layout = -1;               // the layout the keyboard uses with this computer

        // Buttons and keys the app can take over (0x1B04): their control ids, in the device's
        // order. Null: none. ThumbStep: thumb wheel counts per notch while the app has the wheel.
        public int[] Controls;
        public int ThumbStep = 6;

        // The keyboard's number for its Windows layout, or -1.
        public int WindowsLayout
        {
            get
            {
                int i = LayoutNames != null ? Array.IndexOf(LayoutNames, "Windows") : -1;
                return i >= 0 ? LayoutIds[i] : -1;
            }
        }

        // Feature indexes on the device (0 = absent) and raw state the writes need.
        internal byte fBattery, fUnified, fVoltage, fDpi, fShift, fWheel, fThumb, fFn, fHosts, fKeys, fPlatform, fReprog;
        internal int fnFeature, shiftFeature;
        internal byte wheelMode, thumbDivert, host = 0xFF;
        internal bool checkedTaken;           // looked once for controls left taken over

        public bool IsMouse { get { return Kind == 2 || Kind == 8 || Kind == 9; } }
        public bool IsKeyboard { get { return Kind == 1 || Kind == 3; } }
        public string KindName { get { return IsMouse ? (Kind == 8 ? "Trackball" : Kind == 9 ? "Touchpad" : "Mouse") : IsKeyboard ? "Keyboard" : "Device"; } }

        public bool HasSettings { get { return DpiList != null || HasSmartShift || HasInvert || HasThumb || HasFnLock || KeysSupported != 0 || LayoutIds != null || Controls != null; } }

        public LogiDevice Copy() { return (LogiDevice)MemberwiseClone(); }

        // "over 50%", "20-50%", "under 5%", or "85%" when the device reports the exact level.
        public string BatteryText
        {
            get
            {
                if (Battery < 0) return "";
                if (BatteryFloor < 0) return Battery + "%";
                if (Battery >= 100) return "over " + BatteryFloor + "%";
                if (BatteryFloor == 0) return "under " + Battery + "%";
                return BatteryFloor + "–" + Battery + "%";
            }
        }

        public static readonly int[] KeyBits = { 0x01, 0x02, 0x04, 0x08, 0x10 };
        public static readonly string[] KeyNames = { "Caps Lock", "Num Lock", "Scroll Lock", "Insert", "Windows key" };
    }

    class LogiManager : IDisposable
    {
        // Setting keys, saved per device model as "logi.<wpid>.<key>" in settings.ini.
        public const string KDpi = "dpi", KShift = "smartshift", KThreshold = "threshold", KInvert = "invert",
            KThumb = "thumbinvert", KFnStandard = "fnstandard", KKeysOff = "keysoff", KLayout = "layout";

        // What a button, key or the thumb wheel does, saved as text (see RemapAction):
        // "<wpid>.btn.<control id>" and "<wpid>.thumbwheel". No entry: its own job.
        public const string KThumbWheel = "thumbwheel";
        public static string ButtonKey(int cid) { return "btn." + cid.ToString("X4"); }

        readonly Settings S;
        readonly Control invoker;
        readonly Thread worker;
        readonly Queue<Action> jobs = new Queue<Action>();
        readonly Dictionary<string, int> pendingWrites = new Dictionary<string, int>();   // "slot|key" -> value
        volatile bool stopping;
        bool flushQueued, publishQueued;

        HidppReceiver rx;
        readonly List<LogiDevice> devices = new List<LogiDevice>();   // worker thread only
        DateTime nextBattery = DateTime.MinValue, nextPing = DateTime.MinValue;
        DateTime nextRescan = DateTime.MaxValue;   // set when the receiver didn't answer part of a rescan

        List<LogiDevice> snapshot = new List<LogiDevice>();
        bool receiverFound;

        // Logitech apps that manage the same settings. They put their own values back about a
        // second after any other program changes them, so the page warns while one is running.
        static readonly string[] OtherAppProcesses = { "LogiTuneAgent", "logioptionsplus_agent" };
        static readonly string[] OtherAppNames = { "Logi Tune", "Logi Options+" };
        string otherApp, otherAppShown;
        DateTime nextAppCheck = DateTime.MinValue;

        // Devices another program just changed, to read again (worker thread only).
        readonly HashSet<int> stale = new HashSet<int>();
        bool refreshQueued;

        public event Action Changed;   // raised on the UI thread

        // Buttons and keys this app has taken over, per slot, and the slots whose thumb wheel it
        // has (worker thread only).
        readonly Dictionary<int, HashSet<int>> taken = new Dictionary<int, HashSet<int>>();
        readonly HashSet<int> thumbTaken = new HashSet<int>();

        // What the reader thread needs to spot button presses and thumb wheel turns. The worker
        // puts a new object in place; the reader only reads it.
        sealed class Live
        {
            public string Wpid;
            public byte Reprog, Thumb;
            public int[] Taken;
            public bool ThumbTaken;
            public int ThumbStep;
        }
        readonly Live[] live = new Live[8];

        // Raised on the HID++ reader thread, so hand the work on at once.
        public event Action<string, int[]> ButtonsChanged;   // wpid, the taken-over controls held down now
        public event Action<string, int, int> ThumbTurned;    // wpid, rotation, counts per notch

        public LogiManager(Settings settings, Control invoker)
        {
            S = settings;
            this.invoker = invoker;
            worker = new Thread(Run) { IsBackground = true, Name = "Logitech devices" };
            worker.Start();
            Rescan(true);
        }

        // ---------------- UI side ----------------

        public bool ReceiverFound { get { lock (jobs) return receiverFound; } }

        // The name of another Logitech app that overrides these settings, or null.
        public string OtherApp { get { lock (jobs) return otherAppShown; } }

        // Copies of the devices, with changes the worker has not sent yet already applied.
        public List<LogiDevice> Devices
        {
            get
            {
                var list = new List<LogiDevice>();
                lock (jobs)
                {
                    foreach (var d in snapshot)
                    {
                        var c = d.Copy();
                        lock (pendingWrites)
                            foreach (var kv in pendingWrites)
                                if (kv.Key.StartsWith(c.Slot + "|")) SetModel(c, kv.Key.Substring(kv.Key.IndexOf('|') + 1), kv.Value);
                        list.Add(c);
                    }
                }
                return list;
            }
        }

        // full: re-read every slot (after resume from sleep). Otherwise only (re)opens the receiver
        // when it is missing; while it is open, connection events keep the list current.
        public void Rescan(bool full) { Enqueue(delegate { if (full || rx == null || rx.IsLost) DoRescan(); }); }

        // Saves a setting for this device model and sends it (coalesced: a slider drag sends only
        // the latest value once the worker is free).
        public void Set(LogiDevice d, string key, int value)
        {
            lock (S.LogiValues) S.LogiValues[d.Wpid + "." + key] = value.ToString();
            lock (pendingWrites) pendingWrites[d.Slot + "|" + key] = value;
            lock (jobs)
            {
                if (flushQueued) return;
                flushQueued = true;
            }
            Enqueue(Flush);
        }

        void Enqueue(Action job)
        {
            lock (jobs) { jobs.Enqueue(job); Monitor.Pulse(jobs); }
        }

        void Publish()
        {
            var copy = new List<LogiDevice>();
            foreach (var d in devices) copy.Add(d.Copy());
            lock (jobs)
            {
                snapshot = copy;
                receiverFound = rx != null;
                otherAppShown = otherApp;
                if (publishQueued) return;
                publishQueued = true;
            }
            try
            {
                invoker.BeginInvoke((MethodInvoker)delegate
                {
                    lock (jobs) publishQueued = false;
                    if (Changed != null) Changed();
                });
            }
            catch { lock (jobs) publishQueued = false; }
        }

        // ---------------- Worker ----------------

        void Run()
        {
            while (!stopping)
            {
                Action job = null;
                lock (jobs)
                {
                    if (jobs.Count == 0) Monitor.Wait(jobs, 15000);
                    if (jobs.Count > 0) job = jobs.Dequeue();
                }
                if (stopping) break;
                try
                {
                    if (job != null) job();
                    // Its checks keep their own times. It runs after jobs too, because the tray
                    // app's rescan every 10 seconds means the wait above almost never runs out.
                    Periodic();
                }
                catch (Exception ex) { Log.Write("Logitech devices: " + ex); }
            }
            try { GiveBackAll(); }
            catch (Exception ex) { Log.Write("Giving the buttons back: " + ex.Message); }
            CloseReceiver();
        }

        void CloseReceiver()
        {
            if (rx == null) return;
            rx.Notification -= OnNotification;
            rx.Lost -= OnLost;
            rx.Dispose();
            rx = null;
        }

        void OnLost() { Enqueue(delegate { Log.Write("Unifying receiver removed"); DoRescan(); }); }

        void OnNotification(byte[] r)
        {
            if (r[0] == 0x11 && r.Length >= 10 && r[3] == 0 && r[1] >= 1 && r[1] <= 6 && OnInputEvent(r)) return;
            // Connection changes (HID++ 1.0 sub id 0x41) and feature events (software id 0).
            if (r[0] == 0x10 && r[2] == 0x41) Enqueue(delegate { OnConnection(r); });
            else if (r[0] == 0x11 && (r[3] & 0x0F) == 0) Enqueue(delegate { OnFeatureEvent(r); });
            // Replies to other programs' requests reach every open handle, ours included.
            else if (r[0] == 0x11 && r[2] != 0 && r[2] != 0xFF && (r[3] & 0x0F) != HidppReceiver.SwId && (r[3] >> 4) != 0)
                Enqueue(delegate { OnOtherRequest(r); });
        }

        // Presses of taken-over buttons (event 0 of 0x1B04) and turns of a taken-over thumb wheel
        // (event 0 of 0x2150), handled right here so a busy worker never delays them. Only what
        // this app took over counts: another app's button events reach every open handle too.
        bool OnInputEvent(byte[] r)
        {
            Live l = live[r[1]];
            if (l == null || r[2] == 0) return false;
            if (r[2] == l.Reprog)
            {
                // Up to four control ids that are held down now; none means all were let go.
                var held = new List<int>();
                for (int i = 4; i + 1 < r.Length && i < 12; i += 2)
                {
                    int cid = (r[i] << 8) | r[i + 1];
                    if (cid != 0 && Array.IndexOf(l.Taken, cid) >= 0) held.Add(cid);
                }
                var h = ButtonsChanged;
                if (h != null) h(l.Wpid, held.ToArray());
                return true;
            }
            if (r[2] == l.Thumb && l.ThumbTaken)
            {
                int rotation = (short)((r[4] << 8) | r[5]);
                var h = ThumbTurned;
                if (h != null && rotation != 0) h(l.Wpid, rotation, l.ThumbStep);
                return true;
            }
            return false;
        }

        // Another program changed a setting: read the device again so the page shows what the
        // device really has. Only the "set" functions of the features used here count.
        void OnOtherRequest(byte[] r)
        {
            LogiDevice d = Find(r[1]);
            if (d == null || !d.Ready) return;
            byte i = r[2];
            int fn = r[3] >> 4;
            bool isSet = (i == d.fDpi && fn == 3) || (i == d.fShift && fn == (d.shiftFeature == 0x2111 ? 2 : 1))
                || (i == d.fWheel && fn == 2) || (i == d.fThumb && fn == 2) || (i == d.fFn && fn == 1) || (i == d.fKeys && fn == 2)
                || (i == d.fPlatform && fn == 3);
            if (!isSet) return;
            stale.Add(d.Slot);
            if (refreshQueued) return;   // a burst of changes is read once, after the rest of the queue
            refreshQueued = true;
            Enqueue(RefreshStale);
        }

        void RefreshStale()
        {
            refreshQueued = false;
            foreach (int slot in stale)
            {
                LogiDevice d = Find(slot);
                if (d != null && d.Online) ReadState(d);
            }
            stale.Clear();
            Publish();
        }

        // Returns true when the answer changed.
        bool CheckOtherApp()
        {
            nextAppCheck = DateTime.UtcNow.AddSeconds(30);
            string found = null;
            for (int i = 0; i < OtherAppProcesses.Length && found == null; i++)
            {
                var ps = System.Diagnostics.Process.GetProcessesByName(OtherAppProcesses[i]);
                if (ps.Length > 0) found = OtherAppNames[i];
                foreach (var p in ps) p.Dispose();
            }
            if (found == otherApp) return false;
            otherApp = found;
            Log.Write(found != null ? found + " is running. It puts back its own mouse and keyboard settings." : "No other Logitech app is managing the devices");
            return true;
        }

        LogiDevice Find(int slot)
        {
            foreach (var d in devices) if (d.Slot == slot) return d;
            return null;
        }

        void DoRescan()
        {
            if (rx != null && rx.IsLost) CloseReceiver();
            if (rx == null)
            {
                rx = HidppReceiver.Open();
                if (rx != null)
                {
                    rx.Notification += OnNotification;
                    rx.Lost += OnLost;
                    Log.Write("Unifying receiver found");
                }
            }
            if (rx == null)
            {
                devices.Clear();
                taken.Clear(); thumbTaken.Clear();
                for (int i = 0; i < live.Length; i++) LetGo(i);
                nextPing = DateTime.UtcNow.AddSeconds(60);
                nextRescan = DateTime.MaxValue;
                Publish();
                return;
            }

            bool retry = !EnsureNotifications();
            // Before connecting: while another Logitech app runs, nothing is taken over.
            bool appChanged = CheckOtherApp();
            for (int n = 1; n <= 6; n++)
            {
                byte[] pair = rx.ReadRegister(0xFF, 0x2B5, (byte)(0x20 + n - 1));
                LogiDevice d = Find(n);
                if (pair == null)
                {
                    // An error reply means the slot is empty; a timeout tells us nothing, so
                    // the rescan is tried again soon (a receiver just plugged in can be slow).
                    if (rx.LastError == 0x100) retry = true;
                    else if (d != null) { devices.Remove(d); Forget(n); }
                    continue;
                }
                string wpid = pair[3].ToString("X2") + pair[4].ToString("X2");
                if (d == null || d.Wpid != wpid)
                {
                    if (d != null) { devices.Remove(d); Forget(n); }
                    d = new LogiDevice { Slot = n, Wpid = wpid, Kind = pair[7] & 0x0F, Name = "Device " + n };
                    byte[] code = rx.ReadRegister(0xFF, 0x2B5, (byte)(0x40 + n - 1));
                    if (code != null && code.Length > 2 && code[1] > 0)
                        d.Name = System.Text.Encoding.ASCII.GetString(code, 2, Math.Min(code[1], code.Length - 2)).Trim('\0', ' ');
                    devices.Add(d);
                    devices.Sort((a, b) => a.Slot.CompareTo(b.Slot));
                }
                // Re-apply even to a device that looked online: a rescan follows start-up, resume
                // from sleep or the receiver coming back, and each of those can reset the device.
                Connect(d, true);
            }
            if (appChanged) foreach (var d in devices) ApplyRemaps(d, false);
            nextPing = DateTime.UtcNow.AddSeconds(60);
            nextBattery = DateTime.UtcNow.AddMinutes(5);
            nextRescan = retry ? DateTime.UtcNow.AddSeconds(10) : DateTime.MaxValue;
            Publish();
        }

        // The receiver reports devices connecting and dropping (sub id 0x41) only while its
        // "wireless notifications" flag is on. Logitech's own apps turn it on, but a receiver that
        // was just plugged in has it off. Without those reports a mouse that wakes up goes
        // unnoticed, and it has forgotten the buttons this app took over. The receiver keeps the
        // flag only until it is unplugged. Returns false when the receiver didn't answer.
        bool EnsureNotifications()
        {
            byte[] f = rx.ReadRegister(0xFF, 0x00);
            if (f == null || f.Length < 3) return rx.LastError != 0x100;
            if ((f[1] & 0x01) != 0 || Program.Preview) return true;
            if (rx.WriteRegister(0xFF, 0x00, f[0], (byte)(f[1] | 0x01), f[2]))
            {
                Log.Write("Turned on the receiver's connection reports");
                return true;
            }
            Log.Write(string.Format("Turning on the receiver's connection reports failed (error {0:X2})", rx.LastError));
            return rx.LastError != 0x100;
        }

        void Periodic()
        {
            if (rx == null)
            {
                // Plugging the receiver in also triggers a rescan; this is only a slow safety net.
                if (DateTime.UtcNow >= nextPing) { nextPing = DateTime.UtcNow.AddSeconds(60); DoRescan(); }
                return;
            }
            if (DateTime.UtcNow >= nextRescan) { DoRescan(); return; }
            bool changed = false;
            if (DateTime.UtcNow >= nextPing)
            {
                // Safety net for a missed connection event: look for devices that woke up, and
                // check that awake ones still have the buttons this app took over.
                nextPing = DateTime.UtcNow.AddSeconds(60);
                foreach (var d in devices)
                    if (d.Online ? CheckTaken(d) : Connect(d, true)) changed = true;
            }
            if (DateTime.UtcNow >= nextBattery)
            {
                nextBattery = DateTime.UtcNow.AddMinutes(5);
                foreach (var d in devices) if (d.Online && ReadBattery(d)) changed = true;
            }
            if (DateTime.UtcNow >= nextAppCheck && CheckOtherApp())
            {
                // Another Logitech app started or quit: give back the buttons, or take them again.
                changed = true;
                foreach (var d in devices) ApplyRemaps(d, false);
            }
            if (changed) Publish();
        }

        void OnConnection(byte[] r)
        {
            LogiDevice d = Find(r[1]);
            string wpid = r[6].ToString("X2") + r[5].ToString("X2");
            if (d == null || d.Wpid != wpid) { DoRescan(); return; }   // newly paired in this slot
            bool link = (r[4] & 0x40) == 0;
            if (!link)
            {
                ReleaseHeld(d.Slot);   // a button held down as it went to sleep counts as let go
                if (d.Online) { d.Online = false; Publish(); }
                return;
            }
            Thread.Sleep(200);   // give the device a moment after the link comes up
            bool ok = false;
            for (int attempt = 0; attempt < 3 && !(ok = Connect(d, true)); attempt++) Thread.Sleep(700);
            Log.Write(d.Name + (ok ? " connected again; settings and buttons applied" : " connected again but didn't answer"));
            Publish();
        }

        void OnFeatureEvent(byte[] r)
        {
            LogiDevice d = Find(r[1]);
            if (d == null || !d.Ready) return;
            byte[] data = new byte[16];
            Array.Copy(r, 4, data, 0, Math.Min(16, r.Length - 4));
            byte idx = r[2];
            if ((r[3] & 0xF0) != 0) return;   // only event 0 (battery change, layout change) is of interest
            bool known = true;
            if (idx == d.fBattery) ParseBatteryStatus(d, data);
            else if (idx == d.fUnified) ParseUnified(d, data);
            else if (idx == d.fVoltage) ParseVoltage(d, data);
            else if (idx == d.fPlatform && d.LayoutIds != null) ReadLayout(d);   // keys pressed to switch the layout
            else known = false;
            // It is talking, so it is awake, and the connection event was missed. A device
            // forgets taken-over buttons while asleep, so connect it properly.
            if (!d.Online) { Connect(d, true); known = true; }
            if (known) Publish();
        }

        // Pings the device; when it answers, reads what it supports (once), its current values and
        // battery, then re-applies the user's saved settings.
        bool Connect(LogiDevice d, bool reapply)
        {
            byte[] ping = rx.Call((byte)d.Slot, 0, 1, 0, 0, 0x5A);
            if (ping == null)
            {
                // HID++ 1.0 devices answer the ping with "invalid sub id": online but without features.
                if (rx.LastError == 0x01) { d.Online = true; d.Protocol = 1; return true; }
                d.Online = false;
                return false;
            }
            bool wasOnline = d.Online;
            d.Online = true;
            d.Protocol = ping[0];
            if (d.Protocol < 2) return true;
            if (!d.Ready) ReadFeatures(d);
            if (!d.Ready) return true;
            ReadState(d);
            ReadBattery(d);
            if (reapply || !wasOnline)
            {
                ApplySaved(d);
                ApplyRemaps(d, true);   // a device forgets taken-over buttons when it reconnects
            }
            return true;
        }

        bool sawTimeout;

        byte Index(LogiDevice d, int feature)
        {
            byte[] r = rx.Call((byte)d.Slot, 0, 0, (byte)(feature >> 8), (byte)feature);
            if (r == null && rx.LastError == 0x100) sawTimeout = true;
            return r == null ? (byte)0 : r[0];
        }

        byte[] Call(LogiDevice d, byte index, int function, params byte[] p)
        {
            return rx.Call((byte)d.Slot, index, function, p);
        }

        void ReadFeatures(LogiDevice d)
        {
            sawTimeout = false;
            d.fBattery = Index(d, 0x1000);
            if (d.fBattery == 0) d.fUnified = Index(d, 0x1004);
            if (d.fBattery == 0 && d.fUnified == 0) d.fVoltage = Index(d, 0x1001);

            d.fDpi = Index(d, 0x2201);
            if (d.fDpi != 0)
            {
                byte[] list = Call(d, d.fDpi, 1, 0);
                d.DpiList = list != null ? ParseDpiList(list) : null;
                if (d.DpiList != null && d.DpiList.Length == 0) d.DpiList = null;
            }

            d.fShift = Index(d, 0x2110); d.shiftFeature = 0x2110;
            if (d.fShift == 0) { d.fShift = Index(d, 0x2111); d.shiftFeature = 0x2111; }
            d.HasSmartShift = d.fShift != 0;

            d.fWheel = Index(d, 0x2121);
            if (d.fWheel != 0)
            {
                byte[] caps = Call(d, d.fWheel, 0);
                d.HasInvert = caps != null && (caps[1] & 0x08) != 0;
            }
            d.fThumb = Index(d, 0x2150);
            d.HasThumb = d.fThumb != 0;
            if (d.HasThumb)
            {
                // Resolution in normal use and while taken over: their ratio is the counts per notch.
                byte[] ti = Call(d, d.fThumb, 0);
                int native = ti != null ? (ti[0] << 8) | ti[1] : 0, diverted = ti != null ? (ti[2] << 8) | ti[3] : 0;
                if (native > 0 && diverted >= native) d.ThumbStep = diverted / native;
            }

            d.fFn = Index(d, 0x40A3); d.fnFeature = 0x40A3;
            if (d.fFn == 0) { d.fFn = Index(d, 0x40A2); d.fnFeature = 0x40A2; }
            if (d.fFn == 0) { d.fFn = Index(d, 0x40A0); d.fnFeature = 0x40A0; }
            d.HasFnLock = d.fFn != 0;
            if (d.fnFeature == 0x40A3)
            {
                // This variant addresses the computer's Easy-Switch channel.
                d.fHosts = Index(d, 0x1815);
                byte[] hosts = d.fHosts != 0 ? Call(d, d.fHosts, 0) : null;
                d.host = hosts != null ? hosts[3] : (byte)0xFF;
            }

            d.fKeys = Index(d, 0x4521);
            if (d.fKeys != 0)
            {
                byte[] caps = Call(d, d.fKeys, 0);
                d.KeysSupported = caps != null ? caps[0] & 0x1F : 0;
            }

            d.fPlatform = Index(d, 0x4531);
            ReadLayouts(d);
            d.fReprog = Index(d, 0x1B04);
            ReadControls(d);
            if (sawTimeout) return;   // it went to sleep part-way: read everything again next time
            d.Ready = true;
            Log.Write(string.Format("{0} ({1}): DPI {2}, SmartShift {3}, invert {4}, thumb {5}, Fn {6:X4}, keys {7:X2}, layouts {8}, controls {9}",
                d.Name, d.Wpid, d.DpiList != null, d.HasSmartShift, d.HasInvert, d.HasThumb, d.HasFnLock ? d.fnFeature : 0, d.KeysSupported,
                d.LayoutNames != null ? string.Join("/", d.LayoutNames) : "none",
                d.Controls != null ? string.Join(" ", Array.ConvertAll(d.Controls, c => c.ToString("X2"))) : "none"));
        }

        // The buttons and keys the device lets a program take over (0x1B04 functions 0 and 1:
        // flag 0x20 "divertable"), limited to the ones this app has names and pictures for.
        void ReadControls(LogiDevice d)
        {
            d.Controls = null;
            if (d.fReprog == 0) return;
            byte[] count = Call(d, d.fReprog, 0);
            if (count == null) { if (rx.LastError == 0x100) sawTimeout = true; return; }
            var list = new List<int>();
            for (int i = 0; i < count[0] && i < 32; i++)
            {
                byte[] r = Call(d, d.fReprog, 1, (byte)i);
                if (r == null) { if (rx.LastError == 0x100) sawTimeout = true; return; }
                int cid = (r[0] << 8) | r[1];
                if ((r[4] & 0x20) != 0 && LogiControls.Known(cid)) list.Add(cid);
            }
            if (list.Count > 0) d.Controls = list.ToArray();
        }

        // OS bits in a 0x4531 platform descriptor, in the order names are picked and shown.
        static readonly int[] OsBits = { 0x0100, 0x2000, 0x0400, 0x0800, 0x1000, 0x4000 };
        static readonly string[] OsNames = { "Windows", "Mac", "Linux", "ChromeOS", "Android", "iOS" };

        // The layouts a multi-platform keyboard offers. Function 0 says whether a computer may
        // set the layout (byte 0, bit 1) and how many descriptors there are (byte 2); each
        // descriptor (function 1) gives a platform number and the systems it is for (bytes 2-3).
        void ReadLayouts(LogiDevice d)
        {
            d.LayoutIds = null; d.LayoutNames = null;
            if (d.fPlatform == 0) return;
            byte[] info = Call(d, d.fPlatform, 0);
            if (info == null) { if (rx.LastError == 0x100) sawTimeout = true; return; }
            if ((info[0] & 0x02) == 0) return;
            var systems = new Dictionary<int, int>();   // platform number -> OS bits of all its descriptors
            for (int i = 0; i < info[2] && i < 16; i++)
            {
                byte[] r = Call(d, d.fPlatform, 1, (byte)i);
                if (r == null) { if (rx.LastError == 0x100) sawTimeout = true; return; }
                int bits;
                systems.TryGetValue(r[0], out bits);
                systems[r[0]] = bits | (r[2] << 8) | r[3];
            }
            var ids = new List<int>();
            var names = new List<string>();
            for (int o = 0; o < OsBits.Length; o++)
                foreach (var kv in systems)
                    if ((kv.Value & OsBits[o]) != 0 && !ids.Contains(kv.Key) && !names.Contains(OsNames[o]))
                    {
                        ids.Add(kv.Key);
                        names.Add(OsNames[o]);
                    }
            if (ids.Count < 2) return;
            d.LayoutIds = ids.ToArray();
            d.LayoutNames = names.ToArray();
        }

        // Function 2 with host 0xFF: the layout of the channel the keyboard is using now, which is
        // this computer's. Reply: host, status, platform number, how it was set.
        void ReadLayout(LogiDevice d)
        {
            byte[] r = Call(d, d.fPlatform, 2, 0xFF);
            if (r != null) d.Layout = r[2];
        }

        // Sensor 0's DPI list: 16-bit values; a value 0xE000 | step means "every step up to the next value".
        static int[] ParseDpiList(byte[] r)
        {
            var list = new List<int>();
            for (int i = 1; i + 1 < r.Length; i += 2)
            {
                int v = (r[i] << 8) | r[i + 1];
                if (v == 0) break;
                if ((v >> 13) == 7 && list.Count > 0 && i + 3 < r.Length)
                {
                    int step = v & 0x1FFF, last = (r[i + 2] << 8) | r[i + 3];
                    for (int x = list[list.Count - 1] + step; step > 0 && x <= last && list.Count < 2000; x += step) list.Add(x);
                    i += 2;
                }
                else list.Add(v);
            }
            return list.ToArray();
        }

        void ReadState(LogiDevice d)
        {
            byte[] r;
            if (d.DpiList != null && (r = Call(d, d.fDpi, 2, 0)) != null)
            {
                int dpi = (r[1] << 8) | r[2];
                if (dpi == 0) dpi = (r[3] << 8) | r[4];   // 0 means "the default"
                d.Dpi = dpi;
            }
            if (d.HasSmartShift && (r = Call(d, d.fShift, d.shiftFeature == 0x2111 ? 1 : 0)) != null)
            {
                d.SmartShiftOn = r[1] != 0xFF && r[1] != 0;
                if (d.SmartShiftOn) d.SmartShiftThreshold = r[1];
                else if (r[2] != 0 && r[2] != 0xFF) d.SmartShiftThreshold = r[2];   // the device default
            }
            if (d.fWheel != 0 && (r = Call(d, d.fWheel, 1)) != null)
            {
                d.wheelMode = r[0];
                d.Inverted = (r[0] & 0x04) != 0;
            }
            if (d.HasThumb && (r = Call(d, d.fThumb, 1)) != null)
            {
                d.thumbDivert = r[0];
                d.ThumbInverted = (r[1] & 0x01) != 0;
            }
            if (d.HasFnLock)
            {
                r = d.fnFeature == 0x40A3 ? Call(d, d.fFn, 0, d.host) : Call(d, d.fFn, 0);
                if (r != null) d.FnStandard = (d.fnFeature == 0x40A3 ? r[1] : r[0]) == 0;
            }
            if (d.KeysSupported != 0 && (r = Call(d, d.fKeys, 1)) != null) d.KeysDisabled = r[0] & d.KeysSupported;
            if (d.LayoutIds != null) ReadLayout(d);
        }

        // ---------------- Battery ----------------

        bool ReadBattery(LogiDevice d)
        {
            int before = d.Battery, chargeBefore = d.Charge;
            byte[] r;
            if (d.fBattery != 0 && (r = Call(d, d.fBattery, 0)) != null) ParseBatteryStatus(d, r);
            else if (d.fUnified != 0 && (r = Call(d, d.fUnified, 1)) != null) ParseUnified(d, r);
            else if (d.fVoltage != 0 && (r = Call(d, d.fVoltage, 0)) != null) ParseVoltage(d, r);
            return d.Battery != before || d.Charge != chargeBefore;
        }

        static void ParseBatteryStatus(LogiDevice d, byte[] r)
        {
            // level %, next level %, status: 0 discharging, 1 charging, 2 almost full, 3 full, 4 slow charge.
            // The level is a step, and the device tells us again when it falls to the next one, so the
            // charge lies between the two. Steps 5% apart or closer count as exact.
            if (r[0] > 0)
            {
                d.Battery = Math.Min(100, (int)r[0]);
                d.BatteryFloor = r[1] < r[0] && r[0] - r[1] > 5 ? r[1] : -1;
            }
            d.Charge = r[2] == 3 ? 2 : (r[2] == 1 || r[2] == 2 || r[2] == 4) ? 1 : 0;
        }

        static void ParseUnified(LogiDevice d, byte[] r)
        {
            // state of charge %, level flags (8 full, 4 good, 2 low, 1 critical), charging status
            if (r[0] > 0) { d.Battery = Math.Min(100, (int)r[0]); d.BatteryFloor = -1; }
            else if ((r[1] & 0x0F) != 0)
            {
                // No percentage, only a level: show it as a range.
                d.Battery = (r[1] & 8) != 0 ? 100 : (r[1] & 4) != 0 ? 50 : (r[1] & 2) != 0 ? 20 : 5;
                d.BatteryFloor = (r[1] & 8) != 0 ? 50 : (r[1] & 4) != 0 ? 20 : (r[1] & 2) != 0 ? 5 : 0;
            }
            d.Charge = r[2] == 3 ? 2 : (r[2] == 1 || r[2] == 2) ? 1 : 0;
        }

        static readonly int[,] VoltageCurve = { { 4186, 100 }, { 4067, 90 }, { 3989, 80 }, { 3922, 70 }, { 3859, 60 }, { 3811, 50 },
            { 3778, 40 }, { 3751, 30 }, { 3717, 20 }, { 3671, 10 }, { 3646, 5 }, { 3579, 2 }, { 3500, 0 } };

        static void ParseVoltage(LogiDevice d, byte[] r)
        {
            int mv = (r[0] << 8) | r[1];
            int pct = 0;
            if (mv >= VoltageCurve[0, 0]) pct = 100;
            else
                for (int i = 1; i < VoltageCurve.GetLength(0); i++)
                    if (mv >= VoltageCurve[i, 0])
                    {
                        int v0 = VoltageCurve[i, 0], v1 = VoltageCurve[i - 1, 0], p0 = VoltageCurve[i, 1], p1 = VoltageCurve[i - 1, 1];
                        pct = p0 + (p1 - p0) * (mv - v0) / (v1 - v0);
                        break;
                    }
            if (mv > 0) { d.Battery = pct; d.BatteryFloor = -1; }   // an estimate, but a smooth one
            d.Charge = (r[2] & 0x80) == 0 ? 0 : (r[2] & 0x03) == 2 ? 2 : 1;
        }

        // ---------------- Settings ----------------

        // Applies a value to the device model only (no device traffic).
        static void SetModel(LogiDevice d, string key, int v)
        {
            switch (key)
            {
                case KDpi: d.Dpi = v; break;
                case KShift: d.SmartShiftOn = v != 0; break;
                case KThreshold: d.SmartShiftThreshold = Math.Max(1, Math.Min(254, v)); break;
                case KInvert: d.Inverted = v != 0; break;
                case KThumb: d.ThumbInverted = v != 0; break;
                case KFnStandard: d.FnStandard = v != 0; break;
                case KKeysOff: d.KeysDisabled = v & d.KeysSupported; break;
                case KLayout: if (d.LayoutIds != null && Array.IndexOf(d.LayoutIds, v) >= 0) d.Layout = v; break;
            }
        }

        static int GetModel(LogiDevice d, string key)
        {
            switch (key)
            {
                case KDpi: return d.Dpi;
                case KShift: return d.SmartShiftOn ? 1 : 0;
                case KThreshold: return d.SmartShiftThreshold;
                case KInvert: return d.Inverted ? 1 : 0;
                case KThumb: return d.ThumbInverted ? 1 : 0;
                case KFnStandard: return d.FnStandard ? 1 : 0;
                case KKeysOff: return d.KeysDisabled;
                case KLayout: return d.Layout;
            }
            return 0;
        }

        static bool Supports(LogiDevice d, string key)
        {
            switch (key)
            {
                case KDpi: return d.DpiList != null;
                case KShift: case KThreshold: return d.HasSmartShift;
                case KInvert: return d.HasInvert;
                case KThumb: return d.HasThumb;
                case KFnStandard: return d.HasFnLock;
                case KKeysOff: return d.KeysSupported != 0;
                case KLayout: return d.LayoutIds != null;
            }
            return false;
        }

        void Flush()
        {
            Dictionary<string, int> work;
            lock (jobs) flushQueued = false;
            lock (pendingWrites) { work = new Dictionary<string, int>(pendingWrites); pendingWrites.Clear(); }
            foreach (var kv in work)
            {
                int bar = kv.Key.IndexOf('|');
                LogiDevice d = Find(int.Parse(kv.Key.Substring(0, bar)));
                string key = kv.Key.Substring(bar + 1);
                if (d == null) continue;
                SetModel(d, key, kv.Value);
                // A sleeping device gets the value when it reconnects (see ApplySaved).
                if (d.Online && d.Ready && rx != null) Send(d, key);
            }
            Publish();
        }

        // Re-applies the saved values that differ from what the device reports.
        void ApplySaved(LogiDevice d)
        {
            var saved = new Dictionary<string, int>();
            string prefix = d.Wpid + ".";
            lock (S.LogiValues)
                foreach (var kv in S.LogiValues)
                {
                    int v;
                    if (kv.Key.StartsWith(prefix) && int.TryParse(kv.Value, out v)) saved[kv.Key.Substring(prefix.Length)] = v;
                }
            int shiftBefore = ShiftByte(d);
            foreach (var kv in saved)
            {
                if (kv.Key == KLayout || !Supports(d, kv.Key) || GetModel(d, kv.Key) == kv.Value) continue;
                SetModel(d, kv.Key, kv.Value);
                if (kv.Key == KShift || kv.Key == KThreshold) continue;   // one write covers both, below
                Send(d, kv.Key);
                Log.Write("Re-applied " + d.Name + " " + kv.Key + " = " + kv.Value);
            }
            // While SmartShift is off the device keeps no threshold, so a saved threshold alone
            // never needs a write.
            if (d.HasSmartShift && ShiftByte(d) != shiftBefore) { Send(d, KShift); Log.Write("Re-applied " + d.Name + " SmartShift"); }

            // The layout follows the user's choice, or Windows when there is none: a keyboard used
            // with a Mac can come back set up for Mac keys.
            if (d.LayoutIds != null)
            {
                int want;
                if (!saved.TryGetValue(KLayout, out want) || Array.IndexOf(d.LayoutIds, want) < 0) want = d.WindowsLayout;
                if (want >= 0 && d.Layout != want)
                {
                    d.Layout = want;
                    Send(d, KLayout);
                    Log.Write("Set " + d.Name + " to the " + d.LayoutNames[Array.IndexOf(d.LayoutIds, want)] + " layout");
                }
            }
        }

        // The SmartShift value the device holds: the threshold, or 0xFF when SmartShift is off.
        static int ShiftByte(LogiDevice d) { return d.SmartShiftOn ? Math.Max(1, Math.Min(254, d.SmartShiftThreshold)) : 0xFF; }

        // The only place that writes to a device. In preview mode nothing is sent.
        void Send(LogiDevice d, string key)
        {
            if (Program.Preview) return;
            byte[] r = null;
            switch (key)
            {
                case KDpi:
                    r = Call(d, d.fDpi, 3, 0, (byte)(d.Dpi >> 8), (byte)d.Dpi);
                    break;
                case KShift:
                case KThreshold:
                    // Mode byte 0 keeps the wheel's current mode (the button under the wheel changes it).
                    // A threshold of 0xFF keeps the ratchet engaged: SmartShift off.
                    byte auto = d.SmartShiftOn ? (byte)Math.Max(1, Math.Min(254, d.SmartShiftThreshold)) : (byte)0xFF;
                    r = Call(d, d.fShift, d.shiftFeature == 0x2111 ? 2 : 1, 0, auto);
                    break;
                case KInvert:
                    // Keep the other bits (HID++ diversion, resolution) as the device reported them.
                    byte mode = (byte)((d.wheelMode & ~0x04) | (d.Inverted ? 0x04 : 0));
                    r = Call(d, d.fWheel, 2, mode);
                    if (r != null) d.wheelMode = mode;
                    break;
                case KThumb:
                    r = Call(d, d.fThumb, 2, d.thumbDivert, (byte)(d.ThumbInverted ? 1 : 0));
                    break;
                case KFnStandard:
                    byte state = (byte)(d.FnStandard ? 0 : 1);
                    r = d.fnFeature == 0x40A3 ? Call(d, d.fFn, 1, d.host, state) : Call(d, d.fFn, 1, state);
                    break;
                case KKeysOff:
                    r = Call(d, d.fKeys, 2, (byte)(d.KeysDisabled & d.KeysSupported));
                    break;
                case KLayout:
                    // Host 0xFF: the channel the keyboard is using now, which is this computer's.
                    if (d.Layout >= 0) r = Call(d, d.fPlatform, 3, 0xFF, (byte)d.Layout);
                    break;
            }
            if (r == null)
            {
                Log.Write(string.Format("{0}: setting {1} failed (error {2:X2})", d.Name, key, rx.LastError));
                if (rx.LastError == 0x100 || rx.LastError == 0x09 || rx.LastError == 0x04) d.Online = false;
                else ReadState(d);   // the device refused: show what it really has
            }
        }

        // ---------------- Buttons and keys ----------------

        // The saved action for a button, key or the thumb wheel; "" when it does its own job.
        public string GetAction(string wpid, string key)
        {
            string v;
            lock (S.LogiValues) return S.LogiValues.TryGetValue(wpid + "." + key, out v) ? v : "";
        }

        // Saves what a button, key or the thumb wheel does ("" gives it its own job back), then
        // takes it over or gives it back.
        public void SetAction(LogiDevice d, string key, string action)
        {
            lock (S.LogiValues)
            {
                if (string.IsNullOrEmpty(action)) S.LogiValues.Remove(d.Wpid + "." + key);
                else S.LogiValues[d.Wpid + "." + key] = action;
            }
            string wpid = d.Wpid;
            Enqueue(delegate { foreach (var x in devices) if (x.Wpid == wpid) ApplyRemaps(x, false); });
        }

        // Takes over the buttons and keys that have an action and gives back the rest. In preview,
        // or while another Logitech app runs, nothing is taken, and what this app took is given
        // back. force: take over again what was taken before (after a reconnect the device has
        // forgotten it).
        void ApplyRemaps(LogiDevice d, bool force)
        {
            if (rx == null || !d.Online || !d.Ready) return;
            bool allowed = !Program.Preview && otherApp == null;
            HashSet<int> mine;
            if (!taken.TryGetValue(d.Slot, out mine)) taken[d.Slot] = mine = new HashSet<int>();
            if (d.Controls != null)
                foreach (int cid in d.Controls)
                {
                    bool want = allowed && GetAction(d.Wpid, ButtonKey(cid)) != "";
                    if (want && (force || !mine.Contains(cid)))
                    {
                        if (Divert(d, cid, true)) mine.Add(cid);
                    }
                    else if (!want && mine.Contains(cid))
                    {
                        Divert(d, cid, false);
                        mine.Remove(cid);
                    }
                    else if (!want && allowed && !d.checkedTaken)
                    {
                        // Once per run: a copy of this app that crashed can leave a button taken
                        // over, and then it does nothing. Give it back.
                        byte[] r = Call(d, d.fReprog, 2, (byte)(cid >> 8), (byte)cid);
                        if (r != null && (r[2] & 0x01) != 0 && Divert(d, cid, false))
                            Log.Write(string.Format("{0}: gave back control {1:X4}, which was left taken over", d.Name, cid));
                    }
                }
            if (d.HasThumb)
            {
                bool want = allowed && GetAction(d.Wpid, KThumbWheel) != "";
                bool mineT = thumbTaken.Contains(d.Slot);
                if (want && (force || !mineT))
                {
                    if (SetThumbReporting(d, 1)) thumbTaken.Add(d.Slot);
                }
                else if (!want && (mineT || (allowed && !d.checkedTaken && d.thumbDivert != 0)))
                {
                    SetThumbReporting(d, 0);
                    thumbTaken.Remove(d.Slot);
                }
            }
            if (allowed) d.checkedTaken = true;
            UpdateLive(d);
        }

        // Once a minute, for an awake device: reads whether one button this app took over is
        // still taken (or the thumb wheel). A device that slept and woke up without a connection
        // report has forgotten them; it is then connected again, which takes them back. If it
        // doesn't answer, it is asleep, and the next ping or report connects it. Returns true
        // when something changed.
        bool CheckTaken(LogiDevice d)
        {
            if (!d.Ready || Program.Preview || otherApp != null) return false;
            HashSet<int> mine;
            byte[] r;
            bool kept;
            if (taken.TryGetValue(d.Slot, out mine) && mine.Count > 0)
            {
                int cid = 0;
                foreach (int c in mine) { cid = c; break; }
                r = Call(d, d.fReprog, 2, (byte)(cid >> 8), (byte)cid);
                kept = r != null && (r[2] & 0x01) != 0;
            }
            else if (thumbTaken.Contains(d.Slot))
            {
                r = Call(d, d.fThumb, 1);
                kept = r != null && r[0] != 0;
            }
            else return false;
            if (kept) return false;
            if (r != null) Log.Write(d.Name + " had forgotten the buttons taken over. Taking them again.");
            ReleaseHeld(d.Slot);
            Connect(d, true);
            return true;
        }

        // 0x1B04 setCidReporting: take over (0x03) or give back (0x02). Never "persistently"
        // (0x0C), so restarting the device always brings its buttons back.
        bool Divert(LogiDevice d, int cid, bool on)
        {
            if (Program.Preview || d.fReprog == 0) return false;
            byte[] r = Call(d, d.fReprog, 3, (byte)(cid >> 8), (byte)cid, (byte)(on ? 0x03 : 0x02), 0, 0);
            if (r == null)
                Log.Write(string.Format("{0}: {1} control {2:X4} failed (error {3:X2})", d.Name, on ? "taking over" : "giving back", cid, rx.LastError));
            return r != null;
        }

        // 0x2150 setThumbwheelReporting: 1 sends turns to this app, 0 scrolls sideways as usual.
        bool SetThumbReporting(LogiDevice d, byte divert)
        {
            if (Program.Preview) return false;
            byte[] r = Call(d, d.fThumb, 2, divert, (byte)(d.ThumbInverted ? 1 : 0));
            if (r != null) d.thumbDivert = divert;
            else Log.Write(string.Format("{0}: thumb wheel reporting {1} failed (error {2:X2})", d.Name, divert, rx.LastError));
            return r != null;
        }

        void UpdateLive(LogiDevice d)
        {
            HashSet<int> mine;
            taken.TryGetValue(d.Slot, out mine);
            live[d.Slot] = new Live
            {
                Wpid = d.Wpid, Reprog = d.fReprog, Thumb = d.fThumb, ThumbStep = d.ThumbStep,
                Taken = mine != null ? new List<int>(mine).ToArray() : new int[0],
                ThumbTaken = thumbTaken.Contains(d.Slot),
            };
        }

        // A device left this slot.
        void Forget(int slot)
        {
            taken.Remove(slot);
            thumbTaken.Remove(slot);
            LetGo(slot);
        }

        // Stops reading a slot's buttons; any it reported held down count as let go.
        void LetGo(int slot)
        {
            ReleaseHeld(slot);
            live[slot] = null;
        }

        // Any buttons of this slot that are held down count as let go.
        void ReleaseHeld(int slot)
        {
            Live l = live[slot];
            var h = ButtonsChanged;
            if (l != null && h != null) h(l.Wpid, new int[0]);
        }

        // On exit: hands back everything this app took over, so the buttons work normally at once.
        void GiveBackAll()
        {
            for (int i = 0; i < live.Length; i++) LetGo(i);
            if (rx == null) return;
            foreach (var d in devices)
            {
                if (!d.Online) continue;
                HashSet<int> mine;
                if (taken.TryGetValue(d.Slot, out mine))
                    foreach (int cid in mine)
                        if (!Divert(d, cid, false) && rx.LastError == 0x100) break;   // asleep: it resets on its own
                if (thumbTaken.Contains(d.Slot)) SetThumbReporting(d, 0);
            }
            taken.Clear();
            thumbTaken.Clear();
        }

        public void Dispose()
        {
            stopping = true;
            lock (jobs) Monitor.PulseAll(jobs);
            worker.Join(5000);   // time to give the buttons back
        }
    }

    // The buttons and keys the app can take over: their names and what they do normally.
    // Control ids come from the device (0x1B04); others are left alone.
    static class LogiControls
    {
        // Stands for the thumb wheel, which has its own feature (0x2150) instead of a control id.
        public const int ThumbWheel = 0x10000;

        static readonly Dictionary<int, string[]> info = new Dictionary<int, string[]>
        {
            // MX Master mice
            { 0x52, new[] { "Middle button", "Middle click" } },
            { 0x53, new[] { "Back button", "Back" } },
            { 0x56, new[] { "Forward button", "Forward" } },
            { 0xC3, new[] { "Gesture button", null } },
            { 0xC4, new[] { "Wheel mode button", "Switch wheel mode" } },
            // ERGO K860: the media functions of F1 to F12, print screen, and three keys above the number pad
            { 0xC7, new[] { "F1", "Brightness down" } },
            { 0xC8, new[] { "F2", "Brightness up" } },
            { 0xE0, new[] { "F3", "Task View" } },
            { 0x100, new[] { "F4", "Switch apps" } },
            { 0x6E, new[] { "F5", "Show desktop" } },
            { 0xD4, new[] { "F6", "Search" } },
            { 0xE4, new[] { "F7", "Previous track" } },
            { 0xE5, new[] { "F8", "Play or pause" } },
            { 0xE6, new[] { "F9", "Next track" } },
            { 0xE7, new[] { "F10", "Mute" } },
            { 0xE8, new[] { "F11", "Volume down" } },
            { 0xE9, new[] { "F12", "Volume up" } },
            { 0x0A, new[] { "Calculator key", "Calculator" } },
            { 0xBF, new[] { "Print screen key", "Screenshot" } },
            { 0xEA, new[] { "Menu key", "Right-click menu" } },
            { 0x6F, new[] { "Lock key", "Lock the PC" } },
        };

        public static bool Known(int cid) { return info.ContainsKey(cid); }

        public static string Name(int id)
        {
            string[] v;
            if (id == ThumbWheel) return "Thumb wheel";
            return info.TryGetValue(id, out v) ? v[0] : "Control " + id.ToString("X4");
        }

        // What it does when nothing is changed, or null when that isn't known.
        public static string Normal(int id)
        {
            string[] v;
            if (id == ThumbWheel) return "Scroll sideways";
            return info.TryGetValue(id, out v) ? v[1] : null;
        }

        public static bool IsMouseButton(int cid) { return cid == 0x52 || cid == 0x53 || cid == 0x56 || cid == 0xC3 || cid == 0xC4; }
    }
}
