using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SaiGame.Services;
using UnityEngine;

namespace SaiGame.MatchmakingDemo
{
    /// <summary>
    /// Runs the matchmaking API against the production server and checks both what must work and what
    /// must be refused. The lobby runs the solo and bot suites; the bot suite ends by starting a match.
    /// 3-match runs the match suite on the match that is open.
    /// </summary>
    public sealed class MatchmakingTestRunner
    {
        private const string UnknownId = "019f0000-0000-7000-8000-000000000000";
        private const float CallTimeout = 25f;

        private readonly DemoSession session;
        private readonly Matchmaking mm;
        private readonly MatchmakingMode mode;
        private readonly string region;
        private readonly string build;
        private string callError;
        private Coroutine routine;
        private (bool enter, bool finish, bool attack) savedOptions;
        private readonly Dictionary<BotClient, (bool ready, bool accept)> savedBots = new Dictionary<BotClient, (bool, bool)>();

        public readonly List<TestResult> Results = new List<TestResult>();
        public bool Running { get; private set; }
        public event Action Changed;

        private bool IsRoom => this.mode.matching_style == "room";
        private MatchmakingSyncResponse State => this.mm.CurrentState;
        private string PartyId => this.State?.party?.party_id;
        private bool HasParty => !string.IsNullOrEmpty(this.PartyId);
        private bool HasTicket => !string.IsNullOrEmpty(this.State?.ticket_id);
        private bool HasMatch => !string.IsNullOrEmpty(this.State?.match_id);
        private static string MyId => SaiServer.Instance.GamerProgress.CurrentProgress?.id;

        public MatchmakingTestRunner(DemoSession session, MatchmakingMode mode, string region, string build)
        {
            this.session = session;
            this.mm = session.Matchmaking;
            this.mode = mode;
            this.region = region;
            this.build = build;
        }

        public void RunSolo() => this.Run(this.Wrap(this.Solo(), false));
        public void RunBots() => this.Run(this.Wrap(this.WithBots(), true));
        public void RunMatch() => this.Run(this.WrapMatch());

        private void Run(IEnumerator suite)
        {
            if (this.Running) return;
            this.routine = this.session.StartCoroutine(suite);
        }

        public void Stop()
        {
            if (!this.Running) return;
            this.session.StopCoroutine(this.routine);
            this.Restore(false);
            this.Add(TestOutcome.Skip, "Stopped", "Leave the party, pool or match by hand if one is still open.");
        }

        private void Begin()
        {
            this.Results.Clear();
            this.Running = true;
            this.savedOptions = (this.session.AutoEnterMatch, this.session.AutoFinish, this.session.BotsAttack);
            this.session.AutoEnterMatch = this.session.AutoFinish = this.session.BotsAttack = false;
            foreach (BotClient bot in this.session.Bots)
            {
                this.savedBots[bot] = (bot.AutoReady, bot.AutoAccept);
                bot.AutoReady = bot.AutoAccept = false;
            }
            this.mm.StartSync();
        }

        private IEnumerator Wrap(IEnumerator suite, bool endsInMatch)
        {
            this.Begin();
            bool keepMatch = false;
            yield return this.Call(done => this.mm.Sync(_ => done(null), done));
            if (this.callError != null) this.Add(TestOutcome.Fail, "Sync", ApiError.Short(this.callError));
            else if (this.HasParty || this.HasTicket || this.HasMatch)
                this.Add(TestOutcome.Fail, "Start state", "Leave the current party, pool or match first.");
            else
            {
                yield return suite;
                keepMatch = endsInMatch && this.HasMatch && this.State.state == "in_progress";
                if (!keepMatch) yield return this.CleanUp();
            }
            this.Report();
            this.Restore(keepMatch);
        }

        private IEnumerator WrapMatch()
        {
            this.Begin();
            yield return this.Match();
            this.Report();
            this.Restore(true);
        }

