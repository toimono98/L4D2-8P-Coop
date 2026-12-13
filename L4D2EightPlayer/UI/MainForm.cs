using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using L4D2EightPlayer.Core;
using L4D2EightPlayer.UI.Themes;

namespace L4D2EightPlayer.UI
{
    public sealed partial class MainForm : Form, ILog, IAppSide
    {
        const string Title = "L4D2 8-Player Co-op · Host";

        Settings settings = Settings.Load();
        Manifest manifest = Manifest.BuiltIn();
        Process serverProcess;
        CancellationTokenSource cts;
        bool busy, loading;
        /// <summary>What RunBusy is doing ("Installing"), for the question when the window is closed meanwhile.</summary>
        string busyWhat = "An install";
        readonly List<FileSystemWatcher> watchers = new List<FileSystemWatcher>();
        readonly System.Windows.Forms.Timer rescanTimer = new System.Windows.Forms.Timer { Interval = 3000 };
        readonly System.Windows.Forms.Timer gameWatch = new System.Windows.Forms.Timer { Interval = 3000 };
        bool gameSeen;
        DateTime gameLaunchAt;
        List<Finding> findings = new List<Finding>();
        /// <summary>The color key for each add-on in your game (by path), and the clashes Disable conflicting settles.</summary>
        Dictionary<string, Rated> ratings = new Dictionary<string, Rated>(StringComparer.OrdinalIgnoreCase);
        List<Clashes.Clash> conflicts = new List<Clashes.Clash>();
        HashSet<string> seen;
        readonly Dictionary<string, string> latestVersions = new Dictionary<string, string>();

        // ================================================================== startup / settings

        async Task OnLoaded()
        {
            try { await StartUp(); }
            finally { Startup.Finish(); }   // the loading screen goes whatever happened
        }

