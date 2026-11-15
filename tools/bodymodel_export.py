# The Export button inside the template .blend (make_bodymodel_template.py puts this file in it as a text block).
# Adds a "Fem Body" tab to the 3D view's sidebar. Writes <Name>.fembody next to the .blend.
import bpy, os, re, struct
import numpy as np

OBJECT = "FemBody"
BODY, BUST, BUST_HALF, BASIS, HOME = "Body", "Bust", "Bust Half", "Basis", "Classic (reference)"
EDGE_MM = 5.0  # how far the open edges at the neck, wrists and ankles may leave the home shape without a warning
FLIP = np.array([-1.0, 1.0, 1.0], np.float32)


def key_points(key):
    co = np.empty(len(key.data) * 3, np.float32)
    key.data.foreach_get("co", co)
    return co.reshape(-1, 3)


def open_edge_points(mesh):
    tris = np.empty(len(mesh.polygons) * 3, np.int32)
    mesh.polygons.foreach_get("vertices", tris)
    tris = tris.reshape(-1, 3)
    edges = np.sort(np.r_[tris[:, [0, 1]], tris[:, [1, 2]], tris[:, [2, 0]]], 1)
    unique, count = np.unique(edges, axis=0, return_counts=True)
    return np.unique(unique[count == 1].ravel())


def write_shape(f, shape):
    f.write(struct.pack("<i", 0 if shape is None else len(shape)))
    if shape is not None:
        f.write(shape.astype("<f4").tobytes())


def write_string(f, text):
    data = text.encode("utf-8")
    f.write(struct.pack("<i", len(data)))
    f.write(data)


class FEMRESHAPE_OT_export_body(bpy.types.Operator):
    bl_idname = "femreshape.export_body"
    bl_label = "Export body model"
    bl_description = "Writes the .fembody file next to this .blend"

    def execute(self, context):
        scene = context.scene
        name = scene.fem_body_name.strip()
        if not name:
            self.report({"ERROR"}, "Give the body model a name first")
            return {"CANCELLED"}
        if not bpy.data.filepath:
            self.report({"ERROR"}, "Save the .blend first: the file is written next to it")
            return {"CANCELLED"}
        o = bpy.data.objects.get(OBJECT)
        keys = o.data.shape_keys.key_blocks if o is not None and o.data.shape_keys else None
        if keys is None or any(k not in keys for k in (BASIS, BODY, HOME)):
            self.report({"ERROR"}, f"The object {OBJECT} or its shape keys ({BASIS}, {BODY}) are missing")
            return {"CANCELLED"}
        to_blend = np.array(o["fem_field_to_blend"], np.int64)
        if len(o.data.vertices) != int(o["fem_blend_points"]):
            self.report({"ERROR"}, f"The mesh has {len(o.data.vertices)} points, it must keep {int(o['fem_blend_points'])}: "
                                   "points cannot be added, deleted or merged")
            return {"CANCELLED"}
        basis, body = key_points(keys[BASIS]), key_points(keys[BODY])
        move = np.linalg.norm(body - key_points(keys[HOME]), axis=1) * 1000
        if not np.isfinite(body).all():
            self.report({"ERROR"}, "The Body key has broken points")
            return {"CANCELLED"}
        expand = lambda shape: (shape * FLIP)[to_blend]
        bust = expand(key_points(keys[BUST]) - body) if BUST in keys else None
        half = expand(key_points(keys[BUST_HALF]) - body) if BUST_HALF in keys and bust is not None else None
        path = os.path.join(os.path.dirname(bpy.data.filepath), re.sub(r'[<>:"/\\|?*]', "_", name) + ".fembody")
        with open(path, "wb") as f:
            f.write(b"FEMB")
            f.write(struct.pack("<i", 1))
            write_string(f, name)
            write_string(f, scene.fem_body_author.strip())
            f.write(bytes.fromhex(o["fem_template_id"]))
            write_shape(f, expand(body - basis))
            write_shape(f, bust)
            write_shape(f, half)
        edges = open_edge_points(o.data)
        edge_move = float(move[edges].max()) if len(edges) else 0.0
        if move.max() < 0.01:
            self.report({"WARNING"}, f"Wrote {path}, but the Body key is the same as Classic: sculpt with the Body key active")
        elif edge_move > EDGE_MM:
            self.report({"WARNING"}, f"Wrote {path}, but the neck, wrist or ankle edges moved {edge_move:.0f} mm from Classic: "
                                     "gaps can show at the head, hands or boots")
        else:
            self.report({"INFO"}, f"Wrote {path}. Largest change from Classic {move.max():.0f} mm")
        return {"FINISHED"}


class FEMRESHAPE_PT_body(bpy.types.Panel):
    bl_label = "Fem Reshape body model"
    bl_space_type = "VIEW_3D"
    bl_region_type = "UI"
    bl_category = "Fem Body"

    def draw(self, context):
        scene = context.scene
        layout = self.layout
        layout.prop(scene, "fem_body_name", text="Name")
        layout.prop(scene, "fem_body_author", text="Author")
        layout.operator(FEMRESHAPE_OT_export_body.bl_idname, icon="EXPORT")
        layout.label(text="Then move the .fembody file into")
        layout.label(text="the BodyModels folder and restart the game.")


CLASSES = (FEMRESHAPE_OT_export_body, FEMRESHAPE_PT_body)


def register():
    bpy.types.Scene.fem_body_name = bpy.props.StringProperty(name="Name", description="The name in the game's Body model list", maxlen=40)
    bpy.types.Scene.fem_body_author = bpy.props.StringProperty(name="Author", maxlen=40)
    for cls in CLASSES:
        bpy.utils.register_class(cls)


def unregister_old():
    """The same classes from an earlier run of this script, pressing Run a second time."""
    for cls in CLASSES:
        old = getattr(bpy.types, cls.__name__, None)
        if old is not None:
            bpy.utils.unregister_class(old)


unregister_old()
register()
