using System;
using System.Collections.Generic;
using SaiGame.Services;
using UnityEngine;

namespace SaiGame.MatchmakingDemo
{
    /// <summary>
    /// Lives across the three scenes: the log, the bots, the options and the replay of the current
    /// match. The replay must start before 3-match loads, because sync delivers each action page once.
    /// </summary>
    public sealed class DemoSession : MonoBehaviour
    {
        public delegate void EventSender(string matchId, string type, string content, Action<string> done);

        public const string KillEventType = "kill";
        private const int MaxLog = 300;

        private static DemoSession instance;

        private Matchmaking matchmaking;
        private string lastStateText = "";
        private bool botsDirty;

        public readonly List<DemoLogEntry> Log = new List<DemoLogEntry>();
        public readonly List<BotClient> Bots = new List<BotClient>();
        public MatchSimulation Match { get; private set; }
        public MatchmakingMode[] Modes = Array.Empty<MatchmakingMode>();
        public string SelectedMode = "";
        public string Region = "";
        public string BuildGroup = "";

        public bool AutoEnterMatch = true;
        public bool AutoFinish = true;
        public bool BotsAttack;
        /// <summary>A match the player walked out of or finished; the lobby does not enter it again by itself.</summary>
        public string DismissedMatchId = "";

        public event Action<DemoLogEntry> Logged;
        public event Action BotsChanged;
        public event Action MatchChanged;

        public Matchmaking Matchmaking => this.matchmaking;

        public static bool SignedIn => SaiServer.Instance != null && SaiServer.Instance.IsAuthenticated
            && SaiServer.Instance.GamerProgress != null && SaiServer.Instance.GamerProgress.IsDataLoaded;

        public static DemoSession Ensure()
        {
            if (instance == null)
            {
                var holder = new GameObject("DemoSession");
                DontDestroyOnLoad(holder);
                instance = holder.AddComponent<DemoSession>();
                // Several clients usually run side by side, so an unfocused one must keep polling.
                Application.runInBackground = true;
            }
            instance.Bind();
            return instance;
        }

        private void Bind()
        {
            Matchmaking current = SaiServer.Instance != null ? SaiServer.Instance.Matchmaking : null;
            if (current == this.matchmaking) return;
            this.Unbind();
            this.matchmaking = current;
            this.Match = null;
            if (current == null) return;
            current.OnStateChanged += this.HandleState;
            current.OnMatchActions += this.HandleActions;
        }

        private void Unbind()
        {
            if (this.matchmaking == null) return;
            this.matchmaking.OnStateChanged -= this.HandleState;
            this.matchmaking.OnMatchActions -= this.HandleActions;
        }

        private void OnDestroy() => this.Unbind();

        private void LateUpdate()
        {
            if (!this.botsDirty) return;
            this.botsDirty = false;
            this.BotsChanged?.Invoke();
        }

        // ── Log ─────────────────────────────────────────────────────────────────

        public void Write(DemoLogKind kind, string text)
        {
            var entry = new DemoLogEntry(kind, text);
            this.Log.Add(entry);
            if (this.Log.Count > MaxLog) this.Log.RemoveAt(0);
            this.Logged?.Invoke(entry);
        }

        /// <summary>Logs an action's result; a null error means it succeeded.</summary>
        public void WriteResult(string action, string error)
        {
            if (error == null) this.Write(DemoLogKind.Ok, action + ": OK");
            else this.Write(DemoLogKind.Error, $"{action}: {ApiError.Short(error)}");
        }

        // ── Match ───────────────────────────────────────────────────────────────

        private void HandleState(MatchmakingSyncResponse state)
        {
            string text = $"State {Ui.Dash(state.state)} v{state.version}, party {Ui.ShortId(state.party?.party_id)}, " +
                $"ticket {Ui.ShortId(state.ticket_id)}, match {Ui.ShortId(state.match_id)}";
            if (text != this.lastStateText) this.Write(DemoLogKind.Info, text);
            this.lastStateText = text;
            if (state.state == "in_progress" && !string.IsNullOrEmpty(state.match_id)) this.OpenMatch(state);
        }

