using System.Text.RegularExpressions;
using AwesomeAssertions;
using WoD.Sdk.Beta.Be.Foundation.Errors;
using WoD.Sdk.Beta.Be.Web.ProblemDetails;
using Xunit;

namespace WoD.Sdk.Beta.Be.Web.Tests.ErrorMapping;

/// <summary>The one problem-code vocabulary: the <see cref="AppErrorType"/> names plus the transport codes no error type owns.</summary>
public sealed partial class ProblemCodesTests
{
    [Fact]
    public void ProblemCodes_ShouldListTheAppErrorTypeNamesAndTheTransportCodes()
    {
        string[] transport = ["MethodNotAllowed", "Gone", "PayloadTooLarge", "UnsupportedMediaType", "HttpError", "AntiforgeryValidationFailed"];

        ProblemCodes.All.Should().BeEquivalentTo(Enum.GetNames<AppErrorType>().Concat(transport).Distinct());
        ProblemCodes.MethodNotAllowed.Should().Be("MethodNotAllowed");
        ProblemCodes.Gone.Should().Be(nameof(AppErrorType.Gone));
        ProblemCodes.PayloadTooLarge.Should().Be(nameof(AppErrorType.PayloadTooLarge));
        ProblemCodes.UnsupportedMediaType.Should().Be(nameof(AppErrorType.UnsupportedMediaType));
        ProblemCodes.HttpError.Should().Be("HttpError");
        ProblemCodes.AntiforgeryValidationFailed.Should().Be("AntiforgeryValidationFailed");
    }

    [Fact]
    public void ExplicitProblemCodes_ShouldNameAVocabularyConstant_NeverALiteral()
    {
        var files = Directory.EnumerateFiles(WebSourceDirectory(), "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .ToList();
        files.Should().Contain(file => file.EndsWith("ProblemCodes.cs", StringComparison.Ordinal), "the scan reads the SDK's own Web sources, not an empty folder");

        var literals = files
            .SelectMany(file => ExplicitCode().Matches(File.ReadAllText(file)).Select(match => $"{Path.GetFileName(file)}: {match.Value}"))
            .ToList();

        literals.Should().BeEmpty("a problem code written as a literal is outside ProblemCodes; name a constant and list it in ProblemCodes.All");
    }

    [Theory]
    [InlineData(400, "Validation")]
    [InlineData(401, "Unauthorized")]
    [InlineData(402, "PaymentRequired")]
    [InlineData(403, "Forbidden")]
    [InlineData(404, "NotFound")]
    [InlineData(405, "MethodNotAllowed")]
    [InlineData(409, "Conflict")]
    [InlineData(410, "Gone")]
    [InlineData(413, "PayloadTooLarge")]
    [InlineData(415, "UnsupportedMediaType")]
    [InlineData(422, "BusinessRule")]
    [InlineData(429, "TooManyRequests")]
    [InlineData(499, "Canceled")]
    [InlineData(500, "Unexpected")]
    [InlineData(501, "Unexpected")]
    [InlineData(502, "ExternalRejected")]
    [InlineData(503, "ExternalUnavailable")]
    [InlineData(504, "OperationTimeout")]
    [InlineData(418, "HttpError")]
    public void ForStatus_ShouldNameTheCodeOfTheStatus(int status, string expected)
        => ProblemCodes.ForStatus(status).Should().Be(expected);

    /// <summary>The <c>src</c> folder's <c>Web</c> area, found above the test binaries.</summary>
    private static string WebSourceDirectory()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "WoD.Sdk.Beta.Be.csproj")))
                return Path.Combine(directory.FullName, "Web");
        }

        throw new InvalidOperationException("The SDK source folder (WoD.Sdk.Beta.Be.csproj) is not above the test binaries.");
    }

    /// <summary>A string literal assigned to a problem's <c>code</c> extension: <c>["code"] = "…"</c> or <c>Add("code", "…")</c>.</summary>
    [GeneratedRegex(""""(?:\["code"\]\s*=|"code"\s*,)\s*"[^"]*"""", RegexOptions.None, matchTimeoutMilliseconds: 2000)]
    private static partial Regex ExplicitCode();
}
