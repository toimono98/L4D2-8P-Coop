using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace L4D2EightPlayer.Core
{
    /// <summary>
    /// Two players on one PC: the game's own split screen, one controller each. Found by testing (November 2026):
    /// <list type="bullet">
    /// <item>The game joins a server with both players through "connect_splitscreen localhost &lt;server IP&gt; 2". It
    /// can't be given a port (the console splits "IP:port" at the colon), so only servers on 27015 can be joined.</item>
    /// <item>Player 2 is a real player on the server with no Steam ID of their own (STEAM_ID_LAN) and no address.</item>
    /// <item>The first controller plays the top or left half, the second the other. Both must be plugged in before the
    /// game starts. Xbox (and other XInput) controllers work as they are; PlayStation, Switch and other controllers go
    /// through Steam Input, which only reaches the game when Steam starts it.</item>
    /// <item>The game's controller config (360controller.cfg) starts with unbindall, which clears the keyboard
    /// bindings: config.cfg is backed up before and its bindings put back once the game closes.</item>
    /// </list>
    /// </summary>
    public static class SplitScreen
    {
        public const string ConfigName = "l4d2_8p_splitscreen";
        public const int Port = 27015;
        /// <summary>The game's own server port while split screen runs, so a dedicated server on this PC keeps 27015.</summary>
        public const int GameHostPort = 27020;

        public sealed class Prefs
        {
            public bool On { get; set; }
            /// <summary>0 the game's choice for the screen, 1 top and bottom, 2 side by side.</summary>
            public int Split { get; set; }
            public string Player2Name { get; set; } = "Player 2";
            /// <summary>Your survivor when you join someone (the Join side; the host's is on the Play tab): "" for any free one.</summary>
            public string MySurvivor { get; set; } = "";
            /// <summary>Player 2's survivor with split screen: "" for any free one.</summary>
            public string Player2Survivor { get; set; } = "";
        }

        /// <summary>The user info key the server's Unique Survivors plugin reads a player's pick from.</summary>
        public const string SurvivorKey = "l4d2_8p_survivor";
        public static readonly string[] Survivors = { "nick", "rochelle", "coach", "ellis", "bill", "zoey", "louis", "francis" };

        /// <summary>A survivor name as the game takes it ("" for any), never anything else.</summary>
        public static string Survivor(string name) => Survivors.FirstOrDefault(x => string.Equals(x, (name ?? "").Trim(), StringComparison.OrdinalIgnoreCase)) ?? "";

        static string PrefsFile => Path.Combine(Paths.AppData, "splitscreen.json");
        /// <summary>Where config.cfg is kept during a session (the test points it elsewhere).</summary>
        internal static string BackupFile = Path.Combine(Paths.AppData, "splitscreen", "config.cfg");
        /// <summary>The game is open (the test stands in for it).</summary>
        internal static Func<bool> GameOpen = Launcher.GameRunning;

        /// <summary>The screenshot checks show split screen on without saving anything.</summary>
        internal static Prefs Override;

        public static Prefs Load() { if (Override != null) return Override; try { return Json.Load<Prefs>(PrefsFile); } catch { return new Prefs(); } }
        public static bool On => Load().On;

        public static void Save(Prefs p)
        {
            if (Settings.ReadOnly) return;
            try { Json.Save(PrefsFile, p); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { SafeFile.Note("Saving the split screen settings", ex); }
        }

        // ------------------------------------------------------------------ controllers

        public enum Kind { Xbox, PlayStation, Switch, Steam, Other }

        public sealed class Pad
        {
            public string Name;
            public Kind Kind;
            public bool Bluetooth;
            /// <summary>Reaches the game only through Steam Input (it isn't an Xbox-style XInput controller).</summary>
            public bool NeedsSteamInput => Kind != Kind.Xbox;
            public override string ToString() => Name + (Bluetooth ? " (Bluetooth)" : " (USB)");
        }

        static readonly Regex VidPid = new Regex(@"VID[_&](?:0002)?([0-9A-F]{4})[_&]PID[_&]([0-9A-F]{4})", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>The game controllers plugged in (each once, however many parts Windows lists for it).</summary>
        public static List<Pad> Controllers()
        {
            var pads = new List<Pad>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using (var q = new ManagementObjectSearcher("SELECT DeviceID, Name, PNPClass FROM Win32_PnPEntity WHERE Present = TRUE"))
                    foreach (ManagementObject o in q.Get())
                    {
                        var id = o["DeviceID"] as string ?? "";
                        var name = o["Name"] as string ?? "";
                        var cls = o["PNPClass"] as string ?? "";
                        // one entry per device: the USB device itself (not each of its interfaces), or the Bluetooth one
                        bool usb = id.StartsWith(@"USB\VID_", StringComparison.OrdinalIgnoreCase) && id.IndexOf("&MI_", StringComparison.OrdinalIgnoreCase) < 0;
                        bool bt = id.StartsWith(@"BTHENUM\{00001124", StringComparison.OrdinalIgnoreCase) || id.StartsWith("BTHLEDEVICE", StringComparison.OrdinalIgnoreCase);
                        if (!usb && !bt) continue;
                        var m = VidPid.Match(id);
                        if (!m.Success) continue;
                        var pad = Classify(m.Groups[1].Value.ToUpperInvariant(), m.Groups[2].Value.ToUpperInvariant(), id, name, cls);
                        if (pad == null) continue;
                        pad.Bluetooth = bt;
                        // a device can show up under more than one entry with the same instance: counted once
                        var key = m.Groups[1].Value + m.Groups[2].Value + "|" + id.Substring(id.LastIndexOf('\\') + 1);
                        if (seen.Add(key)) pads.Add(pad);
                    }
            }
            catch (Exception ex) when (ex is ManagementException || ex is UnauthorizedAccessException || ex is System.Runtime.InteropServices.COMException) { }
            return pads;
        }

        /// <summary>What a device is, from its vendor and product numbers; null for anything that isn't a game controller.</summary>
        internal static Pad Classify(string vid, string pid, string id, string name, string cls)
        {
            bool xinput = id.IndexOf("IG_", StringComparison.OrdinalIgnoreCase) >= 0 || cls.IndexOf("Xbox", StringComparison.OrdinalIgnoreCase) >= 0 || cls.Equals("XnaComposite", StringComparison.OrdinalIgnoreCase);
            switch (vid)
            {
                case "054C":
                    if (pid == "0CE6") return new Pad { Name = "DualSense", Kind = Kind.PlayStation };
                    if (pid == "0DF2") return new Pad { Name = "DualSense Edge", Kind = Kind.PlayStation };
                    if (pid == "05C4" || pid == "09CC" || pid == "0BA0") return new Pad { Name = "DualShock 4", Kind = Kind.PlayStation };
                    if (pid == "0268") return new Pad { Name = "DualShock 3", Kind = Kind.PlayStation };
                    return null;
                case "057E":
                    if (pid == "2009") return new Pad { Name = "Switch Pro Controller", Kind = Kind.Switch };
                    if (pid == "2006") return new Pad { Name = "Joy-Con (L)", Kind = Kind.Switch };
                    if (pid == "2007") return new Pad { Name = "Joy-Con (R)", Kind = Kind.Switch };
                    if (pid == "2017" || pid == "2019" || pid == "201E") return new Pad { Name = "Nintendo controller", Kind = Kind.Switch };
                    return null;
                case "045E":
                    if (pid == "028E" || pid == "0291" || pid == "0719") return new Pad { Name = "Xbox 360 controller", Kind = Kind.Xbox };
                    if (xinput || name.IndexOf("controller", StringComparison.OrdinalIgnoreCase) >= 0 && name.IndexOf("Xbox", StringComparison.OrdinalIgnoreCase) >= 0
                        || new[] { "02D1", "02DD", "02E3", "02EA", "02FD", "0B00", "0B05", "0B12", "0B13", "0B20", "0B22" }.Contains(pid))
                        return new Pad { Name = "Xbox controller", Kind = Kind.Xbox };
                    return null;
                case "28DE":
                    if (pid == "11FF") return null;   // Steam's own virtual controller: it stands in for one of the others
                    if (pid == "1102" || pid == "1142") return new Pad { Name = "Steam Controller", Kind = Kind.Steam };
                    if (pid == "1205") return new Pad { Name = "Steam Deck controls", Kind = Kind.Steam };
                    return null;
                default:
                    // other makers: Xbox-style (XInput) pads say so in their ID; anything else needs Steam Input
                    var maker = Makers.TryGetValue(vid, out var mk) ? mk + " " : "";
                    if (xinput) return new Pad { Name = Pretty(name, maker + "controller (Xbox mode)"), Kind = Kind.Xbox };
                    if (cls.Equals("HIDClass", StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(name, "gamepad|controller|joystick", RegexOptions.IgnoreCase) && !Regex.IsMatch(name, "system|consumer|host|hub|keyboard|mouse", RegexOptions.IgnoreCase))
                        return new Pad { Name = Pretty(name, maker + "controller"), Kind = Kind.Other };
                    return null;
            }
        }

        /// <summary>Controller makers, for naming a pad Windows only calls "USB Input Device".</summary>
        static readonly Dictionary<string, string> Makers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["046D"] = "Logitech", ["2DC8"] = "8BitDo", ["0F0D"] = "Hori", ["0E6F"] = "PDP", ["24C6"] = "PowerA", ["20D6"] = "PowerA",
            ["1532"] = "Razer", ["0738"] = "Mad Catz", ["2563"] = "ShanWan", ["11C0"] = "Betop", ["3537"] = "GameSir", ["1949"] = "Amazon",
        };

        static string Pretty(string name, string fallback) =>
            string.IsNullOrWhiteSpace(name) || name.StartsWith("USB Input Device", StringComparison.OrdinalIgnoreCase) || name.StartsWith("HID-compliant", StringComparison.OrdinalIgnoreCase) ? fallback : name;

        // ------------------------------------------------------------------ Steam Input

        public sealed class SteamInputState
        {
            /// <summary>Left 4 Dead 2's own setting: false when it's set to off (on, or Steam's default, are both fine).</summary>
            public bool GameOn = true;
            public bool PlayStation = true, Switch = true, Generic = true, Known;
        }

        /// <summary>Steam Input for Left 4 Dead 2 and per controller kind, from the signed-in account's Steam settings.</summary>
        public static SteamInputState SteamInput()
        {
            var st = new SteamInputState();
            try
            {
                var steam = GameLocator.FindSteam();
                long account = SteamAccount.AccountId();
                if (steam == null || account <= 0) return st;
                var file = Path.Combine(steam, "userdata", account.ToString(), "config", "localconfig.vdf");
                if (!File.Exists(file)) return st;
                var text = SafeFile.ReadText(file);
                st.Known = true;
                // the game's setting sits in its own "550" block: 0 off, 1 on, 2 (or none) Steam's default
                foreach (Match m in Regex.Matches(text, "\"" + GameLocator.GameAppId + "\"\\s*\\{"))
                {
                    var block = text.Substring(m.Index, Math.Min(1500, text.Length - m.Index));
                    var end = block.IndexOf("\n\t\t\t\t}", StringComparison.Ordinal);
                    if (end > 0) block = block.Substring(0, end);
                    var v = Regex.Match(block, "\"UseSteamControllerConfig\"\\s+\"(\\d)\"");
                    if (v.Success) st.GameOn = v.Groups[1].Value != "0";
                }
                bool Type(string key) { var v = Regex.Match(text, "\"" + key + "\"\\s+\"(\\d)\""); return !v.Success || v.Groups[1].Value != "0"; }
                st.PlayStation = Type("SteamController_PSSupport");
                st.Switch = Type("SteamController_SwitchProSupport");
                st.Generic = Type("SteamController_GenericGamepadSupport");
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            return st;
        }

        /// <summary>What stops these controllers from reaching the game, in plain words; empty when nothing does.</summary>
        public static List<string> Problems(List<Pad> pads, SteamInputState si)
        {
            var problems = new List<string>();
            if (pads.Count < 2)
                problems.Add(pads.Count == 0 ? "No controllers are plugged in: split screen needs one for each player." : "Only one controller is plugged in: split screen needs one for each player.");
            var viaSteam = pads.Where(p => p.NeedsSteamInput).ToList();
            if (viaSteam.Count > 0)
            {
                if (!si.GameOn)
                    problems.Add($"Steam Input is off for Left 4 Dead 2, so the game can't read {Join(viaSteam)}. Turn it on: Steam › Left 4 Dead 2 › Properties › Controller › Enable Steam Input.");
                if (!si.PlayStation && viaSteam.Any(p => p.Kind == Kind.PlayStation))
                    problems.Add("PlayStation controller support is off in Steam (Settings › Controller): turn it on.");
                if (!si.Switch && viaSteam.Any(p => p.Kind == Kind.Switch))
                    problems.Add("Switch controller support is off in Steam (Settings › Controller): turn it on.");
                if (!si.Generic && viaSteam.Any(p => p.Kind == Kind.Other))
                    problems.Add("Generic controller support is off in Steam (Settings › Controller): turn it on for your other controllers.");
            }
            return problems;
        }

        static string Join(IEnumerable<Pad> pads)
        {
            var names = pads.Select(p => "the " + p.Name).Distinct().ToList();
            return names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " and " + names.Last();
        }

        // ------------------------------------------------------------------ joining

        /// <summary>Null when split screen can join this server, else why not.</summary>
        public static string CantJoin(int port) =>
            port == Port ? null : $"Split screen can only join servers on port {Port}: the game's split-screen join has no way to give another port. This server uses {port}.";

        /// <summary>The server's IPv4 address (the split-screen join takes no names).</summary>
        public static string Address(string host)
        {
            if (IPAddress.TryParse(host, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork) return ip.ToString();
            var found = Dns.GetHostAddresses(host).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
            if (found == null) throw new InvalidOperationException("Couldn't find the server's address (" + host + ").");
            return found.ToString();
        }

        /// <summary>
        /// Writes cfg\l4d2_8p_splitscreen.cfg: controllers on (with player 2's buttons and both players looking up and
        /// down), the split, player 2's name, then the split-screen join. Run in the game with "exec l4d2_8p_splitscreen".
        /// </summary>
        public static void WriteConfig(string clientGameDir, Prefs p, string serverIp, string password, string player1Survivor)
        {
            string Q(string s) => (s ?? "").Replace("\"", "'").Replace(";", ",");
            var name = string.IsNullOrWhiteSpace(p.Player2Name) ? "Player 2" : p.Player2Name.Trim();
            var sb = new StringBuilder();
            sb.AppendLine("// Written by L4D2 8-Player Co-op for split screen, each time you join with it.");
            sb.AppendLine("// The controller config clears your keyboard bindings; the app puts them back when the game closes.");
            sb.AppendLine("joystick 1");
            sb.AppendLine("exec 360controller");
            sb.AppendLine("cmd1 +jlook");
            sb.AppendLine("cmd2 +jlook");
            sb.AppendLine("ss_splitmode " + Math.Max(0, Math.Min(2, p.Split)));
            sb.AppendLine($"name2 \"{Q(name)}\"");
            // each player's survivor, as user info the server reads (empty: any free one)
            sb.AppendLine($"setinfo {SurvivorKey} \"{Survivor(player1Survivor)}\"");
            sb.AppendLine($"cmd2 setinfo {SurvivorKey} \"{Survivor(p.Player2Survivor)}\"");
            sb.AppendLine($"password \"{Q(password)}\"");
            sb.AppendLine($"connect_splitscreen localhost {serverIp} 2");
            var dir = Path.Combine(clientGameDir, "cfg");
            Directory.CreateDirectory(dir);
            SafeFile.WriteText(Path.Combine(dir, ConfigName + ".cfg"), sb.ToString());
        }

        // ------------------------------------------------------------------ keyboard bindings

        static readonly Regex BindingLine = new Regex(@"^\s*(cmd\d\s+)?(bind\s|unbindall|joystick\s|\+jlook)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>
        /// The Steam Cloud copy of config.cfg (Steam\userdata\&lt;account&gt;\550\remote\cfg\config.cfg), or null. The game
        /// reads its settings from this copy, not the one in its folder, and saves both: so the bindings are kept
        /// from this one and put back into both. (The test points it at its own folder.)
        /// </summary>
        internal static Func<string> CloudConfig = () =>
        {
            try
            {
                var steam = GameLocator.FindSteam();
                long account = SteamAccount.AccountId();
                if (steam == null || account <= 0) return null;
                var f = Path.Combine(steam, "userdata", account.ToString(), GameLocator.GameAppId.ToString(), "remote", "cfg", "config.cfg");
                return File.Exists(f) ? f : null;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return null; }
        };

        static List<string> ConfigFiles(string clientGameDir)
        {
            var files = new List<string>();
            var cloud = CloudConfig();
            if (cloud != null) files.Add(cloud);
            var local = Path.Combine(clientGameDir, "cfg", "config.cfg");
            if (File.Exists(local)) files.Add(local);
            return files;
        }

        /// <summary>Keeps a copy of config.cfg (once: an earlier copy that wasn't put back yet is the one that counts).</summary>
        public static void BackUpBindings(string clientGameDir)
        {
            try
            {
                var cfg = ConfigFiles(clientGameDir).FirstOrDefault();   // the copy the game reads
                if (cfg == null || File.Exists(BackupFile)) return;
                Directory.CreateDirectory(Path.GetDirectoryName(BackupFile));
                File.Copy(cfg, BackupFile, false);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { SafeFile.Note("Backing up the key bindings for split screen", ex); }
        }

        public static bool BackupPending => File.Exists(BackupFile);

        /// <summary>
        /// Once the game is closed: the bindings from before split screen go back into config.cfg, both the Steam Cloud
        /// copy the game reads and the one in its folder (keyboard, mouse, controller on or off), keeping everything
        /// else the game saved since. Steam uploads the changed cloud copy the next time it syncs. True if put back.
        /// </summary>
        public static bool RestoreBindings(string clientGameDir)
        {
            if (!BackupPending || clientGameDir == null || GameOpen()) return false;
            try
            {
                var before = File.ReadAllLines(BackupFile).Where(l => BindingLine.IsMatch(l)).ToList();
                foreach (var cfg in ConfigFiles(clientGameDir))
                {
                    var now = File.ReadAllLines(cfg).Where(l => !BindingLine.IsMatch(l)).ToList();
                    SafeFile.WriteText(cfg, string.Join("\r\n", before.Concat(now)) + "\r\n");
                }
                File.Delete(BackupFile);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { SafeFile.Note("Putting the key bindings back after split screen", ex); return false; }
        }

        /// <summary>Waits for the game to close (it saves config.cfg as it does), then puts the bindings back.</summary>
        public static async Task RestoreWhenClosed(string clientGameDir, Action<string> done = null)
        {
            bool seen = false;
            var start = DateTime.UtcNow;
            for (var until = start.AddHours(12); DateTime.UtcNow < until; )
            {
                await Task.Delay(5000).ConfigureAwait(false);
                if (!BackupPending) return;
                if (GameOpen()) { seen = true; continue; }
                // Steam may still be starting the game
                if (!seen && DateTime.UtcNow - start < TimeSpan.FromMinutes(5)) continue;
                await Task.Delay(3000).ConfigureAwait(false);   // the game writes config.cfg as it closes
                if (RestoreBindings(clientGameDir)) done?.Invoke("Split screen: your key bindings are back as they were.");
                return;
            }
        }
    }
}
