using ArtifactServer.Application.Notifications;

namespace ArtifactServer.Tests;

public class ChangeFeedTests
{
    private static readonly ChangeEvent Change = new(ChangeKind.FormUpdated, Guid.NewGuid());

    [Fact]
    public void Subscribers_receive_changes_until_disposed()
    {
        var feed = new ChangeFeed();
        var received = new List<ChangeEvent>();
        var subscription = feed.Subscribe(received.Add);

        feed.Publish(Change);
        subscription.Dispose();
        subscription.Dispose();
        feed.Publish(Change);

        Assert.Equal([Change], received);
        Assert.Equal(0, feed.SubscriberCount);
    }

    [Fact]
    public void A_failing_subscriber_does_not_stop_the_others_or_the_publisher()
    {
        var feed = new ChangeFeed();
        var received = 0;
        using var failing = feed.Subscribe(_ => throw new InvalidOperationException());
        using var counting = feed.Subscribe(_ => received++);

        feed.Publish(Change);

        Assert.Equal(1, received);
    }

    [Fact]
    public void Disposing_one_subscription_keeps_an_identical_handler_registered_twice()
    {
        var feed = new ChangeFeed();
        var received = 0;
        Action<ChangeEvent> handler = _ => received++;
        var first = feed.Subscribe(handler);
        using var second = feed.Subscribe(handler);

        first.Dispose();
        feed.Publish(Change);

        Assert.Equal(1, received);
    }
}
