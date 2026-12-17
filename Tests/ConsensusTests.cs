using ServerApp;
using Xunit;

namespace Tests;

public class ConsensusTests
{
    [Fact]
    public void DefaultClusterCreatesFiveDistinctConnectedFollowers()
    {
        var cluster = new ConsensusCluster();

        Assert.Equal(5, cluster.Nodes.Count);
        Assert.Equal(5, cluster.Nodes.Select(node => node.Id).Distinct().Count());
        Assert.All(cluster.Nodes, node =>
        {
            Assert.Equal(ConsensusNodeState.Available, node.State);
            Assert.Equal(ConsensusNodeRole.Follower, node.Role);
            Assert.Equal(4, node.PeerIds.Count);
        });
    }

    [Fact]
    public void ClusterRejectsDuplicateNodeIds()
    {
        Assert.Throws<ArgumentException>(() => new ConsensusCluster(new[] { 1, 1, 2 }));
    }

    [Fact]
    public void ElectionChoosesHighestAvailableNodeAndOnlyOneLeader()
    {
        var cluster = new ConsensusCluster();
        cluster.SetNodeAvailability(5, available: false);

        ConsensusElectionResult result = cluster.ElectLeader();

        Assert.True(result.Elected);
        Assert.Equal(4, result.LeaderId);
        Assert.Single(cluster.Nodes, node => node.Role == ConsensusNodeRole.Leader);
        Assert.Equal(
            ConsensusNodeRole.Follower,
            Assert.Single(cluster.Nodes, node => node.Id == 5).Role);
    }

    [Fact]
    public void FailingLeaderTriggersReelectionAndHeartbeatReportsNoResponse()
    {
        var cluster = new ConsensusCluster();
        Assert.Equal(5, cluster.ElectLeader().LeaderId);

        cluster.SetNodeAvailability(5, available: false);

        Assert.Equal(4, cluster.GetStatus().LeaderId);
        Assert.False(cluster.CheckHeartbeat(2, 5));
        Assert.Contains(cluster.Logs, entry => entry.Action == "NO RESPONSE" && entry.NodeId == 5);
        Assert.Contains(cluster.Logs, entry => entry.Action == "HEARTBEAT TIMEOUT" && entry.NodeId == 5);
        Assert.Single(cluster.Nodes, node => node.Role == ConsensusNodeRole.Leader);
    }
}