        private void Report()
        {
            int failed = this.Results.Count(r => r.Outcome == TestOutcome.Fail);
            this.session.Write(failed == 0 ? DemoLogKind.Ok : DemoLogKind.Error,
                $"Test suite done: {this.Results.Count(r => r.Outcome == TestOutcome.Pass)} passed, {failed} failed, {this.Results.Count(r => r.Outcome == TestOutcome.Skip)} skipped");
        }

        private void Restore(bool keepMatch)
        {
            this.Running = false;
            (this.session.AutoEnterMatch, this.session.AutoFinish, this.session.BotsAttack) = this.savedOptions;
            foreach (KeyValuePair<BotClient, (bool ready, bool accept)> pair in this.savedBots)
            {
                (pair.Key.AutoReady, pair.Key.AutoAccept) = pair.Value;
                pair.Key.Silent = false;
            }
            this.savedBots.Clear();
            if (!keepMatch && this.session.Match != null) this.session.DismissedMatchId = this.session.Match.MatchId;
            this.Changed?.Invoke();
        }

        // ── Solo suite ──────────────────────────────────────────────────────────

        private IEnumerator Solo()
        {
            this.Group("Player code");
            string first = null, again = null, rotated = null;
            yield return this.Ok("Get player code", done => this.mm.GetPlayerCode(c => { first = c; done(null); }, done));
            yield return this.Call(done => this.mm.GetPlayerCode(c => { again = c; done(null); }, done));
            this.Check("The code stays the same", !string.IsNullOrEmpty(first) && first == again);
            yield return this.Ok("Rotate player code", done => this.mm.RotatePlayerCode(c => { rotated = c; done(null); }, done));
            this.Check("Rotating gives a new code", !string.IsNullOrEmpty(rotated) && rotated != first);

            this.Group("Without a party");
            yield return this.Refused("Ready", done => this.mm.SetReady(true, _ => done(null), done));
            yield return this.Refused("Cancel search", done => this.mm.CancelSearch(_ => done(null), done));
            yield return this.Refused("Finish match", done => this.mm.FinishMatch(_ => done(null), done));
            yield return this.Refused("Leave match", done => this.mm.LeaveMatch(_ => done(null), done));
            yield return this.Refused("Send a match event", done => SaiServer.Instance.MatchEvents.SubmitEvent("kill", "A kill B", _ => done(null), done));
            yield return this.Refused("Create a party in an unknown mode", done => this.mm.CreateParty("no_such_mode_xyz", _ => done(null), done));
            yield return this.Refused("Join with a wrong code", done => this.mm.JoinParty("WRONG999", _ => done(null), done));
            yield return this.Refused("Join a room that does not exist", done => this.mm.JoinRoom(UnknownId, _ => done(null), done));
            yield return this.Refused("Accept an invite that does not exist", done => this.mm.AcceptInvite(UnknownId, _ => done(null), done));

            this.Group(this.IsRoom ? "Room" : "Party");
            yield return this.OpenParty(true);
            if (!this.HasParty) yield break;
            yield return this.Ok("Ready", done => this.mm.SetReady(true, _ => done(null), done));
            this.Check("The member list shows ready", this.Ready(MyId));
            yield return this.Ok("Unready", done => this.mm.SetReady(false, _ => done(null), done));
            this.Check("The member list shows not ready", !this.Ready(MyId));
            yield return this.Refused("Use an old roster revision", done => this.session.StartCoroutine(SaiServer.Instance.PutRequest(
                $"/api/v1/player/games/{SaiServer.Instance.GameId}/multiplayer/parties/current/ready",
                JsonUtility.ToJson(new PartyReadyRequest { party_id = this.PartyId, roster_revision = this.State.party.roster_revision + 1000, ready = true }),
                _ => done(null), done)));
            // The server may refuse this or answer OK without doing anything; it must not add a second member.
            yield return this.Call(done => this.mm.AddMemberByCode(rotated, _ => done(null), done));
            this.Check("Inviting yourself adds nobody", this.mm.Members.Count == 1, this.callError == null ? "The server answered OK." : ApiError.Short(this.callError));
            yield return this.Refused("Invite an unknown player code", done => this.mm.AddMemberByCode("WRONG999", _ => done(null), done));
            yield return this.Refused("Kick a player who is not here", done => this.mm.RemoveMember(UnknownId, _ => done(null), done));
            yield return this.Refused("Give the lead to a player who is not here", done => this.mm.TransferLeader(UnknownId, _ => done(null), done));

            if (this.IsRoom) yield return this.SoloRoom();
            else yield return this.SoloPool();

            if (this.HasParty)
            {
                yield return this.Ok("Leave the party", done => this.mm.LeaveParty(_ => done(null), done));
                this.Check("No party after leaving", !this.HasParty);
            }
        }

