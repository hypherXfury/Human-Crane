"""
Low-poly rigging asset pack for games
=====================================
Crate (+ lifting sling), winch, crane hook, single & double pulley blocks, hook block.

All assets share ONE material that reads a small colour-palette texture (each face's
UVs sit in the centre of a colour swatch), so the whole pack is a single draw call
and recolouring = editing palette.png.

Run headless:
    blender -b -P build_assets.py -- /path/to/output_dir
    python build_assets.py /path/to/output_dir          (with the `bpy` pip module)
Or open it in Blender's Text Editor and press Run Script: it adds two new scenes
("Assets", "Showcase") to the open file without touching your existing scenes.

Units are metres, Z-up (+Y is "front" for the winch).  Rotating parts (winch drum,
pinion, every sheave, the hook-block hook) are separate child objects whose origin
sits on their rotation axis, so they can be spun in-engine.
"""
import bpy, bmesh, math, os, sys
from mathutils import Vector, Matrix

PI = math.pi
rad = math.radians

# --------------------------------------------------------------------------- output
def output_dir():
    argv = sys.argv
    if "--" in argv:
        rest = argv[argv.index("--") + 1:]
        if rest:
            return os.path.abspath(rest[0])
    if len(argv) > 1 and argv[0].endswith(".py"):
        return os.path.abspath(argv[1])
    base = os.path.dirname(bpy.data.filepath) if bpy.data.filepath else bpy.app.tempdir
    return os.path.join(base, "lowpoly_rigging_assets")

# --------------------------------------------------------------------------- palette
# name, sRGB hex, metallic, roughness   (4 x 4 swatches)
PALETTE = [
    ("wood_light",   "#CC9A5E", 0.0, 0.85),
    ("wood_mid",     "#AD773F", 0.0, 0.85),
    ("wood_mid2",    "#986333", 0.0, 0.88),
    ("wood_dark",    "#6B4628", 0.0, 0.90),
    ("metal_dark",   "#3A3E44", 0.55, 0.55),
    ("metal_mid",    "#6E747B", 0.65, 0.45),
    ("metal_light",  "#B3B9BF", 0.75, 0.35),
    ("cable",        "#8E949A", 0.70, 0.40),
    ("yellow",       "#EBB424", 0.0, 0.55),
    ("yellow_dark",  "#B98A12", 0.0, 0.60),
    ("red",          "#C63D2B", 0.0, 0.55),
    ("blue",         "#2F5E8E", 0.0, 0.50),
    ("rope",         "#D2B57E", 0.0, 0.95),
    ("rubber",       "#1F2124", 0.0, 0.80),
    ("orange",       "#DB7A2A", 0.0, 0.55),
    ("white",        "#E8E4DA", 0.0, 0.70),
]
C = {n: i for i, (n, *_r) in enumerate(PALETTE)}
GRID, SW = 4, 64            # 4x4 swatches, 64 px each -> 256 px texture (mip-safe)

def hex_rgb(h):
    h = h.lstrip("#")
    return tuple(int(h[i:i + 2], 16) / 255.0 for i in (0, 2, 4))

def swatch_uv(i):
    col, row = i % GRID, i // GRID
    return ((col + 0.5) / GRID, 1.0 - (row + 0.5) / GRID)

def make_palette_images(tex_dir):
    size = GRID * SW
    def build(name, fn, noncolor):
        img = bpy.data.images.get(name) or bpy.data.images.new(name, size, size, alpha=False)
        if noncolor:
            img.colorspace_settings.name = "Non-Color"   # must be set before pixels are written
        px = [0.0] * (size * size * 4)
        for y in range(size):              # Blender pixel rows start at the bottom
            row = (GRID - 1) - y // SW
            for x in range(size):
                r, g, b = fn(row * GRID + x // SW)
                k = (y * size + x) * 4
                px[k:k + 4] = (r, g, b, 1.0)
        img.pixels[:] = px
        os.makedirs(tex_dir, exist_ok=True)
        img.filepath_raw = os.path.join(tex_dir, name + ".png")
        img.file_format = "PNG"
        img.save()
        img.pack()
        return img
    col = build("T_Palette", lambda i: hex_rgb(PALETTE[i][1]), False)
    # glTF-style ORM: R = occlusion(1), G = roughness, B = metallic
    mr = build("T_Palette_ORM", lambda i: (1.0, PALETTE[i][3], PALETTE[i][2]), True)
    return col, mr

def make_material(img_col, img_mr):
    mat = bpy.data.materials.get("M_LowPoly_Palette") or bpy.data.materials.new("M_LowPoly_Palette")
    nt = mat.node_tree
    nt.nodes.clear()
    out = nt.nodes.new("ShaderNodeOutputMaterial"); out.location = (500, 0)
    bsdf = nt.nodes.new("ShaderNodeBsdfPrincipled"); bsdf.location = (200, 0)
    tex = nt.nodes.new("ShaderNodeTexImage"); tex.location = (-300, 150)
    tex.image = img_col; tex.interpolation = "Closest"
    orm = nt.nodes.new("ShaderNodeTexImage"); orm.location = (-300, -200)
    orm.image = img_mr; orm.interpolation = "Closest"
    sep = nt.nodes.new("ShaderNodeSeparateColor"); sep.location = (-20, -200)
    L = nt.links.new
    L(tex.outputs["Color"], bsdf.inputs["Base Color"])
    L(orm.outputs["Color"], sep.inputs["Color"])
    L(sep.outputs["Green"], bsdf.inputs["Roughness"])
    L(sep.outputs["Blue"], bsdf.inputs["Metallic"])
    L(bsdf.outputs["BSDF"], out.inputs["Surface"])
    return mat

# --------------------------------------------------------------------------- mesh builder
AX = {
    "Z": Matrix.Identity(4),
    "X": Matrix.Rotation(PI / 2, 4, "Y"),    # local Z -> world X
    "Y": Matrix.Rotation(-PI / 2, 4, "X"),   # local Z -> world Y
}
M_XZ = Matrix.Rotation(PI / 2, 4, "X")       # 2D (a,b) -> world (X,Z), extrude along Y
M_YZ = Matrix(((0, 0, 1, 0), (1, 0, 0, 0), (0, 1, 0, 0), (0, 0, 0, 1)))  # (a,b)->(Y,Z), extrude X

def T(loc=(0, 0, 0), axis="Z"):
    return Matrix.Translation(Vector(loc)) @ AX[axis]

class MB:
    """Thin wrapper over bmesh that tags each face with a palette colour id."""
    def __init__(self):
        self.bm = bmesh.new()
        self.cid = self.bm.faces.layers.int.new("cid")
    def v(self, co):
        return self.bm.verts.new(co)
    def f(self, verts, c):
        face = self.bm.faces.new(verts)
        face[self.cid] = c
        return face

def box(mb, size, loc=(0, 0, 0), c=0, M=None):
    sx, sy, sz = (s / 2 for s in size)
    W = (M or Matrix.Identity(4)) @ Matrix.Translation(Vector(loc))
    p = [(-sx, -sy, -sz), (sx, -sy, -sz), (sx, sy, -sz), (-sx, sy, -sz),
         (-sx, -sy, sz), (sx, -sy, sz), (sx, sy, sz), (-sx, sy, sz)]
    v = [mb.v(W @ Vector(q)) for q in p]
    for a, b, cc, d in ((0, 3, 2, 1), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)):
        mb.f([v[a], v[b], v[cc], v[d]], c)

