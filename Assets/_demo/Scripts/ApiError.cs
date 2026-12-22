using System;
using System.Text.RegularExpressions;

namespace SaiGame.MatchmakingDemo
{
    /// <summary>Turns the SDK's multi-line request errors into one readable line.</summary>
    public static class ApiError
    {
        private static readonly Regex Code = new Regex("\"message_code\"\\s*:\\s*\"([^\"]+)\"");
        private static readonly Regex Message = new Regex("\"message\"\\s*:\\s*\"([^\"]+)\"");
        private static readonly Regex Http = new Regex("Response Code: (\\d+)");

        public static int Status(string error)
        {
            Match match = Http.Match(error ?? "");
            return match.Success ? int.Parse(match.Groups[1].Value) : -1;
        }

        public static string Short(string error)
        {
            if (string.IsNullOrEmpty(error)) return "unknown error";
            int status = Status(error);
            Match code = Code.Match(error);
            Match message = Message.Match(error);
            if (status == 0) return $"Cannot reach {LocalServer.Url}. Is the local server running?";
            if (code.Success || message.Success)
            {
                string text = code.Success ? code.Groups[1].Value : "";
                if (message.Success) text += (text.Length > 0 ? ": " : "") + message.Groups[1].Value;
                return status > 0 ? $"{status} {text}" : text;
            }
            string line = error.Replace("\r", " ").Replace("\n", " ").Trim();
            return line.Length > 220 ? line.Substring(0, 220) + "..." : line;
        }

        /// <summary>The sequence number was taken by another player's action: poll and try the next one.</summary>
        public static bool IsConflict(string error) =>
            Status(error) == 409 || (error != null && error.IndexOf("SEQ", StringComparison.Ordinal) >= 0);
    }
}
