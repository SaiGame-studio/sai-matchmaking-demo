using System;
using System.Collections.Generic;
using System.Linq;
using SaiGame.Services;

namespace SaiGame.MatchmakingDemo
{
    /// <summary>
    /// Last player standing, rebuilt from the server's ordered action log. The server only orders
    /// actions, so every client replays the same log and reaches the same HP, kills and winner.
    /// </summary>
    public sealed class MatchSimulation
    {
        public const string JoinAction = "join";
        public const string HitAction = "hit";
        public const int HitDamage = 25;

        public readonly string MatchId;
        public readonly string MySeat;
        public readonly List<SeatState> Seats = new List<SeatState>();
        /// <summary>Event contents such as "A kill B", in log order.</summary>
        public readonly List<string> Kills = new List<string>();

        public long LastSeq { get; private set; }
        public long NextSeq { get; private set; }
        public string ServerState { get; private set; } = "in_progress";
        public string TeamSetup { get; private set; }
        public string[] FinishSeats { get; private set; } = Array.Empty<string>();
        public string Winners { get; private set; } = "";
        public string Losers { get; private set; } = "";
        public bool IsOver { get; private set; }
        public bool IsClosed => this.ServerState != "in_progress";

        // How far the owner of this copy has reported to the server.
        public int ReportedKills;
        public bool ResultReported;
        public bool JoinSent;
        public bool FinishSending;

        /// <summary>
        /// True while this seat has no standing finish vote. The server drops earlier votes when a new
        /// action is added to the log, so a seat may have to vote more than once.
        /// </summary>
        public bool NeedsMyVote => !this.IsClosed && !this.FinishSending && Array.IndexOf(this.FinishSeats, this.MySeat) < 0;
        /// <summary>No more actions once the match is decided or a vote stands: an action would cancel the votes.</summary>
        public bool IsEnding => this.IsOver || this.FinishSeats.Length > 0;

        public event Action Changed;
        /// <summary>Shooter and target of a new hit. Silent for the old log a client replays when it opens or rejoins a match.</summary>
        public event Action<SeatState, SeatState> HitLanded;

        private bool caughtUp;

        public MatchSimulation(string matchId, string mySeat, string myTeam, string teamSetup, int playerCount)
        {
            this.MatchId = matchId;
            this.MySeat = mySeat ?? "";
            this.TeamSetup = teamSetup;
            this.AddSeats(playerCount);
            if (this.MySeat.Length > 0) this.Seat(this.MySeat).Team = myTeam ?? "";
        }

        public SeatState Find(string seat) => this.Seats.FirstOrDefault(s => s.Seat == seat);

        public void Apply(MatchActionLogResponse page)
        {
            if (page == null || page.match_id != this.MatchId) return;
            if (!string.IsNullOrEmpty(page.state)) this.ServerState = page.state;
            if (!string.IsNullOrEmpty(page.team_setup)) this.TeamSetup = page.team_setup;
            if (page.next_seq > this.NextSeq) this.NextSeq = page.next_seq;
            this.FinishSeats = page.finish_seats ?? Array.Empty<string>();
            this.AddSeats(page.player_count);

            if (page.actions != null)
            {
                foreach (MatchAction action in page.actions)
                {
                    if (action.seq <= this.LastSeq) continue;
                    this.LastSeq = action.seq;
                    this.ApplyAction(action);
                }
            }
            if (page.left_seats != null)
                foreach (string seat in page.left_seats) this.Seat(seat).Left = true;
            foreach (SeatState seat in this.Seats)
                seat.Disconnected = page.disconnected_seats != null && Array.IndexOf(page.disconnected_seats, seat.Seat) >= 0;
            // Judge only once the whole log is replayed, or a rejoining client could decide too early.
            if (!page.has_more)
            {
                this.Judge();
                this.caughtUp = true;
            }
            this.Changed?.Invoke();
        }

        private void ApplyAction(MatchAction action)
        {
            if (string.IsNullOrEmpty(action.seat)) return;
            SeatState actor = this.Seat(action.seat);
            if (!string.IsNullOrEmpty(action.team)) actor.Team = action.team;
            if (action.action == JoinAction)
            {
                actor.Name = action.public_data;
                return;
            }
            if (action.action != HitAction || this.IsOver || actor.Hp <= 0) return;

            SeatState target = this.Find(action.public_data);
            if (target == null || target == actor || !target.IsAlive) return;
            target.Hp = Math.Max(0, target.Hp - HitDamage);
            if (this.caughtUp) this.HitLanded?.Invoke(actor, target);
            if (target.Hp > 0) return;
            target.KilledBy = actor.Seat;
            this.Kills.Add($"{actor.Seat} kill {target.Seat}");
            this.Judge();
        }

        /// <summary>Last player standing; in a versus match of teams, the last team standing.</summary>
        private void Judge()
        {
            if (this.IsOver || this.Seats.Count < 2) return;
            List<SeatState> alive = this.Seats.Where(s => s.IsAlive).ToList();
            if (alive.Count == 0) return;

            bool teams = this.TeamSetup != "coop" && this.TeamSetup != "neutral" && alive.All(s => s.Team.Length > 0)
                && this.Seats.Select(s => s.Team).Where(t => t.Length > 0).Distinct().Count() > 1;
            string team = alive[0].Team;
            if (alive.Count > 1 && !(teams && alive.All(s => s.Team == team))) return;

            bool teamWin = teams && team.Length > 0;
            bool Won(SeatState s) => s == alive[0] || (teamWin && s.Team == team);
            this.Winners = string.Concat(this.Seats.Where(Won).Select(s => s.Seat));
            this.Losers = string.Concat(this.Seats.Where(s => !Won(s)).Select(s => s.Seat));
            this.IsOver = true;
        }

        private SeatState Seat(string seat)
        {
            SeatState found = this.Find(seat);
            if (found != null) return found;
            found = new SeatState(seat);
            this.Seats.Add(found);
            this.Seats.Sort((a, b) => a.Seat.Length != b.Seat.Length
                ? a.Seat.Length.CompareTo(b.Seat.Length)
                : string.CompareOrdinal(a.Seat, b.Seat));
            return found;
        }

        // Seats are dealt as letters: A, B, C...
        private void AddSeats(int count)
        {
            for (int i = 0; i < count && i < 26; i++) this.Seat(((char)('A' + i)).ToString());
        }
    }
}
