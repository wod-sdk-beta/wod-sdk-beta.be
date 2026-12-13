#pragma warning disable CA1707 // the design names these tests Method_Should_When; the suite reports CA1707 for every such name, so this file keeps the phase's warning count flat
using System.Collections.Concurrent;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using WoD.Sdk.Beta.Be.Data.Abstractions;
using WoD.Sdk.Beta.Be.Data.EntityFrameworkCore.Transactions;
using WoD.Sdk.Beta.Be.Data.Sessions;
using WoD.Sdk.Beta.Be.Data.Tests.Harness;
using WoD.Sdk.Beta.Be.Testing.Data.EntityFrameworkCore;

namespace WoD.Sdk.Beta.Be.Data.Tests.Transactions;

/// <summary>A library unit defers work until its transaction commits: owned, joined to a unit that owns it, run as a unit of the session that owns it, or at once.</summary>
[Collection(DataTestCollection.Name)]
public sealed class CommitHookTests(DataTestDb testDb)
    : RelationalTestBase<DataTestDb, DataTestDbContext>(testDb)
{
    [Fact]
    public async Task OnCommittedAsync_ShouldRunAfterTheOwnedCommit_AndNotBefore()
    {
        await using var context = TestDb.NewContext();
        var order = new List<string>();
        int rowsTheActionSaw = -1;

        await context.InTransactionAsync(async token =>
        {
            context.Widgets.Add(NewWidget("kept"));
            await context.SaveChangesAsync(token);
            await context.OnCommittedAsync(async hookToken =>
            {
                rowsTheActionSaw = await CountAsync(hookToken);
                order.Add("action");
            });
            order.Add("end of the work");
        });

        Assert.Equal(["end of the work", "action"], order);
        Assert.Equal(1, rowsTheActionSaw);
    }

    [Fact]
    public async Task OnCommittedAsync_ShouldDropTheAction_WhenTheUnitRollsBack()
    {
        await using var context = TestDb.NewContext();
        var ran = new List<string>();

        bool value = await context.InTransactionAsync(
            async token =>
            {
                context.Widgets.Add(NewWidget("discarded"));
                await context.SaveChangesAsync(token);
                await context.OnCommittedAsync(Record(ran, "lost"));
                return true;
            },
            keep: _ => false);

        Assert.True(value);
        Assert.Empty(ran);
        Assert.Equal(0, await CountAsync());
    }

    [Fact]
    public async Task OnCommittedAsync_ShouldMoveToTheParent_WhenAJoinedUnitIsKept_AndRunOnlyAfterTheOuterCommit()
    {
        await using var context = TestDb.NewContext();
        var ran = new List<string>();
        string[] ranAfterTheNestedUnit = ["not set"];

        await context.InTransactionAsync(async token =>
        {
            context.Widgets.Add(NewWidget("outer"));
            await context.SaveChangesAsync(token);
            await context.OnCommittedAsync(Record(ran, "outer first"));
            await context.InTransactionAsync(async inner =>
            {
                context.Widgets.Add(NewWidget("nested"));
                await context.SaveChangesAsync(inner);
                await context.OnCommittedAsync(Record(ran, "nested"));
            }, token);
            ranAfterTheNestedUnit = [.. ran];
            await context.OnCommittedAsync(Record(ran, "outer last"));
        });

        Assert.Empty(ranAfterTheNestedUnit);
        Assert.Equal(["outer first", "nested", "outer last"], ran);
    }

    [Fact]
    public async Task OnCommittedAsync_ShouldDropOnlyTheNestedActions_WhenAJoinedUnitIsDiscarded()
    {
        await using var context = TestDb.NewContext();
        var ran = new List<string>();

        await context.InTransactionAsync(async token =>
        {
            context.Widgets.Add(NewWidget("outer"));
            await context.SaveChangesAsync(token);
            await context.OnCommittedAsync(Record(ran, "outer"));
            await context.InTransactionAsync<bool>(
                async inner =>
                {
                    context.Widgets.Add(NewWidget("nested"));
                    await context.SaveChangesAsync(inner);
                    await context.OnCommittedAsync(Record(ran, "nested"));
                    return false;
                },
                keep: kept => kept,
                cancellationToken: token);
        });

        Assert.Equal(["outer"], ran);
        Assert.Equal(1, await CountAsync());
    }

    [Fact]
    public async Task OnCommittedAsync_ShouldDropEverything_WhenAKeptJoinedUnitsOuterIsDiscarded()
    {
        await using var context = TestDb.NewContext();
        var ran = new List<string>();

        await context.InTransactionAsync<bool>(
            async token =>
            {
                context.Widgets.Add(NewWidget("outer"));
                await context.SaveChangesAsync(token);
                await context.OnCommittedAsync(Record(ran, "outer"));
                await context.InTransactionAsync(async inner =>
                {
                    context.Widgets.Add(NewWidget("nested"));
                    await context.SaveChangesAsync(inner);
                    await context.OnCommittedAsync(Record(ran, "nested"));
                }, token);
                return false;
            },
            keep: kept => kept);

        Assert.Empty(ran);
        Assert.Equal(0, await CountAsync());
    }

    [Fact]
    public async Task OnCommittedAsync_ShouldDropTheFrame_WhenTheUnitThrows()
    {
        await using var context = TestDb.NewContext();
        var ran = new List<string>();

        await Assert.ThrowsAsync<InvalidOperationException>(() => context.InTransactionAsync(async token =>
        {
            context.Widgets.Add(NewWidget("lost"));
            await context.SaveChangesAsync(token);
            await context.OnCommittedAsync(Record(ran, "owned"));
            throw new InvalidOperationException("work failed");
        }));
        Assert.Empty(ran);
        await context.OnCommittedAsync(Record(ran, "after")); // no stale frame is left to queue it
        Assert.Equal(["after"], ran);

        ran.Clear();
        await context.InTransactionAsync(async token =>
        {
            await context.OnCommittedAsync(Record(ran, "outer"));
            try
            {
                await context.InTransactionAsync(async inner =>
                {
                    await context.OnCommittedAsync(Record(ran, "nested"));
                    await Task.Yield();
                    throw new InvalidOperationException("nested failed");
                }, token);
            }
            catch (InvalidOperationException)
            {
                // the outer unit carries on
            }
        });
        Assert.Equal(["outer"], ran);
    }

    [Fact]
    public async Task OnCommittedAsync_ShouldRunAtOnce_WhenNoTransactionIsOpen()
    {
        await using var context = TestDb.NewContext();
        var ran = new List<string>();

        await context.OnCommittedAsync(Record(ran, "idle"));

        Assert.Equal(["idle"], ran);
        Assert.Null(context.Database.CurrentTransaction);
    }

    [Fact]
    public async Task OnCommittedAsync_ShouldForwardToTheSession_WhenASessionUnitIsOpenOnTheContext()
    {
        await using var provider = BuildSessionProvider();
        var ran = new List<string>();
        await using (var scope = provider.CreateAsyncScope())
        {
            var session = scope.ServiceProvider.GetRequiredService<IDataSession>();
            var context = scope.ServiceProvider.GetRequiredService<DataTestDbContext>();
            await using (var unit = await session.BeginAsync())
            {
                context.Widgets.Add(NewWidget("session"));
                await context.SaveChangesAsync();
                await context.OnCommittedAsync(Record(ran, "direct"));
                await context.InTransactionAsync(async token =>
                {
                    context.Widgets.Add(NewWidget("kept"));
                    await context.SaveChangesAsync(token);
                    await context.OnCommittedAsync(Record(ran, "joined and kept"));
                });
                await context.InTransactionAsync<bool>(
                    async token =>
                    {
                        context.Widgets.Add(NewWidget("discarded"));
                        await context.SaveChangesAsync(token);
                        await context.OnCommittedAsync(Record(ran, "joined and discarded"));
                        return false;
                    },
                    keep: kept => kept);
                Assert.Empty(ran);
                await unit.CompleteAsync();
            }
        }
        Assert.Equal(["direct", "joined and kept"], ran);

        ran.Clear();
        await using (var scope = provider.CreateAsyncScope())
        {
            var session = scope.ServiceProvider.GetRequiredService<IDataSession>();
            var context = scope.ServiceProvider.GetRequiredService<DataTestDbContext>();
            await using (await session.BeginAsync())
            {
                await context.OnCommittedAsync(Record(ran, "abandoned"));
            }
        }
        Assert.Empty(ran); // the session rolled back, so the forwarded action was dropped
    }

    [Fact]
    public async Task OnCommittedAsync_ShouldDropTheAction_WhenASessionUnitInsideAJoinedLibraryUnitIsAbandoned()
    {
        await using var provider = BuildSessionProvider();
        var ran = new List<string>();
        await using (var scope = provider.CreateAsyncScope())
        {
            var session = scope.ServiceProvider.GetRequiredService<IDataSession>();
            var context = scope.ServiceProvider.GetRequiredService<DataTestDbContext>();
            await using var root = await session.BeginAsync();
            context.Widgets.Add(NewWidget("root"));
            await context.SaveChangesAsync();
            await context.InTransactionAsync(async token =>
            {
                await using (await session.BeginAsync(token))
                {
                    context.Widgets.Add(NewWidget("rolled back"));
                    await context.SaveChangesAsync(token);
                    await context.OnCommittedAsync(Record(ran, "in the abandoned session unit"));
                } // abandoned: rolled back to its savepoint
            });
            await root.CompleteAsync();
        }

        Assert.Empty(ran); // the unit that queued the action rolled back, though the library unit and the root kept
        Assert.Equal(1, await CountAsync());
    }

    [Fact]
    public async Task OnCommittedAsync_ShouldRunTheActions_WhenASessionUnitInsideAJoinedLibraryUnitIsKept()
    {
        await using var provider = BuildSessionProvider();
        var ran = new List<string>();
        await using (var scope = provider.CreateAsyncScope())
        {
            var session = scope.ServiceProvider.GetRequiredService<IDataSession>();
            var context = scope.ServiceProvider.GetRequiredService<DataTestDbContext>();
            await using var root = await session.BeginAsync();
            await context.InTransactionAsync(async token =>
            {
                await context.OnCommittedAsync(Record(ran, "library unit before"));
                await using (var inner = await session.BeginAsync(token))
                {
                    context.Widgets.Add(NewWidget("inner"));
                    await context.SaveChangesAsync(token);
                    await context.OnCommittedAsync(Record(ran, "session unit"));
                    await inner.CompleteAsync(token);
                }
                await context.OnCommittedAsync(Record(ran, "library unit after"));
            });
            Assert.Empty(ran);
            await root.CompleteAsync();
        }

        Assert.Equal(["library unit after", "library unit before", "session unit"], ran.Order()); // all three kept; the order they settle in is not the contract
    }

    [Fact]
    public async Task OnCommittedAsync_ShouldDropTheActions_WhenAJoinedLibraryUnitSitsInAnAbandonedSessionUnit()
    {
        await using var provider = BuildSessionProvider();
        var ran = new List<string>();
        await using (var scope = provider.CreateAsyncScope())
        {
            var session = scope.ServiceProvider.GetRequiredService<IDataSession>();
            var context = scope.ServiceProvider.GetRequiredService<DataTestDbContext>();
            await using var root = await session.BeginAsync();
            await using (await session.BeginAsync())
            {
                await context.InTransactionAsync(async token =>
                {
                    context.Widgets.Add(NewWidget("rolled back"));
                    await context.SaveChangesAsync(token);
                    await context.OnCommittedAsync(Record(ran, "in the library unit"));
                });
            } // abandoned
            await root.CompleteAsync();
        }

        Assert.Empty(ran);
        Assert.Equal(0, await CountAsync());
    }

    [Fact]
    public async Task OnCommittedAsync_ShouldDropAKeptNestedUnitsActions_WhenTheSessionUnitAroundItIsAbandoned()
    {
        await using var provider = BuildSessionProvider();
        var ran = new List<string>();
        await using (var scope = provider.CreateAsyncScope())
        {
            var session = scope.ServiceProvider.GetRequiredService<IDataSession>();
            var context = scope.ServiceProvider.GetRequiredService<DataTestDbContext>();
            await using var root = await session.BeginAsync();
            await context.InTransactionAsync(async token =>
            {
                await context.OnCommittedAsync(Record(ran, "outer library unit"));
                await using (await session.BeginAsync(token))
                {
                    await context.InTransactionAsync(async inner =>
                    {
                        context.Widgets.Add(NewWidget("rolled back"));
                        await context.SaveChangesAsync(inner);
                        await context.OnCommittedAsync(Record(ran, "kept nested library unit"));
                    }, token);
                } // abandoned: the kept nested unit rolled back with it
            });
            await root.CompleteAsync();
        }

        Assert.Equal(["outer library unit"], ran);
        Assert.Equal(0, await CountAsync());
    }

    [Fact]
    public async Task OnCommittedAsync_ShouldDropTheAction_WhenAJoinedUnitInsideASessionUnitInsideAJoinedUnitIsDiscarded()
    {
        await using var provider = BuildSessionProvider();
        var ran = new List<string>();
        await using (var scope = provider.CreateAsyncScope())
        {
            var session = scope.ServiceProvider.GetRequiredService<IDataSession>();
            var context = scope.ServiceProvider.GetRequiredService<DataTestDbContext>();
            await using var root = await session.BeginAsync();
            await context.InTransactionAsync(async token =>
            {
                await using (var inner = await session.BeginAsync(token))
                {
                    await context.InTransactionAsync<bool>(
                        async nested =>
                        {
                            context.Widgets.Add(NewWidget("discarded"));
                            await context.SaveChangesAsync(nested);
                            await context.OnCommittedAsync(Record(ran, "discarded innermost unit"));
                            return false;
                        },
                        keep: kept => kept,
                        cancellationToken: token);
                    await context.OnCommittedAsync(Record(ran, "session unit"));
                    await inner.CompleteAsync(token);
                }
            });
            await root.CompleteAsync();
        }

        Assert.Equal(["session unit"], ran); // the innermost unit is a session unit of its own and took its action, so its discard dropped it though the unit around it kept
        Assert.Equal(0, await CountAsync());
    }

    [Fact]
    public async Task OnCommittedAsync_ShouldDropTheAction_WhenAJoinedUnitInsideASessionUnitInsideAJoinedUnitThrows()
    {
        await using var provider = BuildSessionProvider();
        var ran = new List<string>();
        await using (var scope = provider.CreateAsyncScope())
        {
            var session = scope.ServiceProvider.GetRequiredService<IDataSession>();
            var context = scope.ServiceProvider.GetRequiredService<DataTestDbContext>();
            await using var root = await session.BeginAsync();
            await context.InTransactionAsync(async token =>
            {
                await using (var inner = await session.BeginAsync(token))
                {
                    try
                    {
                        await context.InTransactionAsync(async nested =>
                        {
                            context.Widgets.Add(NewWidget("failed"));
                            await context.SaveChangesAsync(nested);
                            await context.OnCommittedAsync(Record(ran, "failed innermost unit"));
                            throw new InvalidOperationException("innermost unit failed");
                        }, token);
                    }
                    catch (InvalidOperationException)
                    {
                        // the session unit carries on
                    }
                    await context.OnCommittedAsync(Record(ran, "session unit"));
                    await inner.CompleteAsync(token);
                }
            });
            await root.CompleteAsync();
        }

        Assert.Equal(["session unit"], ran);
        Assert.Equal(0, await CountAsync());
    }

    [Fact]
    public async Task OnCommittedAsync_ShouldThrow_WhenTheTransactionWasBegunByHand()
    {
        await using var context = TestDb.NewContext();
        await using var transaction = await context.Database.BeginTransactionAsync();
        var ran = new List<string>();

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await context.OnCommittedAsync(Record(ran, "refused")));
        var inJoined = await Assert.ThrowsAsync<InvalidOperationException>(() => context.InTransactionAsync(
            async token => await context.OnCommittedAsync(Record(ran, "refused in a joined unit"))));

        Assert.Empty(ran);
        Assert.Contains("outside", failure.Message);
        Assert.Contains("outside", inJoined.Message);
    }

    [Fact]
    public async Task OnCommittedAsync_ShouldLogAndContinue_WhenAnActionThrows()
    {
        var log = new EventLog();
        using var loggerFactory = LoggerFactory.Create(builder => builder.AddProvider(log));
        await using var context = NewLoggingContext(loggerFactory);
        var ran = new List<string>();

        await context.InTransactionAsync(async token =>
        {
            context.Widgets.Add(NewWidget("kept"));
            await context.SaveChangesAsync(token);
            await context.OnCommittedAsync(_ => throw new InvalidOperationException("action failed"));
            await context.OnCommittedAsync(Record(ran, "second"));
        });

        Assert.Contains(3306, log.EventIds);
        Assert.Equal(["second"], ran);
        Assert.Equal(1, await CountAsync());
    }

    [Fact]
    public async Task OnCommittedAsync_ShouldKeepTheShallowestRegistration_ForARepeatedKey()
    {
        await using var context = TestDb.NewContext();
        var ran = new List<string>();

        await context.InTransactionAsync(async token =>
        {
            await context.OnCommittedAsync(Record(ran, "outer"), "key");
            await context.InTransactionAsync(async inner =>
            {
                await context.OnCommittedAsync(Record(ran, "nested"), "key");
                await context.OnCommittedAsync(Record(ran, "nested other"), "other");
            }, token);
            await context.OnCommittedAsync(Record(ran, "outer again"), "key");
        });
        Assert.Equal(["outer", "nested other"], ran);

        ran.Clear();
        await context.InTransactionAsync(async token =>
        {
            await context.InTransactionAsync<bool>(
                async inner =>
                {
                    await context.OnCommittedAsync(Record(ran, "discarded nested"), "key");
                    return false;
                },
                keep: kept => kept,
                cancellationToken: token);
            await context.OnCommittedAsync(Record(ran, "outer"), "key");
        });
        Assert.Equal(["outer"], ran); // a discarded registration does not hold the key
    }

    [Fact]
    public async Task OnCommittedAsync_ShouldRunARepeatedKeyOnce_WhenItIsForwardedToTheSessionOwner()
    {
        await using var provider = BuildSessionProvider();
        var ran = new List<string>();
        await using (var scope = provider.CreateAsyncScope())
        {
            var session = scope.ServiceProvider.GetRequiredService<IDataSession>();
            var context = scope.ServiceProvider.GetRequiredService<DataTestDbContext>();
            await using var root = await session.BeginAsync();
            await context.OnCommittedAsync(Record(ran, "first"), "key"); // the session owner takes it
            await context.OnCommittedAsync(Record(ran, "repeated"), "key");
            await context.OnCommittedAsync(Record(ran, "other"), "other");
            await root.CompleteAsync();
        }

        Assert.Equal(["first", "other"], ran);
    }

    [Fact]
    public async Task OnCommittedAsync_ShouldRunARepeatedKeyOnce_WhenItIsForwardedToASessionUnitInsideALibraryUnit()
    {
        await using var provider = BuildSessionProvider();
        var ran = new List<string>();
        await using (var scope = provider.CreateAsyncScope())
        {
            var session = scope.ServiceProvider.GetRequiredService<IDataSession>();
            var context = scope.ServiceProvider.GetRequiredService<DataTestDbContext>();
            await using var root = await session.BeginAsync();
            await context.InTransactionAsync(async token =>
            {
                await using (var inner = await session.BeginAsync(token))
                {
                    await context.OnCommittedAsync(Record(ran, "first"), "key"); // the library unit under the session is a session unit itself, and so is the one inside it: the innermost takes the action
                    await context.OnCommittedAsync(Record(ran, "repeated"), "key");
                    await context.OnCommittedAsync(Record(ran, "other"), "other");
                    await inner.CompleteAsync(token);
                }
            });
            await root.CompleteAsync();
        }

        Assert.Equal(["first", "other"], ran);
    }

    [Fact]
    public async Task OnCommittedAsync_ShouldRunARepeatedKeyOnce_WhenTwoKeptLibraryUnitsHandItToTheSession()
    {
        await using var provider = BuildSessionProvider();
        var ran = new List<string>();
        await using (var scope = provider.CreateAsyncScope())
        {
            var session = scope.ServiceProvider.GetRequiredService<IDataSession>();
            var context = scope.ServiceProvider.GetRequiredService<DataTestDbContext>();
            await using var root = await session.BeginAsync();
            await context.InTransactionAsync(async token =>
            {
                await context.OnCommittedAsync(Record(ran, "first"), "key");
                await context.OnCommittedAsync(Record(ran, "other"), "other");
            });
            await context.InTransactionAsync(async token =>
            {
                await context.OnCommittedAsync(Record(ran, "repeated"), "key"); // the first unit completed into the root session unit, which still holds the key
            });
            Assert.Empty(ran);
            await root.CompleteAsync();
        }

        Assert.Equal(["first", "other"], ran);
    }

    [Fact]
    public async Task OnCommittedAsync_ShouldKeepFramesPerContext_WhenTwoContextsRunUnitsAtTheSameTime()
    {
        await using var first = TestDb.NewContext();
        await using var second = TestDb.NewContext();
        var ran = new ConcurrentQueue<string>();
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstRegistered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondRegistered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        TimeSpan limit = TimeSpan.FromSeconds(30);

        Task discarded = first.InTransactionAsync<bool>(
            async token =>
            {
                await secondStarted.Task.WaitAsync(limit, token);
                await first.OnCommittedAsync(RecordQueue(ran, "first"));
                firstRegistered.SetResult();
                await secondRegistered.Task.WaitAsync(limit, token);
                return false;
            },
            keep: kept => kept);
        Task committed = second.InTransactionAsync(async token =>
        {
            secondStarted.SetResult();
            await firstRegistered.Task.WaitAsync(limit, token);
            await second.OnCommittedAsync(RecordQueue(ran, "second"));
            secondRegistered.SetResult();
        });
        await Task.WhenAll(discarded, committed);

        Assert.Equal(["second"], ran.ToArray());
    }

    [Fact]
    public async Task OnCommittedAsync_ShouldRunNothing_WhenTheCommitThrows()
    {
        var builder = new DbContextOptionsBuilder<DataTestDbContext>();
        TestDb.ApplyProvider(builder);
        builder.AddInterceptors(new FailingCommitInterceptor());
        await using var context = new DataTestDbContext(builder.Options);
        var ran = new List<string>();

        await Assert.ThrowsAsync<InvalidOperationException>(() => context.InTransactionAsync(async token =>
        {
            context.Widgets.Add(NewWidget("uncertain"));
            await context.SaveChangesAsync(token);
            await context.OnCommittedAsync(Record(ran, "after a commit that may not have happened"));
        }));

        Assert.Empty(ran); // an uncertain commit is treated as no commit
    }

    [Fact]
    public async Task OnCommittedAsync_ShouldAbandonAnActionThatIgnoresItsTimeout_LogIt_AndRunTheNext()
    {
        var log = new EventLog();
        using var loggerFactory = LoggerFactory.Create(builder => builder.AddProvider(log));
        await using var context = NewLoggingContext(loggerFactory);
        var ran = new List<string>();
        var clock = System.Diagnostics.Stopwatch.StartNew();

        await context.InTransactionAsync(async token =>
        {
            context.Widgets.Add(NewWidget("kept"));
            await context.SaveChangesAsync(token);
            await context.OnCommittedAsync(_ => new ValueTask(Task.Delay(Timeout.Infinite, CancellationToken.None))); // never looks at its token
            await context.OnCommittedAsync(Record(ran, "second"));
        }).WaitAsync(TimeSpan.FromSeconds(20)); // the hook timeout is a five-second constant, so this test takes about that long

        clock.Stop();
        Assert.Equal(["second"], ran);
        Assert.Contains(3306, log.EventIds);
        Assert.InRange(clock.Elapsed.TotalSeconds, 4, 15);
        Assert.Equal(1, await CountAsync());
    }

    [Fact]
    public async Task OnCommittedAsync_ShouldReleaseTheSessionOwner_WhenTheRootUnitCommits()
    {
        await using var provider = BuildSessionProvider();
        var ran = new List<string>();
        await using var scope = provider.CreateAsyncScope();
        var session = scope.ServiceProvider.GetRequiredService<IDataSession>();
        var context = scope.ServiceProvider.GetRequiredService<DataTestDbContext>();
        await using (var root = await session.BeginAsync())
        {
            await root.CompleteAsync();
        }

        await using var byHand = await context.Database.BeginTransactionAsync();
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await context.OnCommittedAsync(Record(ran, "refused")));

        Assert.Contains("outside", failure.Message); // a settled session owns nothing, so this is a transaction begun by hand again
        Assert.Empty(ran);
    }

    [Fact]
    public async Task OnCommittedAsync_ShouldReleaseTheSessionOwner_WhenTheRootUnitIsAbandoned()
    {
        await using var provider = BuildSessionProvider();
        var ran = new List<string>();
        await using var scope = provider.CreateAsyncScope();
        var session = scope.ServiceProvider.GetRequiredService<IDataSession>();
        var context = scope.ServiceProvider.GetRequiredService<DataTestDbContext>();
        await using (await session.BeginAsync())
        {
        }

        await context.OnCommittedAsync(Record(ran, "idle"));

        Assert.Equal(["idle"], ran); // no transaction is open and no session owns the context, so the action runs at once
    }

    [Fact]
    public async Task OnCommittedAsync_ShouldRunAfterTheSave_WhenANonRelationalUnitIsKept()
    {
        DbContextOptions<NoteContext> options = NewInMemoryOptions();
        await using var context = new NoteContext(options);
        var order = new List<string>();
        int notesTheActionSaw = -1;

        await context.InTransactionAsync(async token =>
        {
            context.Notes.Add(new Note { Text = "kept" });
            await context.OnCommittedAsync(async hookToken =>
            {
                await using var observer = new NoteContext(options);
                notesTheActionSaw = await observer.Notes.CountAsync(hookToken);
                order.Add("action");
            });
            order.Add("end of the work");
        });

        Assert.Equal(["end of the work", "action"], order);
        Assert.Equal(1, notesTheActionSaw); // with no transaction, the save is the commit
    }

    [Fact]
    public async Task OnCommittedAsync_ShouldDropTheActions_WhenANonRelationalUnitIsDiscardedOrThrows()
    {
        await using var context = new NoteContext(NewInMemoryOptions());
        var ran = new List<string>();

        await context.InTransactionAsync(
            async token =>
            {
                context.Notes.Add(new Note { Text = "discarded" });
                await context.OnCommittedAsync(Record(ran, "discarded"));
                return 1;
            },
            keep: _ => false);
        await Assert.ThrowsAsync<InvalidOperationException>(() => context.InTransactionAsync(async token =>
        {
            await context.OnCommittedAsync(Record(ran, "thrown"));
            await Task.Yield();
            throw new InvalidOperationException("work failed");
        }));
        Assert.Empty(ran);

        await context.OnCommittedAsync(Record(ran, "after")); // no stale frame is left to queue it
        Assert.Equal(["after"], ran);
    }

    [Fact]
    public async Task OnCommittedAsync_ShouldRunAtOnce_WhenANonRelationalContextHasNoUnit()
    {
        await using var context = new NoteContext(NewInMemoryOptions());
        var ran = new List<string>();

        await context.OnCommittedAsync(Record(ran, "idle"));

        Assert.Equal(["idle"], ran);
    }

    [Fact]
    public async Task OnCommittedAsync_ShouldKeepTheOuterActions_WhenAJoinedUnitThrowsAndTheOuterRegistersAfterIt()
    {
        await using var context = TestDb.NewContext();
        var ran = new List<string>();

        await context.InTransactionAsync(async token =>
        {
            await context.OnCommittedAsync(Record(ran, "outer before"));
            try
            {
                await context.InTransactionAsync(async inner =>
                {
                    await context.OnCommittedAsync(Record(ran, "nested"));
                    await Task.Yield();
                    throw new InvalidOperationException("nested failed");
                }, token);
            }
            catch (InvalidOperationException)
            {
                // the outer unit carries on
            }
            await context.OnCommittedAsync(Record(ran, "outer after")); // a frame left behind would take this one and lose it
        });

        Assert.Equal(["outer before", "outer after"], ran);
    }

    [Fact]
    public async Task OnCommittedAsync_ShouldKeepTheOuterActions_WhenAJoinedUnitIsDiscardedAndTheOuterRegistersAfterIt()
    {
        await using var context = TestDb.NewContext();
        var ran = new List<string>();

        await context.InTransactionAsync(async token =>
        {
            await context.OnCommittedAsync(Record(ran, "outer before"));
            await context.InTransactionAsync<bool>(
                async inner =>
                {
                    await context.OnCommittedAsync(Record(ran, "nested"));
                    return false;
                },
                keep: kept => kept,
                cancellationToken: token);
            await context.OnCommittedAsync(Record(ran, "outer after")); // a frame left behind would take this one and lose it
        });

        Assert.Equal(["outer before", "outer after"], ran);
    }

    [Fact]
    public async Task OnCommittedAsync_ShouldDropAFailedAttemptsActions_UnderARetryingStrategy()
    {
        var services = new ServiceCollection();
        services.AddDbContext<DataTestDbContext>(builder =>
        {
            TestDb.ApplyProvider(builder);
            builder.UseNpgsql(TestDb.ConnectionString, provider => provider.EnableRetryOnFailure(3, TimeSpan.FromMilliseconds(200), null));
        });
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<DataTestDbContext>();
        var ran = new List<string>();
        int attempts = 0;

        await context.InTransactionAsync(async token =>
        {
            attempts++;
            context.Widgets.Add(NewWidget("attempt " + attempts));
            await context.SaveChangesAsync(token);
            await context.OnCommittedAsync(Record(ran, "attempt " + attempts));
            if (attempts == 1)
            {
                throw new NpgsqlException("a transient failure", new TimeoutException());
            }
        });

        Assert.Equal(2, attempts);
        Assert.Equal(["attempt 2"], ran); // the strategy reran the work, but never an action: they run once, after the final commit
        Assert.Equal(1, await CountAsync());
    }

    [Fact]
    public async Task OnCommittedAsync_ShouldDropTheAction_WhenASessionUnitCompletesInsideAJoinedLibraryUnitThatIsDiscarded()
    {
        await using var provider = BuildSessionProvider();
        var ran = new List<string>();
        await using (var scope = provider.CreateAsyncScope())
        {
            var session = scope.ServiceProvider.GetRequiredService<IDataSession>();
            var context = scope.ServiceProvider.GetRequiredService<DataTestDbContext>();
            await using var root = await session.BeginAsync();
            context.Widgets.Add(NewWidget("root"));
            await context.SaveChangesAsync();
            await context.InTransactionAsync<bool>(
                async token =>
                {
                    await using (var inner = await session.BeginAsync(token))
                    {
                        context.Widgets.Add(NewWidget("discarded"));
                        await context.SaveChangesAsync(token);
                        await context.OnCommittedAsync(Record(ran, "completed session unit"));
                        await inner.CompleteAsync(token);
                    }
                    return false; // the library unit discards what its completed session unit kept
                },
                keep: kept => kept);
            await root.CompleteAsync();
        }

        Assert.Empty(ran); // the row is rolled back, so the action must not run
        Assert.Equal(1, await CountAsync());
    }

    [Fact]
    public async Task OnCommittedAsync_ShouldDropTheAction_WhenASessionUnitCompletesInsideAJoinedLibraryUnitThatThrows()
    {
        await using var provider = BuildSessionProvider();
        var ran = new List<string>();
        await using (var scope = provider.CreateAsyncScope())
        {
            var session = scope.ServiceProvider.GetRequiredService<IDataSession>();
            var context = scope.ServiceProvider.GetRequiredService<DataTestDbContext>();
            await using var root = await session.BeginAsync();
            context.Widgets.Add(NewWidget("root"));
            await context.SaveChangesAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(() => context.InTransactionAsync(async token =>
            {
                await using (var inner = await session.BeginAsync(token))
                {
                    context.Widgets.Add(NewWidget("lost"));
                    await context.SaveChangesAsync(token);
                    await context.OnCommittedAsync(Record(ran, "completed session unit"));
                    await inner.CompleteAsync(token);
                }
                throw new InvalidOperationException("library unit failed");
            }));
            Assert.Equal(1, session.Depth); // the failed unit is settled, not left open
            await root.CompleteAsync();
        }

        Assert.Empty(ran);
        Assert.Equal(1, await CountAsync());
    }

    [Fact]
    public async Task InTransactionAsync_ShouldOpenASessionUnit_WhenTheSessionOwnsTheTransaction()
    {
        await using var provider = BuildSessionProvider();
        await using var scope = provider.CreateAsyncScope();
        var session = scope.ServiceProvider.GetRequiredService<IDataSession>();
        var context = scope.ServiceProvider.GetRequiredService<DataTestDbContext>();
        await using var root = await session.BeginAsync();
        int depthInside = 0;
        int depthInsideKept = 0;

        await context.InTransactionAsync(token =>
        {
            depthInside = session.Depth;
            return Task.CompletedTask;
        });
        await context.InTransactionAsync<bool>(
            token =>
            {
                depthInsideKept = session.Depth;
                return Task.FromResult(false);
            },
            keep: kept => kept);

        Assert.Equal(2, depthInside); // the root and the library unit
        Assert.Equal(2, depthInsideKept);
        Assert.Equal(1, session.Depth); // kept and discarded units are both settled
        Assert.Equal(DataSessionState.Active, session.State);
        await root.CompleteAsync();
    }

    [Fact]
    public async Task OnRolledBack_ShouldRun_WhenAJoinedLibraryUnitUnderASessionIsDiscarded()
    {
        await using var provider = BuildSessionProvider();
        var ran = new List<string>();
        await using (var scope = provider.CreateAsyncScope())
        {
            var session = scope.ServiceProvider.GetRequiredService<IDataSession>();
            var context = scope.ServiceProvider.GetRequiredService<DataTestDbContext>();
            await using var root = await session.BeginAsync();

            await context.InTransactionAsync<bool>(
                token =>
                {
                    session.OnRolledBack(Record(ran, "discarded"));
                    return Task.FromResult(false);
                },
                keep: kept => kept);
            Assert.Equal(["discarded"], ran); // at the discard, not when the root settles

            await Assert.ThrowsAsync<InvalidOperationException>(() => context.InTransactionAsync(token =>
            {
                session.OnRolledBack(Record(ran, "thrown"));
                throw new InvalidOperationException("library unit failed");
            }));
            Assert.Equal(["discarded", "thrown"], ran);

            await context.InTransactionAsync(token =>
            {
                session.OnRolledBack(Record(ran, "kept"));
                return Task.CompletedTask;
            });
            await root.CompleteAsync();
        }

        Assert.Equal(["discarded", "thrown"], ran); // a kept unit's rollback actions move to the root, which commits
    }

    [Fact]
    public async Task InTransactionAsync_ShouldRefuse_WhenASessionConnectionLeaseIsOpen()
    {
        await using var provider = BuildSessionProvider();
        await using var scope = provider.CreateAsyncScope();
        var session = scope.ServiceProvider.GetRequiredService<IDataSession>();
        var context = scope.ServiceProvider.GetRequiredService<DataTestDbContext>();
        var factory = scope.ServiceProvider.GetRequiredService<IDbConnectionFactory>();
        await using var root = await session.BeginAsync();
        bool workRan = false;

        await using (await session.OpenConnectionAsync(factory))
        {
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => context.InTransactionAsync(token =>
            {
                workRan = true;
                return Task.CompletedTask;
            }));
            Assert.Contains("connection leases", failure.Message);
        }

        Assert.False(workRan);
        Assert.Equal(1, session.Depth);
        await context.InTransactionAsync(token => Task.CompletedTask); // the lease is gone: the unit opens again
        await root.CompleteAsync();
    }

    [Fact]
    public async Task InTransactionAsync_ShouldCountTowardTheSessionMaxDepth()
    {
        await using var provider = BuildSessionProvider(sessionOptions: options => options.MaxDepth = 2);
        await using var scope = provider.CreateAsyncScope();
        var session = scope.ServiceProvider.GetRequiredService<IDataSession>();
        var context = scope.ServiceProvider.GetRequiredService<DataTestDbContext>();
        await using var root = await session.BeginAsync();
        bool outerRan = false;
        bool innerRan = false;

        await context.InTransactionAsync(async token =>
        {
            outerRan = true; // root and this unit fill the two levels
            var inSession = await Assert.ThrowsAsync<InvalidOperationException>(async () => await session.BeginAsync(token));
            var inLibrary = await Assert.ThrowsAsync<InvalidOperationException>(() => context.InTransactionAsync(inner =>
            {
                innerRan = true;
                return Task.CompletedTask;
            }, token));
            Assert.Contains("unit depth", inSession.Message);
            Assert.Contains("unit depth", inLibrary.Message);
        });

        Assert.True(outerRan);
        Assert.False(innerRan);
        Assert.Equal(1, session.Depth);
        await root.CompleteAsync();
    }

    [Fact]
    public async Task InTransactionAsync_ShouldSettleTheRootNormally_WhenTheDiscardsSavepointRollbackFails()
    {
        await using var provider = BuildSessionProvider(builder => builder.AddInterceptors(new FailingSavepointRollbackInterceptor()));
        await using var scope = provider.CreateAsyncScope();
        var session = scope.ServiceProvider.GetRequiredService<IDataSession>();
        var context = scope.ServiceProvider.GetRequiredService<DataTestDbContext>();
        InvalidOperationException failure;

        await using (await session.BeginAsync()) // disposed normally: the library unit left the stack, so the root settles
        {
            failure = await Assert.ThrowsAsync<InvalidOperationException>(() => context.InTransactionAsync<bool>(
                async token =>
                {
                    context.Widgets.Add(NewWidget("discarded"));
                    await context.SaveChangesAsync(token);
                    return false;
                },
                keep: kept => kept));
        }

        Assert.Contains("savepoint rollback failed", failure.Message); // the real error, as a plain session unit surfaces it
        Assert.Equal(0, session.Depth);
        Assert.Equal(DataSessionState.RolledBack, session.State); // the unit's disposal rolled the whole transaction back
        Assert.Equal(0, await CountAsync());
    }

    [Fact]
    public async Task InTransactionAsync_ShouldRethrowTheWorkFailureAndSettleTheRoot_WhenTheSavepointRollbackFailsToo()
    {
        await using var provider = BuildSessionProvider(builder => builder.AddInterceptors(new FailingSavepointRollbackInterceptor()));
        await using var scope = provider.CreateAsyncScope();
        var session = scope.ServiceProvider.GetRequiredService<IDataSession>();
        var context = scope.ServiceProvider.GetRequiredService<DataTestDbContext>();
        InvalidOperationException failure;

        await using (await session.BeginAsync()) // disposed normally: the library unit left the stack, so the root settles
        {
            failure = await Assert.ThrowsAsync<InvalidOperationException>(() => context.InTransactionAsync(async token =>
            {
                context.Widgets.Add(NewWidget("failed"));
                await context.SaveChangesAsync(token);
                throw new InvalidOperationException("work failed");
            }));
        }

        Assert.Equal("work failed", failure.Message); // the cleanup failure never replaces the caller's exception
        Assert.Equal(0, session.Depth);
        Assert.Equal(DataSessionState.RolledBack, session.State);
        Assert.Equal(0, await CountAsync());
    }

    [Fact]
    public async Task InTransactionAsync_ShouldThrow_WhenASessionUnitIsLeftOpenInsideIt()
    {
        await using var provider = BuildSessionProvider();
        await using var scope = provider.CreateAsyncScope();
        var session = scope.ServiceProvider.GetRequiredService<IDataSession>();
        var context = scope.ServiceProvider.GetRequiredService<DataTestDbContext>();
        await session.BeginAsync(); // never disposed here: the failure below leaves the library unit open, so the scope's disposal rolls the transaction back
        IDataUnit? leaked = null;

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => context.InTransactionAsync(async token =>
        {
            leaked = await session.BeginAsync(token);
        }));

        Assert.Contains("reverse opening order", failure.Message);
        Assert.NotNull(leaked);
    }

    [Fact]
    public async Task InTransactionAsync_ShouldAbandonTheUnit_WhenTheCompletingSaveFails()
    {
        var failing = new ToggleSaveInterceptor();
        await using var provider = BuildSessionProvider(builder => builder.AddInterceptors(failing));
        var ran = new List<string>();
        await using (var scope = provider.CreateAsyncScope())
        {
            var session = scope.ServiceProvider.GetRequiredService<IDataSession>();
            var context = scope.ServiceProvider.GetRequiredService<DataTestDbContext>();
            await using var root = await session.BeginAsync();
            context.Widgets.Add(NewWidget("root"));
            await context.SaveChangesAsync();

            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => context.InTransactionAsync(async token =>
            {
                await context.OnCommittedAsync(Record(ran, "lost"));
                context.Widgets.Add(NewWidget("unsaved"));
                failing.Fail = true; // the save inside the unit's CompleteAsync fails
                await Task.Yield();
            }));
            failing.Fail = false;

            Assert.Contains("save failed", failure.Message);
            Assert.Equal(1, session.Depth); // the unit was abandoned, not left open
            Assert.Equal(DataSessionState.Active, session.State);
            await root.CompleteAsync();
        }

        Assert.Empty(ran);
        Assert.Equal(1, await CountAsync());
    }

    [Fact]
    public async Task OnCommittedAsync_ShouldLetALaterRegistrationTakeTheKey_WhenTheLibraryUnitUnderASessionThatHeldItIsDiscarded()
    {
        await using var provider = BuildSessionProvider();
        var ran = new List<string>();
        await using (var scope = provider.CreateAsyncScope())
        {
            var session = scope.ServiceProvider.GetRequiredService<IDataSession>();
            var context = scope.ServiceProvider.GetRequiredService<DataTestDbContext>();
            await using var root = await session.BeginAsync();
            await context.InTransactionAsync<bool>(
                async token =>
                {
                    await context.OnCommittedAsync(Record(ran, "discarded"), "key");
                    return false;
                },
                keep: kept => kept);
            await context.OnCommittedAsync(Record(ran, "later"), "key"); // a discarded registration does not hold the key
            await root.CompleteAsync();
        }

        Assert.Equal(["later"], ran);
    }

    [Fact]
    public async Task OnCommittedAsync_ShouldRunARepeatedKeyOnce_WhenALibraryUnitAndASessionUnitAroundOrInsideItRegisterIt()
    {
        await using var provider = BuildSessionProvider();
        var ran = new List<string>();
        await using (var scope = provider.CreateAsyncScope())
        {
            var session = scope.ServiceProvider.GetRequiredService<IDataSession>();
            var context = scope.ServiceProvider.GetRequiredService<DataTestDbContext>();
            await using var root = await session.BeginAsync();
            await context.InTransactionAsync(async token =>
            {
                await context.OnCommittedAsync(Record(ran, "library unit first"), "a"); // the library unit registers, then a session unit inside it
                await using var inner = await session.BeginAsync(token);
                await context.OnCommittedAsync(Record(ran, "session unit repeated"), "a");
                await inner.CompleteAsync(token);
            });
            await context.InTransactionAsync(async token =>
            {
                await using (var inner = await session.BeginAsync(token))
                {
                    await context.OnCommittedAsync(Record(ran, "session unit first"), "b"); // a session unit registers and completes, then the library unit around it
                    await inner.CompleteAsync(token);
                }
                await context.OnCommittedAsync(Record(ran, "library unit repeated"), "b");
            });
            await root.CompleteAsync();
        }

        Assert.Equal(["library unit first", "session unit first"], ran);
    }

    [Fact]
    public async Task OnCommittedAsync_ShouldIgnoreTheSessionOfAnotherContext_WhenTwoContextsAreOpen()
    {
        await using var provider = BuildSessionProvider();
        await using var scope = provider.CreateAsyncScope();
        var session = scope.ServiceProvider.GetRequiredService<IDataSession>();
        await using var other = TestDb.NewContext(); // a second context: the session owns the transaction of the first one only
        var ran = new List<string>();
        int depthInside = 0;

        await using (await session.BeginAsync())
        {
            await other.OnCommittedAsync(Record(ran, "no unit")); // the other context has no unit: at once, never queued in the session's unit
            Assert.Equal(["no unit"], ran);

            await using var byHand = await other.Database.BeginTransactionAsync();
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(async () => await other.OnCommittedAsync(Record(ran, "refused")));
            var inJoined = await Assert.ThrowsAsync<InvalidOperationException>(() => other.InTransactionAsync(async token =>
            {
                depthInside = session.Depth;
                await other.OnCommittedAsync(Record(ran, "refused in a joined unit"));
            }));
            Assert.Contains("outside", refused.Message); // a transaction begun by hand is no session's, whichever session is open elsewhere
            Assert.Contains("outside", inJoined.Message);
        }

        Assert.Equal(1, depthInside); // the joined unit on the other context never opened a unit of the session
        Assert.Equal(["no unit"], ran);
    }

    [Fact]
    public async Task OnCommittedAsync_ShouldRunOnce_WhenTheStrategyRerunsAnOwnedUnitThatAlreadyReturned()
    {
        var services = new ServiceCollection();
        services.AddDbContext<DataTestDbContext>(builder =>
        {
            TestDb.ApplyProvider(builder);
            builder.ReplaceService<IExecutionStrategyFactory, RerunAfterReturnStrategyFactory>();
        });
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<DataTestDbContext>();
        var ran = new List<string>();
        int attempts = 0;

        await context.InTransactionAsync(async token =>
        {
            attempts++;
            context.Widgets.Add(NewWidget("attempt " + attempts));
            await context.SaveChangesAsync(token);
            await context.OnCommittedAsync(Record(ran, "attempt " + attempts));
        });

        Assert.Equal(2, attempts);
        Assert.Equal(["attempt 2"], ran); // the actions run outside the strategy, once, for the attempt it kept
        Assert.Equal(2, await CountAsync()); // both attempts committed: the strategy reran a unit that had returned, as a lost commit acknowledgment makes it
    }

    [Fact]
    public async Task InTransactionAsync_ShouldAbandonTheUnit_WhenTheCallersTokenIsCancelledInTheWork()
    {
        await using var provider = BuildSessionProvider();
        await using var scope = provider.CreateAsyncScope();
        var session = scope.ServiceProvider.GetRequiredService<IDataSession>();
        var context = scope.ServiceProvider.GetRequiredService<DataTestDbContext>();
        using var cancellation = new CancellationTokenSource();

        await using (var root = await session.BeginAsync())
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => context.InTransactionAsync(
                async token =>
                {
                    context.Widgets.Add(NewWidget("cancelled"));
                    await context.SaveChangesAsync(CancellationToken.None);
                    await cancellation.CancelAsync(); // the unit's completion gets the caller's token, so it refuses
                },
                cancellation.Token));

            Assert.Equal(1, session.Depth); // the unit was abandoned, not left open
            Assert.Equal(DataSessionState.Active, session.State);
            await root.CompleteAsync();
        }

        Assert.Equal(0, await CountAsync());
    }

    [Fact]
    public async Task InTransactionAsync_ShouldHandTheCallersTokenToTheWork_WhenTheSessionOwnsTheTransaction()
    {
        await using var provider = BuildSessionProvider();
        await using var scope = provider.CreateAsyncScope();
        var session = scope.ServiceProvider.GetRequiredService<IDataSession>();
        var context = scope.ServiceProvider.GetRequiredService<DataTestDbContext>();
        using var cancellation = new CancellationTokenSource();
        CancellationToken received = CancellationToken.None;
        bool cancelledInside = false;

        await using (var root = await session.BeginAsync())
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => context.InTransactionAsync(
                async token =>
                {
                    received = token;
                    await cancellation.CancelAsync();
                    cancelledInside = token.IsCancellationRequested; // the work sees the caller's cancellation
                },
                cancellation.Token));
            await root.CompleteAsync();
        }

        Assert.Equal(cancellation.Token, received);
        Assert.True(cancelledInside);
    }

    [Fact]
    public async Task InTransactionAsync_ShouldNameTheSavepointSdkUnit_WhenTheSessionOwnsTheTransaction()
    {
        await using var provider = BuildSessionProvider();
        await using var scope = provider.CreateAsyncScope();
        var session = scope.ServiceProvider.GetRequiredService<IDataSession>();
        var context = scope.ServiceProvider.GetRequiredService<DataTestDbContext>();
        int rowsAfterTheRollback = -1;

        await using (var root = await session.BeginAsync())
        {
            await context.InTransactionAsync(async token =>
            {
                context.Widgets.Add(NewWidget("rolled back by name"));
                await context.SaveChangesAsync(token);
                await context.Database.ExecuteSqlRawAsync("ROLLBACK TO SAVEPOINT sdk_unit_1", token); // the first unit under the root: raw SQL reaches the savepoint by its documented name
                rowsAfterTheRollback = await context.Widgets.CountAsync(token);
            });
            await root.CompleteAsync();
        }

        Assert.Equal(0, rowsAfterTheRollback);
        Assert.Equal(0, await CountAsync());
    }

    private ServiceProvider BuildSessionProvider(
        Action<DbContextOptionsBuilder>? configure = null,
        Action<DataSessionOptions>? sessionOptions = null)
    {
        var services = new ServiceCollection();
        services.AddDbContext<DataTestDbContext>(builder =>
        {
            TestDb.ApplyProvider(builder);
            configure?.Invoke(builder);
        });
        services.AddSingleton(_ => NpgsqlDataSource.Create(TestDb.ConnectionString));
        services.AddSingleton<IDbConnectionFactory>(provider =>
            new DataSourceConnectionFactory(provider.GetRequiredService<NpgsqlDataSource>()));
        services.AddDataSession<DataTestDbContext>(sessionOptions);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = false });
    }

    private DataTestDbContext NewLoggingContext(ILoggerFactory loggerFactory)
    {
        var builder = new DbContextOptionsBuilder<DataTestDbContext>();
        TestDb.ApplyProvider(builder);
        builder.UseLoggerFactory(loggerFactory);
        return new DataTestDbContext(builder.Options);
    }

    private async Task<int> CountAsync(CancellationToken cancellationToken = default)
    {
        await using var observer = TestDb.NewContext();
        return await observer.Widgets.CountAsync(cancellationToken);
    }

    private static Func<CancellationToken, ValueTask> Record(List<string> ran, string name)
    {
        return _ =>
        {
            ran.Add(name);
            return ValueTask.CompletedTask;
        };
    }

    private static Func<CancellationToken, ValueTask> RecordQueue(ConcurrentQueue<string> ran, string name)
    {
        return _ =>
        {
            ran.Enqueue(name);
            return ValueTask.CompletedTask;
        };
    }

    private static DbContextOptions<NoteContext> NewInMemoryOptions()
    {
        return new DbContextOptionsBuilder<NoteContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
    }

    private static Widget NewWidget(string name)
    {
        return new Widget
        {
            Id = Guid.NewGuid(),
            Name = name,
            CreatedAt = DateTimeOffset.UnixEpoch,
            UpdatedAt = DateTimeOffset.UnixEpoch
        };
    }

    private sealed class Note
    {
        public int Id { get; set; }

        public string Text { get; set; } = string.Empty;
    }

    private sealed class NoteContext(DbContextOptions<NoteContext> options) : DbContext(options)
    {
        public DbSet<Note> Notes => Set<Note>();
    }

    /// <summary>Fails every rollback to a savepoint, as a broken connection would.</summary>
    private sealed class FailingSavepointRollbackInterceptor : DbTransactionInterceptor
    {
        public override ValueTask<InterceptionResult> RollingBackToSavepointAsync(
            DbTransaction transaction,
            TransactionEventData eventData,
            InterceptionResult result,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("the savepoint rollback failed");
    }

    /// <summary>Fails every save while <see cref="Fail"/> is set.</summary>
    private sealed class ToggleSaveInterceptor : SaveChangesInterceptor
    {
        public bool Fail { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default) =>
            Fail ? throw new InvalidOperationException("the save failed") : base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    /// <summary>Fails the commit call, as a dropped connection would leave its outcome unknown.</summary>
    private sealed class FailingCommitInterceptor : DbTransactionInterceptor
    {
        public override ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction,
            TransactionEventData eventData,
            InterceptionResult result,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("the commit failed");
    }

    /// <summary>A retrying strategy that reruns the operation after its first attempt returned, as a lost commit acknowledgment makes a real one do.</summary>
    private sealed class RerunAfterReturnStrategy : IExecutionStrategy
    {
        public bool RetriesOnFailure => true;

        public TResult Execute<TState, TResult>(
            TState state,
            Func<DbContext, TState, TResult> operation,
            Func<DbContext, TState, ExecutionResult<TResult>>? verifySucceeded) =>
            throw new NotSupportedException();

        public async Task<TResult> ExecuteAsync<TState, TResult>(
            TState state,
            Func<DbContext, TState, CancellationToken, Task<TResult>> operation,
            Func<DbContext, TState, CancellationToken, Task<ExecutionResult<TResult>>>? verifySucceeded,
            CancellationToken cancellationToken)
        {
            _ = await operation(null!, state, cancellationToken);
            return await operation(null!, state, cancellationToken);
        }
    }

    private sealed class RerunAfterReturnStrategyFactory : IExecutionStrategyFactory
    {
        public IExecutionStrategy Create() => new RerunAfterReturnStrategy();
    }
}
