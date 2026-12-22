namespace SaiGame.MatchmakingDemo
{
    public enum TestOutcome { Group, Pass, Fail, Skip }

    public sealed class TestResult
    {
        public readonly TestOutcome Outcome;
        public readonly string Name;
        public readonly string Detail;

        public TestResult(TestOutcome outcome, string name, string detail = "")
        {
            this.Outcome = outcome;
            this.Name = name;
            this.Detail = detail;
        }
    }
}
