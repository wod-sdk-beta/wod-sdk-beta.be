using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WoW.Two.Sdk.Beta.Be.Web.Json;
using WoW.Two.Sdk.Beta.Be.Web.OpenApi;
using Xunit;

namespace WoW.Two.Sdk.Beta.Be.Web.Tests.Json;

/// <summary>Covers enum input over real requests: an enum without flags refuses combined and numeric values, wherever it is bound from.</summary>
public sealed class StrictEnumInputTests
{
    [Theory]
    [InlineData("""{"transaction":"sale,exchange"}""")]
    [InlineData("""{"transaction":"sale, exchange"}""")]
    [InlineData("""{"transaction":"sale,"}""")]
    [InlineData("""{"transaction":"sale\u002Cexchange"}""")] // an escaped comma is a comma
    [InlineData("""{"transaction":1}""")]
    [InlineData("""{"transaction":"1"}""")]
    [InlineData("""{"transactions":["sale,exchange"]}""")]
    [InlineData("""{"counts":{"sale,exchange":1}}""")]
    [InlineData("""{"counts":{"1":1}}""")]
    [InlineData("""{"named":"plain,on-hold"}""")]
    [InlineData("""{"access":3}""")]
    public async Task Body_ShouldAnswer400_WhenAnEnumValueIsCombinedOrNumeric(string json)
    {
        await using var app = await StartAsync();
        using var content = new StringContent(json, Encoding.UTF8, "application/json");

        using var response = await app.GetTestClient().PostAsync("/strict-enums/body", content);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("""{"transaction":"exchange"}""", """{"transaction":"exchange"}""")]
    [InlineData("""{"transaction":"Exchange"}""", """{"transaction":"exchange"}""")]
    [InlineData("""{"transaction":null}""", "{}")]
    [InlineData("""{"transactions":["sale","exchange"]}""", """{"transactions":["sale","exchange"]}""")]
    [InlineData("""{"counts":{"exchange":2}}""", """{"counts":{"exchange":2}}""")]
    [InlineData("""{"access":"read,write"}""", """{"access":"read, write"}""")]
    [InlineData("""{"access":"read, write"}""", """{"access":"read, write"}""")]
    [InlineData("""{"named":"on-hold"}""", """{"named":"on-hold"}""")]
    [InlineData("""{"named":"a, b"}""", """{"named":"a, b"}""")]
    public async Task Body_ShouldBind_WhenEnumValuesAreValid(string json, string expected)
    {
        await using var app = await StartAsync();
        using var content = new StringContent(json, Encoding.UTF8, "application/json");

        using var response = await app.GetTestClient().PostAsync("/strict-enums/body", content);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be(expected);
    }

    [Theory]
    [InlineData("query?transaction=sale,exchange")]
    [InlineData("query?transaction=sale%2C%20exchange")]
    [InlineData("query?transaction=sale,")]
    [InlineData("query?transaction=1")]
    [InlineData("query?transaction=-1")]
    [InlineData("query?transaction=%2B1")]
    [InlineData("query?transaction=%201")]
    [InlineData("query?transaction=loan")]
    [InlineData("query?x=sale&x=1")]
    [InlineData("query?x=sale,exchange")]
    [InlineData("query?y=0")]
    [InlineData("query?named=plain,onHold")]
    [InlineData("query?filter.kind=sale,exchange")]
    [InlineData("required?transaction=sale,exchange")]
    [InlineData("required?transaction=1")]
    [InlineData("required?transaction=")]
    [InlineData("route/sale,exchange")]
    [InlineData("route/1")]
    public async Task Url_ShouldAnswer400_WhenAnEnumValueIsCombinedNumericOrUnknown(string path)
    {
        await using var app = await StartAsync();

        using var response = await app.GetTestClient().GetAsync($"/strict-enums/{path}");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("query?transaction=exchange", """{"transaction":"exchange"}""")]
    [InlineData("query?transaction=EXCHANGE", """{"transaction":"exchange"}""")]
    [InlineData("query?transaction=", "{}")]
    [InlineData("query", "{}")]
    [InlineData("query?x=sale&x=Exchange", """{"x":["sale","exchange"]}""")]
    [InlineData("query?y=sale&y=exchange", """{"y":["sale","exchange"]}""")]
    [InlineData("query?named=OnHold", """{"named":"on-hold"}""")]
    [InlineData("query?access=read,write", """{"access":"read, write"}""")]
    [InlineData("query?access=3", """{"access":"read, write"}""")]
    [InlineData("query?filter.kind=sale", """{"filtered":"sale"}""")]
    [InlineData("required?transaction=exchange", """{"transaction":"exchange"}""")]
    [InlineData("route/Exchange", """{"transaction":"exchange"}""")]
    public async Task Url_ShouldBind_WhenEnumValuesAreValid(string path, string expected)
    {
        await using var app = await StartAsync();

        using var response = await app.GetTestClient().GetAsync($"/strict-enums/{path}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be(expected);
    }

    [Theory]
    [InlineData("sale,exchange", HttpStatusCode.BadRequest)]
    [InlineData("1", HttpStatusCode.BadRequest)]
    [InlineData("exchange", HttpStatusCode.OK)]
    public async Task HeaderAndForm_ShouldFollowTheSameRule(string value, HttpStatusCode expected)
    {
        await using var app = await StartAsync();
        var client = app.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/strict-enums/header");
        request.Headers.Add("X-Transaction", value);
        using var form = new FormUrlEncodedContent([new KeyValuePair<string, string>("transaction", value)]);

        using var header = await client.SendAsync(request);
        using var posted = await client.PostAsync("/strict-enums/form", form);

        header.StatusCode.Should().Be(expected);
        posted.StatusCode.Should().Be(expected);
    }

    [Fact]
    public async Task OpenApiDocument_ShouldKeepItsEnumValues()
    {
        var strict = await ReadOpenApiAsync(services => services.AddControllersWithSdkJson());
        var lenient = await ReadOpenApiAsync(services => services.AddControllers().AddJsonStringEnums());

        strict.Should().Be(lenient);
        var values = EnumValues(JsonNode.Parse(strict)).ToArray();
        values.Should().Contain("sale|exchange");
        values.Should().Contain("plain|on-hold|a, b");
    }

    private static async Task<WebApplication> StartAsync(
        Func<IServiceCollection, IMvcBuilder>? controllers = null,
        bool openApi = false)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        var mvc = controllers?.Invoke(builder.Services) ?? builder.Services.AddControllersWithSdkJson();
        mvc.AddApplicationPart(typeof(StrictEnumController).Assembly);
        if (openApi)
        {
            AddStrictEnumDocument(builder.Services);
        }

        var app = builder.Build();
        app.MapControllers();
        if (openApi)
        {
            app.MapOpenApiEndpoint();
        }

        await app.StartAsync();
        return app;
    }

