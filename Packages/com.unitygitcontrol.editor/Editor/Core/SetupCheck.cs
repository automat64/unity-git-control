namespace UnityGitControl.Core
{
    public enum SetupStatus { Ready, Advisory, Blocked }

    public sealed class SetupCheck
    {
        public readonly string Name, Detail;
        public readonly SetupStatus Status;

        public SetupCheck(string name, SetupStatus status, string detail)
        {
            Name = name;
            Status = status;
            Detail = detail;
        }
    }
}
