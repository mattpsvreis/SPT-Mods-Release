"""EFT's character skeleton: the 58 bones EFT's third-person body, head and clothing meshes are skinned to, in the
game's bind pose (SPT 4.1).  Armature space = world, metres, +x = the character's left, -y = forward, +z = up.

name: (parent, head, tail, the bone's z axis (fixes its roll), connected)
"""
import bpy
from mathutils import Vector

RIG_OBJECT = "Body EFT Armature"

BONES = {
    'Base HumanPelvis': (None, (-4.8e-08, 0.016261185, 0.954838157), (-3.6e-08, -0.061874039, 0.955110788),
        (1.0, 1.58e-07, 2.15e-07), False),
    'Base HumanLThigh1': ('Base HumanPelvis', (0.090905719, -0.004519365, 0.962212801), (0.104346693, -0.231420696, 0.98149538),
        (-0.991054833, -0.068443432, -0.114567906), False),
    'Base HumanLThigh2': ('Base HumanLThigh1', (0.118205138, -0.022090863, 0.73641938), (0.133024037, -0.248893306, 0.755860865),
        (-0.990676463, -0.074506126, -0.114057004), False),
    'Base HumanLCalf': ('Base HumanLThigh2', (0.145504564, -0.039661948, 0.510625422), (0.193316355, -0.488445818, 0.42035985),
        (-0.988175333, -0.078824408, -0.131515294), False),
    'Base HumanLFoot': ('Base HumanLCalf', (0.197412908, 0.055824861, 0.063379906), (0.202893406, 0.012297343, 0.211526126),
        (-0.991567254, -0.12958546, -0.001392215), False),
    'Base HumanLToe': ('Base HumanLFoot', (0.21667102, -0.09106452, 0.019509422), (0.21667099, -0.091064453, 0.17401503),
        (-0.992256522, -0.124204829, -1.36e-07), False),
    'Base HumanRThigh1': ('Base HumanPelvis', (-0.090905786, -0.004519338, 0.962212801), (-0.104354106, -0.231419533, 0.98149544),
        (-0.991052389, 0.068475865, 0.114569545), False),
    'Base HumanRThigh2': ('Base HumanRThigh1', (-0.118206173, -0.022089878, 0.736420095), (-0.133037806, -0.248892277, 0.755862355),
        (-0.990672052, 0.074562036, 0.114058882), False),
    'Base HumanRCalf': ('Base HumanRThigh2', (-0.145506799, -0.039660007, 0.510625362), (-0.193319216, -0.488439202, 0.42034018),
        (-0.988230944, 0.07892289, 0.131037518), False),
    'Base HumanRFoot': ('Base HumanRCalf', (-0.197188988, 0.055827737, 0.063354515), (-0.202664182, 0.012341022, 0.211513072),
        (-0.991337657, 0.131323844, 0.001910567), False),
    'Base HumanRToe': ('Base HumanRFoot', (-0.216728881, -0.091036953, 0.019525358), (-0.216728985, -0.091037385, 0.174031138),
        (-0.992256641, 0.124204874, -3.88e-07), False),
    'Base HumanSpine1': ('Base HumanPelvis', (-5.6e-08, 0.020036073, 1.002010822), (-0.000127422, -0.139753982, 1.031053066),
        (0.999999702, -0.000768987, 0.000154581), False),
    'Base HumanSpine2': ('Base HumanSpine1', (-2.423e-06, 0.049078278, 1.161800981), (0.00429747, -0.13266623, 1.201748013),
        (0.999668837, 0.024996245, 0.006119647), False),
    'Base HumanSpine3': ('Base HumanSpine2', (-0.002112985, 0.088985838, 1.343592763), (-0.004740613, -0.11925631, 1.310396433),
        (0.99989897, -0.011227863, -0.008713227), False),
    'Base HumanNeck': ('Base HumanSpine3', (-0.000682719, 0.059650298, 1.550967693), (-0.001079128, -0.047459703, 1.513120532),
        (0.999993742, -0.003129589, -0.001616939), False),
    'Base HumanHead': ('Base HumanNeck', (-0.000627972, 0.021802548, 1.658078194), (-0.000633512, -0.091798142, 1.658078194),
        (0.99999994, -4.8773e-05, -2.82e-07), False),
    'Base HumanLCollarbone': ('Base HumanSpine3', (0.049317852, -0.004609807, 1.526668429), (0.105270654, -0.125616148, 1.53072834),
        (-0.333667845, -0.185297742, -0.924300134), False),
    'Base HumanLUpperarm': ('Base HumanLCollarbone', (0.161922395, 0.045737166, 1.475922704), (0.021629721, -0.145352855, 1.654047251),
        (-0.652645469, -0.201633766, -0.730340958), False),
    'Base HumanLForearm1': ('Base HumanLUpperarm', (0.3373954, -0.172981322, 1.379500866), (0.275288075, -0.183530778, 1.434536457),
        (-0.641863286, -0.147207707, -0.752556622), False),
    'Base HumanLForearm2': ('Base HumanLForearm1', (0.353434384, -0.255046368, 1.381868124), (0.293560952, -0.265085906, 1.439417601),
        (-0.671512306, -0.152233467, -0.725187004), False),
    'Base HumanLForearm3': ('Base HumanLForearm2', (0.369474083, -0.337111503, 1.38423562), (0.313202411, -0.346339643, 1.445437908),
        (-0.714626849, -0.159432396, -0.681094527), False),
    'Base HumanLPalm': ('Base HumanLForearm3', (0.385516495, -0.419174701, 1.386612892), (0.460750222, -0.409497559, 1.449888706),
        (-0.640997589, -0.031212861, 0.766908169), False),
    'Base HumanLDigit11': ('Base HumanLPalm', (0.347884685, -0.463526696, 1.405565143), (0.333817214, -0.450363964, 1.440358043),
        (-0.763057709, 0.438818932, -0.474532127), False),
    'Base HumanLDigit12': ('Base HumanLDigit11', (0.32637006, -0.496750683, 1.40943563), (0.310849369, -0.489867389, 1.442616701),
        (-0.772359729, 0.444713026, -0.453531265), False),
    'Base HumanLDigit13': ('Base HumanLDigit12', (0.308492362, -0.529417574, 1.407848954), (0.287584037, -0.532700717, 1.438529849),
        (-0.772768795, 0.412336648, -0.482500494), False),
    'Base HumanLDigit21': ('Base HumanLPalm', (0.372667313, -0.525048494, 1.418576002), (0.413202256, -0.540415168, 1.454365611),
        (-0.67479068, -0.068579711, 0.734816015), False),
    'Base HumanLDigit22': ('Base HumanLDigit21', (0.363829464, -0.578984439, 1.405426145), (0.379118621, -0.597918451, 1.417463064),
        (-0.668257117, -0.068697624, 0.740751803), False),
    'Base HumanLDigit23': ('Base HumanLDigit22', (0.350630671, -0.598353326, 1.391722798), (0.359619617, -0.623236656, 1.397818685),
        (-0.682381511, -0.068208948, 0.727807105), False),
    'Base HumanLDigit31': ('Base HumanLPalm', (0.39910388, -0.525220394, 1.405230761), (0.442870528, -0.546177864, 1.438379169),
        (-0.634228528, -0.115282066, 0.764502823), False),
    'Base HumanLDigit32': ('Base HumanLDigit31', (0.386902869, -0.579703689, 1.386893272), (0.406371951, -0.603936791, 1.39937973),
        (-0.66448772, -0.157441154, 0.730526268), False),
    'Base HumanLDigit33': ('Base HumanLDigit32', (0.371165872, -0.602223039, 1.367724895), (0.380232275, -0.634412169, 1.369689345),
        (-0.670874476, -0.144570276, 0.727342606), False),
    'Base HumanLDigit41': ('Base HumanLPalm', (0.413505256, -0.522282124, 1.384601474), (0.453159183, -0.539416134, 1.410964489),
        (-0.610343754, -0.262717932, 0.747301817), False),
    'Base HumanLDigit42': ('Base HumanLDigit41', (0.40762645, -0.568005741, 1.363725543), (0.425307184, -0.591871381, 1.368186951),
        (-0.60766989, -0.313805461, 0.729564011), False),
    'Base HumanLDigit43': ('Base HumanLDigit42', (0.391614407, -0.583615601, 1.343674898), (0.404926151, -0.610517025, 1.342582703),
        (-0.614942431, -0.333310068, 0.714668036), False),
    'Base HumanLDigit51': ('Base HumanLPalm', (0.42128244, -0.515935838, 1.362192512), (0.45528543, -0.530921578, 1.377431631),
        (-0.514285088, -0.390410006, 0.763604105), False),
    'Base HumanLDigit52': ('Base HumanLDigit51', (0.415788323, -0.549737632, 1.341210127), (0.427763164, -0.565467954, 1.340437531),
        (-0.55175072, -0.454374433, 0.699367821), False),
    'Base HumanLDigit53': ('Base HumanLDigit52', (0.404435784, -0.557686508, 1.327090144), (0.413291425, -0.574974775, 1.323331237),
        (-0.546022117, -0.435321927, 0.715789795), False),
    'Base HumanRCollarbone': ('Base HumanSpine3', (-0.050683025, -0.00460679, 1.526668787), (-0.048909221, -0.134903848, 1.555113435),
        (-0.297389269, 0.199767336, 0.933623493), False),
    'Base HumanRUpperarm': ('Base HumanRCollarbone', (-0.163281903, 0.04575412, 1.475925922), (-0.016161561, -0.147593081, 1.645882368),
        (-0.627727389, 0.186652347, 0.75572437), False),
    'Base HumanRForearm1': ('Base HumanRUpperarm', (-0.341124803, -0.17211093, 1.382013917), (-0.277074128, -0.183100507, 1.434686542),
        (-0.616078377, 0.1315891, 0.77661556), False),
    'Base HumanRForearm2': ('Base HumanRForearm1', (-0.356589437, -0.25430432, 1.383674741), (-0.295153439, -0.26474005, 1.439481974),
        (-0.653026819, 0.13788785, 0.744676352), False),
    'Base HumanRForearm3': ('Base HumanRForearm2', (-0.372054845, -0.336497992, 1.385335565), (-0.315344632, -0.345947951, 1.446101308),
        (-0.711500406, 0.147708565, 0.686985672), False),
    'Base HumanRPalm': ('Base HumanRForearm3', (-0.387523383, -0.418691784, 1.38698709), (-0.462756157, -0.409007639, 1.450263262),
        (-0.640996873, 0.031276613, -0.766906083), False),
    'Base HumanRDigit11': ('Base HumanRPalm', (-0.349895328, -0.463047534, 1.405939698), (-0.335826546, -0.449886203, 1.440732002),
        (-0.763096929, -0.4387438, 0.474538445), False),
    'Base HumanRDigit12': ('Base HumanRDigit11', (-0.328384787, -0.496273637, 1.409809828), (-0.312863499, -0.489391655, 1.442990661),
        (-0.772402108, -0.444636136, 0.453534305), False),
    'Base HumanRDigit13': ('Base HumanRDigit12', (-0.310510159, -0.528942049, 1.408223987), (-0.289602309, -0.532226861, 1.438904881),
        (-0.772808611, -0.412261158, 0.482500792), False),
    'Base HumanRDigit21': ('Base HumanRPalm', (-0.374684036, -0.524566889, 1.4189502), (-0.41522038, -0.539929807, 1.454739809),
        (-0.674785376, 0.068646081, -0.734814703), False),
    'Base HumanRDigit22': ('Base HumanRDigit21', (-0.36585176, -0.578503728, 1.405800343), (-0.381142586, -0.59743619, 1.417837262),
        (-0.668257952, 0.068767175, -0.740744591), False),
    'Base HumanRDigit23': ('Base HumanRDigit22', (-0.352654904, -0.597873986, 1.392097354), (-0.361646295, -0.622756362, 1.398193121),
        (-0.682367384, 0.068274863, -0.727814019), False),
    'Base HumanRDigit31': ('Base HumanRPalm', (-0.401120901, -0.524736226, 1.405605316), (-0.444889575, -0.545689821, 1.438753963),
        (-0.634221554, 0.115347482, -0.764498532), False),
    'Base HumanRDigit32': ('Base HumanRDigit31', (-0.388925284, -0.579220831, 1.38726747), (-0.408396661, -0.603452146, 1.399754047),
        (-0.664480627, 0.157510281, -0.730517566), False),
    'Base HumanRDigit33': ('Base HumanRDigit32', (-0.373190284, -0.601741731, 1.368099213), (-0.382259846, -0.633930087, 1.370063663),
        (-0.670868695, 0.144638002, -0.727334082), False),
    'Base HumanRDigit41': ('Base HumanRPalm', (-0.415522099, -0.521796584, 1.384975553), (-0.455177307, -0.53892678, 1.411338449),
        (-0.610321164, 0.262779027, -0.747298717), False),
    'Base HumanRDigit42': ('Base HumanRDigit41', (-0.409648925, -0.567520738, 1.364099979), (-0.427332312, -0.591385245, 1.368561506),
        (-0.607643783, 0.313865423, -0.729559898), False),
    'Base HumanRDigit43': ('Base HumanRDigit42', (-0.393637776, -0.583132207, 1.344048858), (-0.406952381, -0.610032916, 1.342956543),
        (-0.614906073, 0.333369285, -0.714671671), False),
    'Base HumanRDigit51': ('Base HumanRPalm', (-0.423298568, -0.515449584, 1.362566948), (-0.457303286, -0.530432463, 1.377806187),
        (-0.514249802, 0.390459538, -0.763602138), False),
    'Base HumanRDigit52': ('Base HumanRDigit51', (-0.417808086, -0.549252093, 1.341583967), (-0.429784149, -0.564980805, 1.340811372),
        (-0.551705062, 0.454428762, -0.699368), False),
    'Base HumanRDigit53': ('Base HumanRDigit52', (-0.406456649, -0.557201743, 1.327464342), (-0.415313721, -0.574488699, 1.323705435),
        (-0.545965791, 0.435373515, -0.715800941), False),
}


