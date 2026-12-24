using System;
using System.Collections.Generic;
using System.Linq;
using SaiGame.Services;
using UnityEngine;
using UnityEngine.UIElements;

namespace SaiGame.MatchmakingDemo
{
    /// <summary>Scene 1-lobby: modes, pool, party, room and invites, plus bots and the lobby tests. Everything about a running match is in 3-match.</summary>
    [RequireComponent(typeof(UIDocument))]
    public sealed class LobbyScreen : MonoBehaviour
    {
        private const int MaxEmptySeats = 8;

        private DemoSession session;
        private Matchmaking mm;
        private MatchmakingTestRunner tests;
        private Action<int> openStyleTab;
        private MatchmakingRoom[] rooms = Array.Empty<MatchmakingRoom>();
        private readonly Dictionary<string, string> roomCodes = new Dictionary<string, string>();

        private const string StudioMatchmakingUrl = "https://server.saigame.studio/games/{0}?tab=matchmaking";

        private VisualElement root, modeList, memberList, inviteList, roomList, botList, testList;
        private ScrollView log;
        private Label partyHint, partyPill, syncAge, syncStatus, stateValue, versionValue, partyValue, ticketValue, modeInfo, partyTitle, partyId, inviteCode, playerCode, roomStatus, testStatus;
        private TextField modeKey, region, buildGroup, partyCode, memberCode, botName, botPassword;
        private Button autoSync, privacy, runSolo, runBots, stopTests;

        private static string MyId => SaiServer.Instance.GamerProgress.CurrentProgress?.id;
        private MatchmakingSyncResponse State => this.mm.CurrentState;
        private bool HasParty => !string.IsNullOrEmpty(this.State?.party?.party_id);
        private bool HasTicket => !string.IsNullOrEmpty(this.State?.ticket_id);
        /// <summary>False until the first answer from the server: before it, nobody knows about a party.</summary>
        private bool Known => !string.IsNullOrEmpty(this.State?.state);
        private bool IsRoomMode => this.Mode?.matching_style == "room";
        private bool IsForming => this.HasParty && this.State.state == "forming";
        private bool IsLeader => this.HasParty && this.State.party.leader_profile_id == MyId;
        private bool CanManage => this.IsForming && this.IsLeader;
        private bool IsFree => this.Known && !this.HasParty && !this.HasTicket && !this.HasMatch;
        private int Capacity => this.Mode == null ? int.MaxValue : this.IsRoomMode ? this.Mode.player_count : this.Mode.max_party_size;
        private bool HasSpace => this.mm.Members.Count < this.Capacity;
        private string InviteCode => this.HasParty && this.session.InviteCodePartyId == this.State.party.party_id ? this.mm.LastInviteCode ?? "" : "";
        private bool HasMatch => !string.IsNullOrEmpty(this.State?.match_id);
        private MatchmakingMode Mode => !string.IsNullOrEmpty(this.State?.mode?.mode_key) && this.State.mode.mode_key == this.session.SelectedMode
            ? this.State.mode : this.session.Modes.FirstOrDefault(m => m.mode_key == this.session.SelectedMode);

        private void Start()
        {
            if (!DemoSession.SignedIn || !DemoServer.Enforce(out _))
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
            this.Draw();
            this.TryEnterMatch();
        }