        private IEnumerator SoloRoom()
        {
            if (this.mode.allow_room_code)
            {
                string before = this.mm.LastInviteCode, after = null;
                yield return this.Ok("Rotate the room code", done => this.mm.RotateInviteCode(c => { after = c; done(null); }, done));
                this.Check("The room code changed", !string.IsNullOrEmpty(after) && after != before);
            }
            else this.Add(TestOutcome.Skip, "Rotate the room code", "Room codes are off in this mode.");

            MatchmakingRoomsResponse rooms = null;
            yield return this.Ok("List rooms", done => this.mm.ListRooms(this.mode.mode_key, r => { rooms = r; done(null); }, done));
            this.Check("The list has this room", rooms?.rooms != null && rooms.rooms.Any(r => r.room_id == this.PartyId));
            yield return this.Ok("Make the room private", done => this.mm.SetRoomPrivate(true, _ => done(null), done));
            this.Check("The room is private", this.State.party.@private);
            yield return this.Ok("Make the room public", done => this.mm.SetRoomPrivate(false, _ => done(null), done));
            this.Check("The room is public", !this.State.party.@private);
            if (this.mode.min_players_to_start > 1)
                yield return this.Refused("Start with too few players", done => this.mm.StartRoom(_ => done(null), done));
            else this.Add(TestOutcome.Skip, "Start with too few players", "This mode can start with one player.");
        }

        private IEnumerator SoloPool()
        {
            yield return this.Ok("Ready for the pool", done => this.mm.SetReady(true, _ => done(null), done));
            yield return this.Refused("Queue in an unknown region", done => this.mm.StartSearch("no-such-region", this.build, _ => done(null), done));
            yield return this.Refused("Queue with an unknown build group", done => this.mm.StartSearch(this.region, "no-such-build", _ => done(null), done));
            if (this.mode.min_party_size > 1)
            {
                yield return this.Refused("Queue a party that is too small", done => this.mm.StartSearch(this.region, this.build, _ => done(null), done));
                yield break;
            }
            yield return this.Ok("Queue in the pool", done => this.mm.StartSearch(this.region, this.build, _ => done(null), done));
            this.Check("There is a ticket", this.HasTicket || this.HasMatch);
            if (this.HasTicket && !this.HasMatch)
            {
                yield return this.Ok("Leave the pool", done => this.mm.CancelSearch(_ => done(null), done));
                this.Check("No ticket after leaving", !this.HasTicket);
            }
            if (this.HasParty) yield return this.Ok("Leave the party before quick play", done => this.mm.LeaveParty(_ => done(null), done));
            string request = MatchmakingRequestId.New();
            yield return this.Ok("Quick play", done => this.mm.QuickPlay(this.mode.mode_key, this.region, this.build, _ => done(null), done, request));
            string ticket = this.State?.ticket_id;
            yield return this.Ok("Send the same quick play again", done => this.mm.QuickPlay(this.mode.mode_key, this.region, this.build, _ => done(null), done, request));
            this.Check("The retry keeps one ticket", !string.IsNullOrEmpty(ticket) && ticket == this.State?.ticket_id);
            if (this.HasTicket && !this.HasMatch) yield return this.Ok("Cancel quick play", done => this.mm.CancelSearch(_ => done(null), done));
        }

        // ── Bot suite ───────────────────────────────────────────────────────────

