using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using L4D2EightPlayer.Core;
using L4D2EightPlayer.UI.Themes;
using static L4D2EightPlayer.UI.Themes.Ui;

namespace L4D2EightPlayer.UI
{
    /// <summary>
    /// The Play tab's Split screen fold (above More settings): two players on this PC with a controller each. The
    /// switch, how the screen splits, player 2's name and survivor, and the controllers plugged in. Saved in
    /// splitscreen.json (SplitScreen), which the Join side shares.
    /// </summary>
    public partial class MainForm
    {
        GameButton btnSplit;
        TableLayoutPanel splitFold;
        ToggleSwitch chkSplit;
        Pills splitScreenMode;
        TextBox txtPlayer2;
        ComboBox cmbPlayer2Survivor;
        Label lblPads, lblPadProblems;
        bool splitLoading, padsChecking;

        static readonly string[] SurvivorChoices = { "Any free one", "Nick", "Rochelle", "Coach", "Ellis", "Bill", "Zoey", "Louis", "Francis" };

        /// <summary>The fold's button and its contents, for the right column of the Play tab.</summary>
        (Control toggle, Control fold) BuildSplitScreenFold()
        {
            var fold = Stack(P(0), autoSize: true);
            fold.Visible = false;
            var toggle = Btn("Split screen ▸", ButtonKind.Ghost, null, 10f);
            toggle.Dock = DockStyle.Top;
            toggle.AutoSizeLocked = true;
            toggle.Margin = P(0, 0, 0, 10);
            toggle.Click += (s, e) =>
            {
                fold.Visible = !fold.Visible;
                toggle.Text = fold.Visible ? "Split screen ▾" : "Split screen ▸";
                if (fold.Visible) { LoadSplitScreen(); _ = CheckPads(); }
            };

            fold.Controls.Add(SettingRow("Split screen", "Two players on this PC, a controller each", chkSplit = new ToggleSwitch { AccessibleName = "Split screen" }));
            new ToolTip().SetToolTip(chkSplit, "On: Launch L4D2 & join starts the game through Steam, then your server, then both players join.\n" +
                "The first controller plays the top half (or the left), the second the other half. Any mix of controllers works.");
            chkSplit.CheckedChanged += (s, e) => SaveSplit(q => q.On = chkSplit.Checked);

            var box = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = P(0, 0, 0, 12) };
            box.Controls.Add(SmallCaps("Screen"));
            splitScreenMode = new Pills(new[] { "0", "1", "2" }, new[] { "Automatic", "Top and bottom", "Side by side" }, 358) { AccessibleName = "How the screen splits" };
            splitScreenMode.SelectedIndexChanged += (s, e) => { if (splitScreenMode.SelectedIndex >= 0) SaveSplit(q => q.Split = splitScreenMode.SelectedIndex); };
            box.Controls.Add(splitScreenMode);