        private void OnDestroy()
        {
            if (this.tests != null)
            {
                this.tests.Changed -= this.DrawTests;
                this.tests.Stop();
            }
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
            this.modeInfo = L("modeInfo");
            this.partyTitle = L("partyTitle"); this.partyId = L("partyId"); this.inviteCode = L("inviteCode"); this.playerCode = L("playerCode");
            this.partyHint = L("partyHint"); this.partyPill = L("partyPill");
            this.roomStatus = L("roomStatus"); this.testStatus = L("testStatus");
            this.modeKey = T("modeKey"); this.region = T("region"); this.buildGroup = T("buildGroup");
            this.partyCode = T("partyCode"); this.memberCode = T("memberCode"); this.botName = T("botName"); this.botPassword = T("botPassword");
            this.autoSync = B("autoSync"); this.privacy = B("privacy");
            this.runSolo = B("runSolo"); this.runBots = B("runBots"); this.stopTests = B("stopTests");
            this.modeList = this.root.Q("modeList"); this.memberList = this.root.Q("memberList"); this.inviteList = this.root.Q("inviteList");
            this.roomList = this.root.Q("roomList"); this.botList = this.root.Q("botList"); this.testList = this.root.Q("testList");
            this.log = this.root.Q<ScrollView>("log");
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
            this.root.Q<Label>("profile").text = $"Profile {Ui.ShortId(MyId)}";
            this.On("copyPartyId", () => GUIUtility.systemCopyBuffer = this.State?.party?.party_id ?? "");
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

        private void BindModesAndParty()
        {
            this.On("loadModes", this.LoadModes);
            this.On("createMode", () => Application.OpenURL(string.Format(StudioMatchmakingUrl, SaiServer.Instance.GameId)));
            this.modeKey.RegisterValueChangedCallback(e => this.SelectMode(e.newValue, false));
            this.region.RegisterValueChangedCallback(e => this.session.Region = e.newValue);
            this.buildGroup.RegisterValueChangedCallback(e => this.session.BuildGroup = e.newValue);
            this.modeKey.SetValueWithoutNotify(this.session.SelectedMode);
            this.region.SetValueWithoutNotify(this.session.Region);
            this.buildGroup.SetValueWithoutNotify(this.session.BuildGroup);

            this.On("ready", () => this.mm.SetReady(true, this.Done<MatchmakingSyncResponse>("Ready"), this.Failed("Ready")));
            this.On("unready", () => this.mm.SetReady(false, this.Done<MatchmakingSyncResponse>("Unready"), this.Failed("Unready")));
            this.On("leaveParty", () => this.mm.LeaveParty(this.Done<MatchmakingSyncResponse>("Leave party"), this.Failed("Leave party")));
            this.On("rotateCode", () => this.mm.RotateInviteCode(code =>
            {
                this.session.InviteCodePartyId = this.State?.party?.party_id ?? "";
                this.Done<string>("Rotate invite code")(code);
            }, this.Failed("Rotate invite code")));
            this.On("copyCode", () => GUIUtility.systemCopyBuffer = this.InviteCode);
            this.partyCode.RegisterValueChangedCallback(_ => this.DrawActions());
            this.memberCode.RegisterValueChangedCallback(_ => this.DrawActions());
            this.On("joinCode", () => this.mm.JoinParty(this.partyCode.value.Trim(), this.Done<MatchmakingParty>("Join by code", true), this.Failed("Join by code")));
            this.On("addMember", () => this.mm.AddMemberByCode(this.memberCode.value, this.Done<MatchmakingSyncResponse>("Invite player"), this.Failed("Invite player")));
        }

        private void BindRoomAndPool()
        {
            void Create(string action) => this.mm.CreateParty(this.session.SelectedMode, created =>
            {
                this.session.InviteCodePartyId = created.party?.party_id ?? "";
                this.Done<CreatePartyResponse>(action, true)(created);
            }, this.Failed(action));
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
            this.openStyleTab = Ui.Tabs(this.root, new[] { "tabPool", "tabRoom" }, new[] { "poolPanel", "roomPanel" });
            this.FollowModeTab();
            Ui.Tabs(this.root, new[] { "tabLog", "tabBots", "tabTests" }, new[] { "logPanel", "botPanel", "testPanel" });
            this.On("clearLog", () =>
            {
                this.session.Log.RemoveAll(e => !e.InMatch);
                this.log.Clear();
            });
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
            this.root.Q<Button>("copyPlayerCode").SetEnabled(!string.IsNullOrEmpty(this.mm.PlayerCode));
            this.inviteCode.text = this.InviteCode.Length > 0 ? this.InviteCode : this.CanManage ? "Rotate to get one" : "-";
            this.inviteCode.EnableInClassList("code", this.InviteCode.Length > 0);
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
            this.privacy.text = state?.party?.@private == true ? "Make public" : "Make private";
            this.DrawSync();
            this.DrawModes();
            this.DrawInvites();
            this.DrawRooms();
        }

        private void DrawMembers()
        {
            IReadOnlyList<MatchmakingMemberStatus> members = this.mm.Members;
            string kind = this.IsRoomMode ? "room" : "party";
            string role = this.IsLeader ? "leader" : "member";
            this.partyTitle.text = !this.Known ? "Checking your party..." : this.HasParty ? $"You are in a {kind}, as {role}" : $"You are not in a {kind}";
            this.partyId.text = this.HasParty ? $"{(this.IsRoomMode ? "Room" : "Party")} ID: {this.State.party.party_id}" : "";
            Ui.Show(this.root.Q("partyIdRow"), this.HasParty);
            this.partyHint.text = this.PartyHint(members, kind);
            this.partyPill.text = !this.Known ? "Checking..." : this.HasParty ? $"In a {kind}, {role}" : $"No {kind}";
            this.partyPill.EnableInClassList("pill-in", this.HasParty);
            this.root.Q("partyBanner").EnableInClassList("party-in", this.HasParty);

            this.memberList.Clear();
            if (!this.HasParty) return;
            foreach (MatchmakingMemberStatus member in members)
            {
                string id = member.profile_id;
                bool self = id == MyId;
                string name = self ? "You" : this.session.Bots.FirstOrDefault(b => b.ProfileId == id)?.Username ?? "Player";
                Button lead = Ui.Button("Make leader", () => this.mm.TransferLeader(id, this.Done<MatchmakingSyncResponse>("Transfer leader"), this.Failed("Transfer leader")));
                Button kick = Ui.Button("Kick", () => this.mm.RemoveMember(id, this.Done<MatchmakingSyncResponse>("Kick"), this.Failed("Kick")), "btn-danger");
                lead.SetEnabled(this.CanManage && !self);
                kick.SetEnabled(this.CanManage && !self);
                VisualElement row = Ui.Row(
                    Ui.Text($"{name}  {Ui.ShortId(id)}", "grow"),
                    Ui.Text(member.IsLeader ? "Leader" : "Member", "tag"),
                    Ui.Text(member.IsReady ? "Ready" : "Not ready", "tag", member.IsReady ? "tag-ok" : "tag-warn"), lead, kick);
                row.AddToClassList("member");
                row.EnableInClassList("member-self", self);
                this.memberList.Add(row);
            }
            int free = Mathf.Clamp(this.Capacity - members.Count, 0, MaxEmptySeats);
            for (int i = 0; i < free && this.Mode != null; i++)
            {
                VisualElement row = Ui.Row(Ui.Text("Empty seat", "muted"));
                row.AddToClassList("member");
                row.AddToClassList("member-empty");
                this.memberList.Add(row);
            }
        }

        /// <summary>One line on what the player can do next, or what the party is waiting for.</summary>
        private string PartyHint(IReadOnlyList<MatchmakingMemberStatus> members, string kind)
        {
            if (!this.Known) return "Waiting for the first answer from the server.";
            if (!this.HasParty) return this.IsRoomMode
                ? "Create a room, join one from the list, or join by code."
                : "Use quick play, create a party, or join by code.";
            string count = this.Mode == null ? $"{members.Count} members" : $"{members.Count} of {this.Capacity} members";
            if (this.HasTicket) return $"{count}. Searching in the pool. Leave the pool to change the party.";
            if (!this.IsForming) return $"{count}. The {kind}'s match is still running, so it cannot be changed yet.";
            if (!this.IsLeader) return $"{count}. " + (this.SelfReady ? $"Waiting for the leader to {(this.IsRoomMode ? "start" : "queue")}." : "Press Ready so the leader can go on.");
            // A pool also needs the leader ready; a room starts without it.
            if (!this.IsRoomMode && !this.SelfReady) return $"{count}. Press Ready before you queue.";
            int waiting = members.Count(m => !m.IsReady && m.profile_id != MyId);
            if (waiting > 0) return $"{count}. Waiting for {waiting} to be ready.";
            if (members.Count < this.MinMembers) return $"{count}. At least {this.MinMembers} are needed.";
            return $"{count}. You can {(this.IsRoomMode ? "start the match" : "queue in the pool")}.";
        }

        private bool SelfReady => this.mm.Members.Any(m => m.profile_id == MyId && m.IsReady);
        private int MinMembers => this.Mode == null ? 1 : this.IsRoomMode ? this.Mode.min_players_to_start : this.Mode.min_party_size;

        /// <summary>A button is on only when the party's state allows its action. The automatic tests cover the refusals.</summary>
        private void DrawActions()
        {
            void Set(string button, bool enabled) => this.root.Q<Button>(button).SetEnabled(enabled);
            IReadOnlyList<MatchmakingMemberStatus> members = this.mm.Members;
            bool room = this.Mode == null || this.IsRoomMode, pool = this.Mode == null || !this.IsRoomMode;
            bool enough = members.Count >= this.MinMembers;
            bool alone = this.IsForming && members.Count == 1;

            Set("quickPlay", pool && (this.IsFree || alone));
            Set("createParty", pool && this.IsFree);
            Set("queue", pool && this.CanManage && enough && members.All(m => m.IsReady));
            Set("cancelSearch", this.HasTicket);
            Set("createRoom", room && this.IsFree);
            Set("startRoom", room && this.CanManage && enough && members.All(m => m.IsReady || m.profile_id == MyId));
            Set("privacy", room && this.CanManage);
            Set("listRooms", room);

            Set("ready", this.IsForming && !this.SelfReady);
            Set("unready", this.IsForming && this.SelfReady);
            Set("leaveParty", this.HasParty);
            Set("rotateCode", this.CanManage);
            Set("copyCode", this.InviteCode.Length > 0);
            Set("joinCode", this.IsFree && this.partyCode.value.Trim().Length > 0);
            Set("addMember", this.CanManage && this.HasSpace && this.memberCode.value.Trim().Length > 0);
            this.partyCode.SetEnabled(this.IsFree);
            this.memberCode.SetEnabled(this.CanManage && this.HasSpace);
            this.modeKey.SetEnabled(!this.HasParty);

            bool running = this.tests != null && this.tests.Running;
            this.runSolo.SetEnabled(this.IsFree && !running);
            this.runBots.SetEnabled(this.IsFree && !running && this.session.Bots.Any(b => b.IsIdle));
            this.stopTests.SetEnabled(running);
        }

        private void DrawBotActions()
        {
            void Set(string button, bool enabled) => this.root.Q<Button>(button).SetEnabled(enabled);
            bool idle = this.session.Bots.Any(b => b.IsIdle);
            Set("botsJoinRoom", idle && this.IsForming && this.IsRoomMode && this.HasSpace);
            Set("botsJoinCode", idle && this.IsForming && this.HasSpace && this.InviteCode.Length > 0);
            Set("botsInvite", idle && this.CanManage && this.HasSpace);
            Set("botsQuickPlay", idle && !this.IsRoomMode);
            this.runBots.SetEnabled(this.IsFree && idle && (this.tests == null || !this.tests.Running));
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
            this.session.ModesLoaded = true;
            if (this.session.Modes.Length > 0) this.session.Write(DemoLogKind.Ok, $"Load modes: {this.session.Modes.Length} enabled");
            else this.session.Write(DemoLogKind.Warn, "This game has no enabled matchmaking mode. Press Create mode to add one.");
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
            if (this.Mode != null) this.openStyleTab(this.Mode.matching_style == "room" ? 1 : 0);
        }

        private void DrawModes()
        {
            this.modeList.Clear();
            if (this.session.Modes.Length == 0)
                this.modeList.Add(this.session.ModesLoaded
                    ? Ui.Text("Warning: this game has no enabled matchmaking mode, so nobody can play. Press Create mode, add one and enable it, then press Load modes.", "warning")
                    : Ui.Text("Modes are not loaded yet. Press Load modes.", "muted", "wrap"));
            foreach (MatchmakingMode mode in this.session.Modes)
            {
                string key = mode.mode_key;
                Button pick = Ui.Button($"{(string.IsNullOrEmpty(mode.mode_name) ? key : mode.mode_name)}  ({(mode.matching_style == "room" ? "room" : "pool")}, {mode.player_count} players)",
                    () => this.SelectMode(key, true), "mode");
                pick.EnableInClassList("mode-active", key == this.session.SelectedMode);
                pick.SetEnabled(key == this.session.SelectedMode || !this.HasParty);
                this.modeList.Add(pick);
            }
            this.DrawModeInfo();
            this.DrawMembers();
            this.DrawBots();
            this.DrawActions();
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
                    Ui.Text(id == this.State?.party?.party_id ? "Your room" : room.state == "assigned" ? "In match" : "Forming", "tag"),
                    Ui.Text(room.@private ? "Private" : "Public", "tag", room.@private ? "tag-warn" : "tag-ok"));
                if (room.@private)
                {
                    var code = new TextField { value = this.roomCodes.TryGetValue(id, out string typed) ? typed : "" };
                    code.textEdition.placeholder = "Room code";
                    code.AddToClassList("field-small");
                    code.RegisterValueChangedCallback(e => this.roomCodes[id] = e.newValue);
                    row.Add(code);
                }
                Button join = Ui.Button("Join", () =>
                {
                    this.roomCodes.TryGetValue(id, out string code);
                    this.mm.JoinRoom(id, this.Done<MatchmakingParty>("Join room", true), this.Failed("Join room"), roomCode: code);
                }, "btn-primary");
                join.SetEnabled(this.IsFree);
                row.Add(join);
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
            this.On("addSavedBots", () => this.session.AddSavedBots());
            this.On("botsJoinRoom", () => this.EachBot("join", (bot, done) => bot.JoinRoom(this.State?.party?.party_id, this.InviteCode, done)));
            this.On("botsJoinCode", () => this.EachBot("join by code", (bot, done) => bot.JoinCode(this.InviteCode, done)));
            this.On("botsInvite", () => this.InviteBots(this.session.Bots.Where(b => b.IsIdle).ToList(), 0));
            this.On("botsQuickPlay", () => this.EachBot("quick play", (bot, done) =>
                bot.QuickPlay(this.session.SelectedMode, this.region.value, this.buildGroup.value, done)));
        }