        private IEnumerator WithBots()
        {
            List<BotClient> bots = this.session.Bots.Where(b => b.Online).ToList();
            if (bots.Count == 0)
            {
                this.Add(TestOutcome.Fail, "Bots", "Add at least one bot first.");
                yield break;
            }
            foreach (BotClient bot in bots)
            {
                yield return this.Call(done => bot.Sync(done));
                if (!bot.HasParty && !bot.HasTicket && !bot.HasMatch) continue;
                this.Add(TestOutcome.Fail, $"{bot.Username} start state", "This bot is still in a party, pool or match.");
                yield break;
            }
            if (this.IsRoom) yield return this.BotRoom(bots);
            else yield return this.BotPool(bots);
        }

        private IEnumerator BotRoom(List<BotClient> bots)
        {
            BotClient bot = bots[0];
            this.Group("Room members");
            yield return this.OpenParty(false);
            if (!this.HasParty) yield break;
            string roomId = this.PartyId;

            yield return this.Ok("A bot joins from the room list", done => bot.JoinRoom(roomId, null, done));
            yield return this.Eventually("The leader sees the bot", () => this.InParty(bot.ProfileId));
            if (this.mode.min_players_to_start <= 2)
                yield return this.Refused("Start while the bot is not ready", done => this.mm.StartRoom(_ => done(null), done));
            yield return this.Refused("A member cannot start the match", done => bot.StartRoom(done));
            yield return this.Ok("Kick the bot", done => this.mm.RemoveMember(bot.ProfileId, _ => done(null), done));
            this.Check("The bot is out", !this.InParty(bot.ProfileId));
            yield return this.Call(done => bot.Sync(done));

            this.Group("Invites");
            yield return this.Call(done => bot.GetPlayerCode(done));
            yield return this.Ok("Invite the bot by player code", done => this.mm.AddMemberByCode(bot.PlayerCode, _ => done(null), done));
            yield return this.Eventually("The bot gets the invite", () => Invited(bot, roomId));
            yield return this.Ok("The bot declines", done => bot.DeclineInvite(roomId, done));
            this.Check("The invite is gone", !Invited(bot, roomId));
            yield return this.Ok("Invite the bot again", done => this.mm.AddMemberByCode(bot.PlayerCode, _ => done(null), done));
            yield return this.Eventually("The bot gets the second invite", () => Invited(bot, roomId));
            yield return this.Ok("The bot accepts", done => bot.AcceptInvite(roomId, done));
            yield return this.Eventually("The bot is in the room", () => this.InParty(bot.ProfileId));

            this.Group("Leader");
            yield return this.Ok("Give the lead to the bot", done => this.mm.TransferLeader(bot.ProfileId, _ => done(null), done));
            this.Check("The bot leads", this.State.party.leader_profile_id == bot.ProfileId);
            yield return this.Refused("The old leader cannot kick", done => this.mm.RemoveMember(bot.ProfileId, _ => done(null), done));
            yield return this.Call(done => bot.Sync(done));
            yield return this.Ok("The bot gives the lead back", done => bot.TransferLeader(MyId, done));
            yield return this.Eventually("The player leads again", () => this.State.party.leader_profile_id == MyId);

            yield return this.Ok("The bot leaves the room", done => bot.LeaveParty(done));
            yield return this.Eventually("The leader sees the bot leave", () => !this.InParty(bot.ProfileId));

            this.Group("Private room");
            yield return this.Ok("Make the room private", done => this.mm.SetRoomPrivate(true, _ => done(null), done));
            yield return this.Refused("Join a private room without its code", done => bot.JoinRoom(roomId, null, done));
            yield return this.Refused("Join a private room with a wrong code", done => bot.JoinRoom(roomId, "WRONG999", done));
            if (this.mode.allow_room_code)
            {
                string code = null;
                yield return this.Ok("Get a fresh room code", done => this.mm.RotateInviteCode(c => { code = c; done(null); }, done));
                yield return this.Ok("Join a private room with its code", done => bot.JoinRoom(roomId, code, done));
            }
            else
            {
                yield return this.Ok("Make the room public", done => this.mm.SetRoomPrivate(false, _ => done(null), done));
                yield return this.Ok("The bot joins again", done => bot.JoinRoom(roomId, null, done));
            }

            this.Group("Start");
            List<BotClient> players = bots.Take(Mathf.Max(1, this.mode.player_count - 1)).ToList();
            if (players.Count + 1 < this.mode.min_players_to_start)
            {
                this.Add(TestOutcome.Skip, "Start the match", $"This mode needs {this.mode.min_players_to_start} players; add more bots.");
                yield break;
            }
            foreach (BotClient other in players.Skip(1))
            {
                string code = null;
                // The last join changed the roster, and rotating the code needs the current revision.
                yield return this.Call(done => this.mm.Sync(_ => done(null), done));
                if (this.mode.allow_room_code) yield return this.Call(done => this.mm.RotateInviteCode(c => { code = c; done(null); }, done));
                yield return this.Ok($"{other.Username} joins", done => other.JoinRoom(roomId, code, done));
            }
            foreach (BotClient other in players)
            {
                yield return this.Call(done => other.Sync(done));
                yield return this.Ok($"{other.Username} is ready", done => other.SetReady(true, done));
            }
            yield return this.Call(done => this.mm.Sync(_ => done(null), done));
            yield return this.Ok("The leader starts the match", done => this.mm.StartRoom(_ => done(null), done));
            yield return this.EnterMatch(players);
        }

