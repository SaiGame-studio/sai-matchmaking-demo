using System;
using System.Collections.Generic;
using System.Linq;
using SaiGame.Services;
using UnityEngine;
using UnityEngine.UIElements;

namespace SaiGame.MatchmakingDemo
{
    /// <summary>Scene 1-lobby: every pool, party, room, invite and match call of the SDK, plus bots and the automatic tests.</summary>
    [RequireComponent(typeof(UIDocument))]
    public sealed class LobbyScreen : MonoBehaviour
    {
        private DemoSession session;
        private Matchmaking mm;
        private MatchmakingTestRunner tests;
        private MatchmakingRoom[] rooms = Array.Empty<MatchmakingRoom>();
        private readonly Dictionary<string, string> roomCodes = new Dictionary<string, string>();

        private VisualElement root, modeList, memberList, inviteList, roomList, botList, testList, poolPanel, roomPanel;
        private ScrollView log;
        private Label syncAge, syncStatus, stateValue, versionValue, partyValue, ticketValue, matchValue, seatValue, modeInfo, partyTitle, inviteCode, playerCode, roomStatus, testStatus;
        private TextField modeKey, region, buildGroup, partyCode, memberCode, botName, botPassword;
        private Button autoSync, privacy, enterMatch, runSolo, runBots, stopTests;

        private static string MyId => SaiServer.Instance.GamerProgress.CurrentProgress?.id;
        private MatchmakingSyncResponse State => this.mm.CurrentState;
        private bool HasParty => !string.IsNullOrEmpty(this.State?.party?.party_id);
        private bool HasMatch => !string.IsNullOrEmpty(this.State?.match_id);
        private MatchmakingMode Mode => !string.IsNullOrEmpty(this.State?.mode?.mode_key) && this.State.mode.mode_key == this.session.SelectedMode
            ? this.State.mode : this.session.Modes.FirstOrDefault(m => m.mode_key == this.session.SelectedMode);

        private void Start()
        {
            if (!DemoSession.SignedIn || !LocalServer.Enforce(out _))
            {
                GetComponent<UIDocument>().rootVisualElement.SetEnabled(false);
                DemoScenes.Load(DemoScenes.Login);
                return;
            }
            this.session = DemoSession.Ensure();
            this.mm = this.session.Matchmaking;
            this.root = GetComponent<UIDocument>().rootVisualElement;
            this.FindElements();
            this.BindHeader();
            this.BindMatchButtons();
            this.BindModesAndParty();
            this.BindRoomAndPool();
            this.BindBots();
            this.BindTests();
            this.BindTabs();

            this.session.Logged += this.AddLog;
            this.session.BotsChanged += this.DrawBots;
            this.mm.OnStateChanged += this.HandleState;
            foreach (DemoLogEntry entry in this.session.Log) this.AddLog(entry);
            this.root.schedule.Execute(this.DrawSync).Every(500);

            this.mm.StartSync();
            if (this.session.Modes.Length == 0) this.LoadModes();
            this.DrawModes();
            this.DrawBots();
            this.Draw();
            this.TryEnterMatch();
        }

        private void OnDestroy()
        {
            this.tests?.Stop();
            if (this.session != null)
            {
                this.session.Logged -= this.AddLog;
                this.session.BotsChanged -= this.DrawBots;
            }
            if (this.mm != null) this.mm.OnStateChanged -= this.HandleState;
        }

        private void FindElements()
        {
            Label L(string name) => this.root.Q<Label>(name);
            TextField T(string name) => this.root.Q<TextField>(name);
            Button B(string name) => this.root.Q<Button>(name);
            this.syncAge = L("syncAge"); this.syncStatus = L("syncStatus"); this.stateValue = L("stateValue");
            this.versionValue = L("versionValue"); this.partyValue = L("partyValue"); this.ticketValue = L("ticketValue");
            this.matchValue = L("matchValue"); this.seatValue = L("seatValue"); this.modeInfo = L("modeInfo");
            this.partyTitle = L("partyTitle"); this.inviteCode = L("inviteCode"); this.playerCode = L("playerCode");
            this.roomStatus = L("roomStatus"); this.testStatus = L("testStatus");
            this.modeKey = T("modeKey"); this.region = T("region"); this.buildGroup = T("buildGroup");
            this.partyCode = T("partyCode"); this.memberCode = T("memberCode"); this.botName = T("botName"); this.botPassword = T("botPassword");
            this.autoSync = B("autoSync"); this.privacy = B("privacy"); this.enterMatch = B("enterMatch");
            this.runSolo = B("runSolo"); this.runBots = B("runBots"); this.stopTests = B("stopTests");
            this.modeList = this.root.Q("modeList"); this.memberList = this.root.Q("memberList"); this.inviteList = this.root.Q("inviteList");
            this.roomList = this.root.Q("roomList"); this.botList = this.root.Q("botList"); this.testList = this.root.Q("testList");
            this.poolPanel = this.root.Q("poolPanel"); this.roomPanel = this.root.Q("roomPanel"); this.log = this.root.Q<ScrollView>("log");
        }

