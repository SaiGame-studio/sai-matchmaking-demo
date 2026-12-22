namespace SaiGame.MatchmakingDemo
{
    /// <summary>One seat of the running match as rebuilt from the action log.</summary>
    public sealed class SeatState
    {
        public const int MaxHp = 100;

        public readonly string Seat;
        public string Team = "";
        public string Name = "";
        public string KilledBy = "";
        public int Hp = MaxHp;
        public bool Left;
        public bool Disconnected;

        public bool IsAlive => this.Hp > 0 && !this.Left;

        public SeatState(string seat) => this.Seat = seat;
    }
}
