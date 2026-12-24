using System;

namespace SaiGame.MatchmakingDemo
{
    public enum DemoLogKind { Info, Ok, Warn, Error, Match }

    public sealed class DemoLogEntry
    {
        public readonly DateTime Time = DateTime.Now;
        public readonly DemoLogKind Kind;
        public readonly string Text;

        /// <summary>Belongs to 3-match; the lobby log leaves it out.</summary>
        public readonly bool InMatch;

        public DemoLogEntry(DemoLogKind kind, string text, bool inMatch)
        {
            this.InMatch = inMatch;
            this.Kind = kind;
            this.Text = text;
        }
    }
}