def prism(mb, pts, depth, c, M, c_side=None):
    """Extrude a CCW 2D polygon (local XY) along local Z, centred."""
    bot = [mb.v(M @ Vector((a, b, -depth / 2))) for a, b in pts]
    top = [mb.v(M @ Vector((a, b, depth / 2))) for a, b in pts]
    mb.f(list(reversed(bot)), c)
    mb.f(top, c)
    n = len(pts)
    for i in range(n):
        j = (i + 1) % n
        mb.f([bot[i], bot[j], top[j], top[i]], c if c_side is None else c_side)

def cylinder(mb, r, depth, segs, c, M, c_cap=None, r_top=None, rot=0.0):
    rt = r if r_top is None else r_top
    bot, top = [], []
    for i in range(segs):
        a = rot + 2 * PI * i / segs
        bot.append(mb.v(M @ Vector((r * math.cos(a), r * math.sin(a), -depth / 2))))
        top.append(mb.v(M @ Vector((rt * math.cos(a), rt * math.sin(a), depth / 2))))
    for i in range(segs):
        j = (i + 1) % segs
        mb.f([bot[i], bot[j], top[j], top[i]], c)
    cc = c if c_cap is None else c_cap
    mb.f(list(reversed(bot)), cc)
    mb.f(top, cc)

def hexnut(mb, r, depth, M, c=None):
    cylinder(mb, r, depth, 6, C["metal_dark"] if c is None else c, M, rot=PI / 6)

def lathe(mb, prof, segs, cids, M, rot=0.0):
    """Revolve a closed (r, z) profile around local Z. cids: colour per profile edge."""
    rings = []
    for r, z in prof:
        rings.append([mb.v(M @ Vector((r * math.cos(rot + 2 * PI * i / segs),
                                         r * math.sin(rot + 2 * PI * i / segs), z)))
                      for i in range(segs)])
    n = len(prof)
    for k in range(n):
        k2 = (k + 1) % n
        for i in range(segs):
            j = (i + 1) % segs
            mb.f([rings[k][i], rings[k][j], rings[k2][j], rings[k2][i]], cids[k % len(cids)])

def torus(mb, R, r, su, sv, c, M, rot_v=0.0):
    rings = []
    for i in range(su):
        a = 2 * PI * i / su
        ring = []
        for j in range(sv):
            b = rot_v + 2 * PI * j / sv
            ring.append(mb.v(M @ Vector(((R + r * math.cos(b)) * math.cos(a),
                                         (R + r * math.cos(b)) * math.sin(a), r * math.sin(b)))))
        rings.append(ring)
    for i in range(su):
        i2 = (i + 1) % su
        for j in range(sv):
            j2 = (j + 1) % sv
            mb.f([rings[i][j], rings[i2][j], rings[i2][j2], rings[i][j2]], c)

