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

## Still to do in Unity

The icon is not wired into the Unity build yet, because that needs the
editor. When someone next has the project open:

1. Copy `png/icon-1024.png` to `Assets/OpenSkylines/Branding/AppIcon.png`
   (Texture Type: Default, sRGB, Alpha is Transparency, no compression,
   Max Size 1024).
2. Project Settings > Player > Icon: set it as the Default Icon, and leave the
   per-platform overrides on that default unless a platform looks wrong.
3. Linux packaging can install `linux/hicolor/` into
   `/usr/share/icons/hicolor/` with a `.desktop` file using `Icon=openskylines`.
   On macOS, Unity builds its own `.icns` from the texture; the one here is for
   installers and the standalone asset editor.