        private void On(string button, Action action) => this.root.Q<Button>(button).clicked += action;

        /// <summary>Success and error callbacks that log an action and then refresh from the server.</summary>
        private Action<T> Done<T>(string action, bool sync = false) => _ =>
        {
            this.session.WriteResult(action, null);
            if (sync) this.mm.Sync();
            if (this != null) this.Draw();
        };

        private Action<string> Failed(string action) => error => this.session.WriteResult(action, error);

        // ── Binding ─────────────────────────────────────────────────────────────

        private void BindHeader()
        {
            UserData user = SaiServer.Instance.CurrentUser;
            this.root.Q<Label>("player").text = user?.username ?? "-";
            this.root.Q<Label>("server").text = LocalServer.Url;
            this.root.Q<Label>("profile").text = $"Profile {Ui.ShortId(MyId)}";
            this.On("copyProfile", () => GUIUtility.systemCopyBuffer = MyId ?? "");
            this.On("signOut", this.session.SignOut);
            this.autoSync.clicked += () =>
            {
                if (this.mm.IsSyncing) this.mm.StopSync();
                else this.mm.StartSync();
                this.DrawSync();
            };
            this.On("syncOnce", () => this.mm.Sync(this.Done<MatchmakingSyncResponse>("Sync"), this.Failed("Sync")));
            this.On("getPlayerCode", () => this.mm.GetPlayerCode(this.Done<string>("Get player code"), this.Failed("Get player code")));
            this.On("rotatePlayerCode", () => this.mm.RotatePlayerCode(this.Done<string>("Rotate player code"), this.Failed("Rotate player code")));
            this.On("copyPlayerCode", () => GUIUtility.systemCopyBuffer = this.mm.PlayerCode ?? "");
        }

        private void BindMatchButtons()
        {
            Toggle auto = this.root.Q<Toggle>("autoEnter");
            auto.SetValueWithoutNotify(this.session.AutoEnterMatch);
            auto.RegisterValueChangedCallback(e =>
            {
                this.session.AutoEnterMatch = e.newValue;
                this.TryEnterMatch();
            });
            this.enterMatch.clicked += () =>
            {
                this.session.DismissedMatchId = "";
                DemoScenes.Load(DemoScenes.Match);
            };
            this.On("finishMatch", () => this.mm.FinishMatch(this.Done<MatchActionLogResponse>("Finish vote"), this.Failed("Finish vote")));
            this.On("leaveMatch", () => this.mm.LeaveMatch(this.Done<MatchActionLogResponse>("Leave match"), this.Failed("Leave match")));
        }

        private void BindModesAndParty()
        {
            this.On("loadModes", this.LoadModes);
            this.modeKey.RegisterValueChangedCallback(e => this.SelectMode(e.newValue, false));
            this.region.RegisterValueChangedCallback(e => this.session.Region = e.newValue);
            this.buildGroup.RegisterValueChangedCallback(e => this.session.BuildGroup = e.newValue);
            this.modeKey.SetValueWithoutNotify(this.session.SelectedMode);
            this.region.SetValueWithoutNotify(this.session.Region);
            this.buildGroup.SetValueWithoutNotify(this.session.BuildGroup);

            this.On("ready", () => this.mm.SetReady(true, this.Done<MatchmakingSyncResponse>("Ready"), this.Failed("Ready")));
            this.On("unready", () => this.mm.SetReady(false, this.Done<MatchmakingSyncResponse>("Unready"), this.Failed("Unready")));
            this.On("leaveParty", () => this.mm.LeaveParty(this.Done<MatchmakingSyncResponse>("Leave party"), this.Failed("Leave party")));
            this.On("rotateCode", () => this.mm.RotateInviteCode(this.Done<string>("Rotate invite code"), this.Failed("Rotate invite code")));
            this.On("copyCode", () => GUIUtility.systemCopyBuffer = this.mm.LastInviteCode ?? "");
            this.On("joinCode", () => this.mm.JoinParty(this.partyCode.value.Trim(), this.Done<MatchmakingParty>("Join by code", true), this.Failed("Join by code")));
            this.On("addMember", () => this.mm.AddMemberByCode(this.memberCode.value, this.Done<MatchmakingSyncResponse>("Invite player"), this.Failed("Invite player")));
        }

