using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Illogic
{
    class TrayApp : ApplicationContext
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunValue = Program.Name;

        public readonly Settings S;
        readonly LitraManager litra = new LitraManager();
        readonly LogiManager logi;
        readonly Remapper remap;
        readonly List<ToolStripMenuItem> miDevices = new List<ToolStripMenuItem>();
        readonly Dictionary<string, int> lastBattery = new Dictionary<string, int>();
        readonly NotifyIcon tray;
        readonly ContextMenuStrip menu;
        readonly ToolStripMenuItem miStatus, miPower, miSmart, miPresets, miPreview, miVoice, miVoicePresets, miTrayMeter;
        readonly MenuSlider msBright, msTemp;
        readonly System.Windows.Forms.Timer pollTimer, refreshTimer, debounceTimer, camApplyTimer, saveTimer, themeTimer;
        DateTime menuOpenedAt = DateTime.MinValue, menuClosedAt = DateTime.MinValue;
        bool clickOpensMenu;
        readonly DeviceChangeWindow devWin;
        readonly Control invoker;
        SettingsForm form;
        Icon currentIcon;                       // the lamp; the mic meter takes its place while you talk
        string lastIconKey = "", lastCamList = "";
        bool previewStartup, previewActive;
        readonly string ownProcess = System.Diagnostics.Process.GetCurrentProcess().ProcessName;

        bool lightOn, cameraInUse;
        DateTime offPendingSince = DateTime.MinValue;
        List<string> cameraApps = new List<string>();

        public bool LightOn { get { return lightOn; } }
        public bool CameraInUse { get { return cameraInUse; } }
        public List<string> CameraApps { get { return cameraApps; } }
        public string LightDescription { get { return litra.Description; } }
        public bool LightConnected { get { return litra.Count > 0; } }
        public LogiManager Logi { get { return logi; } }
        public Remapper Remap { get { return remap; } }

        public TrayApp(EventWaitHandle showEvent, bool showSettings)
        {
            S = Settings.Load();
            invoker = new Control();
            IntPtr forceHandle = invoker.Handle;

            menu = new ContextMenuStrip();
            miStatus = new ToolStripMenuItem("") { Enabled = false };
            miPower = new ToolStripMenuItem("Light on", null, delegate { SetLightManual(!lightOn); });
            miSmart = new ToolStripMenuItem("Smart activation", null, delegate { SetSmart(!S.SmartActivation); });
            // Live sliders, as in the Windows 11 quick settings: the light follows while you drag.
            msBright = new MenuSlider("Brightness", 0, 100, 1) { Format = v => v + "%" };
            msBright.ValueChanged += delegate { SetBrightness(msBright.Value); if (form != null) form.ReloadLight(); };
            msTemp = new MenuSlider("Colour temperature", 2700, 6500, 100) { Format = v => v + " K" };
            msTemp.Gradient = new[] { Ui.Tint(2700), Ui.Tint(3650), Ui.Tint(4600), Ui.Tint(5550), Ui.Tint(6500) };
            msTemp.ValueChanged += delegate { SetTemperature(msTemp.Value); if (form != null) form.ReloadLight(); };
            miPresets = new ToolStripMenuItem("Presets");
            RebuildPresetMenu();
            miPreview = new ToolStripMenuItem("Camera preview", null, delegate { TogglePreview(); });
            miVoice = new ToolStripMenuItem("Voice effects", null, delegate { SetVoiceOn(!S.VoiceOn); });
            miVoicePresets = new ToolStripMenuItem("Voice preset");
            miTrayMeter = new ToolStripMenuItem("Mic level in the tray", null, delegate { SetTrayMeter(!S.TrayMeter); });
            foreach (string name in VoiceParams.PresetNames)
            {
                string n = name;
                miVoicePresets.DropDownItems.Add(new ToolStripMenuItem(n, null, delegate { SetVoicePreset(n); }));
            }

            menu.Items.Add(miStatus);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(miPower);
            menu.Items.Add(miSmart);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new MenuSliderItem(msBright));
            menu.Items.Add(new MenuSliderItem(msTemp));
            menu.Items.Add(miPresets);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(miVoice);
            menu.Items.Add(miVoicePresets);
            menu.Items.Add(miTrayMeter);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(miPreview);
            menu.Items.Add(new ToolStripMenuItem("Settings…", null, delegate { ShowSettings(); }));
            menu.Items.Add(new ToolStripMenuItem("Exit", null, delegate { Exit(); }));
            // Styled on every opening: the taskbar's monitor can have a different scale than the
            // settings window's, and the theme may have changed.
            menu.Opening += delegate (object s, System.ComponentModel.CancelEventArgs e)
            {
                // With the tray meter on, a right-click opens the larger meter instead, or only
                // closes it when it was open.
                if (meterClick || noMenu)
                {
                    e.Cancel = true;
                    if (meterClick) invoker.BeginInvoke((MethodInvoker)ShowBigMeter);
                    meterClick = noMenu = false;
                    return;
                }
                UpdateUi();
                MenuRenderer.Apply(menu, Ui.ScaleAt(Cursor.Position));
            };
            MenuRenderer.Apply(menu, Ui.S);

            saveTimer = new System.Windows.Forms.Timer { Interval = 500 };
            saveTimer.Tick += delegate { saveTimer.Stop(); S.Save(); };

            tray = new NotifyIcon { ContextMenuStrip = menu, Text = Program.Name, Visible = true };
            if (S.TrayMeter) trayMeter = new TrayMeter(ShowMeterIcon);
            bigMeterTimer.Tick += delegate { MeterTick(); };
            // A pinned meter comes back where it was, without taking the focus.
            if (S.TrayMeter && S.MeterPinned) invoker.BeginInvoke((MethodInvoker)delegate { ShowPinnedMeter(); });
            // A click on the icon opens the menu, and Settings… in it opens the window.
            menu.Opened += delegate { menuOpenedAt = DateTime.UtcNow; };
            menu.Closed += delegate { menuClosedAt = DateTime.UtcNow; };
            tray.MouseDown += delegate (object s, MouseEventArgs e)
            {
                // A right-click on an open meter only closes it, as a click on an open menu does. A
                // pinned one stays open, and the click brings it to the front.
                bool right = e.Button == MouseButtons.Right && S.TrayMeter;
                bool meterOpen = meterWin != null && !meterWin.IsDisposed && !meterWin.Pinned
                    && (meterWin.Visible || (DateTime.UtcNow - meterClosedAt).TotalMilliseconds < 300);
                meterClick = right && !meterOpen;
                noMenu = right && meterOpen;
                if (e.Button != MouseButtons.Left) return;
                // Clicking the icon while the menu is open closes it, as with Windows' own icons. A quick
                // second click, as in a double-click, opens it again instead.
                DateTime now = DateTime.UtcNow;
                bool open = menu.Visible || (now - menuClosedAt).TotalMilliseconds < 300;
                clickOpensMenu = !open || (now - menuOpenedAt).TotalMilliseconds <= SystemInformation.DoubleClickTime;
            };
            tray.MouseUp += delegate (object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left && clickOpensMenu) { clickOpensMenu = false; ShowTrayMenu(); }
            };

            // Initial state
            SensorMonitor.Start();
            System.Threading.Thread.Sleep(300); // let the first activity report arrive
            litra.Refresh(true);
            cameraApps = FilteredApps();
            cameraInUse = cameraApps.Count > 0;
            ApplyLightLevels();
            SetPower(S.SmartActivation ? cameraInUse : S.LightOn);
            lastCamList = CameraListKey();
            ApplyCameraSettings();
            lastAudioList = AudioListKey(Audio.List(true), Audio.List(false));
            levelTimer.Tick += delegate { LevelTick(); };
            levelTimer.Start();
            if (S.VoiceOn) RestartVoice();

            // Mouse and keyboard on the Unifying receiver: found and set up in the background.
            logi = new LogiManager(S, invoker);
            logi.Changed += OnLogiChanged;
            // Buttons and keys set to do something else.
            remap = new Remapper(this, invoker);
            logi.ButtonsChanged += remap.OnButtons;
            logi.ThumbTurned += remap.OnThumb;

            pollTimer = new System.Windows.Forms.Timer { Interval = 1000 };
            pollTimer.Tick += delegate { Poll(); };
            pollTimer.Start();

            refreshTimer = new System.Windows.Forms.Timer { Interval = 10000 };
            refreshTimer.Tick += delegate { CheckDevices(false); };
            refreshTimer.Start();

            debounceTimer = new System.Windows.Forms.Timer { Interval = 1500 };
            debounceTimer.Tick += delegate { debounceTimer.Stop(); CheckDevices(false); };

            camApplyTimer = new System.Windows.Forms.Timer { Interval = 2000 };
            camApplyTimer.Tick += delegate { camApplyTimer.Stop(); ApplyCameraSettings(); };

            devWin = new DeviceChangeWindow(delegate { debounceTimer.Stop(); debounceTimer.Start(); });
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            SystemEvents.SessionSwitch += OnSessionSwitch;

            themeTimer = new System.Windows.Forms.Timer { Interval = 400 };
            themeTimer.Tick += delegate { themeTimer.Stop(); ApplyThemeChange(); };
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

            var t = new Thread(delegate ()
            {
                while (true)
                {
                    showEvent.WaitOne();
                    try { invoker.BeginInvoke((MethodInvoker)ShowSettings); } catch { return; }
                }
            }) { IsBackground = true };
            t.Start();

            UpdateUi();
            if (S.FirstRun && !Program.Preview)
            {
                S.Save();
                tray.ShowBalloonTip(4000, Program.Name + " is running", "It lives in the system tray. Click the icon for the menu, then choose Settings to open the window.", ToolTipIcon.Info);
            }
            if (showSettings) ShowSettings();
        }

        // ---------- Smart activation ----------

        List<string> FilteredApps()
        {
            var ignore = S.IgnoreSet();
            ignore.Add(Program.Name);
            ignore.Add(ownProcess);   // whatever this build's exe is called
            var list = CameraUsage.GetActiveApps();
            list.RemoveAll(a => ignore.Contains(a));
            if (previewActive) list.Add(Program.Name + " preview");
            list.Sort(StringComparer.OrdinalIgnoreCase);
            return list;
        }

        void Poll()
        {
            List<string> apps = FilteredApps();
            bool changed = string.Join(",", apps) != string.Join(",", cameraApps);
            cameraApps = apps;

            if (apps.Count > 0)
            {
                offPendingSince = DateTime.MinValue;
                if (!cameraInUse)
                {
                    cameraInUse = true; changed = true;
                    Log.Write("Camera on (" + string.Join(", ", apps) + ")");
                    if (S.SmartActivation) SetPower(true);
                    camApplyTimer.Stop(); camApplyTimer.Start();
                }
            }
            else if (cameraInUse)
            {
                if (offPendingSince == DateTime.MinValue) offPendingSince = DateTime.UtcNow;
                if ((DateTime.UtcNow - offPendingSince).TotalSeconds >= S.OffDelaySec)
                {
                    cameraInUse = false; changed = true;
                    offPendingSince = DateTime.MinValue;
                    Log.Write("Camera off");
                    if (S.SmartActivation) SetPower(false);
                }
            }
            if (changed) UpdateUi();
        }

        // The settings window started or stopped its live camera preview. The preview counts as
        // camera use, so with smart activation the light behaves the way it will in a call.
        public void SetPreviewActive(bool on)
        {
            if (previewActive == on) return;
            previewActive = on;
            Poll();
        }

        // ---------- Light ----------

        void SetPower(bool on)
        {
            lightOn = on;
            litra.SetPower(on);
            UpdateUi();
        }

        void ApplyLightLevels()
        {
            litra.SetBrightnessPercent(S.BrightnessPct);
            litra.SetTemperature(S.TemperatureK);
        }

        public void SetLightManual(bool on)
        {
            SetPower(on);
            S.LightOn = on;
            S.Save();
        }

        public void SaveSoon() { saveTimer.Stop(); saveTimer.Start(); }

        public void SetBrightness(int pct)
        {
            S.BrightnessPct = pct;
            litra.SetBrightnessPercent(pct);
            SaveSoon();
        }

        public void SetTemperature(int k)
        {
            S.TemperatureK = k;
            litra.SetTemperature(k);
            SaveSoon();
        }

        // ---------- Presets ----------

        int lastPreset = -1;   // the preset applied or saved last: the one "Edit" changes

        public int LastPreset
        {
            get { return lastPreset >= 0 && lastPreset < S.Presets.Count ? lastPreset : -1; }
            set { lastPreset = value; }
        }

        public void ApplyPreset(int i)
        {
            if (i < 0 || i >= S.Presets.Count) return;
            LightPreset p = S.Presets[i];
            lastPreset = i;
            if (p.Brightness >= 0) SetBrightness(p.Brightness);
            SetTemperature(p.Kelvin);
            if (form != null) form.ReloadLight();
        }

        // The preset that describes the light right now: the last one used if it still matches,
        // otherwise the closest match (one that sets the brightness beats one that doesn't), or -1.
        public int ActivePreset()
        {
            int last = LastPreset;
            if (last >= 0 && S.Presets[last].Matches(S.BrightnessPct, S.TemperatureK)) return last;
            int best = -1;
            for (int i = 0; i < S.Presets.Count; i++)
                if (S.Presets[i].Matches(S.BrightnessPct, S.TemperatureK) && (best < 0 || (S.Presets[best].Brightness < 0 && S.Presets[i].Brightness >= 0)))
                    best = i;
            return best;
        }

        // Called after the settings window added, changed or removed a preset.
        public void PresetsChanged()
        {
            RebuildPresetMenu();
            SaveSoon();
        }

        void RebuildPresetMenu()
        {
            var old = new List<ToolStripItem>();
            foreach (ToolStripItem it in miPresets.DropDownItems) old.Add(it);
            miPresets.DropDownItems.Clear();
            foreach (var it in old) it.Dispose();
            for (int i = 0; i < S.Presets.Count; i++)
            {
                int idx = i;
                miPresets.DropDownItems.Add(new ToolStripMenuItem(S.Presets[i].Name.Replace("&", "&&"), null, delegate { ApplyPreset(idx); })
                    { ShortcutKeyDisplayString = S.Presets[i].Values });
            }
            if (S.Presets.Count > 0) miPresets.DropDownItems.Add(new ToolStripSeparator());
            miPresets.DropDownItems.Add(new ToolStripMenuItem("Edit presets…", null, delegate
            {
                ShowSettings();
                if (form != null) form.ShowPresets();
            }));
        }

        public void SetSmart(bool on)
        {
            S.SmartActivation = on;
            S.Save();
            if (on) SetPower(cameraInUse);
            UpdateUi();
        }

        public void SetOffDelay(int sec) { S.OffDelaySec = sec; SaveSoon(); }

        public void SetIgnore(string text) { S.IgnoreApps = text; S.Save(); Poll(); }

        // ---------- Devices ----------

        void CheckDevices(bool force)
        {
            try
            {
                if (litra.Refresh(force) && litra.Count > 0)
                {
                    Log.Write("Light (re)connected: " + litra.Description);
                    ApplyLightLevels();
                    litra.SetPower(lightOn);
                }
                string key = CameraListKey();
                if (key != lastCamList)
                {
                    lastCamList = key;
                    Log.Write("Camera list changed: " + key);
                    ApplyCameraSettings();
                    if (form != null) form.CameraListChanged();
                }
                List<AudioDevice> mics = Audio.List(true), outs = Audio.List(false);
                string audio = AudioListKey(mics, outs);
                bool listChanged = audio != lastAudioList;
                if (listChanged) { lastAudioList = audio; Log.Write("Sound devices changed"); }
                if (S.VoiceOn)
                {
                    // Restart only when the effects should use another mic or output (one was
                    // plugged in or out, VB-CABLE was installed, or Windows' default changed), so a
                    // headset connecting doesn't cut into a call. After a failure, wait longer each time.
                    string want = VoiceDevicesKey(PickVoiceMic(mics), PickVoiceOut(outs));
                    if (voice != null ? want != voiceDevices : listChanged || DateTime.UtcNow >= voiceRetryAt) RestartVoice();
                }
                if (listChanged && form != null) form.AudioDevicesChanged();
                logi.Rescan(force);   // reopens the receiver after it was plugged back in
                UpdateUi();
            }
            catch (Exception ex) { Log.Write("CheckDevices: " + ex); }
        }

        static string CameraListKey()
        {
            try
            {
                var names = new List<string>();
                foreach (var d in UvcCamera.ListDevices()) names.Add(d.Name);
                return string.Join("|", names);
            }
            catch { return ""; }
        }

        public void ApplyCameraSettings()
        {
            if (S.CamValues.Count == 0) return;
            try
            {
                CamDevice dev = UvcCamera.Pick(UvcCamera.ListDevices(), S.CameraId);
                if (dev == null) return;
                using (var cam = UvcCamera.Open(dev))
                    if (cam != null) cam.Apply(S.CamValues);
            }
            catch (Exception ex) { Log.Write("ApplyCameraSettings: " + ex.Message); }
        }

        // ---------- Voice effects ----------

        VoiceEngine voice;
        string voiceError, lastAudioList = "";
        string voiceDevices = "";                       // the mic and output the effects run with
        DateTime voiceRetryAt = DateTime.MaxValue;      // when to try again after the engine failed
        int voiceFails;

        // The running engine (for the meters), or null.
        public VoiceEngine Voice { get { return voice; } }

        // Why the effects aren't sending, or null when all is well.
        public string VoiceProblem { get { return voiceError; } }

        static string AudioListKey(List<AudioDevice> mics, List<AudioDevice> outs)
        {
            var names = new List<string>();
            foreach (var d in mics) names.Add(d.Id);
            foreach (var d in outs) names.Add(d.Id);
            return string.Join("|", names);
        }

        static string VoiceDevicesKey(AudioDevice mic, AudioDevice output)
        {
            return (mic != null ? mic.Id : "") + "|" + (output != null ? output.Id : "");
        }

        // Virtual microphones: recording from one of these would feed the effects back into themselves
        // or into another voice app.
        public static bool IsVirtualMic(AudioDevice d)
        {
            return d.IsCableOutput || d.Name.IndexOf("Voicemod", StringComparison.OrdinalIgnoreCase) >= 0 ||
                d.Name.IndexOf("Virtual", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // The saved microphone; otherwise Windows' default one, a Yeti, or the first real microphone.
        public AudioDevice PickVoiceMic(List<AudioDevice> mics)
        {
            foreach (var d in mics) if (d.Id == S.VoiceMic) return d;
            AudioDevice def = Audio.Default(true);
            if (def != null && !IsVirtualMic(def) && mics.Contains(def)) return def;
            foreach (var d in mics) if (!IsVirtualMic(d) && d.Name.IndexOf("Yeti", StringComparison.OrdinalIgnoreCase) >= 0) return d;
            foreach (var d in mics) if (!IsVirtualMic(d)) return d;
            return null;
        }

        // The saved output; otherwise VB-CABLE's input, or null when VB-CABLE isn't installed.
        public AudioDevice PickVoiceOut(List<AudioDevice> outs)
        {
            foreach (var d in outs) if (d.Id == S.VoiceOut) return d;
            foreach (var d in outs) if (d.IsCableInput) return d;
            return null;
        }

        public void SetVoiceOn(bool on)
        {
            voiceFails = 0;
            S.VoiceOn = on;
            S.Save();
            RestartVoice();
        }

        public void SetVoicePreset(string name)
        {
            S.Voice = VoiceParams.Preset(name);
            VoiceParamsChanged();
            if (form != null) form.ReloadVoice();
        }

        public void SetNoiseRemoval(bool on)
        {
            S.NoiseRemoval = on;
            S.Save();
            if (voice != null) voice.SetNoiseRemoval(on);
        }

        // A voice setting changed: the running effects follow at once.
        public void VoiceParamsChanged()
        {
            if (voice != null) voice.SetParams(S.Voice);
            SaveSoon();
            UpdateUi();
        }

        // (Re)starts the effects with the chosen devices, or stops them when they're off.
        public void RestartVoice()
        {
            if (voice != null) { voice.Stop(); voice = null; }
            voiceError = null; voiceMicId = null; voiceMicName = null;
            voiceRetryAt = DateTime.MaxValue;   // without an engine failure, only a device change helps
            autoLevel = new AutoLevel();
            // A preview never opens the microphone for the live effects: it would send to the same
            // virtual microphone as the real app. Test your voice still works.
            if (S.VoiceOn && Program.Preview) voiceError = "Preview mode: the live effects stay off.";
            else if (S.VoiceOn)
            {
                AudioDevice mic = PickVoiceMic(Audio.List(true)), output = PickVoiceOut(Audio.List(false));
                voiceDevices = VoiceDevicesKey(mic, output);
                // Without somewhere to send the result there's no point keeping the microphone open.
                if (mic == null) voiceError = "No microphone found.";
                else if (output == null) voiceError = "Install VB-CABLE so other apps can hear the effects. Until then, try them with Test your voice.";
                else
                {
                    var engine = new VoiceEngine(mic.Id, output.Id, S.Voice, S.NoiseRemoval);
                    DateTime started = DateTime.UtcNow;
                    engine.Failed += msg =>
                    {
                        try
                        {
                            invoker.BeginInvoke((MethodInvoker)delegate
                            {
                                if (voice != engine) return;
                                voice.Stop(); voice = null; voiceError = msg;
                                if ((DateTime.UtcNow - started).TotalMinutes > 1) voiceFails = 0;   // it ran fine for a while
                                voiceRetryAt = DateTime.UtcNow.AddSeconds(Math.Min(300, 10 << Math.Min(voiceFails, 5)));
                                voiceFails++;
                                UpdateUi();
                            });
                        }
                        catch { }
                    };
                    voice = engine;
                    voiceMicId = mic.Id;
                    voiceMicName = mic.Name;
                    voice.Start();
                    Log.Write("Voice effects: " + mic.Name + " -> " + output.Name);
                }
            }
            UpdateUi();
        }

        // ---------- Automatic level ----------

        AutoLevel autoLevel = new AutoLevel();
        readonly System.Windows.Forms.Timer levelTimer = new System.Windows.Forms.Timer { Interval = 100 };
        static readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        string voiceMicId;                      // the microphone the running effects use
        DateTime lastOverload = DateTime.MinValue;
        bool levelAtMinimum;

        // The microphone hit the top of its range in the last few seconds (only known while the effects run).
        public bool Overloading { get { return (DateTime.UtcNow - lastOverload).TotalSeconds < 5; } }

        // The automatic level wanted to cut, but the microphone's level was already as low as it goes.
        public bool LevelAtMinimum { get { return levelAtMinimum; } }

        // ---------- Mic level in the tray ----------

        TrayMeter trayMeter;                    // null while the setting is off
        MeterWindow meterWin;                   // the larger meter, made the first time it opens
        readonly System.Windows.Forms.Timer bigMeterTimer = new System.Windows.Forms.Timer { Interval = 33 };
        bool meterClick, noMenu;                // what the right-click in progress should open
        DateTime meterClosedAt = DateTime.MinValue;
        string voiceMicName;                    // the microphone the running effects use, for the meter

        public void SetTrayMeter(bool on)
        {
            S.TrayMeter = on;
            S.Save();
            if (on && trayMeter == null) trayMeter = new TrayMeter(ShowMeterIcon);
            if (!on && trayMeter != null)
            {
                trayMeter.Hide();
                trayMeter.Dispose();
                trayMeter = null;
                if (meterWin != null && !meterWin.IsDisposed) meterWin.Hide();     // a pinned one comes back with the setting
            }
            if (on && S.MeterPinned) ShowPinnedMeter();
            UpdateUi();     // the menu's check mark and the Settings switch follow
        }

        void ShowMeterIcon(Icon icon) { tray.Icon = icon ?? currentIcon; }

        // A right-click on the tray icon: the meter by the taskbar, or a pinned one to the front.
        void ShowBigMeter()
        {
            MakeMeterWindow();
            if (meterWin.Visible) { meterWin.Open(false); return; }
            if (voice != null) voice.TakeViewPeak();    // start from now, not from whenever it was last open
            meterWin.Meter.Reset();
            Point pos;
            if (!meterWin.Pinned || !SavedMeterPos(out pos) || !meterWin.PlaceAt(pos)) meterWin.PlaceNear(Cursor.Position);
            meterWin.Open(false);
        }

        // At start-up, or when the setting comes back on: where it was left, without the focus.
        void ShowPinnedMeter()
        {
            MakeMeterWindow();
            if (meterWin.Visible) return;
            if (voice != null) voice.TakeViewPeak();
            meterWin.Meter.Reset();
            Point pos;
            if (!SavedMeterPos(out pos) || !meterWin.PlaceAt(pos))
            {
                // Its screen is gone: by the tray instead.
                Rectangle wa = Screen.PrimaryScreen.WorkingArea;
                meterWin.PlaceNear(new Point(wa.Right - 1, wa.Bottom));
            }
            meterWin.Open(true);
        }

        void MakeMeterWindow()
        {
            if (meterWin != null && !meterWin.IsDisposed) return;
            meterWin = new MeterWindow();
            meterWin.SetPinned(S.MeterPinned);
            meterWin.PinChanged += delegate
            {
                S.MeterPinned = meterWin.Pinned;
                if (meterWin.Pinned) SaveMeterPos();
                S.Save();
            };
            meterWin.Dragged += delegate { SaveMeterPos(); S.Save(); };
            meterWin.VisibleChanged += delegate
            {
                if (meterWin.Visible) { MeterTick(); bigMeterTimer.Start(); }
                else { bigMeterTimer.Stop(); meterClosedAt = DateTime.UtcNow; }
            };
        }

        // About 30 times a second while it's open and Voice effects run, 4 times while they're off.
        void MeterTick()
        {
            if (meterWin == null || meterWin.IsDisposed) { bigMeterTimer.Stop(); return; }
            bool live = voice != null;
            bigMeterTimer.Interval = live ? 33 : 250;
            meterWin.Meter.SetMic(live ? voiceMicName : null);
            if (live) meterWin.Meter.Push(voice.TakeViewPeak());
            meterWin.CheckFocus();
        }

        void SaveMeterPos()
        {
            Point p = meterWin.Location;
            S.MeterPos = p.X.ToString(CultureInfo.InvariantCulture) + "," + p.Y.ToString(CultureInfo.InvariantCulture);
        }

        bool SavedMeterPos(out Point p)
        {
            p = Point.Empty;
            string[] f = (S.MeterPos ?? "").Split(',');
            int x, y;
            if (f.Length != 2 || !int.TryParse(f[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out x)
                || !int.TryParse(f[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out y)) return false;
            p = new Point(x, y);
            return true;
        }

        public void SetAutoLevel(bool on)
        {
            S.AutoLevel = on;
            S.Save();
            autoLevel = new AutoLevel();
            levelAtMinimum = false;
        }

        void LevelTick()
        {
            if (voice == null) { if (trayMeter != null) trayMeter.Hide(); return; }
            float peak; bool clipped;
            voice.TakeLevel(out peak, out clipped);
            if (trayMeter != null) trayMeter.Push(peak, clipped);
            if (clipped || peak >= -1) lastOverload = DateTime.UtcNow;
            if (!S.AutoLevel || Program.Preview || voiceMicId == null) return;
            float delta = autoLevel.Update(clock.Elapsed.TotalSeconds, peak, clipped);
            if (delta == 0) return;
            float db, lo, hi; bool hardware;
            if (!Audio.GetLevelDb(voiceMicId, out db, out lo, out hi, out hardware)) return;
            float to = Math.Max(lo, Math.Min(hi, db + delta));
            levelAtMinimum = delta < 0 && db <= lo + 0.1f;
            if (Math.Abs(to - db) < 0.1f) return;
            Audio.SetLevelDb(voiceMicId, to);
            autoLevel.Shift(to - db);
            Log.Write(string.Format("Automatic level: {0:0.0} to {1:0.0} dB (peak {2:0.0} dBFS{3})", db, to, peak, clipped ? ", clipped" : ""));
            if (form != null && !form.IsDisposed) form.MicLevelChanged(voiceMicId);
        }

        // The worker found a device, lost one, or read new values or battery levels.
        void OnLogiChanged()
        {
            foreach (var d in logi.Devices)
            {
                int before;
                bool known = lastBattery.TryGetValue(d.Wpid, out before);
                if (d.Battery >= 0) lastBattery[d.Wpid] = d.Battery;
                // Warn when it falls to 20% (the 5-20% step on devices that report steps), and again at 5%.
                if (known && d.Battery >= 0 && d.Charge == 0 && (Crossed(before, d.Battery, 20) || Crossed(before, d.Battery, 5)))
                    tray.ShowBalloonTip(5000, d.Name + " battery is low",
                        "It has " + d.BatteryText + " left. Charge it or change the batteries " + (d.Battery <= 5 ? "now." : "soon."), ToolTipIcon.Warning);
            }
            UpdateUi();
            if (form != null && !form.IsDisposed) form.DevicesChanged();
        }

        static bool Crossed(int before, int now, int level) { return before > level && now <= level; }

        // One line per paired mouse or keyboard, for the tray menu.
        static string DeviceLine(LogiDevice d)
        {
            if (!d.Online) return d.Name + " · asleep or off";
            if (d.Battery < 0) return d.Name;
            return d.Name + " · " + d.BatteryText + (d.Charge == 1 ? ", charging" : d.Charge == 2 ? ", charged" : "");
        }

        void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode != PowerModes.Resume) return;
            invoker.BeginInvoke((MethodInvoker)delegate
            {
                var t = new System.Windows.Forms.Timer { Interval = 3000 };
                t.Tick += delegate { t.Stop(); t.Dispose(); remap.Rehook(); CheckDevices(true); };
                t.Start();
            });
        }

        void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (e.Reason != SessionSwitchReason.SessionUnlock) return;
            try { invoker.BeginInvoke((MethodInvoker)delegate { remap.Rehook(); }); } catch { }
        }

        // ---------- Theme ----------

        // Windows switched between dark and light mode, or the accent colour changed.
        void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            try { invoker.BeginInvoke((MethodInvoker)delegate { themeTimer.Stop(); themeTimer.Start(); }); } catch { }
        }

        void ApplyThemeChange()
        {
            if (!Ui.LoadTheme()) return;
            if (form != null && !form.IsDisposed) form.Rebuild();
            if (meterWin != null && !meterWin.IsDisposed) meterWin.Retheme();
            UpdateUi();
        }

        // ---------- Startup ----------

        public bool StartWithWindows
        {
            get
            {
                if (Program.Preview) return previewStartup;
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                    return k != null && k.GetValue(RunValue) != null;
            }
            set
            {
                if (Program.Preview) { previewStartup = value; return; }
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (value) k.SetValue(RunValue, "\"" + Application.ExecutablePath + "\" --tray");
                    else k.DeleteValue(RunValue, false);
                }
            }
        }

        // ---------- UI ----------

        public string StatusText()
        {
            string cam = cameraInUse
                ? "Camera on" + (cameraApps.Count > 0 ? " (" + string.Join(", ", cameraApps) + ")" : "")
                : "Camera off";
            string light = !LightConnected ? "no light found" : (lightOn ? "light on" : "light off");
            return cam + " · " + light;
        }

        void UpdateUi()
        {
            miStatus.Text = StatusText();
            miPower.Checked = lightOn;
            miPower.Enabled = LightConnected;
            miSmart.Checked = S.SmartActivation;
            msBright.Value = S.BrightnessPct;
            msTemp.Value = S.TemperatureK;
            int active = ActivePreset();
            for (int i = 0; i < miPresets.DropDownItems.Count; i++)
            {
                var p = miPresets.DropDownItems[i] as ToolStripMenuItem;
                if (p != null) p.Checked = i == active;
            }
            miPreview.Checked = form != null && !form.IsDisposed && form.PreviewOn;
            miVoice.Checked = S.VoiceOn;
            miTrayMeter.Checked = S.TrayMeter;
            string voicePreset = S.Voice.PresetName();
            foreach (ToolStripMenuItem p in miVoicePresets.DropDownItems) p.Checked = p.Text == voicePreset;

            // Paired mouse and keyboard, with battery levels, under the status line.
            List<LogiDevice> devs = logi != null ? logi.Devices : new List<LogiDevice>();
            while (miDevices.Count > devs.Count)
            {
                menu.Items.Remove(miDevices[miDevices.Count - 1]);
                miDevices.RemoveAt(miDevices.Count - 1);
            }
            while (miDevices.Count < devs.Count)
            {
                var mi = new ToolStripMenuItem("") { Enabled = false };
                menu.Items.Insert(1 + miDevices.Count, mi);
                miDevices.Add(mi);
            }
            var batteries = new List<string>();
            for (int i = 0; i < devs.Count; i++)
            {
                miDevices[i].Text = DeviceLine(devs[i]);
                if (devs[i].Online && devs[i].Battery >= 0) batteries.Add(devs[i].KindName + " " + devs[i].Battery + "%");
            }

            // A tray tooltip holds at most 63 characters. To make room for the battery line, the
            // app name goes first, and only then is the status shortened.
            string status = StatusText();
            string tip = Program.Name + " – " + status;
            string extra = batteries.Count > 0 ? "\n" + string.Join(" · ", batteries) : "";
            if (extra.Length > 40) extra = "";
            int room = 63 - extra.Length;
            if (tip.Length > room) tip = status;
            if (tip.Length > room) tip = tip.Substring(0, room - 1) + "…";
            tray.Text = tip + extra;

            string iconKey = lightOn + "|" + cameraInUse + "|" + LightConnected;
            if (iconKey != lastIconKey)
            {
                lastIconKey = iconKey;
                Icon old = currentIcon;
                currentIcon = IconArt.MakeIcon(SystemInformation.SmallIconSize.Width, lightOn, cameraInUse, !LightConnected);
                if (trayMeter == null || !trayMeter.Showing) tray.Icon = currentIcon;
                if (old != null) old.Dispose();
            }
            if (form != null && !form.IsDisposed) { form.RefreshStatus(); form.RefreshVoice(); }
        }

        // NotifyIcon only opens its menu by itself on a right-click. Its own private method puts the
        // menu by the taskbar and makes it close when you click somewhere else, so use that.
        static readonly System.Reflection.MethodInfo showContextMenu = typeof(NotifyIcon).GetMethod("ShowContextMenu",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

        void ShowTrayMenu()
        {
            if (showContextMenu != null)
            {
                try { showContextMenu.Invoke(tray, null); return; }
                catch (Exception ex) { Log.Write("Tray menu: " + ex.GetBaseException().Message); }
            }
            (tray.ContextMenuStrip ?? menu).Show(Cursor.Position);
        }

        public void ShowSettings()
        {
            if (form == null || form.IsDisposed)
            {
                form = new SettingsForm(this);
                form.FormClosed += delegate { form = null; };
                form.Show();
            }
            if (form.WindowState == FormWindowState.Minimized) form.WindowState = FormWindowState.Normal;
            form.Activate();
        }

        // Opens the settings window with the camera preview running, or stops a running preview.
        void TogglePreview()
        {
            if (form != null && !form.IsDisposed && form.PreviewOn) { form.SetPreviewFromTray(false); return; }
            ShowSettings();
            form.SetPreviewFromTray(true);
        }

        void Exit()
        {
            pollTimer.Stop(); refreshTimer.Stop();
            saveTimer.Stop(); S.Save();
            SensorMonitor.Stop();
            levelTimer.Stop();
            bigMeterTimer.Stop();
            if (voice != null) { voice.Stop(); voice = null; }
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            themeTimer.Stop();
            if (form != null) form.Close();
            tray.Visible = false;
            tray.Dispose();
            if (trayMeter != null) trayMeter.Dispose();
            if (meterWin != null) meterWin.Dispose();
            devWin.DestroyHandle();
            litra.Dispose();
            remap.Dispose();
            logi.Dispose();
            ExitThread();
        }

        // Last resort when the app is about to end on an error: stop the key hook and give the
        // buttons and keys back. Each step is on its own, so one failing doesn't stop the other.
        public void GiveBackDevices()
        {
            try { remap.Dispose(); } catch (Exception ex) { Log.Write("Giving keys back failed: " + ex.Message); }
            try { logi.Dispose(); } catch (Exception ex) { Log.Write("Giving buttons back failed: " + ex.Message); }
        }

        // ---------- Buttons and keys ----------

        // One of Illogic's own actions, for a button or key set to run it.
        public void RunCommand(string id)
        {
            switch (id)
            {
                case "light": if (LightConnected) SetLightManual(!lightOn); break;
                case "preset": if (S.Presets.Count > 0) ApplyPreset((ActivePreset() + 1) % S.Presets.Count); break;
                case "mic": ToggleMicMute(); break;
                case "voice": SetVoiceOn(!S.VoiceOn); break;
                case "settings": ShowSettings(); break;
            }
        }

        // Mutes or unmutes the microphone the voice effects use, for every app.
        void ToggleMicMute()
        {
            AudioDevice mic = PickVoiceMic(Audio.List(true).FindAll(d => !d.IsCableOutput));
            int pct;
            bool muted;
            if (mic == null || !Audio.GetLevel(mic.Id, out pct, out muted)) return;
            Audio.SetMute(mic.Id, !muted);
            if (form != null && !form.IsDisposed) form.MicLevelChanged();
        }

        // The thumb wheel set to the light: a step brighter or dimmer, cooler or warmer.
        public void NudgeLight(int brightness, int kelvin)
        {
            if (brightness != 0) SetBrightness(Math.Max(0, Math.Min(100, S.BrightnessPct + brightness)));
            if (kelvin != 0) SetTemperature(Math.Max(2700, Math.Min(6500, S.TemperatureK + kelvin)));
            UpdateUi();
            if (form != null && !form.IsDisposed) form.ReloadLight();
        }
    }

    // Hidden top-level window that receives WM_DEVICECHANGE broadcasts (plug/unplug).
    class DeviceChangeWindow : NativeWindow
    {
        readonly Action onChange;
        public DeviceChangeWindow(Action onChange)
        {
            this.onChange = onChange;
            CreateHandle(new CreateParams { Caption = Program.Name + "DeviceWatcher" });
        }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0219) onChange();
            base.WndProc(ref m);
        }
    }
}
