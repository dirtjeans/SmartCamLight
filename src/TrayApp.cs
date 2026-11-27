using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SmartCamLight
{
    class TrayApp : ApplicationContext
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunValue = "SmartCamLight";

        public readonly Settings S;
        readonly LitraManager litra = new LitraManager();
        readonly LogiManager logi;
        readonly List<ToolStripMenuItem> miDevices = new List<ToolStripMenuItem>();
        readonly Dictionary<string, int> lastBattery = new Dictionary<string, int>();
        readonly NotifyIcon tray;
        readonly ContextMenuStrip menu;
        readonly ToolStripMenuItem miStatus, miPower, miSmart, miPresets, miPreview;
        readonly MenuSlider msBright, msTemp;
        readonly System.Windows.Forms.Timer pollTimer, refreshTimer, debounceTimer, camApplyTimer, saveTimer, themeTimer;
        readonly DeviceChangeWindow devWin;
        readonly Control invoker;
        SettingsForm form;
        Icon currentIcon;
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

            menu.Items.Add(miStatus);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(miPower);
            menu.Items.Add(miSmart);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new MenuSliderItem(msBright));
            menu.Items.Add(new MenuSliderItem(msTemp));
            menu.Items.Add(miPresets);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(miPreview);
            menu.Items.Add(new ToolStripMenuItem("Settings…", null, delegate { ShowSettings(); }));
            menu.Items.Add(new ToolStripMenuItem("Exit", null, delegate { Exit(); }));
            // Styled on every opening: the taskbar's monitor can have a different scale than the
            // settings window's, and the theme may have changed.
            menu.Opening += delegate { UpdateUi(); MenuRenderer.Apply(menu, Ui.ScaleAt(Cursor.Position)); };
            MenuRenderer.Apply(menu, Ui.S);

            saveTimer = new System.Windows.Forms.Timer { Interval = 500 };
            saveTimer.Tick += delegate { saveTimer.Stop(); S.Save(); };

            tray = new NotifyIcon { ContextMenuStrip = menu, Text = "SmartCamLight", Visible = true };
            tray.MouseClick += delegate (object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) ShowSettings(); };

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

            // Mouse and keyboard on the Unifying receiver: found and set up in the background.
            logi = new LogiManager(S, invoker);
            logi.Changed += OnLogiChanged;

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
                tray.ShowBalloonTip(4000, "SmartCamLight is running", "It lives in the system tray. Click the icon for settings.", ToolTipIcon.Info);
            }
            if (showSettings) ShowSettings();
        }

        // ---------- Smart activation ----------

        List<string> FilteredApps()
        {
            var ignore = S.IgnoreSet();
            ignore.Add("SmartCamLight");
            ignore.Add(ownProcess);   // whatever this build's exe is called
            var list = CameraUsage.GetActiveApps();
            list.RemoveAll(a => ignore.Contains(a));
            if (previewActive) list.Add("SmartCamLight preview");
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

        // The worker found a device, lost one, or read new values or battery levels.
        void OnLogiChanged()
        {
            foreach (var d in logi.Devices)
            {
                int before;
                bool known = lastBattery.TryGetValue(d.Wpid, out before);
                if (d.Battery >= 0) lastBattery[d.Wpid] = d.Battery;
                if (known && before > 10 && d.Battery >= 0 && d.Battery <= 10 && d.Charge == 0)
                    tray.ShowBalloonTip(5000, d.Name + " battery is low",
                        "It has " + d.Battery + "% left. Charge it or change the batteries soon.", ToolTipIcon.Warning);
            }
            UpdateUi();
            if (form != null && !form.IsDisposed) form.DevicesChanged();
        }

        // One line per paired mouse or keyboard, for the tray menu.
        static string DeviceLine(LogiDevice d)
        {
            if (!d.Online) return d.Name + " · asleep or off";
            if (d.Battery < 0) return d.Name;
            return d.Name + " · " + d.Battery + "%" + (d.Charge == 1 ? ", charging" : d.Charge == 2 ? ", charged" : "");
        }

        void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode != PowerModes.Resume) return;
            invoker.BeginInvoke((MethodInvoker)delegate
            {
                var t = new System.Windows.Forms.Timer { Interval = 3000 };
                t.Tick += delegate { t.Stop(); t.Dispose(); CheckDevices(true); };
                t.Start();
            });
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
            string tip = "SmartCamLight – " + status;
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
                tray.Icon = currentIcon;
                if (old != null) old.Dispose();
            }
            if (form != null && !form.IsDisposed) form.RefreshStatus();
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
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            themeTimer.Stop();
            if (form != null) form.Close();
            tray.Visible = false;
            tray.Dispose();
            devWin.DestroyHandle();
            litra.Dispose();
            logi.Dispose();
            ExitThread();
        }
    }

    // Hidden top-level window that receives WM_DEVICECHANGE broadcasts (plug/unplug).
    class DeviceChangeWindow : NativeWindow
    {
        readonly Action onChange;
        public DeviceChangeWindow(Action onChange)
        {
            this.onChange = onChange;
            CreateHandle(new CreateParams { Caption = "SmartCamLightDeviceWatcher" });
        }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0219) onChange();
            base.WndProc(ref m);
        }
    }
}