        private void BindRoomAndPool()
        {
            void Create(string action) => this.mm.CreateParty(this.session.SelectedMode, this.Done<CreatePartyResponse>(action, true), this.Failed(action));
            this.On("createParty", () => Create("Create party"));
            this.On("createRoom", () => Create("Create room"));
            this.On("queue", () => this.mm.StartSearch(this.region.value, this.buildGroup.value, this.Done<MatchmakingSyncResponse>("Queue in pool"), this.Failed("Queue in pool")));
            this.On("quickPlay", () => this.mm.QuickPlay(this.session.SelectedMode, this.region.value, this.buildGroup.value,
                this.Done<MatchmakingSyncResponse>("Quick play"), this.Failed("Quick play")));
            this.On("cancelSearch", () => this.mm.CancelSearch(this.Done<MatchmakingSyncResponse>("Leave pool"), this.Failed("Leave pool")));
            this.On("listRooms", this.LoadRooms);
            this.On("startRoom", () => this.mm.StartRoom(this.Done<MatchmakingSyncResponse>("Start match"), this.Failed("Start match")));
            this.privacy.clicked += () =>
            {
                bool makePrivate = !(this.State?.party?.@private ?? false);
                string action = makePrivate ? "Make room private" : "Make room public";
                this.mm.SetRoomPrivate(makePrivate, this.Done<MatchmakingSyncResponse>(action), this.Failed(action));
            };
        }

        private void BindTabs()
        {
            this.BindTabGroup(new[] { "tabPool", "tabRoom" }, new[] { this.poolPanel, this.roomPanel });
            this.FollowModeTab();
            this.BindTabGroup(new[] { "tabLog", "tabBots", "tabTests" }, new[] { this.root.Q("logPanel"), this.root.Q("botPanel"), this.root.Q("testPanel") });
            this.On("clearLog", () =>
            {
                this.session.Log.Clear();
                this.log.Clear();
            });
        }

        private void BindTabGroup(string[] tabs, VisualElement[] panels)
        {
            for (int i = 0; i < tabs.Length; i++)
            {
                int index = i;
                this.On(tabs[i], () => this.SelectTab(tabs, panels, index));
            }
            this.SelectTab(tabs, panels, 0);
        }

        private void SelectTab(string[] tabs, VisualElement[] panels, int selected)
        {
            for (int i = 0; i < tabs.Length; i++)
            {
                this.root.Q<Button>(tabs[i]).EnableInClassList("tab-active", i == selected);
                Ui.Show(panels[i], i == selected);
            }
        }

        // ── State ───────────────────────────────────────────────────────────────

        private void HandleState(MatchmakingSyncResponse state)
        {
            this.Draw();
            this.TryEnterMatch();
        }

        private void TryEnterMatch()
        {
            if (!this.session.AutoEnterMatch || this.session.Match == null || !this.HasMatch) return;
            if (this.State.state != "in_progress" || this.State.match_id == this.session.DismissedMatchId) return;
            DemoScenes.Load(DemoScenes.Match);
        }

        private void DrawSync()
        {
            float seconds = this.mm.SecondsSinceLastSync;
            this.syncAge.text = seconds < 0 ? "Never synced" : $"Synced {Mathf.FloorToInt(seconds)} s ago";
            this.syncAge.EnableInClassList("text-error", seconds >= 30f);
            this.syncStatus.text = this.mm.SyncSucceeded == false ? ApiError.Short(this.mm.SyncStatus) : this.mm.SyncStatus;
            this.syncStatus.EnableInClassList("text-error", this.mm.SyncSucceeded == false);
            this.autoSync.text = this.mm.IsSyncing ? "Stop sync" : "Start sync";
            this.playerCode.text = Ui.Dash(this.mm.PlayerCode);
            this.inviteCode.text = Ui.Dash(this.mm.LastInviteCode);
        }

