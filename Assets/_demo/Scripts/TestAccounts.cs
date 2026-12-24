using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace SaiGame.MatchmakingDemo
{
    /// <summary>
    /// Test accounts of the production server, kept next to the Assets folder (or next to a build's data
    /// folder) in a git-ignored file: one username=password per line, # starts a comment.
    /// </summary>
    public static class TestAccounts
    {
        public const string FileName = ".env.testaccounts.production";

        public static List<KeyValuePair<string, string>> Load()
        {
            var accounts = new List<KeyValuePair<string, string>>();
            string path = Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? "", FileName);
            if (!File.Exists(path)) return accounts;
            foreach (string raw in File.ReadAllLines(path))
            {
                string line = raw.Trim();
                int split = line.IndexOf('=');
                if (line.StartsWith("#") || split <= 0) continue;
                accounts.Add(new KeyValuePair<string, string>(line.Substring(0, split).Trim(), line.Substring(split + 1).Trim()));
            }
            return accounts;
        }
    }
}
