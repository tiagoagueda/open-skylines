# App icon

The OpenSkylines icon is a block of city in isometric view, cut open to show
what lies under it: soil layers, a water main, a fibre duct, a sewer and a
metro tunnel. The city sits at true scale and is as rich below ground as
above. Colours come from the UI palette in
`Assets/OpenSkylines/UI/Resources/OpenSkylinesUI/Common.uss`. The drawing is
original and released under the project's MIT licence.

| File | Use |
| --- | --- |
| `icon.svg` | Master, full-bleed rounded tile, 1024 x 1024 viewBox |
| `icon-small.svg` | Simpler drawing used at 16 to 32 px |
| `png/icon-<size>.png` | Plain PNGs, 16 to 1024 px |
| `linux/hicolor/` | freedesktop icon theme layout, install as `openskylines` |
| `windows/openskylines.ico` | 16, 20, 24, 32, 40, 48, 64, 96, 128 and 256 px |
| `macos/openskylines.icns` | Tile inset to Apple's 824/1024 grid, 16 to 1024 px |

## Changing the icon

1. Edit `Tools/icon/draw_icon.py` (shapes and colours) and run
   `python3 Tools/icon/draw_icon.py`, or edit the SVGs by hand.
2. Run `python3 Tools/icon/export_icons.py` to regenerate every PNG, ICO and
   ICNS file. It needs `rsvg-convert` (librsvg) and Pillow.

## In the game

`png/icon-1024.png` is copied to `Assets/OpenSkylines/Branding/AppIcon.png`
(uncompressed, alpha is transparency, no mipmaps) and is the player's Default
Icon in the project settings, so Unity builds it into the executable, the
window and the taskbar on every platform. The build script
(`Assets/OpenSkylines/Editor/PlayerBuild.cs`, `ApplyAppIcon`) sets it again
before each build, so command-line and CI builds carry it too. After changing
the icon, copy the new `png/icon-1024.png` over `AppIcon.png`.

Linux packaging can install `linux/hicolor/` into `/usr/share/icons/hicolor/`
with a `.desktop` file using `Icon=openskylines`. On macOS, Unity builds its
own `.icns` from the texture; the one here is for installers and the
standalone asset editor.