            var nameCap = SmallCaps("Player 2's name");
            nameCap.Margin = P(0, 12, 0, 4);
            box.Controls.Add(nameCap);
            txtPlayer2 = new TextBox { Width = S(358), Font = Theme.Body(10f), MaxLength = 32, Margin = P(0), AccessibleName = "Player 2's name" };
            void SaveName()
            {
                var n = txtPlayer2.Text.Trim();
                if (n.Length == 0) n = txtPlayer2.Text = "Player 2";
                SaveSplit(q => q.Player2Name = n);
            }
            txtPlayer2.Leave += (s, e) => SaveName();
            txtPlayer2.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; SaveName(); } };
            box.Controls.Add(txtPlayer2);

            var survCap = SmallCaps("Player 2's survivor");
            survCap.Margin = P(0, 12, 0, 4);
            box.Controls.Add(survCap);
            cmbPlayer2Survivor = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(358), Font = Theme.Body(10f), Margin = P(0), AccessibleName = "Player 2's survivor" };
            Theme.StyleCombo(cmbPlayer2Survivor);
            cmbPlayer2Survivor.Items.AddRange(SurvivorChoices);
            cmbPlayer2Survivor.SelectedIndexChanged += (s, e) =>
            {
                if (splitLoading || cmbPlayer2Survivor.SelectedIndex < 0) return;
                var pick = cmbPlayer2Survivor.SelectedIndex == 0 ? "" : SplitScreen.Survivors[Array.IndexOf(SurvivorChoices, cmbPlayer2Survivor.SelectedItem) - 1];
                SaveSplit(q => q.Player2Survivor = pick);
                // the two players can't share one: player 1 goes back to any free one
                if (pick.Length > 0 && settings.HostCharacter == pick) { settings.HostCharacter = ""; if (!Preview) settings.Save(); }
                UpdateRoster();
            };
            box.Controls.Add(cmbPlayer2Survivor);
            new ToolTip().SetToolTip(cmbPlayer2Survivor, "Also on the survivor cards: switch them to \"Picking for player 2\" and click one.");

            lblPads = new Label { AutoSize = true, MaximumSize = Sz(358, 0), Font = Theme.Body(9.5f), ForeColor = Theme.Bone, Margin = P(0, 14, 0, 4), UseMnemonic = false };
            lblPadProblems = new Label { AutoSize = true, MaximumSize = Sz(358, 0), Font = Theme.Body(9.5f), ForeColor = Theme.Amber, Margin = P(0, 0, 0, 4), Visible = false, UseMnemonic = false };
            var check = Btn("Check controllers again", ButtonKind.Ghost, null, 9.5f);
            check.Margin = P(0, 4, 0, 8);
            check.Click += (s, e) => _ = CheckPads();
            var how = new Label
            {
                AutoSize = true, MaximumSize = Sz(358, 0), Font = Theme.Body(9f), ForeColor = Theme.Muted, Margin = P(0, 4, 0, 0), UseMnemonic = false,
                Text = "Plug both controllers in before launching. Xbox controllers work as they are; PlayStation, Switch and others go through Steam Input " +
                       "(on for Left 4 Dead 2). Launch L4D2 & join starts the game through Steam first, then your server on port " + SplitScreen.Port +
                       ", then both players join. Your keyboard bindings come back when the game closes.",
            };
            box.Controls.Add(lblPads);
            box.Controls.Add(lblPadProblems);
            box.Controls.Add(check);
            box.Controls.Add(how);
            fold.Controls.Add(box);

            btnSplit = toggle;
            splitFold = fold;
            LoadSplitScreen();
            return (toggle, fold);
        }

        /// <summary>How the screen splits, in words, for the fold's summary.</summary>
        static string SplitModeName(int split) => split == 1 ? "top and bottom" : split == 2 ? "side by side" : "split automatically";

        /// <summary>The fold's boxes from splitscreen.json (the Join side may have changed it).</summary>
        void LoadSplitScreen()
        {
            if (chkSplit == null) return;
            splitLoading = true;
            try
            {
                var q = SplitScreen.Load();
                chkSplit.Checked = q.On;
                splitScreenMode.SelectedIndex = Math.Max(0, Math.Min(2, q.Split));
                if (!txtPlayer2.Focused) txtPlayer2.Text = string.IsNullOrWhiteSpace(q.Player2Name) ? "Player 2" : q.Player2Name;
                cmbPlayer2Survivor.SelectedIndex = Array.IndexOf(SplitScreen.Survivors, SplitScreen.Survivor(q.Player2Survivor)) + 1;
            }
            finally { splitLoading = false; }
        }

        void SaveSplit(Action<SplitScreen.Prefs> change)
        {
            if (splitLoading) return;
            var q = SplitScreen.Load();
            change(q);
            SplitScreen.Save(q);
            UpdateRoster();   // the survivor cards' player 2 switch follows the switch
        }

        async Task CheckPads()
        {
            if (padsChecking || lblPads == null) return;
            padsChecking = true;
            lblPads.Text = "Looking for controllers…";
            try
            {
                var (list, si) = await Task.Run(() => (SplitScreen.Controllers(), SplitScreen.SteamInput()));
                if (IsDisposed) return;
                lblPads.Text = list.Count == 0 ? "No controllers are plugged in."
                    : "Plugged in: " + string.Join(", ", list.Select(x => x + (x.NeedsSteamInput ? " through Steam Input" : ""))) + ".";
                var found = SplitScreen.Problems(list, si);
                lblPadProblems.Text = string.Join(Environment.NewLine, found);
                lblPadProblems.Visible = found.Count > 0;
            }
            finally { padsChecking = false; }
        }
    }
}
