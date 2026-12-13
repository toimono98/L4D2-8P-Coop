using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using L4D2EightPlayer.Core;
using L4D2EightPlayer.UI.Themes;
using static L4D2EightPlayer.UI.Themes.Ui;

namespace L4D2EightPlayer.UI
{
    /// <summary>
    /// The Settings tab, on both sides: UPDATES (the version, Check for updates, What's new, automatic or by hand),
    /// then the side's own sections (the Join side: your game; the Host side: the app), then HELP AND FILES (the
    /// tour, the settings folder, the error log, uninstalling). Shown is refreshed each time the tab is opened.
    /// </summary>
    public sealed class SettingsPage : Panel
    {
        public const int Width760 = 760;
        readonly TableLayoutPanel g;
        readonly Label lblAppVersion, lblUpdateResult;
        readonly ChoiceCard cardAuto, cardManual;
        readonly GameButton btnCheck;
        /// <summary>True while the page is filling its boxes from the settings (their change events aren't the user's).</summary>
        public bool Loading { get; private set; }
        /// <summary>Each refresh, after the updates section: the side's own boxes.</summary>
        public event EventHandler Refreshing;

        /// <param name="tourText">What the tour covers, for its line in Help and files.</param>
        /// <param name="showTour">Starts the tour (from its button).</param>
        /// <param name="addSections">Adds the side's own sections, between Updates and Help and files.</param>
        public SettingsPage(string tourText, Action showTour, Action<SettingsPage> addSections)
        {
            Dock = DockStyle.Fill;
            AutoScroll = true;
            BackColor = Theme.Ground;
            Theme.DarkScrollbars(this);
            g = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 1, AutoSize = true, Padding = P(26, 20, 26, 20), Margin = P(0) };
            g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            var head = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = P(0, 0, 0, 4) };
            head.Controls.Add(new PageTitle("Settings") { Margin = P(0) });
            g.Controls.Add(head);