        private void Draw()
        {
            MatchmakingSyncResponse state = this.State;
            string partyMode = state?.party?.mode_key;
            // A party belongs to one mode, so the picked mode follows it.
            if (this.HasParty && !string.IsNullOrEmpty(partyMode) && partyMode != this.session.SelectedMode) this.SelectMode(partyMode, true);

            this.stateValue.text = Ui.Dash(state?.state);
            this.versionValue.text = state == null ? "-" : $"v{state.version}, next poll {state.poll_after_ms} ms";
            this.partyValue.text = Ui.ShortId(state?.party?.party_id);
            this.ticketValue.text = Ui.ShortId(state?.ticket_id);
            this.matchValue.text = this.HasMatch ? Ui.ShortId(state.match_id) : "-";
            this.seatValue.text = this.HasMatch ? $"{Ui.Dash(state.seat)} / {Ui.Dash(state.team)}" : "-";
            this.enterMatch.SetEnabled(this.HasMatch && this.session.Match != null);
            this.privacy.text = state?.party?.@private == true ? "Make public" : "Make private";
            this.DrawSync();
            this.DrawModeInfo();
            this.DrawMembers();
            this.DrawInvites();
        }

        private void DrawMembers()
        {
            IReadOnlyList<MatchmakingMemberStatus> members = this.mm.Members;
            string max = this.Mode != null ? $"/{Mathf.Max(this.Mode.player_count, this.Mode.max_party_size)}" : "";
            this.partyTitle.text = this.HasParty
                ? $"Members {members.Count}{(this.Mode?.matching_style == "room" ? max : "")}, {members.Count(m => m.IsReady)} ready"
                : "Members";
            this.memberList.Clear();
            if (members.Count == 0) this.memberList.Add(Ui.Text("No party or room yet.", "muted"));
            foreach (MatchmakingMemberStatus member in members)
            {
                string id = member.profile_id;
                string name = id == MyId ? "You" : this.session.Bots.FirstOrDefault(b => b.ProfileId == id)?.Username ?? "Player";
                // Kick and lead stay on for everyone, so the server's own checks can be tested.
                this.memberList.Add(Ui.Row(
                    Ui.Text($"{name}  {Ui.ShortId(id)}", "grow"),
                    Ui.Text(member.IsLeader ? "Leader" : "Member", "tag"),
                    Ui.Text(member.IsReady ? "Ready" : "Not ready", "tag", member.IsReady ? "tag-ok" : "tag-warn"),
                    Ui.Button("Make leader", () => this.mm.TransferLeader(id, this.Done<MatchmakingSyncResponse>("Transfer leader"), this.Failed("Transfer leader"))),
                    Ui.Button("Kick", () => this.mm.RemoveMember(id, this.Done<MatchmakingSyncResponse>("Kick"), this.Failed("Kick")), "btn-danger")));
            }
        }

        private void DrawInvites()
        {
            this.inviteList.Clear();
            MatchmakingInvite[] invites = this.State?.invites?.Where(i => !string.IsNullOrEmpty(i?.party_id)).ToArray() ?? Array.Empty<MatchmakingInvite>();
            if (invites.Length == 0) this.inviteList.Add(Ui.Text("No pending invites.", "muted"));
            foreach (MatchmakingInvite invite in invites)
            {
                string party = invite.party_id;
                string until = DateTime.TryParse(invite.expires_at, out DateTime expires) ? $" until {expires.ToLocalTime():HH:mm:ss}" : "";
                this.inviteList.Add(Ui.Row(
                    Ui.Text($"{invite.mode_key} from {Ui.ShortId(invite.leader_profile_id)}{until}", "grow", "wrap"),
                    Ui.Button("Accept", () => this.mm.AcceptInvite(party, this.Done<MatchmakingSyncResponse>("Accept invite"), this.Failed("Accept invite")), "btn-primary"),
                    Ui.Button("Decline", () => this.mm.DeclineInvite(party, this.Done<MatchmakingSyncResponse>("Decline invite"), this.Failed("Decline invite")))));
            }
        }

