using System;
using System.Linq;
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

        /// <summary>Wires tab buttons to panels, opens the first one and returns the function that opens a tab.</summary>
        public static Action<int> Tabs(VisualElement root, string[] tabs, string[] panels)
        {
            void Select(int selected)
            {
                for (int i = 0; i < tabs.Length; i++)
                {
                    root.Q<Button>(tabs[i]).EnableInClassList("tab-active", i == selected);
                    Show(root.Q(panels[i]), i == selected);
                }
            }
            for (int i = 0; i < tabs.Length; i++)
            {
                int index = i;
                root.Q<Button>(tabs[i]).clicked += () => Select(index);
            }
            Select(0);
            return Select;
        }

        public static Toggle Toggle(string text, bool value, Action<bool> changed)
        {
            var toggle = new Toggle { text = text, value = value };
            toggle.RegisterValueChangedCallback(e => changed(e.newValue));
            return toggle;
        }

        public static void DrawTests(MatchmakingTestRunner tests, Label status, VisualElement list)
        {
            int Count(TestOutcome outcome) => tests.Results.Count(r => r.Outcome == outcome);
            status.text = $"{(tests.Running ? "Running" : "Done")}: {Count(TestOutcome.Pass)} passed, {Count(TestOutcome.Fail)} failed, {Count(TestOutcome.Skip)} skipped";
            list.Clear();
            foreach (TestResult result in tests.Results)
            {
                if (result.Outcome == TestOutcome.Group)
                {
                    list.Add(Text(result.Name, "group"));
                    continue;
                }
                string tag = result.Outcome == TestOutcome.Pass ? "tag-ok" : result.Outcome == TestOutcome.Fail ? "tag-bad" : "tag-warn";
                var body = new VisualElement();
                body.AddToClassList("grow");
                body.Add(Text(result.Name, "wrap"));
                if (!string.IsNullOrEmpty(result.Detail)) body.Add(Text(result.Detail, "muted", "wrap"));
                list.Add(Row(Text(result.Outcome.ToString(), "tag", tag), body));
            }
        }

        public static VisualElement LogLine(DemoLogEntry entry)
        {
            string kind = "log-" + entry.Kind.ToString().ToLowerInvariant();
            return Text($"{entry.Time:HH:mm:ss}  {entry.Text}", "log-line", kind);
        }
    }
}
