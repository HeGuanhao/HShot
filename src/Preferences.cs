using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Input;
using Microsoft.Win32;

namespace HShot
{
    internal struct Chord
    {
        public readonly ModifierKeys Modifiers;
        public readonly Key Key;
        public static readonly Chord Default = new Chord(ModifierKeys.Alt, Key.Q);
        public static readonly Chord None = new Chord();
        public bool Enabled { get { return Key != Key.None; } }

        public Chord(ModifierKeys modifiers, Key key)
        {
            const ModifierKeys allowed = ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift;
            if ((modifiers & ~allowed) != 0 || (modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == 0)
                throw new ArgumentException("请搭配 Ctrl 或 Alt，可加 Shift。Win 组合键由系统保留。");
            if (!((key >= Key.A && key <= Key.Z) || (key >= Key.D0 && key <= Key.D9) || (key >= Key.F1 && key <= Key.F11)))
                throw new ArgumentException("请搭配 A 到 Z、数字或 F1 到 F11。F12 由系统保留。");
            if ((modifiers == ModifierKeys.Alt && key == Key.F4) ||
                (modifiers == ModifierKeys.Control && (key == Key.C || key == Key.V || key == Key.X ||
                key == Key.S || key == Key.Z || key == Key.Y || key == Key.A || key == Key.O || key == Key.W)))
                throw new ArgumentException("这个组合是常用操作，请增加一个修饰键或换一个按键。");
            Modifiers = modifiers;
            Key = key;
        }

        public override string ToString()
        {
            if (!Enabled) return "已停用";
            var labels = new List<string>();
            if ((Modifiers & ModifierKeys.Control) != 0) labels.Add("Ctrl");
            if ((Modifiers & ModifierKeys.Alt) != 0) labels.Add("Alt");
            if ((Modifiers & ModifierKeys.Shift) != 0) labels.Add("Shift");
            labels.Add(Key >= Key.D0 && Key <= Key.D9 ? Key.ToString().Substring(1) : Key.ToString());
            return String.Join(" + ", labels);
        }
    }

    // Acquire the replacement under a different ID. Keep the previous registration until
    // the new registration AND the settings write have both succeeded.
    internal sealed class Shortcut : IDisposable
    {
        private readonly IntPtr hwnd;
        private int id;
        public Chord Current { get; private set; }
        public bool Handles(int number) { return Current.Enabled && number == id; }
        public Shortcut(IntPtr window) { hwnd = window; }

        private bool Reserve(int slot, Chord chord)
        {
            return !chord.Enabled || Native.RegisterHotKey(hwnd, slot, 0x4000u | (uint)chord.Modifiers,
                (uint)KeyInterop.VirtualKeyFromKey(chord.Key));
        }

        public bool Change(Chord next, Action persist)
        {
            if (Current.Equals(next)) { if (persist != null) persist(); return true; }
            int slot = id == Native.HotKeyId ? Native.HotKeyId + 1 : Native.HotKeyId;
            if (!Reserve(slot, next)) return false;
            try { if (persist != null) persist(); }
            catch
            {
                if (next.Enabled) Native.UnregisterHotKey(hwnd, slot);
                throw;
            }
            Dispose();
            if (next.Enabled) { Current = next; id = slot; }
            return true;
        }

        public Chord Suggest()
        {
            foreach (var key in new[] { Key.Q, Key.S, Key.X, Key.H, Key.A, Key.F7, Key.F9 })
            {
                var option = new Chord(ModifierKeys.Control | ModifierKeys.Alt, key);
                if (option.Equals(Current) || !Reserve(Native.HotKeyId + 2, option)) continue;
                Native.UnregisterHotKey(hwnd, Native.HotKeyId + 2);
                return option;
            }
            return Chord.None;
        }

        public void Dispose()
        {
            if (Current.Enabled) Native.UnregisterHotKey(hwnd, id);
            Current = Chord.None;
        }
    }

    internal sealed class Preferences
    {
        public Chord Hotkey = Chord.Default;
        public bool Updates = true;
        public bool Snap = true;
        public bool MinimizeToTray = true;
        public static string DirectoryName
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HShot"); }
        }
        public static string FilePath { get { return Path.Combine(DirectoryName, "settings.ini"); } }

        public static Preferences Load(string path)
        {
            var prefs = new Preferences();
            try
            {
                if (!File.Exists(path) || new FileInfo(path).Length > 8192) return prefs;
                foreach (string line in File.ReadAllLines(path))
                {
                    string[] pair = line.Split('=');
                    if (pair.Length != 2) continue;
                    switch (pair[0])
                    {
                        case "hotkey":
                            if (pair[1] == "off") prefs.Hotkey = Chord.None;
                            else
                            {
                                var parts = pair[1].Split(',');
                                int mask;
                                Key key;
                                if (parts.Length == 2 && Int32.TryParse(parts[0], out mask) &&
                                    Enum.TryParse<Key>(parts[1], out key))
                                {
                                    try { prefs.Hotkey = new Chord((ModifierKeys)mask, key); }
                                    catch (ArgumentException) { }
                                }
                            }
                            break;
                        case "updates": prefs.Updates = pair[1] != "0"; break;
                        case "snap": prefs.Snap = pair[1] != "0"; break;
                        case "tray": prefs.MinimizeToTray = pair[1] != "0"; break;
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return prefs;
        }

        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                string key = Hotkey.Enabled ? ((int)Hotkey.Modifiers).ToString(CultureInfo.InvariantCulture) + "," + Hotkey.Key : "off";
                File.WriteAllLines(tmp, new[] { "hotkey=" + key, "updates=" + (Updates ? "1" : "0"),
                    "snap=" + (Snap ? "1" : "0"), "tray=" + (MinimizeToTray ? "1" : "0") }, Encoding.UTF8);
                if (File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }

        private const string Startup = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static bool StartsAtLogin()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(Startup, false))
                    return key != null && key.GetValue("HShot") != null;
            }
            catch (System.Security.SecurityException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        public static void StartAtLogin(bool enable)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(Startup))
            {
                if (enable) key.SetValue("HShot", "\"" + typeof(App).Assembly.Location + "\" --tray");
                else key.DeleteValue("HShot", false);
            }
        }
    }
}
