using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Illogic
{
    // Logitech HID++ over a Unifying receiver (no Logi Options+ needed).
    //
    // Windows splits the receiver's HID++ interface (MI_02, vendor usage page 0xFF00) into
    // collections: short reports (id 0x10, 7 bytes) and long reports (id 0x11, 20 bytes). Requests
    // go out on whichever fits; replies and notifications can come back on either, so both are read.
    //
    // Only a small, known set of requests is ever sent: register reads to the receiver, one
    // register write that turns on its connection reports (register 0x00, kept only until it is
    // unplugged), and feature calls to the paired devices. No firmware, DFU or pairing commands
    // exist here.
    class HidppReceiver : IDisposable
    {
        public const byte SwId = 0x0E;       // our software id; replies echo it, notifications carry 0
        const int Timeout = 1500;            // ms; a sleeping device is reported by the receiver much sooner

        static readonly string[] ReceiverPids = { "pid_c52b", "pid_c532" };   // Unifying receivers

        readonly HidPipe shortPipe, longPipe;
        readonly object callLock = new object();
        readonly object pendLock = new object();
        Func<byte[], int> pending;            // matcher for the request in flight: 1 = reply, -1 = error reply
        byte[] reply;
        readonly AutoResetEvent replied = new AutoResetEvent(false);
        volatile bool lost;

        public string Path;
        public int LastError;                 // HID++ error code of the last failed call, 0x100 = timeout, 0x200 = write failed

        // Unsolicited reports (connections, battery events). Raised on a reader thread: hand the
        // work to another thread, never call back into the receiver from here.
        public event Action<byte[]> Notification;
        public event Action Lost;

        HidppReceiver(string path, string shortPath, string longPath)
        {
            Path = path;
            shortPipe = new HidPipe(shortPath, OnReport, OnLost);
            try { longPipe = new HidPipe(longPath, OnReport, OnLost); }
            catch { shortPipe.Dispose(); throw; }   // don't leave its handle and reader thread behind
        }

        public bool IsLost { get { return lost; } }

        public static HidppReceiver Open()
        {
            var groups = new Dictionary<string, string[]>();
            foreach (string p in HidPipe.Paths())
            {
                string l = p.ToLowerInvariant();
                if (!l.Contains("vid_046d") || !l.Contains("&mi_02")) continue;
                if (!Array.Exists(ReceiverPids, pid => l.Contains(pid))) continue;
                HidNative.HIDP_CAPS caps;
                if (!HidPipe.Caps(p, out caps) || caps.UsagePage != 0xFF00) continue;
                int col = l.IndexOf("&col");
                string key = col > 0 ? l.Substring(0, col) : l;
                string[] pair;
                if (!groups.TryGetValue(key, out pair)) groups[key] = pair = new string[2];
                if (caps.Usage == 1 && caps.OutputReportByteLength >= 7) pair[0] = p;
                if (caps.Usage == 2 && caps.OutputReportByteLength >= 20) pair[1] = p;
            }
            foreach (var kv in groups)
            {
                if (kv.Value[0] == null || kv.Value[1] == null) continue;
                try { return new HidppReceiver(kv.Key, kv.Value[0], kv.Value[1]); }
                catch (Exception ex) { Log.Write("HID++ receiver open failed: " + ex.Message); }
            }
            return null;
        }

        void OnReport(byte[] r)
        {
            if (r.Length < 4 || (r[0] != 0x10 && r[0] != 0x11)) return;
            lock (pendLock)
            {
                if (pending != null)
                {
                    int m = pending(r);
                    if (m != 0)
                    {
                        pending = null;
                        reply = m > 0 ? r : null;
                        if (m < 0) LastError = r[5];   // error code sits at the same place in both formats
                        replied.Set();
                        return;
                    }
                }
            }
            var n = Notification;
            if (n != null) n(r);
        }

        void OnLost()
        {
            if (lost) return;
            lost = true;
            lock (pendLock) { if (pending != null) { pending = null; reply = null; LastError = 0x200; replied.Set(); } }
            var l = Lost;
            if (l != null) l();
        }

        // Development aid: when set, receives every request and its reply.
        public static Action<string> Trace = null;

        static string Hex(byte[] b, int n)
        {
            if (b == null) return "-";
            return BitConverter.ToString(b, 0, Math.Min(n, b.Length)).Replace("-", " ");
        }

        byte[] Send(HidPipe pipe, byte[] msg, Func<byte[], int> match)
        {
            byte[] r = SendCore(pipe, msg, match);
            var t = Trace;
            if (t != null) t("> " + Hex(msg, 10) + "   < " + (r != null ? Hex(r, 10) : "null, error " + LastError.ToString("X2")));
            return r;
        }

        byte[] SendCore(HidPipe pipe, byte[] msg, Func<byte[], int> match)
        {
            lock (callLock)
            {
                if (lost) { LastError = 0x200; return null; }
                LastError = 0;
                lock (pendLock) { pending = match; reply = null; replied.Reset(); }
                if (!pipe.Write(msg))
                {
                    lock (pendLock) pending = null;
                    LastError = 0x200;
                    return null;
                }
                if (!replied.WaitOne(Timeout))
                {
                    lock (pendLock) pending = null;
                    LastError = 0x100;
                    return null;
                }
                return reply;
            }
        }

        // HID++ 1.0 register read: reg 0x00-0xFF is a short register, 0x2xx a long one.
        // Returns the bytes after the register address.
        public byte[] ReadRegister(byte dev, int reg, params byte[] p)
        {
            byte sub = (byte)((reg & 0x200) != 0 ? 0x83 : 0x81), addr = (byte)reg;
            byte[] msg = new byte[7];
            msg[0] = 0x10; msg[1] = dev; msg[2] = sub; msg[3] = addr;
            Array.Copy(p, 0, msg, 4, Math.Min(3, p.Length));
            bool matchParam = sub == 0x83 && p.Length > 0;
            byte[] r = Send(shortPipe, msg, delegate (byte[] x)
            {
                if (x[1] != dev) return 0;
                if (x[0] == 0x10 && x[2] == 0x8F && x[3] == sub && x[4] == addr) return -1;
                if (x[2] == sub && x[3] == addr && (!matchParam || x[4] == p[0])) return 1;
                return 0;
            });
            if (r == null) return null;
            byte[] data = new byte[r.Length - 4];
            Array.Copy(r, 4, data, 0, data.Length);
            return data;
        }

        // HID++ 1.0 short register write (0x00-0xFF), three value bytes. Used only for the
        // receiver's notification flags (register 0x00).
        public bool WriteRegister(byte dev, byte reg, byte b0, byte b1, byte b2)
        {
            byte[] msg = { 0x10, dev, 0x80, reg, b0, b1, b2 };
            return Send(shortPipe, msg, delegate (byte[] x)
            {
                if (x[1] != dev) return 0;
                if (x[0] == 0x10 && x[2] == 0x8F && x[3] == 0x80 && x[4] == reg) return -1;
                if (x[2] == 0x80 && x[3] == reg) return 1;
                return 0;
            }) != null;
        }

        // HID++ 2.0 feature call. Returns the 16 reply parameter bytes, or null (see LastError).
        public byte[] Call(byte dev, byte index, int function, params byte[] p)
        {
            byte fn = (byte)((function << 4) | SwId);
            byte[] msg = new byte[20];
            msg[0] = 0x11; msg[1] = dev; msg[2] = index; msg[3] = fn;
            Array.Copy(p, 0, msg, 4, Math.Min(16, p.Length));
            byte[] r = Send(longPipe, msg, delegate (byte[] x)
            {
                if (x[1] != dev) return 0;
                if (x[0] == 0x10 && x[2] == 0x8F && x[3] == index && x[4] == fn) return -1;   // receiver: device unreachable
                if (x[0] == 0x11 && x[2] == 0xFF && x[3] == index && x[4] == fn) return -1;   // device: feature error
                if (x[0] == 0x11 && x[2] == index && x[3] == fn) return 1;
                return 0;
            });
            if (r == null) return null;
            byte[] data = new byte[16];
            Array.Copy(r, 4, data, 0, Math.Min(16, r.Length - 4));
            return data;
        }

        public void Dispose()
        {
            lost = true;
            shortPipe.Dispose();
            longPipe.Dispose();
            replied.Dispose();   // both readers have stopped, so nothing sets it now
        }
    }

    // One HID collection opened for overlapped I/O, with a thread that reads its input reports.
    class HidPipe : IDisposable
    {
        readonly SafeFileHandle h;
        readonly int inLen, outLen;
        readonly ManualResetEvent stop = new ManualResetEvent(false);
        readonly Thread reader;
        readonly Action<byte[]> onReport;
        readonly Action onLost;
        readonly object writeLock = new object();

        public HidPipe(string path, Action<byte[]> onReport, Action onLost)
        {
            this.onReport = onReport; this.onLost = onLost;
            h = HidNative.CreateFile(path, HidNative.GENERIC_READ | HidNative.GENERIC_WRITE,
                HidNative.FILE_SHARE_READ | HidNative.FILE_SHARE_WRITE, IntPtr.Zero, HidNative.OPEN_EXISTING, HidIo.FILE_FLAG_OVERLAPPED, IntPtr.Zero);
            if (h.IsInvalid) { int err = Marshal.GetLastWin32Error(); h.Dispose(); throw new Exception("CreateFile error " + err); }
            HidNative.HIDP_CAPS caps;
            IntPtr pd;
            if (!HidNative.HidD_GetPreparsedData(h, out pd)) { h.Dispose(); throw new Exception("no HID caps"); }
            HidNative.HidP_GetCaps(pd, out caps);
            HidNative.HidD_FreePreparsedData(pd);
            inLen = caps.InputReportByteLength; outLen = caps.OutputReportByteLength;
            reader = new Thread(ReadLoop) { IsBackground = true, Name = "HID++ reader" };
            reader.Start();
        }

        // OVERLAPPED: Internal, InternalHigh (pointer size each), Offset + OffsetHigh (8 bytes), hEvent.
        static int EventOffset { get { return 2 * IntPtr.Size + 8; } }
        static int OvSize { get { return EventOffset + IntPtr.Size; } }

        static IntPtr NewOverlapped(ManualResetEvent ev)
        {
            IntPtr ov = Marshal.AllocHGlobal(OvSize);
            for (int i = 0; i < OvSize; i++) Marshal.WriteByte(ov, i, 0);
            Marshal.WriteIntPtr(ov, EventOffset, ev.SafeWaitHandle.DangerousGetHandle());
            return ov;
        }

        void ReadLoop()
        {
            var ev = new ManualResetEvent(false);
            IntPtr buf = Marshal.AllocHGlobal(Math.Max(1, inLen));
            IntPtr ov = IntPtr.Zero;
            bool failed = false;
            try
            {
                var waits = new WaitHandle[] { ev, stop };
                while (true)
                {
                    ev.Reset();
                    if (ov != IntPtr.Zero) Marshal.FreeHGlobal(ov);
                    ov = NewOverlapped(ev);
                    if (!HidIo.ReadFile(h, buf, inLen, IntPtr.Zero, ov) && Marshal.GetLastWin32Error() != HidIo.ERROR_IO_PENDING)
                    {
                        failed = true; return;
                    }
                    int n;
                    if (WaitHandle.WaitAny(waits) == 1)
                    {
                        HidIo.CancelIoEx(h, ov);
                        HidIo.GetOverlappedResult(h, ov, out n, true);
                        return;
                    }
                    if (!HidIo.GetOverlappedResult(h, ov, out n, false)) { failed = true; return; }
                    if (n <= 0) continue;
                    byte[] r = new byte[n];
                    Marshal.Copy(buf, r, 0, n);
                    try { onReport(r); }
                    catch (Exception ex) { Log.Write("HID++ report handler: " + ex.Message); }
                }
            }
            finally
            {
                if (ov != IntPtr.Zero) Marshal.FreeHGlobal(ov);
                Marshal.FreeHGlobal(buf);
                ev.Dispose();
                if (failed && !stop.WaitOne(0)) onLost();   // unplugged
            }
        }

        public bool Write(byte[] msg)
        {
            lock (writeLock)
            {
                byte[] full = new byte[outLen];
                Array.Copy(msg, full, Math.Min(msg.Length, outLen));
                var ev = new ManualResetEvent(false);
                IntPtr ov = NewOverlapped(ev), buf = Marshal.AllocHGlobal(outLen);
                try
                {
                    Marshal.Copy(full, 0, buf, outLen);
                    int n;
                    if (!HidIo.WriteFile(h, buf, outLen, IntPtr.Zero, ov))
                    {
                        if (Marshal.GetLastWin32Error() != HidIo.ERROR_IO_PENDING) return false;
                        if (!ev.WaitOne(1000))
                        {
                            HidIo.CancelIoEx(h, ov);
                            HidIo.GetOverlappedResult(h, ov, out n, true);
                            return false;
                        }
                    }
                    return HidIo.GetOverlappedResult(h, ov, out n, false) && n > 0;
                }
                finally { Marshal.FreeHGlobal(ov); Marshal.FreeHGlobal(buf); ev.Dispose(); }
            }
        }

        public void Dispose()
        {
            stop.Set();
            bool ended = Thread.CurrentThread != reader && reader.Join(1000);
            h.Dispose();
            if (ended) stop.Dispose();
        }

        // Every HID device interface path present on the system.
        public static List<string> Paths()
        {
            var result = new List<string>();
            Guid hidGuid;
            HidNative.HidD_GetHidGuid(out hidGuid);
            IntPtr set = HidNative.SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero, HidNative.DIGCF_PRESENT | HidNative.DIGCF_DEVICEINTERFACE);
            if (set == IntPtr.Zero || set == new IntPtr(-1)) return result;
            try
            {
                for (int i = 0; ; i++)
                {
                    var data = new HidNative.SP_DEVICE_INTERFACE_DATA();
                    data.cbSize = Marshal.SizeOf(typeof(HidNative.SP_DEVICE_INTERFACE_DATA));
                    if (!HidNative.SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, i, ref data)) break;
                    int required;
                    HidNative.SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out required, IntPtr.Zero);
                    if (required <= 0) continue;
                    IntPtr detail = Marshal.AllocHGlobal(required);
                    try
                    {
                        Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                        if (HidNative.SetupDiGetDeviceInterfaceDetail(set, ref data, detail, required, out required, IntPtr.Zero))
                            result.Add(Marshal.PtrToStringUni(new IntPtr(detail.ToInt64() + 4)));
                    }
                    finally { Marshal.FreeHGlobal(detail); }
                }
            }
            finally { HidNative.SetupDiDestroyDeviceInfoList(set); }
            result.Sort(StringComparer.OrdinalIgnoreCase);
            return result;
        }

        // Reads a collection's capabilities without asking for read or write access, which also
        // works for collections Windows keeps for itself (mouse, keyboard).
        public static bool Caps(string path, out HidNative.HIDP_CAPS caps)
        {
            caps = new HidNative.HIDP_CAPS();
            using (SafeFileHandle h = HidNative.CreateFile(path, 0, HidNative.FILE_SHARE_READ | HidNative.FILE_SHARE_WRITE, IntPtr.Zero, HidNative.OPEN_EXISTING, 0, IntPtr.Zero))
            {
                if (h.IsInvalid) return false;
                IntPtr pd;
                if (!HidNative.HidD_GetPreparsedData(h, out pd)) return false;
                HidNative.HidP_GetCaps(pd, out caps);
                HidNative.HidD_FreePreparsedData(pd);
                return true;
            }
        }
    }

    static class HidIo
    {
        public const uint FILE_FLAG_OVERLAPPED = 0x40000000;
        public const int ERROR_IO_PENDING = 997;

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool ReadFile(SafeFileHandle h, IntPtr buf, int len, IntPtr read, IntPtr overlapped);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool WriteFile(SafeFileHandle h, IntPtr buf, int len, IntPtr written, IntPtr overlapped);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetOverlappedResult(SafeFileHandle h, IntPtr overlapped, out int transferred, bool wait);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CancelIoEx(SafeFileHandle h, IntPtr overlapped);
    }
}
