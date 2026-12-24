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
        /// <summary>The server answered, so an empty Modes means the game has none enabled.</summary>
        public bool ModesLoaded;
        public string SelectedMode = "";
        public string Region = "";
        public string BuildGroup = "";
        /// <summary>The party that Matchmaking.LastInviteCode opens; the SDK keeps the code after the party is gone.</summary>
        public string InviteCodePartyId = "";

        /// <summary>Off only while the lobby tests run, so a match they start does not change the scene under them.</summary>
        public bool AutoEnterMatch = true;
        public bool AutoFinish = true;
        public bool BotsAttack;
        /// <summary>A match the player walked out of or finished; the lobby does not enter it again by itself.</summary>
        public string DismissedMatchId = "";
        /// <summary>The last lobby test run, kept so its results are still there after a match.</summary>
        public MatchmakingTestRunner LobbyTests;
        /// <summary>When the current match opened; 3-match shows the log from here on.</summary>
        public DateTime MatchOpenedAt { get; private set; }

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

        public void Write(DemoLogKind kind, string text, bool inMatch = false)
        {
            var entry = new DemoLogEntry(kind, text, inMatch || kind == DemoLogKind.Match || DemoScenes.IsMatch);
            this.Log.Add(entry);
            if (this.Log.Count > MaxLog) this.Log.RemoveAt(0);
            this.Logged?.Invoke(entry);
        }

        /// <summary>Logs an action's result; a null error means it succeeded.</summary>
        public void WriteResult(string action, string error, bool inMatch = false)
        {
            if (error == null) this.Write(DemoLogKind.Ok, action + ": OK", inMatch);
            else this.Write(DemoLogKind.Error, $"{action}: {ApiError.Short(error)}", inMatch);
        }

        // ── Match ───────────────────────────────────────────────────────────────

        private void HandleState(MatchmakingSyncResponse state)
        {
            bool playing = state.state == "in_progress";
            string text = $"State {Ui.Dash(state.state)} v{state.version}, " + (playing
                ? $"match {Ui.ShortId(state.match_id)}"
                : $"party {Ui.ShortId(state.party?.party_id)}, ticket {Ui.ShortId(state.ticket_id)}");
            if (text != this.lastStateText) this.Write(DemoLogKind.Info, text, playing);
            this.lastStateText = text;
            if (state.state == "in_progress" && !string.IsNullOrEmpty(state.match_id)) this.OpenMatch(state);
        }

        private void OpenMatch(MatchmakingSyncResponse state)
        {
            if (this.Match != null && this.Match.MatchId == state.match_id) return;
            this.Match = new MatchSimulation(state.match_id, state.seat, state.team, state.team_setup, state.player_count);
            this.Match.Changed += this.HandleMatchChanged;
            this.MatchOpenedAt = DateTime.Now;
            this.Write(DemoLogKind.Match, $"Match {Ui.ShortId(state.match_id)} started: seat {Ui.Dash(state.seat)}, team {Ui.Dash(state.team)}");
            this.MatchChanged?.Invoke();
        }

        /// <summary>True while the signed-in player still plays this match.</summary>
        public bool PlayerIsIn(string matchId) => this.matchmaking?.CurrentState?.match_id == matchId && this.DismissedMatchId != matchId;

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
                if (error != null) this.WriteResult($"Event {type} \"{content}\"", error, true);
                else if (log) this.Write(DemoLogKind.Match, $"Event {type}: \"{content}\"");
            });

        private void SubmitEvent(string matchId, string type, string content, Action<string> done) =>
            SaiServer.Instance.MatchEvents.SubmitEvent(type, content, _ => done?.Invoke(null), done);

        // ── Bots ────────────────────────────────────────────────────────────────

        public void NotifyBots() => this.botsDirty = true;

        public void AddBot(string username, string password, Action<string> done = null)
        {
            if (this.FindBot(username) != null)
            {
                this.Write(DemoLogKind.Error, $"Bot {username} is already added.");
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

        /// <summary>Signs in every account of the test account file that is not playing here yet.</summary>
        public void AddSavedBots(Action<BotClient> added = null)
        {
            List<KeyValuePair<string, string>> saved = TestAccounts.Load();
            if (saved.Count == 0) this.Write(DemoLogKind.Error, $"No accounts in {TestAccounts.FileName}.");
            foreach (KeyValuePair<string, string> account in saved)
            {
                if (account.Key == SaiServer.Instance.CurrentUser?.username || this.FindBot(account.Key) != null) continue;
                this.AddBot(account.Key, account.Value, error =>
                {
                    if (error == null) added?.Invoke(this.FindBot(account.Key));
                });
            }
        }

        public BotClient FindBot(string username) =>
            this.Bots.Find(b => string.Equals(b.Username, username, StringComparison.OrdinalIgnoreCase));

        public void RemoveBot(BotClient bot)
        {
            bot.Stop();
            this.Bots.Remove(bot);
            this.NotifyBots();
        }

        /// <summary>Drops what was loaded from the previous game; modes belong to one game.</summary>
        public void ForgetGame()
        {
            this.Modes = Array.Empty<MatchmakingMode>();
            this.ModesLoaded = false;
            this.SelectedMode = "";
            this.LobbyTests = null;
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
                this.LobbyTests = null;
                this.InviteCodePartyId = "";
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