        // ── Modes ───────────────────────────────────────────────────────────────

        private void LoadModes() => this.mm.GetModes(response =>
        {
            this.session.Modes = response?.modes ?? Array.Empty<MatchmakingMode>();
            this.session.Write(this.session.Modes.Length > 0 ? DemoLogKind.Ok : DemoLogKind.Error, $"Load modes: {this.session.Modes.Length} enabled");
            if (this == null) return;
            if (this.session.SelectedMode.Length == 0 && this.session.Modes.Length > 0) this.SelectMode(this.session.Modes[0].mode_key, true);
            this.DrawModes();
        }, this.Failed("Load modes"));

        private void SelectMode(string key, bool writeField)
        {
            this.session.SelectedMode = (key ?? "").Trim();
            if (writeField) this.modeKey.SetValueWithoutNotify(this.session.SelectedMode);
            MatchmakingMode mode = this.Mode;
            if (mode != null)
            {
                this.region.value = mode.regions?.FirstOrDefault() ?? "";
                this.buildGroup.value = mode.build_groups?.FirstOrDefault() ?? "";
                this.FollowModeTab();
            }
            this.DrawModes();
        }

        private void FollowModeTab()
        {
            if (this.Mode != null) this.SelectTab(new[] { "tabPool", "tabRoom" }, new[] { this.poolPanel, this.roomPanel }, this.Mode.matching_style == "room" ? 1 : 0);
        }

        private void DrawModes()
        {
            this.modeList.Clear();
            if (this.session.Modes.Length == 0) this.modeList.Add(Ui.Text("No modes loaded. Create one in Sai Server, then press Load modes.", "muted", "wrap"));
            foreach (MatchmakingMode mode in this.session.Modes)
            {
                string key = mode.mode_key;
                Button pick = Ui.Button($"{(string.IsNullOrEmpty(mode.mode_name) ? key : mode.mode_name)}  ({(mode.matching_style == "room" ? "room" : "pool")}, {mode.player_count} players)",
                    () => this.SelectMode(key, true), "mode");
                pick.EnableInClassList("mode-active", key == this.session.SelectedMode);
                this.modeList.Add(pick);
            }
            this.DrawModeInfo();
        }

        private void DrawModeInfo()
        {
            MatchmakingMode m = this.Mode;
            string OnOff(bool value) => value ? "on" : "off";
            this.modeInfo.text = m == null ? "Unknown mode key. The server decides if it exists." :
                $"{m.team_count} teams of {m.team_size} ({Ui.Dash(m.team_setup)}), party {m.min_party_size}-{m.max_party_size}, starts from {m.min_players_to_start} players\n" +
                $"Transport {Ui.Dash(m.client_transport)}, rule {Ui.Dash(m.game_rule)}, reconnect {m.reconnect_grace_seconds} s, longest wait {m.max_wait_seconds} s\n" +
                $"Room code {OnOff(m.allow_room_code)}, join in progress {OnOff(m.allow_join_in_progress)}, leaving a match leaves the party {OnOff(m.leave_match_leaves_party)}\n" +
                $"Regions: {(m.regions == null ? "-" : string.Join(", ", m.regions))}. Builds: {(m.build_groups == null ? "-" : string.Join(", ", m.build_groups))}";
        }

        // ── Rooms ───────────────────────────────────────────────────────────────

        private void LoadRooms()
        {
            this.roomStatus.text = "Loading rooms...";
            this.mm.ListRooms(this.session.SelectedMode, response =>
            {
                if (this == null) return;
                this.rooms = response?.rooms ?? Array.Empty<MatchmakingRoom>();
                this.roomStatus.text = this.rooms.Length == 0 ? $"No open rooms at {DateTime.Now:HH:mm:ss}." : $"{this.rooms.Length} open at {DateTime.Now:HH:mm:ss}.";
                this.DrawRooms();
            }, error =>
            {
                if (this != null) this.roomStatus.text = ApiError.Short(error);
            });
        }

