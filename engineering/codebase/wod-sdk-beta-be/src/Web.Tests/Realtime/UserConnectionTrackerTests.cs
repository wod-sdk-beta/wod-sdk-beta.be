using System.Security.Claims;
using AwesomeAssertions;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using WoD.Sdk.Beta.Be.Realtime.SignalR;

namespace WoD.Sdk.Beta.Be.Web.Tests.Realtime;

/// <summary>The presence contract: the in-memory tracker, and the hub that feeds it from connect and disconnect.</summary>
public sealed class UserConnectionTrackerTests
{
    [Fact]
    public void Tracker_ShouldKeepAUserOnlineUntilTheirLastConnectionLeaves()
    {
        var tracker = new InMemoryUserConnectionTracker();

        tracker.Track("ada", "c1");
        tracker.Track("ada", "c2");
        tracker.Track("ada", "c2"); // a repeat is one connection, not two
        tracker.GetConnections("ada").Should().BeEquivalentTo(["c1", "c2"]);

        tracker.Untrack("ada", "c1");
        tracker.IsOnline("ada").Should().BeTrue();
        tracker.Untrack("ada", "c2");

        tracker.IsOnline("ada").Should().BeFalse();
        tracker.GetConnections("ada").Should().BeEmpty();
        tracker.OnlineUsers.Should().BeEmpty("an emptied bucket leaves no ghost user");
    }

    [Fact]
    public void Tracker_ShouldTreatUntrackingAnUnknownUserOrConnectionAsANoOp()
    {
        var tracker = new InMemoryUserConnectionTracker();
        tracker.Track("ada", "c1");

        tracker.Untrack("nobody", "c1");
        tracker.Untrack("ada", "unknown");

        tracker.GetConnections("ada").Should().Equal("c1");
        tracker.OnlineUsers.Should().Equal("ada");
    }

    [Fact]
    public void Tracker_ShouldMatchUserIdsExactly_AndRefuseBlankIds()
    {
        var tracker = new InMemoryUserConnectionTracker();
        tracker.Track("Ada", "c1");

        tracker.IsOnline("ada").Should().BeFalse("ids are compared ordinally");
        tracker.Invoking(t => t.Track(" ", "c1")).Should().Throw<ArgumentException>();
        tracker.Invoking(t => t.Track("ada", "")).Should().Throw<ArgumentException>();
        tracker.Invoking(t => t.IsOnline(null!)).Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Tracker_ShouldNotLoseConnections_UnderConcurrentTrackAndUntrack()
    {
        var tracker = new InMemoryUserConnectionTracker();

        Parallel.For(0, 400, i =>
        {
            tracker.Track("ada", $"keep-{i}");
            tracker.Track("ada", $"drop-{i}");
            tracker.Untrack("ada", $"drop-{i}");
        });

        tracker.GetConnections("ada").Should().HaveCount(400).And.OnlyContain(id => id.StartsWith("keep-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PresenceHub_ShouldTrackOnConnectAndUntrackOnDisconnect()
    {
        var tracker = new InMemoryUserConnectionTracker();
        using var first = Hub(tracker, "ada", "c1");
        using var second = Hub(tracker, "ada", "c2");

        await first.OnConnectedAsync();
        await second.OnConnectedAsync();
        tracker.GetConnections("ada").Should().BeEquivalentTo(["c1", "c2"]);

        await first.OnDisconnectedAsync(exception: null);
        tracker.IsOnline("ada").Should().BeTrue();
        await second.OnDisconnectedAsync(new InvalidOperationException("dropped"));

        tracker.IsOnline("ada").Should().BeFalse("a faulted disconnect still untracks");
    }

    [Fact]
    public async Task PresenceHub_ShouldNotTrackAnAnonymousConnection()
    {
        var tracker = new InMemoryUserConnectionTracker();
        using var hub = Hub(tracker, userId: null, "c9");

        await hub.OnConnectedAsync();
        await hub.OnDisconnectedAsync(null);

        tracker.OnlineUsers.Should().BeEmpty();
    }

    [Fact]
    public void PresenceHub_ShouldRefuseANullTracker()
    {
        Action act = () => _ = new TestPresenceHub(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    private static TestPresenceHub Hub(IUserConnectionTracker tracker, string? userId, string connectionId)
        => new(tracker) { Context = new FakeHubContext(userId, connectionId) };

    private sealed class TestPresenceHub(IUserConnectionTracker tracker) : PresenceHub(tracker);

    private sealed class FakeHubContext(string? userId, string connectionId) : HubCallerContext
    {
        public override string ConnectionId { get; } = connectionId;

        public override string? UserIdentifier { get; } = userId;

        public override ClaimsPrincipal? User => null;

        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();

        public override IFeatureCollection Features { get; } = new FeatureCollection();

        public override CancellationToken ConnectionAborted => CancellationToken.None;

        public override void Abort()
        {
        }
    }
}
