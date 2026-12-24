using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using SaiGame.Services;
using UnityEngine;
using UnityEngine.Networking;

namespace SaiGame.MatchmakingDemo
{
    /// <summary>
    /// A second real player inside this client: its own account, token, sync loop and match log.
    /// It lets one Editor test every multi-player case. Passwords stay in memory only while signing in.
    /// </summary>
    public sealed class BotClient
    {
        private const int MinPollMs = 1000;
        private const int MaxPollMs = 10000;
        private const float AloneSeconds = 20f;

        [Serializable] private class RefreshBody { public string refresh_token; }

        private readonly DemoSession host;
        private string accessToken = "";
        private string refreshToken = "";
        private float tokenExpiresAt;
        private bool hasState;
        private bool refreshing;
        private bool commandBusy;
        private float nextAttackAt;
        private float aloneSince = -1f;
        private readonly HashSet<string> attempted = new HashSet<string>();
        private Coroutine loop;

        public readonly string Username;
        public string ProfileId { get; private set; } = "";
        public string PlayerCode { get; private set; } = "";
        public string Status { get; private set; } = "Signing in...";
        public bool Online { get; private set; }
        public MatchmakingSyncResponse State { get; private set; }
        public MatchSimulation Match { get; private set; }

        public bool AutoReady = true;
        public bool AutoAccept = true;
        /// <summary>Stops every request, so the server marks the seat disconnected after about 30 seconds.</summary>
        public bool Silent;

        public bool HasParty => !string.IsNullOrEmpty(this.State?.party?.party_id);
        public bool HasTicket => !string.IsNullOrEmpty(this.State?.ticket_id);
        public bool HasMatch => !string.IsNullOrEmpty(this.State?.match_id);

        public bool IsIdle => this.Online && this.State != null && !this.HasParty && !this.HasTicket && !this.HasMatch;

        public BotClient(DemoSession host, string username)
        {
            this.host = host;
            this.Username = username;
        }

        // ── Account ─────────────────────────────────────────────────────────────

        public void SignIn(string password, Action<string> done)
        {
            string body = JsonUtility.ToJson(new LoginRequest { username = this.Username, password = password });
            this.SendRaw("POST", "/api/v1/auth/login", body, json =>
            {
                LoginResponse login = JsonUtility.FromJson<LoginResponse>(json);
                if (string.IsNullOrEmpty(login?.access_token))
                {
                    this.Fail("This account needs 2FA; bots need an account without it.", done);
                    return;
                }
                this.SetTokens(login);
                this.LoadProgress(login.user?.id, done);
            }, error => this.Fail(ApiError.Short(error), done));
        }

        private void LoadProgress(string userId, Action<string> done)
        {
            string gameId = SaiServer.Instance.GameId;
            string body = $"{{\"user_id\":\"{userId}\",\"game_id\":\"{gameId}\",\"experience\":0,\"gold\":0,\"game_data\":{{}}}}";
            this.SendRaw("POST", $"/api/v1/games/{gameId}/gamer-progress", body, json =>
            {
                this.ProfileId = JsonUtility.FromJson<GamerProgressData>(json)?.id ?? "";
                if (this.ProfileId == SaiServer.Instance.GamerProgress.CurrentProgress?.id)
                {
                    this.Fail("This is the account you are playing with. Use another one.", done);
                    return;
                }
                this.Online = true;
                this.Status = "Online";
                this.loop = this.host.StartCoroutine(this.Loop());
                this.GetPlayerCode(null);
                done?.Invoke(null);
                this.host.NotifyBots();
            }, error => this.Fail(ApiError.Short(error), done));
        }

        private void Fail(string error, Action<string> done)
        {
            this.Online = false;
            this.Status = error;
            this.host.NotifyBots();
            done?.Invoke(error);
        }

        private void SetTokens(LoginResponse login)
        {
            this.accessToken = login.access_token;
            this.refreshToken = login.refresh_token;
            this.tokenExpiresAt = Time.realtimeSinceStartup + Mathf.Max(60, login.expires_in);
        }

        public void Stop()
        {
            this.Online = false;
            if (this.loop != null) this.host.StopCoroutine(this.loop);
            this.loop = null;
        }

        // ── Loop ────────────────────────────────────────────────────────────────

