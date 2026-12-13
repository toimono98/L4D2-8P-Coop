using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using L4D2EightPlayer.Core;

namespace L4D2EightPlayer.UI
{
    /// <summary>
    /// --skins-test &lt;fixtures&gt; &lt;report&gt;: the skin picker's logic on the fake game folder made by
    /// tools\make_skin_fixtures.py (copied first, so the fixtures stay as built). Checks what's recognised as a
    /// skin, the changes each pick makes, that protected and campaign add-ons are never turned off, and the
    /// re-apply at launch (restoring picks, a skin that's gone, a new skin). Nothing outside the copy is written.
    /// </summary>
    static class SkinsTest
    {
        public static int Run(string fixtures, string outFile)
        {
            var log = new StringBuilder();
            bool ok = true;
            void Check(string what, bool good) { log.AppendLine((good ? "ok   " : "FAIL ") + what); ok &= good; }

            // a working copy, and the real files whose contents must not change
            var work = Path.Combine(Path.GetTempPath(), "l4d2-8p-skins-test");
            if (Directory.Exists(work)) Directory.Delete(work, true);
            Copy(Path.Combine(fixtures, "left4dead2"), Path.Combine(work, "left4dead2"));
            var game = Path.Combine(work, "left4dead2");
            SkinPrefs.FilePath = Path.Combine(work, "skins.json");
            var realGame = GameLocator.FindGame();
            var realList = realGame == null ? null : Path.Combine(realGame, "left4dead2", "addonlist.txt");
            var realSkins = Path.Combine(Paths.AppData, "skins.json");
            string before = Hash(realList), beforeSkins = Hash(realSkins);
            var manifest = Manifest.BuiltIn();

            // 1. what's a skin, and for what
            var inv = Skins.Scan(game, manifest);
            Skins.Mod M(string title) => inv.Mods.FirstOrDefault(m => m.Title == title);
            string Names(IEnumerable<Skins.Mod> mods) => string.Join(", ", mods.Select(m => m.Title).OrderBy(t => t));
            string Ids(IEnumerable<Skins.Target> ts) => string.Join(",", ts.Select(t => t.Id).OrderBy(t => t));
            Check("skins found: " + Names(inv.Mods), Names(inv.Mods) == "Campaign With AK, Commons Skin, Hunter Skin, Nick Model Skin, Nick Texture Skin, Rifle Pack, Survivors and AK Pack");
            Check("protected add-ons left out (HUD, lobby mod)", inv.Mods.All(m => !m.Path.EndsWith("l4d2_8p_hud.vpk") && !m.Path.EndsWith("2754956355.vpk")));
            Check($"script, sound, icon, HUD and campaign mods aren't skins (other add-ons on: {inv.Others})", inv.Others == 6);
            Check("Nick: model skin, texture skin, pack", Names(inv.ByTarget["nick"].Mods) == "Nick Model Skin, Nick Texture Skin, Survivors and AK Pack");
            Check("the pack covers Nick, Rochelle, Coach, Ellis and the AK-47: " + Ids(M("Survivors and AK Pack").Targets), Ids(M("Survivors and AK Pack").Targets) == "ak47,coach,ellis,nick,rochelle");
            Check("a texture-only skin is recognised (Hunter, commons)", Ids(M("Hunter Skin").Targets) == "hunter" && Ids(M("Commons Skin").Targets) == "common");
            Check("M16: only the rifle pack (the lobby mod's copy is protected)", Names(inv.ByTarget["m16"].Mods) == "Rifle Pack");
            Check("the campaign is locked, the rifle pack notes its weapon script", M("Campaign With AK").Locked && M("Rifle Pack").WeaponScripts && !M("Rifle Pack").Locked);
            Check("enabled: missing entry = on, 0 = off, doubled backslash read", M("Hunter Skin").Enabled && !M("Nick Texture Skin").Enabled && M("Survivors and AK Pack").Enabled);
            Check("Nick and the AK-47 are conflicts (two skins on)", inv.ByTarget["nick"].Conflict && inv.ByTarget["ak47"].Conflict);

            // 2. the change sets
            var cs = Skins.Plan(inv, Skins.Get("nick"), M("Nick Texture Skin"));
            Check("Nick -> texture skin: turns it on, turns the model skin and the pack off", Names(cs.TurnOn) == "Nick Texture Skin" && Names(cs.TurnOff) == "Nick Model Skin, Survivors and AK Pack");
            Check("... and Rochelle, Coach, Ellis go back to default (the AK-47 keeps other skins): " + Ids(cs.BackToDefault), Ids(cs.BackToDefault) == "coach,ellis,rochelle" && cs.Wider);
            var ak = Skins.Plan(inv, Skins.Get("ak47"), null);
            Check("AK-47 -> default: the packs go off, the campaign stays on", Names(ak.TurnOff) == "Rifle Pack, Survivors and AK Pack" && Names(ak.StaysOn) == "Campaign With AK");
            Check("... M16, Rochelle, Coach, Ellis back to default, Nick keeps its model skin: " + Ids(ak.BackToDefault), Ids(ak.BackToDefault) == "coach,ellis,m16,rochelle");
            var pack = Skins.Plan(inv, Skins.Get("rochelle"), M("Survivors and AK Pack"));
            Check("Rochelle -> the pack (already on): sets all its targets, turns the Nick model skin and the rifle pack off", pack.TurnOn.Count == 0 && Names(pack.TurnOff) == "Nick Model Skin, Rifle Pack" && pack.Sets.Count == 5 && Ids(pack.BackToDefault) == "m16");
            var hunter = Skins.Plan(inv, Skins.Get("hunter"), M("Hunter Skin"));
            Check("Hunter -> its skin (already the only one): nothing to do, nothing wider", hunter.Nothing && !hunter.Wider);

            // Disable survivors / weapons / items / infected
            var svp = Skins.PlanSection(inv, Skins.InSection(Skins.Survivors));
            Check("Disable survivors: the Nick model skin and the pack off, the AK-47 keeps the rifle pack: " + Names(svp.TurnOff) + " / also default " + Ids(svp.AlsoDefault),
                Names(svp.TurnOff) == "Nick Model Skin, Survivors and AK Pack" && svp.AlsoDefault.Count == 0 && Ids(svp.Sets) == "coach,ellis,nick,rochelle");
            var wp = Skins.PlanSection(inv, Skins.InSection(Skins.Weapons));
            Check("Disable weapons: both packs off, the campaign stays on, Rochelle, Coach and Ellis go back to default with the pack: " + Names(wp.TurnOff) + " / " + Ids(wp.AlsoDefault),
                Names(wp.TurnOff) == "Rifle Pack, Survivors and AK Pack" && Names(wp.StaysOn) == "Campaign With AK" && Ids(wp.AlsoDefault) == "coach,ellis,rochelle");
            Check("Disable items: nothing on, so no button", Skins.PlanSection(inv, Skins.InSection(Skins.Items)).Nothing);
            var sp = Skins.PlanSection(inv, Skins.InSection(Skins.Infected, Skins.Special));
            Check("Disable special infected: only the Hunter skin (the commons skin is the common section's): " + Names(sp.TurnOff), Names(sp.TurnOff) == "Hunter Skin");

            // 3. overlaps asked about before a launch
            var ov = Skins.Overlaps(game, manifest, SkinPrefs.Load());
            Check("before launch: Nick and the AK-47 have more than one skin on and nothing picked: " + Ids(ov.Select(s => s.Target)), Ids(ov.Select(s => s.Target)) == "ak47,nick");
            Skins.KeepOverlaps(ov, SkinPrefs.Load());
            Check("'Launch anyway' isn't asked again while the same skins are on", Skins.Overlaps(game, manifest, SkinPrefs.Load()).Count == 0);
            Compat.SetAddonEnabled(game, "nick_texture.vpk", true);
            Check("... but is when another skin for it is turned on", Ids(Skins.Overlaps(game, manifest, SkinPrefs.Load()).Select(s => s.Target)) == "nick");
            Compat.SetAddonEnabled(game, "nick_texture.vpk", false);
            File.Delete(SkinPrefs.FilePath);

            // add-ons replacing the same files (not skins for the same thing): asked about before a launch too
            var clashes = Clashes.Find(game, manifest, SkinPrefs.Load());
            string Pair(Clashes.Clash c) => c.A.Title + " + " + c.B.Title;
            Check("clashes: " + string.Join("; ", clashes.Select(Pair)), string.Join("; ", clashes.Select(Pair)) == "Survivor Icons + Survivors and AK Pack; 8-Player HUD + HUD Mod");
            Check("... skins for the same thing aren't clashes (Nick model skin and the pack share a model)", !clashes.Any(c => c.A.Title == "Nick Model Skin" || c.B.Title == "Nick Model Skin"));
            Check("... nor two script mods with their own director_base_addon.nut (the game runs both)", !clashes.Any(c => c.A.Title.Contains("Script Mod") || c.B.Title.Contains("Script Mod")));
            Check("described: " + clashes[0].What + " / " + clashes[1].What, clashes[0].What == "survivor portraits on the HUD (2)" && clashes[1].What == "the HUD layout (1)");
            Check("the HUD add-on is marked as one the app needs", clashes[1].A.Protected && !clashes[1].B.Protected);

            // harmless overlaps, what Disable conflicting lists, and the color key
            var sv = Clashes.Look(game, manifest);
            var harmless = sv.Harmless.Where(c => c.BothOn).ToList();
            Check("harmless: the campaign's two parts share a texture that's the same in both: " + string.Join("; ", harmless.Select(Pair)),
                harmless.Count == 1 && Pair(harmless[0]) == "Campaign With AK + Campaign With AK Part 2" && harmless[0].Same == 1 && harmless[0].Files.Count == 0);
            Check("... and their sound caches (different in each, rebuilt by the game) don't count", harmless[0].Files.Count == 0 && Compat.NeverClashes("sound/sound.cache"));
            Check("... so it's no clash before a launch", !clashes.Any(c => c.A.Title.StartsWith("Campaign") && c.B.Title.StartsWith("Campaign")));
            var withoutCrc = new Compat.AddonInfo(); withoutCrc.Sums["materials/zz/wall.vtf"] = (0, sv.Addons.First(a => a.Title == "Campaign With AK").Info.Sums["materials/zz/wall.vtf"].size);
            var withoutCrc2 = new Compat.AddonInfo(); withoutCrc2.Sums["materials/zz/wall.vtf"] = withoutCrc.Sums["materials/zz/wall.vtf"];
            Check("a VPK without CRCs: the bytes are compared instead",
                Compat.SameFile(Path.Combine(game, "addons", "campaign_with_ak.vpk"), withoutCrc, Path.Combine(game, "addons", "campaign_with_ak_part2.vpk"), withoutCrc2, "materials/zz/wall.vtf"));
            var all = Clashes.Conflicts(sv, SkinPrefs.Load());
            var allNames = string.Join("; ", all.Select(Pair).OrderBy(p => p, StringComparer.Ordinal));
            Check("Disable conflicting lists every clash between add-ons that are on, skins included: " + allNames,
                allNames == "8 Slots Lobby Mod + Rifle Pack; 8-Player HUD + HUD Mod; 8-Player HUD + Rifle Pack; Campaign With AK + Rifle Pack; Campaign With AK + Survivors and AK Pack; Nick Model Skin + Survivors and AK Pack; Rifle Pack + Survivors and AK Pack; Survivor Icons + Survivors and AK Pack");
            Clashes.Clash P(string pair) => all.First(c => Pair(c) == pair);
            Check("suggested: never the add-on the app needs, the Workshop copy kept over a loose file, a campaign kept over a pack",
                Clashes.Suggest(P("8-Player HUD + HUD Mod"), null).Title == "HUD Mod" && Clashes.Suggest(P("8 Slots Lobby Mod + Rifle Pack"), null).Title == "Rifle Pack"
                && Clashes.Suggest(P("Nick Model Skin + Survivors and AK Pack"), null).Title == "Nick Model Skin" && Clashes.Suggest(P("Campaign With AK + Rifle Pack"), null).Title == "Rifle Pack");
            var picked = new SkinPrefs(); picked.Picks["nick"] = "nick_model.vpk";
            Check("... and the skin you picked is kept", Clashes.Suggest(P("Nick Model Skin + Survivors and AK Pack"), picked).Title == "Survivors and AK Pack");
            var rated = Ratings.Rate(sv, path => path.EndsWith("commons_skin.vpk") ? "test problem" : null);
            Rating R(string title) => rated[sv.Addons.First(a => a.Title == title).Path].Rating;
            string Rs(params string[] titles) => string.Join(", ", titles.Select(t => t + " " + R(t)));
            Check("rated: " + Rs("Hunter Skin", "Script Mod", "Campaign With AK Part 2", "HUD Mod", "Campaign With AK", "Rifle Pack", "Survivors and AK Pack", "Commons Skin", "Nick Texture Skin"),
                R("Hunter Skin") == Rating.Safe && R("Script Mod") == Rating.Stable && R("Campaign With AK Part 2") == Rating.Stable && R("HUD Mod") == Rating.Moderate
                && R("Campaign With AK") == Rating.Moderate && R("Rifle Pack") == Rating.Unstable && R("Survivors and AK Pack") == Rating.Unstable
                && R("Commons Skin") == Rating.Unsafe && R("Nick Texture Skin") == Rating.Safe);
            var rifle = rated[sv.Addons.First(a => a.Title == "Rifle Pack").Path];
            Check("... with why: " + rifle.Why, rifle.Conflicts.Count == 4 && rifle.Requirements.SequenceEqual(new[] { "weapon stats" }) && rifle.Why.StartsWith("conflicts with "));
            Check("the key's thresholds: 0/0 Safe, 0/1 Stable, 1/0 and 2/2 Moderate, 3/0 and 0/3 Unstable, unusable Unsafe",
                Ratings.Classify(0, 0, false) == Rating.Safe && Ratings.Classify(0, 1, false) == Rating.Stable && Ratings.Classify(1, 0, false) == Rating.Moderate
                && Ratings.Classify(2, 2, false) == Rating.Moderate && Ratings.Classify(3, 0, false) == Rating.Unstable && Ratings.Classify(0, 3, false) == Rating.Unstable
                && Ratings.Classify(0, 0, true) == Rating.Unsafe && Ratings.Classify(5, 5, true) == Rating.Unsafe);
            var cp = SkinPrefs.Load();
            cp.Picks["nick"] = "workshop\\1000000001.vpk";
            // the pack turned off twice (as when it loses two pairs in one review) is turned off once
            Clashes.Resolve(game, new[] { clashes[0].B, clashes[0].B, clashes[1].A }, new[] { clashes[1] }, cp);
            var after = Compat.ReadAddonList(game);
            Check("keeping the icons turns the pack off, never the HUD add-on", !after["workshop\\1000000001.vpk"] && after["l4d2_8p_hud.vpk"]);
            Check("... a skin pick for the add-on turned off is dropped, so the next launch doesn't turn it back on", !SkinPrefs.Load().Picks.ContainsKey("nick"));
            Check("'Keep both' isn't asked again, and nothing else is left", Clashes.Find(game, manifest, SkinPrefs.Load()).Count == 0);
            Compat.SetAddonEnabled(game, "workshop\\1000000001.vpk", true);
            Compat.SetAddonEnabled(game, "survivor_icons.vpk", false);
            Compat.SetAddonEnabled(game, "hud_mod.vpk", false);
            File.Delete(SkinPrefs.FilePath);

            // packs and collections (the Packs & collections view)
            inv = Skins.Scan(game, manifest);
            Check("packs: " + string.Join(", ", Packs.Of(inv).Select(m => m.Title)), string.Join(", ", Packs.Of(inv).Select(m => m.Title)) == "Survivors and AK Pack, Rifle Pack");
            var col = new SkinPrefs.Collection { Id = "9", Title = "Test Collection", Items = new List<string> { "1000000001", "1000000002", "2754956355", "1234" } };
            var cst = Packs.State(game, inv, manifest, col);
            Check($"collection: {cst.Installed.Count} downloaded, {cst.Missing} missing, the lobby mod marked as needed", cst.Installed.Count == 3 && cst.Missing == 1 && cst.Items.Single(i => i.Id == "2754956355").Protected);
            var usec = Packs.UseCollection(inv, cst);
            Check("using it: its own skins picked, the AK-47 shared by two of them, Nick's model skin off, the campaign stays on: picks " + Ids(usec.Picks.Keys) + " / shared " + Ids(usec.Shared) + " / off " + string.Join(",", usec.TurnOff.Values),
                Ids(usec.Picks.Keys) == "coach,ellis,m16,nick,rochelle" && Ids(usec.Shared) == "ak47" && string.Join(",", usec.TurnOff.Values) == "Nick Model Skin" && usec.StaysOn.Single().Title == "Campaign With AK");
            var colPrefs = SkinPrefs.Load();
            Packs.Apply(game, usec, colPrefs);
            Check("... written: Nick's model skin off, Nick picked as the pack", !Compat.ReadAddonList(game)["nick_model.vpk"] && SkinPrefs.Load().Picks["nick"] == "workshop\\1000000001.vpk");
            inv = Skins.Scan(game, manifest);
            var offc = Packs.TurnOffCollection(Packs.State(game, inv, manifest, col));
            Packs.Apply(game, offc, colPrefs);
            var afterOff = Compat.ReadAddonList(game);
            Check("turning it off: both packs off, the lobby mod never, and their picks dropped",
                !afterOff["workshop\\1000000001.vpk"] && !afterOff["workshop\\1000000002.vpk"] && !offc.TurnOff.ContainsKey("workshop\\2754956355.vpk") && !SkinPrefs.Load().Picks.ContainsKey("nick"));
            Compat.SetAddonsEnabled(game, new Dictionary<string, bool> { ["workshop\\1000000001.vpk"] = true, ["workshop\\1000000002.vpk"] = true, ["nick_model.vpk"] = true });
            inv = Skins.Scan(game, manifest);
            var usep = Packs.UsePack(inv, M("Rifle Pack"));
            Check("using the rifle pack: the survivors pack off (it has an AK-47), the campaign stays on", string.Join(",", usep.TurnOff.Values) == "Survivors and AK Pack" && usep.StaysOn.Single().Title == "Campaign With AK" && Ids(usep.Picks.Keys) == "ak47,m16");
            File.Delete(SkinPrefs.FilePath);

            // 4. applying and remembering
            var prefs = SkinPrefs.Load();
            Skins.Apply(inv, cs, prefs);
            var list = Compat.ReadAddonList(game);
            Check("applied: texture skin on, model skin and pack off in addonlist.txt", list["nick_texture.vpk"] && !list["nick_model.vpk"] && !list["workshop\\1000000001.vpk"]);
            prefs = SkinPrefs.Load();
            Check("remembered: Nick = texture skin, Rochelle/Coach/Ellis = default", prefs.Picks["nick"] == "nick_texture.vpk" && prefs.Picks["rochelle"] == "" && prefs.Picks["coach"] == "" && prefs.Picks["ellis"] == "");
            Check("a picked target isn't an overlap: only the AK-47 (rifle pack and campaign) is left", Ids(Skins.Overlaps(game, manifest, prefs).Select(s => s.Target)) == "ak47");

            // 5. re-applying at launch
            var first = Skins.Reapply(game, manifest, prefs);
            Check("first launch: nothing to restore, every add-on noted as seen (" + prefs.Seen.Count + ")", first.Count == 0 && prefs.Seen.Count == 7);
            Compat.SetAddonEnabled(game, "workshop\\1000000001.vpk", true);   // the player turns the pack back on in the game's menu
            var again = Skins.Reapply(game, manifest, prefs);
            Check("the pack turned back on is turned off again: " + string.Join(" | ", again), !Compat.ReadAddonList(game)["workshop\\1000000001.vpk"] && again.Count == 1);

            File.Copy(Path.Combine(game, "addons", "nick_model.vpk"), Path.Combine(game, "addons", "nick_new.vpk"));   // a new Nick skin arrives (on: no entry)
            var asked = new List<string>();
            var keep = Skins.Reapply(game, manifest, prefs, (m, t) => { asked.Add(m.Title + " for " + t.Name); return false; });
            Check("a new skin for a picked target is asked about, and kept off when declined: " + string.Join(", ", asked), asked.Count == 1 && !Compat.ReadAddonList(game)["nick_new.vpk"]);
            File.Delete(Path.Combine(game, "addons", "nick_texture.vpk"));
            var gone = Skins.Reapply(game, manifest, prefs);
            Check("a picked skin that's gone is reported: " + string.Join(" | ", gone), gone.Any(l => l.StartsWith("Nick:") && l.Contains("gone")));

            // Disable infected, applied: both infected skins off and remembered as the game's look
            inv = Skins.Scan(game, manifest);
            Skins.ApplySection(inv, Skins.PlanSection(inv, Skins.InSection(Skins.Infected)), prefs);
            var infOff = Compat.ReadAddonList(game);
            prefs = SkinPrefs.Load();
            Check("Disable infected applied: Hunter and commons skins off, picked as the game's look", !infOff["hunter_skin.vpk"] && !infOff["commons_skin.vpk"] && prefs.Picks["hunter"] == "" && prefs.Picks["common"] == "");

            // Disable all: every skin off, the campaign (it has an AK-47) stays on, every skinned target back to default
            inv = Skins.Scan(game, manifest);
            var turnedOff = Skins.DisableAll(inv, prefs);
            var offList = Compat.ReadAddonList(game);
            prefs = SkinPrefs.Load();
            Check("Disable all: " + Names(turnedOff) + " off, the campaign stays on, the HUD add-on untouched",
                turnedOff.Count > 0 && turnedOff.All(m => !offList[m.Key]) && Skins.AllOn(Skins.Scan(game, manifest)).Count == 0 && offList["campaign_with_ak.vpk"] && offList["l4d2_8p_hud.vpk"]);
            Check("... and remembered as the game's own look for every skinned target", inv.ByTarget.Values.Where(s => s.Mods.Count > 0).All(s => prefs.Picks.TryGetValue(s.Target.Id, out var p) && p == ""));

            // 6. nothing outside the copy changed
            Check("your real addonlist.txt and skins.json are untouched", Hash(realList) == before && Hash(realSkins) == beforeSkins);
            Check("the game's original add-on list was backed up inside the copy", Directory.GetFiles(game, "addonlist.txt.original", SearchOption.AllDirectories).Length == 1);

            File.WriteAllText(outFile, log.ToString());
            return ok ? 0 : 1;
        }

