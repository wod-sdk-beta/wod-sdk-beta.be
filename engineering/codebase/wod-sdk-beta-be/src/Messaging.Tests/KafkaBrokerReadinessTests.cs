#pragma warning disable CA1707 // the design names these tests Method_Should_When; the suite reports CA1707 for every such name, so this file keeps the phase's warning count flat
using System.Diagnostics;
using AwesomeAssertions;
using Confluent.Kafka;
using Confluent.Kafka.Admin;

namespace WoD.Sdk.Beta.Be.Messaging.Tests;

/// <summary>
/// How a Kafka test class gets its topics onto a broker that has only just started: the create is retried while the broker is still
/// registering, and gives up with the last error. No Docker: the create call is a fake.
/// </summary>
public sealed class KafkaBrokerReadinessTests
{
    private static CreateTopicsException Failure(ErrorCode code, params string[] topics) =>
        new(topics.Select(topic => new CreateTopicReport { Topic = topic, Error = new Error(code) }).ToList());

    [Fact]
    public async Task EnsureTopicsAsync_ShouldRetryInvalidReplicationFactor_UntilTheCreateSucceeds()
    {
        var calls = 0;

        await KafkaBrokerReadiness.EnsureTopicsAsync(
            _ => ++calls <= 2 ? throw Failure(ErrorCode.InvalidReplicationFactor, "t") : Task.CompletedTask,
            ["t"],
            TimeSpan.FromSeconds(10),
            CancellationToken.None);

        calls.Should().Be(3);
    }

    [Fact]
    public async Task EnsureTopicsAsync_ShouldTreatTopicAlreadyExistsAsDone()
    {
        var calls = 0;

        await KafkaBrokerReadiness.EnsureTopicsAsync(
            _ =>
            {
                calls++;
                throw Failure(ErrorCode.TopicAlreadyExists, "t");
            },
            ["t"],
            TimeSpan.FromSeconds(10),
            CancellationToken.None);

        calls.Should().Be(1);
    }

    [Fact]
    public async Task EnsureTopicsAsync_ShouldGiveUpAtTheTimeout_WithTheLastError()
    {
        var calls = 0;
        var clock = Stopwatch.StartNew();

        var act = () => KafkaBrokerReadiness.EnsureTopicsAsync(
            _ =>
            {
                calls++;
                throw Failure(ErrorCode.InvalidReplicationFactor, "t");
            },
            ["t"],
            TimeSpan.FromSeconds(1),
            CancellationToken.None);

        await act.Should().ThrowAsync<TimeoutException>().WithMessage("*InvalidReplicationFactor*");
        clock.Elapsed.Should().BeGreaterThanOrEqualTo(TimeSpan.FromSeconds(1)).And.BeLessThan(TimeSpan.FromSeconds(10));
        calls.Should().BeGreaterThan(1); // it retried until the timeout rather than giving up on the first error
    }

    [Fact]
    public async Task EnsureTopicsAsync_ShouldNotRetryAnErrorThatWaitingCannotFix()
    {
        var calls = 0;

        var act = () => KafkaBrokerReadiness.EnsureTopicsAsync(
            _ =>
            {
                calls++;
                throw Failure(ErrorCode.TopicException, "bad topic!");
            },
            ["bad topic!"],
            TimeSpan.FromSeconds(10),
            CancellationToken.None);

        await act.Should().ThrowAsync<CreateTopicsException>();
        calls.Should().Be(1);
    }
}
