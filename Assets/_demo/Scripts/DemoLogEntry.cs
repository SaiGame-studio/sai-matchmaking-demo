using System;

namespace SaiGame.MatchmakingDemo
{
    public enum DemoLogKind { Info, Ok, Error, Match }

    public sealed class DemoLogEntry
    {
        public readonly DateTime Time = DateTime.Now;
        public readonly DemoLogKind Kind;
        public readonly string Text;

        public DemoLogEntry(DemoLogKind kind, string text)
        {
            this.Kind = kind;
            this.Text = text;
        }
    }
}