        /// <summary>Everything the Host side does when it opens, step by step on the loading screen (Startup).</summary>
        async Task StartUp()
        {
            Startup.Step(0);
            seen = new HashSet<string>(Json.Load<List<string>>(Path.Combine(Paths.AppData, "seen.json")), StringComparer.OrdinalIgnoreCase);
            manifest = await Manifest.Load(settings.ManifestUrl, this);
            Info($"{Title} ready. Component list: {manifest.Source} (updated {manifest.updated}).");

            Startup.Step(1);
            if (string.IsNullOrWhiteSpace(settings.GamePath) || !GameLocator.IsGameDir(settings.GamePath)) DetectGame(false);
            if (!Preview && SplitScreen.RestoreBindings(settings.ClientGameDir)) Info("Split screen: your key bindings are back as they were.");
            Startup.Step(2);
            if (string.IsNullOrWhiteSpace(settings.ServerRoot) && string.IsNullOrWhiteSpace(settings.ExistingServerPath))
            {
                var tools = GameLocator.FindSteamToolsServer();
                if (tools != null) { settings.ExistingServerPath = settings.ServerRoot = tools; Info("Found a dedicated server installed through Steam: " + tools); }
                else settings.ServerRoot = Path.Combine(Path.GetPathRoot(settings.GamePath ?? @"C:\") ?? @"C:\", "L4D2-8P-Server");
            }
            if (!Preview) settings.Save();

            // If the game is not running, make sure listen-mode loaders are switched off (see LaunchGame).
            if (settings.ClientGameDir != null && Directory.Exists(settings.ClientGameDir) && !Launcher.GameRunning())
            {
                var inst = new Installer(settings.ClientGameDir, this);
                if (inst.State.components.Count > 0 && inst.LoadersEnabled(manifest))
                {
                    inst.SetLoaders(manifest, false);
                    Info("Turned listen-server mods back off (L4D2 is not running).");
                }
            }

            LoadSettingsIntoUi();
            RefreshAll();
            Startup.Step(3);
            await LoadCampaigns();
            SetupWatchers();
            Startup.Step(4);
            if (settings.TargetGameDir != null) await RunScan(auto: true, quiet: true);
            await CleanupStaleForward();
            // the Skins tab read ahead, so opening it the first time shows it whole instead of filling in
            // the first tab in the user's order (Play, unless they moved it), or Setup until the mods are installed
            if (!Preview && !Audit.On) tabs.SelectedIndex = ModsInstalled() ? nav.Order[0] : TabSetup;
            Startup.Step(5);
            if (!Preview && !skinsLoaded) { skinsLoaded = true; await Startup.Briefly(skins.Reload(), 4000); }
            // a download for an automatic update carries on behind the window
            Startup.Step(6);
            var updates = CheckForNewVersion();
            await Startup.Briefly(updates, 1500);
            Startup.Finish();
            await updates;
        }

        /// <summary>A newer release on GitHub (checked once a day): downloaded for automatic updates, else offered in the header.</summary>
        async Task CheckForNewVersion()
        {
            if (Preview) return;
            await UpdateUi.Begin();
        }

        List<Campaigns.Campaign> customCampaigns = new List<Campaigns.Campaign>();

        /// <summary>Adds the custom campaigns in the server's (and your game's) add-ons to the campaign list.</summary>
        async Task LoadCampaigns()
        {
            var dirs = new[] { settings.TargetGameDir, settings.ClientGameDir };
            customCampaigns = await Task.Run(() => Campaigns.Find(dirs));
            FillCampaigns(settings.Map);
            if (customCampaigns.Count > 0)
                Info($"Custom campaigns: {string.Join(", ", customCampaigns.Select(c => c.Title + " (" + c.FirstMap + ")"))}.");
        }

        /// <summary>The campaign's name for a map: official, an installed custom campaign, or "Custom map".</summary>
        string CampaignTitle(string map)
        {
            var c = Campaigns.ForMap(Campaigns.Official, map) ?? Campaigns.ForMap(customCampaigns, map);
            return c != null ? c.Title : "Custom map";
        }

        /// <summary>
        /// The campaign list: the official ones in the game's order, then the custom ones, and the saved map on
        /// its own ("Other map") if it's in none of them. Selects the campaign and chapter that hold this map.
        /// </summary>
        void FillCampaigns(string map)
        {
            var list = Campaigns.Official.Concat(customCampaigns).ToList();
            if (!string.IsNullOrWhiteSpace(map) && Campaigns.ForMap(list, map) == null)
                list.Add(new Campaigns.Campaign { Title = "Other map", Maps = { map.Trim() } });
            var current = Campaigns.ForMap(list, map) ?? list[0];
            bool was = loading;
            loading = true;
            cmbCampaign.BeginUpdate();
            cmbCampaign.Items.Clear();
            cmbCampaign.Items.AddRange(list.ToArray());
            cmbCampaign.EndUpdate();
            cmbCampaign.SelectedItem = current;
            FillChapters(current, map);
            loading = was;
            lblCampaign.Text = current.Title;
            cmbCampaign.DropDownWidth = Math.Max(cmbCampaign.Width, list.Max(c => TextRenderer.MeasureText(c.Title, cmbCampaign.Font).Width) + UI.Themes.Ui.S(30));
        }

        /// <summary>The campaign's chapters by name ("1 · Hotel"), on the one with this map (or the first).</summary>
        void FillChapters(Campaigns.Campaign c, string map)
        {
            bool was = loading;
            loading = true;
            cmbChapter.BeginUpdate();
            cmbChapter.Items.Clear();
            for (int i = 0; i < c.Maps.Count; i++) cmbChapter.Items.Add(c.ChapterLabel(i));
            cmbChapter.EndUpdate();
            cmbChapter.SelectedIndex = Math.Max(0, c.Maps.FindIndex(m => m.Equals(map ?? "", StringComparison.OrdinalIgnoreCase)));
            loading = was;
        }

        /// <summary>The map the server starts on: the chosen chapter of the chosen campaign.</summary>
        string SelectedMap =>
            cmbCampaign.SelectedItem is Campaigns.Campaign c && cmbChapter.SelectedIndex >= 0 && cmbChapter.SelectedIndex < c.Maps.Count
                ? c.Maps[cmbChapter.SelectedIndex] : "c1m1_hotel";

        void LoadSettingsIntoUi()
        {
            loading = true;
            txtGame.Text = settings.GamePath ?? "";
            txtServer.Text = settings.ExistingServerPath ?? settings.ServerRoot ?? "";
            rbDedicated.Checked = settings.Mode != "listen";
            rbListen.Checked = settings.Mode == "listen";
            txtServerName.Text = settings.ServerName;
            numPort.Value = Math.Max(numPort.Minimum, Math.Min(numPort.Maximum, settings.Port));
            txtPassword.Text = settings.Password;
            numPlayers.Value = Math.Max(numPlayers.Minimum, Math.Min(numPlayers.Maximum, settings.MaxPlayers));
            chkFill.Checked = settings.FillWithBots;
            chkHudLook.Checked = settings.HudAddonLook;
            chkSkipIntros.Checked = settings.SkipIntros;
            cmbItemsMode.SelectedItem = settings.ItemsModeOrDefault;
            if (cmbItemsMode.SelectedIndex < 0) cmbItemsMode.SelectedIndex = 1;
            cmbInfectedMode.SelectedItem = settings.InfectedMode;
            if (cmbInfectedMode.SelectedIndex < 0) cmbInfectedMode.SelectedIndex = 1;
            cmbRotation.SelectedItem = settings.RotationMode;
            if (cmbRotation.SelectedIndex < 0) cmbRotation.SelectedIndex = 1;
            UpdateRulesLinks();
            UpdateHudAddonLink();
            cmbMode.SelectedItem = settings.GameMode;
            if (cmbMode.SelectedIndex < 0) cmbMode.SelectedIndex = 0;
            cmbDifficulty.SelectedItem = settings.Difficulty;
            if (cmbDifficulty.SelectedIndex < 0) cmbDifficulty.SelectedIndex = 1;
            FillCampaigns(settings.Map);
            rbDirect.Checked = settings.JoinMethod != "lobby";
            rbLobby.Checked = settings.JoinMethod == "lobby";
            cmbNetwork.SelectedItem = settings.Internet ? "internet" : settings.NetworkMode;
            txtLobbyAddress.Text = settings.LobbyAddress;
            chkSync.Checked = settings.SyncAddons;
            chkUpdateOnStart.Checked = settings.UpdateServerOnStart;
            chkScanFirst.Checked = settings.ScanBeforeLaunch;
            chkWatch.Checked = settings.WatchMods;
            loading = false;
        }

        void ReadPlaySettings()
        {
            if (loading) return;
            settings.ServerName = txtServerName.Text.Trim();
            settings.Port = (int)numPort.Value;
            settings.Password = txtPassword.Text;
            settings.MaxPlayers = (int)numPlayers.Value;
            settings.FillWithBots = chkFill.Checked;
            settings.HudAddonLook = chkHudLook.Checked;
            settings.SkipIntros = chkSkipIntros.Checked;
            settings.ItemsMode = cmbItemsMode.SelectedItem as string ?? "auto";
            settings.InfectedMode = cmbInfectedMode.SelectedItem as string ?? "auto";
            settings.RotationMode = cmbRotation.SelectedItem as string ?? "next";
            UpdateRulesLinks();
            UpdateHudAddonLink();
            settings.GameMode = cmbMode.SelectedItem as string ?? "coop";
            settings.Difficulty = cmbDifficulty.SelectedItem as string ?? "Normal";
            settings.Map = SelectedMap;
            settings.JoinMethod = rbLobby.Checked ? "lobby" : "direct";
            settings.NetworkMode = cmbNetwork.SelectedItem as string ?? "internet";
            settings.LobbyAddress = txtLobbyAddress.Text.Trim();
            settings.SyncAddons = chkSync.Checked;
            settings.UpdateServerOnStart = chkUpdateOnStart.Checked;
            settings.ScanBeforeLaunch = chkScanFirst.Checked;
            settings.Save();
            UpdatePlayState();
        }

        /// <summary>The "Custom rules…" links only show while their setting is on Custom.</summary>
        void UpdateRulesLinks()
        {
            lnkItemsRules.Visible = settings.ItemsModeOrDefault == "custom";
            lnkInfectedRules.Visible = settings.InfectedMode == "custom";
        }

        void EditItemRules()
        {
            var rules = new[]
            {
                new RulesDialog.Rule { Title = "Weapons", Detail = "Weapon piles, pistols, melee weapons", Value = settings.ItemsCustomWeapons },
                new RulesDialog.Rule { Title = "Throwables", Detail = "Molotovs, pipe bombs, bile jars", Value = settings.ItemsCustomThrowables },
                new RulesDialog.Rule { Title = "Healing", Detail = "First aid kits, pills, adrenaline, defibrillators", Value = settings.ItemsCustomHealing },
            };
            if (!EditRules("More items for 5+: custom rules", rules)) return;
            settings.ItemsCustomWeapons = rules[0].Value;
            settings.ItemsCustomThrowables = rules[1].Value;
            settings.ItemsCustomHealing = rules[2].Value;
            settings.Save();
        }

        void EditInfectedRules()
        {
            var rules = new[]
            {
                new RulesDialog.Rule { Title = "Specials at once", Detail = "How many special infected can be alive together", Value = settings.InfectedCustomSpecials },
                new RulesDialog.Rule { Title = "Horde size", Detail = "Common infected limit, mobs and panic hordes", Value = settings.InfectedCustomHorde },
                new RulesDialog.Rule { Title = "Tank health", Detail = "Set when each Tank spawns", Value = settings.InfectedCustomTank },
                new RulesDialog.Rule { Title = "Faster specials", Detail = "How much sooner a dead special's slot refills", Value = settings.InfectedCustomRespawn, Max = 75 },
            };
            if (!EditRules("Harder infected for 5+: custom rules", rules)) return;
            settings.InfectedCustomSpecials = rules[0].Value;
            settings.InfectedCustomHorde = rules[1].Value;
            settings.InfectedCustomTank = rules[2].Value;
            settings.InfectedCustomRespawn = rules[3].Value;
            settings.Save();
        }

        bool EditRules(string title, RulesDialog.Rule[] rules)
        {
            const string intro = "Each rule is % more for every survivor beyond 4. 25% matches Auto: with 8 survivors, 4 x 25% = twice the normal amount. " +
                "Bots count as survivors. Applies the next time you start the server.";
            using (var d = new RulesDialog(title, intro, rules))
            {
                if (d.ShowDialog(this) != DialogResult.OK) return false;
                d.Save();
                return true;
            }
        }

        /// <summary>The add-on link under the HUD setting: what this PC has, and the one thing to do about it.</summary>
        void UpdateHudAddonLink()
        {
            var st = HudAddon.Check(settings.GamePath);
            switch (st)
            {
                case HudAddon.Status.Installed: lnkHudAddon.Text = "Add-on installed on this PC · Remove"; break;
                case HudAddon.Status.Outdated: lnkHudAddon.Text = "Update the add-on on this PC"; break;
                case HudAddon.Status.Disabled: lnkHudAddon.Text = "Add-on is off in the game's Add-ons menu · Turn on"; break;
                case HudAddon.Status.NotInstalled: lnkHudAddon.Text = "Install the add-on on this PC"; break;
                default: lnkHudAddon.Text = "Set the game folder to install the add-on"; break;
            }
            lnkHudAddon.LinkColor = st == HudAddon.Status.Installed ? Theme.Muted : Theme.Amber;
            lnkHudAddon.Enabled = st != HudAddon.Status.NoGame;
        }

        void ToggleHudAddon()
        {
            try
            {
                if (HudAddon.Check(settings.GamePath) == HudAddon.Status.Installed) HudAddon.Remove(settings.GamePath);
                else HudAddon.Install(settings.GamePath);
                Info(HudAddon.Describe(HudAddon.Check(settings.GamePath)) + " (" + HudAddon.FilePath(settings.GamePath) + ").");
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "HUD add-on", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            UpdateHudAddonLink();
            RefreshComponents();
        }

        void SaveAndRefresh()
        {
            settings.Save();
            RefreshAll();
            SetupWatchers();
        }

        void RefreshAll()
        {
            bool listen = settings.Mode == "listen";
            var gameOk = GameLocator.IsGameDir(settings.GamePath);
            lblGameStatus.Text = gameOk
                ? "L4D2 " + (GameLocator.PatchVersion(settings.GamePath) ?? "") + " found" + (Launcher.GameRunning() ? " · running" : "")
                : "Left 4 Dead 2 not found · click Detect or Browse";
            lblGameStatus.ForeColor = gameOk ? Theme.Muted : Theme.Amber;

            txtServer.Enabled = btnServerBrowse.Enabled = !listen;
            if (listen) lblServerStatus.Text = "Listen mode installs into your game folder. The mods are only switched on while you play through this tool.";
            else
            {
                var dir = settings.ServerInstallDir;
                bool installed = GameLocator.IsServerDir(dir);
                lblServerStatus.Text = installed
                    ? $"Dedicated server found ({GameLocator.PatchVersion(dir) ?? "version unknown"}) in {dir}"
                    : $"The dedicated server will be downloaded with SteamCMD into {dir ?? "(choose a folder)"} (about 10 GB).";
            }
            lblServerStatus.ForeColor = Theme.Muted;
            if (!listen && ServerBehind())
            {
                lblServerStatus.Text += " · behind your game (Steam updated it): Install / update, or starting the server, updates it";
                lblServerStatus.ForeColor = Theme.Amber;
            }

            RefreshComponents();
            UpdatePlayState();
            UpdateHudAddonLink();
        }

        void SaveSelection()
        {
            var items = lvComponents.Items.Cast<ListViewItem>().ToList();
            if (items.Any(i => i == null)) return;   // the list is still being made: not the user's choice yet
            settings.Selected = items.Where(i => i.Checked && i.Tag is Component).Select(i => ((Component)i.Tag).id).ToList();
            settings.Save();
        }

        void RefreshComponents()
        {
            loading = true;
            lvComponents.BeginUpdate();
            lvComponents.Items.Clear();
            var target = settings.TargetGameDir;
            Installer inst = target != null && Directory.Exists(target) ? new Installer(target, this) : null;
            var groups = new Dictionary<string, object>();
            foreach (var c in manifest.components.Where(c => c.AppliesTo(settings.Mode)))
            {
                if (!groups.ContainsKey(c.group ?? "Other"))
                {
                    groups[c.group ?? "Other"] = null;
                    var label = (c.group ?? "Other") + (c.group == "Core" ? " · required" : "");
                    lvComponents.Items.Add(new ListViewItem(new[] { label, "", "" }) { Tag = new SectionRow() });
                }
                var status = inst?.Status(c) ?? ComponentStatus.NotInstalled;
                var installedVersion = inst?.InstalledVersion(c);
                string statusText;
                switch (status)
                {
                    case ComponentStatus.Installed: statusText = "Installed"; break;
                    case ComponentStatus.Modified: statusText = "Installed (files changed)"; break;
                    case ComponentStatus.FoundUnmanaged: statusText = "Found (your existing copy)"; break;
                    default: statusText = "Not installed"; break;
                }
                if (installedVersion != null && latestVersions.TryGetValue(c.id, out var latest) && latest != null && latest != installedVersion)
                    statusText = "Update available: " + latest;
                if (c.client != null) ClientStatus(c, out status, out statusText);

                var item = new ListViewItem(new[] { c.name + (c.required ? "  (required)" : ""), statusText, installedVersion ?? "" }) { Tag = c, ToolTipText = c.name + Environment.NewLine + c.description };
                // Until the user saves a selection: defaults, plus anything already installed.
                bool installed = status == ComponentStatus.Installed || status == ComponentStatus.Modified;
                bool selected = settings.Selected == null ? (c.required || c.@default || installed) : (c.required || settings.Selected.Contains(c.id));
                item.Checked = selected;
                if (statusText.StartsWith("Update")) item.ForeColor = Theme.Amber;
                else if (status == ComponentStatus.NotInstalled) item.ForeColor = Theme.Muted;
                else item.ForeColor = Theme.Bone;
                lvComponents.Items.Add(item);
            }
            lvComponents.EndUpdate();
            loading = false;
            ShowSetupSummary();
        }

        /// <summary>The Setup tab's one line: what Install / update would do.</summary>
        void ShowSetupSummary()
        {
            var items = lvComponents.Items.Cast<ListViewItem>().Where(i => i.Tag is Component && i.Checked).ToList();
            int missing = items.Count(i => i.SubItems[1].Text == "Not installed");
            int updates = items.Count(i => i.SubItems[1].Text.StartsWith("Update"));
            bool checkedOnline = updatesKnown || Preview;
            lblSetupSummary.Text = missing > 0 ? $"{missing} of {items.Count} components aren't installed yet. Install / update gets them." + (updates > 0 ? $" {updates} update{(updates == 1 ? "" : "s")} too." : "")
                : updates > 0 ? $"Everything is installed. {updates} update{(updates == 1 ? " is" : "s are")} available: Install / update applies {(updates == 1 ? "it" : "them")}."
                : checkedOnline ? "Everything is installed and up to date."
                : "Everything is installed. Checking for updates…";
            lblSetupSummary.ForeColor = missing > 0 || updates > 0 ? Theme.Amber : Theme.Bone;
        }

        bool updatesChecked, updatesKnown;

        /// <summary>The first time Setup is opened in a session: look for updates by itself.</summary>
        /// <summary>
        /// The dedicated server is behind your game: a different version, or the same version number with older game
        /// files (a patch can leave the number alone). See GameLocator.CompareServer.
        /// </summary>
        bool ServerBehind()
        {
            if (settings.Mode != "dedicated" || !GameLocator.IsServerDir(settings.ServerInstallDir) || !GameLocator.IsGameDir(settings.GamePath)) return false;
            var cv = GameLocator.PatchVersion(settings.GamePath);
            var sv = GameLocator.PatchVersion(settings.ServerInstallDir);
            return (cv != null && sv != null && cv != sv) || GameLocator.CompareServer(settings.GamePath, settings.ServerInstallDir) == GameLocator.ServerSync.ServerBehind;
        }

        async Task MaybeCheckUpdates()
        {
            if (updatesChecked || Preview || busy || settings.TargetGameDir == null || !Directory.Exists(settings.TargetGameDir)) return;
            updatesChecked = true;
            await CheckUpdates();
        }

        /// <summary>Status of a piece that lives in the player's own game (the HUD add-on) rather than the server.</summary>
        void ClientStatus(Component c, out ComponentStatus status, out string text)
        {
            var st = HudAddon.Check(settings.GamePath);
            status = st == HudAddon.Status.Installed || st == HudAddon.Status.Outdated || st == HudAddon.Status.Disabled ? ComponentStatus.Installed : ComponentStatus.NotInstalled;
            text = st == HudAddon.Status.Installed ? "Installed in your game"
                 : st == HudAddon.Status.Outdated ? "Update available"
                 : st == HudAddon.Status.Disabled ? "Installed (off in the game's Add-ons menu)"
                 : "Not installed";
        }

        void ShowComponentInfo()
        {
            if (lvComponents.SelectedItems.Count == 0 || !(lvComponents.SelectedItems[0].Tag is Component c)) return;
            var src = c.archive?.repo != null ? "github.com/" + c.archive.repo : c.archive?.latest != null ? new Uri(c.archive.latest).Host : c.@base != null ? new Uri(c.@base).Host + new Uri(c.@base).AbsolutePath.Split('/').Skip(1).Take(2).Aggregate("", (a, b) => a + "/" + b) : "";
            var deps = c.requires?.Count > 0 ? "  Needs: " + string.Join(", ", c.requires.Select(d => manifest.Get(d)?.name ?? d)) + "." : "";
            var compile = c.compile?.Count > 0 ? "  Compiled on your PC from source with SourceMod's compiler." : "";
            txtComponentInfo.Text = $"{c.description}{deps}{compile}{Environment.NewLine}Source: {src}";
        }

        // ================================================================== folders

        void DetectGame(bool announce)
        {
            var game = GameLocator.FindGame();
            if (game != null)
            {
                settings.GamePath = game;
                txtGame.Text = game;
                if (announce) Info("Found Left 4 Dead 2 at " + game);
                SaveAndRefresh();
            }
            else if (announce)
                MessageBox.Show(this, "Left 4 Dead 2 was not found in your Steam libraries. Use Browse to pick the folder containing left4dead2.exe.", Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        void BrowseGame()
        {
            using (var d = new FolderBrowserDialog { Description = "Select the 'Left 4 Dead 2' folder (it contains left4dead2.exe)", SelectedPath = settings.GamePath ?? "" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                var p = d.SelectedPath;
                if (!GameLocator.IsGameDir(p) && GameLocator.IsGameDir(Path.GetDirectoryName(p))) p = Path.GetDirectoryName(p);
                if (!GameLocator.IsGameDir(p))
                {
                    MessageBox.Show(this, "That folder does not contain left4dead2.exe and a left4dead2 subfolder.", Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                settings.GamePath = p;
                txtGame.Text = p;
                SaveAndRefresh();
            }
        }

        void BrowseServer()
        {
            using (var d = new FolderBrowserDialog { Description = "Choose where the dedicated server lives. Pick an existing srcds folder to reuse it, or an empty folder for a new install.", ShowNewFolderButton = true })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                SetServerFolder(d.SelectedPath);
                txtServer.Text = d.SelectedPath;
            }
        }

        void SetServerFolder(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            if (GameLocator.IsServerDir(path)) { settings.ExistingServerPath = path; settings.ServerRoot = path; }
            else if (GameLocator.IsServerDir(Path.Combine(path, "server"))) { settings.ExistingServerPath = null; settings.ServerRoot = path; }
            else { settings.ExistingServerPath = null; settings.ServerRoot = path; }
            SaveAndRefresh();
        }

        static void OpenFolder(string path)
        {
            if (!string.IsNullOrEmpty(path) && Directory.Exists(path)) Process.Start("explorer.exe", "\"" + path + "\"");
        }

        void ShowManualExtras()
        {
            var text = "These fixes are only published on the AlliedModders forum, which blocks automatic downloads. "
                     + "If you want them, download the .smx and put it in addons\\sourcemod\\plugins. The compatibility scan checks them like any other plugin.\n\n"
                     + string.Join("\n\n", manifest.manual.Select(m => $"• {m.name}\n   {m.why}\n   {m.url}"))
                     + "\n\nOpen these pages in your browser now?";
            if (MessageBox.Show(this, text, "Forum-only extras", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                foreach (var m in manifest.manual) Process.Start(m.url);
        }

        // ================================================================== install

        async Task InstallSelected()
        {
            if (!GameLocator.IsGameDir(settings.GamePath))
            {
                MessageBox.Show(this, "Set your Left 4 Dead 2 folder first.", Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (settings.Mode == "listen" && Launcher.GameRunning())
            {
                MessageBox.Show(this, "Close Left 4 Dead 2 before installing into it.", Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (settings.Mode == "dedicated" && serverProcess != null && !serverProcess.HasExited)
            {
                MessageBox.Show(this, "Stop the server before installing or updating.", Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var ids = lvComponents.Items.Cast<ListViewItem>().Where(i => i.Checked && i.Tag is Component).Select(i => ((Component)i.Tag).id);
            var list = manifest.Resolve(ids, settings.Mode);
            bool newServer = settings.Mode == "dedicated" && !GameLocator.IsServerDir(settings.ServerInstallDir);
            bool needServer = newServer || ServerBehind();

            var hosts = list.Select(c => c.archive?.repo != null ? "github.com" : c.archive?.latest != null ? new Uri(c.archive.latest).Host : c.@base != null ? new Uri(c.@base).Host : null)
                            .Where(h => h != null).Distinct();
            var msg = (needServer ? (newServer ? $"• Left 4 Dead 2 Dedicated Server from Valve via SteamCMD (about 10 GB) into:\n   {settings.ServerInstallDir}\n"
                                               : $"• The dedicated server's update from Valve via SteamCMD (only what changed), in:\n   {settings.ServerInstallDir}\n") : "")
                    + $"• {list.Count} mod component(s) into:\n   {settings.TargetGameDir}\n\n"
                    + string.Join("\n", list.Select(c => "   - " + c.name))
                    + $"\n\nDownloads come from: {string.Join(", ", hosts)}{(needServer ? ", Valve (Steam)" : "")}.\n"
                    + "Any existing file that gets replaced is backed up first, and 'Remove everything' puts it back.\n\nDownload and install now?";
            if (MessageBox.Show(this, msg, "Install / update", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

            await RunBusy("Installing", async ct =>
            {
                if (needServer) await SteamCmd.UpdateServer(settings.ServerRoot, settings.ServerInstallDir, this, ct);
                var target = settings.TargetGameDir;
                var inst = new Installer(target, this);
                int failed = 0;
                foreach (var c in list)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        if (c.client != null)
                        {
                            Info($"── {c.name}");
                            HudAddon.Install(settings.GamePath);
                            Info("   " + HudAddon.FilePath(settings.GamePath));
                        }
                        else await Task.Run(() => inst.Install(c, ct), ct);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        failed++;
                        Error($"{c.name}: {ex.Message}");
                        if (c.required) throw new InvalidOperationException($"A required component failed ({c.name}). Fix the problem above and run Install again.");
                    }
                }
                inst.ApplySourceModGuard(manifest);
                ServerConfig.Apply(settings, target, customCampaigns);
                Info("Wrote 8-player settings to cfg\\" + (settings.Mode == "listen" ? "listenserver.cfg" : "server.cfg") + " and cfg\\sourcemod\\l4dmultislots.cfg.");
                if (settings.Mode == "listen")
                {
                    inst.SetLoaders(manifest, false);
                    Info("Listen mode: the mods stay switched off until you launch through the Play tab, so normal Steam launches stay clean.");
                }
                Info(failed == 0 ? "All components installed." : $"Done, but {failed} optional component(s) failed (see above).");
            });

            latestVersions.Clear();
            RefreshAll();
            await RunScan(auto: false, quiet: true);
            OfferLobbyMod();
            tabs.SelectedIndex = findings.Any(f => f.Severity == Severity.Problem) ? TabMods : TabPlay;
        }

        void OfferLobbyMod()
        {
            var lobby = findings.FirstOrDefault(f => f.Kind == "Requirement" && f.FixTarget == Compat.LobbyModId);
            if (lobby == null || lobby.Summary.StartsWith("Subscribed and")) return;
            if (MessageBox.Show(this, "For the 8-slot in-game lobby, the host needs the '8 Slots Lobby Mod' from the Steam Workshop (you don't need it for direct connect).\n\nOpen its Workshop page so you can subscribe?",
                    Title, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                Compat.Apply(lobby, settings.ClientGameDir);
        }

        async Task CheckUpdates()
        {
            await RunBusy("Checking for updates", async ct =>
            {
                var inst = new Installer(settings.TargetGameDir, this);
                int updates = 0;
                foreach (var c in manifest.components.Where(c => c.archive != null && c.AppliesTo(settings.Mode)))
                {
                    try
                    {
                        var latest = await Installer.LatestVersion(c, ct);
                        latestVersions[c.id] = latest;
                        var cur = inst.InstalledVersion(c);
                        if (cur != null && latest != cur) { updates++; Info($"{c.name}: {cur} → {latest}"); }
                    }
                    catch (Exception ex) { Warn($"{c.name}: could not check ({ex.Message})"); }
                }
                if (ServerBehind()) { updates++; Warn("The dedicated server is behind your game (Steam updated the game). Install / update updates the server with SteamCMD."); }
                Info(updates == 0 ? "Everything is up to date."
                                  : $"{updates} update(s) available. Install / update on the Setup tab applies them.");
            });
            updatesKnown = true;
            RefreshComponents();
        }

        async Task UninstallHighlighted()
        {
            var sel = lvComponents.SelectedItems.Cast<ListViewItem>().Select(i => i.Tag).OfType<Component>().ToList();
            if (sel.Count == 0) { MessageBox.Show(this, "Highlight one or more components in the list first.", Title); return; }
            var required = sel.Where(c => c.required).ToList();
            var text = $"Remove {sel.Count} component(s)?" + (required.Count > 0 ? "\n\nRequired components are selected, so 8-player mode will stop working until you install them again." : "");
            if (MessageBox.Show(this, text, Title, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            await RunBusy("Removing", ct => Task.Run(() =>
            {
                var inst = new Installer(settings.TargetGameDir, this);
                foreach (var c in sel)
                {
                    if (c.client != null) { HudAddon.Remove(settings.GamePath); Info("Removed " + c.name + "."); }
                    else inst.Uninstall(c);
                }
            }, ct));
            RefreshAll();
        }

        async Task UninstallAll()
        {
            if (MessageBox.Show(this, $"Remove everything this tool installed from\n{settings.TargetGameDir}\nand restore the files it replaced?\n\n(The dedicated server itself and your own mods are left alone.)",
                    Title, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            await RunBusy("Removing", ct => Task.Run(() =>
            {
                var target = settings.TargetGameDir;
                var inst = new Installer(target, this);
                foreach (var id in inst.State.components.Keys.ToList())
                {
                    var c = manifest.Get(id) ?? new Component { id = id, name = id };
                    inst.Uninstall(c);
                }
                foreach (var s in inst.State.synced.ToList())
                {
                    var p = Paths.Join(target, s.path);
                    if (File.Exists(p)) File.Delete(p);
                    inst.State.synced.Remove(s);
                }
                inst.State.Save(target);
                ServerConfig.ClearBlock(Path.Combine(target, "cfg", "server.cfg"));
                ServerConfig.ClearBlock(Path.Combine(target, "cfg", "listenserver.cfg"));
                ServerConfig.ClearBlock(Path.Combine(target, "cfg", "sourcemod", "l4dmultislots.cfg"));
                Info("Everything installed by this tool was removed.");
            }, ct));
            RefreshAll();
        }

        // ================================================================== compatibility

        ScanContext Context() => new ScanContext
        {
            Manifest = manifest,
            Mode = settings.Mode,
            ClientGameDir = GameLocator.IsGameDir(settings.GamePath) ? settings.ClientGameDir : null,
            ServerGameDir = settings.TargetGameDir,
            ServerRoot = settings.Mode == "listen" ? settings.GamePath : settings.ServerInstallDir,
            SyncAddons = settings.SyncAddons,
            JoinMethod = settings.JoinMethod,
            State = settings.TargetGameDir != null && Directory.Exists(settings.TargetGameDir) ? InstallState.Load(settings.TargetGameDir) : null,
        };

        async Task RunScan(bool auto, bool quiet = false)
        {
            if (busy && auto) { rescanTimer.Start(); return; }
            var ctx = Context();
            lblSummary.Text = "Scanning...";
            List<Finding> result;
            Clashes.Survey survey;
            try
            {
                (result, survey) = await Task.Run(() => (Compat.Scan(ctx), Clashes.Look(ctx.ClientGameDir, ctx.Manifest)));
            }
            catch (Exception ex) { Error("Scan failed: " + ex.Message); lblSummary.Text = ""; return; }
            // the color key: conflicts and requirements, and red for what the scan found a problem with
            ratings = Ratings.Rate(survey, path => Unusable(result, path));
            try { conflicts = Clashes.Conflicts(survey, SkinPrefs.Load()); } catch { conflicts = new List<Clashes.Clash>(); }
            btnConflicts.Text = $"Disable conflicting ({conflicts.Count})";
            btnConflicts.Size = btnConflicts.GetPreferredSize(System.Drawing.Size.Empty);
            btnConflicts.Visible = conflicts.Count > 0;

            bool firstRun = seen.Count == 0;
            var fresh = new List<Finding>();
            foreach (var f in result.Where(f => !string.IsNullOrEmpty(f.Location) && (f.Kind == "Addon" || f.Kind == "Plugin")))
            {
                if (!seen.Contains(f.Location))
                {
                    if (!firstRun) { f.IsNew = true; fresh.Add(f); }
                    seen.Add(f.Location);
                }
            }
            if (!Preview) Json.Save(Path.Combine(Paths.AppData, "seen.json"), seen.ToList());

            findings = result;
            ShowFindings();

            int problems = result.Count(f => f.Severity == Severity.Problem), warnings = result.Count(f => f.Severity == Severity.Warning);
            if (!quiet || fresh.Count > 0)
                Info($"Compatibility scan: {result.Count(f => f.Kind == "Addon")} addon(s), {result.Count(f => f.Kind == "Plugin")} plugin(s): {problems} problem(s), {warnings} warning(s).");

            if (fresh.Count > 0)
            {
                foreach (var f in fresh)
                {
                    var r = RatingFor(f);
                    Info($"New {f.Kind.ToLower()} detected: {f.Name} → {Verdict(f)}" + (r == null ? "" : $" · rated {r.Name} ({r.Why})"));
                }
                // a new add-on that clashes with one that's on: say so, Disable conflicting settles it
                var clashing = fresh.Where(f => conflicts.Any(c => Same(c.A.Path, f.Location) || Same(c.B.Path, f.Location))).ToList();
                var head = fresh.Count == 1 ? $"New mod checked: {fresh[0].Name}" : $"{fresh.Count} new mods checked";
                var body = clashing.Count > 0 ? (fresh.Count == 1 ? "It conflicts" : $"{clashing.Count} of them conflict") + " with another add-on: Disable conflicting on the Mods tab"
                         : fresh.Count == 1 ? Verdict(fresh[0]) : $"{fresh.Count(f => f.Severity >= Severity.Warning)} need attention";
                tray.ShowBalloonTip(6000, head, body + " (click for details)", fresh.Any(f => f.Severity >= Severity.Warning) || clashing.Count > 0 ? ToolTipIcon.Warning : ToolTipIcon.Info);
            }
            // the skin picker shows the same colors: it reads the add-ons again after a change
            if (auto && skinsLoaded && !skinsReloading) { skinsReloading = true; try { await skins.Reload(); } finally { skinsReloading = false; } }
        }

        bool skinsReloading;
        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        /// <summary>Why the scan says an add-on can't be used (a problem it found), or null.</summary>
        static string Unusable(List<Finding> found, string path)
        {
            var f = found.FirstOrDefault(x => x.Kind == "Addon" && Same(x.Location, path) && x.Severity == Severity.Problem);
            if (f == null) return null;
            var d = f.Details.FirstOrDefault(x => x.StartsWith("[Problem] "));
            return "the compatibility check found a problem: " + (d != null ? d.Substring("[Problem] ".Length).TrimEnd('.') : f.Summary);
        }

        Rated RatingFor(Finding f) => f != null && f.Kind == "Addon" && f.Location != null && ratings.TryGetValue(f.Location, out var r) ? r : null;

        /// <summary>Disable conflicting: each clashing pair with a suggestion, then the choices applied and a fresh scan.</summary>
        async Task DisableConflicting()
        {
            int n = ConflictsForm.Run(this, settings.ClientGameDir, manifest);
            if (n < 0) return;
            Info(n == 0 ? "Disable conflicting: every pair kept as it is." : $"Disable conflicting: turned off {n} add-on{(n == 1 ? "" : "s")}. They stay installed; turn them back on in the game's Add-ons menu or on the Skins tab.");
            await RunScan(auto: true, quiet: true);
        }

        static void Light(Tile t, bool on, Color fill, Color border, Color number)
        {
            t.Fill = on ? fill : Theme.Panel;
            t.Border = on ? border : Theme.LineSoft;
            t.NumberColor = on ? number : Theme.Muted;
            t.LabelColor = on ? (fill == Theme.Red ? Theme.BoneText : Theme.Bone) : Theme.Faint;
            t.Invalidate();
        }

        static string Verdict(Finding f) =>
            f.Severity == Severity.Problem ? "Problem: " + f.Details.FirstOrDefault()
            : f.Severity == Severity.Warning ? "warning: " + f.Details.FirstOrDefault()
            : "compatible with 8 players";

        void ShowFindings()
        {
            lvFindings.BeginUpdate();
            lvFindings.Items.Clear();
            foreach (var f in findings)
            {
                // only what needs a look says so; a clean mod leaves the column empty
                string status = f.Severity == Severity.Problem ? "Problem" : f.Severity == Severity.Warning ? "Warning" : f.Severity == Severity.Info ? "Note" : "";
                var rated = RatingFor(f);
                var item = new ListViewItem(new[] { rated == null ? "" : RatingStyle.Dot(rated.Rating), status, f.Kind, (f.IsNew ? "New · " : "") + f.Name, f.Summary ?? "" })
                {
                    Tag = f, UseItemStyleForSubItems = false,
                    ToolTipText = f.Name + (string.IsNullOrEmpty(f.Summary) ? "" : Environment.NewLine + f.Summary) + (rated == null ? "" : Environment.NewLine + rated.Name + ": " + rated.Why),
                };
                var statusColor = f.Severity == Severity.Problem ? Theme.Hex("#ff8a7a") : f.Severity == Severity.Warning ? Theme.Amber : Theme.Faint;
                item.ForeColor = rated == null ? Theme.Muted : RatingStyle.Color(rated.Rating);
                item.SubItems[1].ForeColor = statusColor;
                item.SubItems[2].ForeColor = Theme.Muted;
                item.SubItems[3].ForeColor = Theme.Bone;
                item.SubItems[4].ForeColor = Theme.Muted;
                if (f.Severity == Severity.Problem) item.BackColor = Theme.ProblemBg;
                else if (f.Severity == Severity.Warning) item.BackColor = Theme.WarningBg;
                if (f.IsNew) item.Font = Theme.BodyBold(10f);
                lvFindings.Items.Add(item);
            }
            lvFindings.EndUpdate();
            int p = findings.Count(f => f.Severity == Severity.Problem), w = findings.Count(f => f.Severity == Severity.Warning);
            lblSummary.Text = p + w == 0 ? "No problems found" : $"{p} problem(s), {w} warning(s)";
            tileProblems.Count = p;
            tileWarnings.Count = w;
            // a tile lights up only when it has something in it: red for problems, amber for warnings
            Light(tileProblems, p > 0, Theme.Red, Theme.Red, Theme.BoneText);
            Light(tileWarnings, w > 0, Theme.WarningBg, Theme.Amber, Theme.Amber);
            tileClear.Count = findings.Count(f => f.Severity <= Severity.Info && (f.Kind == "Addon" || f.Kind == "Plugin"));
            nav.SetItem(1, p > 0 ? $"Mods ({p})" : "Mods");
            ShowFindingDetail(SelectedFinding());
            var latestNew = findings.FirstOrDefault(f => f.IsNew);
            if (latestNew != null)
            {
                newModTitle.Text = latestNew.Name;
                newModBody.Text = (latestNew.Summary ?? "") + " · " + Verdict(latestNew);
                newModNote.Visible = true;
            }
        }

        Finding SelectedFinding() => lvFindings.SelectedItems.Count > 0 ? (Finding)lvFindings.SelectedItems[0].Tag : null;

        async Task FixHighlighted()
        {
            var f = SelectedFinding();
            if (f == null || f.Fix == FixAction.None) { MessageBox.Show(this, "Highlight an addon or plugin in the list first.", Title); return; }
            if (f.Managed && f.Fix == FixAction.DisablePlugin &&
                MessageBox.Show(this, "This plugin is part of the 8-player setup. Disable it anyway?", Title, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            try { Info(Compat.Apply(f, settings.ClientGameDir)); }
            catch (Exception ex) { Error(ex.Message); MessageBox.Show(this, ex.Message, Title, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            await RunScan(auto: false, quiet: true);
        }

        void SetupWatchers()
        {
            foreach (var w in watchers) w.Dispose();
            watchers.Clear();
            if (!settings.WatchMods) return;

            void Watch(string dir, string filter, bool sub)
            {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
                var w = new FileSystemWatcher(dir, filter) { IncludeSubdirectories = sub, NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
                FileSystemEventHandler h = (s, e) => { try { if (!IsDisposed && IsHandleCreated) BeginInvoke((Action)(() => { rescanTimer.Stop(); rescanTimer.Start(); })); } catch (InvalidOperationException) { /* closing */ } };
                w.Created += h; w.Changed += h; w.Deleted += h;
                w.Renamed += (s, e) => h(s, e);
                w.EnableRaisingEvents = true;
                watchers.Add(w);
            }

            if (settings.ClientGameDir != null) Watch(Path.Combine(settings.ClientGameDir, "addons"), "*.vpk", true);
            var target = settings.TargetGameDir;
            if (target != null)
            {
                Watch(Path.Combine(target, "addons", "sourcemod", "plugins"), "*.smx", true);
                if (settings.Mode == "dedicated") Watch(Path.Combine(target, "addons"), "*.vpk", false);
            }
        }

        // ================================================================== play

        void UpdatePlayState()
        {
            bool listen = settings.Mode == "listen";
            bool running = serverProcess != null && !serverProcess.HasExited;
            grpServer.Text = listen ? "Listen server (uses your game)" : "Dedicated server";
            txtServerName.Enabled = numPort.Enabled = txtPassword.Enabled = cmbCampaign.Enabled = cmbChapter.Enabled = cmbMode.Enabled = !listen;
            numPlayers.Maximum = listen ? 8 : 16;
            rbDirect.Enabled = rbLobby.Enabled = txtLobbyAddress.Enabled = chkSync.Enabled = chkUpdateOnStart.Enabled = !listen;
            btnStart.Visible = btnStop.Visible = !listen;
            btnStart.Enabled = !running && !busy && !starting;
            btnJoin.Enabled = !busy && !starting;
            btnStop.Enabled = running;
            btnJoin.Text = listen ? "Launch L4D2 to host" : "Launch L4D2 & join";
            lblServerState.Text = listen ? "Your game runs -insecure (no VAC) while you host" : "Your game stays VAC-secure. The mods run on the server";
            lblServerState.ForeColor = listen ? Theme.Amber : Theme.Muted;
            rbLobby.Enabled = !listen && settings.Internet;
            rbDirect.Visible = rbLobby.Visible = joinMethodBox.Visible = settings.Internet && !listen;
            txtLobbyAddress.Enabled = rbLobby.Enabled;
            lblNetworkNote.Text = NetworkNote();
            nav.Status = listen ? (gameWatch.Enabled ? "● Hosting from your game" : "Host from my game") : running ? $"● Server live · port {settings.Port}" : "○ Server offline";
            nav.StatusColor = running || gameWatch.Enabled ? Theme.Amber : Theme.Muted;
            txtJoinInfo.Text = JoinInstructions(publicIp);
            lblConnect.Text = new JoinTarget { Host = ShareHost(), Port = HostPort }.SteamUrl;
            if (netPanel != null) netPanel.Visible = settings.Internet;
            lblCampaign.Text = CampaignTitle(SelectedMap);
            UpdateRoster();
        }

        string publicIp;

        /// <summary>The address friends should use for the current "who can join" mode.</summary>
        string ShareHost() =>
            settings.NetworkMode == "local" ? Launcher.LocalServerAddress()
            : settings.NetworkMode == "lan" ? Launcher.LanAddress()
            : publicIp ?? Launcher.LanAddress();

        string NetworkNote()
        {
            int port = settings.Mode == "listen" ? 27015 : settings.Port;
            switch (settings.NetworkMode)
            {
                case "lan": return $"Same network only · not listed online · router untouched · connect {Launcher.LanAddress()}:{port}";
                case "local": return settings.Mode == "listen"
                    ? "Just you (and your LAN) · for testing maps, mods and bot fill"
                    : "Just you · off the internet · for testing maps, mods and bot fill";
                default: return $"Friends anywhere · port {port} opens on your router while you host";
            }
        }

        string JoinInstructions(string ip)
        {
            var nl = Environment.NewLine;
            var addr = (ip ?? "<your public IP>") + ":" + settings.Port;
            if (settings.NetworkMode == "local")
                return "Just me" + nl +
                       (settings.Mode == "listen" ? "1. Click 'Launch L4D2 to host', then start a game with Local Server." : "1. Click 'Launch L4D2 & join'. The server starts and you connect automatically.") + nl +
                       "2. Turn on Bot fill to see a full team of 8 survivors." + nl + nl +
                       "Use this to try new maps and mods before inviting friends. Switch to Internet or LAN only when they're ready to join." + nl + nl +
                       "The server stays off the internet. Someone on your own network could still join if they know your address; set a password to stop that.";
            if (settings.NetworkMode == "lan")
                return "LAN only" + nl +
                       (settings.Mode == "listen" ? "1. Click 'Launch L4D2 to host'." : "1. Click 'Launch L4D2 & join'.") + nl +
                       "2. Friends on the same network open the console (~) and type:" + nl + nl +
                       $"      connect {Launcher.LanAddress()}:{(settings.Mode == "listen" ? 27015 : settings.Port)}" + nl + nl +
                       "   Or they open L4D2 8-Player Co-op, switch to JOIN and click 'Find games on my network'." + nl + nl +
                       "The server stays off the internet: nothing is forwarded on your router.";
            if (settings.Mode == "listen")
                return "Hosting from your game" + nl +
                       "1. Click 'Launch L4D2 to host'. The tool switches the mods on and starts the game with -insecure." + nl +
                       "2. Create a lobby (with the 8 Slots Lobby Mod you get 8 slots), choose 'Local Server', invite friends and start." + nl +
                       "3. Players 5-8 get their own survivor automatically." + nl + nl +
                       "When you quit the game, the tool switches the mods off again. Don't launch from Steam directly while they are on: -insecure keeps you off VAC-secured servers." + nl + nl +
                       "Your friends only need the same campaign addons; they install nothing else.";
            if (settings.JoinMethod == "lobby")
                return "Steam lobby" + nl +
                       "1. Click 'Launch L4D2 & join'. The game starts with mm_dedicated_force_servers pointed at your server." + nl +
                       "2. Create a lobby (8 slots with the 8 Slots Lobby Mod), set Server Type to 'Best Available Dedicated', invite friends and start." + nl +
                       "3. Everyone is sent to your server. Once 4 players are in, l4d_unreservelobby opens the remaining slots." + nl + nl +
                       $"Friends who aren't in the lobby can still join with:  connect {addr}" + nl + nl +
                       "Internet play: Can friends reach you? (under the settings) opens the router port, and Copy invite makes the link for friends.";
            return "Direct connect" + nl +
                   "1. Click 'Launch L4D2 & join'. The server starts and you connect automatically." + nl +
                   "2. Friends open the console (~) and type:" + nl + nl +
                   $"      connect {addr}" + (string.IsNullOrEmpty(settings.Password) ? "" : $";password {settings.Password}") + nl + nl +
                   $"   Friends on the same network:  connect {Launcher.LanAddress()}:{settings.Port}" + nl + nl +
                   "Internet play: Can friends reach you? (under the settings) opens the router port, and Copy invite makes the link for friends." + nl +
                   "Friends need no mods, only the same custom campaigns if you play one." + nl +
                   "Console not opening? Steam > Library > L4D2 > Properties > Launch Options:  -console";
        }

        async Task FindPublicIp()
        {
            try
            {
                Info("Looking up your public IP address (api.ipify.org)...");
                publicIp = await Launcher.PublicAddress();
                Info("Public IP: " + (publicIp ?? "unknown"));
                UpdatePlayState();
            }
            catch (Exception ex) { Error("Could not look up your public IP: " + ex.Message); }
        }

        /// <summary>The 8-player mods are installed where this hosting mode needs them.</summary>
        bool ModsInstalled()
        {
            try
            {
                var target = settings.TargetGameDir;
                var ms = manifest?.Get("multislots");
                return target != null && Directory.Exists(target) && ms != null && new Installer(target, this).Status(ms) != ComponentStatus.NotInstalled;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return false; }
        }

        bool EnsureInstalled()
        {
            if (ModsInstalled()) return true;
            if (MessageBox.Show(this, "The 8-player mods are not installed for this hosting mode yet. Go to Setup and install them now?", Title, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                tabs.SelectedIndex = TabSetup;
            return false;
        }

        /// <summary>
        /// Before a launch, one look at everything (LaunchReview): the skins and add-ons in your game when skins is set,
        /// and the compatibility check's problems when problems is set and that check is on. False stops the launch.
        /// </summary>
        async Task<bool> ReviewBeforeLaunch(bool skins, bool problems)
        {
            if (Preview) return true;
            var found = new List<string>();
            if (problems && settings.ScanBeforeLaunch)
            {
                await RunScan(auto: false, quiet: true);
                found = findings.Where(f => f.Severity == Severity.Problem)
                    .Select(f => f.Name + ": " + (f.Details.FirstOrDefault(d => d.StartsWith("[Problem]"))?.Substring(10) ?? f.Summary)).ToList();
            }
            var (outcome, target) = LaunchReview.Check(this, skins ? settings.ClientGameDir : null, manifest, found, modsButton: true);
            if (outcome == LaunchReview.Outcome.ChooseSkins && target != null) await ShowSkinsFor(target);
            if (outcome == LaunchReview.Outcome.OpenMods) tabs.SelectedIndex = TabMods;
            return outcome == LaunchReview.Outcome.Launch;
        }

        /// <summary>A launch or server start is under way (from the click to the server or game being up): a second click waits.</summary>
        bool starting;

        /// <param name="launching">Launch L4D2 & join is starting it: the review covers your skins too.</param>
        async Task StartServer(bool launching = false)
        {
            if (launching) { await StartServerCore(true); return; }   // Launch L4D2 & join already holds the guard
            if (starting) return;
            starting = true;
            UpdatePlayState();
            try { await StartServerCore(false); }
            finally { starting = false; UpdatePlayState(); }
        }

        async Task StartServerCore(bool launching, bool reviewed = false)
        {
            ReadPlaySettings();
            if (!EnsureInstalled()) return;
            ReapplySkins();   // before the add-on sync, which goes by what's on
            bool ok = await RunBusy("Preparing server", async ct =>
            {
                // Steam updated the game since the server: friends with the new game would be refused, so it's brought level first
                bool behind = ServerBehind();
                if (behind) Info("Steam updated Left 4 Dead 2 since the server was last updated: updating the server to match first (only what changed is downloaded).");
                if (settings.UpdateServerOnStart || behind) await SteamCmd.UpdateServer(settings.ServerRoot, settings.ServerInstallDir, this, ct);
                ServerConfig.Apply(settings, settings.TargetGameDir, customCampaigns);
                var inst = new Installer(settings.TargetGameDir, this);
                inst.ApplySourceModGuard(manifest);
                // the plugins this app builds itself: a newer app may bring fixed versions
                foreach (var c in inst.OutdatedBuiltIns(manifest)) await inst.Install(c, ct);
                // plugins newer than the server's setup: Skip intros (when it's on) and the mod list for joining friends
                foreach (var id in settings.SkipIntros ? new[] { "skipintro", "modlist" } : new[] { "modlist" })
                {
                    var c = manifest.Get(id);
                    if (c != null && inst.Status(c) == ComponentStatus.NotInstalled) await inst.Install(c, ct);
                }
                if (settings.SyncAddons && GameLocator.IsGameDir(settings.GamePath))
                    await Task.Run(() => AddonSync.Sync(settings.ClientGameDir, settings.TargetGameDir, InstallState.Load(settings.TargetGameDir), this), ct);
                // the Workshop add-ons this game uses, for friends' downloads (published by the mod list plugin)
                var mods = await Task.Run(() => ServerMods.Collect(settings.ClientGameDir, manifest), ct);
                ServerConfig.WriteModList(settings.TargetGameDir, mods);
                Info($"Mod list for joining friends: {mods.Count(m => m.Required)} required, {mods.Count(m => !m.Required)} cosmetic.");
            });
            if (!ok || !reviewed && !await ReviewBeforeLaunch(skins: launching, problems: true)) return;
            if (!ClearTheWay()) return;

            try
            {
                serverProcess = Launcher.StartServer(settings);
                serverProcess.EnableRaisingEvents = true;
                serverProcess.Exited += (s, e) => { if (!IsDisposed) BeginInvoke((Action)(async () => { Info("Server stopped."); UpdatePlayState(); await AutoForward(false); await AnnounceDiscord(stopped: true); })); };
                Info($"Server starting on port {settings.Port} ({settings.GameMode}, {settings.Map}, up to {settings.MaxPlayers} players" + (settings.FillWithBots ? ", bot fill on" : "") + "). Its console window shows the log.");
                _ = WatchServerHealth(serverProcess, DateTime.Now.AddSeconds(-2));
                await AutoForward(true);
            }
            catch (Exception ex) { Error(ex.Message); MessageBox.Show(this, ex.Message, Title, MessageBoxButtons.OK, MessageBoxIcon.Error); }
            UpdatePlayState();
        }

        List<ServerHealth.Issue> healthIssues;

        /// <summary>Once the server answers, checks SourceMod's logs for plugins that failed to load or broke.</summary>
        async Task WatchServerHealth(System.Diagnostics.Process proc, DateTime started)
        {
            healthIssues = null;
            UpdateHealthLink();
            var host = Launcher.LocalServerAddress();
            bool up = false;
            for (int i = 0; i < 60 && !proc.HasExited && !up; i++)
            {
                await Task.Delay(2000);
                try { up = await ServerQuery.Query(host, settings.Port) != null; } catch { }
            }
            if (!up || proc.HasExited) return;
            await AnnounceDiscord(stopped: false);
            await Task.Delay(5000);   // plugins finish loading after the first map is up
            var issues = await Task.Run(() => ServerHealth.Check(settings.TargetGameDir, started, manifest));
            if (IsDisposed || proc.HasExited) return;
            healthIssues = issues;
            if (issues.Count == 0) Info("Server check: every plugin loaded cleanly.");
            else
            {
                Warn($"Server check: {issues.Count} plugin problem(s) on this start.");
                foreach (var i in issues) Warn("  " + i);
                Warn("This usually follows a game update. Install / update on the Setup tab gets the fixed versions.");
            }
            UpdateHealthLink();
        }

        void UpdateHealthLink()
        {
            int n = healthIssues?.Count ?? 0;
            lnkHealth.Visible = n > 0;
            lnkHealth.Text = $"⚠ PLUGIN PROBLEMS ON THE LAST START ({n}) · DETAILS";
        }

        void ShowHealthDetails()
        {
            if (healthIssues == null || healthIssues.Count == 0) return;
            var text = string.Join(Environment.NewLine + Environment.NewLine, healthIssues.Select(i => "• " + i)) + Environment.NewLine + Environment.NewLine +
                "These usually follow a Left 4 Dead 2 update that a plugin hasn't caught up with yet. Install / update on the Setup tab " +
                "gets the fixed versions. The rest of the server keeps running.\n\nOpen SourceMod's log folder?";
            if (MessageBox.Show(this, text, "Plugin problems on the last start", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
            {
                var logs = Path.Combine(settings.TargetGameDir ?? "", "addons", "sourcemod", "logs");
                if (Directory.Exists(logs)) System.Diagnostics.Process.Start("explorer.exe", "\"" + logs + "\"");
            }
        }

        void StopServer()
        {
            Launcher.StopServer(serverProcess);
            UpdatePlayState();
        }

        async Task LaunchGame()
        {
            if (starting) return;
            starting = true;
            UpdatePlayState();
            try { await LaunchGameCore(); }
            finally { starting = false; UpdatePlayState(); }
        }

        /// <summary>
        /// Before a server starts: one from this folder still running (left open when the app closed last time) or
        /// another program on the port would leave the new one on another port, while the invite, the auto-join
        /// and the router still point at the first. Stops the old one (asked first), or says what's in the way.
        /// </summary>
        bool ClearTheWay()
        {
            var stray = Launcher.ServersRunningFrom(settings.ServerInstallDir).Where(p => serverProcess == null || p.Id != serverProcess.Id).ToList();
            if (stray.Count > 0)
            {
                var r = MessageBox.Show(this, "A server from this folder is still running (left open last time).\n\nStop it and start a new one with your current settings?",
                    Title, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (r != DialogResult.Yes) { foreach (var p in stray) p.Dispose(); return false; }
                foreach (var p in stray) { Launcher.StopServer(p); p.Dispose(); }
                Info("Stopped the server left running from last time.");
            }
            if (Launcher.PortInUse(settings.Port))
            {
                MessageBox.Show(this, $"Port {settings.Port} is in use by another program, so the server would start on a different port and friends couldn't reach it.\n\nClose that program (another server?), or pick another port under More settings on the Play tab.",
                    Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            return true;
        }

        async Task LaunchGameCore()
        {
            ReadPlaySettings();
            if (!GameLocator.IsGameDir(settings.GamePath)) { MessageBox.Show(this, "Set your Left 4 Dead 2 folder on the Setup tab first.", Title); return; }
            if (Launcher.GameRunning())
            {
                MessageBox.Show(this, "Left 4 Dead 2 is already running. Close it first so the launch options can be applied.", Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (!EnsureInstalled()) return;
            ReapplySkins();

            if (settings.Mode == "listen")
            {
                ServerConfig.Apply(settings, settings.ClientGameDir, customCampaigns);
                if (!await ReviewBeforeLaunch(skins: true, problems: true)) return;
                var inst = new Installer(settings.ClientGameDir, this);
                inst.SetLoaders(manifest, true);
                Launcher.LaunchGame("-insecure " + NoVid + Launcher.LanArg(settings));
                await AutoForward(true);
                gameSeen = false;
                gameLaunchAt = DateTime.Now;
                gameWatch.Start();
                Info("Mods switched on. L4D2 is starting with -insecure. They switch off again when you quit the game.");
                return;
            }

            // split screen: the game first (through Steam), then the server, then both players join
            var split = SplitScreen.Load();
            if (split.On && !(settings.JoinMethod == "lobby" && settings.Internet))
            {
                await LaunchSplitScreen(split);
                return;
            }

            if (serverProcess == null || serverProcess.HasExited)
            {
                await StartServer(launching: true);   // its review covers your skins too
                if (serverProcess == null || serverProcess.HasExited) return;
                Info("Waiting for the server to load the map...");
                // Joining before the map is up fails after 10 retries.
                await Launcher.WaitUntilReady(settings, serverProcess, TimeSpan.FromSeconds(90));
                if (serverProcess.HasExited) { Error("The server closed while loading. Check its console window."); return; }
            }
            else if (!await ReviewBeforeLaunch(skins: true, problems: false)) return;

            string args;
            bool joinAfter = false;
            if (settings.JoinMethod == "lobby" && settings.Internet)
            {
                var addr = settings.LobbyAddress;
                if (string.IsNullOrWhiteSpace(addr))
                {
                    if (publicIp == null) await FindPublicIp();
                    addr = (publicIp ?? Launcher.LanAddress()) + ":" + settings.Port;
                }
                args = NoVid + "+mm_dedicated_force_servers " + addr;
                Info("Starting L4D2 for a lobby game pointed at " + addr + ". Create a lobby and choose 'Best Available Dedicated'.");
            }
            else
            {
                // joining waits for your Workshop add-ons (below): connect on the command line would beat them
                args = NoVid.Trim();
                joinAfter = true;
            }
            try
            {
                var started = DateTime.UtcNow;
                // Started directly: while srcds runs, Steam thinks L4D2 is already open and ignores -applaunch.
                if (Launcher.LaunchGameDirect(settings.GamePath, args, dropInsecure: true))
                    Warn("Left -insecure out of your Steam launch options for this launch: an -insecure game can't join a VAC-secured server. " +
                         "Remove it in Steam (L4D2 > Properties > Launch options) if you don't need it.");
                if (joinAfter) await JoinOnceAddonsLoad(started);
            }
            catch (Exception ex) { Error(ex.Message); }
        }

        /// <summary>
        /// Launch L4D2 &amp; join with split screen. Steam Input (PlayStation, Switch and other controllers) only reaches a
        /// game Steam starts, and Steam won't start L4D2 while the server runs here (the server counts as the game), so
        /// the order is: the review, then the game (its own server port moved off 27015), then the server, then both
        /// players join. Your key bindings are backed up first and put back when the game closes.
        /// </summary>
        async Task LaunchSplitScreen(SplitScreen.Prefs split)
        {
            var why = SplitScreen.CantJoin(settings.Port);
            if (why != null)
            {
                MessageBox.Show(this, why + "\n\nSet the port to " + SplitScreen.Port + " on the Play tab (More settings), or turn split screen off (Play tab, Split screen).", Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (serverProcess != null && !serverProcess.HasExited)
            {
                if (MessageBox.Show(this, "Split screen needs Steam to start the game, and Steam won't while your server runs on this PC. " +
                        "Stop the server now? Then the game starts first and the server after it.", Title, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                StopServer();
                for (int i = 0; i < 20 && serverProcess != null && !serverProcess.HasExited; i++) await Task.Delay(250);
            }
            var pads = await Task.Run(() => SplitScreen.Problems(SplitScreen.Controllers(), SplitScreen.SteamInput()));
            if (pads.Count > 0 && MessageBox.Show(this, string.Join("\n\n", pads) + "\n\nStart anyway?", "Split screen", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            // the review now, before the game covers the screen
            if (!await ReviewBeforeLaunch(skins: true, problems: true)) return;

            SplitScreen.BackUpBindings(settings.ClientGameDir);
            var started = DateTime.UtcNow;
            Launcher.LaunchGame(NoVid + $"-port {SplitScreen.GameHostPort} +hostport {SplitScreen.GameHostPort}");
            Info("Split screen: starting L4D2 through Steam first (that's how Steam Input reaches it), then your server. Keep both controllers plugged in.");
            bool loaded = await Launcher.WaitForWorkshopAddons(settings.ClientGameDir, started, TimeSpan.FromMinutes(3));
            if (!Launcher.GameRunning()) { Warn("L4D2 didn't start (or was closed). Check Steam, then click Launch again."); return; }
            if (!loaded) Warn("Didn't see your Workshop add-ons finish loading; carrying on.");

            await StartServerCore(true, reviewed: true);
            if (serverProcess == null || serverProcess.HasExited) return;
            Info("Waiting for the server to load the map...");
            await Launcher.WaitUntilReady(settings, serverProcess, TimeSpan.FromSeconds(90));
            if (serverProcess.HasExited) { Error("The server closed while loading. Check its console window."); return; }
            try
            {
                SplitScreen.WriteConfig(settings.ClientGameDir, split, Launcher.LocalServerAddress(), settings.Password, settings.HostCharacter);
                Launcher.SendToGame(settings.GamePath, "+exec " + SplitScreen.ConfigName);
            }
            catch (Exception ex) { Error("Couldn't join with split screen: " + ex.Message); return; }
            var dir = settings.ClientGameDir;
            _ = SplitScreen.RestoreWhenClosed(dir, m => { try { BeginInvoke((Action)(() => Info(m))); } catch (InvalidOperationException) { } });
            Info("Joining your server with split screen: the first controller plays the " + (split.Split == 2 ? "left" : "top") + " half, the second the other.");
        }

        /// <summary>Skip intros: the game starts without its startup videos.</summary>
        string NoVid => settings.SkipIntros ? "-novid " : "";

        /// <summary>
        /// The game just started: once it has loaded your Workshop add-ons (skins, campaigns), it's told to connect to your
        /// server. Joining straight away would leave the Workshop add-ons out for the whole session.
        /// </summary>
        async Task JoinOnceAddonsLoad(DateTime started)
        {
            Info("Starting L4D2. It joins your server once your Workshop add-ons have loaded (skins and campaigns need them)...");
            bool loaded = await Launcher.WaitForWorkshopAddons(settings.ClientGameDir, started, TimeSpan.FromMinutes(2));
            if (!Launcher.GameRunning()) { Warn("L4D2 closed before it could join."); return; }
            if (!loaded) Warn("Didn't see your Workshop add-ons finish loading within 2 minutes; joining anyway. If skins are missing, reconnect from the main menu.");
            Launcher.SendToGame(settings.GamePath, $"+connect {Launcher.LocalServerAddress()}:{settings.Port}" + (string.IsNullOrEmpty(settings.Password) ? "" : $" +password \"{settings.Password}\""));
            Info("Joining your server.");
        }

        void WatchListenGame()
        {
            bool running = Launcher.GameRunning();
            if (running) { gameSeen = true; return; }
            if (!gameSeen && DateTime.Now - gameLaunchAt < TimeSpan.FromMinutes(3)) return; // still starting
            gameWatch.Stop();
            new Installer(settings.ClientGameDir, this).SetLoaders(manifest, false);
            _ = AutoForward(false);
            Info(gameSeen ? "L4D2 closed: listen-server mods switched off." : "L4D2 didn't start within 3 minutes: listen-server mods switched off.");
        }

        // ================================================================== busy / logging

        async Task<bool> RunBusy(string label, Func<CancellationToken, Task> work)
        {
            if (busy) return false;
            busy = true;
            busyWhat = label;
            cts = new CancellationTokenSource();
            SetBusyUi(true, label);
            try
            {
                await work(cts.Token);
                return true;
            }
            catch (OperationCanceledException) { Warn("Cancelled."); return false; }
            catch (UnauthorizedAccessException ex)
            {
                Error(ex.Message);
                MessageBox.Show(this, "Windows denied access to a file:\n" + ex.Message + "\n\nClose the game and server, or run this tool as administrator if the game is in a protected folder.", Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
            catch (Exception ex)
            {
                Error(ex.Message);
                MessageBox.Show(this, ex.Message, Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
            finally
            {
                busy = false;
                SetBusyUi(false, "Ready.");
                cts.Dispose();
                cts = null;
            }
        }

        void SetBusyUi(bool on, string label)
        {
            foreach (var b in new[] { btnInstall, btnCheckUpdates, btnUninstall, btnUninstallAll, btnScan, btnFix, btnJoin }) b.Enabled = !on;
            // the progress bar and Cancel are there only while something runs
            btnCancel.Enabled = on;
            btnCancel.Visible = on;
            progress.Visible = on;
            lblStatus.Text = on ? label + "..." : lastLine ?? label;
            lblStatus.ForeColor = on ? Theme.Bone : lastColor;
            progress.Marquee = on;
            progress.Value = 0;
            UpdatePlayState();
        }

        void Append(string prefix, string message)
        {
            if (IsDisposed) return;
            if (InvokeRequired) { BeginInvoke((Action)(() => Append(prefix, message))); return; }
            txtLog.AppendText($"{DateTime.Now:HH:mm:ss} {prefix}{message}{Environment.NewLine}");
            // the status bar shows the latest line; an error opens the log so it isn't missed
            lastLine = prefix + message;
            lastColor = prefix == "" ? Theme.Muted : Theme.Amber;
            if (!busy) { lblStatus.Text = lastLine; lblStatus.ForeColor = lastColor; }
            if (prefix == "✖ ") ShowLog(true);
        }

        string lastLine;
        Color lastColor = Theme.Muted;

        public void Info(string message) => Append("", message);
        public void Warn(string message) => Append("⚠ ", message);
        public void Error(string message) => Append("✖ ", message);

        DateTime lastProgress;
        public void Progress(string label, double fraction)
        {
            if (DateTime.Now - lastProgress < TimeSpan.FromMilliseconds(100) && fraction < 1) return;
            lastProgress = DateTime.Now;
            if (InvokeRequired) { BeginInvoke((Action)(() => Progress(label, fraction))); return; }
            progress.Marquee = false;
            progress.Value = (int)Math.Max(0, Math.Min(100, fraction * 100));
            lblStatus.Text = $"{label} {fraction:P0}";
        }

        void IAppSide.RaiseShown() => OnShown(EventArgs.Empty);

        /// <summary>Closing: the running-server question, listen mods off, the tray icon. The app window calls it too.</summary>
        internal void OnClosing(object sender, FormClosingEventArgs e)
        {
            // closing now would stop it mid-copy: files half written, and the backups of your own files not recorded
            if (busy)
            {
                var keep = MessageBox.Show(this, $"{busyWhat} is still running. Closing now can leave files half copied.\n\nKeep the app open until it finishes?",
                    Title, MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (keep == DialogResult.Yes) { e.Cancel = true; return; }
                cts?.Cancel();
            }
            if (serverProcess != null && !serverProcess.HasExited)
            {
                var r = MessageBox.Show(this, "The server is still running. Stop it before closing?", Title, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (r == DialogResult.Cancel) { e.Cancel = true; return; }
                if (r == DialogResult.Yes) Launcher.StopServer(serverProcess);
            }
            if (gameWatch.Enabled && Launcher.GameRunning())
                MessageBox.Show(this, "L4D2 is still running with the listen-server mods switched on. They will be switched off the next time you open this tool.", Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
            else if (gameWatch.Enabled)
                new Installer(settings.ClientGameDir, this).SetLoaders(manifest, false);
            tray.Visible = false;
            tray.Dispose();
            foreach (var w in watchers) w.Dispose();
        }
    }
}