    private static void AddStrictEnumDocument(IServiceCollection services)
    {
        services.AddOpenApiDefaults();
        // the generator reads the HTTP JSON options, not the controller ones
        services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(
            new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false)));
        services.Configure<OpenApiOptions>("v1", options => options.ShouldInclude =
            description => description.RelativePath?.StartsWith("strict-enums", StringComparison.Ordinal) == true);
    }

    private static async Task<string> ReadOpenApiAsync(Func<IServiceCollection, IMvcBuilder> controllers)
    {
        await using var app = await StartAsync(controllers, openApi: true);

        return await app.GetTestClient().GetStringAsync("/openapi/v1.json");
    }

    private static IEnumerable<string> EnumValues(JsonNode? node)
    {
        if (node is JsonObject map)
        {
            if (map["enum"] is JsonArray values)
            {
                yield return string.Join('|', values.Select(value => value?.ToString()).Where(value => !string.IsNullOrEmpty(value)));
            }

            foreach (var nested in map.SelectMany(property => EnumValues(property.Value)))
            {
                yield return nested;
            }
        }
        else if (node is JsonArray items)
        {
            foreach (var nested in items.SelectMany(EnumValues))
            {
                yield return nested;
            }
        }
    }
}

public enum StrictTransaction
{
    Sale,
    Exchange,
}

[Flags]
public enum StrictAccess
{
    None = 0,
    Read = 1,
    Write = 2,
}

public enum StrictNamed
{
    Plain,

    [JsonStringEnumMemberName("on-hold")]
    OnHold,

    [JsonStringEnumMemberName("a, b")]
    Joined,
}

public sealed record StrictEnumBody
{
    public StrictTransaction? Transaction { get; init; }

    public StrictAccess? Access { get; init; }

    public StrictNamed? Named { get; init; }

    public IReadOnlyList<StrictTransaction>? Transactions { get; init; }

    public IReadOnlyDictionary<StrictTransaction, int>? Counts { get; init; }
}

public sealed record StrictEnumFilter
{
    public StrictTransaction? Kind { get; init; }
}

public sealed record StrictEnumEcho
{
    public StrictTransaction? Transaction { get; init; }

    public StrictAccess? Access { get; init; }

    public StrictNamed? Named { get; init; }

    public IReadOnlyList<StrictTransaction>? X { get; init; }

    public IReadOnlyList<StrictTransaction>? Y { get; init; }

    public StrictTransaction? Filtered { get; init; }
}

[ApiController]
[Route("strict-enums")]
public sealed class StrictEnumController : ControllerBase
{
    [HttpPost("body")]
    public StrictEnumBody Body(StrictEnumBody body) => body;

    [HttpGet("query")]
    public StrictEnumEcho Query(
        [FromQuery] StrictTransaction? transaction,
        [FromQuery] StrictAccess? access,
        [FromQuery] StrictNamed? named,
        [FromQuery] StrictTransaction[]? x,
        [FromQuery] List<StrictTransaction>? y,
        [FromQuery] StrictEnumFilter filter)
        => new()
        {
            Transaction = transaction,
            Access = access,
            Named = named,
            X = x is { Length: > 0 } ? x : null,
            Y = y is { Count: > 0 } ? y : null,
            Filtered = filter?.Kind,
        };

    [HttpGet("required")]
    public StrictEnumEcho Required([FromQuery] StrictTransaction transaction) => new() { Transaction = transaction };

    [HttpGet("route/{transaction}")]
    public StrictEnumEcho FromPath(StrictTransaction transaction) => new() { Transaction = transaction };

    [HttpGet("header")]
    public StrictEnumEcho Header([FromHeader(Name = "X-Transaction")] StrictTransaction? transaction) => new() { Transaction = transaction };

    [HttpPost("form")]
    public StrictEnumEcho Form([FromForm] StrictTransaction? transaction) => new() { Transaction = transaction };
}
