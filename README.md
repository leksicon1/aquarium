<img src="docs/icon.png" width="96" alt="Ultra Aquarium">

# Ultra Aquarium

One aquarium across all your screens. Ultra Aquarium is a free 3D aquarium for Windows that runs as your screensaver or as live wallpaper, and treats two, three or four monitors as a single tank.

**New in 7.50: the Glass Tank and Real 3D.** Not on Windows? Try the web version at **[3d.technology83.com](https://3d.technology83.com)**.

![The aquarium running across three monitors](docs/wall.jpg)

## Download

**[UltraAquarium-7.50.0.msi](download/UltraAquarium-7.50.0.msi)** (16.9 MB, Windows 10 or 11, 64-bit)

The same file is at [aquarium.technology83.com](https://aquarium.technology83.com). Run it and the app opens when it finishes. If Windows asks for the .NET 8 Desktop Runtime, say yes: it is a free Microsoft component that many apps share.

To check your download, compare its SHA-256 with the one in [RELEASES.md](RELEASES.md):

```powershell
Get-FileHash .\UltraAquarium-7.50.0.msi -Algorithm SHA256
```

Earlier versions, [7.25.1](download/UltraAquarium-7.25.1.msi), [7.25.0](download/UltraAquarium-7.25.0.msi) and [7.0.3](download/UltraAquarium-7.0.3.msi), are still available. The app tells you when a new version is out but only updates when you click Update. To go back to an older version, uninstall Ultra Aquarium first, then run the older installer; your settings are kept.

## New in 7.50

- **The Glass Tank.** A second scene: a huge public-aquarium tank in a dark, grand hall, with velvet ropes on brass posts, a carpet walkway, plaques with real photos of the fish, and pendant lights over the water. It is the new default; the open sea is one click away.
- **Real 3D.** Your webcam follows your head and the view moves with you, so the screen works like a window into the tank. It is on from the start, and the camera picture is worked on locally and never recorded. Switch it off in Settings if you prefer.
- Fish at their real size in the tank, and a resident shark.
- A gentle drifting camera, on from the start at 35%.
- A simpler first page in Settings, with the keyboard shortcuts and a Reset to defaults link. The clock key (D) now also cycles the frosted-glass clock.
- A web version at [3d.technology83.com](https://3d.technology83.com) for Macs, Chromebooks, phones and tablets.

## New in 7.25.1

Better fish models (fins look like fins now), extra decorations in the tank such as an old diver's helmet half buried in the sand, and general fixes.

## New in 7.25

An octopus with its own den, mouths that open and close, eyes that look around, fluttering front fins, a rebuilt sea turtle and shark, a blue-spotted stingray, starfish, feather-duster worms, a cleaning station, new camera modes and a wide view for several monitors. The full list is in [RELEASES.md](RELEASES.md).

## What it does

- **Pick your screens.** Choose which monitors show the aquarium. The others keep your desktop, or go black while the screensaver runs.
- **Mixed setups are fine.** Different sizes, resolutions and refresh rates work together. Enter your bezel width and the picture lines up across the gap.
- **Feed the fish.** Press F and a pinch of food drops in from the surface. The nearest fish come over to eat.
- **Runs on a laptop.** The lowest quality setting is built for integrated graphics. Turn it up when you have the hardware.
- **Your own touches.** Design your own fish, add a clock, or have a school of fish swim through your own words.

## What is in this repository

Ultra Aquarium is not open source. The rendering engine, the fish and coral artwork and the models belong to Technology 83 Systems Ltd. and are not published here.

What is published is every part of the app that touches your computer or the internet outside of drawing the aquarium, so you can read exactly what it does:

| File | What it does |
|---|---|
| `app/Online.cs` | Everything the app does online: the check-in with aquarium.technology83.com, what is sent with usage sharing on and off, and the self-update (download, SHA-256 check, running the installer). |
| `app/Installer.cs` | How the screensaver is switched on and off (the registry values it sets). |
| `app/Autostart.cs` | The one registry value used to start the live wallpaper with Windows. |
| `app/ReefSettings.cs` | Every setting the app stores, and where. |
| `app/HeadTracker.cs` | Real 3D: how the webcam is used to find your head. Frames are looked at on your PC a few times a second at low resolution and thrown away; nothing is recorded, kept or sent. |
| `app/Program.cs` | The entry point and every command-line switch. |
| `installer-build.py` | How the installer package is put together: where files go, the Start menu shortcut, and what happens on upgrade. |
| `web/` | The complete service behind aquarium.technology83.com: the download page, the check-in endpoint, what is written to the database, and the developer area. |

These files are copied from the source the released builds are made from. They do not build on their own, because the rest of the app is not here.

What the app sends is described in [PRIVACY.md](PRIVACY.md). The licence is in [LICENSE.md](LICENSE.md): you may read these files and quote them when discussing the app; everything else is reserved.
