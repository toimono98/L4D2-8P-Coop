# L4D2 8-Player Co-op

One small Windows app for playing Left 4 Dead 2 co-op with up to 8 survivors (16 on a dedicated server). It has two sides, and **HOST | JOIN** at the top switches between them:

- **Host**: installs and checks the server mods (Metamod, SourceMod, L4DToolZ, l4dmultislots and the 5+ survivor fixes), then starts the server and your game.
- **Join**, for friends: paste the host's invite, check the server, join. Its own **Skins**, **Mods** and **Settings** tabs (with **split screen**: two players on one PC, a controller each, any mix of Xbox, PlayStation and Switch controllers) turn add-ons on and off, pick skins, and check for updates. No mods needed: the host's required Workshop mods (campaigns, gameplay and animation mods) download for you, and their cosmetic ones are yours to tick.

Every add-on gets a **rating** (Safe, Stable, Moderate, Unstable, Unsafe) from its conflicts with other add-ons and what it changes beyond looks, and **Disable conflicting** turns off one of each clashing pair (overlaps where both have the same files are harmless and left alone). Both sides have a **skin picker**: choose which skin add-on you see for each survivor, weapon, item and infected. Packs ask first, a Packs & collections view uses whole packs and Workshop collections at once, and your picks are put back every time you launch.

**[Download the latest release](../../releases/latest)** and run **`L4D2-8P-Setup.exe`**: it asks whether you're hosting or joining a friend, then installs the app, set to open on that side, with Start menu and Desktop shortcuts (no admin needed; to remove it, use the Uninstall shortcut in its folder or Start menu, or Windows' Installed apps). On a first install, The Setup also asks whether updates install automatically (downloaded in the background, installed when you close the app) or wait for you to click **Install** in the app's header. **Show me around** (ticked on the last page) opens the app with a one-minute tour of the parts you'll use; **Show the tour** on the Settings tab brings it back. The same file works for everyone, so it's the one to send friends. `L4D2-8P-Coop.exe` is there too if you'd rather not install anything. Upgrading from 1.10 or earlier (two apps)? Run the new Setup once: it replaces both, and your settings carry over.

**If Windows warns about the Setup:** the app isn't code-signed, so the first time you run it Windows may say "Windows protected your PC". Click **More info**, then **Run anyway**. On Windows 11 with Smart App Control turned on, unsigned programs are blocked outright. It needs .NET Framework 4.8, which Windows 10 (version 1903 and later) and Windows 11 already have.

The full guide (setup, hosting modes, bot fill, item scaling, the 8-player HUD, troubleshooting) is in **[L4D2EightPlayer/README.md](L4D2EightPlayer/README.md)**.

Built-in server plugins (SourcePawn, compiled on install): `L4D2EightPlayer/Plugins`.

## Building

Needs the .NET SDK (any recent version; the app targets .NET Framework 4.8, which ships with Windows 10 and 11).

```
dotnet build L4D2EightPlayer -c Release
dotnet build L4D2EightPlayer.Setup -c Release
```

`tools/release.ps1` builds both, compiles the plugins, runs the self-tests (including a test install through the Setup) and packages a release (`-Publish` also tags it and creates the GitHub release).

MIT licensed; see [LICENSE](LICENSE).