        private IEnumerator BotPool(List<BotClient> bots)
        {
            this.Group("Pool");
            int needed = Mathf.Max(2, this.mode.team_count * this.mode.team_size, this.mode.player_count);
            if (this.mode.min_party_size > 1)
            {
                this.Add(TestOutcome.Skip, "Quick play together", $"This mode queues parties of at least {this.mode.min_party_size}; form them by hand.");
                yield break;
            }
            if (bots.Count + 1 < needed)
            {
                this.Add(TestOutcome.Skip, "Quick play together", $"A full match needs {needed} players; add {needed - bots.Count - 1} more bots.");
                yield break;
            }
            List<BotClient> players = bots.Take(needed - 1).ToList();
            yield return this.Ok("The player queues", done => this.mm.QuickPlay(this.mode.mode_key, this.region, this.build, _ => done(null), done));
            foreach (BotClient bot in players)
                yield return this.Ok($"{bot.Username} queues", done => bot.QuickPlay(this.mode.mode_key, this.region, this.build, done));
            yield return this.EnterMatch(players);
        }

        private IEnumerator EnterMatch(List<BotClient> players)
        {
            yield return this.Eventually("The player gets a match", () => this.State?.state == "in_progress" && this.HasMatch, 60f);
            string matchId = this.State?.match_id;
            // A pool that may start below its full size can pair the first players before the rest have queued.
            bool canSplit = !this.IsRoom && this.mode.min_players_to_start < players.Count + 1;
            bool Together() => this.HasMatch && players.All(p => p.State?.match_id == matchId);
            float start = Time.realtimeSinceStartup;
            while (!Together() && Time.realtimeSinceStartup - start < (canSplit ? 15f : 60f)) yield return new WaitForSecondsRealtime(0.2f);
            if (Together() || !canSplit)
            {
                this.Check("The bots get the same match", Together(), $"{Time.realtimeSinceStartup - start:0.0} s");
                yield break;
            }
            List<BotClient> others = players.Where(p => p.State?.match_id != matchId).ToList();
            this.Add(TestOutcome.Skip, "The bots get the same match", $"This mode starts from {this.mode.min_players_to_start} players and the server paired early. Elsewhere: " +
                string.Join(", ", others.Select(p => $"{p.Username} ({(p.HasMatch ? "another match" : p.HasTicket ? "still in the pool" : p.State?.state)})")));
            foreach (BotClient other in others.Where(p => p.HasTicket)) yield return this.Call(done => other.CancelSearch(done));
        }

        // ── Match suite ─────────────────────────────────────────────────────────

