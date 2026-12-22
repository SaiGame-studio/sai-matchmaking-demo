using UnityEngine;

namespace SaiGame.MatchmakingDemo
{
    /// <summary>A 3D stand-in for one seat of the match.</summary>
    public sealed class DummyPlayer : MonoBehaviour
    {
        private const float FlashSeconds = 0.18f;
        private const float FallSpeed = 6f;

        private static readonly Color[] SeatColors =
        {
            new Color(0.24f, 0.60f, 0.98f), new Color(0.98f, 0.55f, 0.22f), new Color(0.42f, 0.80f, 0.45f), new Color(0.80f, 0.48f, 0.95f),
            new Color(0.98f, 0.82f, 0.30f), new Color(0.30f, 0.82f, 0.82f), new Color(0.95f, 0.45f, 0.62f), new Color(0.68f, 0.72f, 0.80f),
        };
        private static readonly Color Gone = new Color(0.30f, 0.32f, 0.36f);

        [SerializeField] private Renderer[] renderers;
        [SerializeField] private Transform body;
        [SerializeField] private Transform nameplateAnchor;

        private int lastHp = SeatState.MaxHp;
        private float flashUntil;
        private Color color;

        public SeatState State { get; private set; }
        public Vector3 NameplatePosition => this.nameplateAnchor.position;

        public void Setup(SeatState state)
        {
            this.State = state;
            this.lastHp = state.Hp;
            this.color = SeatColors[(state.Seat[0] - 'A' + SeatColors.Length) % SeatColors.Length];
            this.name = "Player " + state.Seat;
        }

        private void Update()
        {
            if (this.State == null) return;
            if (this.State.Hp < this.lastHp) this.flashUntil = Time.time + FlashSeconds;
            this.lastHp = this.State.Hp;
            Color shown = !this.State.IsAlive ? Gone : Time.time < this.flashUntil ? Color.white : this.State.Disconnected ? Color.Lerp(this.color, Gone, 0.6f) : this.color;
            foreach (Renderer part in this.renderers) part.material.color = shown;
            Quaternion pose = this.State.IsAlive ? Quaternion.identity : Quaternion.Euler(-90f, 0f, 0f);
            this.body.localRotation = Quaternion.Slerp(this.body.localRotation, pose, Time.deltaTime * FallSpeed);
        }
    }
}