        private void DrawRooms()
        {
            this.roomList.Clear();
            foreach (MatchmakingRoom room in this.rooms)
            {
                string id = room.room_id;
                VisualElement row = Ui.Row(
                    Ui.Text($"{Ui.ShortId(id)}  {room.players}/{room.max_players}", "grow"),
                    Ui.Text(room.state == "assigned" ? "In match" : "Forming", "tag"),
                    Ui.Text(room.@private ? "Private" : "Public", "tag", room.@private ? "tag-warn" : "tag-ok"));
                if (room.@private)
                {
                    var code = new TextField { value = this.roomCodes.TryGetValue(id, out string typed) ? typed : "" };
                    code.textEdition.placeholder = "Room code";
                    code.AddToClassList("field-small");
                    code.RegisterValueChangedCallback(e => this.roomCodes[id] = e.newValue);
                    row.Add(code);
                }
                row.Add(Ui.Button("Join", () =>
                {
                    this.roomCodes.TryGetValue(id, out string code);
                    this.mm.JoinRoom(id, this.Done<MatchmakingParty>("Join room", true), this.Failed("Join room"), roomCode: code);
                }, "btn-primary"));
                this.roomList.Add(row);
            }
        }

        // ── Bots ────────────────────────────────────────────────────────────────

        private void BindBots()
        {
            void Add()
            {
                string name = this.botName.value.Trim();
                if (name.Length == 0 || this.botPassword.value.Length == 0)
                {
                    this.session.Write(DemoLogKind.Error, "Add bot: enter the username and password of another account.");
                    return;
                }
                this.session.AddBot(name, this.botPassword.value);
                this.botPassword.value = "";
            }
            this.On("addBot", Add);
            this.On("addSavedBots", () =>
            {
                List<KeyValuePair<string, string>> saved = LocalTestAccounts.Load();
                if (saved.Count == 0) this.session.Write(DemoLogKind.Error, $"No accounts in {LocalTestAccounts.FileName}.");
                foreach (KeyValuePair<string, string> account in saved)
                    if (account.Key != SaiServer.Instance.CurrentUser?.username) this.session.AddBot(account.Key, account.Value);
            });
            this.On("botsJoinRoom", () => this.EachBot("join", (bot, done) => bot.JoinRoom(this.State?.party?.party_id, this.mm.LastInviteCode, done)));
            this.On("botsJoinCode", () => this.EachBot("join by code", (bot, done) => bot.JoinCode(this.mm.LastInviteCode, done)));
            this.On("botsInvite", () => this.InviteBots(this.session.Bots.Where(b => b.Online && !b.HasParty).ToList(), 0));
            this.On("botsQuickPlay", () => this.EachBot("quick play", (bot, done) =>
                bot.QuickPlay(this.session.SelectedMode, this.region.value, this.buildGroup.value, done)));
        }

        private void EachBot(string action, Action<BotClient, Action<string>> call)
        {
            if (this.session.Bots.Count == 0) this.session.Write(DemoLogKind.Error, "Add a bot first.");
            foreach (BotClient bot in this.session.Bots.Where(b => b.Online).ToList())
                call(bot, error => this.session.WriteResult($"[{bot.Username}] {action}", error));
        }

        /// <summary>One invite at a time: each one carries the roster revision left by the one before.</summary>
        private void InviteBots(List<BotClient> bots, int index)
        {
            if (index >= bots.Count) return;
            BotClient bot = bots[index];
            void Next(string error)
            {
                this.session.WriteResult($"Invite {bot.Username}", error);
                this.InviteBots(bots, index + 1);
            }
            this.mm.AddMemberByCode(bot.PlayerCode, _ => Next(null), Next);
        }

