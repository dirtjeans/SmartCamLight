using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Illogic
{
    class SettingsForm : Form, IMessageFilter
    {
        readonly TrayApp app;
        bool loading;
        int current = -1;

        NavPane nav;
        ScrollPage[] pages;

        // Light page
        HeroCard hero;
        SliderRow rowBright, rowTemp, rowDelay;
        ChipsRow presets;
        Toggle tSmart;
        public static readonly int[] PresetK = { 2700, 3500, 4500, 5600, 6500 };
        public static readonly string[] PresetNames = { "Warm", "Soft", "Neutral", "Daylight", "Cool" };

        // Camera page
        ScrollPage camPage;
        DropDown ddCam;
        bool camLoaded;
        UvcCamera cam;
        readonly List<SliderRow> camRows = new List<SliderRow>();
        const int CamFixedItems = 2;

        // Microphone page
        const int MicPage = 2;
        bool audioLoaded;
        Toggle tVoice, tMute;
        SettingRow rowVoice, rowTest, rowPresetInfo;
        OptionalRow rowCable;
        DropDown ddMic, ddOut;
        SliderRow rowMicLevel;
        LevelMeter meter;
        ChipsRow voicePresets;
        FlatButton btnRecord, btnPlayFx, btnPlayDry;
        readonly List<SliderRow> voiceRows = new List<SliderRow>();
        readonly Timer meterTimer = new Timer { Interval = 33 };
        string micLevelId;
        // "Test your voice": the clip lives only in memory.
        ClipRecorder recorder;
        ClipPlayer player;
        float[] clip;
        int clipPeakDb;                 // the test clip's loudest moment, in dBFS
        TestClip playing;
        FlatButton playingButton;
        DateTime recordStart, playStart;
        const int TestSeconds = 5;

        // General page
        Toggle tStartup;

        // Live camera preview, shared by the Light and Camera pages
        CameraFeed feed;
        string feedNotice;
        bool previewOn;
        volatile bool framePending;
        Size lastFrame;
        Toggle tPreviewLight, tPreviewCam;
        PreviewPane paneLight, paneCam;
        Card previewCardLight, previewCardCam;

        public SettingsForm(TrayApp app)
        {
            this.app = app;
            AutoScaleMode = AutoScaleMode.None;
            Text = Program.Preview ? Program.Name + " (preview)" : Program.Name;
            Icon = IconArt.MakeIcon(32, true, false, false);
            StartPosition = FormStartPosition.Manual;

            // Open on the monitor the pointer is on, at that monitor's scale.
            Screen screen = Screen.FromPoint(Cursor.Position);
            Ui.SetScale(Ui.ScaleAt(Cursor.Position));
            BuildUi();

            Rectangle area = screen.WorkingArea;
            ClientSize = new Size(Math.Min(Ui.Px(920), area.Width - Ui.Px(48)), Math.Min(Ui.Px(680), area.Height - Ui.Px(72)));
            MinimumSize = MinSize();
            Location = new Point(area.X + (area.Width - Width) / 2, area.Y + (area.Height - Height) / 2);

            Application.AddMessageFilter(this);
            meterTimer.Tick += delegate { UpdateMeter(); };
            FormClosed += delegate
            {
                Application.RemoveMessageFilter(this);
                meterTimer.Stop();
                if (recorder != null) recorder.Cancel();
                if (player != null) player.Stop();
                StopFeed();
                this.app.SetPreviewActive(false);
                CloseCamera();
                Ui.ReleaseSurface();
            };
            SelectPage(0, false);
        }

        Size MinSize() { return SizeFromClientSize(new Size(Ui.Px(660), Ui.Px(440))); }

        void BuildUi()
        {
            SuspendLayout();
            BackColor = Ui.Glass ? Color.Black : Ui.Back;
            ForeColor = Ui.Text;
            Font = Ui.Body;

            var content = new Backdrop { Dock = DockStyle.Fill };
            camLoaded = false;
            audioLoaded = false;
            voiceRows.Clear();
            camPage = BuildCameraPage();
            pages = new[] { BuildLightPage(), camPage, BuildMicPage(), BuildGeneralPage() };
            foreach (var p in pages) { p.Visible = false; content.Controls.Add(p); }

            nav = new NavPane();
            nav.AddItem(G.Light, "Light");
            nav.AddItem(G.Camera, "Camera");
            nav.AddItem(G.Mic, "Microphone");
            nav.AddItem(G.Settings, "General");
            nav.SelectedChanged += delegate { SelectPage(nav.SelectedIndex, true); };

            Controls.Add(content);
            Controls.Add(nav);
            ResumeLayout(true);
            ActiveControl = nav;   // keyboard focus starts on the navigation, not on the power button

            ReloadLight();
            ReloadVoice();
            RefreshStatus();
            SyncPreview(true);   // a running preview carries over into the rebuilt pages
        }

        // ================= Camera preview =================

        // Turns the live preview on or off. It uses the camera chosen on the Camera page.
        void SetPreview(bool on)
        {
            StopFeed();
            feedNotice = null;
            if (on)
            {
                CamDevice device = null;
                try { device = UvcCamera.Pick(UvcCamera.ListDevices(), app.S.CameraId); }
                catch (Exception ex) { Log.Write("Preview: " + ex.Message); }
                if (device == null) feedNotice = "No camera found. Plug in your webcam and try again.";
                else
                {
                    feed = new CameraFeed(device, PreviewPane.ShownWidth);
                    feed.Changed = OnFeedChanged;
                }
            }
            previewOn = on;
            // The preview counts as camera use, so smart activation lights you the way it will in a call.
            app.SetPreviewActive(feed != null);
            SyncPreview(false);
            if (on && current >= 0) pages[current].EnsureVisible(current == 1 ? previewCardCam : previewCardLight);
        }

        public bool PreviewOn { get { return previewOn; } }

        // From the tray menu: the preview opens on the Light page, beside the light controls.
        public void SetPreviewFromTray(bool on)
        {
            if (on && current != 0 && current != 1) SelectPage(0, false);
            if (on != previewOn) SetPreview(on);
        }

        void StopFeed()
        {
            if (feed != null) { feed.Dispose(); feed = null; }
            lastFrame = Size.Empty;
        }

        // Pushes the preview state into the controls on both pages.
        void SyncPreview(bool instant)
        {
            foreach (Toggle t in new[] { tPreviewLight, tPreviewCam })
            {
                if (instant) t.SetInstant(previewOn); else t.Checked = previewOn;
            }
            paneLight.Set(feed, feedNotice, previewOn);
            paneCam.Set(feed, feedNotice, previewOn);
            if (current >= 0) pages[current].Relayout();
        }

        // Called on the camera thread for every new frame; repaints at most once per message loop turn.
        void OnFeedChanged()
        {
            if (framePending || IsDisposed || !IsHandleCreated) return;
            framePending = true;
            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    framePending = false;
                    if (feed == null || current < 0) return;
                    if (feed.Error != null) app.SetPreviewActive(false);
                    Size size = feed.FrameSize;
                    if (size != lastFrame) { lastFrame = size; pages[current].Relayout(); }   // proportions now known
                    PreviewPane pane = current == 0 ? paneLight : current == 1 ? paneCam : null;
                    if (pane != null) pane.Invalidate();
                });
            }
            catch { framePending = false; }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            // A minimized window should not keep the camera busy.
            if (WindowState == FormWindowState.Minimized && previewOn) SetPreview(false);
        }

        // Rebuilds the interface after the theme or the display scale changed. All state lives in
        // the app and its settings, so the controls can simply be recreated.
        public void Rebuild()
        {
            int page = Math.Max(0, current);
            CloseCamera();
            camRows.Clear();
            var old = new List<Control>();
            foreach (Control c in Controls) old.Add(c);
            Controls.Clear();
            foreach (var c in old) c.Dispose();
            current = -1;
            BuildUi();
            SelectPage(page, false);
            if (IsHandleCreated) Ui.ThemeWindow(Handle);
            Invalidate(true);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // Safety net: the window came up on a monitor with another scale than it was built for.
            float actual = Ui.ScaleOf(Handle);
            if (Math.Abs(actual - Ui.S) > 0.01f)
            {
                MinimumSize = Size.Empty;
                Ui.SetScale(actual);
                Rebuild();
                MinimumSize = MinSize();
            }
            Ui.ThemeWindow(Handle);
        }

        protected override void OnPaintBackground(PaintEventArgs e) { Ui.Erase(e); }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (current >= 0) pages[current].Relayout();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x02E0)   // WM_DPICHANGED: the window moved to a monitor with a different scale
            {
                float scale = (int)(m.WParam.ToInt64() & 0xFFFF) / 96f;
                var r = (Ui.RECT)Marshal.PtrToStructure(m.LParam, typeof(Ui.RECT));
                MinimumSize = Size.Empty;
                if (Math.Abs(scale - Ui.S) > 0.01f) { Ui.SetScale(scale); Rebuild(); }
                Bounds = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
                MinimumSize = MinSize();
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }

        // Window-wide input handling: the wheel scrolls the page wherever the focus is, and focus
        // rings appear only while the keyboard is being used.
        public bool PreFilterMessage(ref Message m)
        {
            if (!IsHandleCreated) return false;
            switch (m.Msg)
            {
                case 0x020A:   // WM_MOUSEWHEEL
                    if (current < 0 || !Ui.IsInWindow(m.HWnd, Handle)) return false;
                    pages[current].Wheel((short)((m.WParam.ToInt64() >> 16) & 0xFFFF));
                    return true;

                case 0x0100:   // WM_KEYDOWN
                    int key = (int)m.WParam.ToInt64();
                    if ((key == 9 || (key >= 37 && key <= 40)) && Ui.IsInWindow(m.HWnd, Handle))
                    {
                        SetKeyFocus(true);
                        if (key == 9) BeginInvoke((MethodInvoker)RevealFocus);
                    }
                    return false;

                case 0x0201: case 0x0204: case 0x00A1:   // mouse buttons
                    SetKeyFocus(false);
                    return false;
            }
            return false;
        }

        static void SetKeyFocus(bool on)
        {
            if (Ui.KeyFocus == on) return;
            Ui.KeyFocus = on;
            Control f = Ui.FocusedControl();
            if (f != null) f.Invalidate();
        }

        void RevealFocus()
        {
            Control f = Ui.FocusedControl();
            if (f != null && current >= 0) pages[current].EnsureVisible(f);
        }

        void SelectPage(int i, bool animate)
        {
            if (i == current) return;
            current = i;
            nav.SelectedIndex = i;
            for (int j = 0; j < pages.Length; j++) pages[j].Visible = j == i;
            if (i == 1 && !camLoaded) LoadCameras();
            if (i == MicPage) { if (!audioLoaded) LoadAudioDevices(); else LoadMicLevel(); meterTimer.Start(); }
            else { meterTimer.Stop(); meter.Idle(); }
            pages[i].Relayout();
            if (animate) pages[i].PlayEntrance();
        }

        static TextBlock Title(string t) { return new TextBlock(t, Ui.PageTitle, Ui.Text, 4, 0); }
        static TextBlock Section(string t) { return new TextBlock(t, Ui.Semibold, Ui.Text, 0, 0); }

        // ================= Light =================

        ScrollPage BuildLightPage()
        {
            var p = new ScrollPage();
            p.Add(Title("Light"), 0);

            hero = p.Add(new HeroCard(), 14);
            hero.PowerClicked += delegate { if (app.LightConnected) app.SetLightManual(!app.LightOn); };

            p.Add(Section("Adjust"), 24);
            var adj = p.Add(new Card(), 8);
            previewCardLight = adj;
            tPreviewLight = new Toggle(true);
            tPreviewLight.Toggled += delegate { SetPreview(tPreviewLight.Checked); };
            adj.Add(new SettingRow(G.Webcam, "Camera preview", "See how your lighting looks on camera while you adjust it", tPreviewLight));
            paneLight = adj.Add(new PreviewPane());
            rowBright = adj.Add(new SliderRow(G.Brightness, "Brightness", 0, 100, 1, false));
            rowBright.Format = v => v + "%";
            rowBright.Slider.ValueChanged += delegate
            {
                if (loading) return;
                app.SetBrightness(rowBright.Slider.Value);
                UpdateHero();
            };

            rowTemp = adj.Add(new SliderRow(G.Color, "Colour temperature", 2700, 6500, 100, false));
            rowTemp.Format = v => v + " K";
            rowTemp.Slider.Gradient = new[] { Ui.Tint(2700), Ui.Tint(3650), Ui.Tint(4600), Ui.Tint(5550), Ui.Tint(6500) };
            rowTemp.Slider.ValueChanged += delegate
            {
                if (loading) return;
                app.SetTemperature(rowTemp.Slider.Value);
                UpdatePresets(); UpdateHero();
            };

            presets = adj.Add(new ChipsRow("Presets"));
            for (int i = 0; i < PresetK.Length; i++)
            {
                int k = PresetK[i];
                var chip = presets.AddChip(PresetNames[i]);
                chip.Click += delegate
                {
                    app.SetTemperature(k);
                    loading = true; rowTemp.Slider.Value = k; loading = false;
                    rowTemp.Invalidate(); UpdatePresets(); UpdateHero();
                };
            }

            p.Add(Section("Smart activation"), 24);
            var smart = p.Add(new Card(), 8);
            tSmart = new Toggle(true);
            tSmart.Toggled += delegate
            {
                app.SetSmart(tSmart.Checked);
                rowDelay.Enabled = tSmart.Checked;
            };
            smart.Add(new SettingRow(G.Video, "Turn on with camera",
                "The light switches on when any app starts using a camera, and off again when it stops.", tSmart));
            rowDelay = smart.Add(new SliderRow(G.Timer, "Turn off delay", 0, 30, 1, false));
            rowDelay.Format = v => v == 0 ? "Instantly" : v + " s after camera stops";
            rowDelay.Slider.ValueChanged += delegate { if (!loading) app.SetOffDelay(rowDelay.Slider.Value); };
            return p;
        }

        public void ReloadLight()
        {
            loading = true;
            rowBright.Slider.Value = app.S.BrightnessPct;
            rowTemp.Slider.Value = app.S.TemperatureK;
            rowDelay.Slider.Value = app.S.OffDelaySec;
            tSmart.SetInstant(app.S.SmartActivation);
            rowDelay.Enabled = app.S.SmartActivation;
            loading = false;
            rowBright.Invalidate(); rowTemp.Invalidate(); rowDelay.Invalidate();
            UpdatePresets(); UpdateHero();
        }

        void UpdatePresets()
        {
            for (int i = 0; i < presets.Chips.Count; i++) presets.Chips[i].Selected = PresetK[i] == app.S.TemperatureK;
        }

        void UpdateHero()
        {
            bool ok = app.LightConnected;
            string model = app.LightDescription.Replace(" connected", "");
            string title = !ok ? "No light connected" : app.LightOn ? "Light is on" : "Light is off";
            string sub = ok ? model + "  ·  " + app.S.BrightnessPct + "%  ·  " + app.S.TemperatureK + " K" : "Plug in your Litra light to control it";
            string status = app.CameraInUse
                ? "Camera in use" + (app.CameraApps.Count > 0 ? " by " + string.Join(", ", app.CameraApps) : "")
                : "Camera not in use";
            if (!app.S.SmartActivation) status += "  ·  smart activation off";
            hero.SetInfo(title, sub, status, app.CameraInUse ? Ui.Red : Ui.Text3);
            hero.SetState(app.LightOn, ok, app.S.TemperatureK, app.S.BrightnessPct);
        }

        public void RefreshStatus()
        {
            UpdateHero();
            bool ok = app.LightConnected;
            rowBright.Enabled = rowTemp.Enabled = ok;
            nav.SetStatus(
                app.CameraInUse ? "Camera on" : "Camera off", app.CameraInUse ? Ui.Red : Ui.Text3,
                !ok ? "No light found" : app.LightOn ? "Light on" : "Light off", ok && app.LightOn ? Ui.Accent : Ui.Text3);
        }

        // ================= Camera =================

        ScrollPage BuildCameraPage()
        {
            var p = new ScrollPage();
            p.Add(Title("Camera"), 0);
            var devCard = p.Add(new Card(), 14);
            ddCam = new DropDown { Placeholder = "No camera" };
            ddCam.SelectionChanged += delegate
            {
                var d = ddCam.SelectedItem as CamDevice;
                if (d == null) return;
                if (app.S.CameraId != d.Id) { app.S.CameraId = d.Id; app.S.CamValues.Clear(); app.S.Save(); }
                OpenCamera(d);
                if (previewOn) SetPreview(true);   // follow the newly chosen camera
            };
            devCard.Add(new SettingRow(G.Camera, "Device", "The webcam whose picture you want to adjust", ddCam));
            previewCardCam = devCard;
            tPreviewCam = new Toggle(true);
            tPreviewCam.Toggled += delegate { SetPreview(tPreviewCam.Checked); };
            devCard.Add(new SettingRow(G.Webcam, "Preview", "Watch the picture while you adjust it", tPreviewCam));
            paneCam = devCard.Add(new PreviewPane());
            return p;
        }

        void LoadCameras()
        {
            camLoaded = true;
            try
            {
                var devices = UvcCamera.ListDevices();
                CamDevice pick = UvcCamera.Pick(devices, app.S.CameraId);
                ddCam.SetItems(devices.ConvertAll(d => (object)d), pick);
                if (pick != null)
                {
                    if (string.IsNullOrEmpty(app.S.CameraId)) { app.S.CameraId = pick.Id; app.S.Save(); }
                    OpenCamera(pick);
                }
                else ShowCamMessage("No camera found. Plug in your webcam and it will show up here.");
            }
            catch (Exception ex)
            {
                ShowCamMessage("Could not list cameras: " + ex.Message);
                Log.Write("LoadCameras: " + ex);
            }
        }

        public void CameraListChanged() { if (camLoaded) LoadCameras(); }

        void CloseCamera() { if (cam != null) { cam.Dispose(); cam = null; } }

        void ShowCamMessage(string msg)
        {
            CloseCamera();
            camRows.Clear();
            camPage.ClearItems(CamFixedItems);
            camPage.Add(new TextBlock(msg, Ui.Body, Ui.Text2, 0, 0), 20);
            camPage.Relayout();
        }

        static readonly string[][] Groups =
        {
            new[] { "Picture", "VPA.0", "VPA.1", "VPA.3", "VPA.2", "VPA.4", "VPA.5" },
            new[] { "Exposure & colour", "VPA.7", "CC.4", "VPA.9", "VPA.8" },
            new[] { "Lens & framing", "CC.3", "CC.6", "CC.0", "CC.1", "CC.2", "CC.5" },
        };

        static Func<int, string> FormatFor(CamProp p)
        {
            if (p.Key == "VPA.7") return v => v + " K";
            if (p.Key == "CC.4") return v => v <= 0 ? "1/" + (1 << Math.Min(30, -v)) + " s" : (1 << Math.Min(30, v)) + " s";
            if (p.Key == "CC.0" || p.Key == "CC.1" || p.Key == "CC.2") return v => v + "°";
            if (p.Key == "CC.3") return v => v == 0 ? "None" : v.ToString();
            return v => v.ToString();
        }

        void OpenCamera(CamDevice dev)
        {
            CloseCamera();
            camRows.Clear();
            try { cam = UvcCamera.Open(dev); }
            catch (Exception ex) { Log.Write("OpenCamera: " + ex); }
            if (cam == null) { ShowCamMessage("Could not open " + dev.Name + "."); return; }

            var props = new Dictionary<string, CamProp>();
            foreach (var pr in cam.GetProps()) props[pr.Key] = pr;
            if (props.Count == 0) { ShowCamMessage("This camera has no adjustable settings."); return; }

            camPage.SuspendLayout();
            camPage.ClearItems(CamFixedItems);
            foreach (var group in Groups)
            {
                Card card = null;
                for (int i = 1; i < group.Length; i++)
                {
                    CamProp p;
                    if (!props.TryGetValue(group[i], out p)) continue;
                    if (card == null)
                    {
                        camPage.Add(Section(group[0]), 24);
                        card = camPage.Add(new Card(), 8);
                    }
                    card.Add(MakeCamRow(p));
                }
            }

            camPage.Add(Section("Tools"), 24);
            var tools = camPage.Add(new Card(), 8);
            var btnReset = new FlatButton("Reset", null, false);
            btnReset.Click += delegate { ResetCamera(); };
            tools.Add(new SettingRow(G.Reset, "Reset to defaults", "Restore the camera's factory picture settings", btnReset));
            var btnDriver = new FlatButton("Open", null, false);
            btnDriver.Click += delegate
            {
                if (cam == null) return;
                // Driver dialogs rarely handle per-monitor DPI: let Windows scale this one.
                IntPtr dpi = Ui.BeginSystemDpi();
                try { cam.ShowDriverDialog(Handle); }
                finally { Ui.EndSystemDpi(dpi); }
                ReadCameraValues();
            };
            tools.Add(new SettingRow(G.Sliders, "Driver settings", "Open the camera driver's own settings dialog", btnDriver));

            camPage.Add(new TextBlock("Your changes are saved and re-applied whenever the camera reconnects. " +
                "AI tracking, framing, HDR and gestures are OBSBOT features; use OBSBOT Center for those.",
                Ui.Small, Ui.Text3, 0, 0), 16);
            camPage.ResumeLayout();
            ReadCameraValues();
            camPage.Relayout();
        }

        SliderRow MakeCamRow(CamProp p)
        {
            var row = new SliderRow(null, p.Name, p.Min, p.Max, p.Step, p.CanAuto);
            row.Format = FormatFor(p);
            row.Tag2 = p;
            row.Slider.ValueChanged += delegate
            {
                if (loading || cam == null) return;
                int v = row.Slider.Value;
                cam.Set(p, v, false);
                app.S.CamValues[p.Key] = v + ",0";
                app.SaveSoon();
            };
            if (row.Auto != null)
            {
                row.Auto.Toggled += delegate
                {
                    if (loading || cam == null) return;
                    int v = row.Slider.Value;
                    cam.Set(p, v, row.Auto.Checked);
                    app.S.CamValues[p.Key] = v + (row.Auto.Checked ? ",1" : ",0");
                    app.SaveSoon();
                };
            }
            camRows.Add(row);
            return row;
        }

        void ReadCameraValues()
        {
            if (cam == null) return;
            loading = true;
            foreach (var r in camRows)
            {
                var p = (CamProp)r.Tag2;
                int v; bool auto;
                if (cam.Get(p, out v, out auto)) r.Slider.Value = v;
                if (r.Auto != null) r.Auto.SetInstant(auto);
                r.Slider.Enabled = !(r.Auto != null && auto);
                r.Invalidate();
            }
            loading = false;
        }

        void ResetCamera()
        {
            if (cam == null) return;
            foreach (var r in camRows)
            {
                var p = (CamProp)r.Tag2;
                cam.Set(p, p.Default, p.CanAuto);
            }
            app.S.CamValues.Clear();
            app.S.Save();
            ReadCameraValues();
        }

        // ================= Microphone =================

        static readonly Dictionary<string, string> PresetInfo = new Dictionary<string, string>
        {
            { "Natural", "A light touch for calls. Teams and Zoom also level your voice, so the compression stays gentle." },
            { "Broadcast", "The classic radio sound: firm compression, with added warmth, presence and air." },
            { "Warm radio", "The heaviest compression, extra low end and softer highs, for a close, intimate sound." },
            { "Bright podcast", "Crisp and forward: lots of presence and air, with a lighter low end." },
        };

        // Signed numbers with a true minus sign, as Windows Settings shows them.
        static string N(int v) { return v < 0 ? "−" + (-v) : v.ToString(); }
        static string Db(int v) { return (v > 0 ? "+" : "") + N(v) + " dB"; }

        ScrollPage BuildMicPage()
        {
            var p = new ScrollPage();
            p.Add(Title("Microphone"), 0);

            var main = p.Add(new Card(), 14);
            tVoice = new Toggle(true);
            tVoice.Toggled += delegate { app.SetVoiceOn(tVoice.Checked); };
            rowVoice = main.Add(new SettingRow(G.Equalizer, "Voice effects", "", tVoice));
            ddMic = new DropDown { Placeholder = "No microphone" };
            ddMic.SelectionChanged += delegate
            {
                var d = ddMic.SelectedItem as AudioDevice;
                if (d == null) return;
                app.S.VoiceMic = d.Id; app.S.Save();
                if (app.S.VoiceOn) app.RestartVoice();
                LoadMicLevel();
            };
            main.Add(new SettingRow(G.Mic, "Microphone", "The microphone to clean up", ddMic));
            ddOut = new DropDown { Placeholder = "VB-CABLE not installed" };
            ddOut.SelectionChanged += delegate
            {
                var d = ddOut.SelectedItem as AudioDevice;
                if (d == null) return;
                app.S.VoiceOut = d.Id; app.S.Save();
                if (app.S.VoiceOn) app.RestartVoice();
            };
            main.Add(new SettingRow(G.Speaker, "Send to",
                "Choose CABLE Input here, then CABLE Output as the microphone in Teams, Zoom or Discord.", ddOut));
            var get = new FlatButton("Get VB-CABLE", null, false);
            get.Click += delegate { Process.Start("https://vb-audio.com/Cable/"); };
            rowCable = main.Add(new OptionalRow(G.Download, "Install VB-CABLE",
                "Other apps hear the effects through VB-CABLE, a free virtual microphone. Use the ARM64 driver on Snapdragon PCs, then restart.", get));
            meter = main.Add(new LevelMeter());

            p.Add(Section("Microphone level"), 24);
            var lv = p.Add(new Card(), 8);
            rowMicLevel = lv.Add(new SliderRow(G.Mic, "Windows input level", 0, 100, 1, false));
            rowMicLevel.Format = v => v + "%";
            rowMicLevel.Slider.ValueChanged += delegate
            {
                if (!loading && micLevelId != null && !Program.Preview) Audio.SetLevel(micLevelId, rowMicLevel.Slider.Value);
            };
            tMute = new Toggle(true);
            tMute.Toggled += delegate { if (micLevelId != null && !Program.Preview) Audio.SetMute(micLevelId, tMute.Checked); };
            lv.Add(new SettingRow(G.MicOff, "Mute", "Silences this microphone for every app", tMute));
            lv.Add(new SettingRow(G.Info, "Gain knob",
                "On a Yeti, the gain knob on the front sets the real recording level. Aim for input peaks in the green band, between −18 and −6 dB.", null));

            p.Add(Section("Test your voice"), 24);
            var test = p.Add(new Card(), 8);
            rowTest = test.Add(new SettingRow(G.Record, "Record a test", "", null));
            var buttons = test.Add(new ChipsRow("Clip"));
            btnRecord = buttons.AddChip("Record " + TestSeconds + " s");
            btnRecord.Click += delegate { ToggleRecording(); };
            btnPlayFx = buttons.AddChip("Play with effects");
            btnPlayFx.Click += delegate { TogglePlayback(true, btnPlayFx); };
            btnPlayDry = buttons.AddChip("Play original");
            btnPlayDry.Click += delegate { TogglePlayback(false, btnPlayDry); };

            p.Add(Section("Presets"), 24);
            var pc = p.Add(new Card(), 8);
            voicePresets = pc.Add(new ChipsRow("Sound"));
            foreach (string name in VoiceParams.PresetNames)
            {
                string n = name;
                voicePresets.AddChip(n).Click += delegate { app.SetVoicePreset(n); };
            }
            rowPresetInfo = pc.Add(new SettingRow(G.Info, "", "", null));

            p.Add(Section("Tone"), 24);
            var tone = p.Add(new Card(), 8);
            VoiceSlider(tone, "Low cut", "LowCutHz", 0, 200, 10, v => v == 0 ? "Off" : "Below " + v + " Hz");
            VoiceSlider(tone, "Bass", "BassDb", -6, 9, 1, v => Db(v) + " around " + app.S.Voice.BassHz + " Hz");
            VoiceSlider(tone, "Mud", "MudDb", -8, 4, 1, v => Db(v) + " around " + app.S.Voice.MudHz + " Hz");
            VoiceSlider(tone, "Presence", "PresenceDb", -6, 9, 1, v => Db(v) + " around " + (app.S.Voice.PresenceHz / 1000.0).ToString("0.#") + " kHz");
            VoiceSlider(tone, "Air", "AirDb", -6, 9, 1, v => Db(v) + " above " + app.S.Voice.AirHz / 1000 + " kHz");

            p.Add(Section("Dynamics"), 24);
            var dyn = p.Add(new Card(), 8);
            VoiceSlider(dyn, "Noise gate", "GateDb", VoiceParams.GateOff, -20, 1, v => v == VoiceParams.GateOff ? "Off" : "Quieter below " + N(v) + " dB");
            VoiceSlider(dyn, "De-popper", "DePop", 0, 100, 5, v => v == 0 ? "Off" : v + "%");
            VoiceSlider(dyn, "De-esser", "DeEssDb", 0, 12, 1, v => v == 0 ? "Off" : "Up to −" + v + " dB");
            VoiceSlider(dyn, "Compressor threshold", "CompThresholdDb", -40, 0, 1, v => N(v) + " dB");
            VoiceSlider(dyn, "Compressor ratio", "CompRatio10", 10, 100, 5, v => v == 10 ? "Off" : (v / 10.0).ToString("0.#") + ":1");
            VoiceSlider(dyn, "Attack", "CompAttackMs", 1, 50, 1, v => v + " ms");
            VoiceSlider(dyn, "Release", "CompReleaseMs", 20, 500, 10, v => v + " ms");
            VoiceSlider(dyn, "Output level", "OutputDb", -12, 12, 1, Db);
            VoiceSlider(dyn, "Limiter ceiling", "CeilingDb", -6, 0, 1, v => N(v) + " dB");
            return p;
        }

        void VoiceSlider(Card c, string title, string field, int min, int max, int step, Func<int, string> format)
        {
            var r = c.Add(new SliderRow(null, title, min, max, step, false));
            r.Format = format;
            r.Tag2 = field;
            r.Slider.ValueChanged += delegate
            {
                if (loading) return;
                app.S.Voice.Set(field, r.Slider.Value);
                app.VoiceParamsChanged();
                UpdateVoicePresets();
            };
            voiceRows.Add(r);
        }

        public void ReloadVoice()
        {
            loading = true;
            foreach (var r in voiceRows) r.Slider.Value = app.S.Voice.Get((string)r.Tag2);
            loading = false;
            foreach (var r in voiceRows) r.Invalidate();
            UpdateVoicePresets();
            RefreshVoice();
            UpdateTestButtons();
        }

        void UpdateVoicePresets()
        {
            string current = app.S.Voice.PresetName();
            foreach (var chip in voicePresets.Chips) chip.Selected = chip.Text == current;
            string info;
            if (current == null) rowPresetInfo.SetText("Custom", "Your own settings. Pick a preset to start again from it.");
            else if (PresetInfo.TryGetValue(current, out info)) rowPresetInfo.SetText(current, info);
        }

        // The effects' state from the app: on or off, and any problem.
        public void RefreshVoice()
        {
            if (tVoice.Checked != app.S.VoiceOn) { tVoice.SetInstant(app.S.VoiceOn); tVoice.Invalidate(); }
            string desc = app.VoiceProblem;
            if (desc == null)
                desc = app.S.VoiceOn ? "On. Other apps hear the result when they use CABLE Output as their microphone."
                    : "Cleans up your voice like Blue VO!CE and sends it to a virtual microphone for other apps.";
            rowVoice.SetText("Voice effects", desc);
            if (current == MicPage) pages[MicPage].Relayout();
        }

        public void AudioDevicesChanged() { if (audioLoaded) LoadAudioDevices(); }

        void LoadAudioDevices()
        {
            audioLoaded = true;
            List<AudioDevice> mics = Audio.List(true).FindAll(d => !d.IsCableOutput), outs = Audio.List(false);
            ddMic.SetItems(mics.ConvertAll(d => (object)d), app.PickVoiceMic(mics));
            ddOut.SetItems(outs.ConvertAll(d => (object)d), app.PickVoiceOut(outs));
            rowCable.Shown = !outs.Exists(d => d.IsCableInput);
            LoadMicLevel();
            pages[MicPage].Relayout();
        }

        // Reads Windows' level and mute for the chosen microphone; they can change elsewhere.
        void LoadMicLevel()
        {
            var d = ddMic.SelectedItem as AudioDevice;
            micLevelId = d == null ? null : d.Id;
            int pct = 0;
            bool muted = false, ok = d != null && Audio.GetLevel(d.Id, out pct, out muted);
            loading = true;
            rowMicLevel.Slider.Value = pct;
            tMute.SetInstant(muted);
            loading = false;
            rowMicLevel.Enabled = tMute.Enabled = ok;
            rowMicLevel.Invalidate(); tMute.Invalidate();
        }

        void UpdateMeter()
        {
            if (recorder != null)
            {
                meter.Push(VoiceEngine.ToDb(recorder.TakePeak()), -100, 0, 0);
                int left = TestSeconds - (int)(DateTime.UtcNow - recordStart).TotalSeconds;
                rowTest.SetText("Recording…", "Speak as you would in a call. " + Math.Max(1, left) + " s left.");
                return;
            }
            if (playing != null)
            {
                // Shows the levels the clip had at this point, measured when it was prepared.
                int i = (int)((DateTime.UtcNow - playStart).TotalSeconds * Audio.Rate / TestClip.Block);
                if (i >= 0 && i < playing.InDb.Length) meter.Push(playing.InDb[i], playing.OutDb[i], playing.CompDb[i], playing.DeEssDb[i]);
                return;
            }
            var v = app.Voice;
            if (v == null) { meter.Idle(); return; }
            float a, b, c, e;
            v.TakeMeters(out a, out b, out c, out e);
            meter.Push(a, b, c, e);
        }

        void ToggleRecording()
        {
            if (recorder != null) { recorder.Cancel(); return; }
            if (player != null) player.Stop();
            var d = ddMic.SelectedItem as AudioDevice;
            if (d == null) { rowTest.SetText("Record a test", "No microphone found."); return; }
            clip = null;
            recordStart = DateTime.UtcNow;
            ClipRecorder rec = null;
            rec = new ClipRecorder(d.Id, TestSeconds, (result, error) => OnUi(delegate
            {
                if (recorder != rec) return;
                recorder = null;
                clip = result;
                if (result != null) clipPeakDb = (int)Math.Round(VoiceEngine.ToDb(VoiceEngine.Peak(result, 0, result.Length)));
                meter.Idle();
                UpdateTestButtons(error);
            }));
            recorder = rec;
            UpdateTestButtons();
        }

        void TogglePlayback(bool effects, FlatButton button)
        {
            if (player != null) { player.Stop(); return; }
            if (clip == null || recorder != null) return;
            TestClip prepared = TestClip.Make(clip, effects ? app.S.Voice : null);
            ClipPlayer pl = null;
            pl = new ClipPlayer(prepared.Samples, error => OnUi(delegate
            {
                if (player != pl) return;
                player = null; playing = null; playingButton = null;
                meter.Idle();
                UpdateTestButtons(error);
            }));
            player = pl; playing = prepared; playingButton = button;
            playStart = DateTime.UtcNow.AddMilliseconds(40);   // the output's own buffer delays the sound a little
            UpdateTestButtons();
        }

        // Runs on the UI thread, unless the window has gone.
        void OnUi(MethodInvoker a)
        {
            try { if (!IsDisposed && IsHandleCreated) BeginInvoke(a); } catch { }
        }

        void UpdateTestButtons() { UpdateTestButtons(null); }

        void UpdateTestButtons(string error)
        {
            bool busy = recorder != null;
            SetChip(btnRecord, busy ? "Stop" : clip != null ? "Record again" : "Record " + TestSeconds + " s", true);
            SetChip(btnPlayFx, playingButton == btnPlayFx ? "Stop" : "Play with effects", clip != null && !busy && (player == null || playingButton == btnPlayFx));
            SetChip(btnPlayDry, playingButton == btnPlayDry ? "Stop" : "Play original", clip != null && !busy && (player == null || playingButton == btnPlayDry));
            btnRecord.Parent.PerformLayout();
            if (current == MicPage) pages[MicPage].Relayout();
            if (error != null) rowTest.SetText("Record a test", error);
            else if (busy) { }
            else if (player != null) rowTest.SetText("Playing", "Through " + DefaultOutputName() + ".");
            else if (clip != null && clipPeakDb < -30)
                // The compressor, gate and de-esser respond to level, so a very quiet clip hides most of what they do.
                rowTest.SetText("Your clip is too quiet", "It peaks at " + N(clipPeakDb) + " dB, so most effects have little to work on. Turn up your mic's gain until your voice reaches the green band, then record again.");
            else if (clip != null && clipPeakDb < -18)
                rowTest.SetText("Your clip is a bit quiet", "It peaks at " + N(clipPeakDb) + " dB. For the full effect, turn up your mic's gain until your voice reaches the green band, then record again.");
            else if (clip != null && clipPeakDb >= -1)
                rowTest.SetText("Your clip is too loud", "It hits 0 dB, so it may sound distorted. Turn your mic's gain down a little and record again.");
            else if (clip != null)
                rowTest.SetText("Your test clip", "Play it with and without the effects. Change any setting and play it again to compare. It's never saved.");
            else
                rowTest.SetText("Record a test", "Record " + TestSeconds + " seconds, then play it back with and without the effects. The clip stays in memory and is never saved.");
        }

        static string DefaultOutputName()
        {
            AudioDevice d = Audio.Default(false);
            return d == null ? "your speakers" : d.Name;
        }

        static void SetChip(FlatButton b, string text, bool enabled)
        {
            if (b.Text != text) { b.Text = text; b.Fit(); b.Height = Ui.Px(28); }
            b.Enabled = enabled;
        }

        // ================= General =================

        ScrollPage BuildGeneralPage()
        {
            var p = new ScrollPage();
            p.Add(Title("General"), 0);

            var c1 = p.Add(new Card(), 14);
            tStartup = new Toggle(true);
            try { tStartup.SetInstant(app.StartWithWindows); } catch { }
            tStartup.Toggled += delegate
            {
                try { app.StartWithWindows = tStartup.Checked; }
                catch (Exception ex) { MessageBox.Show(this, "Couldn't change the startup setting: " + ex.Message, Program.Name); }
            };
            c1.Add(new SettingRow(G.Startup, "Start with Windows", "Run " + Program.Name + " quietly in the tray when you sign in", tStartup));

            p.Add(Section("Ignored apps"), 24);
            var c2 = p.Add(new Card(), 8);
            var ignore = c2.Add(new InputRow(G.Block, "Don't react to these apps",
                "Camera use by these apps won't turn the light on. Separate names with commas, for example OBSBOT_Center, NVIDIA Broadcast."));
            ignore.Input.Box.Text = app.S.IgnoreApps;
            ignore.Input.Box.TextChanged += delegate { app.SetIgnore(ignore.Input.Box.Text); };

            p.Add(Section("About"), 24);
            var c3 = p.Add(new Card(), 8);
            string arch = RuntimeInformation.ProcessArchitecture.ToString().ToUpperInvariant();
            c3.Add(new SettingRow(G.Info, Program.Name + " 1.1", "Controls your Litra light, webcam and microphone without Logitech's apps.  ·  " + arch + " build\nBased on SmartCamLight by Alvaroer412", null));
            var open = new FlatButton("Open folder", null, false);
            open.Click += delegate
            {
                System.IO.Directory.CreateDirectory(Settings.Dir);
                Process.Start("explorer.exe", "\"" + Settings.Dir + "\"");
            };
            c3.Add(new SettingRow(G.Folder, "Settings and log", Settings.Dir, open));
            return p;
        }
    }
}