def build_armature(name=RIG_OBJECT, collection=None):
    """A new armature object with BONES, linked to `collection` (default: the scene's).  Returns it."""
    arm = bpy.data.armatures.new(name)
    ob = bpy.data.objects.new(name, arm)
    (collection or bpy.context.scene.collection).objects.link(ob)
    prev = bpy.context.view_layer.objects.active
    if bpy.context.object and bpy.context.object.mode != "OBJECT":
        bpy.ops.object.mode_set(mode="OBJECT")
    bpy.context.view_layer.objects.active = ob
    bpy.ops.object.mode_set(mode="EDIT")
    try:
        eb = {}
        for n, (_, head, tail, zaxis, _) in BONES.items():
            b = arm.edit_bones.new(n)
            b.head, b.tail = head, tail
            b.align_roll(Vector(zaxis))
            eb[n] = b
        for n, (parent, _, _, _, connect) in BONES.items():
            if parent:
                eb[n].parent = eb[parent]
                eb[n].use_connect = connect
    finally:
        bpy.ops.object.mode_set(mode="OBJECT")
    if prev is not None and prev.name in bpy.context.view_layer.objects:
        bpy.context.view_layer.objects.active = prev
    return ob


def table_error(arm_ob):
    """(largest bone-head distance from BONES in metres, [missing / extra / re-parented bones])."""
    worst, odd = 0.0, []
    bones = arm_ob.data.bones
    W = arm_ob.matrix_world
    for n, (parent, head, _, _, _) in BONES.items():
        b = bones.get(n)
        if b is None:
            odd.append(f"no {n}")
            continue
        worst = max(worst, (W @ b.head_local - Vector(head)).length)
        if (b.parent.name if b.parent else None) != parent:
            odd.append(f"{n} parent {b.parent.name if b.parent else None}")
    odd += [f"extra {b.name}" for b in bones if b.name not in BONES]
    return worst, odd
