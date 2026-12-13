using System.Security.Cryptography;
using AwesomeAssertions;
using Microsoft.Extensions.Logging;
using WoD.Sdk.Beta.Be.Foundation.Security;
using Xunit;

namespace WoD.Sdk.Beta.Be.Foundation.Tests.Security;

/// <summary>
/// Verifies the seal service reads the master key through <c>Read()</c> once however many callers unseal at the same
/// time, answers a missing key with its problem code and a malformed one with a key-free exception, and never clears
/// the key under a wrap that is running. The concurrency tests hold one caller inside the broker or the cipher with a
/// gate and wait for the other to block or finish, so no sleep decides the outcome.
/// </summary>
public sealed class SealServiceTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    [Fact]
    public void SealService_ShouldLoadTheKeyOnce_WhenUnsealedConcurrently()
    {
        using var gate = new ManualResetEventSlim();
        using var inside = new ManualResetEventSlim();
        var broker = new ScriptedBroker(RandomNumberGenerator.GetBytes(32), () =>
        {
            inside.Set();
            gate.Wait(Patience);
        });
        using var seal = new SealService(broker, new CapturingLogger());

        var first = Start(seal.Unseal);
        inside.Wait(Patience).Should().BeTrue("the first caller reaches the broker");
        var second = Start(seal.Unseal);
        // The second caller queues behind the first, or - when nothing guards the load - walks into the broker too.
        SpinWait.SpinUntil(() => broker.Reads > 1 || IsBlocked(second) || !second.IsAlive, Patience).Should().BeTrue();
        gate.Set();
        first.Join(Patience).Should().BeTrue();
        second.Join(Patience).Should().BeTrue();

        broker.Reads.Should().Be(1);
        seal.IsSealed.Should().BeFalse();
    }

    [Fact]
    public void Unseal_ShouldStaySealedAndLogTheProblemCode_WhenNoKeyIsThere()
    {
        var logger = new CapturingLogger();
        using var seal = new SealService(new ScriptedBroker(null, null, MasterKeyRead.Unreadable), logger);

        seal.Unseal();

        seal.IsSealed.Should().BeTrue();
        logger.Messages.Should().ContainSingle().Which.Should().Contain(MasterKeyRead.Unreadable);
    }

    [Fact]
    public void Unseal_ShouldThrowAKeyFreeFormatException_WhenTheKeyIsMalformed()
    {
        using var seal = new SealService(new ScriptedBroker(null, null, MasterKeyRead.Invalid), new CapturingLogger());

        var unseal = seal.Unseal;

        unseal.Should().Throw<MasterKeyFormatException>().Which.Message.Should().Contain("scripted:key");
        seal.IsSealed.Should().BeTrue();
    }

    [Fact]
    public void SealService_ShouldNotZeroTheKey_WhileAWrapRuns()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var dataKey = RandomNumberGenerator.GetBytes(32);
        using var cipher = new BlockingCipher();
        using var seal = new SealService(new ScriptedBroker(key, null), new CapturingLogger(), cipher);
        seal.Unseal();
        EncryptedPayload? wrapped = null;

        var wrap = Start(() => wrapped = seal.WrapDataKey(dataKey, "owner:1"));
        cipher.Inside.Wait(Patience).Should().BeTrue("the wrap reaches the cipher holding the master key");
        var dispose = Start(seal.Dispose);
        // Dispose either queues behind the wrap, or - when nothing guards the key - runs to the end under it.
        SpinWait.SpinUntil(() => IsBlocked(dispose) || !dispose.IsAlive, Patience).Should().BeTrue();
        var finishedMidWrap = !dispose.IsAlive;
        cipher.Gate.Set();
        wrap.Join(Patience).Should().BeTrue();
        dispose.Join(Patience).Should().BeTrue();

        finishedMidWrap.Should().BeFalse("Dispose waits for the wrap that is running");
        cipher.KeyIntactOnResume.Should().BeTrue("the key the cipher holds is not cleared under it");
        seal.IsSealed.Should().BeTrue();
        using var other = new SealService(new ScriptedBroker(key, null), new CapturingLogger());
        other.Unseal();
        other.UnwrapDataKey(wrapped!, "owner:1").Should().Equal(dataKey, "the wrap ran under the real key");
        var wrapAgain = () => seal.WrapDataKey(dataKey, "owner:1");
        wrapAgain.Should().Throw<InvalidOperationException>("a disposed keeper is sealed");
    }

    [Fact]
    public void Unseal_ShouldRefuseAMalformedKeyFile_WithoutQuotingIt()
    {
        var folder = Directory.CreateTempSubdirectory("sdk-seal-").FullName;
        try
        {
            var file = Path.Combine(folder, "root.key");
            File.WriteAllText(file, "AAAAAAAAAAAAAAAA");
            using var seal = new SealService(new FileMasterKeyBroker(file), new CapturingLogger());

            var unseal = seal.Unseal;

            unseal.Should().Throw<MasterKeyFormatException>().Which.Message.Should().Contain(file).And.NotContain("AAAA");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static Thread Start(Action work)
    {
        var thread = new Thread(() => work()) { IsBackground = true };
        thread.Start();
        return thread;
    }

    private static bool IsBlocked(Thread thread) => (thread.ThreadState & System.Threading.ThreadState.WaitSleepJoin) != 0;

    /// <summary>A broker that serves one key or one problem, counts its reads and runs a hook inside each.</summary>
    private sealed class ScriptedBroker(byte[]? key, Action? onRead, string? problem = null) : IMasterKeyBroker
    {
        private int _reads;

        public int Reads => Volatile.Read(ref _reads);

        public string Location => "scripted:key";

        public MasterKeyRead Read()
        {
            Interlocked.Increment(ref _reads);
            onRead?.Invoke();
            return key is null
                ? new MasterKeyRead { Problem = problem ?? MasterKeyRead.Missing, Stamp = "" }
                : new MasterKeyRead { Key = (byte[])key.Clone(), Stamp = "scripted" };
        }

        public string? CheckAccess() => null;
    }

    /// <summary>A cipher that holds its encrypt open until the test lets it go, then notes whether the key it holds is whole.</summary>
    private sealed class BlockingCipher : AesGcmCipher, IDisposable
    {
        public ManualResetEventSlim Inside { get; } = new();

        public ManualResetEventSlim Gate { get; } = new();

        public bool KeyIntactOnResume { get; private set; }

        public override EncryptedPayload Encrypt(byte[] key, byte[] plaintext, string associatedData)
        {
            Inside.Set();
            Gate.Wait(Patience);
            KeyIntactOnResume = key.Any(b => b != 0);
            return base.Encrypt(key, plaintext, associatedData);
        }

        public void Dispose()
        {
            Inside.Dispose();
            Gate.Dispose();
        }
    }

    private sealed class CapturingLogger : ILogger<SealService>
    {
        private readonly List<string> _messages = [];

        public IReadOnlyList<string> Messages
        {
            get
            {
                lock (_messages)
                    return [.. _messages];
            }
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (_messages)
                _messages.Add(formatter(state, exception));
        }
    }
}
