using AwesomeAssertions;
using WoD.Sdk.Beta.Be.Codes.Models.Style;
using WoD.Sdk.Beta.Be.Codes.Rendering;
using WoD.Sdk.Beta.Be.Foundation.Validation;
using Xunit;
using BarcodeFormat = WoD.Sdk.Beta.Be.Codes.Models.BarcodeFormat;

namespace WoD.Sdk.Beta.Be.Foundation.Tests.Codes;

/// <summary>A payload the symbology cannot hold is a refused input, not an unhandled library exception.</summary>
public sealed class BarcodeRenderFaultTests
{
    [Fact]
    public void RenderSvg_ShouldRefuseAPayloadTooBigForTheSymbologyAsValidation()
    {
        var act = () => new BarcodeRenderer().RenderSvg(new string('1', 8000), BarcodeFormat.QrCode, StyleSpec.Default);

        act.Should().Throw<ValidationException>();
    }
}