def tube(mb, pts, radii, segs, c, up=Vector((0, 0, 1)), ell=(1.0, 1.0), tip=None, M=None, rot=0.0):
    """Sweep a (possibly elliptical) ring along a polyline. Capped; optional cone tip."""
    pts = [Vector(p) for p in pts]
    if isinstance(radii, (int, float)):
        radii = [radii] * len(pts)
    W = M or Matrix.Identity(4)
    n = len(pts)
    rings, tangents = [], []
    for k in range(n):
        if k == 0:
            t = pts[1] - pts[0]
        elif k == n - 1:
            t = pts[-1] - pts[-2]
        else:
            t = (pts[k + 1] - pts[k]).normalized() + (pts[k] - pts[k - 1]).normalized()
        t.normalize()
        b = up - up.dot(t) * t
        if b.length < 1e-6:
            alt = Vector((1, 0, 0)) if abs(t.x) < 0.9 else Vector((0, 1, 0))
            b = alt - alt.dot(t) * t
        b.normalize()
        nrm = b.cross(t).normalized()
        ring = []
        for i in range(segs):
            a = rot + 2 * PI * i / segs
            p = pts[k] + nrm * (math.cos(a) * radii[k] * ell[0]) + b * (math.sin(a) * radii[k] * ell[1])
            ring.append(mb.v(W @ p))
        rings.append(ring)
        tangents.append(t)
    for k in range(n - 1):
        for i in range(segs):
            j = (i + 1) % segs
            mb.f([rings[k][i], rings[k][j], rings[k + 1][j], rings[k + 1][i]], c)
    mb.f(list(reversed(rings[0])), c)
    if tip:
        apex = mb.v(W @ (pts[-1] + tangents[-1] * tip))
        for i in range(segs):
            mb.f([rings[-1][i], rings[-1][(i + 1) % segs], apex], c)
    else:
        mb.f(rings[-1], c)

def gear_outline(n_teeth, r_root, r_tip, phase=0.0):
    p = 2 * PI / n_teeth
    pts = []
    for k in range(n_teeth):
        th = phase + k * p
        for frac, r in ((-0.27, r_root), (-0.12, r_tip), (0.12, r_tip), (0.27, r_root)):
            pts.append((r * math.cos(th + frac * p), r * math.sin(th + frac * p)))
    return pts

# --------------------------------------------------------------------------- objects
MAT = None

def finish(mb, name, coll, parent=None, pivot=(0, 0, 0), parent_pivot=(0, 0, 0)):
    """Turn a builder into an object whose origin is `pivot` (asset space)."""
    bm = mb.bm
    bmesh.ops.remove_doubles(bm, verts=bm.verts[:], dist=1e-6)
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])
    bmesh.ops.translate(bm, verts=bm.verts[:], vec=-Vector(pivot))
    me = bpy.data.meshes.new(name)
    bm.to_mesh(me)
    bm.free()
    uv = me.uv_layers.new(name="UVMap")
    cid = me.attributes["cid"].data
    for poly in me.polygons:
        u = swatch_uv(cid[poly.index].value)
        for li in poly.loop_indices:
            uv.data[li].uv = u
    me.attributes.remove(me.attributes["cid"])
    for p in me.polygons:
        p.use_smooth = False
    me.materials.append(MAT)
    ob = bpy.data.objects.new(name, me)
    coll.objects.link(ob)
    if parent:
        ob.parent = parent
        ob.location = Vector(pivot) - Vector(parent_pivot)
    else:
        ob.location = pivot
    return ob

# ============================================================================ CRATE
CRATE_S = 1.0
SLING_H = 0.9         # master ring height above crate top
SLING_RING_R, SLING_RING_r = 0.07, 0.014

