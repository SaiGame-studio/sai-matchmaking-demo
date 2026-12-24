using UnityEngine.SceneManagement;

namespace SaiGame.MatchmakingDemo
{
    public static class DemoScenes
    {
        public const string Login = "0-login";
        public const string Lobby = "1-lobby";
        public const string Match = "3-match";

        public static bool IsMatch => SceneManager.GetActiveScene().name == Match;

        public static void Load(string scene)
        {
            if (SceneManager.GetActiveScene().name != scene) SceneManager.LoadScene(scene);
        }
    }
}
