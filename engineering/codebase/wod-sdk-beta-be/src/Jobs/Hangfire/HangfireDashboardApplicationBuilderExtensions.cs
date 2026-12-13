using Hangfire;
using Hangfire.Dashboard;
using Microsoft.AspNetCore.Builder;

namespace WoD.Sdk.Beta.Be.Jobs.Hangfire;

/// <summary>Hangfire dashboard wiring.</summary>
public static class HangfireDashboardApplicationBuilderExtensions
{
    /// <summary>Maps the Hangfire dashboard; with no filter it answers loopback requests only, and given filters decide every request instead.</summary>
    /// <remarks>Hangfire reads an empty filter list as allow-all, so an empty list is refused rather than opening the dashboard.</remarks>
    /// <param name="app">The application pipeline.</param>
    /// <param name="path">Dashboard path. Default <c>/jobs</c>.</param>
    /// <param name="authorization">The filters that replace the loopback rule, such as one that requires an admin role; null keeps loopback only.</param>
    /// <exception cref="ArgumentException"><paramref name="authorization"/> is empty or holds a null filter.</exception>
    public static IApplicationBuilder UseHangfireJobsDashboard(
        this IApplicationBuilder app,
        string path = "/jobs",
        IEnumerable<IDashboardAuthorizationFilter>? authorization = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var filters = authorization?.ToArray();
        if (filters is { Length: 0 } || filters is not null && Array.Exists(filters, filter => filter is null))
        {
            throw new ArgumentException(
                "Give at least one dashboard authorization filter, none of them null; Hangfire reads an empty list as allow-all. Omit the argument for loopback only.",
                nameof(authorization));
        }

        var options = new DashboardOptions { Authorization = filters ?? [new LocalRequestsOnlyAuthorizationFilter()] };
        return app.UseHangfireDashboard(path, options);
    }
}
