using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WoD.Sdk.Beta.Be.Data.Abstractions;
using WoD.Sdk.Beta.Be.Data.Dapper;
using WoD.Sdk.Beta.Be.Data.Dapper.Repositories;
using WoD.Sdk.Beta.Be.Data.EntityFrameworkCore.Repositories;
using WoD.Sdk.Beta.Be.Data.Tests.Harness;
using WoD.Sdk.Beta.Be.Foundation.Results;
using WoD.Sdk.Beta.Be.Foundation.Validation;

namespace WoD.Sdk.Beta.Be.Data.Tests.Tests;

/// <summary>Every write repository registration needs the entity's validator: resolving one without it fails and names the entity, and with it the repository resolves. The read-only Dapper registration needs none.</summary>
public sealed class RepositoryValidatorRegistrationTests
{
    private const string NoValidatorMessage = "No validator is registered for entity 'Widget'";

    [Fact]
    public void AddEfRepositoriesShouldFailNamingTheEntityWhenNoValidatorIsRegistered()
    {
        using var provider = Build(services => services.AddEfRepositories<DataTestDbContext>());

        AssertMissingValidator(() => provider.GetRequiredService<IRepository<Widget, Guid>>());
        AssertMissingValidator(() => provider.GetRequiredService<IReadRepository<Widget, Guid>>());
    }

    [Fact]
    public void AddEfWriteRepositoriesShouldFailNamingTheEntityWhenNoValidatorIsRegistered()
    {
        using var provider = Build(services => services.AddEfWriteRepositories<DataTestDbContext>());

        AssertMissingValidator(() => provider.GetRequiredService<IWriteRepository<Widget, Guid>>());
    }

    [Fact]
    public void AddEfRepositoryShouldFailNamingTheEntityWhenNoValidatorIsRegistered()
    {
        using var provider = Build(services => services.AddEfRepository<WidgetEfRepository, Widget, Guid>());

        AssertMissingValidator(() => provider.GetRequiredService<IRepository<Widget, Guid>>());
        AssertMissingValidator(() => provider.GetRequiredService<WidgetEfRepository>());
    }

    [Fact]
    public void AddDapperRepositoryShouldFailNamingTheEntityWhenNoValidatorIsRegistered()
    {
        using var provider = Build(services => services.AddDapperRepository<Widget, Guid>());

        AssertMissingValidator(() => provider.GetRequiredService<IRepository<Widget, Guid>>());
        AssertMissingValidator(() => provider.GetRequiredService<IReadRepository<Widget, Guid>>());
    }

    [Fact]
    public void AddDapperReadRepositoryShouldResolveWithoutAValidatorAsAReadOnlyRepository()
    {
        using var provider = Build(services => services.AddDapperReadRepository<Widget, Guid>());

        var repository = provider.GetRequiredService<IReadRepository<Widget, Guid>>();

        repository.Should().NotBeNull();
        repository.Should().NotBeAssignableTo<IWriteRepository<Widget, Guid>>();
        repository.Should().NotBeAssignableTo<DapperRepository<Widget, Guid>>();
        provider.GetService<IRepository<Widget, Guid>>().Should().BeNull();
        provider.GetService<IWriteRepository<Widget, Guid>>().Should().BeNull();
    }

    [Fact]
    public void AddDapperRepositorySubclassShouldFailNamingTheEntityWhenNoValidatorIsRegistered()
    {
        using var provider = Build(services => services.AddDapperRepository<WidgetDapperRepository, Widget, Guid>());

        AssertMissingValidator(() => provider.GetRequiredService<IRepository<Widget, Guid>>());
    }

    [Fact]
    public void AddCqrsRepositoryShouldFailNamingTheEntityWhenNoValidatorIsRegistered()
    {
        using var provider = Build(services => services.AddCqrsRepository<Widget, Guid, DataTestDbContext>());

        AssertMissingValidator(() => provider.GetRequiredService<IWriteRepository<Widget, Guid>>());
        provider.GetRequiredService<IReadRepository<Widget, Guid>>().Should().NotBeNull();
    }

    [Fact]
    public void RegistrationsShouldResolveTheRepositoriesWhenTheValidatorIsRegistered()
    {
        using var ef = Build(services =>
        {
            services.AddSingleton(TestValidators.Accepting<Widget>());
            services.AddEfRepositories<DataTestDbContext>();
            services.AddEfRepository<WidgetEfRepository, Widget, Guid>();
        });
        using var dapper = Build(services =>
        {
            services.AddSingleton(TestValidators.Accepting<Widget>());
            services.AddDapperRepository<Widget, Guid>();
            services.AddDapperRepository<WidgetDapperRepository, Widget, Guid>();
        });
        using var cqrs = Build(services =>
        {
            services.AddSingleton(TestValidators.Accepting<Widget>());
            services.AddCqrsRepository<Widget, Guid, DataTestDbContext>();
        });

        ef.GetRequiredService<IReadRepository<Widget, Guid>>().Should().BeAssignableTo<EfRepository<Widget, Guid>>();
        ef.GetRequiredService<WidgetEfRepository>().Should().NotBeNull();
        dapper.GetRequiredService<IReadRepository<Widget, Guid>>().Should().BeAssignableTo<DapperRepository<Widget, Guid>>();
        dapper.GetRequiredService<WidgetDapperRepository>().Should().NotBeNull();
        cqrs.GetRequiredService<IWriteRepository<Widget, Guid>>().Should().BeAssignableTo<EfRepository<Widget, Guid>>();
        cqrs.GetRequiredService<IReadRepository<Widget, Guid>>().Should().NotBeAssignableTo<IWriteRepository<Widget, Guid>>();
    }

    [Fact]
    public async Task ResolvedRepositoryShouldRunTheRegisteredValidator()
    {
        using var provider = Build(services =>
        {
            services.AddSingleton(TestValidators.Rejecting<Widget>(widget => string.IsNullOrEmpty(widget.Name), nameof(Widget.Name)));
            services.AddEfRepositories<DataTestDbContext>();
        });
        var repository = provider.GetRequiredService<IRepository<Widget, Guid>>();

        var result = await repository.CreateAsync(new Widget { Id = Guid.NewGuid(), Name = string.Empty });

        result.Should().BeOfType<Result<Widget>.Failure>().Which.Error.Should().BeOfType<ValidationError>();
    }

    private static ServiceProvider Build(Action<IServiceCollection> register)
    {
        var services = new ServiceCollection();
        services.AddDbContext<DataTestDbContext>(options =>
            options.UseNpgsql("Host=localhost;Database=unused;Username=unused;Password=unused"));
        services.AddSingleton<IDbConnectionFactory>(new SqliteConnectionFactory("Data Source=:memory:"));
        register(services);
        return services.BuildServiceProvider();
    }

    private static void AssertMissingValidator(Func<object> resolve)
    {
        var exception = resolve.Should().Throw<InvalidOperationException>().Which;

        exception.Message.Should().Contain(NoValidatorMessage).And.Contain("register IValidator<Widget>");
    }

    private sealed class WidgetEfRepository(DataTestDbContext context, IValidator<Widget> validator)
        : EfRepository<Widget, Guid>(context, validator);

    private sealed class WidgetDapperRepository(IDbConnectionFactory factory, IValidator<Widget> validator)
        : DapperRepository<Widget, Guid>(factory, validator);
}
