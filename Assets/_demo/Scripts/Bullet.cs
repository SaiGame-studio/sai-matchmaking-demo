using System;
using UnityEngine;

namespace SaiGame.MatchmakingDemo
{
    /// <summary>One shot on its way to a player: a glowing round with a trail. For show only; the damage is already in the log.</summary>
    public sealed class Bullet : MonoBehaviour
    {
        private const float Speed = 20f;
        private const float RoundSize = 0.22f;
        private const float TrailSeconds = 0.35f;

        private Vector3 target;
        private float delay;
        private bool landed;
        private Action onLanded;
        private Renderer round;
        private TrailRenderer trail;

        public static void Fire(Vector3 from, Vector3 to, Color color, Material material, float delay, Action onLanded)
        {
            GameObject shot = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            shot.name = "Bullet";
            // Disabled at once: Destroy waits for the end of the frame and clicks raycast against colliders.
            Collider hitbox = shot.GetComponent<Collider>();
            hitbox.enabled = false;
            Destroy(hitbox);
            shot.transform.position = from;
            shot.transform.localScale = Vector3.one * RoundSize;

            var bullet = shot.AddComponent<Bullet>();
            bullet.target = to;
            bullet.delay = delay;
            bullet.onLanded = onLanded;
            bullet.round = shot.GetComponent<Renderer>();
            bullet.round.sharedMaterial = material;
            bullet.round.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            bullet.round.enabled = false;

            TrailRenderer trail = bullet.trail = shot.AddComponent<TrailRenderer>();
            trail.sharedMaterial = material;
            trail.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            trail.time = TrailSeconds;
            trail.minVertexDistance = 0.1f;
            trail.startWidth = 0.16f;
            trail.endWidth = 0.03f;
            trail.startColor = Color.Lerp(color, Color.white, 0.5f);
            trail.endColor = new Color(color.r, color.g, color.b, 0f);
            trail.emitting = false;
        }

        private void Update()
        {
            if (this.landed) return;
            if (this.delay > 0f)
            {
                this.delay -= Time.deltaTime;
                return;
            }
            this.round.enabled = true;
            this.trail.emitting = true;
            this.transform.position = Vector3.MoveTowards(this.transform.position, this.target, Speed * Time.deltaTime);
            if (this.transform.position != this.target) return;
            this.landed = true;
            this.round.enabled = false;
            Destroy(this.gameObject, TrailSeconds);
            this.onLanded?.Invoke();
        }
    }
}
