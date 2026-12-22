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
        private VisualElement root, world, resultPanel, seatList;
        private Label header, hint, resultTitle, resultText;
        private ScrollView log;
        private Button connection;
        private bool sending;
        private bool leaving;
        private float returnAt = -1f;

        private bool StillInMatch => this.mm.CurrentState?.match_id == this.match.MatchId && this.mm.CurrentState.state == "in_progress";

        private void Start()
        {
            this.root = GetComponent<UIDocument>().rootVisualElement;
            this.session = DemoSession.SignedIn && LocalServer.Enforce(out _) ? DemoSession.Ensure() : null;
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
            this.BindButtons();

            this.match.Changed += this.Draw;
            this.mm.OnStateChanged += this.HandleState;
            this.session.Logged += this.AddLog;
            foreach (DemoLogEntry entry in this.session.Log) this.AddLog(entry);
            this.mm.StartSync();
            this.SendJoin();
            this.Draw();
        }

        private void OnDestroy()
        {
            if (this.match == null) return;
            this.match.Changed -= this.Draw;
            this.mm.OnStateChanged -= this.HandleState;
            this.session.Logged -= this.AddLog;
        }

        private void BindButtons()
        {
            this.root.Q<Button>("finish").clicked += this.VoteFinish;
            this.root.Q<Button>("leave").clicked += () => this.mm.LeaveMatch(_ =>
            {
                this.session.WriteResult("Leave match", null);
                if (this != null) this.BackToLobby();
            }, error => this.session.WriteResult("Leave match", error));
            this.root.Q<Button>("lobby").clicked += this.BackToLobby;
            this.root.Q<Button>("resultLobby").clicked += this.BackToLobby;
            this.connection.clicked += () =>
            {
                if (this.mm.IsSyncing) this.mm.StopSync();
                else this.mm.StartSync();
                this.session.Write(DemoLogKind.Info, this.mm.IsSyncing ? "Polling again." : "Stopped polling. The server marks this seat disconnected after about 30 s.");
                this.Draw();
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

        private void BindToggle(string name, bool value, System.Action<bool> changed)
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
                this.session.WriteResult("Finish vote", error);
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
                plate.Hp.value = seat.Hp;
                plate.Root.EnableInClassList("plate-dead", !seat.IsAlive);
            }

            SeatState me = this.match.Find(this.match.MySeat);
            this.header.text = $"Match {Ui.ShortId(this.match.MatchId)}   Seat {Ui.Dash(this.match.MySeat)}   Team {Ui.Dash(me?.Team)}   {this.match.ServerState}";
            this.connection.text = this.mm.IsSyncing ? "Simulate disconnect" : "Reconnect";
            this.DrawSeats();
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
            Ui.Show(this.resultPanel, this.match.IsOver || gone);
            if (!this.match.IsOver && !gone) return;
            bool won = this.match.Winners.Contains(this.match.MySeat) && this.match.MySeat.Length > 0;
            this.resultTitle.text = !this.match.IsOver ? "Match closed" : won ? "You win" : $"{string.Join(", ", this.match.Winners.ToCharArray())} wins";
            if (gone)
            {
                if (this.returnAt < 0f) this.returnAt = Time.unscaledTime + ReturnDelay;
                this.resultText.text = "The match has ended. Returning to the lobby in a few seconds.";
            }
            else
            {
                string voted = this.match.FinishSeats.Length == 0 ? "none" : string.Join(", ", this.match.FinishSeats);
                this.resultText.text = $"Waiting for every seat to vote to finish. Voted: {voted}. A seat that left does not need to vote.";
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

        private void AddLog(DemoLogEntry entry) => this.log.Insert(0, Ui.LogLine(entry));

        private void BackToLobby()
        {
            if (this.leaving) return;
            this.leaving = true;
            this.session.DismissedMatchId = this.match.MatchId;
            this.mm.StartSync();
            DemoScenes.Load(DemoScenes.Lobby);
        }
    }
}
