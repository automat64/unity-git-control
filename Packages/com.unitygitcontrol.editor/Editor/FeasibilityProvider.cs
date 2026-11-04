using UnityEditor.VersionControl;

namespace UnityGitControl.Editor
{
    [VersionControl("UnityGitControlProbe", "Unity Git Control (M1 probe)")]
    internal sealed class FeasibilityProvider : VersionControlObject
    {
        public override void OnDeactivate() => StatusProbe.Clear();
    }
}
