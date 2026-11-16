// Physics module of Complicated Characters Core (moved from the Character Physics plugin 0.2.11 in CCC 0.2.0).
// What another mod may ask the Physics module (Fem Reshape's gear fit samples a swinging body at rest). By reflection:
// ComplicatedCharactersCore.Physics.PhysicsApi in CCC (com.trappuss.complicatedcharacterscore), the same as
// CharacterPhysics.PhysicsApi in the old Character Physics plugin (com.sptcharacter.physics); refuse an ApiVersion you
// don't know. While the old plugin is installed CCC's module is off and answers nothing: ask the old plugin's then.
// A renderer the plugin set up has some of its bones (SkinnedMeshRenderer.bones) pointed at "skin" slots under the swinging
// physics bones. Each slot carries the bind pose of a body bone: at rest it is exactly where that bone is.
using UnityEngine;
using CharacterPhysics;

namespace ComplicatedCharactersCore.Physics
{
    public static class PhysicsApi
    {
        public const int ApiVersion = 1;

        /// <summary>The body bone a physics skin slot stands in for (its bind pose is that bone's); null for any other transform.</summary>
        public static Transform LogicalBone(Transform t) => t != null && PhysicsRig.SlotOf.TryGetValue(t, out var b) ? b : null;

        /// <summary>
        /// Where a physics skin slot would be without the swing: its body bone now. For any other transform its own pose, and false.
        /// </summary>
        public static bool RestPose(Transform t, out Vector3 position, out Quaternion rotation)
        {
            var b = LogicalBone(t);
            var at = b != null ? b : t;
            position = at != null ? at.position : Vector3.zero;
            rotation = at != null ? at.rotation : Quaternion.identity;
            return b != null;
        }
    }
}