        private void OpenMatch(MatchmakingSyncResponse state)
        {
            if (this.Match != null && this.Match.MatchId == state.match_id) return;
            this.Match = new MatchSimulation(state.match_id, state.seat, state.team, state.team_setup, state.player_count);
            this.Match.Changed += this.HandleMatchChanged;
            this.Write(DemoLogKind.Match, $"Match {Ui.ShortId(state.match_id)} started: seat {Ui.Dash(state.seat)}, team {Ui.Dash(state.team)}");
            this.MatchChanged?.Invoke();
        }

        private void HandleActions(MatchActionLogResponse page) => this.Match?.Apply(page);

        private void HandleMatchChanged()
        {
            this.ReportMatch(this.Match, this.SubmitEvent, true);
            this.MatchChanged?.Invoke();
        }

        /// <summary>
        /// Sends what this seat saw: each kill, then the winners and losers for match rewards.
        /// Every seat sends the same content, and the server merges them into one event.
        /// </summary>
        public void ReportMatch(MatchSimulation match, EventSender send, bool log = false)
        {
            if (match == null || match.IsClosed) return;
            while (match.ReportedKills < match.Kills.Count)
                this.Report(match, send, KillEventType, match.Kills[match.ReportedKills++], log);
            if (!match.IsOver || match.ResultReported) return;
            match.ResultReported = true;
            this.Report(match, send, MatchEvents.RewardEventType, MatchEvents.WinnersPrefix + match.Winners, log);
            if (match.Losers.Length > 0)
                this.Report(match, send, MatchEvents.RewardEventType, MatchEvents.LosersPrefix + match.Losers, log);
        }

        private void Report(MatchSimulation match, EventSender send, string type, string content, bool log) =>
            send(match.MatchId, type, content, error =>
            {
                if (error != null) this.WriteResult($"Event {type} \"{content}\"", error);
                else if (log) this.Write(DemoLogKind.Match, $"Event {type}: \"{content}\"");
            });

        private void SubmitEvent(string matchId, string type, string content, Action<string> done) =>
            SaiServer.Instance.MatchEvents.SubmitEvent(type, content, _ => done?.Invoke(null), done);

        // ── Bots ────────────────────────────────────────────────────────────────

        public void NotifyBots() => this.botsDirty = true;

        public void AddBot(string username, string password, Action<string> done = null)
        {
            if (this.Bots.Exists(b => string.Equals(b.Username, username, StringComparison.OrdinalIgnoreCase)))
            {
                done?.Invoke("This bot is already added.");
                return;
            }
            var bot = new BotClient(this, username);
            this.Bots.Add(bot);
            this.NotifyBots();
            bot.SignIn(password, error =>
            {
                this.WriteResult($"Bot {username} sign in", error);
                if (error != null) this.Bots.Remove(bot);
                done?.Invoke(error);
            });
        }

        public void RemoveBot(BotClient bot)
        {
            bot.Stop();
            this.Bots.Remove(bot);
            this.NotifyBots();
        }

        // ── Sign out ────────────────────────────────────────────────────────────

        public void SignOut()
        {
            foreach (BotClient bot in this.Bots) bot.Stop();
            this.Bots.Clear();
            SaiAuth auth = SaiServer.Instance.SaiAuth;
            this.matchmaking?.StopSync();
            void Finish()
            {
                auth.OnLogoutSuccess -= Finish;
                auth.OnLogoutFailure -= Failed;
                this.Match = null;
                this.lastStateText = "";
                this.DismissedMatchId = "";
                DemoScenes.Load(DemoScenes.Login);
            }
            void Failed(string error)
            {
                // The SDK keeps the old player's matchmaking state on this path; a fresh SaiServer comes with the login scene.
                this.Write(DemoLogKind.Error, "Logout: " + ApiError.Short(error));
                this.Unbind();
                this.matchmaking = null;
                Destroy(SaiServer.Instance.gameObject);
                Finish();
            }
            auth.OnLogoutSuccess += Finish;
            auth.OnLogoutFailure += Failed;
            auth.Logout();
        }
    }
}
