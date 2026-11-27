using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Illogic
{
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
        public string VoiceMic = "", VoiceOut = "";      // device IDs; empty picks automatically
        public VoiceParams Voice = new VoiceParams();
        public bool FirstRun;

        public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Program.Name);
        static readonly string FilePath = Path.Combine(Dir, "settings.ini");

        public static Settings Load()
        {
            var s = new Settings();
            if (!Program.Preview) MigrateFromOldName();
            if (!File.Exists(FilePath)) { s.FirstRun = true; return s; }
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
                        case "VoiceMic": s.VoiceMic = v; break;
                        case "VoiceOut": s.VoiceOut = v; break;
                        default:
                            if (k.StartsWith("cam.")) s.CamValues[k.Substring(4)] = v;
                            else if (k.StartsWith("voice.")) s.Voice.Set(k.Substring(6), v);
                            break;
                    }
                }
            }
            catch (Exception ex) { Log.Write("Settings load failed: " + ex.Message); }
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
                foreach (var kv in CamValues) sb.AppendLine("cam." + kv.Key + "=" + kv.Value);
                sb.AppendLine("VoiceOn=" + (VoiceOn ? "1" : "0"));
                sb.AppendLine("VoiceMic=" + VoiceMic);
                sb.AppendLine("VoiceOut=" + VoiceOut);
                Voice.Write(sb, "voice.");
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
                if (File.Exists(path) && new FileInfo(path).Length > 512 * 1024) File.Delete(path);
                File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + msg + Environment.NewLine);
            }
            catch { }
        }
    }
}
