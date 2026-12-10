using System;
using System.Collections.Generic;

namespace UnityGitControl.Core
{
    public sealed class SyncComparison
    {
        public readonly RepositoryState Local;
        public readonly IReadOnlyList<string> Remotes;
        public readonly string Remote, Branch, TrackingRef, Tip, EndpointIdentity;
        public readonly int Ahead, Behind;
        public readonly string Incoming, Outgoing;
        public readonly bool FollowUpstream, CanPushEndpoint;

        public SyncComparison(RepositoryState local, string[] remotes, string remote, string branch,
            string trackingRef, string tip, string endpointIdentity, bool followUpstream, bool canPushEndpoint,
            int ahead, int behind, string incoming, string outgoing)
        {
            Local = local;
            Remotes = Array.AsReadOnly((string[])remotes.Clone());
            Remote = remote;
            Branch = branch;
            TrackingRef = trackingRef;
            Tip = tip;
            EndpointIdentity = endpointIdentity;
            FollowUpstream = followUpstream;
            CanPushEndpoint = canPushEndpoint;
            Ahead = ahead;
            Behind = behind;
            Incoming = incoming;
            Outgoing = outgoing;
        }

        public bool SameTarget(SyncComparison other) => other != null && Local.Root == other.Local.Root
            && Local.Branch == other.Local.Branch && Local.Head == other.Local.Head && Remote == other.Remote
            && Branch == other.Branch && TrackingRef == other.TrackingRef && EndpointIdentity == other.EndpointIdentity;
    }
}
