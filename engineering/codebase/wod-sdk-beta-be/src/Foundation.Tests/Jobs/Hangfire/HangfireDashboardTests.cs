using System.Net;
using AwesomeAssertions;
using Hangfire.Dashboard;
using Hangfire.Logging;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using WoD.Sdk.Beta.Be.Jobs.Hangfire;
using Xunit;

namespace WoD.Sdk.Beta.Be.Foundation.Tests.Jobs.Hangfire;

/// <summary>The dashboard answers only to the filters it was given, and to loopback requests alone when it was given none.</summary>
[Collection(HangfireStateCollection.Name)]
public sealed class HangfireDashboardTests
{
    private const string LoopbackAddress = "127.0.0.1";
    private const string RemoteAddress = "203.0.113.9";

    [Fact]
    public async Task UseHangfireJobsDashboard_ShouldStayLocalOnly_WhenNoFilterIsGiven()
    {
        (await RequestAsync(app => app.UseHangfireJobsDashboard("/jobs"), RemoteAddress)).Should().Be(StatusCodes.Status401Unauthorized);
        (await RequestAsync(app => app.UseHangfireJobsDashboard("/jobs"), LoopbackAddress)).Should().NotBe(StatusCodes.Status401Unauthorized);
    }

    [Fact]
    public async Task UseHangfireJobsDashboard_ShouldApplyTheGivenFilters()
    {
        var deny = new RecordingFilter(allow: false);
        (await RequestAsync(app => app.UseHangfireJobsDashboard("/jobs", [deny]), LoopbackAddress)).Should().Be(StatusCodes.Status401Unauthorized);
        deny.Calls.Should().Be(1);

        // A given filter replaces the loopback rule: a remote request it allows gets in.
        var allow = new RecordingFilter(allow: true);
        (await RequestAsync(app => app.UseHangfireJobsDashboard("/jobs", [allow]), RemoteAddress)).Should().NotBe(StatusCodes.Status401Unauthorized);
        allow.Calls.Should().Be(1);
    }

    [Fact]
    public void UseHangfireJobsDashboard_ShouldRefuseAnEmptyFilterList()
    {
        // Hangfire reads an empty list as allow-all.
        var app = new ApplicationBuilder(new ServiceCollection().BuildServiceProvider());

        var act = () => app.UseHangfireJobsDashboard("/jobs", []);

        act.Should().Throw<ArgumentException>();
    }

    /// <summary>Sends one GET to the dashboard's root through a pipeline <paramref name="configure"/> builds, from the given client address.</summary>
    /// <param name="configure">Adds the dashboard to the pipeline.</param>
    /// <param name="remoteAddress">The client address.</param>
    private static async Task<int> RequestAsync(Func<IApplicationBuilder, IApplicationBuilder> configure, string remoteAddress)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInMemoryHangfireJobs();
        await using var provider = services.BuildServiceProvider();

        try
        {
            var builder = new ApplicationBuilder(provider);
            configure(builder);
            var pipeline = builder.Build();

            var context = new DefaultHttpContext { RequestServices = provider };
            context.Request.Method = HttpMethods.Get;
            context.Request.Path = "/jobs/";
            context.Connection.RemoteIpAddress = IPAddress.Parse(remoteAddress);
            context.Connection.LocalIpAddress = IPAddress.Parse("10.0.0.1");
            context.Response.Body = new MemoryStream();
            await pipeline(context);
            return context.Response.StatusCode;
        }
        finally
        {
            // Hangfire keeps the provider's logger factory in process-wide state; do not leave a disposed one for the next test.
            LogProvider.SetCurrentLogProvider(null);
        }
    }

    /// <summary>Answers every request with a fixed verdict and counts the calls.</summary>
    /// <param name="allow">The verdict.</param>
    private sealed class RecordingFilter(bool allow) : IDashboardAuthorizationFilter
    {
        /// <summary>Gets how many requests the filter judged.</summary>
        public int Calls { get; private set; }

        /// <inheritdoc />
        public bool Authorize(DashboardContext context)
        {
            Calls++;
            return allow;
        }
    }
}
