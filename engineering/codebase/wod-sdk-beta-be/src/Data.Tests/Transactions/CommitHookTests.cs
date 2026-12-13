using System.Collections.Concurrent;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using WoD.Sdk.Beta.Be.Data.Abstractions;
using WoD.Sdk.Beta.Be.Data.EntityFrameworkCore.Transactions;
using WoD.Sdk.Beta.Be.Data.Sessions;
using WoD.Sdk.Beta.Be.Data.Tests.Harness;
using WoD.Sdk.Beta.Be.Testing.Data.EntityFrameworkCore;

namespace WoD.Sdk.Beta.Be.Data.Tests.Transactions;

/// <summary>A library unit defers work until its transaction commits: owned, joined, forwarded to a session, or at once.</summary>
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

        Assert.Equal(["session unit"], ran); // the innermost unit's own frame took its action, so its discard dropped it though the session unit kept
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
            await context.OnCommittedAsync(Record(ran, "first"), "key"); // no library unit is open: the session owner takes it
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
                    await context.OnCommittedAsync(Record(ran, "first"), "key"); // the session unit is deeper than the library unit: forwarded to it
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
                await context.OnCommittedAsync(Record(ran, "repeated"), "key"); // the first unit's frame is gone: only the session still holds the key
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

    private ServiceProvider BuildSessionProvider()
    {
        var services = new ServiceCollection();
        services.AddDbContext<DataTestDbContext>(TestDb.ApplyProvider);
        services.AddSingleton(_ => NpgsqlDataSource.Create(TestDb.ConnectionString));
        services.AddSingleton<IDbConnectionFactory>(provider =>
            new DataSourceConnectionFactory(provider.GetRequiredService<NpgsqlDataSource>()));
        services.AddDataSession<DataTestDbContext>();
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
}