        private IEnumerator Loop()
        {
            int failures = 0;
            while (this.Online)
            {
                if (!this.Silent)
                {
                    if (this.tokenExpiresAt - Time.realtimeSinceStartup < 60f) yield return this.Refresh();
                    bool done = false;
                    string failure = null;
                    if (this.Match != null && !this.Match.IsClosed && this.State?.state == "in_progress")
                        MatchCommands.Poll(this.SubmitAction, this.Match, error =>
                        {
                            failure = error;
                            done = true;
                            this.PlayMatch();
                            if (this.Match == null || this.Match.IsClosed || (error != null && error.Contains("MATCH_ACTION_LOG_NOT_FOUND")))
                                this.Sync(null);
                        });
                    else this.Sync(error => { failure = error; done = true; });
                    while (!done) yield return null;
                    failures = failure == null ? 0 : Mathf.Min(failures + 1, 4);
                }
                int wait = this.State != null && this.State.poll_after_ms > 0 ? this.State.poll_after_ms : 2000;
                wait = Mathf.Clamp(wait, MinPollMs, MaxPollMs) + failures * 1000;
                yield return new WaitForSecondsRealtime(wait / 1000f);
            }
        }

        private IEnumerator Refresh()
        {
            if (this.refreshing || string.IsNullOrEmpty(this.refreshToken)) yield break;
            this.refreshing = true;
            bool done = false;
            this.SendRaw("POST", "/api/v1/auth/refresh", JsonUtility.ToJson(new RefreshBody { refresh_token = this.refreshToken }), json =>
            {
                this.SetTokens(JsonUtility.FromJson<LoginResponse>(json));
                done = true;
            }, error =>
            {
                // Try again on a later poll instead of on every one.
                this.tokenExpiresAt = Time.realtimeSinceStartup + 90f;
                this.host.Write(DemoLogKind.Error, $"[{this.Username}] token refresh: {ApiError.Short(error)}");
                done = true;
            });
            while (!done) yield return null;
            this.refreshing = false;
        }

        public void Sync(Action<string> done)
        {
            string body = this.hasState ? JsonUtility.ToJson(new MatchmakingSyncRequest { known_version = this.State.version }) : "";
            this.Command("POST", "/sync", body, done);
        }

        private void ApplyState(MatchmakingSyncResponse next)
        {
            if (next == null) return;
            if (next.unchanged && this.hasState) this.State.poll_after_ms = next.poll_after_ms;
            else
            {
                this.State = next;
                this.hasState = true;
            }
            if (this.HasMatch && this.State.state == "in_progress")
            {
                if (this.Match == null || this.Match.MatchId != this.State.match_id)
                    this.Match = new MatchSimulation(this.State.match_id, this.State.seat, this.State.team, this.State.team_setup, this.State.player_count);
            }
            else this.Match = null;
            this.React();
            this.host.NotifyBots();
        }

        /// <summary>Accepts invites and readies up once per roster, so a refused call is not repeated on every poll.</summary>
        private void React()
        {
            if (this.Silent) return;
            if (!this.HasParty && this.AutoAccept && this.State.invites != null)
            {
                MatchmakingInvite invite = this.State.invites.FirstOrDefault(i => !string.IsNullOrEmpty(i?.party_id));
                if (invite != null && this.attempted.Add("invite" + invite.party_id + invite.expires_at)) this.AcceptInvite(invite.party_id, null);
                return;
            }
            if (!this.HasParty || !this.AutoReady || this.HasTicket || this.HasMatch) return;
            MatchmakingPartyMember me = this.State.party.members?.FirstOrDefault(m => m.profile_id == this.ProfileId);
            if (me != null && !me.ready && this.attempted.Add("ready" + this.State.party.party_id + this.State.party.roster_revision))
                this.SetReady(true, null);
        }

        // ── Match ───────────────────────────────────────────────────────────────

        private void PlayMatch()
        {
            MatchSimulation match = this.Match;
            if (match == null || match.IsClosed) return;
            this.LeaveWhenAlone(match);
            if (!match.JoinSent && !match.IsEnding)
            {
                match.JoinSent = true;
                MatchCommands.Append(this.SubmitAction, match, MatchSimulation.JoinAction, this.Username, error => this.host.WriteResult($"[{this.Username}] join action", error, true));
            }
            this.host.ReportMatch(match, this.SubmitEvent);
            if (match.IsEnding)
            {
                if (this.host.AutoFinish && match.NeedsMyVote) this.Finish(null);
                return;
            }
            SeatState me = match.Find(match.MySeat);
            if (!this.host.BotsAttack || me == null || !me.IsAlive || this.commandBusy || Time.time < this.nextAttackAt) return;
            List<SeatState> targets = match.Seats.Where(s => s.IsAlive && s != me).ToList();
            // Coop and neutral matches put everyone on one team; there the bots fight each other.
            if (targets.Any(s => s.Team != me.Team)) targets.RemoveAll(s => s.Team == me.Team && s.Team.Length > 0);
            if (targets.Count == 0) return;
            this.nextAttackAt = Time.time + UnityEngine.Random.Range(1.5f, 3.5f);
            this.commandBusy = true;
            string target = targets[UnityEngine.Random.Range(0, targets.Count)].Seat;
            MatchCommands.Append(this.SubmitAction, match, MatchSimulation.HitAction, target, error =>
            {
                this.commandBusy = false;
                if (error != null) this.host.WriteResult($"[{this.Username}] hit {target}", error, true);
            });
        }

