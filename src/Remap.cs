using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace Illogic
{
    // A built-in command a button or key can run instead of its own job.
    sealed class Command
    {
        public readonly string Id, Group, Label;
        public readonly int[] Keys;   // a key combination to press, or null
        public readonly int Mouse;    // a mouse button to press: 1 middle, 2 back, 3 forward; 0 none
        // The keys are pressed and let go at once, when the button goes down, instead of being
        // held with it. Task View closes when its keys are let go, so it has to be a tap to stay
        // open; the next click closes it.
        public readonly bool Tap;

        public Command(string id, string group, string label, int[] keys, int mouse, bool tap = false)
        {
            Id = id; Group = group; Label = label; Keys = keys; Mouse = mouse; Tap = tap;
        }

        public const string GroupMouse = "Mouse", GroupEdit = "Edit", GroupWindows = "Windows", GroupMedia = "Media", GroupApp = Program.Name;
        public static readonly string[] Groups = { GroupMouse, GroupEdit, GroupWindows, GroupMedia, GroupApp };

        // Commands without keys or a mouse button are run by the remapper itself ("lock") or by
        // the tray app (the Illogic group).
        public static readonly Command[] All =
        {
            new Command("middle", GroupMouse, "Middle click", null, 1),
            new Command("back", GroupMouse, "Back", null, 2),
            new Command("forward", GroupMouse, "Forward", null, 3),

            new Command("copy", GroupEdit, "Copy", new[] { 0x11, 0x43 }, 0),
            new Command("cut", GroupEdit, "Cut", new[] { 0x11, 0x58 }, 0),
            new Command("paste", GroupEdit, "Paste", new[] { 0x11, 0x56 }, 0),
            new Command("undo", GroupEdit, "Undo", new[] { 0x11, 0x5A }, 0),
            new Command("redo", GroupEdit, "Redo", new[] { 0x11, 0x59 }, 0),
            new Command("selectall", GroupEdit, "Select all", new[] { 0x11, 0x41 }, 0),

            new Command("taskview", GroupWindows, "Task View", new[] { 0x5B, 0x09 }, 0, true),
            new Command("desktop", GroupWindows, "Show desktop", new[] { 0x5B, 0x44 }, 0),
            new Command("desknext", GroupWindows, "Next desktop", new[] { 0x5B, 0x11, 0x27 }, 0),
            new Command("deskprev", GroupWindows, "Previous desktop", new[] { 0x5B, 0x11, 0x25 }, 0),
            new Command("switchapp", GroupWindows, "Switch apps", new[] { 0x12, 0x09 }, 0),
            new Command("screenshot", GroupWindows, "Screenshot", new[] { 0x5B, 0x10, 0x53 }, 0),
            new Command("search", GroupWindows, "Search", new[] { 0x5B, 0x53 }, 0),
            new Command("explorer", GroupWindows, "File Explorer", new[] { 0x5B, 0x45 }, 0),
            new Command("emoji", GroupWindows, "Emoji panel", new[] { 0x5B, 0xBE }, 0),
            new Command("lock", GroupWindows, "Lock the PC", null, 0),

            new Command("playpause", GroupMedia, "Play or pause", new[] { 0xB3 }, 0),
            new Command("next", GroupMedia, "Next track", new[] { 0xB0 }, 0),
            new Command("prev", GroupMedia, "Previous track", new[] { 0xB1 }, 0),
            new Command("mute", GroupMedia, "Mute", new[] { 0xAD }, 0),
            new Command("volup", GroupMedia, "Volume up", new[] { 0xAF }, 0),
            new Command("voldown", GroupMedia, "Volume down", new[] { 0xAE }, 0),

            new Command("light", GroupApp, "Turn the light on or off", null, 0),
            new Command("preset", GroupApp, "Next light preset", null, 0),
            new Command("mic", GroupApp, "Mute or unmute the microphone", null, 0),
            new Command("voice", GroupApp, "Turn voice effects on or off", null, 0),
            new Command("settings", GroupApp, "Open " + Program.Name + " settings", null, 0),
        };

        public static Command Find(string id)
        {
            foreach (var c in All) if (c.Id == id) return c;
            return null;
        }
    }

    // What a button or key does instead of its own job. Saved as text:
    //   ""              its own job (nothing is saved)
    //   "none"          nothing
    //   "cmd:<id>"      a built-in command
    //   "keys:11+43"    a key combination, as hex virtual-key codes (here Ctrl+C)
    //   "run:<target>"  opens an app, file or web address
    sealed class RemapAction
    {
        public enum Kinds { Nothing, Command, Keys, Run }

        public readonly Kinds Kind;
        public readonly Command Cmd;
        public readonly int[] Keys;
        public readonly string Target;

        public const string NoneCode = "none";

        RemapAction(Kinds kind, Command cmd, int[] keys, string target)
        {
            Kind = kind; Cmd = cmd; Keys = keys; Target = target;
        }

        // null for "" (its own job) and for anything this version doesn't understand.
        public static RemapAction Parse(string code)
        {
            if (string.IsNullOrEmpty(code)) return null;
            if (code == NoneCode) return new RemapAction(Kinds.Nothing, null, null, null);
            if (code.StartsWith("cmd:"))
            {
                Command c = Command.Find(code.Substring(4));
                return c == null ? null : new RemapAction(Kinds.Command, c, null, null);
            }
            if (code.StartsWith("keys:"))
            {
                int[] k = ParseKeys(code.Substring(5));
                return k == null ? null : new RemapAction(Kinds.Keys, null, k, null);
            }
            if (code.StartsWith("run:"))
            {
                string t = code.Substring(4).Trim();
                return t.Length == 0 ? null : new RemapAction(Kinds.Run, null, null, t);
            }
            return null;
        }

        static int[] ParseKeys(string s)
        {
            var list = new List<int>();
            foreach (string part in s.Split('+'))
            {
                int vk;
                if (!int.TryParse(part, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out vk) || vk <= 0 || vk > 0x1FF) return null;
                list.Add(vk);
            }
            return list.Count == 0 || list.Count > 6 ? null : list.ToArray();
        }

        public static string CommandCode(Command c) { return "cmd:" + c.Id; }

        public static string KeysCode(int[] keys)
        {
            var parts = new string[keys.Length];
            for (int i = 0; i < keys.Length; i++) parts[i] = keys[i].ToString("X2");
            return "keys:" + string.Join("+", parts);
        }

        public static string RunCode(string target) { return "run:" + target.Replace("\r", " ").Replace("\n", " ").Trim(); }

        public string Label
        {
            get
            {
                switch (Kind)
                {
                    case Kinds.Nothing: return "Nothing";
                    case Kinds.Command: return Cmd.Label;
                    case Kinds.Keys: return KeyNames.Combo(Keys);
                    default: return "Open " + ShortTarget(Target);
                }
            }
        }

        // A short name for what "run:" opens: "notepad", "youtube.com", "Report.docx".
        public static string ShortTarget(string t)
        {
            Uri u;
            if (Uri.TryCreate(t, UriKind.Absolute, out u) && !u.IsFile)
            {
                if (u.Scheme != "http" && u.Scheme != "https") return t;
                string h = u.Host;
                return h.StartsWith("www.") ? h.Substring(4) : h;
            }
            try
            {
                string f = t.Trim().Trim('"');
                string name = Path.GetFileName(f);
                if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                    name = Path.GetFileNameWithoutExtension(name);
                return name.Length > 0 ? name : t;
            }
            catch { return t; }
        }

        // The label shown for a saved code: its action, or "Normal" when it does its own job.
        public static string Describe(string code)
        {
            RemapAction a = Parse(code);
            return a != null ? a.Label : "Normal";
        }
    }

    // What the MX Master's thumb wheel can do instead of scrolling sideways. A "step" is a few
    // wheel ticks; Up is the step for turning it forward.
    sealed class ThumbChoice
    {
        public readonly string Id, Label;
        public readonly int Ticks;      // wheel ticks per step
        public readonly int[] Up, Down; // keys to press for one step each way, or null
        public readonly int Pause;      // ms to ignore the wheel after a step (for big jumps)

        ThumbChoice(string id, string label, int ticks, int[] up, int[] down, int pause)
        {
            Id = id; Label = label; Ticks = ticks; Up = up; Down = down; Pause = pause;
        }

        public static readonly ThumbChoice[] All =
        {
            new ThumbChoice("volume", "Volume", 1, new[] { 0xAF }, new[] { 0xAE }, 0),
            new ThumbChoice("zoom", "Zoom in and out", 2, null, null, 0),
            new ThumbChoice("tabs", "Switch tabs", 3, new[] { 0x11, 0x09 }, new[] { 0x11, 0x10, 0x09 }, 0),
            new ThumbChoice("desktops", "Switch desktops", 4, new[] { 0x5B, 0x11, 0x27 }, new[] { 0x5B, 0x11, 0x25 }, 400),
            new ThumbChoice("undo", "Undo and redo", 3, new[] { 0x11, 0x59 }, new[] { 0x11, 0x5A }, 0),
            new ThumbChoice("brightness", "Light brightness", 1, null, null, 0),
            new ThumbChoice("temperature", "Light color", 1, null, null, 0),
            new ThumbChoice(RemapAction.NoneCode, "Nothing", 0, null, null, 0),
        };

        public static ThumbChoice Find(string id)
        {
            foreach (var c in All) if (c.Id == id) return c;
            return null;
        }

        public static string Describe(string id)
        {
            ThumbChoice c = Find(id);
            return c != null ? c.Label : "Normal";
        }
    }

    // Names for virtual-key codes. 0x10D stands for the number pad's Enter key, and Copilot for
    // the Copilot key, which sends left Win + left Shift + F23.
    static class KeyNames
    {
        public const int Copilot = 0x1C0;

        static readonly Dictionary<int, string> names = new Dictionary<int, string>
        {
            { Copilot, "Copilot key" },
            { 0x08, "Backspace" }, { 0x09, "Tab" }, { 0x0D, "Enter" }, { 0x10D, "Num Enter" },
            { 0x10, "Shift" }, { 0x11, "Ctrl" }, { 0x12, "Alt" }, { 0x13, "Pause" }, { 0x14, "Caps Lock" },
            { 0x1B, "Esc" }, { 0x20, "Space" }, { 0x21, "Page Up" }, { 0x22, "Page Down" }, { 0x23, "End" },
            { 0x24, "Home" }, { 0x25, "Left arrow" }, { 0x26, "Up arrow" }, { 0x27, "Right arrow" }, { 0x28, "Down arrow" },
            { 0x2C, "Print Screen" }, { 0x2D, "Insert" }, { 0x2E, "Delete" },
            { 0x5B, "Win" }, { 0x5C, "Right Win" }, { 0x5D, "Menu key" }, { 0x5F, "Sleep" },
            { 0x6A, "Num *" }, { 0x6B, "Num +" }, { 0x6D, "Num -" }, { 0x6E, "Num ." }, { 0x6F, "Num /" },
            { 0x90, "Num Lock" }, { 0x91, "Scroll Lock" },
            { 0xA0, "Left Shift" }, { 0xA1, "Right Shift" }, { 0xA2, "Left Ctrl" }, { 0xA3, "Right Ctrl" },
            { 0xA4, "Left Alt" }, { 0xA5, "Right Alt" },
            { 0xA6, "Browser back" }, { 0xA7, "Browser forward" }, { 0xA8, "Browser refresh" }, { 0xAA, "Browser search" },
            { 0xAB, "Favorites" }, { 0xAC, "Browser home" },
            { 0xAD, "Mute" }, { 0xAE, "Volume down" }, { 0xAF, "Volume up" }, { 0xB0, "Next track" }, { 0xB1, "Previous track" },
            { 0xB2, "Stop" }, { 0xB3, "Play/Pause" }, { 0xB4, "Mail" }, { 0xB6, "This PC key" }, { 0xB7, "Calculator key" },
        };

        public static string Name(int key)
        {
            string n;
            if (names.TryGetValue(key, out n)) return n;
            int vk = key & 0xFF;
            if ((vk >= 0x30 && vk <= 0x39) || (vk >= 0x41 && vk <= 0x5A)) return ((char)vk).ToString();
            if (vk >= 0x70 && vk <= 0x87) return "F" + (vk - 0x6F);
            if (vk >= 0x60 && vk <= 0x69) return "Num " + (vk - 0x60);
            // Punctuation: whatever the keyboard layout puts on the key.
            uint ch = MapVirtualKey((uint)vk, 2) & 0x7FFF;
            if (ch > 32) return char.ToUpper((char)ch, CultureInfo.CurrentCulture).ToString();
            return "Key " + vk.ToString("X2");
        }

        public static string Combo(int[] keys)
        {
            if (keys.Length == 3 && keys[0] == 0x5B && keys[1] == 0x10 && keys[2] == 0x86) return Name(Copilot);
            var parts = new string[keys.Length];
            for (int i = 0; i < keys.Length; i++) parts[i] = Name(keys[i]);
            return string.Join(" + ", parts);
        }

        public static bool IsModifier(int vk)
        {
            return (vk >= 0x10 && vk <= 0x12) || (vk >= 0xA0 && vk <= 0xA5) || vk == 0x5B || vk == 0x5C;
        }

        // Left and right Shift, Ctrl, Alt and Win become plain Shift, Ctrl, Alt and Win.
        public static int Generic(int vk)
        {
            switch (vk)
            {
                case 0xA0: case 0xA1: return 0x10;
                case 0xA2: case 0xA3: return 0x11;
                case 0xA4: case 0xA5: return 0x12;
                case 0x5C: return 0x5B;
                default: return vk;
            }
        }

        // Modifiers in the order Windows writes them: Win + Ctrl + Alt + Shift.
        public static List<int> Sorted(IEnumerable<int> mods)
        {
            var list = new List<int>();
            foreach (int m in new[] { 0x5B, 0x11, 0x12, 0x10 })
                foreach (int x in mods) if (x == m && !list.Contains(m)) list.Add(m);
            return list;
        }

        [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint mapType);
    }

    // Presses keys and mouse buttons for the remapper (SendInput).
    static class InputSender
    {
        [StructLayout(LayoutKind.Sequential)]
        struct MOUSEINPUT { public int dx, dy, mouseData; public uint dwFlags, time; public IntPtr dwExtraInfo; }

        [StructLayout(LayoutKind.Sequential)]
        struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }

        [StructLayout(LayoutKind.Explicit)]
        struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }

        [StructLayout(LayoutKind.Sequential)]
        struct INPUT { public uint type; public InputUnion u; }

        static readonly IntPtr Tag = (IntPtr)0x494C47;   // marks input this app made
        static int failures;

        static bool IsExtended(int vk)
        {
            return (vk >= 0x21 && vk <= 0x28) || vk == 0x2C || vk == 0x2D || vk == 0x2E || vk == 0x5B || vk == 0x5C || vk == 0x5D
                || vk == 0x6F || vk == 0x90 || vk == 0xA3 || vk == 0xA5 || (vk >= 0xA6 && vk <= 0xB7);
        }

        static INPUT Key(int key, bool up)
        {
            int vk = key & 0xFF;
            var i = new INPUT { type = 1 };
            i.u.ki.wVk = (ushort)vk;
            i.u.ki.wScan = (ushort)MapVirtualKey((uint)vk, 0);
            i.u.ki.dwFlags = (up ? 2u : 0u) | ((key & 0x100) != 0 || IsExtended(vk) ? 1u : 0u);
            i.u.ki.dwExtraInfo = Tag;
            return i;
        }

        // Presses the keys in order, or lets them go in reverse order.
        public static void Keys(int[] keys, bool down)
        {
            if (keys == null || keys.Length == 0) return;
            var list = new INPUT[keys.Length];
            for (int i = 0; i < keys.Length; i++) list[i] = Key(down ? keys[i] : keys[keys.Length - 1 - i], !down);
            Send(list);
        }

        public static void Tap(int[] keys)
        {
            if (keys == null || keys.Length == 0) return;
            var list = new INPUT[keys.Length * 2];
            for (int i = 0; i < keys.Length; i++)
            {
                list[i] = Key(keys[i], false);
                list[list.Length - 1 - i] = Key(keys[i], true);
            }
            Send(list);
        }

        // Lets go of modifiers that Windows thinks are held. An unassigned key (0xE8) is tapped
        // first, so letting go of Win doesn't open Start.
        public static void LetGo(int[] mods)
        {
            var list = new List<INPUT> { Key(0xE8, false), Key(0xE8, true) };
            foreach (int m in mods) list.Add(Key(m, true));
            Send(list.ToArray());
        }

        public static void MouseButton(int button, bool down)
        {
            var i = new INPUT { type = 0 };
            if (button == 1) i.u.mi.dwFlags = down ? 0x20u : 0x40u;
            else if (button == 2 || button == 3) { i.u.mi.dwFlags = down ? 0x80u : 0x100u; i.u.mi.mouseData = button - 1; }
            else return;
            i.u.mi.dwExtraInfo = Tag;
            Send(new[] { i });
        }

        // Ctrl + mouse wheel: zooms in most apps. Positive zooms in.
        public static void CtrlWheel(int notches)
        {
            var w = new INPUT { type = 0 };
            w.u.mi.dwFlags = 0x800;
            w.u.mi.mouseData = notches * 120;
            w.u.mi.dwExtraInfo = Tag;
            Send(new[] { Key(0x11, false), w, Key(0x11, true) });
        }

        static void Send(INPUT[] list)
        {
            uint n = SendInput((uint)list.Length, list, Marshal.SizeOf(typeof(INPUT)));
            // Windows blocks input into apps running as administrator; say so once in the log.
            if (n != list.Length && failures++ < 3) Log.Write("SendInput sent " + n + " of " + list.Length + " (error " + Marshal.GetLastWin32Error() + ")");
        }

        [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint count, INPUT[] inputs, int size);
        [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint mapType);
    }

    // A low-level keyboard hook on a thread of its own, so typing never waits for the settings
    // window or for an action to finish.
    sealed class KeyHook
    {
        public delegate bool Handler(int key, bool down);   // hook thread; true swallows the key

        readonly Handler handler;
        readonly ManualResetEvent started = new ManualResetEvent(false);
        Thread thread;
        uint threadId;
        IntPtr hook;
        HookProc proc;   // kept here so the delegate lives as long as the hook

        public KeyHook(Handler handler) { this.handler = handler; }

        public bool Running { get { return thread != null; } }

        public void Start()
        {
            if (thread != null) return;
            started.Reset();
            thread = new Thread(Run) { IsBackground = true, Name = "Key remapping" };
            thread.Start();
            started.WaitOne(2000);
        }

        public void Stop()
        {
            if (thread == null) return;
            PostThreadMessage(threadId, 0x0012, IntPtr.Zero, IntPtr.Zero);   // WM_QUIT
            thread.Join(2000);
            thread = null;
        }

        void Run()
        {
            threadId = GetCurrentThreadId();
            MSG m;
            PeekMessage(out m, IntPtr.Zero, 0, 0, 0);   // creates the message queue before Stop can post to it
            proc = Callback;
            hook = SetWindowsHookEx(13, proc, GetModuleHandle(null), 0);   // WH_KEYBOARD_LL
            if (hook == IntPtr.Zero) Log.Write("Keyboard hook failed (error " + Marshal.GetLastWin32Error() + ")");
            started.Set();
            while (GetMessage(out m, IntPtr.Zero, 0, 0) > 0) { }
            if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
            hook = IntPtr.Zero;
        }

        IntPtr Callback(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0)
            {
                int vk = Marshal.ReadInt32(lParam, 0);
                int flags = Marshal.ReadInt32(lParam, 8);
                if ((flags & 0x10) == 0)   // typed, not sent by a program (this one included)
                {
                    int msg = wParam.ToInt32();
                    bool down = msg == 0x0100 || msg == 0x0104;
                    int key = vk == 0x0D && (flags & 0x01) != 0 ? 0x10D : vk;
                    try { if (handler(key, down)) return (IntPtr)1; }
                    catch (Exception ex) { Log.Write("Key hook: " + ex.Message); }
                }
            }
            return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
        }

        delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }

        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint threadId);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] static extern int GetMessage(out MSG m, IntPtr hwnd, uint min, uint max);
        [DllImport("user32.dll")] static extern bool PeekMessage(out MSG m, IntPtr hwnd, uint min, uint max, uint remove);
        [DllImport("user32.dll")] static extern bool PostThreadMessage(uint thread, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
    }

    // Runs what changed buttons and keys do: the mouse and keyboard controls LogiManager took
    // over, the thumb wheel, and keys on any keyboard (through a keyboard hook). Actions run on a
    // thread of their own; Illogic's own actions and opening apps go to the UI thread.
    sealed class Remapper : IDisposable
    {
        readonly TrayApp app;
        readonly Control invoker;
        readonly KeyHook hook;
        readonly Queue<Action> jobs = new Queue<Action>();
        readonly Thread worker;
        bool stopping;

        // Keys on any keyboard. The hook thread reads it; the UI thread replaces it whole.
        volatile Dictionary<int, RemapAction> keyTable = new Dictionary<int, RemapAction>();
        // Hook thread only: keys whose press was swallowed, so their release is swallowed too.
        readonly HashSet<int> swallowed = new HashSet<int>();
        // Hook thread only: left Win and left Shift held now (the Copilot key sends them with
        // F23), and releases to swallow because Windows was already told they were let go.
        bool winHeld, shiftHeld;
        readonly HashSet<int> eatUp = new HashSet<int>();

        // Picking keys for the settings window: the UI thread starts and ends it, the hook thread
        // watches the keys.
        volatile int captureMode;   // 0 off, 1 one key, 2 a key combination
        volatile int captureId;
        int seenCapture;            // hook thread
        readonly List<int> capMods = new List<int>();   // hook thread
        int capLone;                // hook thread: the first modifier pressed while picking one key
        Action<int[]> captureDone;  // UI thread
        readonly System.Windows.Forms.Timer captureTimer = new System.Windows.Forms.Timer { Interval = 30000 };

        // Worker thread only.
        readonly Dictionary<string, Dictionary<int, RemapAction>> heldButtons = new Dictionary<string, Dictionary<int, RemapAction>>();
        readonly Dictionary<int, RemapAction> heldKeys = new Dictionary<int, RemapAction>();
        string thumbWpid;
        int thumbAcc;
        DateTime thumbLast, thumbQuiet;

        public Remapper(TrayApp app, Control invoker)
        {
            this.app = app;
            this.invoker = invoker;
            hook = new KeyHook(OnKey);
            worker = new Thread(Run) { IsBackground = true, Name = "Remapped actions" };
            worker.Start();
            captureTimer.Tick += delegate { FinishCapture(captureId, null); };
            KeyRemapsChanged();
        }

        // ---------------- UI side ----------------

        // The saved key changes were edited: use the new ones from now on. In preview they are
        // shown but not used.
        public void KeyRemapsChanged()
        {
            var t = new Dictionary<int, RemapAction>();
            if (!Program.Preview)
                foreach (var kv in app.S.KeyRemaps)
                {
                    RemapAction a = RemapAction.Parse(kv.Value);
                    if (a != null) t[kv.Key] = a;
                }
            keyTable = t;
            UpdateHook();
        }

        // Waits up to 30 seconds for a key (combo false) or a key combination, which it swallows,
        // then calls done on the UI thread with the keys, or null when nothing was pressed.
        public void Capture(bool combo, Action<int[]> done)
        {
            CancelCapture();
            captureDone = done;
            captureId = captureId + 1;
            captureMode = combo ? 2 : 1;
            UpdateHook();
            captureTimer.Start();
        }

        public void CancelCapture()
        {
            if (captureDone == null && captureMode == 0) return;
            captureTimer.Stop();
            captureMode = 0;
            captureDone = null;
            captureId = captureId + 1;
            UpdateHook();
        }

        void FinishCapture(int id, int[] keys)
        {
            if (id != captureId || captureDone == null) return;
            captureTimer.Stop();
            captureMode = 0;
            Action<int[]> done = captureDone;
            captureDone = null;
            UpdateHook();
            done(keys);
        }

        // Windows removes a low-level hook without a word when it is slow to answer, which is more
        // likely while the PC is busy waking up. Putting it back after waking or unlocking keeps
        // changed keys working. UI thread.
        public void Rehook()
        {
            if (!hook.Running) return;
            hook.Stop();
            swallowed.Clear();
            Post(ReleaseKeys);
            UpdateHook();
        }

        void UpdateHook()
        {
            if (keyTable.Count > 0 || captureMode != 0)
            {
                if (!hook.Running) { swallowed.Clear(); eatUp.Clear(); winHeld = shiftHeld = false; hook.Start(); }
            }
            else if (hook.Running)
            {
                hook.Stop();
                swallowed.Clear();
                Post(ReleaseKeys);   // a changed key held down right now
            }
        }

        // ---------------- Hook thread ----------------

        bool OnKey(int key, bool down)
        {
            if (key == 0x5B) winHeld = down;
            else if (key == 0xA0) shiftHeld = down;
            if (!down && eatUp.Remove(key)) return true;
            if (key == 0x86 && ((winHeld && shiftHeld) || swallowed.Contains(KeyNames.Copilot))) key = KeyNames.Copilot;
            if (captureMode != 0) return OnCaptureKey(key, down);
            if (!down)
            {
                if (!swallowed.Remove(key)) return false;
                Post(delegate { KeyUp(key); });
                return true;
            }
            if (swallowed.Contains(key)) { Post(delegate { KeyRepeat(key); }); return true; }
            RemapAction a;
            if (!keyTable.TryGetValue(key, out a)) return false;
            swallowed.Add(key);
            if (key == KeyNames.Copilot) LetGoOfCopilotModifiers();
            Post(delegate { KeyDown(key, a); });
            return true;
        }

        // The Copilot key's Win and Shift reached Windows before its F23 did. Tell Windows they
        // were let go, so the new action doesn't run with them held, and swallow their real
        // release later.
        void LetGoOfCopilotModifiers()
        {
            var up = new List<int>();
            foreach (int m in new[] { 0xA0, 0x5B })
                if (!swallowed.Contains(m)) { up.Add(m); eatUp.Add(m); }
            if (up.Count > 0) Post(delegate { InputSender.LetGo(up.ToArray()); });
        }

        bool OnCaptureKey(int key, bool down)
        {
            if (seenCapture != captureId) { seenCapture = captureId; capMods.Clear(); capLone = 0; }
            if (!down)
            {
                bool mine = swallowed.Remove(key);
                if (mine) Post(delegate { KeyUp(key); });   // also ends a changed key held from before
                // Modifiers alone (Win, or Ctrl + Shift) end on the first release.
                if (mine && KeyNames.IsModifier(key))
                {
                    if (captureMode == 1 && capLone != 0) EndCapture(new[] { capLone });
                    else if (captureMode == 2 && capMods.Count > 0) EndCapture(KeyNames.Sorted(capMods).ToArray());
                }
                return mine;
            }
            if (swallowed.Contains(key)) return true;   // held down: a repeat
            swallowed.Add(key);
            // A modifier waits: another key may come with it (the Copilot key starts with Win).
            if (KeyNames.IsModifier(key))
            {
                if (capLone == 0) capLone = key;
                int g = KeyNames.Generic(key);
                if (!capMods.Contains(g)) capMods.Add(g);
                return true;
            }
            if (captureMode == 1) { EndCapture(new[] { key }); return true; }
            // As a new action, the Copilot key is the keys it sends.
            List<int> combo = KeyNames.Sorted(capMods);
            combo.Add(key == KeyNames.Copilot ? 0x86 : key);
            EndCapture(combo.ToArray());
            return true;
        }

        void EndCapture(int[] keys)
        {
            int id = seenCapture;
            captureMode = 0;
            try { invoker.BeginInvoke((MethodInvoker)delegate { FinishCapture(id, keys); }); }
            catch { }
        }

        // ---------------- Device events (HID++ reader thread) ----------------

        public void OnButtons(string wpid, int[] down) { Post(delegate { Buttons(wpid, down); }); }

        public void OnThumb(string wpid, int rotation, int perTick) { Post(delegate { Thumb(wpid, rotation, perTick); }); }

        // ---------------- Worker thread ----------------

        void Post(Action a)
        {
            lock (jobs)
            {
                if (stopping) return;
                jobs.Enqueue(a);
                Monitor.Pulse(jobs);
            }
        }

        void Run()
        {
            while (true)
            {
                Action a;
                lock (jobs)
                {
                    while (jobs.Count == 0 && !stopping) Monitor.Wait(jobs);
                    if (jobs.Count == 0) return;
                    a = jobs.Dequeue();
                }
                try { a(); }
                catch (Exception ex) { Log.Write("Remapped action failed: " + ex.Message); }
            }
        }

        void Buttons(string wpid, int[] down)
        {
            Dictionary<int, RemapAction> held;
            if (!heldButtons.TryGetValue(wpid, out held)) heldButtons[wpid] = held = new Dictionary<int, RemapAction>();
            foreach (int cid in new List<int>(held.Keys))
                if (Array.IndexOf(down, cid) < 0)
                {
                    RemapAction a = held[cid];
                    held.Remove(cid);
                    Release(a);
                }
            foreach (int cid in down)
            {
                if (held.ContainsKey(cid)) continue;
                RemapAction a = RemapAction.Parse(app.Logi.GetAction(wpid, LogiManager.ButtonKey(cid)));
                if (a == null) continue;
                held[cid] = a;
                Press(a);
            }
        }

        void Thumb(string wpid, int rotation, int perTick)
        {
            ThumbChoice c = ThumbChoice.Find(app.Logi.GetAction(wpid, LogiManager.KThumbWheel));
            if (c == null || c.Ticks == 0) return;
            DateTime now = DateTime.UtcNow;
            if (wpid != thumbWpid || (now - thumbLast).TotalMilliseconds > 500 || Math.Sign(rotation) != Math.Sign(thumbAcc)) thumbAcc = 0;
            thumbWpid = wpid;
            thumbLast = now;
            thumbAcc += rotation;
            int unit = Math.Max(1, perTick) * c.Ticks;
            while (Math.Abs(thumbAcc) >= unit)
            {
                int dir = Math.Sign(thumbAcc);
                thumbAcc -= dir * unit;
                if (now < thumbQuiet) continue;
                Step(c, dir);
                if (c.Pause > 0) { thumbQuiet = now.AddMilliseconds(c.Pause); thumbAcc = 0; break; }
            }
        }

        void Step(ThumbChoice c, int dir)
        {
            switch (c.Id)
            {
                case "zoom": InputSender.CtrlWheel(dir); break;
                case "brightness": OnUi(delegate { app.NudgeLight(dir * 5, 0); }); break;
                case "temperature": OnUi(delegate { app.NudgeLight(0, dir * 100); }); break;
                default: InputSender.Tap(dir > 0 ? c.Up : c.Down); break;
            }
        }

        void KeyDown(int key, RemapAction a)
        {
            RemapAction old;
            if (heldKeys.TryGetValue(key, out old)) Release(old);
            heldKeys[key] = a;
            Press(a);
        }

        void KeyRepeat(int key)
        {
            RemapAction a;
            if (!heldKeys.TryGetValue(key, out a)) return;
            if (a.Kind == RemapAction.Kinds.Command && a.Cmd.Tap) return;   // one tap per press
            int[] k = a.Kind == RemapAction.Kinds.Keys ? a.Keys : a.Cmd != null ? a.Cmd.Keys : null;
            if (k != null) InputSender.Keys(new[] { k[k.Length - 1] }, true);   // the key repeats, as it would if typed
        }

        void KeyUp(int key)
        {
            RemapAction a;
            if (!heldKeys.TryGetValue(key, out a)) return;
            heldKeys.Remove(key);
            Release(a);
        }

        void ReleaseKeys()
        {
            foreach (var a in heldKeys.Values) Release(a);
            heldKeys.Clear();
        }

        void ReleaseAll()
        {
            ReleaseKeys();
            foreach (var held in heldButtons.Values)
                foreach (var a in held.Values) Release(a);
            heldButtons.Clear();
        }

        // Keys and mouse buttons are held for as long as the button or key is; everything else,
        // and commands that tap their keys, happens once, on the press.
        void Press(RemapAction a)
        {
            switch (a.Kind)
            {
                case RemapAction.Kinds.Keys:
                    InputSender.Keys(a.Keys, true);
                    break;
                case RemapAction.Kinds.Command:
                    Command c = a.Cmd;
                    if (c.Keys != null && c.Tap) InputSender.Tap(c.Keys);
                    else if (c.Keys != null) InputSender.Keys(c.Keys, true);
                    else if (c.Mouse != 0) InputSender.MouseButton(c.Mouse, true);
                    else if (c.Id == "lock") LockWorkStation();
                    else OnUi(delegate { app.RunCommand(c.Id); });
                    break;
                case RemapAction.Kinds.Run:
                    string target = a.Target;
                    OnUi(delegate { Open(target); });
                    break;
            }
        }

        void Release(RemapAction a)
        {
            if (a.Kind == RemapAction.Kinds.Keys) InputSender.Keys(a.Keys, false);
            else if (a.Kind == RemapAction.Kinds.Command)
            {
                if (a.Cmd.Keys != null && !a.Cmd.Tap) InputSender.Keys(a.Cmd.Keys, false);
                else if (a.Cmd.Mouse != 0) InputSender.MouseButton(a.Cmd.Mouse, false);
            }
        }

        void OnUi(Action a)
        {
            try
            {
                invoker.BeginInvoke((MethodInvoker)delegate
                {
                    try { a(); }
                    catch (Exception ex) { Log.Write("Remapped action failed: " + ex.Message); }
                });
            }
            catch { }
        }

        // Opens an app, file, folder or web address. A program path may be followed by arguments.
        static void Open(string target)
        {
            string t = Environment.ExpandEnvironmentVariables(target.Trim());
            try { using (Process.Start(new ProcessStartInfo(t) { UseShellExecute = true })) { } }   // may be null; the handle isn't needed
            catch (Exception ex)
            {
                string file, args;
                if (SplitCommand(t, out file, out args))
                    try { using (Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true })) { } return; }
                    catch { }
                Log.Write("Could not open " + t + ": " + ex.Message);
            }
        }

        static bool SplitCommand(string t, out string file, out string args)
        {
            file = args = null;
            if (t.StartsWith("\""))
            {
                int q = t.IndexOf('"', 1);
                if (q < 0) return false;
                file = t.Substring(1, q - 1);
                args = t.Substring(q + 1).Trim();
                return true;
            }
            for (int i = t.IndexOf(' '); i > 0; i = t.IndexOf(' ', i + 1))
                if (File.Exists(t.Substring(0, i))) { file = t.Substring(0, i); args = t.Substring(i + 1).Trim(); return true; }
            int sp = t.IndexOf(' ');
            if (sp <= 0) return false;
            file = t.Substring(0, sp);
            args = t.Substring(sp + 1).Trim();
            return true;
        }

        public void Dispose()
        {
            captureTimer.Stop();
            captureTimer.Dispose();
            captureMode = 0;
            captureDone = null;
            hook.Stop();
            Post(ReleaseAll);   // nothing stays held down after the app quits
            lock (jobs) { stopping = true; Monitor.PulseAll(jobs); }
            worker.Join(2000);
        }

        [DllImport("user32.dll")] static extern bool LockWorkStation();
    }
}
