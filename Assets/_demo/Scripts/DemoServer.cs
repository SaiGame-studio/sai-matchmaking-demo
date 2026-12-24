using SaiGame.Services;
using UnityEngine;

namespace SaiGame.MatchmakingDemo
{
    /// <summary>
    /// Keeps the demo on the production Sai Server. Every scene calls Enforce before it talks to
    /// the server, so an endpoint override left in .env cannot send it anywhere else.
    /// </summary>
    public static class DemoServer
    {
        public const string Url = SaiServer.PRODUCTION_BASE_URL;

        private const string SessionServerKey = "MatchmakingDemo.SessionServer";

        /// <summary>Points SaiServer at production. False means nothing may be sent.</summary>
        public static bool Enforce(out string error)
        {
            error = SaiServer.Instance == null ? "SaiServer is missing from the scene." : null;
            if (error != null) return false;
            if (SaiServer.Instance.BaseUrl != Url || SaiServer.Instance.ServerEndpointOverride.Length > 0)
                SaiServer.Instance.SetServerEndpointOverride(Url);
            return true;
        }

        /// <summary>Drops a session saved by another server, so its tokens are never sent to this one.</summary>
        public static void DropForeignSession()
        {
            if (PlayerPrefs.GetString(SessionServerKey) == Url) return;
            SaiServer.Instance.SetLoginData("", "", 0);
            SaiAuthTokenStorage.Clear();
            PlayerPrefs.SetString(SessionServerKey, Url);
            PlayerPrefs.Save();
        }
    }
}
