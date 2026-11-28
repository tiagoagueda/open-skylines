"""Renders the wiki's still previews of every model the core packages ship.

Run with Blender (4.2 or later), headless:

    blender -b --factory-startup -P Tools/wiki/render_previews.py -- <out dir> [--only id,id] [--force]

For each Assets/StreamingAssets/Packages/core.*/assets/<id>/model.glb it writes
<out dir>/<package>/<id>.webp (front three-quarter view) and <id>-rear.webp
(rear three-quarter view). Existing images are kept unless --force, so a run
can be stopped and resumed. The views are orthographic and framed on the
model's own bounds, so a bollard and an airport both fill the picture; the
asset's real size is in the catalog text.

The game negates glTF X on import (AssetModels.cs), so the model is mirrored
here as well: the previews show what the game shows, not what a glTF viewer
shows. glTF +Z is the asset's front.
"""

import math
import os
import sys
import time

import bpy
from mathutils import Matrix, Vector

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
PACKAGES = os.path.join(ROOT, "Assets", "StreamingAssets", "Packages")

WIDTH, HEIGHT = 640, 480
BACKGROUND = (0.62, 0.66, 0.70)  # linear; a mid-light grey-blue card, readable in light and dark wiki themes
GROUND = (0.50, 0.52, 0.50)


def parse_args():
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    out, only, force = None, None, False
    i = 0
    while i < len(argv):
        a = argv[i]
        if a == "--only":
            only = set(argv[i + 1].split(","))
            i += 1
        elif a == "--force":
            force = True
        else:
            out = a
        i += 1
    if not out:
        raise SystemExit("usage: blender -b -P render_previews.py -- <out dir> [--only id,id] [--force]")
    return os.path.abspath(out), only, force


def models(only):
    for pkg in sorted(os.listdir(PACKAGES)):
        assets = os.path.join(PACKAGES, pkg, "assets")
        if not pkg.startswith("core.") or not os.path.isdir(assets):
            continue
        for aid in sorted(os.listdir(assets)):
            glb = os.path.join(assets, aid, "model.glb")
            if os.path.isfile(glb) and (only is None or aid in only):
                yield pkg, aid, glb


def setup_scene():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    scene = bpy.context.scene
    # Cycles on the CPU: renders the same on any machine, GPU or none (EEVEE needs
    # a GPU with compute shaders, which headless and integrated GPUs often lack).
    scene.render.engine = "CYCLES"
    cy = scene.cycles
    cy.device = "CPU"
    cy.samples = 24
    cy.use_adaptive_sampling = True
    cy.use_denoising = True
    cy.max_bounces = 3
    cy.diffuse_bounces = 2
    cy.glossy_bounces = 1
    cy.transmission_bounces = 1
    cy.transparent_max_bounces = 2
    scene.render.resolution_x, scene.render.resolution_y = WIDTH, HEIGHT
    scene.render.resolution_percentage = 100
    scene.render.film_transparent = False
    scene.render.image_settings.file_format = "WEBP"
    scene.render.image_settings.quality = 88
    scene.render.image_settings.color_mode = "RGB"
    scene.view_settings.view_transform = "Standard"  # true material colours, no filmic wash
    scene.view_settings.look = "None"

    world = bpy.data.worlds.new("World")
    world.use_nodes = True
    # The camera sees a flat card colour; everything else gets a dimmer sky
    # light, so the card does not wash the model's colours out.
    nt = world.node_tree
    bg = nt.nodes["Background"]
    bg.inputs["Color"].default_value = (0.80, 0.86, 0.95, 1.0)
    bg.inputs["Strength"].default_value = 0.45
    card = nt.nodes.new("ShaderNodeBackground")
    card.inputs["Color"].default_value = (*BACKGROUND, 1.0)
    card.inputs["Strength"].default_value = 1.0
    path = nt.nodes.new("ShaderNodeLightPath")
    mix = nt.nodes.new("ShaderNodeMixShader")
    nt.links.new(path.outputs["Is Camera Ray"], mix.inputs[0])
    nt.links.new(bg.outputs[0], mix.inputs[1])
    nt.links.new(card.outputs[0], mix.inputs[2])
    nt.links.new(mix.outputs[0], nt.nodes["World Output"].inputs["Surface"])
    scene.world = world

    sun_data = bpy.data.lights.new("Sun", "SUN")
    sun_data.energy = 2.4
    sun_data.angle = math.radians(6)
    sun = bpy.data.objects.new("Sun", sun_data)
    sun.rotation_euler = (math.radians(50), 0, math.radians(-35))
    scene.collection.objects.link(sun)

    cam_data = bpy.data.cameras.new("Camera")
    cam_data.type = "ORTHO"
    cam = bpy.data.objects.new("Camera", cam_data)
    scene.collection.objects.link(cam)
    scene.camera = cam

    mat = bpy.data.materials.new("Ground")
    mat.use_nodes = True
    p = mat.node_tree.nodes["Principled BSDF"]
    p.inputs["Base Color"].default_value = (*GROUND, 1.0)
    p.inputs["Roughness"].default_value = 1.0
    bpy.ops.mesh.primitive_plane_add(size=1.0)
    ground = bpy.context.active_object
    ground.name = "Ground"
    ground.data.materials.append(mat)
    return scene, cam, ground