def build_crate(coll):
    S, h = CRATE_S, CRATE_S / 2
    F, R = 0.085, 0.035                    # frame width, panel recess depth
    mb = MB(); bm = mb.bm
    ret = bmesh.ops.create_cube(bm, size=S)
    bmesh.ops.translate(bm, verts=ret["verts"], vec=(0, 0, h))
    faces = list(bm.faces)
    r1 = bmesh.ops.inset_individual(bm, faces=faces, thickness=F, depth=0.0, use_even_offset=True)
    for f in r1["faces"]:
        f[mb.cid] = C["wood_light"]
    r2 = bmesh.ops.inset_individual(bm, faces=faces, thickness=0.0, depth=-R)
    for f in r2["faces"]:
        f[mb.cid] = C["wood_dark"]
    # cut every recessed panel into 3 planks (horizontal on sides, along X on top/bottom)
    ctr = Vector((0, 0, h))
    def panel_faces(n):
        out = []
        for f in bm.faces:
            fc = f.calc_center_median() - ctr
            if f.normal.dot(n) > 0.99 and abs(fc.dot(n) - (h - R)) < 1e-4:
                out.append(f)
        return out
    for n in [Vector(v) for v in ((1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (0, 0, 1), (0, 0, -1))]:
        cut = Vector((0, 0, 1)) if abs(n.z) < 0.5 else Vector((0, 1, 0))
        for k in (1, 2):
            bm.normal_update()
            fs = panel_faces(n)
            geom = fs + list({e for f in fs for e in f.edges}) + list({v for f in fs for v in f.verts})
            co = ctr + cut * (-(h - F) + k * 2 * (h - F) / 3)
            bmesh.ops.bisect_plane(bm, geom=geom, plane_co=co, plane_no=cut)
    bm.normal_update()
    for f in bm.faces:
        n = f.normal
        fc = f.calc_center_median() - ctr
        ax = max(range(3), key=lambda i: abs(n[i]))
        if abs(abs(fc[ax]) - (h - R)) < 1e-4 and abs(n[ax]) > 0.99:
            along = fc.z if ax != 2 else fc.y
            k = int(math.floor((along + h) / (S / 3)))
            f[mb.cid] = (C["wood_mid"], C["wood_mid2"], C["wood_mid"])[max(0, min(2, k))]
    # diagonal braces on the 4 sides (mitred hexagon prisms), alternate direction
    a = (S - 2 * F) / 2 - 0.003
    d = (F / 2) * math.sqrt(2)
    hexa = [(-a, -a), (-a + d, -a), (a, a - d), (a, a), (a - d, a), (-a, -a + d)]
    t = 0.024
    for i, n in enumerate((Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((-1, 0, 0)), Vector((0, -1, 0)))):
        rot = n.to_track_quat("Z", "Y").to_matrix().to_4x4()
        pts = hexa if i % 2 == 0 else [(-x, y) for x, y in reversed(hexa)]
        M = Matrix.Translation(ctr + n * (h - R + t / 2)) @ rot
        prism(mb, pts, t, C["wood_light"], M, c_side=C["wood_mid2"])
    # metal corner caps
    cs, out = 0.13, 0.007
    for sx in (-1, 1):
        for sy in (-1, 1):
            for sz in (0, 1):
                corner = Vector((sx * h, sy * h, sz * S))
                inward = Vector((-sx, -sy, 1 if sz == 0 else -1))
                box(mb, (cs, cs, cs), corner + inward * (cs / 2 - out), C["metal_dark"])
    crate = finish(mb, "SM_Crate", coll)

    # ---- lifting sling (child): 4 corner lugs, 4 ropes, master ring.  Origin = ring centre.
    mb = MB()
    top = S + out
    ring_c = Vector((0, 0, S + SLING_H))
    for sx in (-1, 1):
        for sy in (-1, 1):
            diag = Vector((sx, sy, 0)).normalized()
            axis = diag.cross(Vector((0, 0, 1)))
            Rl, rl = 0.028, 0.008
            lc = Vector((sx * (h - 0.06), sy * (h - 0.06), top + Rl * 0.75))
            rotm = axis.to_track_quat("Z", "Y").to_matrix().to_4x4()
            torus(mb, Rl, rl, 6, 3, C["metal_light"], Matrix.Translation(lc) @ rotm)
            tube(mb, [lc + Vector((0, 0, Rl - 0.004)), ring_c - Vector((0, 0, SLING_RING_R - 0.006))],
                 0.011, 5, C["rope"])
    torus(mb, SLING_RING_R, SLING_RING_r, 10, 5, C["metal_mid"], T(ring_c, "X"))
    finish(mb, "SM_Crate_Sling", coll, parent=crate, pivot=ring_c)
    return crate

# ============================================================================ WINCH
W_AXZ = 0.50                       # drum axle height
W_GEAR_X = 0.415
W_MOTOR_Y, W_MOTOR_Z = -0.25, 0.226
W_CABLE_Z = 0.343                  # cable leaves the drum underside at this height
W_FAIRLEAD_Y = 0.44

def build_winch(coll):
    mb = MB()
    # base
    for x in (-0.42, 0.46):
        box(mb, (0.08, 0.92, 0.06), (x, 0.04, 0.03), C["metal_dark"])
    box(mb, (0.96, 0.88, 0.03), (0.02, 0.04, 0.075), C["metal_mid"])
    for x in (-0.41, 0.45):
        for y in (-0.35, 0.43):
            hexnut(mb, 0.018, 0.016, T((x, y, 0.098)), C["metal_light"])
    # side frames (A-frames)
    pts = [(-0.36, 0.09), (0.28, 0.09)]
    pts += [(0.17 * math.cos(rad(a)), W_AXZ + 0.17 * math.sin(rad(a))) for a in range(0, 181, 30)]
    pts += [(-0.36, 0.34)]
    for x in (-0.35, 0.35):
        prism(mb, pts, 0.03, C["yellow"], Matrix.Translation((x, 0, 0)) @ M_YZ, c_side=C["yellow_dark"])
    # bearing housing (left) and tie rods
    cylinder(mb, 0.06, 0.03, 10, C["metal_dark"], T((-0.385, 0, W_AXZ), "X"))
    for y, z in ((0.20, 0.16), (-0.31, 0.33)):
        cylinder(mb, 0.018, 0.78, 8, C["metal_mid"], T((0, y, z), "X"))
        for x in (-0.374, 0.374):
            hexnut(mb, 0.028, 0.018, T((x, y, z), "X"))
    # motor (behind the drum)
    my, mz = W_MOTOR_Y, W_MOTOR_Z
    cylinder(mb, 0.09, 0.46, 12, C["blue"], T((0, my, mz), "X"))
    for x in (-0.255, 0.255):
        cylinder(mb, 0.078, 0.05, 12, C["metal_mid"], T((x, my, mz), "X"))
    cylinder(mb, 0.068, 0.04, 12, C["metal_dark"], T((-0.30, my, mz), "X"))      # fan cover
    for i in range(3):                                                            # cooling ribs
        cylinder(mb, 0.096, 0.014, 12, C["blue"], T((-0.15 + i * 0.15, my, mz), "X"))
    box(mb, (0.12, 0.09, 0.06), (0.0, my, mz + 0.105), C["metal_dark"])          # terminal box
    box(mb, (0.40, 0.16, 0.06), (0.0, my, 0.12), C["metal_dark"])                # feet
    # roller fairlead at the front
    fy = W_FAIRLEAD_Y
    box(mb, (0.36, 0.05, 0.035), (0, fy, 0.4225), C["metal_dark"])
    box(mb, (0.36, 0.05, 0.035), (0, fy, 0.2575), C["metal_dark"])
    for sx in (-1, 1):
        box(mb, (0.035, 0.05, 0.13), (sx * 0.1625, fy, 0.34), C["metal_dark"])
        box(mb, (0.035, 0.05, 0.15), (sx * 0.1625, fy, 0.165), C["metal_dark"])
        cylinder(mb, 0.022, 0.13, 8, C["metal_light"], T((sx * 0.123, fy, 0.34), "Z"))
    for z in (0.297, 0.383):
        cylinder(mb, 0.022, 0.30, 8, C["metal_light"], T((0, fy, z), "X"))
    winch = finish(mb, "SM_Winch", coll)

    # ---- drum (rotates about X; origin on the axle)
    mb = MB()
    piv = Vector((0, 0, W_AXZ))
    cylinder(mb, 0.035, 0.87, 8, C["metal_light"], T((0.045, 0, W_AXZ), "X"))     # shaft
    for x in (-0.2855, 0.2855):
        cylinder(mb, 0.21, 0.03, 12, C["yellow_dark"], T((x, 0, W_AXZ), "X"), c_cap=C["yellow"])
    n = 5
    prof = [(0.12, -0.27)]
    prof += [(0.152 if k % 2 == 0 else 0.162, -0.27 + k * 0.54 / (2 * n)) for k in range(2 * n + 1)]
    prof += [(0.12, 0.27)]
    cids = [C["cable"]] + [C["cable"] if k % 2 == 0 else C["metal_mid"] for k in range(2 * n)] + [C["cable"], C["rubber"]]
    # lathe axis = local Z -> world X ; profile z is the drum's X coordinate
    lathe(mb, prof, 12, cids, T((0, 0, W_AXZ), "X") @ Matrix.Rotation(0, 4, "Z"))
    # big spur gear, phased so a gap faces the pinion
    pitch_R = 0.27
    dyz = Vector((W_MOTOR_Y - 0, W_MOTOR_Z - W_AXZ))
    phi = math.atan2(dyz.x, -dyz.y)          # in gear-local XY (local x = -Z, local y = Y)
    N_g = 16
    g_pts = gear_outline(N_g, pitch_R - 0.02, pitch_R + 0.017, phase=phi + PI / N_g)
    prism(mb, g_pts, 0.035, C["metal_mid"], T((W_GEAR_X, 0, W_AXZ), "X"), c_side=C["metal_light"])
    cylinder(mb, 0.06, 0.07, 8, C["metal_dark"], T((W_GEAR_X, 0, W_AXZ), "X"))
    for k in range(4):                                                            # bolt heads on gear web
        a = PI / 4 + k * PI / 2
        p = Vector((W_GEAR_X + 0.02, math.cos(a) * 0.15, W_AXZ + math.sin(a) * 0.15))
        hexnut(mb, 0.016, 0.012, T(p, "X"), C["metal_dark"])
    finish(mb, "SM_Winch_Drum", coll, parent=winch, pivot=piv)

    # ---- pinion (rotates about X)
    mb = MB()
    ppiv = Vector((W_GEAR_X, W_MOTOR_Y, W_MOTOR_Z))
    circ_pitch = 2 * PI * pitch_R / N_g
    N_p = 6
    r_p = N_p * circ_pitch / (2 * PI)
    p_pts = gear_outline(N_p, r_p - 0.02, r_p + 0.017, phase=phi + PI)
    prism(mb, p_pts, 0.04, C["metal_mid"], T(ppiv, "X"), c_side=C["metal_light"])
    cylinder(mb, 0.02, 0.17, 8, C["metal_light"], T((0.355, W_MOTOR_Y, W_MOTOR_Z), "X"))
    finish(mb, "SM_Winch_Pinion", coll, parent=winch, pivot=ppiv)

    # ---- cable stub through the fairlead (static, delete if you draw your own cable)
    mb = MB()
    tube(mb, [(0, -0.03, W_CABLE_Z), (0, 0.62, W_CABLE_Z)], 0.008, 6, C["cable"], up=Vector((0, 0, 1)))
    finish(mb, "SM_Winch_CableStub", coll, parent=winch, pivot=(0, 0.62, W_CABLE_Z))
    return winch

# ============================================================================ HOOK
HK_C = Vector((0.075, 0, -0.25))     # bowl centre (hook local space, eye centre = origin)
HK_R = 0.08
HK_ELL = (1.15, 0.85)                # in-plane / out-of-plane section scale
HK_RADII = [(160, 0.024), (200, 0.030), (270, 0.034), (330, 0.030), (360, 0.026), (400, 0.018), (420, 0.013)]

def _hk_r(deg):
    for (d0, r0), (d1, r1) in zip(HK_RADII, HK_RADII[1:]):
        if d0 <= deg <= d1:
            return r0 + (r1 - r0) * (deg - d0) / (d1 - d0)
    return HK_RADII[-1][1]

def hook_bowl_seat():
    """z of the top surface of the bowl (where a ring rests) and its x, in hook space."""
    return HK_C.z - HK_R + _hk_r(270) * HK_ELL[0], HK_C.x

def hook_geometry(mb, M, with_eye=True):
    shank_top = -0.05 if with_eye else 0.06
    pts = [Vector((0, 0, shank_top)), Vector((0, 0, -0.17))]
    radii = [0.02, 0.021]
    for deg in range(160, 421, 20):
        a = rad(deg)
        pts.append(Vector((HK_C.x + HK_R * math.cos(a), 0, HK_C.z + HK_R * math.sin(a))))
        radii.append(_hk_r(deg))
    tube(mb, pts, radii, 6, C["yellow"], up=Vector((0, 1, 0)), ell=HK_ELL, tip=0.02, M=M)
    if with_eye:
        torus(mb, 0.04, 0.011, 10, 5, C["metal_mid"], M @ T((0, 0, 0), "Y"))
        hexnut(mb, 0.03, 0.03, M @ T((0, 0, -0.06)))
    else:
        hexnut(mb, 0.026, 0.02, M @ T((0, 0, 0.046)))                 # nut above crosshead
        cylinder(mb, 0.03, 0.022, 8, C["metal_dark"], M @ T((0, 0, -0.011)))  # swivel bearing
    # spring safety latch + hinge
    hinge = Vector((0.026, 0, -0.11))
    end = Vector((0.094, 0, -0.163))
    d = end - hinge
    ang = math.atan2(d.z, d.x)
    Ml = M @ Matrix.Translation((hinge + end) / 2) @ Matrix.Rotation(-ang, 4, "Y")
    box(mb, (d.length + 0.01, 0.028, 0.005), (0, 0, 0), C["red"], M=Ml)
    cylinder(mb, 0.008, 0.036, 8, C["metal_dark"], M @ T(hinge, "Y"))

def build_hook(coll):
    mb = MB()
    hook_geometry(mb, Matrix.Identity(4), with_eye=True)
    return finish(mb, "SM_Hook", coll)

# ============================================================================ PULLEYS
SHV_PROFILE = [(0.02, -0.035), (0.04, -0.035), (0.045, -0.012), (0.105, -0.012), (0.11, -0.028),
               (0.15, -0.028), (0.15, -0.015), (0.128, 0.0), (0.15, 0.015), (0.15, 0.028),
               (0.11, 0.028), (0.105, 0.012), (0.045, 0.012), (0.04, 0.035), (0.02, 0.035)]
SHV_CIDS = ["metal_dark", "metal_dark", "metal_mid", "metal_mid", "metal_mid", "metal_light", "metal_light",
            "metal_light", "metal_light", "metal_mid", "metal_mid", "metal_mid", "metal_dark", "metal_dark", "metal_dark"]
ROPE_RO = 0.136                       # rope centreline radius in the sheave groove
EYE_Z = 0.31                          # eye centre above the axle (hanging blocks)
HOOKBLOCK_HOOK_Z = -0.24
HOOKBLOCK_HOOK_SCALE = 1.4

def sheave(mb, y):
    lathe(mb, SHV_PROFILE, 12, [C[n] for n in SHV_CIDS], T((0, y, 0), "Y"))

def build_pulley_block(coll, name, n=1, hook=False, cheek_c="red"):
    pitch, half_w, cheek_t = 0.076, 0.028, 0.012
    ys = [(i - (n - 1) / 2) * pitch for i in range(n)]
    outer = (n - 1) / 2 * pitch + half_w + 0.004 + cheek_t / 2
    cheek_ys = [-outer, outer] + [(ys[i] + ys[i + 1]) / 2 for i in range(n - 1)]
    mb = MB()
    if not hook:
        # yoke strap: rounded around the axle, rising to the top strap; the wheel stays visible
        ra = 0.05
        poly = [(ra * math.cos(rad(a)), ra * math.sin(rad(a))) for a in range(180, 361, 30)]
        poly += [(0.05, 0.12), (0.075, 0.215), (-0.075, 0.215), (-0.05, 0.12)]
    else:
        Rc = 0.115   # hook block: sheave rim stands proud of the side plates
        poly = [(Rc * math.cos(rad(a)), Rc * math.sin(rad(a))) for a in range(0, 181, 30)]
        poly += [(-0.14, -0.27), (0.14, -0.27)]
    for y in cheek_ys:
        prism(mb, poly, cheek_t, C[cheek_c], Matrix.Translation((0, y, 0)) @ M_XZ, c_side=C[cheek_c])
    axle_len = 2 * outer + 0.05
    cylinder(mb, 0.02, axle_len, 8, C["metal_light"], T((0, 0, 0), "Y"))
    for s in (-1, 1):
        hexnut(mb, 0.03, 0.014, T((0, s * (outer + cheek_t / 2 + 0.007), 0), "Y"))
    if not hook:
        box(mb, (0.16, 2 * outer + cheek_t + 0.008, 0.044), (0, 0, 0.197), C[cheek_c])  # top strap
        hexnut(mb, 0.03, 0.02, T((0, 0, 0.225)))                               # swivel collar
        cylinder(mb, 0.02, 0.05, 8, C["metal_dark"], T((0, 0, 0.255)))         # stem
        torus(mb, 0.045, 0.012, 10, 5, C["metal_mid"], T((0, 0, EYE_Z), "X"))  # hanging eye
        root_piv = Vector((0, 0, EYE_Z))
    else:
        box(mb, (0.16, 2 * outer, 0.05), (0, 0, -0.215), C["metal_dark"])             # crosshead
        for s in (-1, 1):                                                             # side weights
            box(mb, (0.20, 0.02, 0.12), (0, s * (outer + cheek_t / 2 + 0.01), -0.12), C["yellow_dark"])
        root_piv = Vector((0, 0, 0))
    root = finish(mb, name, coll, pivot=root_piv)
    for i, y in enumerate(ys):
        smb = MB()
        sheave(smb, y)
        suffix = "_Sheave" if n == 1 else "_Sheave_" + "ABCD"[i]
        finish(smb, name + suffix, coll, parent=root, pivot=(0, y, 0), parent_pivot=root_piv)
    if hook:
        hmb = MB()
        s = HOOKBLOCK_HOOK_SCALE
        hook_geometry(hmb, Matrix.Translation((0, 0, HOOKBLOCK_HOOK_Z)) @ Matrix.Scale(s, 4), with_eye=False)
        finish(hmb, name + "_Hook", coll, parent=root, pivot=(0, 0, HOOKBLOCK_HOOK_Z), parent_pivot=root_piv)
    return root

# ============================================================================ SHOWCASE
def dup_hierarchy(root, coll, skip=()):
    mapping = {}
    def rec(ob, parent):
        if ob.name in skip:
            return
        cp = ob.copy()                      # shares mesh data (linked duplicate)
        coll.objects.link(cp)
        cp.parent = parent
        mapping[ob] = cp
        for ch in ob.children:
            rec(ch, cp)
    rec(root, None)
    return mapping[root]

def build_showcase(sc_coll, roots):
    # placement
    winch = dup_hierarchy(roots["winch"], sc_coll, skip=("SM_Winch_CableStub",))
    WX = -1.65
    winch.location = (WX, 0, 0)
    winch.rotation_euler = (0, 0, -PI / 2)        # winch front (+Y) faces world +X

    H = Vector((0, 0, 3.75))                      # head sheave axle
    head = dup_hierarchy(roots["pulley1"], sc_coll)
    head.location = H + Vector((0, 0, EYE_Z))

    B = Vector((2 * ROPE_RO, 0, 3.05))            # hook block axle
    hb = dup_hierarchy(roots["hookblock"], sc_coll)
    hb.location = B

    seat_z, seat_x = hook_bowl_seat()
    s = HOOKBLOCK_HOOK_SCALE
    ring = B + Vector((s * seat_x, 0, HOOKBLOCK_HOOK_Z + s * seat_z - (SLING_RING_R - SLING_RING_r)))
    crate = dup_hierarchy(roots["crate"], sc_coll)
    crate.location = ring - Vector((0, 0, CRATE_S + SLING_H))
    crate.rotation_euler = (0, 0, rad(4))

    for loc, rz in (((3.1, 0.5, 0), 6), ((3.05, 0.55, CRATE_S), -11), ((-2.7, 1.9, 0), 22)):
        c2 = dup_hierarchy(roots["crate"], sc_coll, skip=("SM_Crate_Sling",))
        c2.location = loc
        c2.rotation_euler = (0, 0, rad(rz))

    # gantry, beam lugs, dead end
    mb = MB()
    GY = 2.0
    for y in (-GY, GY):
        box(mb, (0.24, 0.24, 4.24), (0, y, 2.12), C["blue"])
        box(mb, (0.5, 0.5, 0.03), (0, y, 0.015), C["metal_dark"])
        sgn = -1 if y > 0 else 1
        L = 0.95
        Mk = Matrix.Translation((0, y + sgn * 0.44, 3.92)) @ Matrix.Rotation(-sgn * PI / 4, 4, "X")
        box(mb, (0.14, 0.14, L), (0, 0, 0), C["blue"], M=Mk)
    box(mb, (0.24, 2 * GY + 0.24, 0.24), (0, 0, 4.36), C["blue"])
    box(mb, (0.9, 0.16, 0.12), (0.15, 0, 4.18), C["yellow"])                 # trolley / spreader
    box(mb, (0.08, 0.02, 0.07), (0, 0, 4.09), C["metal_dark"])               # head-block lug
    box(mb, (0.06, 0.02, 0.07), (B.x + ROPE_RO, 0, 4.09), C["metal_dark"])   # dead-end lug
    cylinder(mb, 0.017, 0.07, 8, C["metal_light"], T((B.x + ROPE_RO, 0, 4.03)))  # rope socket
    finish(mb, "Gantry", sc_coll)

    # wire rope: drum -> fairlead -> over head sheave -> under hook block -> dead end
    p_drum = Vector((WX, 0, W_CABLE_Z))
    p_fair = Vector((WX + W_FAIRLEAD_Y + 0.05, 0, W_CABLE_Z))
    d = Vector((H.x - p_fair.x, H.z - p_fair.z))
    a1 = math.atan2(-d.y, -d.x) - math.acos(ROPE_RO / d.length)
    a1 = math.degrees(a1) % 360
    path = [p_drum, p_fair]
    steps = max(2, int(a1 // 12))
    for i in range(steps + 1):
        a = rad(a1 + (0 - a1) * i / steps)
        path.append(Vector((H.x + ROPE_RO * math.cos(a), 0, H.z + ROPE_RO * math.sin(a))))
    for deg in range(180, 361, 15):
        a = rad(deg)
        path.append(Vector((B.x + ROPE_RO * math.cos(a), 0, B.z + ROPE_RO * math.sin(a))))
    path.append(Vector((B.x + ROPE_RO, 0, 4.0)))
    mb = MB()
    tube(mb, path, 0.008, 6, C["cable"], up=Vector((0, 1, 0)))
    finish(mb, "WireRope", sc_coll)

    # ground (own material so the palette stays clean)
    me = bpy.data.meshes.new("Ground")
    bm = bmesh.new()
    bmesh.ops.create_grid(bm, x_segments=1, y_segments=1, size=60)
    bm.to_mesh(me); bm.free()
    gm = bpy.data.materials.new("M_Ground")
    bs = gm.node_tree.nodes.get("Principled BSDF")
    bs.inputs["Base Color"].default_value = (0.42, 0.43, 0.42, 1)
    bs.inputs["Roughness"].default_value = 0.9
    me.materials.append(gm)
    g = bpy.data.objects.new("Ground", me)
    sc_coll.objects.link(g)

# ============================================================================ CAMERAS / LIGHTS
def look_at(ob, target):
    d = Vector(target) - ob.location
    ob.rotation_euler = d.to_track_quat("-Z", "Y").to_euler()

def setup_stage(scene, cam_loc, cam_target, lens=35, sun_rot=(rad(50), rad(8), rad(35)), res=(1600, 900)):
    coll = bpy.data.collections.new(scene.name + "_Stage")
    scene.collection.children.link(coll)
    cam_data = bpy.data.cameras.new(scene.name + "_Cam")
    cam_data.lens = lens
    cam = bpy.data.objects.new(scene.name + "_Cam", cam_data)
    coll.objects.link(cam)
    cam.location = cam_loc
    look_at(cam, cam_target)
    scene.camera = cam
    sun_data = bpy.data.lights.new(scene.name + "_Sun", "SUN")
    sun_data.energy = 3.5
    sun_data.angle = rad(4)
    sun_data.color = (1.0, 0.96, 0.9)
    sun = bpy.data.objects.new(scene.name + "_Sun", sun_data)
    sun.rotation_euler = sun_rot
    coll.objects.link(sun)
    world = bpy.data.worlds.new(scene.name + "_World")
    bg = world.node_tree.nodes.get("Background")
    bg.inputs["Color"].default_value = (0.58, 0.68, 0.80, 1)
    bg.inputs["Strength"].default_value = 0.9
    scene.world = world
    scene.render.engine = "CYCLES"
    scene.cycles.device = "CPU"
    scene.cycles.samples = 64
    scene.cycles.use_denoising = True
    scene.render.resolution_x, scene.render.resolution_y = res
    scene.render.resolution_percentage = 100
    return cam, sun

# ============================================================================ MAIN
def new_scene(name):
    sc = bpy.data.scenes.get(name) or bpy.data.scenes.new(name)
    sc.unit_settings.system = "METRIC"
    sc.unit_settings.scale_length = 1.0
    return sc

def main():
    global MAT
    out = output_dir()
    os.makedirs(out, exist_ok=True)
    if bpy.app.background:
        bpy.ops.wm.read_factory_settings(use_empty=True)
        assets_scene = bpy.data.scenes[0]
        assets_scene.name = "Assets"
    else:
        assets_scene = new_scene("Assets")
    show_scene = new_scene("Showcase")

    col, orm = make_palette_images(os.path.join(out, "textures"))
    MAT = make_material(col, orm)

    root_coll = bpy.data.collections.new("RiggingAssets")
    assets_scene.collection.children.link(root_coll)
    def sub(name):
        c = bpy.data.collections.new(name)
        root_coll.children.link(c)
        return c

    roots = {
        "crate": build_crate(sub("Crate")),
        "winch": build_winch(sub("Winch")),
        "hook": build_hook(sub("Hook")),
        "pulley1": build_pulley_block(sub("Pulley_Single"), "SM_Pulley_Single", n=1),
        "pulley2": build_pulley_block(sub("Pulley_Double"), "SM_Pulley_Double", n=2),
        "hookblock": build_pulley_block(sub("HookBlock"), "SM_HookBlock", n=1, hook=True, cheek_c="yellow"),
    }

    # showcase scene uses linked duplicates of the asset meshes
    sc_coll = bpy.data.collections.new("Showcase")
    show_scene.collection.children.link(sc_coll)
    build_showcase(sc_coll, roots)

    # ---- per-asset exports (each asset exported at the world origin)
    glb_dir, fbx_dir = os.path.join(out, "glb"), os.path.join(out, "fbx")
    os.makedirs(glb_dir, exist_ok=True); os.makedirs(fbx_dir, exist_ok=True)
    win = bpy.context.window
    if win:
        win.scene = assets_scene
    vl = assets_scene.view_layers[0]
    def hierarchy(ob):
        return [ob] + [c for ch in ob.children for c in hierarchy(ch)]
    for key, root in roots.items():
        for o in assets_scene.objects:
            o.select_set(False)
        objs = hierarchy(root)
        for o in objs:
            o.select_set(True)
        vl.objects.active = root
        saved_loc = root.location.copy()
        root.location = (0, 0, 0)          # asset pivot at the file origin
        bpy.ops.export_scene.gltf(filepath=os.path.join(glb_dir, root.name + ".glb"),
                                  export_format="GLB", use_selection=True, export_yup=True)
        bpy.ops.export_scene.fbx(filepath=os.path.join(fbx_dir, root.name + ".fbx"),
                                 use_selection=True, object_types={"MESH", "EMPTY"},
                                 apply_scale_options="FBX_SCALE_ALL", bake_space_transform=True,
                                 mesh_smooth_type="FACE", use_triangles=True, add_leaf_bones=False,
                                 bake_anim=False, path_mode="COPY", embed_textures=True)
        root.location = saved_loc
    for o in assets_scene.objects:
        o.select_set(False)

    # ---- lay the assets out in a row for browsing in the .blend
    x = 0.0
    layout = [("crate", 0.0), ("winch", 0.0), ("hook", 0.42), ("pulley1", 0.55), ("pulley2", 0.55), ("hookblock", 1.15)]
    widths = {"crate": 1.0, "winch": 1.0, "hook": 0.3, "pulley1": 0.4, "pulley2": 0.45, "hookblock": 0.5}
    for key, z in layout:
        roots[key].location = (x + widths[key] / 2, 0, z)
        x += widths[key] + 0.5

    setup_stage(show_scene, (-4.3, -6.9, 2.1), (0.15, 0, 2.05), lens=30, sun_rot=(rad(52), rad(6), rad(-30)))
    setup_stage(assets_scene, (x / 2 + 0.6, -6.5, 2.6), (x / 2 - 0.25, 0, 0.45), lens=40, res=(1920, 800))

    # tri counts
    stats = {}
    for key, root in roots.items():
        tris = 0
        for o in hierarchy(root):
            o.data.calc_loop_triangles()
            tris += len(o.data.loop_triangles)
        stats[root.name] = tris
    with open(os.path.join(out, "tri_counts.txt"), "w") as fh:
        for k, v in stats.items():
            fh.write(f"{k}: {v} tris\n")
    print("TRIS", stats)

    blend = os.path.join(out, "lowpoly_rigging_assets.blend")
    bpy.ops.wm.save_as_mainfile(filepath=blend, compress=True)
    print("SAVED", blend)

if __name__ == "__main__":
    main()