            // ---- updates
            Section("Updates");
            lblAppVersion = Add(Line("", Theme.BodySemi(10.5f), Theme.Bone, P(0, 0, 0, 6)));
            btnCheck = Button("Check for updates", ButtonKind.Outline, async () =>
            {
                btnCheck.Enabled = false;
                lblUpdateResult.Text = "Asking GitHub…";
                lblUpdateResult.ForeColor = Theme.Muted;
                lblUpdateResult.Visible = true;
                try { lblUpdateResult.Text = await UpdateUi.CheckNow(); lblUpdateResult.ForeColor = Theme.Bone; }
                catch (Exception ex) { lblUpdateResult.Text = "Couldn't check: " + ex.Message; }
                finally { if (!IsDisposed) { btnCheck.Enabled = true; RefreshAll(keepResult: true); } }
            });
            Add(Row(btnCheck, Button("What's new", ButtonKind.Ghost, () => Process.Start(UpdateCheck.ReleasePage))));
            lblUpdateResult = Add(Line("", Theme.Body(10f), Theme.Bone, P(0, 0, 0, 8)));
            var updates = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = P(0, 0, 0, 4) };
            cardAuto = new ChoiceCard("Install updates automatically", "New versions download in the background and install when you close the app") { Width = S(Width760), Margin = P(0, 0, 0, 6) };
            cardManual = new ChoiceCard("Let me install updates myself", "The notice at the top says when a new version is out; you choose when to install it") { Width = S(Width760), Margin = P(0) };
            cardAuto.CheckedChanged += (s, e) => { if (cardAuto.Checked && !Loading) Updater.SetAuto(true); };
            cardManual.CheckedChanged += (s, e) => { if (cardManual.Checked && !Loading) Updater.SetAuto(false); };
            updates.Controls.Add(cardAuto);
            updates.Controls.Add(cardManual);
            Add(updates);

            addSections?.Invoke(this);

            // ---- help and files
            Section("Help and files");
            Add(Line(tourText, Theme.Body(10f), Theme.Muted, P(0, 0, 0, 6)));
            Add(Line("Your settings, skin picks and logs are kept in " + Paths.AppData + ". Removing the app keeps them.", Theme.Body(10f), Theme.Muted, P(0, 0, 0, 6)));
            Add(Row(
                Button("Show the tour", ButtonKind.Outline, showTour),
                Button("Open the settings folder", ButtonKind.Ghost, () => Process.Start("explorer.exe", "\"" + Paths.AppData + "\"")),
                Button("Open the error log", ButtonKind.Ghost, () =>
                {
                    var log = Path.Combine(Paths.AppData, "errors.log");
                    if (File.Exists(log)) Process.Start("notepad.exe", "\"" + log + "\"");
                    else MessageBox.Show(FindForm(), "No errors have been logged.", "Settings", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }),
                Button("Uninstall…", ButtonKind.Ghost, () => Process.Start("ms-settings:appsfeatures"))));

            Controls.Add(g);
            // a narrow window: the text and the two update choices follow its width instead of running past it
            g.SizeChanged += (s, e) =>
            {
                int w = Math.Max(S(300), Math.Min(S(Width760), g.ClientSize.Width - g.Padding.Horizontal));
                foreach (var l in g.Controls.OfType<Label>()) if (l.MaximumSize.Width != w) l.MaximumSize = new Size(w, 0);
                foreach (var c in new[] { cardAuto, cardManual }) if (c.Width != w) c.Width = w;
                foreach (var c in g.Controls.OfType<GameCheck>()) if (c.MaximumSize.Width != w) c.MaximumSize = new Size(w, 0);
            };
            RefreshAll();
        }

        // ------------------------------------------------------------------ pieces the sides use

        public T Add<T>(T c) where T : Control { g.Controls.Add(c); return c; }
        public void Section(string title) => Add(Line(title, Theme.BodySemi(12f), Theme.Bone, P(0, 24, 0, 8)));
        public static Label Line(string text, Font font, Color color, Padding margin) =>
            new Label { Text = text, AutoSize = true, MaximumSize = Sz(Width760, 0), Font = font, ForeColor = color, Margin = margin, UseMnemonic = false };
        public Label Note(string text) => Add(Line(text, Theme.Body(10f), Theme.Muted, P(0, 0, 0, 6)));
        public static Control Row(params Control[] cs) { var r = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = P(0, 0, 0, 6) }; r.Controls.AddRange(cs); return r; }
        public static GameButton Button(string text, ButtonKind kind, Action click) { var b = new GameButton(text, kind, 10f) { Margin = P(0, 0, 10, 6) }; b.Click += (s, e) => click(); return b; }
        public GameCheck Check(string text, Action<bool> changed)
        {
            var c = new GameCheck { Text = text, AutoSize = true, MaximumSize = Sz(Width760, 0), Font = Theme.Body(10f), Margin = P(0, 6, 0, 10) };
            c.CheckedChanged += (s, e) => { if (!Loading) changed(c.Checked); };
            return Add(c);
        }

        /// <summary>
        /// SPLIT SCREEN: two players on this PC with a controller each (SplitScreen): the switch, how the screen splits,
        /// player 2's name, and which controllers are plugged in, with anything that would stop them reaching the game.
        /// </summary>
        static readonly string[] SurvivorLabels = { "Any", "Nick", "Rochelle", "Coach", "Ellis", "Bill", "Zoey", "Louis", "Francis" };
        static Pills SurvivorPills(string name) =>
            new Pills(new[] { "" }.Concat(SplitScreen.Survivors).ToArray(), SurvivorLabels, 720) { Margin = P(0, 0, 0, 8), AccessibleName = name };
        static int SurvivorIndex(string s) => Array.IndexOf(SplitScreen.Survivors, SplitScreen.Survivor(s)) + 1;

        /// <summary>
        /// YOUR SURVIVOR (the Join side): who you play when you join. Your game carries the pick (l4d2_8p_survivor) and
        /// the server gives it to you if it's free. The host's own pick is on their Play tab.
        /// </summary>
        public void AddMySurvivor()
        {
            Section("Your survivor");
            Note("Who you play when you join. The server gives you this survivor if it's free (the host's own pick is kept for them), otherwise a free one. In game, typing !char opens a menu to change.");
            var pick = SurvivorPills("Your survivor");
            pick.SelectedIndexChanged += (s, e) => { if (Loading || pick.SelectedIndex < 0) return; var q = SplitScreen.Load(); q.MySurvivor = (string)pick.SelectedItem; SplitScreen.Save(q); };
            Add(pick);
            Refreshing += (s, e) => pick.SelectedIndex = SurvivorIndex(SplitScreen.Load().MySurvivor);
        }

        public void AddSplitScreen(bool host)
        {
            Section("Split screen");
            Note("Two players on this PC, one controller each: the first controller plays the top half of the screen (or the left), the second the other half. " +
                 "Any mix of controllers works. Xbox controllers work as they are; PlayStation, Switch and other controllers go through Steam Input, which has to be on for Left 4 Dead 2.");
            var on = Check(host ? "Launch L4D2 & join with split screen (two players on this PC)" : "Join with split screen (two players on this PC)",
                v => { var q = SplitScreen.Load(); q.On = v; SplitScreen.Save(q); });
            var screen = new Pills(new[] { "0", "1", "2" }, new[] { "Automatic", "Top and bottom", "Side by side" }, 420) { Margin = P(0), AccessibleName = "How the screen splits" };
            screen.SelectedIndexChanged += (s, e) => { if (Loading || screen.SelectedIndex < 0) return; var q = SplitScreen.Load(); q.Split = screen.SelectedIndex; SplitScreen.Save(q); };
            Add(Row(Line("Screen", Theme.Body(10f), Theme.Muted, P(0, 9, 14, 0)), screen));
            var name = new TextBox { Width = S(260), Font = Theme.Body(10.5f), BackColor = Theme.Console, ForeColor = Theme.Bone, BorderStyle = BorderStyle.FixedSingle, MaxLength = 32, Margin = P(0, 4, 0, 0), AccessibleName = "Player 2's name" };
            void SaveName()
            {
                var q = SplitScreen.Load();
                var n = name.Text.Trim();
                if (n.Length == 0) n = name.Text = "Player 2";
                if (q.Player2Name != n) { q.Player2Name = n; SplitScreen.Save(q); }
            }
            name.Leave += (s, e) => SaveName();
            name.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; SaveName(); } };
            Add(Row(Line("PLAYER 2'S NAME", Theme.BodyBold(8.5f), Theme.Muted, P(0, 9, 14, 0)), name));
            Add(Line("PLAYER 2'S SURVIVOR", Theme.BodyBold(8.5f), Theme.Muted, P(0, 6, 0, 4)));
            var p2 = SurvivorPills("Player 2's survivor");
            p2.SelectedIndexChanged += (s, e) => { if (Loading || p2.SelectedIndex < 0) return; var q = SplitScreen.Load(); q.Player2Survivor = (string)p2.SelectedItem; SplitScreen.Save(q); };
            Add(p2);
            var pads = Add(Line("", Theme.Body(10f), Theme.Bone, P(0, 4, 0, 4)));
            var problems = Add(Line("", Theme.Body(10f), Theme.Amber, P(0, 0, 0, 6)));
            problems.Visible = false;
            bool checking = false;
            async Task CheckPads()
            {
                if (checking) return;
                checking = true;
                pads.Text = "Looking for controllers…";
                try
                {
                    var (list, si) = await Task.Run(() => (SplitScreen.Controllers(), SplitScreen.SteamInput()));
                    if (IsDisposed) return;
                    pads.Text = list.Count == 0 ? "No controllers are plugged in."
                        : "Plugged in: " + string.Join(", ", list.Select(x => x + (x.NeedsSteamInput ? " through Steam Input" : ""))) + ".";
                    var found = SplitScreen.Problems(list, si);
                    problems.Text = string.Join(Environment.NewLine, found);
                    problems.Visible = found.Count > 0;
                }
                finally { checking = false; }
            }
            Add(Row(Button("Check controllers again", ButtonKind.Ghost, () => _ = CheckPads())));
            Note((host
                    ? "Launch L4D2 & join then starts the game through Steam first (that's how Steam Input reaches it), then your server, then both players join. Your server has to use port " + SplitScreen.Port + "."
                    : "Join game then sends both players to the server. Only servers on port " + SplitScreen.Port + " can be joined this way (the game's split-screen join can't be given another port).") +
                 " Plug both controllers in before the game starts. While you play, the game's controller settings replace your keyboard bindings; the app puts them back when the game closes.");
            Refreshing += (s, e) =>
            {
                var q = SplitScreen.Load();
                on.Checked = q.On;
                screen.SelectedIndex = Math.Max(0, Math.Min(2, q.Split));
                if (!name.Focused) name.Text = string.IsNullOrWhiteSpace(q.Player2Name) ? "Player 2" : q.Player2Name;
                p2.SelectedIndex = SurvivorIndex(q.Player2Survivor);
                _ = CheckPads();
            };
        }

        /// <summary>
        /// TAB ORDER: the tabs along the top in their order, each with Up and Down, and Reset to default. A move
        /// shows in the row at once and is remembered (tabs.json); the first tab is the one the app opens on.
        /// </summary>
        public void AddTabOrder(NavBar nav, TabOrder.Side side)
        {
            Section("Tab order");
            Note("Move the tabs along the top into the order you like. The change shows straight away, and the app opens on the first one" +
                 (side == TabOrder.Side.Host ? " (or on Setup, until the 8-player mods are installed)." : "."));
            int n = nav.Order.Length;
            var list = Add(new TableLayoutPanel { AutoSize = true, ColumnCount = 4, RowCount = n, Margin = P(0, 0, 0, 4) });
            var names = new Label[n];
            var ups = new GameButton[n];
            var downs = new GameButton[n];
            GameButton reset = null;
            void Fill()
            {
                var order = nav.Order;
                for (int pos = 0; pos < n; pos++)
                {
                    names[pos].Text = TabOrder.Title(side, order[pos]);
                    ups[pos].Enabled = pos > 0;
                    downs[pos].Enabled = pos < n - 1;
                    ups[pos].AccessibleName = $"Move {names[pos].Text} up";
                    downs[pos].AccessibleName = $"Move {names[pos].Text} down";
                }
                reset.Enabled = !TabOrder.IsDefault(side, order);
            }
            void Apply(int[] order) { Draw.Batch(this, () => { nav.Order = order; TabOrder.Save(side, order); Fill(); }); }
            void Move(int pos, int by)
            {
                var o = nav.Order;
                (o[pos], o[pos + by]) = (o[pos + by], o[pos]);
                Apply(o);
                // the focus goes with the tab, so pressing again keeps moving it
                var follow = by < 0 ? ups[pos + by] : downs[pos + by];
                (follow.Enabled ? follow : by < 0 ? downs[pos + by] : ups[pos + by]).Focus();
            }
            for (int pos = 0; pos < n; pos++)
            {
                int at = pos;
                var num = Line($"{pos + 1}.", Theme.BodySemi(10.5f), Theme.Muted, P(0, 0, 10, 6));
                list.Controls.Add(num, 0, pos);
                list.Controls.Add(names[pos] = Line("", Theme.BodySemi(11f), Theme.Bone, P(0, 0, 28, 6)), 1, pos);
                num.Anchor = names[pos].Anchor = AnchorStyles.Left;   // centred on the buttons' height
                // small arrow buttons: up and down, named for the tab they move
                list.Controls.Add(ups[pos] = Button("↑", ButtonKind.Ghost, () => Move(at, -1)), 2, pos);
                list.Controls.Add(downs[pos] = Button("↓", ButtonKind.Ghost, () => Move(at, +1)), 3, pos);
                foreach (var b in new[] { ups[pos], downs[pos] }) { b.AutoSizeLocked = true; b.Size = Sz(40, 36); b.Margin = P(0, 0, 6, 6); }
            }
            reset = Button("Reset to default", ButtonKind.Outline, () => Apply(TabOrder.Indexes(side, null)));
            Add(Row(reset));
            Fill();
        }

        /// <summary>Fills every box from the current settings (opening the tab, and after a check).</summary>
        public void RefreshAll(bool keepResult = false)
        {
            Loading = true;
            try
            {
                var last = UpdateCheck.Last;
                bool installedHere = Updater.RunningInstalled(Application.ExecutablePath);
                lblAppVersion.Text = $"L4D2 8-Player Co-op {AppInfo.Version}" + (last.Latest == null ? "" : $" · latest on GitHub: {last.Latest}, checked {Ago(last.CheckedUtc)}")
                    + (installedHere ? "" : Environment.NewLine + "This copy isn't the installed app (it runs from " + Path.GetDirectoryName(Application.ExecutablePath) + "), so updates open the release page instead of installing.");
                if (!keepResult) lblUpdateResult.Text = "";
                lblUpdateResult.Visible = lblUpdateResult.Text.Length > 0;
                // never chosen (installed before 2.5.8): by hand, as it was
                if (Updater.Auto) cardAuto.Checked = true; else cardManual.Checked = true;
                Refreshing?.Invoke(this, EventArgs.Empty);
            }
            finally { Loading = false; }
        }

        static string Ago(DateTime utc)
        {
            var d = DateTime.UtcNow - utc;
            return d.TotalMinutes < 2 ? "just now" : d.TotalHours < 1 ? $"{(int)d.TotalMinutes} minutes ago" : d.TotalDays < 1 ? $"{(int)d.TotalHours} hour{((int)d.TotalHours == 1 ? "" : "s")} ago" : $"{(int)d.TotalDays} day{((int)d.TotalDays == 1 ? "" : "s")} ago";
        }
    }
}
