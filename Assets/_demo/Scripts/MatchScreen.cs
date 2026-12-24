using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SaiGame.Services;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace SaiGame.MatchmakingDemo
{
    /// <summary>
    /// Scene 3-match: click a stand-in to hit it. Each hit goes to the match action log and every
    /// client replays the log. The last player standing wins, all seats vote to finish, then back to the lobby.
    /// </summary>
    [RequireComponent(typeof(UIDocument))]
    public sealed class MatchScreen : MonoBehaviour
    {
        private const float ReturnDelay = 5f;
        private const float SeatWait = 20f;
        /// <summary>Hits often arrive several per poll; this gap keeps their bullets apart.</summary>
        private const float ShotGap = 0.08f;

        private sealed class Nameplate
        {
            public DummyPlayer Player;
            public VisualElement Root;
            public Label Title;
            public ProgressBar Hp;
        }

        [SerializeField] private DummyPlayer playerPrefab;
        [SerializeField] private Camera sceneCamera;
        [SerializeField] private float circleRadius = 4.5f;

        private readonly List<Nameplate> plates = new List<Nameplate>();
        private readonly Queue<string> hits = new Queue<string>();
        private DemoSession session;
        private Matchmaking mm;
        private MatchSimulation match;
        private MatchmakingTestRunner tests;
        private VisualElement root, world, resultPanel, seatList, botList, testList;
        private Label header, hint, resultTitle, resultText, testStatus, botStatus;
        private TextField botName, botPassword;
        private ScrollView log;
        private Button connection, resultLobby, runTests, stopTests;
        private bool sending;
        private bool leaving;
        private float returnAt = -1f;
        private int bulletsInAir;
        private float nextShotAt;

        private bool StillInMatch => this.mm.CurrentState?.match_id == this.match.MatchId && this.mm.CurrentState.state == "in_progress";

        private void Start()
        {
            this.root = GetComponent<UIDocument>().rootVisualElement;
            this.session = DemoSession.SignedIn && DemoServer.Enforce(out _) ? DemoSession.Ensure() : null;
            if (this.session?.Match == null)
            {
                DemoScenes.Load(this.session == null ? DemoScenes.Login : DemoScenes.Lobby);
                return;
            }
            this.mm = this.session.Matchmaking;
            this.match = this.session.Match;
            this.world = this.root.Q("world");
            this.resultPanel = this.root.Q("resultPanel");
            this.seatList = this.root.Q("seatList");
            this.header = this.root.Q<Label>("header");
            this.hint = this.root.Q<Label>("hint");
            this.resultTitle = this.root.Q<Label>("resultTitle");
            this.resultText = this.root.Q<Label>("resultText");
            this.log = this.root.Q<ScrollView>("log");
            this.connection = this.root.Q<Button>("connection");
            this.resultLobby = this.root.Q<Button>("resultLobby");
            this.runTests = this.root.Q<Button>("runTests");
            this.stopTests = this.root.Q<Button>("stopTests");
            this.testStatus = this.root.Q<Label>("testStatus");
            this.testList = this.root.Q("testList");
            this.botList = this.root.Q("botList");
            this.botStatus = this.root.Q<Label>("botStatus");
            this.botName = this.root.Q<TextField>("botName");
            this.botPassword = this.root.Q<TextField>("botPassword");
            Ui.Tabs(this.root, new[] { "tabLog", "tabBots", "tabTests" }, new[] { "logPanel", "botPanel", "testPanel" });
            this.BindButtons();

            this.match.Changed += this.Draw;
            this.match.HitLanded += this.ShowShot;
            this.mm.OnStateChanged += this.HandleState;
            this.session.Logged += this.AddLog;
            this.session.BotsChanged += this.DrawBots;
            foreach (DemoLogEntry entry in this.session.Log) this.AddLog(entry);
            this.mm.StartSync();
            this.SendJoin();
            this.DrawBots();
            this.Draw();
        }

        private void OnDestroy()
        {
            if (this.match == null) return;
            this.match.Changed -= this.Draw;
            this.match.HitLanded -= this.ShowShot;
            this.mm.OnStateChanged -= this.HandleState;
            this.session.Logged -= this.AddLog;
            this.session.BotsChanged -= this.DrawBots;
            if (this.tests == null) return;
            this.tests.Changed -= this.DrawTests;
            this.tests.Stop();
        }

        private void BindButtons()
        {
            this.root.Q<Button>("finish").clicked += this.VoteFinish;
            this.root.Q<Button>("leave").clicked += () => this.mm.LeaveMatch(_ =>
            {
                this.session.WriteResult("Leave match", null);
                if (this != null) this.BackToLobby();
            }, error => this.session.WriteResult("Leave match", error));
            this.resultLobby.clicked += this.BackToLobby;
            this.runTests.clicked += this.RunTests;
            this.stopTests.clicked += () => this.tests?.Stop();
            this.stopTests.SetEnabled(false);
            this.connection.clicked += () =>
            {
                if (this.mm.IsSyncing) this.mm.StopSync();
                else this.mm.StartSync();
                this.session.Write(DemoLogKind.Info, this.mm.IsSyncing ? "Polling again." : "Stopped polling. The server marks this seat disconnected after about 30 s.");
                this.Draw();
            };
            this.root.Q<Button>("addBot").clicked += this.AddBot;
            this.root.Q<Button>("addSavedBots").clicked += () =>
            {
                foreach (BotClient bot in this.session.Bots.Where(b => b.Online && !b.HasMatch).ToList()) this.JoinMatch(bot);
                this.session.AddSavedBots(this.JoinMatch);
            };
            this.BindToggle("botsAttack", this.session.BotsAttack, v => this.session.BotsAttack = v);
            this.BindToggle("autoFinish", this.session.AutoFinish, v =>
            {
                this.session.AutoFinish = v;
                this.TryFinish();
            });
            TextField type = this.root.Q<TextField>("eventType");
            TextField content = this.root.Q<TextField>("eventContent");
            this.root.Q<Button>("sendEvent").clicked += () => SaiServer.Instance.MatchEvents.SubmitEvent(type.value, content.value,
                e => this.session.Write(DemoLogKind.Match, $"Event {e.event_type}: \"{e.data}\", seats {string.Join(", ", e.approved_by ?? new string[0])}"),
                error => this.session.WriteResult("Send event", error));
        }

        private void BindToggle(string name, bool value, Action<bool> changed)
        {
            Toggle toggle = this.root.Q<Toggle>(name);
            toggle.SetValueWithoutNotify(value);
            toggle.RegisterValueChangedCallback(e => changed(e.newValue));
        }

        // ── Play ────────────────────────────────────────────────────────────────

        private void Update()
        {
            if (this.match == null || this.leaving) return;
            if (this.returnAt > 0f && Time.unscaledTime >= this.returnAt)
            {
                this.BackToLobby();
                return;
            }
            Pointer pointer = Pointer.current;
            if (pointer != null && pointer.press.wasPressedThisFrame) this.Click(pointer.position.ReadValue());
        }

        private void LateUpdate()
        {
            if (this.match == null || this.root.panel == null) return;
            foreach (Nameplate plate in this.plates)
            {
                Vector2 at = RuntimePanelUtils.CameraTransformWorldToPanel(this.root.panel, plate.Player.NameplatePosition, this.sceneCamera);
                plate.Root.style.translate = new Translate(at.x, at.y);
                plate.Hp.value = plate.Player.ShownHp;
                plate.Root.EnableInClassList("plate-dead", !plate.Player.ShownAlive);
            }
        }

        private void Click(Vector2 screen)
        {
            var flipped = new Vector2(screen.x, Screen.height - screen.y);
            // The HUD ignores picking except on its own controls, so anything picked means the click was for the UI.
            if (this.root.panel.Pick(RuntimePanelUtils.ScreenToPanel(this.root.panel, flipped)) != null) return;
            if (!Physics.Raycast(this.sceneCamera.ScreenPointToRay(screen), out RaycastHit hit, 200f)) return;
            DummyPlayer player = hit.collider.GetComponentInParent<DummyPlayer>();
            if (player != null) this.Hit(player.State);
        }

        public void Hit(SeatState target)
        {
            SeatState me = this.match.Find(this.match.MySeat);
            if (this.match.IsOver || this.match.IsClosed || !target.IsAlive) return;
            if (me == null || !me.IsAlive)
            {
                this.hint.text = "You are out. Turn on Bots attack to let the others finish the match.";
                return;
            }
            if (target == me)
            {
                this.hint.text = "That is you. Click another player.";
                return;
            }
            if (this.mm.CurrentState?.client_transport != Matchmaking.HttpTransport)
            {
                this.hint.text = $"This mode uses {this.mm.CurrentState?.client_transport} transport, which has no action log. Use an http mode.";
                return;
            }
            this.hits.Enqueue(target.Seat);
            this.SendNextHit();
        }

        /// <summary>Every hit in the log, from this player, a bot or another client, is drawn as a bullet.</summary>
        private void ShowShot(SeatState shooter, SeatState target)
        {
            DummyPlayer from = this.plates.Find(p => p.Player.State == shooter)?.Player;
            DummyPlayer to = this.plates.Find(p => p.Player.State == target)?.Player;
            if (from == null || to == null) return;
            float at = Mathf.Max(Time.time, this.nextShotAt);
            this.nextShotAt = at + ShotGap;
            this.bulletsInAir++;
            from.ShootAt(to, at - Time.time, () =>
            {
                this.bulletsInAir--;
                // The result waits for the last bullet.
                if (this.bulletsInAir == 0 && this != null && this.match.IsOver) this.Draw();
            });
        }

        // One append at a time: every action needs the sequence number after the one before.
        private void SendNextHit()
        {
            if (this.sending || this.hits.Count == 0) return;
            string seat = this.hits.Dequeue();
            if (this.match.IsOver || this.match.Find(seat)?.IsAlive != true)
            {
                this.SendNextHit();
                return;
            }
            this.sending = true;
            MatchCommands.Append(this.mm.SubmitAction, this.match, MatchSimulation.HitAction, seat, error =>
            {
                this.sending = false;
                if (error != null) this.session.WriteResult($"Hit {seat}", error);
                if (this != null) this.SendNextHit();
            });
        }

        /// <summary>Tells the other clients this seat's name and team, which the log only shows on actions.</summary>
        private void SendJoin()
        {
            if (this.match.JoinSent || this.match.IsEnding || this.mm.CurrentState?.client_transport != Matchmaking.HttpTransport) return;
            this.match.JoinSent = true;
            this.sending = true;
            MatchCommands.Append(this.mm.SubmitAction, this.match, MatchSimulation.JoinAction, SaiServer.Instance.CurrentUser?.username ?? "player", error =>
            {
                this.sending = false;
                if (error != null) this.session.WriteResult("Join action", error);
                if (this != null) this.SendNextHit();
            });
        }

        private void TryFinish()
        {
            if (this.session.AutoFinish && this.match.IsOver && this.match.NeedsMyVote) this.VoteFinish();
        }

        private void VoteFinish()
        {
            if (this.match.FinishSending) return;
            this.match.FinishSending = true;
            MatchCommands.Finish(this.mm.SubmitAction, this.match, error =>
            {
                this.match.FinishSending = false;
                this.session.WriteResult("Finish vote", error, true);
                this.mm.Sync();
            });
        }

        // ── View ────────────────────────────────────────────────────────────────

        private void HandleState(MatchmakingSyncResponse state) => this.Draw();

        private void Draw()
        {
            if (this == null || this.leaving) return;
            if (this.plates.Count != this.match.Seats.Count) this.SpawnPlayers();
            foreach (Nameplate plate in this.plates)
            {
                SeatState seat = plate.Player.State;
                string name = seat.Seat == this.match.MySeat ? "You" : seat.Name;
                plate.Title.text = seat.Seat + (string.IsNullOrEmpty(name) ? "" : "  " + name);
            }

            SeatState me = this.match.Find(this.match.MySeat);
            this.header.text = $"Match {Ui.ShortId(this.match.MatchId)}   Seat {Ui.Dash(this.match.MySeat)}   Team {Ui.Dash(me?.Team)}   {this.match.ServerState}";
            this.connection.text = this.mm.IsSyncing ? "Simulate disconnect" : "Reconnect";
            this.DrawSeats();
            this.DrawBots();
            this.DrawResult();
            this.TryFinish();
        }

        private void DrawSeats()
        {
            this.seatList.Clear();
            foreach (SeatState seat in this.match.Seats)
            {
                bool voted = this.match.FinishSeats.Contains(seat.Seat);
                string status = seat.Left ? "Left" : !seat.IsAlive ? "Killed by " + seat.KilledBy : seat.Disconnected ? "Disconnected" : seat.Hp + " HP";
                string tag = !seat.IsAlive ? "tag-bad" : seat.Disconnected ? "tag-warn" : "tag-ok";
                VisualElement row = Ui.Row(Ui.Text($"{seat.Seat}  {seat.Name}{(seat.Team.Length > 0 ? "  team " + seat.Team : "")}", "grow"), Ui.Text(status, "tag", tag));
                if (voted) row.Add(Ui.Text("Voted", "tag"));
                this.seatList.Add(row);
            }
        }

        private void DrawResult()
        {
            bool gone = !this.StillInMatch || this.match.IsClosed;
            bool show = gone || (this.match.IsOver && this.bulletsInAir == 0);
            Ui.Show(this.resultPanel, show);
            if (!show) return;
            bool won = this.match.Winners.Contains(this.match.MySeat) && this.match.MySeat.Length > 0;
            this.resultTitle.text = !this.match.IsOver ? "Match closed" : won ? "You win" : $"{string.Join(", ", this.match.Winners.ToCharArray())} wins";
            Ui.Show(this.resultLobby, gone);
            if (gone)
            {
                // After a test run the player decides when to go, so the results can be read.
                if (this.returnAt < 0f && this.tests == null) this.returnAt = Time.unscaledTime + ReturnDelay;
                this.resultText.text = this.tests == null ? "The match has ended. Returning to the lobby in a few seconds." : "The match has ended.";
            }
            else
            {
                string voted = this.match.FinishSeats.Length == 0 ? "none" : string.Join(", ", this.match.FinishSeats);
                this.resultText.text = $"Waiting for every seat to vote to finish. Voted: {voted}. If someone does not vote, use Leave match.";
            }
        }

        private void SpawnPlayers()
        {
            foreach (Nameplate plate in this.plates)
            {
                plate.Root.RemoveFromHierarchy();
                Destroy(plate.Player.gameObject);
            }
            this.plates.Clear();
            int count = this.match.Seats.Count;
            float radius = Mathf.Max(count < 2 ? 0f : 2.2f, Mathf.Min(this.circleRadius, 1.6f + count * 0.45f));
            for (int i = 0; i < count; i++)
            {
                float angle = (i / (float)count) * Mathf.PI * 2f + Mathf.PI;
                var position = new Vector3(Mathf.Cos(angle) * radius * 1.15f, 0f, Mathf.Sin(angle) * radius);
                DummyPlayer player = Instantiate(this.playerPrefab, position, Quaternion.LookRotation(count < 2 ? Vector3.back : -position));
                player.Setup(this.match.Seats[i]);
                var plate = new Nameplate { Player = player, Root = new VisualElement { pickingMode = PickingMode.Ignore }, Title = Ui.Text("", "plate-title"), Hp = new ProgressBar { highValue = SeatState.MaxHp } };
                plate.Title.pickingMode = PickingMode.Ignore;
                plate.Hp.AddToClassList("plate-hp");
                plate.Root.AddToClassList("plate");
                plate.Root.Add(plate.Title);
                plate.Root.Add(plate.Hp);
                plate.Hp.Query<VisualElement>().ForEach(e => e.pickingMode = PickingMode.Ignore);
                this.world.Add(plate.Root);
                this.plates.Add(plate);
            }
        }

        private void AddBot()
        {
            string name = this.botName.value.Trim();
            if (name.Length == 0 || this.botPassword.value.Length == 0)
            {
                this.ShowBotResult("Enter the username and password of another account.", true);
                return;
            }
            this.session.AddBot(name, this.botPassword.value, error =>
            {
                if (error != null) this.ShowBotResult($"{name}: {ApiError.Short(error)}", true);
                else this.JoinMatch(this.session.FindBot(name));
            });
            this.botPassword.value = "";
        }

        /// <summary>Always asks the server, whatever the mode allows, and shows its answer.</summary>
        private void JoinMatch(BotClient bot)
        {
            // The bot may already hold a seat from before; its state says so.
            bot.Sync(syncError =>
            {
                if (this == null || this.leaving || bot.State?.match_id == this.match.MatchId) return;
                if (syncError != null)
                {
                    this.ReportJoin(bot, syncError);
                    return;
                }
                // Only a private room asks for a code; an old code must not spoil joining a public one.
                string code = this.mm.CurrentState.party?.@private == true ? this.mm.LastInviteCode : "";
                bot.JoinRunningMatch(this.mm.CurrentState, code, error =>
                {
                    if (error != null) this.ReportJoin(bot, error);
                    else if (this != null && !this.leaving) this.StartCoroutine(this.WaitForSeat(bot));
                });
            });
        }

        /// <summary>The server took the request, but only the bot's own state tells which match it got.</summary>
        private IEnumerator WaitForSeat(BotClient bot)
        {
            this.ShowBotResult($"{bot.Username}: accepted, waiting for a seat...", false);
            float deadline = Time.realtimeSinceStartup + SeatWait;
            while (!bot.HasMatch && Time.realtimeSinceStartup < deadline) yield return new WaitForSecondsRealtime(0.3f);
            if (bot.State?.match_id == this.match.MatchId) this.ReportJoin(bot, null);
            else if (bot.HasMatch) this.ReportJoin(bot, $"the server put it in another match ({Ui.ShortId(bot.State.match_id)}), not this one");
            else this.ReportJoin(bot, $"no seat after {SeatWait:0} s; the server left it {(bot.HasTicket ? "in the pool" : "in state " + bot.State?.state)}");
        }

        private void ReportJoin(BotClient bot, string error)
        {
            this.session.WriteResult($"[{bot.Username}] join the match", error, true);
            this.ShowBotResult($"{bot.Username}: {(error == null ? "joined the match" : ApiError.Short(error))}", error != null);
        }

        private void ShowBotResult(string text, bool isError)
        {
            if (this == null || this.leaving) return;
            this.botStatus.text = text;
            this.botStatus.EnableInClassList("text-error", isError);
        }

        /// <summary>Bots in this match first, then the ones that can still be sent in.</summary>
        private void DrawBots()
        {
            if (this == null || this.leaving) return;
            this.botList.Clear();
            foreach (BotClient bot in this.session.Bots.OrderByDescending(this.Plays))
            {
                Action<string> Log(string action) => error => this.session.WriteResult($"[{bot.Username}] {action}", error, true);
                var card = new VisualElement();
                card.AddToClassList("bot");
                if (!this.Plays(bot))
                {
                    string where = !bot.Online ? bot.Status : bot.HasMatch ? "In another match" : bot.HasTicket ? "In the pool" : bot.HasParty ? "In a party" : "Idle";
                    card.Add(Ui.Row(Ui.Text(bot.Username, "strong", "grow"), Ui.Text("Not in this match", "tag", "tag-warn")));
                    card.Add(Ui.Text(where, "muted", "wrap"));
                    VisualElement actions = Ui.Row(Ui.Button("Join match", () => this.JoinMatch(bot), "btn-primary"));
                    if (bot.HasTicket) actions.Add(Ui.Button("Leave pool", () => bot.CancelSearch(Log("leave pool"))));
                    if (bot.HasMatch) actions.Add(Ui.Button("Leave match", () => bot.LeaveMatch(Log("leave match"))));
                    if (bot.HasParty && !bot.HasMatch) actions.Add(Ui.Button("Leave party", () => bot.LeaveParty(Log("leave party"))));
                    card.Add(actions);
                    this.botList.Add(card);
                    continue;
                }
                card.Add(Ui.Row(Ui.Text($"{bot.State.seat}  {bot.Username}", "strong", "grow"),
                    Ui.Text(bot.Silent ? "Silent" : "Online", "tag", bot.Silent ? "tag-warn" : "tag-ok")));
                card.Add(Ui.Toggle("Silent (loses connection after about 30 s)", bot.Silent, v =>
                {
                    bot.Silent = v;
                    this.session.NotifyBots();
                }));
                card.Add(Ui.Row(
                    Ui.Button("Vote finish", () => bot.Finish(null)),
                    Ui.Button("Leave match", () => bot.LeaveMatch(Log("leave match")), "btn-danger")));
                this.botList.Add(card);
            }
            if (this.botList.childCount == 0) this.botList.Add(Ui.Text("No bots yet.", "muted", "wrap"));
        }

        private bool Plays(BotClient bot) => bot.Match?.MatchId == this.match.MatchId;

        private void RunTests()
        {
            if (this.tests != null && this.tests.Running) return;
            if (this.tests != null) this.tests.Changed -= this.DrawTests;
            MatchmakingMode mode = this.mm.CurrentState?.mode ?? new MatchmakingMode();
            this.tests = new MatchmakingTestRunner(this.session, mode, this.session.Region, this.session.BuildGroup);
            this.tests.Changed += this.DrawTests;
            this.tests.RunMatch();
            this.DrawTests();
        }

        private void DrawTests()
        {
            if (this == null || this.leaving) return;
            this.runTests.SetEnabled(!this.tests.Running);
            this.stopTests.SetEnabled(this.tests.Running);
            Ui.DrawTests(this.tests, this.testStatus, this.testList);
        }

        private void AddLog(DemoLogEntry entry)
        {
            if (entry.InMatch && entry.Time >= this.session.MatchOpenedAt) this.log.Insert(0, Ui.LogLine(entry));
        }

        private void BackToLobby()
        {
            if (this.leaving) return;
            this.leaving = true;
            foreach (BotClient bot in this.session.Bots) bot.Silent = false;
            this.session.DismissedMatchId = this.match.MatchId;
            this.mm.StartSync();
            DemoScenes.Load(DemoScenes.Lobby);
        }
    }
}
