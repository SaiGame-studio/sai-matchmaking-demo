using System;
using UnityEngine.UIElements;

namespace SaiGame.MatchmakingDemo
{
    /// <summary>Small builders for the rows the screens create at runtime.</summary>
    public static class Ui
    {
        public static VisualElement Row(params VisualElement[] children)
        {
            var row = new VisualElement();
            row.AddToClassList("row");
            foreach (VisualElement child in children) row.Add(child);
            return row;
        }

        public static Label Text(string text, params string[] classes)
        {
            var label = new Label(text) { enableRichText = false };
            foreach (string name in classes) label.AddToClassList(name);
            return label;
        }

        public static Button Button(string text, Action clicked, params string[] classes)
        {
            var button = new Button(clicked) { text = text };
            button.AddToClassList("btn");
            button.AddToClassList("btn-small");
            foreach (string name in classes) button.AddToClassList(name);
            return button;
        }

        public static void Show(VisualElement element, bool visible) => element.EnableInClassList("hidden", !visible);

        public static string Dash(string value) => string.IsNullOrEmpty(value) ? "-" : value;

        public static string ShortId(string id) => string.IsNullOrEmpty(id) ? "-" : id.Length > 13 ? "..." + id.Substring(id.Length - 8) : id;

        public static VisualElement LogLine(DemoLogEntry entry)
        {
            string kind = "log-" + entry.Kind.ToString().ToLowerInvariant();
            return Text($"{entry.Time:HH:mm:ss}  {entry.Text}", "log-line", kind);
        }
    }
}