        /// <summary>
        /// Bots are controlled from 3-match, so once the player is no longer in the match nobody could
        /// end it for them. The wait covers the time until the player's own sync finds the match.
        /// </summary>
        private void LeaveWhenAlone(MatchSimulation match)
        {
            if (this.host.PlayerIsIn(match.MatchId)) this.aloneSince = -1f;
            else if (this.aloneSince < 0f) this.aloneSince = Time.realtimeSinceStartup;
            else if (Time.realtimeSinceStartup - this.aloneSince > AloneSeconds && this.attempted.Add("leave" + match.MatchId))
                this.LeaveMatch(error => this.host.WriteResult($"[{this.Username}] leaves the match without the player", error, true));
        }

        public void Finish(Action<string> done)
        {
            if (this.Match == null)
            {
                done?.Invoke("No current match.");
                return;
            }
            MatchSimulation match = this.Match;
            match.FinishSending = true;
            MatchCommands.Finish(this.SubmitAction, match, error =>
            {
                match.FinishSending = false;
                this.host.WriteResult($"[{this.Username}] finish vote", error, true);
                this.Sync(null);
                done?.Invoke(error);
            });
        }

        public void LeaveMatch(Action<string> done)
        {
            if (!this.HasMatch)
            {
                done?.Invoke("No current match.");
                return;
            }
            this.SubmitAction(new MatchActionRequest { command = "leave", match_id = this.State.match_id, request_id = MatchmakingRequestId.New() },
                _ => this.Sync(done), error => done?.Invoke(error));
        }

        public void SubmitAction(MatchActionRequest request, Action<MatchActionLogResponse> onSuccess, Action<string> onError) =>
            this.Send("POST", "/matches/actions", JsonUtility.ToJson(request),
                json => onSuccess?.Invoke(JsonUtility.FromJson<MatchActionLogResponse>(json)), onError);

        private void SubmitEvent(string matchId, string type, string content, Action<string> done) =>
            this.Send("POST", "/matches/events", JsonUtility.ToJson(new MatchEventRequest
            { match_id = matchId, event_key = MatchEvents.ToEventKey(content), event_type = type, data = content }),
                _ => done?.Invoke(null), done);

        // ── Party, room and pool ────────────────────────────────────────────────

        public void JoinCode(string code, Action<string> done) => this.Join(new JoinRoomRequest { invite_code = code }, true, done);

        public void JoinRoom(string roomId, string code, Action<string> done) =>
            this.Join(new JoinRoomRequest { room_id = roomId, invite_code = code ?? "" }, false, done);

        private void Join(JoinRoomRequest request, bool codeOnly, Action<string> done)
        {
            request.request_id = MatchmakingRequestId.New();
            // JsonUtility writes unset strings as "", and an empty room_id is not a room.
            string body = codeOnly
                ? JsonUtility.ToJson(new JoinPartyRequest { request_id = request.request_id, invite_code = request.invite_code })
                : JsonUtility.ToJson(request);
            this.Send("POST", "/parties/join", body, _ => this.Sync(done), error => done?.Invoke(error));
        }

        /// <summary>
        /// Asks for a seat in a running match: through its room, or through the pool for a pool mode.
        /// Whether the mode allows joining in progress is left to the server.
        /// </summary>
        public void JoinRunningMatch(MatchmakingSyncResponse match, string roomCode, Action<string> done)
        {
            MatchmakingMode mode = match.mode;
            if (mode?.matching_style == "room") this.JoinRoom(match.party?.party_id, roomCode, done);
            else this.QuickPlay(mode?.mode_key ?? match.party?.mode_key, mode?.regions?.FirstOrDefault() ?? "", mode?.build_groups?.FirstOrDefault() ?? "", done);
        }

        public void CreateParty(string modeKey, Action<string> done) =>
            this.Send("POST", "/parties", JsonUtility.ToJson(new CreatePartyRequest { request_id = MatchmakingRequestId.New(), mode_key = modeKey }),
                _ => this.Sync(done), error => done?.Invoke(error));

        public void QuickPlay(string modeKey, string region, string build, Action<string> done) =>
            this.Command("POST", "/tickets", JsonUtility.ToJson(new QuickPlayRequest
            { request_id = MatchmakingRequestId.New(), mode_key = modeKey, gameplay_region = region, build_group = build }), done);