        private void DrawBots()
        {
            this.botList.Clear();
            if (this.session.Bots.Count == 0) this.botList.Add(Ui.Text("No bots. A bot is another account that plays inside this window.", "muted", "wrap"));
            foreach (BotClient bot in this.session.Bots)
            {
                Action<string> Log(string action) => error => this.session.WriteResult($"[{bot.Username}] {action}", error);
                string where = bot.HasMatch ? "in match, seat " + bot.State.seat : bot.HasTicket ? "in pool" : bot.HasParty ? "in party " + Ui.ShortId(bot.State.party.party_id) : bot.Online ? "idle" : bot.Status;
                var card = new VisualElement();
                card.AddToClassList("bot");
                card.Add(Ui.Row(Ui.Text(bot.Username, "strong", "grow"), Ui.Text(bot.Silent ? "Silent" : bot.Online ? "Online" : "Offline", "tag", bot.Online && !bot.Silent ? "tag-ok" : "tag-warn")));
                card.Add(Ui.Text(where, "muted"));
                VisualElement options = Ui.Row(
                    this.BotToggle("Auto ready", bot.AutoReady, v => bot.AutoReady = v),
                    this.BotToggle("Auto accept", bot.AutoAccept, v => bot.AutoAccept = v),
                    this.BotToggle("Silent", bot.Silent, v => { bot.Silent = v; this.session.NotifyBots(); }));
                VisualElement actions = Ui.Row(
                    Ui.Button("Ready", () => bot.SetReady(true, Log("ready"))),
                    Ui.Button("Unready", () => bot.SetReady(false, Log("unready"))),
                    Ui.Button("Create", () => bot.CreateParty(this.session.SelectedMode, Log("create party or room"))),
                    Ui.Button("Quick play", () => bot.QuickPlay(this.session.SelectedMode, this.region.value, this.buildGroup.value, Log("quick play"))),
                    Ui.Button("Leave pool", () => bot.CancelSearch(Log("leave pool"))),
                    Ui.Button("Start room", () => bot.StartRoom(Log("start room"))),
                    Ui.Button("Leave party", () => bot.LeaveParty(Log("leave party"))),
                    Ui.Button("Leave match", () => bot.LeaveMatch(Log("leave match"))),
                    Ui.Button("Copy code", () => GUIUtility.systemCopyBuffer = bot.PlayerCode),
                    Ui.Button("Remove", () => this.session.RemoveBot(bot), "btn-danger"));
                actions.AddToClassList("wrap-row");
                card.Add(options);
                card.Add(actions);
                this.botList.Add(card);
            }
        }

        private Toggle BotToggle(string text, bool value, Action<bool> changed)
        {
            var toggle = new Toggle { text = text, value = value };
            toggle.RegisterValueChangedCallback(e => changed(e.newValue));
            return toggle;
        }

        // ── Tests ───────────────────────────────────────────────────────────────

        private void BindTests()
        {
            this.runSolo.clicked += () => this.RunTests(false);
            this.runBots.clicked += () => this.RunTests(true);
            this.stopTests.clicked += () => this.tests?.Stop();
            this.stopTests.SetEnabled(false);
        }

        private void RunTests(bool withBots)
        {
            if (this.tests != null && this.tests.Running) return;
            MatchmakingMode mode = this.Mode;
            if (mode == null)
            {
                this.testStatus.text = "Load the modes and pick one first.";
                return;
            }
            if (this.tests != null) this.tests.Changed -= this.DrawTests;
            this.tests = new MatchmakingTestRunner(this.session, mode, this.region.value, this.buildGroup.value);
            this.tests.Changed += this.DrawTests;
            if (withBots) this.tests.RunBots();
            else this.tests.RunSolo();
            this.DrawTests();
        }

        private void DrawTests()
        {
            if (this == null) return;
            this.runSolo.SetEnabled(!this.tests.Running);
            this.runBots.SetEnabled(!this.tests.Running);
            this.stopTests.SetEnabled(this.tests.Running);
            int Count(TestOutcome outcome) => this.tests.Results.Count(r => r.Outcome == outcome);
            this.testStatus.text = $"{(this.tests.Running ? "Running" : "Done")}: {Count(TestOutcome.Pass)} passed, {Count(TestOutcome.Fail)} failed, {Count(TestOutcome.Skip)} skipped";
            this.testList.Clear();
            foreach (TestResult result in this.tests.Results)
            {
                if (result.Outcome == TestOutcome.Group)
                {
                    this.testList.Add(Ui.Text(result.Name, "group"));
                    continue;
                }
                string tag = result.Outcome == TestOutcome.Pass ? "tag-ok" : result.Outcome == TestOutcome.Fail ? "tag-bad" : "tag-warn";
                var body = new VisualElement();
                body.AddToClassList("grow");
                body.Add(Ui.Text(result.Name, "wrap"));
                if (!string.IsNullOrEmpty(result.Detail)) body.Add(Ui.Text(result.Detail, "muted", "wrap"));
                this.testList.Add(Ui.Row(Ui.Text(result.Outcome.ToString(), "tag", tag), body));
            }
        }

        private void AddLog(DemoLogEntry entry)
        {
            VisualElement line = Ui.LogLine(entry);
            this.log.Insert(0, line);
        }
    }
}