        private IEnumerator Match()
        {
            MatchSimulation match = this.session.Match;
            if (match == null || match.IsClosed || this.State?.match_id != match.MatchId)
            {
                this.Add(TestOutcome.Fail, "Match", "There is no open match.");
                yield break;
            }
            List<BotClient> players = this.session.Bots.Where(b => b.Online && b.State?.match_id == match.MatchId).ToList();
            BotClient bot = players.FirstOrDefault(b => match.Find(b.State.seat)?.IsAlive == true);
            this.Group("Seat and actions");
            this.Check("The player has a seat", !string.IsNullOrEmpty(this.State.seat), $"seat {this.State.seat}, team {Ui.Dash(this.State.team)}");
            if (this.State.client_transport != Matchmaking.HttpTransport)
            {
                this.Add(TestOutcome.Skip, "Action log", $"Transport is {this.State.client_transport}, not http.");
                yield break;
            }
            string target = bot?.State.seat ?? "";
            int hpBefore = match.Find(target)?.Hp ?? 0;
            long seqBefore = match.LastSeq;
            yield return this.Ok("Add an action to the log", done => MatchCommands.Append(this.Submit, match, bot != null ? MatchSimulation.HitAction : "test", target, done));
            this.Check("The action comes back in the log", match.LastSeq > seqBefore);
            if (bot != null && match.Find(match.MySeat)?.IsAlive == true && !match.IsOver)
                this.Check("The hit is replayed from the log", match.Find(target).Hp < hpBefore);
            yield return this.Refused("Reuse an old sequence number", done => this.Submit(new MatchActionRequest
            {
                match_id = match.MatchId, command = "append", action = "test", public_data = "",
                seq = 1, request_id = MatchmakingRequestId.New()
            }, _ => done(null), done));

            this.Group("Events");
            MatchEventResponse stored = null;
            yield return this.Ok("Send a match event", done => SaiServer.Instance.MatchEvents.SubmitEvent("test", "demo test event", e => { stored = e; done(null); }, done));
            this.Check("The event lists this seat", stored?.approved_by != null && stored.approved_by.Contains(this.State.seat));
            yield return this.Refused("Send an event with a bad type", done => SaiServer.Instance.MatchEvents.SubmitEvent("Bad Type!", "x", _ => done(null), done));

            this.Group("Lobby calls during a match");
            yield return this.Refused("Start a new party", done => this.mm.CreateParty(this.mode.mode_key, _ => done(null), done));

            this.Group("Disconnect (about 30 seconds)");
            if (bot == null) this.Add(TestOutcome.Skip, "A silent bot is marked disconnected", "No bot plays in this match.");
            else
            {
                bot.Silent = true;
                yield return this.Eventually("A silent bot is marked disconnected", () => match.Find(target)?.Disconnected == true, 60f);
                bot.Silent = false;
                yield return this.Eventually("The bot reconnects", () => match.Find(target)?.Disconnected == false && match.Find(target)?.Left == false, 20f);
            }

            this.Group("End of the match");
            yield return this.Ok("The player votes to finish", done => MatchCommands.Finish(this.Submit, match, done));
            if (players.Count > 0)
                this.Check("The match waits for the other seats", !match.IsClosed && match.FinishSeats.Contains(match.MySeat), "confirmed: " + string.Join(", ", match.FinishSeats));
            foreach (BotClient other in players)
                yield return this.Ok($"{other.Username} votes to finish", done => other.Finish(done));
            yield return this.Eventually("The match is closed", () => this.State?.match_id != match.MatchId || this.State.state != "in_progress", 30f);
        }

        private void Submit(MatchActionRequest request, Action<MatchActionLogResponse> onSuccess, Action<string> onError) =>
            this.mm.SubmitAction(request, onSuccess, onError);

        // ── Helpers ─────────────────────────────────────────────────────────────

