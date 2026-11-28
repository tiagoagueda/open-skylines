# Wiki generators

The [wiki](https://source.tiagoagueda.com/tiagoagueda/open-skylines/wiki)'s asset catalog and reference pages
are generated from the core packages in `Assets/StreamingAssets/Packages`. The guides (Home, Getting started,
Documentation, Making assets, Modding, the sidebar) are written by hand in the wiki itself.

```
git clone https://source.tiagoagueda.com/tiagoagueda/open-skylines.wiki.git ../open-skylines.wiki

# 1. Pictures: two views of every model, with Blender 4.2+ (CPU Cycles, about 9 s an asset).
#    Keeps existing pictures; add --force to redo them, --only id,id for a few.
blender -b --factory-startup -P Tools/wiki/render_previews.py -- ../open-skylines.wiki/images/assets

# 2. Pages: the catalog, a page per package, by-type pages, indexes, road and transport types.
python3 Tools/wiki/build_wiki.py ../open-skylines.wiki

cd ../open-skylines.wiki && git add -A && git commit -m "Update the asset catalog" && git push
```

`build_wiki.py` needs Python 3.11+ and Pillow (for the road cross-sections). It only writes pages that start
with its `GENERATED` marker, and deletes generated pages that are no longer produced, so hand-written pages are
safe. When an asset's model changes, re-render it with `--only <id> --force`.

The previews are mirrored in X, as the game mirrors glTF on import, so they show what the game shows.
Each asset also links to Forgejo's interactive 3D viewer of its `model.glb` on `main`.
