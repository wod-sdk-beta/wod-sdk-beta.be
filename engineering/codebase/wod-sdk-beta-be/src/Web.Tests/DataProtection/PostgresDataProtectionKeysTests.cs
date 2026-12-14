using System.Collections.Concurrent;
using System.Xml.Linq;
using AwesomeAssertions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using Testcontainers.PostgreSql;
using WoD.Sdk.Beta.Be.Caching.Postgres;
using WoD.Sdk.Beta.Be.Data.Migrations.Bespoke;
using WoD.Sdk.Beta.Be.Foundation.Results;
using WoD.Sdk.Beta.Be.Testing.Containers.Postgres;
using WoD.Sdk.Beta.Be.Testing.Data.Migrations;
using WoD.Sdk.Beta.Be.Testing.Data.Migrations.Lint;
using WoD.Sdk.Beta.Be.Web.DataProtection;
using WoD.Sdk.Beta.Be.Web.DataProtection.Postgres;
using Xunit;

namespace WoD.Sdk.Beta.Be.Web.Tests.DataProtection;

/// <summary>The PostgreSQL key store keeps one Data Protection ring for every provider on the database, under a migration set the host applies.</summary>
/// <remarks>Each test owns a fresh schema in one shared PostgreSQL container and drops it afterwards.</remarks>
public sealed class PostgresDataProtectionKeysTests(PostgresDataProtectionKeysTests.KeyStoreDatabase database)
    : IClassFixture<PostgresDataProtectionKeysTests.KeyStoreDatabase>, IAsyncLifetime
{
    private const string SetName = PostgresDataProtectionKeysConstants.MigrationSetName;
    private const string Table = PostgresDataProtectionKeysConstants.DefaultTableName;
    private readonly List<string> _schemas = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var connection = await OpenAsync();
        foreach (var schema in _schemas)
        {
            await using var drop = connection.CreateCommand();
            drop.CommandText = $"DROP SCHEMA IF EXISTS \"{schema}\" CASCADE";
            await drop.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    public async Task KeyRing_ShouldBeShared_ByTwoProvidersOnOneDatabase()
    {
        var schema = await MigratedSchemaAsync();
        using var first = Build(schema);
        using var second = Build(schema);

        var token = Protect(first, "owner-1");

        Unprotect(second, token).Should().Be("owner-1");
        (await CountAsync(schema, Table)).Should().Be(1, "the second provider reads the first one's key instead of making its own");
    }

    [Fact]
    public async Task KeyRing_ShouldSurviveAProviderRestart()
    {
        var schema = await MigratedSchemaAsync();
        string token;
        using (var first = Build(schema))
        {
            token = Protect(first, "owner-2");
        }

        using var replacement = Build(schema);

        Unprotect(replacement, token).Should().Be("owner-2");
        (await CountAsync(schema, Table)).Should().Be(1);
    }

    [Fact]
    public async Task KeyRing_ShouldWork_WhenOnlyTheStoreIsRegistered()
    {
        var schema = await MigratedSchemaAsync();
        var services = new ServiceCollection().AddLogging();
        services.AddPostgresDataProtectionKeys(options =>
        {
            options.ConnectionString = database.ConnectionString;
            options.Schema = schema;
        });
        string token;
        using (var first = services.BuildServiceProvider())
        {
            token = Protect(first, "owner-3");
        }

        using var second = services.BuildServiceProvider();

        Unprotect(second, token).Should().Be("owner-3");
    }

    [Theory]
    [InlineData("Production", "prod")]
    [InlineData("Development", "dev")]
    [InlineData("Production", null)]
    public void AddPersistentDataProtection_ShouldNotAskForAKeyDirectory_WhenThePostgresStoreIsRegistered(string environment, string? deployEnvironment)
    {
        using var provider = Build("unused", environment: environment, deployEnvironment: deployEnvironment);

        var options = provider.GetRequiredService<PersistentDataProtectionOptions>();

        options.KeyDirectory.Should().BeNull();
        Repository(provider).GetType().Name.Should().Be("PostgresXmlRepository");
    }

    [Theory]
    [InlineData("Production", "prod")]
    [InlineData("Development", null)]
    public void AddPersistentDataProtection_ShouldRefuse_WhenBothStoresAreConfigured(string environment, string? deployEnvironment)
    {
        using var provider = Build("unused", environment: environment, deployEnvironment: deployEnvironment, keyDirectory: "/var/keys");

        var resolve = () => provider.GetRequiredService<PersistentDataProtectionOptions>();

        resolve.Should().Throw<OptionsValidationException>().WithMessage("*register one key store*");
    }

    [Fact]
    public void AddPersistentDataProtection_ShouldStillRequireAKeyDirectory_WhenNoKeyStoreIsRegistered()
    {
        using var provider = Build("unused", postgres: false, deployEnvironment: "prod");

        var resolve = () => provider.GetRequiredService<PersistentDataProtectionOptions>();

        resolve.Should().Throw<OptionsValidationException>()
            .WithMessage("*KeyDirectory is required outside a local run unless AddPostgresDataProtectionKeys registered a key store*");
    }

    [Fact]
    public void AddPersistentDataProtection_ShouldKeepTheFileStore_WhenOnlyAKeyDirectoryIsSet()
    {
        using var provider = Build("unused", postgres: false, deployEnvironment: "prod", keyDirectory: Path.Combine(Path.GetTempPath(), "wod-keys", Guid.NewGuid().ToString("N")));

        Repository(provider).Should().BeOfType<FileSystemXmlRepository>();
    }

    [Fact]
    public void AddPostgresDataProtectionKeys_ShouldRegisterOnce_WhenCalledAgain_AndApplyBothConfigures()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddPostgresDataProtectionKeys(options => options.ConnectionString = database.ConnectionString);
        services.AddPostgresDataProtectionKeys(options => options.Schema = "second_call");

        services.Count(descriptor => descriptor.IsKeyedService && Equals(descriptor.ServiceKey, SetName) && descriptor.ServiceType == typeof(NpgsqlDataSource))
            .Should().Be(1);
        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<PostgresDataProtectionKeysOptions>();
        options.ConnectionString.Should().Be(database.ConnectionString);
        options.Schema.Should().Be("second_call");
        Repository(provider).GetType().Name.Should().Be("PostgresXmlRepository");
    }

    [Fact]
    public void Options_ShouldFailValidation_WhenTheConnectionStringIsMissing_OrAnIdentifierIsMalformed()
    {
        foreach (var (configure, message) in new (Action<PostgresDataProtectionKeysOptions>, string)[]
        {
            (_ => { }, "ConnectionString is required"),
            (options => { options.ConnectionString = "Host=x"; options.Schema = "Bad-Schema"; }, "Schema must be a lowercase identifier"),
            (options => { options.ConnectionString = "Host=x"; options.TableName = "Keys; DROP"; }, "TableName must be a lowercase identifier"),
        })
        {
            var services = new ServiceCollection().AddLogging();
            services.AddPostgresDataProtectionKeys(configure);
            using var provider = services.BuildServiceProvider();

            var resolve = () => provider.GetRequiredService<PostgresDataProtectionKeysOptions>();

            resolve.Should().Throw<OptionsValidationException>().WithMessage($"*{message}*");
        }
    }

    [Fact]
    public async Task MigrationSet_ShouldDescribeWithoutAConnectionString()
    {
        HostApplicationBuilder builder = Host.CreateApplicationBuilder();
        builder.Services.AddPostgresDataProtectionKeys();
        using IHost host = builder.Build();

        var registry = host.Services.GetRequiredService<IMigrationSetRegistry>();

        var options = registry.GetOptions(SetName);
        options.SchemaName.Should().Be(PostgresDataProtectionKeysConstants.DefaultSchema);
        options.SchemaOwner.Should().Be(PostgresDataProtectionKeysConstants.SchemaOwner);
        options.Release.Should().NotBeNullOrWhiteSpace();
        var migrations = registry.GetBroker(SetName).Read().ValueOrThrow();
        migrations.Select(migration => migration.Name).Should().Equal("001-data-protection-keys");
        var error = await Record.ExceptionAsync(() => host.StartAsync());
        error.Should().NotBeNull("the connection string is validated when the host starts");
        error!.ToString().Should().Contain("ConnectionString is required");
    }

    [Fact]
    public async Task MigrationSet_ShouldCreateTheTable_RerunAsNoOp_AndPassLintAndIdempotency()
    {
        var schema = NewSchema();
        await using var provider = Build(schema);

        var first = (await provider.ApplyMigrationSetsAsync("test")).ValueOrThrow();
        var second = (await provider.ApplyMigrationSetsAsync("test")).ValueOrThrow();

        first.Single(set => set.Set == SetName).Applied.Should().Equal("001-data-protection-keys");
        second.Single(set => set.Set == SetName).Applied.Should().BeEmpty();
        (await TableExistsAsync(schema, Table)).Should().BeTrue();
        (await CountAsync(schema, $"{SetName}_migration_history")).Should().Be(1);
        await MigrationLint.AssertCleanAsync(provider, lint => lint.ExpandOnlyAfter(SetName, 0));
        var broker = provider.GetRequiredService<IMigrationSetRegistry>().GetBroker(SetName);
        var proving = NewSchema();
        await using var migrator = MigratorHarness.CreatePostgres(database.ConnectionString, sets => sets.Add(SetName, _ => broker, options =>
        {
            options.SchemaName = proving;
            options.SchemaOwner = PostgresDataProtectionKeysConstants.SchemaOwner;
        }));
        await migrator.AssertIdempotentAsync(SetName);
    }

    [Fact]
    public async Task MigrationSet_ShouldCreateTheDocumentedTable_WithAUniqueFriendlyName()
    {
        var schema = await MigratedSchemaAsync();

        var columns = await ColumnsAsync(schema, Table);

        columns.Should().Equal(
            "id:bigint:NO:ALWAYS",
            "friendly_name:text:NO:",
            "xml:text:NO:",
            "created_at:timestamp with time zone:NO:");
        (await ConstraintsAsync(schema, Table)).Should().BeEquivalentTo("pk_data_protection_keys:p", "uq_data_protection_keys_friendly_name:u");
        await using var connection = await OpenAsync();
        await InsertRawAsync(connection, schema, Table, "key-1", "<a/>");
        var duplicate = async () => await InsertRawAsync(connection, schema, Table, "key-1", "<b/>");
        (await duplicate.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.UniqueViolation);
        (await CreatedAtAsync(connection, schema, Table, "key-1")).Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task MigrationSet_ShouldRollBack_ByDroppingTheTable()
    {
        var schema = await MigratedSchemaAsync();
        var broker = Build(schema).GetRequiredService<IMigrationSetRegistry>().GetBroker(SetName);

        var rollback = broker.Read().ValueOrThrow().Single().RollbackSql;

        rollback.Should().Contain("DROP TABLE IF EXISTS {{schema}}.data_protection_keys");
    }

    [Fact]
    public async Task MigrationSets_ShouldCoexistWithTheDistributedCache_OnOneDatabase()
    {
        var keys = NewSchema();
        var cache = NewSchema();
        var services = new ServiceCollection().AddLogging();
        services.AddPostgresDistributedCache(options =>
        {
            options.ConnectionString = database.ConnectionString;
            options.Schema = cache;
        });
        services.AddPostgresDataProtectionKeys(options =>
        {
            options.ConnectionString = database.ConnectionString;
            options.Schema = keys;
        });
        await using var provider = services.BuildServiceProvider();

        var applied = (await provider.ApplyMigrationSetsAsync("test")).ValueOrThrow();

        applied.Select(set => set.Set).Should().BeEquivalentTo(PostgresDistributedCacheConstants.MigrationSetName, SetName);
        (await TableExistsAsync(keys, Table)).Should().BeTrue();
        (await TableExistsAsync(cache, PostgresDistributedCacheConstants.DefaultTableName)).Should().BeTrue();
    }

    [Fact]
    public async Task HostSection_ShouldRenameSchemaAndTable_ForTheSetAndTheStore()
    {
        var schema = NewSchema();
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DataProtection:Postgres:ConnectionString"] = database.ConnectionString,
            ["DataProtection:Postgres:Schema"] = schema,
            ["DataProtection:Postgres:TableName"] = "ring_keys",
        }).Build());
        services.AddPostgresDataProtectionKeys(options => options.Schema = "overridden_by_the_section");
        await using var provider = services.BuildServiceProvider();

        (await provider.ApplyMigrationSetsAsync("test")).ValueOrThrow();
        var repository = Repository(provider);
        repository.StoreElement(new XElement("key", new XAttribute("id", "renamed")), "key-renamed");

        provider.GetRequiredService<IMigrationSetRegistry>().GetOptions(SetName).SchemaName.Should().Be(schema);
        (await TableExistsAsync(schema, "ring_keys")).Should().BeTrue();
        (await TableExistsAsync(schema, Table)).Should().BeFalse();
        (await CountAsync(schema, "ring_keys")).Should().Be(1);
        repository.GetAllElements().Should().ContainSingle();
    }

    [Fact]
    public async Task GetAllElements_ShouldReturnEveryKey_InTheOrderTheyWereStored()
    {
        var schema = await MigratedSchemaAsync();
        using var provider = Build(schema);
        var repository = Repository(provider);
        foreach (var name in new[] { "b", "a", "c" })
            repository.StoreElement(new XElement("key", new XAttribute("id", name)), $"key-{name}");

        var elements = repository.GetAllElements();

        elements.Select(element => (string?)element.Attribute("id")).Should().Equal("b", "a", "c");
    }

    [Fact]
    public async Task GetAllElements_ShouldReturnEveryKey_InIdOrder_WhenAnUpdateMovedTheFirstRow()
    {
        var schema = await MigratedSchemaAsync();
        using var provider = Build(schema);
        var repository = Repository(provider);
        foreach (var name in new[] { "a", "b", "c" })
            repository.StoreElement(new XElement("key", new XAttribute("id", name)), $"key-{name}");

        // An UPDATE writes a new row version, so a SELECT without ORDER BY returns the first key last (2, 3, 1).
        await using (var connection = await OpenAsync())
        await using (var update = connection.CreateCommand())
        {
            update.CommandText = $"UPDATE \"{schema}\".\"{Table}\" SET xml = xml WHERE friendly_name = 'key-a'";
            (await update.ExecuteNonQueryAsync()).Should().Be(1);
        }

        repository.GetAllElements().Select(element => (string?)element.Attribute("id")).Should().Equal("a", "b", "c");
    }

    [Fact]
    public async Task GetAllElements_ShouldBeEmpty_WhenNothingWasStored()
    {
        var schema = await MigratedSchemaAsync();
        using var provider = Build(schema);

        Repository(provider).GetAllElements().Should().BeEmpty();
    }

    [Fact]
    public async Task StoreElement_ShouldKeepTheXmlUntouched_ByteForByte()
    {
        var schema = await MigratedSchemaAsync();
        using var provider = Build(schema);
        var repository = Repository(provider);
        var element = new XElement(
            "key",
            new XAttribute("id", "a\"&<b"),
            new XElement("descriptor", new XElement("secret", " padded  value "), new XElement("blank", " "), new XElement("text", "é日本\U0001F511 & <tag> ]]>"), new XCData("raw <cdata>")),
            new XElement("nested", new XElement("deep", "x")));

        repository.StoreElement(element, "key-fidelity");

        (await RawXmlAsync(schema, Table, "key-fidelity")).Should().Be(element.ToString(SaveOptions.DisableFormatting));
        var loaded = repository.GetAllElements().Single();
        XNode.DeepEquals(element, loaded).Should().BeTrue("a key read back must equal the key stored, whitespace and all");
        ((string)loaded.Descendants("blank").Single()).Should().Be(" ");
    }

    [Fact]
    public async Task StoreElement_ShouldKeepTheFirstXml_WhenAFriendlyNameRepeats()
    {
        var schema = await MigratedSchemaAsync();
        using var logs = new CapturedLogs();
        using var provider = Build(schema, logs: logs);
        var repository = Repository(provider);

        repository.StoreElement(new XElement("key", new XAttribute("id", "first")), "key-same");
        repository.StoreElement(new XElement("key", new XAttribute("id", "second")), "key-same");

        (await CountAsync(schema, Table)).Should().Be(1);
        repository.GetAllElements().Single().Attribute("id")!.Value.Should().Be("first");
        logs.Messages(7114).Should().ContainSingle().Which.Should().Contain("key-same").And.Contain("already");
        logs.Levels(7114).Should().ContainSingle().Which.Should().Be(LogLevel.Warning);
    }

    [Fact]
    public async Task StoreElement_ShouldKeepEveryElement_WhenThereIsNoFriendlyName()
    {
        var schema = await MigratedSchemaAsync();
        using var provider = Build(schema);
        var repository = Repository(provider);

        repository.StoreElement(new XElement("key", new XAttribute("id", "1")), null!);
        repository.StoreElement(new XElement("key", new XAttribute("id", "2")), "");

        repository.GetAllElements().Select(element => (string?)element.Attribute("id")).Should().Equal("1", "2");
    }

    [Fact]
    public async Task StoreElement_ShouldLogTheFriendlyName_AndNeverTheKeyMaterial()
    {
        var schema = await MigratedSchemaAsync();
        using var logs = new CapturedLogs();
        using var provider = Build(schema, logs: logs);

        Repository(provider).StoreElement(new XElement("key", new XElement("secret", "top-secret-material")), "key-logged");

        logs.Messages(7113).Should().ContainSingle().Which.Should().Be("Data Protection key key-logged stored in PostgreSQL");
        logs.All.Should().NotContain(message => message.Contains("top-secret-material", StringComparison.Ordinal));
    }

    [Fact]
    public async Task StoreElement_ShouldRejectANullElement()
    {
        var schema = await MigratedSchemaAsync();
        using var provider = Build(schema);

        var store = () => Repository(provider).StoreElement(null!, "key-null");

        store.Should().Throw<ArgumentNullException>();
        (await CountAsync(schema, Table)).Should().Be(0);
    }

    [Fact]
    public async Task StoreElement_ShouldKeepEveryKey_WhenTwoProvidersStoreAtOnce()
    {
        var schema = await MigratedSchemaAsync();
        using var first = Build(schema);
        using var second = Build(schema);
        var repositories = new[] { Repository(first), Repository(second) };

        await Task.WhenAll(Enumerable.Range(0, 40).Select(index => Task.Run(() =>
            repositories[index % 2].StoreElement(new XElement("key", new XAttribute("id", index)), $"key-{index}"))));

        (await CountAsync(schema, Table)).Should().Be(40);
        repositories[0].GetAllElements().Select(element => (int)element.Attribute("id")!).Should().BeEquivalentTo(Enumerable.Range(0, 40));
        repositories[1].GetAllElements().Should().HaveCount(40);
    }

    [Fact]
    public async Task StoreElement_ShouldStoreOneRow_WhenTwoProvidersStoreOneFriendlyNameAtOnce()
    {
        var schema = await MigratedSchemaAsync();
        using var first = Build(schema);
        using var second = Build(schema);
        var repositories = new[] { Repository(first), Repository(second) };

        var stores = () => Task.WhenAll(Enumerable.Range(0, 20).Select(index => Task.Run(() =>
            repositories[index % 2].StoreElement(new XElement("key", new XAttribute("id", index)), "key-contended"))));

        await stores.Should().NotThrowAsync();
        (await CountAsync(schema, Table)).Should().Be(1);
    }

    [Fact]
    public async Task Store_ShouldNeverCreateItsTable()
    {
        var schema = NewSchema();
        using var provider = Build(schema);
        var repository = Repository(provider);

        var read = () => repository.GetAllElements();
        var store = () => repository.StoreElement(new XElement("key"), "key-early");

        read.Should().Throw<PostgresException>().Which.SqlState.Should().Be(PostgresErrorCodes.UndefinedTable);
        store.Should().Throw<PostgresException>().Which.SqlState.Should().Be(PostgresErrorCodes.UndefinedTable);
        (await TableExistsAsync(schema, Table)).Should().BeFalse();
    }

    private static string Protect(IServiceProvider provider, string value) =>
        provider.GetRequiredService<IDataProtectionProvider>().CreateProtector("guest").Protect(value);

    private static string Unprotect(IServiceProvider provider, string token) =>
        provider.GetRequiredService<IDataProtectionProvider>().CreateProtector("guest").Unprotect(token);

    private static IXmlRepository Repository(IServiceProvider provider) =>
        provider.GetRequiredService<IOptions<KeyManagementOptions>>().Value.XmlRepository
        ?? throw new InvalidOperationException("No key store is configured.");

    private string NewSchema()
    {
        var schema = "dp_test_" + Guid.NewGuid().ToString("N")[..12];
        _schemas.Add(schema);
        return schema;
    }

    private async Task<string> MigratedSchemaAsync()
    {
        var schema = NewSchema();
        await using var provider = Build(schema);
        (await provider.ApplyMigrationSetsAsync("test")).ValueOrThrow();
        return schema;
    }

    private ServiceProvider Build(
        string schema,
        string environment = "Production",
        string? deployEnvironment = "prod",
        string? keyDirectory = null,
        bool postgres = true,
        ILoggerProvider? logs = null)
    {
        var services = new ServiceCollection();
        services.AddLogging(builder =>
        {
            if (logs is not null)
                builder.AddProvider(logs);
        });
        services.AddSingleton<IHostEnvironment>(new TestEnvironment(environment));
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["DEPLOY_ENVIRONMENT"] = deployEnvironment })
            .Build());
        services.AddPersistentDataProtection(options =>
        {
            options.ApplicationName = "WoD.Tests";
            options.KeyDirectory = keyDirectory;
        });
        if (postgres)
        {
            services.AddPostgresDataProtectionKeys(options =>
            {
                options.ConnectionString = database.ConnectionString;
                options.Schema = schema;
            });
        }

        return services.BuildServiceProvider();
    }

    private async Task<NpgsqlConnection> OpenAsync()
    {
        var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    private async Task<long> CountAsync(string schema, string table)
    {
        await using var connection = await OpenAsync();
        await using var count = connection.CreateCommand();
        count.CommandText = $"SELECT count(*) FROM \"{schema}\".\"{table}\"";
        return (long)(await count.ExecuteScalarAsync())!;
    }

    private async Task<bool> TableExistsAsync(string schema, string table)
    {
        await using var connection = await OpenAsync();
        await using var exists = connection.CreateCommand();
        exists.CommandText = "SELECT to_regclass(@name) IS NOT NULL";
        exists.Parameters.Add(new NpgsqlParameter("name", $"{schema}.{table}"));
        return (bool)(await exists.ExecuteScalarAsync())!;
    }

    private async Task<string> RawXmlAsync(string schema, string table, string friendlyName)
    {
        await using var connection = await OpenAsync();
        await using var read = connection.CreateCommand();
        read.CommandText = $"SELECT xml FROM \"{schema}\".\"{table}\" WHERE friendly_name = @name";
        read.Parameters.Add(new NpgsqlParameter("name", friendlyName));
        return (string)(await read.ExecuteScalarAsync())!;
    }

    private async Task<List<string>> ColumnsAsync(string schema, string table)
    {
        await using var connection = await OpenAsync();
        await using var read = connection.CreateCommand();
        read.CommandText = """
            SELECT column_name || ':' || data_type || ':' || is_nullable || ':' || coalesce(identity_generation, '')
            FROM information_schema.columns
            WHERE table_schema = @schema AND table_name = @table
            ORDER BY ordinal_position
            """;
        read.Parameters.Add(new NpgsqlParameter("schema", schema));
        read.Parameters.Add(new NpgsqlParameter("table", table));
        var columns = new List<string>();
        await using var reader = await read.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            columns.Add(reader.GetString(0));
        return columns;
    }

    private async Task<List<string>> ConstraintsAsync(string schema, string table)
    {
        await using var connection = await OpenAsync();
        await using var read = connection.CreateCommand();
        read.CommandText = "SELECT conname::text || ':' || contype::text FROM pg_constraint WHERE conrelid = to_regclass(@name) AND contype IN ('p', 'u', 'f', 'c') ORDER BY conname";
        read.Parameters.Add(new NpgsqlParameter("name", $"{schema}.{table}"));
        var constraints = new List<string>();
        await using var reader = await read.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            constraints.Add(reader.GetString(0));
        return constraints;
    }

    private static async Task InsertRawAsync(NpgsqlConnection connection, string schema, string table, string friendlyName, string xml)
    {
        await using var insert = connection.CreateCommand();
        insert.CommandText = $"INSERT INTO \"{schema}\".\"{table}\" (friendly_name, xml) VALUES (@name, @xml)";
        insert.Parameters.Add(new NpgsqlParameter("name", friendlyName));
        insert.Parameters.Add(new NpgsqlParameter("xml", xml));
        await insert.ExecuteNonQueryAsync();
    }

    private static async Task<DateTimeOffset> CreatedAtAsync(NpgsqlConnection connection, string schema, string table, string friendlyName)
    {
        await using var read = connection.CreateCommand();
        read.CommandText = $"SELECT created_at FROM \"{schema}\".\"{table}\" WHERE friendly_name = @name";
        read.Parameters.Add(new NpgsqlParameter("name", friendlyName));
        var stamp = (DateTime)(await read.ExecuteScalarAsync())!;
        return new DateTimeOffset(DateTime.SpecifyKind(stamp, DateTimeKind.Utc));
    }

    /// <summary>One PostgreSQL container for the class.</summary>
    public sealed class KeyStoreDatabase : IAsyncLifetime
    {
        private readonly PostgreSqlContainer _container = new PostgreSqlBuilder().WithImage(PostgresFixture.DefaultImage).Build();

        public string ConnectionString => _container.GetConnectionString();

        public Task InitializeAsync() => _container.StartAsync();

        public Task DisposeAsync() => _container.DisposeAsync().AsTask();
    }

    private sealed class CapturedLogs : ILoggerProvider
    {
        private readonly ConcurrentQueue<(int Id, LogLevel Level, string Message)> _entries = new();

        public IEnumerable<string> All => _entries.Select(entry => entry.Message);

        public IEnumerable<string> Messages(int eventId) => _entries.Where(entry => entry.Id == eventId).Select(entry => entry.Message);

        public IEnumerable<LogLevel> Levels(int eventId) => _entries.Where(entry => entry.Id == eventId).Select(entry => entry.Level);

        public ILogger CreateLogger(string categoryName) => new Capture(_entries);

        public void Dispose()
        {
        }

        private sealed class Capture(ConcurrentQueue<(int Id, LogLevel Level, string Message)> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                entries.Enqueue((eventId.Id, logLevel, formatter(state, exception)));
        }
    }

    private sealed class TestEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "WoD.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
