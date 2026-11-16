using UnityEngine;

namespace FemReshapeEverything
{
    /// <summary>
    /// One breast's jiggle: a point on a damped spring that follows the breast's tip as the body moves. Only changes in
    /// speed move it off the tip (steps, landing, turning, stopping), steady walking or running does not. The spring is
    /// stepped in small fixed steps, so it behaves the same at any frame rate.
    /// </summary>
    internal sealed class BustSpring
    {
        private const float Step = 1f / 120f;
        // Farther than this in one frame is a teleport (spawn, a pooled body reused), and a frame longer than this a
        // hitch (loading): start again at rest.
        private const float MaxJump = 1f;
        private const float MaxFrame = 0.25f;

        private Vector3 _position;
        private Vector3 _velocity;
        private Vector3 _target;
        private Vector3 _targetVelocity;
        private bool _started;

        /// <summary>Why the last Update started the spring again mid-motion, if it did; the caller clears it.</summary>
        public string Restarted;

        public void Reset()
        {
            _started = false;
        }

        /// <summary>Moves the spring on by dt toward the tip's new place; returns how far it is from the tip (world space).</summary>
        public Vector3 Update(Vector3 target, float dt, float frequency, float damping)
        {
            // A bone that is not a number (a broken pose from elsewhere) would never wash out of the spring: start again.
            if (!Finite(target) || !Finite(_position) || !Finite(_velocity))
            {
                _started = false;
                if (!Finite(target))
                {
                    return Vector3.zero;
                }
            }
            if (!_started)
            {
                _started = true;
                _position = _target = target;
                _velocity = _targetVelocity = Vector3.zero;
                return Vector3.zero;
            }
            bool jump = (target - _target).sqrMagnitude > MaxJump * MaxJump;
            if (jump || dt > MaxFrame)
            {
                // Carried over where it was, moving with the body, so the bust neither snaps back nor lurches.
                Restarted = jump ? "teleport" : $"{dt:0.00} s frame";
                _position = target + (_position - _target);
                _target = target;
                // Its speed from before the jump or hitch no longer fits the body: start still, so it does not lurch.
                _velocity = _targetVelocity = Vector3.zero;
                return _position - target;
            }
            if (dt <= 0f)
            {
                return _position - _target;
            }
            float omega = 2f * Mathf.PI * frequency;
            float k = omega * omega;
            float c = 2f * damping * omega;
            int steps = Mathf.CeilToInt(dt / Step);
            float h = dt / steps;
            Vector3 from = _target;
            Vector3 targetVelocity = _targetVelocity = (target - from) / dt;
            for (int i = 0; i < steps; i++)
            {
                // The tip where this step starts, so the spring is not a step behind it.
                Vector3 t = Vector3.LerpUnclamped(from, target, (float)i / steps);
                // Damped against the tip's own speed, so moving at a steady speed leaves no lag.
                Vector3 accel = k * (t - _position) - c * (_velocity - targetVelocity);
                _velocity += accel * h;
                _position += _velocity * h;
            }
            _target = target;
            return _position - target;
        }

        private static bool Finite(Vector3 v) => !(float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z)
            || float.IsInfinity(v.x) || float.IsInfinity(v.y) || float.IsInfinity(v.z));
    }
}