        private void EachBot(string action, Action<BotClient, Action<string>> call)
        {
            foreach (BotClient bot in this.session.Bots.Where(b => b.IsIdle).ToList())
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
            this.DrawBotActions();
            this.botList.Clear();
            if (this.session.Bots.Count == 0) this.botList.Add(Ui.Text("No bots. A bot is another account that plays inside this window.", "muted", "wrap"));
            foreach (BotClient bot in this.session.Bots)
            {
                Action<string> Log(string action) => error => this.session.WriteResult($"[{bot.Username}] {action}", error);
                string where = bot.HasMatch ? "playing" : bot.HasTicket ? "in pool" : bot.HasParty ? "in party " + Ui.ShortId(bot.State.party.party_id) : bot.Online ? "idle" : bot.Status;
                var card = new VisualElement();
                card.AddToClassList("bot");
                card.Add(Ui.Row(Ui.Text(bot.Username, "strong", "grow"), Ui.Text(bot.Online ? "Online" : "Offline", "tag", bot.Online ? "tag-ok" : "tag-warn")));
                card.Add(Ui.Text(where, "muted"));
                VisualElement options = Ui.Row(
                    Ui.Toggle("Auto ready", bot.AutoReady, v => bot.AutoReady = v),
                    Ui.Toggle("Auto accept", bot.AutoAccept, v => bot.AutoAccept = v));
                bool inParty = bot.HasParty && bot.State.state == "forming";
                bool ready = bot.State?.party?.members?.Any(m => m.profile_id == bot.ProfileId && m.ready) == true;
                bool leads = bot.State?.party?.leader_profile_id == bot.ProfileId;
                Button On(Button button, bool enabled)
                {
                    button.SetEnabled(enabled);
                    return button;
                }
                VisualElement actions = Ui.Row(
                    On(Ui.Button("Ready", () => bot.SetReady(true, Log("ready"))), inParty && !ready),
                    On(Ui.Button("Unready", () => bot.SetReady(false, Log("unready"))), inParty && ready),
                    On(Ui.Button("Create", () => bot.CreateParty(this.session.SelectedMode, Log("create party or room"))), bot.IsIdle),
                    On(Ui.Button("Quick play", () => bot.QuickPlay(this.session.SelectedMode, this.region.value, this.buildGroup.value, Log("quick play"))), bot.IsIdle && !this.IsRoomMode),
                    On(Ui.Button("Leave pool", () => bot.CancelSearch(Log("leave pool"))), bot.HasTicket),
                    On(Ui.Button("Start room", () => bot.StartRoom(Log("start room"))), inParty && leads && this.IsRoomMode),
                    On(Ui.Button("Leave party", () => bot.LeaveParty(Log("leave party"))), bot.HasParty),
                    On(Ui.Button("Copy code", () => GUIUtility.systemCopyBuffer = bot.PlayerCode), bot.PlayerCode.Length > 0),
                    Ui.Button("Remove", () => this.session.RemoveBot(bot), "btn-danger"));
                actions.AddToClassList("wrap-row");
                card.Add(options);
                card.Add(actions);
                this.botList.Add(card);
            }
        }

        // ── Tests ───────────────────────────────────────────────────────────────

        private void BindTests()
        {
            this.runSolo.clicked += () => this.RunTests(false);
            this.runBots.clicked += () => this.RunTests(true);
            this.stopTests.clicked += () => this.tests?.Stop();
            if (this.session.LobbyTests == null) return;
            this.tests = this.session.LobbyTests;
            this.tests.Changed += this.DrawTests;
            this.DrawTests();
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
            this.tests = this.session.LobbyTests = new MatchmakingTestRunner(this.session, mode, this.region.value, this.buildGroup.value);
            this.tests.Changed += this.DrawTests;
            if (withBots) this.tests.RunBots();
            else this.tests.RunSolo();
            this.DrawTests();
        }

        private void DrawTests()
        {
            if (this == null) return;
            this.DrawActions();
            Ui.DrawTests(this.tests, this.testStatus, this.testList);
            // The bot tests end by starting a match; it goes on in 3-match.
            if (!this.tests.Running) this.TryEnterMatch();
        }

        private void AddLog(DemoLogEntry entry)
        {
            if (!entry.InMatch) this.log.Insert(0, Ui.LogLine(entry));
        }
    }
}
