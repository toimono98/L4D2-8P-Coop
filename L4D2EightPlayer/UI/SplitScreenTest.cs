using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using L4D2EightPlayer.Core;

namespace L4D2EightPlayer.UI
{
    /// <summary>
    /// --split-test &lt;report&gt;: split screen without a game: the key bindings backed up and put back around a session
    /// (keeping what else the game saved), the config it writes, the port rule, which controllers (of any brand)
    /// need Steam Input, and the warnings. Works in a throwaway folder; the real game and settings aren't touched.
    /// </summary>
    static class SplitScreenTest
    {
        public static int Run(string report)
        {
            var log = new StringBuilder();
            bool ok = true;
            void Check(string what, bool good) { log.AppendLine((good ? "ok   " : "FAIL ") + what); ok &= good; }
            var root = Path.Combine(Path.GetTempPath(), "l4d2-8p-split-test");
            var keepBackup = SplitScreen.BackupFile;
            var keepOpen = SplitScreen.GameOpen;
            var keepCloud = SplitScreen.CloudConfig;
            try
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
                var game = Path.Combine(root, "left4dead2");
                var cfg = Path.Combine(game, "cfg", "config.cfg");
                Directory.CreateDirectory(Path.GetDirectoryName(cfg));
                SplitScreen.BackupFile = Path.Combine(root, "backup", "config.cfg");
                // the Steam Cloud copy, which the game reads (here a throwaway one, never the real)
                var cloud = Path.Combine(root, "userdata", "550", "remote", "cfg", "config.cfg");
                Directory.CreateDirectory(Path.GetDirectoryName(cloud));
                SplitScreen.CloudConfig = () => File.Exists(cloud) ? cloud : null;
                bool open = false;
                SplitScreen.GameOpen = () => open;

                // 1. the bindings around a session
                const string mine = "unbindall\r\nbind \"w\" \"+forward\"\r\nbind \"MOUSE1\" \"+attack\"\r\nbind \"F5\" \"jpeg\"\r\nname \"Toi\"\r\nsensitivity \"3\"\r\njoystick \"0\"\r\n";
                File.WriteAllText(cloud, mine);
                File.WriteAllText(cfg, "unbindall\r\nbind \"w\" \"+forward\"\r\n");   // the folder copy can lag behind the cloud one
                SplitScreen.BackUpBindings(game);
                Check("config.cfg backed up from the Steam Cloud copy (the one the game reads)", SplitScreen.BackupPending && File.ReadAllText(SplitScreen.BackupFile).Contains("F5"));
                // the game's controller config clears the keyboard, and the game saves that (and a new sensitivity)
                const string wiped = "unbindall\r\nbind \"A_BUTTON\" \"+jump\"\r\ncmd2 bind \"A_BUTTON\" \"+jump\"\r\ncmd1 +jlook\r\nname \"Toi\"\r\nsensitivity \"4.5\"\r\njoystick \"1\"\r\nname2 \"Sam\"\r\n";
                File.WriteAllText(cfg, wiped);   // the game saves both copies
                File.WriteAllText(cloud, wiped);
                SplitScreen.BackUpBindings(game);
                Check("a second backup doesn't replace the first", File.ReadAllText(SplitScreen.BackupFile).Contains("+forward"));
                open = true;
                Check("nothing is put back while the game is open", !SplitScreen.RestoreBindings(game) && SplitScreen.BackupPending);
                open = false;
                Check("put back once the game is closed", SplitScreen.RestoreBindings(game) && !SplitScreen.BackupPending);
                var after = File.ReadAllText(cfg);
                var afterCloud = File.ReadAllText(cloud);
                Check("the Steam Cloud copy gets the bindings back too", afterCloud.Contains("bind \"F5\" \"jpeg\"") && afterCloud.Contains("joystick \"0\"") && !afterCloud.Contains("A_BUTTON") && afterCloud.Contains("sensitivity \"4.5\""));
                Check("the keyboard bindings are back", after.Contains("bind \"w\" \"+forward\"") && after.Contains("bind \"MOUSE1\" \"+attack\"") && after.Contains("bind \"F5\" \"jpeg\""));
                Check("the controller bindings and cmd lines are gone", !after.Contains("A_BUTTON") && !after.Contains("+jlook"));
                Check("controllers off again, as before", after.Contains("joystick \"0\"") && !after.Contains("joystick \"1\""));
                Check("what else the game saved is kept (sensitivity 4.5, player 2's name)", after.Contains("sensitivity \"4.5\"") && after.Contains("name2 \"Sam\"") && !after.Contains("sensitivity \"3\""));
                Check("nothing to put back twice", !SplitScreen.RestoreBindings(game));

                // 2. the config the game runs
                SplitScreen.WriteConfig(game, new SplitScreen.Prefs { On = true, Split = 7, Player2Name = "Sam \"The\" Man;quit", Player2Survivor = "Zoey" }, "192.168.0.91", "pa\"ss", "ellis; quit");
                var ss = File.ReadAllText(Path.Combine(game, "cfg", SplitScreen.ConfigName + ".cfg"));
                Check("controllers on, with player 2's buttons and looking up and down", ss.Contains("joystick 1") && ss.Contains("exec 360controller") && ss.Contains("cmd2 +jlook"));
                Check("the split clamped to the three choices", ss.Contains("ss_splitmode 2"));
                Check("player 2's name and the password can't break out of their quotes", ss.Contains("name2 \"Sam 'The' Man,quit\"") && ss.Contains("password \"pa'ss\""));
                Check("joins with both players, the address without a port", ss.Contains("connect_splitscreen localhost 192.168.0.91 2") && !ss.Contains(":27015"));
                Check("the address of a name", SplitScreen.Address("127.0.0.1") == "127.0.0.1");
                Check("player 2's survivor for player 2 (cmd2), as user info", ss.Contains("cmd2 setinfo l4d2_8p_survivor \"zoey\""));
                Check("player 1's survivor: only a real name gets through (\"ellis; quit\" is none)", ss.Contains("\nsetinfo l4d2_8p_survivor \"\"") || ss.Contains("\r\nsetinfo l4d2_8p_survivor \"\""));
                Check("survivor names checked", SplitScreen.Survivor(" Francis ") == "francis" && SplitScreen.Survivor("tank") == "");

                // 3. the port rule
                Check("port 27015 can be joined", SplitScreen.CantJoin(27015) == null);
                Check("another port says why not", SplitScreen.CantJoin(27016)?.Contains("27015") == true);

                // 4. controllers of any brand, and which need Steam Input
                var mix = new[]
                {
                    ("DualSense", SplitScreen.Classify("054C", "0CE6", @"USB\VID_054C&PID_0CE6\1", "USB Composite Device", "USB"), SplitScreen.Kind.PlayStation, true),
                    ("DualSense Edge", SplitScreen.Classify("054C", "0DF2", @"USB\VID_054C&PID_0DF2\1", "USB Composite Device", "USB"), SplitScreen.Kind.PlayStation, true),
                    ("DualShock 4", SplitScreen.Classify("054C", "09CC", @"USB\VID_054C&PID_09CC\1", "Wireless Controller", "USB"), SplitScreen.Kind.PlayStation, true),
                    ("Switch Pro (Bluetooth)", SplitScreen.Classify("057E", "2009", @"BTHENUM\{00001124-0000-1000-8000-00805F9B34FB}_VID&0002057E_PID&2009\1", "Pro Controller", "HIDClass"), SplitScreen.Kind.Switch, true),
                    ("Xbox Series", SplitScreen.Classify("045E", "0B12", @"USB\VID_045E&PID_0B12\1", "Xbox Controller", "XboxComposite"), SplitScreen.Kind.Xbox, false),
                    ("Xbox 360", SplitScreen.Classify("045E", "028E", @"USB\VID_045E&PID_028E\1", "Xbox 360 Controller for Windows", "XnaComposite"), SplitScreen.Kind.Xbox, false),
                    ("8BitDo in Xbox mode", SplitScreen.Classify("2DC8", "3106", @"USB\VID_2DC8&PID_3106&IG_00\1", "USB Input Device", "HIDClass"), SplitScreen.Kind.Xbox, false),
                    ("generic gamepad", SplitScreen.Classify("0079", "0006", @"USB\VID_0079&PID_0006\1", "USB Gamepad", "HIDClass"), SplitScreen.Kind.Other, true),
                };
                foreach (var (what, pad, kind, steam) in mix)
                    Check($"{what}: {pad?.Name ?? "(not a controller)"}, {(steam ? "through Steam Input" : "as it is")}", pad != null && pad.Kind == kind && pad.NeedsSteamInput == steam);
                Check("8BitDo named by its maker", mix[6].Item2?.Name == "8BitDo controller (Xbox mode)");
                Check("Steam's own virtual controller isn't counted twice", SplitScreen.Classify("28DE", "11FF", @"USB\VID_28DE&PID_11FF\1", "Steam Virtual Gamepad", "HIDClass") == null);
                Check("a mouse isn't a controller", SplitScreen.Classify("046D", "C54D", @"USB\VID_046D&PID_C54D\1", "USB Receiver", "USB") == null);

                // 5. the warnings, for mixed pairs
                var ps = mix[0].Item2; var xbox = mix[4].Item2; var pro = mix[3].Item2;
                var allOn = new SplitScreen.SteamInputState { Known = true };
                Check("DualSense + Xbox, Steam Input on: nothing to warn about", SplitScreen.Problems(new List<SplitScreen.Pad> { ps, xbox }, allOn).Count == 0);
                Check("Switch Pro + Xbox, Steam Input on: nothing to warn about", SplitScreen.Problems(new List<SplitScreen.Pad> { pro, xbox }, allOn).Count == 0);
                var off = new SplitScreen.SteamInputState { Known = true, GameOn = false };
                var w = SplitScreen.Problems(new List<SplitScreen.Pad> { ps, xbox }, off);
                Check("Steam Input off with a DualSense: says so and how to turn it on", w.Count == 1 && w[0].Contains("DualSense") && w[0].Contains("Enable Steam Input"));
                Check("two Xbox controllers need nothing from Steam", SplitScreen.Problems(new List<SplitScreen.Pad> { xbox, mix[5].Item2 }, off).Count == 0);
                Check("one controller: says split screen needs two", SplitScreen.Problems(new List<SplitScreen.Pad> { xbox }, allOn).Any(x => x.Contains("one for each player")));
                var noSwitch = new SplitScreen.SteamInputState { Known = true, Switch = false };
                Check("Switch support off in Steam: says so", SplitScreen.Problems(new List<SplitScreen.Pad> { pro, xbox }, noSwitch).Any(x => x.Contains("Switch controller support is off")));
            }
            catch (Exception ex) { Check("no exception: " + ex, false); }
            finally
            {
                SplitScreen.BackupFile = keepBackup;
                SplitScreen.GameOpen = keepOpen;
                SplitScreen.CloudConfig = keepCloud;
                try { Directory.Delete(root, true); } catch { }
            }
            File.WriteAllText(report, log.ToString());
            return ok ? 0 : 1;
        }
    }
}