        /// <summary>
        /// --skins-shot &lt;fixtures&gt; &lt;dir&gt;: the Skins window on a copy of the fixtures, off-screen, to PNGs: the overview,
        /// Nick (two skins on), the AK-47, a pack's question, and the read-only look while the game runs.
        /// </summary>
        public static int Shots(string fixtures, string dir)
        {
            var work = Path.Combine(Path.GetTempPath(), "l4d2-8p-skins-shot");
            if (Directory.Exists(work)) Directory.Delete(work, true);
            Copy(Path.Combine(fixtures, "left4dead2"), Path.Combine(work, "left4dead2"));
            SkinPrefs.FilePath = Path.Combine(work, "skins.json");
            // a collection added earlier (written directly: the panel itself never saves here)
            Json.Save(SkinPrefs.FilePath, new SkinPrefs { Collections = { new SkinPrefs.Collection { Id = "9", Title = "Survivor Remix Collection", Items = new List<string> { "1000000001", "1000000002", "2754956355", "1234", "1235" }, Fetched = "2026-11-03T12:00:00" } } });
            SkinPrefs.ReadOnly = true;
            Directory.CreateDirectory(dir);
            // a real picture where Steam keeps the pack's Workshop thumbnail (the fixtures' one is a placeholder)
            using (var pic = new System.Drawing.Bitmap(256, 256))
            {
                using (var g = System.Drawing.Graphics.FromImage(pic))
                {
                    g.Clear(System.Drawing.Color.FromArgb(120, 30, 24));
                    g.DrawString("PACK", new System.Drawing.Font("Segoe UI", 48, System.Drawing.FontStyle.Bold), System.Drawing.Brushes.White, 40, 90);
                }
                pic.Save(Path.Combine(work, "left4dead2", "addons", "workshop", "1000000001.jpg"), System.Drawing.Imaging.ImageFormat.Jpeg);
            }
            System.Windows.Forms.Application.EnableVisualStyles();
            try { System.Windows.Forms.Application.SetCompatibleTextRenderingDefault(false); } catch (InvalidOperationException) { }   // text drawn as the app draws it
            // awaits come back to this thread, as they do inside the app's message loop
            System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Forms.WindowsFormsSynchronizationContext());
            var f = new SkinsForm(() => Path.Combine(work, "left4dead2")) { StartPosition = System.Windows.Forms.FormStartPosition.Manual, Location = new System.Drawing.Point(-30000, -30000), ShowInTaskbar = false };
            void Pump(int ms) { var until = DateTime.Now.AddMilliseconds(ms); while (DateTime.Now < until) { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(15); } }
            void Save(System.Windows.Forms.Form form, string name)
            {
                using (var bmp = new System.Drawing.Bitmap(form.Width, form.Height))
                {
                    form.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, form.Width, form.Height));
                    bmp.Save(Path.Combine(dir, name + ".png"));
                }
            }
            f.Show();
            Pump(2500);
            Save(f, "skins-overview");
            f.Panel.SelectTarget("nick"); Pump(400); Save(f, "skins-nick-conflict");
            f.Panel.SelectTarget("ak47"); Pump(400); Save(f, "skins-ak47");
            using (var q = f.Panel.QuestionFor("rochelle", "Survivors and AK Pack"))
            {
                q.StartPosition = System.Windows.Forms.FormStartPosition.Manual; q.Location = new System.Drawing.Point(-30000, -30000); q.ShowInTaskbar = false;
                q.Show(); Pump(400); Save(q, "skins-pack-question"); q.Close();
            }
            // the one review before a launch: overlapping skins alone, then everything at once
            var shotGame = Path.Combine(work, "left4dead2");
            using (var q = new LaunchReview(Skins.Overlaps(shotGame, Manifest.BuiltIn(), new SkinPrefs()), null, null, modsButton: true))
            {
                q.StartPosition = System.Windows.Forms.FormStartPosition.Manual; q.Location = new System.Drawing.Point(-30000, -30000); q.ShowInTaskbar = false;
                q.Show(); Pump(400); Save(q, "skins-overlap-question"); q.Close();
            }
            using (var q = new LaunchReview(Skins.Overlaps(shotGame, Manifest.BuiltIn(), new SkinPrefs()), Clashes.Find(shotGame, Manifest.BuiltIn(), new SkinPrefs()),
                new List<string> { "Example Mutation: caps its lobby at 4 players" }, modsButton: true))
            {
                q.StartPosition = System.Windows.Forms.FormStartPosition.Manual; q.Location = new System.Drawing.Point(-30000, -30000); q.ShowInTaskbar = false;
                q.Show(); q.Choose(0, 0); Pump(400); Save(q, "skins-clash-question"); q.Close();
            }
            // long Workshop names, as on a real PC: a survivor pack and an icons pack sharing 16 HUD pictures
            var longPair = new Clashes.Clash
            {
                A = new Clashes.Addon { Key = "dead_space.vpk", Title = "Dead Space Advanced Suit Squads (All 8 Survivors)" },
                B = new Clashes.Addon { Key = "survivor_icons.vpk", Title = "Scott Pilgrim Takes Off Styled Survivor Icons" },
                Files = Enumerable.Range(0, 12).Select(i => "materials/vgui/s_panel_" + i + ".vtf").Concat(Enumerable.Range(0, 4).Select(i => "materials/vgui/select_" + i + ".vtf")).ToList(),
            };
            using (var q = new LaunchReview(null, new List<Clashes.Clash> { longPair }, null, modsButton: true))
            {
                q.StartPosition = System.Windows.Forms.FormStartPosition.Manual; q.Location = new System.Drawing.Point(-30000, -30000); q.ShowInTaskbar = false;
                q.Show(); q.Choose(0, 0); Pump(400); Save(q, "skins-clash-long"); q.Close();
            }
            // Disable conflicting: every clashing pair with the suggestion picked, and the harmless overlap below
            var shotPrefs = new SkinPrefs();
            var shotSurvey = Clashes.Look(shotGame, Manifest.BuiltIn());
            using (var q = new ConflictsForm(Clashes.Conflicts(shotSurvey, shotPrefs), shotSurvey.Harmless.Where(c => c.BothOn).ToList(), shotPrefs))
            {
                q.StartPosition = System.Windows.Forms.FormStartPosition.Manual; q.Location = new System.Drawing.Point(-30000, -30000); q.ShowInTaskbar = false;
                q.Show(); Pump(400); Save(q, "conflicts-question"); q.Close();
            }
            f.Panel.ShowPacks("pack:workshop\\1000000001.vpk"); Pump(400); Save(f, "skins-packs");
            using (var q = f.Panel.PlanQuestion("Survivors and AK Pack"))
            {
                q.StartPosition = System.Windows.Forms.FormStartPosition.Manual; q.Location = new System.Drawing.Point(-30000, -30000); q.ShowInTaskbar = false;
                q.Show(); Pump(400); Save(q, "skins-pack-use"); q.Close();
            }
            f.Panel.ShowPacks("col:9"); Pump(400); Save(f, "skins-collection");
            f.Panel.ShowPacks("add"); Pump(400); Save(f, "skins-add-collection");
            SkinsPanel.PretendGameOpen = true;
            var again = f.Panel.Reload();
            for (var until = DateTime.Now.AddSeconds(20); !again.IsCompleted && DateTime.Now < until; ) Pump(100);
            Pump(300);
            if (again.IsFaulted) File.WriteAllText(Path.Combine(dir, "reload-error.txt"), again.Exception.ToString());
            f.Panel.SelectTarget("nick"); Pump(300); Save(f, "skins-game-running");
            f.Close();
            return 0;
        }

        static void Copy(string from, string to)
        {
            foreach (var dir in Directory.GetDirectories(from, "*", SearchOption.AllDirectories)) Directory.CreateDirectory(dir.Replace(from, to));
            Directory.CreateDirectory(to);
            foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories)) File.Copy(file, file.Replace(from, to), true);
        }

        static string Hash(string path)
        {
            if (path == null || !File.Exists(path)) return "none";
            using (var sha = SHA256.Create()) return Convert.ToBase64String(sha.ComputeHash(File.ReadAllBytes(path)));
        }
    }
}