        private IEnumerator OpenParty(bool retry)
        {
            string request = MatchmakingRequestId.New();
            string created = null, repeated = null;
            yield return this.Ok(this.IsRoom ? "Create a room" : "Create a party",
                done => this.mm.CreateParty(this.mode.mode_key, r => { created = r.party?.party_id; done(null); }, done, request));
            if (retry)
            {
                yield return this.Call(done => this.mm.CreateParty(this.mode.mode_key, r => { repeated = r.party?.party_id; done(null); }, done, request));
                this.Check("The same request ID does not create a second one", created != null && created == repeated, ApiErrorOrEmpty(this.callError));
            }
            yield return this.Call(done => this.mm.Sync(_ => done(null), done));
            this.Check("Sync shows it", this.HasParty && this.PartyId == created);
        }

        private IEnumerator CleanUp()
        {
            foreach (BotClient bot in this.savedBots.Keys.Where(b => b.Online).ToList())
            {
                yield return this.Call(done => bot.Sync(done));
                if (bot.HasMatch) yield return this.Call(done => bot.LeaveMatch(done));
                if (bot.HasTicket) yield return this.Call(done => bot.CancelSearch(done));
                if (bot.HasParty) yield return this.Call(done => bot.LeaveParty(done));
            }
            yield return this.Call(done => this.mm.Sync(_ => done(null), done));
            if (this.HasMatch && this.State.state == "in_progress") yield return this.Call(done => this.mm.LeaveMatch(_ => done(null), done));
            if (this.HasTicket) yield return this.Call(done => this.mm.CancelSearch(_ => done(null), done));
            yield return this.Call(done => this.mm.Sync(_ => done(null), done));
            if (this.HasParty) yield return this.Call(done => this.mm.LeaveParty(_ => done(null), done));
        }

        private bool InParty(string profileId) => this.HasParty && this.mm.Members.Any(m => m.profile_id == profileId);
        private bool Ready(string profileId) => this.mm.Members.Any(m => m.profile_id == profileId && m.IsReady);
        private static bool Invited(BotClient bot, string partyId) => bot.State?.invites != null && bot.State.invites.Any(i => i?.party_id == partyId);
        private static string ApiErrorOrEmpty(string error) => error == null ? "" : ApiError.Short(error);

        private IEnumerator Call(Action<Action<string>> start)
        {
            bool done = false;
            this.callError = null;
            start(error =>
            {
                if (done) return;
                this.callError = error;
                done = true;
            });
            float deadline = Time.realtimeSinceStartup + CallTimeout;
            while (!done && Time.realtimeSinceStartup < deadline) yield return null;
            if (done) yield break;
            done = true;
            this.callError = "No answer in time.";
        }

        private IEnumerator Ok(string name, Action<Action<string>> start)
        {
            yield return this.Call(start);
            this.Check(name, this.callError == null, ApiErrorOrEmpty(this.callError));
        }

        /// <summary>Passes when the SDK or the server refuses the call. An outage or a server crash is not a refusal.</summary>
        private IEnumerator Refused(string name, Action<Action<string>> start)
        {
            yield return this.Call(start);
            int status = ApiError.Status(this.callError);
            bool refused = this.callError != null && this.callError != "No answer in time." && (status == -1 || (status >= 400 && status < 500));
            this.Check(name + " (must be refused)", refused, this.callError == null ? "It was accepted." : ApiError.Short(this.callError));
        }

        private IEnumerator Eventually(string name, Func<bool> condition, float timeout = 25f)
        {
            float start = Time.realtimeSinceStartup;
            while (!condition() && Time.realtimeSinceStartup - start < timeout) yield return new WaitForSecondsRealtime(0.2f);
            this.Check(name, condition(), $"{Time.realtimeSinceStartup - start:0.0} s");
        }

        private void Group(string name) => this.Add(TestOutcome.Group, name);
        private void Check(string name, bool ok, string detail = "") => this.Add(ok ? TestOutcome.Pass : TestOutcome.Fail, name, detail);

        private void Add(TestOutcome outcome, string name, string detail = "")
        {
            this.Results.Add(new TestResult(outcome, name, detail));
            this.Changed?.Invoke();
        }
    }
}