        public void CancelSearch(Action<string> done)
        {
            if (this.HasTicket) this.Command("DELETE", "/tickets/" + this.State.ticket_id, null, done);
            else done?.Invoke("No active search.");
        }

        public void SetReady(bool ready, Action<string> done) => this.PartyCommand("PUT", "ready", party =>
            JsonUtility.ToJson(new PartyReadyRequest { party_id = party.party_id, roster_revision = party.roster_revision, ready = ready }), done);

        public void LeaveParty(Action<string> done) => this.PartyCommand("POST", "leave", PartyRef, done);

        public void StartRoom(Action<string> done) => this.PartyCommand("POST", "start", PartyRef, done);

        public void TransferLeader(string profileId, Action<string> done) => this.PartyCommand("POST", "transfer-leader", party =>
            JsonUtility.ToJson(new PartyTargetRequest { party_id = party.party_id, roster_revision = party.roster_revision, profile_id = profileId }), done);

        public void AcceptInvite(string partyId, Action<string> done) =>
            this.Command("POST", "/parties/invites/accept", JsonUtility.ToJson(new PartyInviteRequest { party_id = partyId }), done);

        public void DeclineInvite(string partyId, Action<string> done) =>
            this.Command("POST", "/parties/invites/decline", JsonUtility.ToJson(new PartyInviteRequest { party_id = partyId }), done);

        public void GetPlayerCode(Action<string> done) => this.Send("GET", "/player-code", null, json =>
        {
            this.PlayerCode = JsonUtility.FromJson<PlayerCodeResponse>(json)?.player_code ?? "";
            this.host.NotifyBots();
            done?.Invoke(null);
        }, error => done?.Invoke(error));

        private static string PartyRef(MatchmakingParty party) =>
            JsonUtility.ToJson(new PartyRefRequest { party_id = party.party_id, roster_revision = party.roster_revision });

        private void PartyCommand(string method, string path, Func<MatchmakingParty, string> body, Action<string> done)
        {
            if (this.HasParty) this.Command(method, "/parties/current/" + path, body(this.State.party), done);
            else done?.Invoke("No current party.");
        }

        // ── Transport ───────────────────────────────────────────────────────────

        /// <summary>A call whose response is the new matchmaking state.</summary>
        private void Command(string method, string path, string body, Action<string> done) => this.Send(method, path, body, json =>
        {
            this.ApplyState(JsonUtility.FromJson<MatchmakingSyncResponse>(json));
            done?.Invoke(null);
        }, error =>
        {
            if (path != "/sync")
            {
                // A caller with a callback reports the error itself.
                if (done == null) this.host.Write(DemoLogKind.Error, $"[{this.Username}] {method} {path}: {ApiError.Short(error)}");
                this.Sync(null);
            }
            done?.Invoke(error);
        });

        private void Send(string method, string path, string body, Action<string> onSuccess, Action<string> onError) =>
            this.SendRaw(method, $"/api/v1/player/games/{SaiServer.Instance.GameId}/multiplayer{path}", body, onSuccess, onError);

        private void SendRaw(string method, string endpoint, string body, Action<string> onSuccess, Action<string> onError) =>
            this.host.StartCoroutine(this.SendCoroutine(method, endpoint, body, onSuccess, onError));

        private IEnumerator SendCoroutine(string method, string endpoint, string body, Action<string> onSuccess, Action<string> onError)
        {
            if (!DemoServer.Enforce(out string blocked))
            {
                onError?.Invoke(blocked);
                yield break;
            }
            using var request = new UnityWebRequest(DemoServer.Url + endpoint, method) { downloadHandler = new DownloadHandlerBuffer(), timeout = 15 };
            request.SetRequestHeader(SaiServer.CLIENT_VERSION_HEADER, $"{SaiServer.CLIENT_NAME}/{SaiServer.PACKAGE_VERSION}");
            request.SetRequestHeader(SaiServer.CLIENT_ID_HEADER, SaiServer.Instance.GameId);
            if (this.accessToken.Length > 0) request.SetRequestHeader("Authorization", "Bearer " + this.accessToken);
            if (body != null && method != "GET" && method != "DELETE")
            {
                request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(body));
                request.SetRequestHeader("Content-Type", "application/json");
            }
            yield return request.SendWebRequest();
            string text = request.downloadHandler.text;
            if (request.result == UnityWebRequest.Result.Success) onSuccess?.Invoke(text);
            else onError?.Invoke($"{method} {endpoint} failed: {request.error}\nResponse Code: {request.responseCode}\nRaw Data: {text}");
        }
    }
}
