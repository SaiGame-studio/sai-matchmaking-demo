using System;
using SaiGame.Services;
using UnityEngine;
using UnityEngine.UIElements;

namespace SaiGame.MatchmakingDemo
{
    /// <summary>Scene 0-login: password, register, 2FA, Google and saved-session sign-in against the local server.</summary>
    [RequireComponent(typeof(UIDocument))]
    public sealed class LoginScreen : MonoBehaviour
    {
        [Tooltip("Must resolve to this machine or a private network. Anything else is blocked.")]
        [SerializeField] private string localServerUrl = LocalServer.DefaultUrl;

        private VisualElement signInPanel, registerPanel, twoFactorPanel, controls;
        private TextField username, password, email, newUsername, newPassword, code;
        private Button googleCancel, resume;
        private Label status, server;
        private GoogleBackendLogin google;
        private bool busy;

        private SaiAuth Auth => SaiServer.Instance.SaiAuth;

        private void Start()
        {
            LocalServer.Configure(this.localServerUrl);
            VisualElement root = GetComponent<UIDocument>().rootVisualElement;
            this.signInPanel = root.Q("signInPanel");
            this.registerPanel = root.Q("registerPanel");
            this.twoFactorPanel = root.Q("twoFactorPanel");
            this.controls = root.Q("controls");
            this.username = root.Q<TextField>("username");
            this.password = root.Q<TextField>("password");
            this.email = root.Q<TextField>("email");
            this.newUsername = root.Q<TextField>("newUsername");
            this.newPassword = root.Q<TextField>("newPassword");
            this.code = root.Q<TextField>("code");
            this.googleCancel = root.Q<Button>("googleCancel");
            this.resume = root.Q<Button>("resume");
            this.status = root.Q<Label>("status");
            this.server = root.Q<Label>("server");

            root.Q<Button>("signIn").clicked += this.SignIn;
            root.Q<Button>("google").clicked += this.GoogleSignIn;
            this.googleCancel.clicked += this.CancelGoogle;
            this.resume.clicked += this.Resume;
            root.Q<Button>("register").clicked += this.Register;
            root.Q<Button>("verify").clicked += this.Verify;
            root.Q<Button>("showRegister").clicked += () => this.ShowPanel(this.registerPanel);
            root.Q<Button>("backFromRegister").clicked += () => this.ShowPanel(this.signInPanel);
            root.Q<Button>("backFromCode").clicked += () => this.ShowPanel(this.signInPanel);
            OnEnter(this.password, this.SignIn);
            OnEnter(this.newPassword, this.Register);
            OnEnter(this.code, this.Verify);

            Ui.Show(this.googleCancel, false);
            this.ShowPanel(this.signInPanel);
            if (!LocalServer.Enforce(out string error))
            {
                this.server.text = "No server";
                this.controls.SetEnabled(false);
                this.SetStatus(error, true);
                return;
            }
            DemoSession.Ensure();
            this.server.text = $"{LocalServer.Url}\nGame {SaiServer.Instance.GameId}";
            Ui.Show(this.resume, this.Auth.HasValidRefreshToken);
            this.google = SaiServer.Instance.GoogleBackendLogin;
            this.google.OnLoginFailure += this.HandleGoogleFailure;
            this.CheckServer();
        }

        private void OnDestroy()
        {
            if (this.google != null) this.google.OnLoginFailure -= this.HandleGoogleFailure;
        }

        private static void OnEnter(TextField field, Action action) => field.RegisterCallback<KeyDownEvent>(e =>
        {
            if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter) action();
        }, TrickleDown.TrickleDown);

        private void CheckServer()
        {
            this.SetStatus("Checking the local server...", false);
            SaiServer.Instance.TestConnection(ok =>
            {
                if (this == null || this.busy) return;
                this.SetStatus(ok ? "Local server is online." : $"Cannot reach {LocalServer.Url}. Start the local server, then sign in.", !ok);
            });
        }

        private void SignIn()
        {
            if (this.username.value.Trim().Length == 0 || this.password.value.Length == 0)
            {
                this.SetStatus("Enter a username and password.", true);
                return;
            }
            if (!this.Begin("Signing in...")) return;
            this.Auth.Login(this.username.value, this.password.value, _ => this.LoadProgress(), this.HandleLoginError);
        }