def clear_model(keep):
    for ob in list(bpy.data.objects):
        if ob not in keep:
            bpy.data.objects.remove(ob, do_unlink=True)
    for coll in (bpy.data.meshes, bpy.data.materials, bpy.data.images):
        for block in list(coll):
            if block.users == 0:
                coll.remove(block)


def import_model(glb):
    before = set(bpy.data.objects)
    bpy.ops.import_scene.gltf(filepath=glb, import_shading="FLAT")
    new = [o for o in bpy.data.objects if o not in before]
    # Mirror X as the game does. glTF X maps to Blender X, so scale the roots.
    root = bpy.data.objects.new("Mirror", None)
    bpy.context.scene.collection.objects.link(root)
    for o in new:
        if o.parent is None:
            o.parent = root
    root.scale = (-1.0, 1.0, 1.0)
    bpy.context.view_layer.update()
    meshes = [o for o in new if o.type == "MESH"]
    for o in meshes:
        for slot in o.material_slots:
            if slot.material:
                slot.material.use_backface_culling = False
    pts = [o.matrix_world @ Vector(c) for o in meshes for c in o.bound_box]
    if not pts:
        return root, None
    lo = Vector((min(p.x for p in pts), min(p.y for p in pts), min(p.z for p in pts)))
    hi = Vector((max(p.x for p in pts), max(p.y for p in pts), max(p.z for p in pts)))
    return root, (lo, hi, pts)


def frame(cam, bounds, azimuth_deg, elevation_deg=30.0, margin=1.08):
    lo, hi, pts = bounds
    centre = (lo + hi) / 2
    az, el = math.radians(azimuth_deg), math.radians(elevation_deg)
    # Blender: glTF +Z (the asset's front) is Blender -Y. Azimuth 0 looks at the front.
    direction = Vector((math.sin(az) * math.cos(el), -math.cos(az) * math.cos(el), math.sin(el)))
    radius = (hi - lo).length
    cam.location = centre + direction * (radius * 2 + 10)
    cam.rotation_euler = (-direction).to_track_quat("-Z", "Y").to_euler()
    bpy.context.view_layer.update()
    inv = cam.matrix_world.inverted()
    local = [inv @ p for p in pts]
    xs, ys = [p.x for p in local], [p.y for p in local]
    w, h = max(xs) - min(xs), max(ys) - min(ys)
    aspect = WIDTH / HEIGHT
    # Recentre on the projected box, then fit the wider of width and height.
    shift = Vector(((max(xs) + min(xs)) / 2, (max(ys) + min(ys)) / 2, 0))
    cam.location = cam.matrix_world @ shift
    cam.data.ortho_scale = max(w, h * aspect, 0.05) * margin
    cam.data.clip_start = 0.01
    cam.data.clip_end = radius * 6 + 100


def place_ground(ground, bounds):
    lo, hi, _ = bounds
    size = (hi - lo).length * 4 + 4
    ground.scale = (size, size, 1)
    ground.location = ((lo.x + hi.x) / 2, (lo.y + hi.y) / 2, min(0.0, lo.z) - 0.002)


def main():
    out, only, force = parse_args()
    scene, cam, ground = setup_scene()
    keep = set(bpy.data.objects)
    done = skipped = 0
    t0 = time.time()
    for pkg, aid, glb in models(only):
        folder = os.path.join(out, pkg)
        front = os.path.join(folder, aid + ".webp")
        rear = os.path.join(folder, aid + "-rear.webp")
        if not force and os.path.isfile(front) and os.path.isfile(rear):
            skipped += 1
            continue
        os.makedirs(folder, exist_ok=True)
        clear_model(keep)
        _, bounds = import_model(glb)
        if bounds is None:
            print(f"!! {pkg}/{aid}: no meshes", flush=True)
            continue
        place_ground(ground, bounds)
        for path, az in ((front, 35.0), (rear, 215.0)):
            frame(cam, bounds, az)
            scene.render.filepath = path
            bpy.ops.render.render(write_still=True)
        done += 1
        print(f"ok {pkg}/{aid} ({time.time() - t0:.0f}s)", flush=True)
    print(f"rendered {done}, kept {skipped}, {time.time() - t0:.0f}s", flush=True)


main()
