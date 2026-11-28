using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace Illogic
{
    // Mouse & keyboard page: changing what buttons and keys do.
    partial class SettingsForm
    {
        int keySel = -1;             // the key picked on the Keys card (see KeyboardDiagram for ids)
        EditorRow remapEditor;       // the editor open for a key combination or an app, if any

        // A button, key or wheel whose action can be changed.
        sealed class RemapTarget
        {
            public string Title, Normal;   // Normal: what it does unchanged, or null
            public bool Thumb;             // the thumb wheel has its own choices
            public Func<string> Get;
            public Action<string> Set;
        }

        public void MicLevelChanged() { if (audioLoaded) LoadMicLevel(); }

        static string ControlKey(int id) { return id == LogiControls.ThumbWheel ? LogiManager.KThumbWheel : LogiManager.ButtonKey(id); }

        // What a device control does now, for its card or row.
        static string DescribeControl(int id, string code)
        {
            if (code == "") return LogiControls.Normal(id) ?? "Normal";
            return id == LogiControls.ThumbWheel ? ThumbChoice.Describe(code) : RemapAction.Describe(code);
        }

        RemapTarget DeviceTarget(LogiDevice dev, int id)
        {
            string wpid = dev.Wpid, key = ControlKey(id);
            return new RemapTarget
            {
                Title = LogiControls.Name(id),
                Normal = LogiControls.Normal(id),
                Thumb = id == LogiControls.ThumbWheel,
                Get = () => app.Logi.GetAction(wpid, key),
                Set = code => { app.Logi.SetAction(dev, key, code); app.SaveSoon(); },
            };
        }

        RemapTarget AnyKeyTarget(int key)
        {
            return new RemapTarget
            {
                Title = KeyNames.Name(key),
                Get = () => { string v; return app.S.KeyRemaps.TryGetValue(key, out v) ? v : ""; },
                Set = code =>
                {
                    if (code == "") app.S.KeyRemaps.Remove(key); else app.S.KeyRemaps[key] = code;
                    app.Remap.KeyRemapsChanged();
                    app.SaveSoon();
                },
            };
        }

        // ---------------- The action menu ----------------

        void ShowActionMenu(Control anchor, Rectangle at, RemapTarget t, EditorRow editor, Action changed)
        {
            string cur = t.Get();
            var menu = new ContextMenuStrip();
            Func<string, string, ToolStripMenuItem> item = (text, code) =>
            {
                var mi = new ToolStripMenuItem(text) { Checked = cur == code };
                mi.Click += delegate
                {
                    if (code == cur) return;
                    t.Set(code);
                    changed();
                };
                return mi;
            };

            menu.Items.Add(item(t.Normal != null ? "Normal: " + t.Normal : "Normal", ""));
            if (t.Thumb)
                foreach (var c in ThumbChoice.All) menu.Items.Add(item(c.Label, c.Id));
            else
            {
                menu.Items.Add(item("Nothing", RemapAction.NoneCode));
                menu.Items.Add(new ToolStripSeparator());
                foreach (string group in Command.Groups)
                {
                    var sub = new ToolStripMenuItem(group);
                    foreach (var c in Command.All)
                    {
                        if (c.Group != group) continue;
                        var mi = item(c.Label, RemapAction.CommandCode(c));
                        if (mi.Checked) sub.Checked = true;
                        sub.DropDownItems.Add(mi);
                    }
                    menu.Items.Add(sub);
                }
                menu.Items.Add(new ToolStripSeparator());
                RemapAction a = RemapAction.Parse(cur);
                bool isKeys = a != null && a.Kind == RemapAction.Kinds.Keys, isRun = a != null && a.Kind == RemapAction.Kinds.Run;
                var keys = new ToolStripMenuItem(isKeys ? "Keys: " + a.Label + "…" : "Key combination…") { Checked = isKeys };
                keys.Click += delegate { BeginInvoke((MethodInvoker)delegate { RecordShortcut(editor, t, changed); }); };
                var run = new ToolStripMenuItem(isRun ? a.Label + "…" : "Open an app or website…") { Checked = isRun };
                run.Click += delegate { BeginInvoke((MethodInvoker)delegate { AskForApp(editor, t, changed); }); };
                menu.Items.Add(keys);
                menu.Items.Add(run);
            }
            MenuRenderer.Apply(menu, Ui.S);
            menu.MinimumSize = new Size(Math.Max(Ui.Px(220), at.Width), 0);
            menu.Closed += delegate { BeginInvoke((MethodInvoker)menu.Dispose); };
            menu.Show(anchor, new Point(at.Left, at.Bottom + Ui.Px(4)));
        }

        // ---------------- Editors ----------------

        EditorRow AddRemapEditor(Card card)
        {
            var editor = card.Add(new EditorRow());
            editor.Submit += delegate { var a = editor.Tag as Action; if (a != null) a(); };
            editor.Cancel += delegate { CloseRemapEditor(); };
            return editor;
        }

        void OpenRemapEditor(EditorRow editor)
        {
            if (remapEditor != null && remapEditor != editor) CloseRemapEditor();
            app.Remap.CancelCapture();
            remapEditor = editor;
            devPage.Relayout();
            devPage.EnsureVisible(editor);
        }

        void CloseRemapEditor()
        {
            app.Remap.CancelCapture();
            EditorRow e = remapEditor;
            remapEditor = null;
            if (e == null || e.IsDisposed) return;
            e.Tag = null;
            e.Close();
            devPage.Relayout();
        }

        // Waits for a key combination and saves it as the action.
        void RecordShortcut(EditorRow editor, RemapTarget t, Action changed)
        {
            var cancel = new FlatButton("Cancel", null, false);
            cancel.Click += delegate { CloseRemapEditor(); };
            editor.Open(G.Keyboard, t.Title + ": press the new keys",
                "Hold Ctrl, Alt, Shift or Win if you want them, then press the last key. Until then, your keys only go here.",
                false, null, cancel);
            OpenRemapEditor(editor);
            app.Remap.Capture(true, keys =>
            {
                if (remapEditor != editor) return;
                CloseRemapEditor();
                if (keys == null) return;
                t.Set(RemapAction.KeysCode(keys));
                changed();
            });
        }

        // Asks for a program, file or web address to open.
        void AskForApp(EditorRow editor, RemapTarget t, Action changed)
        {
            RemapAction a = RemapAction.Parse(t.Get());
            var save = new FlatButton("Save", null, true);
            var browse = new FlatButton("Browse…", G.Folder, false);
            var cancel = new FlatButton("Cancel", null, false);
            Action submit = delegate
            {
                string text = editor.Input.Box.Text.Trim();
                if (text.Length == 0) { editor.SetNote("Type a web address or a program's path, or click Browse."); return; }
                CloseRemapEditor();
                t.Set(RemapAction.RunCode(text));
                changed();
            };
            save.Click += delegate { submit(); };
            browse.Click += delegate
            {
                using (var dlg = new OpenFileDialog { Title = "Pick an app or file", Filter = "Apps and shortcuts|*.exe;*.lnk;*.bat;*.cmd|All files|*.*", DereferenceLinks = false })
                    if (dlg.ShowDialog(this) == DialogResult.OK) editor.Input.Box.Text = dlg.FileName;
                editor.Input.Box.Focus();
            };
            cancel.Click += delegate { CloseRemapEditor(); };
            editor.Open(G.Globe, t.Title + ": open an app or website",
                "Type a web address, such as https://www.example.com, or pick a program with Browse.", true, null, save, browse, cancel);
            editor.Tag = submit;
            editor.Input.Box.Text = a != null && a.Kind == RemapAction.Kinds.Run ? a.Target : "";
            OpenRemapEditor(editor);
            editor.Input.Box.Focus();
            editor.Input.Box.SelectAll();
        }

        // ---------------- Sections ----------------

        // The mouse's buttons and thumb wheel, as a drawing with a card for each.
        void AddMouseRemap(Card card, LogiDevice dev)
        {
            var ids = new List<int>();
            if (dev.Controls != null)
                foreach (int cid in dev.Controls) if (LogiControls.IsMouseButton(cid)) ids.Add(cid);
            if (dev.HasThumb) ids.Add(LogiControls.ThumbWheel);
            if (ids.Count == 0) return;

            card.Add(new SettingRow(G.Mouse, "Buttons", "Click a button to change what it does. The changes work while " + Program.Name + " is running.", null));
            var diagram = card.Add(new MouseDiagram());
            var editor = AddRemapEditor(card);
            foreach (int id in ids) diagram.AddSpot(id, LogiControls.Name(id));
            string wpid = dev.Wpid;
            Action refresh = delegate
            {
                foreach (int id in ids)
                {
                    string code = app.Logi.GetAction(wpid, ControlKey(id));
                    diagram.SetDetail(id, DescribeControl(id, code), code != "");
                }
            };
            refresh();
            diagram.Picked += (id, rect) => ShowActionMenu(diagram, rect, DeviceTarget(dev, id), editor, refresh);
        }

        // ---------------- Keyboard ----------------

        sealed class LayoutItem
        {
            public string Id, Name;
            public override string ToString() { return Name; }
        }

        // A connected Logitech keyboard whose special keys all fit the split drawing (an ERGO
        // K860), with those keys' control ids; null when there is none.
        static LogiDevice ErgoKeyboard(IEnumerable<LogiDevice> devs, out List<int> ids)
        {
            ids = new List<int>();
            using (var d = KeyboardDiagram.SplitErgo())
                foreach (LogiDevice dev in devs)
                {
                    if (!dev.Ready || dev.Protocol < 2 || dev.Controls == null) continue;
                    var list = new List<int>();
                    foreach (int cid in dev.Controls) if (!LogiControls.IsMouseButton(cid)) list.Add(cid);
                    if (list.Count > 0 && list.TrueForAll(c => d.HasKey(KeyboardDiagram.DeviceKey | c))) { ids = list; return dev; }
                }
            return null;
        }

        static bool IsFKey(int cid)
        {
            string n = LogiControls.Name(cid);
            return n.Length >= 2 && n.Length <= 3 && n[0] == 'F' && char.IsDigit(n[1]);
        }

        // Special keys of a Logitech keyboard that the drawing doesn't cover, as a row of chips.
        // An ERGO K860's are on the Keys card instead.
        void AddKeyRemap(Card card, LogiDevice dev)
        {
            List<int> unused;
            if (ErgoKeyboard(new[] { dev }, out unused) == dev) return;
            var ids = new List<int>();
            if (dev.Controls != null)
                foreach (int cid in dev.Controls) if (!LogiControls.IsMouseButton(cid)) ids.Add(cid);
            if (ids.Count == 0) return;

            card.Add(new SettingRow(G.Keyboard, "Special keys", "Pick a key to change what it does."
                + (dev.HasFnLock ? " This changes the media actions on F1 to F12, which you get with Fn lock off or by holding Fn." : ""), null));
            var chips = card.Add(new ChipsRow("Keys"));
            foreach (int id in ids) chips.AddChip(LogiControls.Name(id)).Tag = id;
            var btn = new ActionButton();
            var row = card.Add(new SettingRow(G.Edit, "", "", btn));
            var editor = AddRemapEditor(card);

            string wpid = dev.Wpid;
            int selected = ids[0];
            Action refresh = delegate
            {
                string code = app.Logi.GetAction(wpid, ControlKey(selected));
                string normal = LogiControls.Normal(selected);
                row.SetText(LogiControls.Name(selected), normal != null ? "Normally: " + normal.ToLowerInvariant() + "." : "");
                btn.SetLabel(DescribeControl(selected, code), code != "");
                foreach (var c in chips.Chips) c.Selected = (int)c.Tag == selected;
            };
            refresh();
            Action<int, Control, Rectangle> pick = (id, anchor, rect) =>
            {
                selected = id;
                refresh();
                ShowActionMenu(anchor, rect, DeviceTarget(dev, id), editor, refresh);
            };
            foreach (var c in chips.Chips)
            {
                FlatButton chip = c;
                chip.Click += delegate { pick((int)chip.Tag, chip, new Rectangle(0, 0, chip.Width, chip.Height)); };
            }
            btn.Click += delegate { pick(selected, btn, new Rectangle(0, 0, btn.Width, btn.Height)); };
        }

        // One keyboard to click on. Ordinary keys change on every keyboard (through a keyboard
        // hook); on the ERGO K860 drawing, F1 to F12 and the keys over the number pad are the
        // K860's own special keys. Press a key covers keys the drawing doesn't show.
        void AddKeyboardCard(List<LogiDevice> devs, int gap)
        {
            List<int> ergoIds;
            LogiDevice ergo = ErgoKeyboard(devs, out ergoIds);
            var layouts = new List<LayoutItem>();
            if (ergo != null) layouts.Add(new LayoutItem { Id = "ergo", Name = ergo.Name });
            layouts.Add(new LayoutItem { Id = "standard", Name = "Standard keyboard" });
            layouts.Add(new LayoutItem { Id = "laptop", Name = "Laptop keyboard" });
            LayoutItem layout = layouts.Find(l => l.Id == app.S.KeyboardDrawing) ?? layouts[0];

            var card = devPage.Add(new Card(), gap);
            var pickLayout = new DropDown();
            pickLayout.SetItems(layouts.ConvertAll(l => (object)l), layout);
            card.Add(new SettingRow(G.Keyboard, "Keys",
                "Click a key to change what it does. Pick the keyboard that looks most like yours.", pickLayout));
            var diagram = card.Add(KeyboardDiagram.ForLayout(layout.Id));
            var btn = new ActionButton();
            var row = card.Add(new SettingRow(G.Edit, "", "", btn));
            var press = new FlatButton("Press a key", G.Keyboard, false);
            card.Add(new SettingRow(G.Info, "A key that isn't shown",
                "Press it instead. Ordinary keys change on every keyboard while " + Program.Name + " is running.", press));
            var chips = card.Add(new ChipsRow("Changed"));
            var editor = AddRemapEditor(card);

            Func<int, bool> isDev = id => id >= KeyboardDiagram.DeviceKey;
            Func<int, RemapTarget> target = id => isDev(id) ? DeviceTarget(ergo, id & 0xFFFF) : AnyKeyTarget(id);
            Func<int, string> name = id => isDev(id) ? LogiControls.Name(id & 0xFFFF) : KeyNames.Name(id);
            Func<int, string> describe = id =>
            {
                string code = target(id).Get();
                return isDev(id) ? DescribeControl(id & 0xFFFF, code) : RemapAction.Describe(code);
            };

            Action refresh = null;
            refresh = delegate
            {
                if (isDev(keySel) && ergo == null) keySel = -1;
                diagram.SetChanged(id => (!isDev(id) || ergo != null) && target(id).Get() != "");
                diagram.SelectedId = keySel;
                if (keySel < 0)
                {
                    row.SetText("No key picked", "Click a key above.");
                    btn.SetLabel("Normal", false);
                    btn.Enabled = false;
                }
                else
                {
                    string code = target(keySel).Get(), desc;
                    if (isDev(keySel))
                    {
                        int cid = keySel & 0xFFFF;
                        string normal = LogiControls.Normal(cid);
                        desc = "A special key on your " + ergo.Name + "." + (normal != null ? " Normally: " + normal.ToLowerInvariant() + "." : "");
                        if (ergo.HasFnLock && IsFKey(cid)) desc += " This changes its media action, which you get with Fn lock off or by holding Fn.";
                    }
                    else desc = code == "" ? "Works as usual." : "Changed on every keyboard. Pick Normal to make it work as usual again.";
                    row.SetText(name(keySel), desc);
                    btn.SetLabel(describe(keySel), code != "");
                    btn.Enabled = true;
                }
                chips.ClearChips();
                var list = new List<int>();
                if (ergo != null)
                    foreach (int cid in ergoIds) if (app.Logi.GetAction(ergo.Wpid, ControlKey(cid)) != "") list.Add(KeyboardDiagram.DeviceKey | cid);
                var plain = new List<int>(app.S.KeyRemaps.Keys);
                plain.Sort();
                list.AddRange(plain);
                foreach (int k in list)
                {
                    int key = k;
                    // The K860's own keys say so when another drawing is shown.
                    string label = isDev(k) && layout.Id != "ergo" ? name(k) + " (" + ergo.Name + ")" : name(k);
                    var chip = chips.AddChip(label + " → " + describe(k));
                    chip.Selected = key == keySel;
                    chip.Click += delegate { keySel = key; refresh(); };
                }
                if (list.Count == 0) chips.AddChip("None yet").Enabled = false;
                devPage.Relayout();
            };
            Action open = delegate
            {
                if (keySel < 0) return;
                devPage.EnsureVisible(row);
                ShowActionMenu(btn, new Rectangle(0, 0, btn.Width, btn.Height), target(keySel), editor, refresh);
            };
            refresh();

            pickLayout.SelectionChanged += delegate
            {
                var l = pickLayout.SelectedItem as LayoutItem;
                if (l == null || l.Id == app.S.KeyboardDrawing) return;
                app.S.KeyboardDrawing = l.Id;
                app.SaveSoon();
                // Build the page again with the other drawing.
                BeginInvoke((MethodInvoker)delegate { devLayout = null; DevicesChanged(); });
            };
            diagram.SelectionChanged += k => { keySel = k; refresh(); };
            diagram.KeyClicked += (k, rect) =>
            {
                keySel = k;
                refresh();
                ShowActionMenu(diagram, rect, target(k), editor, refresh);
            };
            btn.Click += delegate { open(); };
            press.Click += delegate
            {
                var cancel = new FlatButton("Cancel", null, false);
                cancel.Click += delegate { CloseRemapEditor(); };
                editor.Open(G.Keyboard, "Press the key you want to change", "Any key works, on any keyboard. You have 30 seconds.", false, null, cancel);
                OpenRemapEditor(editor);
                app.Remap.Capture(false, keys =>
                {
                    if (remapEditor != editor) return;
                    CloseRemapEditor();
                    if (keys == null) return;
                    keySel = keys[0];
                    refresh();
                    open();
                });
            };
        }
    }
}