        private void HandleLoginError(string error)
        {
            if (this.Auth.RequiresTwoFactor)
            {
                this.End("Enter the code from your Authenticator app.", false);
                this.ShowPanel(this.twoFactorPanel);
                this.code.Focus();
            }
            else this.End(ApiError.Short(error), true);
        }

        private void Verify()
        {
            if (this.Begin("Checking the code...")) this.Auth.VerifyTwoFactor(this.code.value, _ => this.LoadProgress(), error => this.End(ApiError.Short(error), true));
        }

        private void Register()
        {
            if (this.email.value.Trim().Length == 0 || this.newUsername.value.Trim().Length == 0 || this.newPassword.value.Length == 0)
            {
                this.SetStatus("Fill in email, username and password.", true);
                return;
            }
            if (!this.Begin("Creating the account...")) return;
            this.Auth.Register(this.email.value, this.newUsername.value.Trim(), this.newPassword.value, _ =>
            {
                this.username.value = this.newUsername.value.Trim();
                this.newPassword.value = "";
                this.ShowPanel(this.signInPanel);
                this.End("Account created. Sign in with it now.", false);
            }, error => this.End(ApiError.Short(error), true));
        }

        private void GoogleSignIn()
        {
            if (!this.Begin("Finish signing in with Google in your browser...")) return;
            this.controls.SetEnabled(false);
            Ui.Show(this.googleCancel, true);
            // Failures, cancel included, arrive through the event; the callback misses cancel.
            this.google.StartLogin(_ =>
            {
                Ui.Show(this.googleCancel, false);
                this.LoadProgress();
            });
        }

        private void CancelGoogle() => this.google.CancelLogin();

        private void HandleGoogleFailure(string reason)
        {
            Ui.Show(this.googleCancel, false);
            this.End(reason == "cancelled" ? "Google sign-in cancelled." : "Google sign-in: " + ApiError.Short(reason), reason != "cancelled");
        }

        private void Resume()
        {
            if (!this.Begin("Restoring the saved session...")) return;
            void Fail(string error)
            {
                Ui.Show(this.resume, this.Auth.HasValidRefreshToken);
                this.End(ApiError.Short(error), true);
            }
            this.Auth.RefreshAuthToken(_ => this.Auth.GetMyProfile(__ => this.LoadProgress(), Fail), Fail);
        }

        /// <summary>The SDK refuses matchmaking calls until GamerProgress is loaded, so a new player gets one here.</summary>
        private void LoadProgress()
        {
            this.SetStatus("Loading player data...", false);
            GamerProgress progress = SaiServer.Instance.GamerProgress;
            progress.GetProgress(_ => this.Enter(), __ =>
                progress.CreateProgress(_ => this.Enter(), error => this.End(ApiError.Short(error), true)));
        }

        private void Enter()
        {
            this.password.value = "";
            DemoSession.Ensure().Write(DemoLogKind.Ok, $"Signed in as {SaiServer.Instance.CurrentUser?.username}");
            DemoScenes.Load(DemoScenes.Lobby);
        }

        private bool Begin(string text)
        {
            if (this.busy) return false;
            if (!LocalServer.Enforce(out string error))
            {
                this.SetStatus(error, true);
                return false;
            }
            this.busy = true;
            this.controls.SetEnabled(false);
            this.SetStatus(text, false);
            return true;
        }

        private void End(string text, bool isError)
        {
            this.busy = false;
            this.controls.SetEnabled(true);
            this.SetStatus(text, isError);
        }

        private void ShowPanel(VisualElement panel)
        {
            Ui.Show(this.signInPanel, panel == this.signInPanel);
            Ui.Show(this.registerPanel, panel == this.registerPanel);
            Ui.Show(this.twoFactorPanel, panel == this.twoFactorPanel);
        }

        private void SetStatus(string text, bool isError)
        {
            this.status.text = text;
            this.status.EnableInClassList("text-error", isError);
        }
    }
}
