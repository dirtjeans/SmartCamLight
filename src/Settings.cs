using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Illogic
{
    // A named light setting. Brightness -1 means the preset leaves the brightness as it is.
    class LightPreset
    {
        public string Name;
        public int Brightness = -1;
        public int Kelvin;

        public const int MaxCount = 12, MaxName = 40;

        public LightPreset(string name, int brightness, int kelvin)
        {
            Name = CleanName(name);
            Brightness = brightness < 0 ? -1 : Math.Min(100, brightness);
            Kelvin = Math.Max(2700, Math.Min(6500, kelvin));
        }

        public static string CleanName(string name)
        {
            string n = (name ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            return n.Length > MaxName ? n.Substring(0, MaxName).Trim() : n;
        }

        public bool Matches(int brightness, int kelvin) { return Kelvin == kelvin && (Brightness < 0 || Brightness == brightness); }

        // "4500 K", or "60% · 4500 K" when it sets the brightness too.
        public string Values { get { return (Brightness >= 0 ? Brightness + "% · " : "") + Kelvin + " K"; } }

        public static List<LightPreset> Defaults()
        {
            return new List<LightPreset>
            {
                new LightPreset("Warm", -1, 2700), new LightPreset("Soft", -1, 3500), new LightPreset("Neutral", -1, 4500),
                new LightPreset("Daylight", -1, 5600), new LightPreset("Cool", -1, 6500),
            };
        }
    }

    class Settings
    {
        public bool SmartActivation = true;
        public int OffDelaySec = 2;
        public bool LightOn = false;
        public int BrightnessPct = 50;
        public int TemperatureK = 4500;
        public string IgnoreApps = "";
        public string CameraId = "";
        public Dictionary<string, string> CamValues = new Dictionary<string, string>();
        public bool VoiceOn = false;
        public bool AutoLevel = false;                   // automatic input level for the voice microphone
        public bool TrayMeter = false;                   // the tray icon shows the mic level while you talk
        public bool MeterPinned = false;                 // the larger meter stays open, and opens at start-up
        public string MeterPos = "";                     // where the pinned meter goes: "x,y" in screen pixels
        public bool NoiseRemoval = false;                // Windows' AI noise removal on the voice microphone
        public string VoiceMic = "", VoiceOut = "";      // device IDs; empty picks automatically
        public VoiceParams Voice = new VoiceParams();
        // Mouse and keyboard settings the user changed, as "<wpid>.<key>". The device worker reads
        // this from another thread, so lock it.
        public Dictionary<string, string> LogiValues = new Dictionary<string, string>();
        // Keys on any keyboard that do something else: virtual-key code (0x10D is the number
        // pad's Enter) to action code (see RemapAction). UI thread only.
        public Dictionary<int, string> KeyRemaps = new Dictionary<int, string>();
        public string KeyboardDrawing = "";   // the keyboard drawn on the Keys card; empty picks one
        public List<LightPreset> Presets = LightPreset.Defaults();
        public bool FirstRun;

        public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Program.Name);
        static readonly string FilePath = Path.Combine(Dir, "settings.ini");

        public static Settings Load()
        {
            var s = new Settings();
            if (!Program.Preview) MigrateFromOldName();
            if (!File.Exists(FilePath)) { s.FirstRun = true; return s; }
            // Presets are "preset.<n>=<brightness>,<kelvin>,<name>". PresetCount is written with
            // them, so an empty list stays empty; without it, the built-in presets are used.
            int presetCount = -1;
            var presets = new SortedDictionary<int, LightPreset>();
            try
            {
                foreach (string raw in File.ReadAllLines(FilePath, Encoding.UTF8))
                {
                    int eq = raw.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = raw.Substring(0, eq).Trim(), v = raw.Substring(eq + 1).Trim();
                    int n;
                    switch (k)
                    {
                        case "SmartActivation": s.SmartActivation = v == "1"; break;
                        case "OffDelaySec": if (int.TryParse(v, out n)) s.OffDelaySec = Math.Max(0, Math.Min(60, n)); break;
                        case "LightOn": s.LightOn = v == "1"; break;
                        case "BrightnessPct": if (int.TryParse(v, out n)) s.BrightnessPct = Math.Max(0, Math.Min(100, n)); break;
                        case "TemperatureK": if (int.TryParse(v, out n)) s.TemperatureK = Math.Max(2700, Math.Min(6500, n)); break;
                        case "IgnoreApps": s.IgnoreApps = v; break;
                        case "CameraId": s.CameraId = v; break;
                        case "VoiceOn": s.VoiceOn = v == "1"; break;
                        case "AutoLevel": s.AutoLevel = v == "1"; break;
                        case "NoiseRemoval": s.NoiseRemoval = v == "1"; break;
                        case "TrayMeter": s.TrayMeter = v == "1"; break;
                        case "MeterPinned": s.MeterPinned = v == "1"; break;
                        case "MeterPos": s.MeterPos = v; break;
                        case "VoiceMic": s.VoiceMic = v; break;
                        case "VoiceOut": s.VoiceOut = v; break;
                        case "KeyboardDrawing": s.KeyboardDrawing = v; break;
                        case "PresetCount": if (int.TryParse(v, out n)) presetCount = Math.Max(0, Math.Min(LightPreset.MaxCount, n)); break;
                        default:
                            if (k.StartsWith("cam.")) s.CamValues[k.Substring(4)] = v;
                            else if (k.StartsWith("voice.")) s.Voice.Set(k.Substring(6), v);
                            else if (k.StartsWith("logi.")) s.LogiValues[k.Substring(5)] = v;
                            else if (k.StartsWith("keymap.") && v.Length > 0
                                && int.TryParse(k.Substring(7), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out n)
                                && n > 0 && n <= 0x1FF)
                                s.KeyRemaps[n] = v;
                            else if (k.StartsWith("preset.") && int.TryParse(k.Substring(7), out n))
                            {
                                string[] f = v.Split(new[] { ',' }, 3);
                                int b, kel;
                                if (f.Length == 3 && int.TryParse(f[0], out b) && int.TryParse(f[1], out kel) && LightPreset.CleanName(f[2]).Length > 0)
                                    presets[n] = new LightPreset(f[2], b, kel);
                            }
                            break;
                    }
                }
            }
            catch (Exception ex) { Log.Write("Settings load failed: " + ex.Message); }
            if (presetCount >= 0)
            {
                s.Presets = new List<LightPreset>();
                foreach (var kv in presets) if (kv.Key < presetCount) s.Presets.Add(kv.Value);
            }
            return s;
        }

        // Illogic grew out of SmartCamLight, whose early builds were called "CamLight". The newest
        // old settings and the autostart entry are carried over once.
        static readonly string[] OldNames = { "SmartCamLight", "CamLight" };

        static void MigrateFromOldName()
        {
            try
            {
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                foreach (string name in OldNames)
                {
                    string oldFile = Path.Combine(Path.Combine(appData, name), "settings.ini");
                    if (File.Exists(FilePath) || !File.Exists(oldFile)) continue;
                    Directory.CreateDirectory(Dir);
                    File.Copy(oldFile, FilePath);
                }
                using (var run = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (run == null) return;
                    bool hadOld = false;
                    foreach (string name in OldNames)
                    {
                        if (run.GetValue(name) == null) continue;
                        run.DeleteValue(name, false);
                        hadOld = true;
                    }
                    if (hadOld) run.SetValue(Program.Name, "\"" + System.Windows.Forms.Application.ExecutablePath + "\" --tray");
                }
            }
            catch { }
        }

        public void Save()
        {
            if (Program.Preview) { FirstRun = false; return; }   // read-only mode: keep the real settings untouched
            try
            {
                Directory.CreateDirectory(Dir);
                var sb = new StringBuilder();
                sb.AppendLine("SmartActivation=" + (SmartActivation ? "1" : "0"));
                sb.AppendLine("OffDelaySec=" + OffDelaySec);
                sb.AppendLine("LightOn=" + (LightOn ? "1" : "0"));
                sb.AppendLine("BrightnessPct=" + BrightnessPct);
                sb.AppendLine("TemperatureK=" + TemperatureK);
                sb.AppendLine("IgnoreApps=" + IgnoreApps.Replace("\r", "").Replace("\n", ","));
                sb.AppendLine("CameraId=" + CameraId);
                sb.AppendLine("PresetCount=" + Presets.Count);
                for (int i = 0; i < Presets.Count; i++)
                    sb.AppendLine("preset." + i + "=" + Presets[i].Brightness + "," + Presets[i].Kelvin + "," + Presets[i].Name);
                foreach (var kv in CamValues) sb.AppendLine("cam." + kv.Key + "=" + kv.Value);
                sb.AppendLine("VoiceOn=" + (VoiceOn ? "1" : "0"));
                sb.AppendLine("AutoLevel=" + (AutoLevel ? "1" : "0"));
                sb.AppendLine("NoiseRemoval=" + (NoiseRemoval ? "1" : "0"));
                sb.AppendLine("TrayMeter=" + (TrayMeter ? "1" : "0"));
                sb.AppendLine("MeterPinned=" + (MeterPinned ? "1" : "0"));
                sb.AppendLine("MeterPos=" + MeterPos);
                sb.AppendLine("VoiceMic=" + VoiceMic);
                sb.AppendLine("VoiceOut=" + VoiceOut);
                Voice.Write(sb, "voice.");
                lock (LogiValues)
                    foreach (var kv in LogiValues) sb.AppendLine("logi." + kv.Key + "=" + kv.Value);
                foreach (var kv in KeyRemaps) sb.AppendLine("keymap." + kv.Key.ToString("X2") + "=" + kv.Value);
                sb.AppendLine("KeyboardDrawing=" + KeyboardDrawing);
                File.WriteAllText(FilePath, sb.ToString(), Encoding.UTF8);
                FirstRun = false;
            }
            catch (Exception ex) { Log.Write("Settings save failed: " + ex.Message); }
        }

        public HashSet<string> IgnoreSet()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string part in IgnoreApps.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string t = part.Trim();
                if (t.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) t = t.Substring(0, t.Length - 4);
                if (t.Length > 0) set.Add(t);
            }
            return set;
        }
    }

    static class Log
    {
        static readonly object sync = new object();

        // Several threads write here. At 512 KB the log moves to .old.log, so the lines just before
        // a problem are kept.
        public static void Write(string msg)
        {
            try
            {
                string path = Path.Combine(Path.GetTempPath(), Program.Name + "-preview.log");
                if (!Program.Preview)
                {
                    Directory.CreateDirectory(Settings.Dir);
                    path = Path.Combine(Settings.Dir, Program.Name.ToLowerInvariant() + ".log");
                }
                string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + msg + Environment.NewLine;
                lock (sync)
                {
                    var info = new FileInfo(path);
                    if (info.Exists && info.Length > 512 * 1024)
                    {
                        string old = Path.ChangeExtension(path, ".old.log");
                        File.Delete(old);
                        File.Move(path, old);
                    }
                    File.AppendAllText(path, line);
                }
            }
            catch { }
        }
    }
}
