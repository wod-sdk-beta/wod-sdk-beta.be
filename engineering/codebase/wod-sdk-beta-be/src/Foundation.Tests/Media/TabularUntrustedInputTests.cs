using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using AwesomeAssertions;
using ClosedXML.Excel;
using Microsoft.Extensions.DependencyInjection;
using WoD.Sdk.Beta.Be.Foundation.Errors;
using WoD.Sdk.Beta.Be.Media.BackgroundRemoval;
using WoD.Sdk.Beta.Be.Media.Csv;
using WoD.Sdk.Beta.Be.Media.Csv.Parsers;
using WoD.Sdk.Beta.Be.Media.Errors;
using WoD.Sdk.Beta.Be.Media.Excel;
using WoD.Sdk.Beta.Be.Media.Excel.Parsers;
using WoD.Sdk.Beta.Be.Media.Tabular;
using Xunit;

namespace WoD.Sdk.Beta.Be.Foundation.Tests.Media;

/// <summary>Untrusted CSV and XLSX files: zip bombs, unbounded rows and fields, and faults that must be a refusal.</summary>
public sealed class TabularUntrustedInputTests
{
    [Fact]
    public async Task Xlsx_ShouldRefuseAPackageThatExpandsPastTheLimit()
    {
        var parser = Excel(options => options.MaxUncompressedBytes = 1024 * 1024);

        var reason = await Reason(() => parser.ReadAsync<Item>(Stream(Workbook(rows: 2, bombBytes: 5 * 1024 * 1024))).ToListAsync().AsTask());

        reason.Should().Be("tabular_too_large");
    }

    [Fact]
    public async Task Xlsx_ShouldRefuseAPackageWithTooManyEntries()
    {
        var parser = Excel(options => options.MaxZipEntries = 5);

        (await Reason(() => parser.ReadAsync<Item>(Stream(Workbook(rows: 2, extraEntries: 10))).ToListAsync().AsTask())).Should().Be("tabular_too_large");
    }

    [Fact]
    public async Task Xlsx_ShouldRefuseAFileOverTheInputLimit()
    {
        var parser = Excel(options => options.MaxInputBytes = 1000);

        (await Reason(() => parser.ReadAsync<Item>(Stream(Workbook(rows: 2))).ToListAsync().AsTask())).Should().Be("tabular_too_large");
    }

    [Fact]
    public async Task Xlsx_ShouldRefuseMoreRowsThanTheLimit()
    {
        var parser = Excel(options => options.MaxRows = 5);

        (await Reason(() => parser.ReadAsync<Item>(Stream(Workbook(rows: 10))).ToListAsync().AsTask())).Should().Be("tabular_too_large");
    }

    [Fact]
    public async Task Xlsx_ShouldRefuseMoreColumnsThanTheLimit()
    {
        var parser = Excel(options => options.MaxColumns = 1);

        (await Reason(() => parser.ReadAsync<Item>(Stream(Workbook(rows: 2))).ToListAsync().AsTask())).Should().Be("tabular_too_large");
    }

    [Fact]
    public async Task Xlsx_ShouldRefuseAnOverlongCell()
    {
        var parser = Excel(options => options.MaxFieldLength = 10);

        (await Reason(() => parser.ReadAsync<Item>(Stream(Workbook(rows: 1, name: new string('x', 50)))).ToListAsync().AsTask())).Should().Be("tabular_too_large");
    }

    [Fact]
    public async Task Xlsx_ShouldRefuseAFileThatIsNotAWorkbook()
        => (await Reason(() => Excel().ReadAsync<Item>(Stream(Encoding.ASCII.GetBytes("not a workbook"))).ToListAsync().AsTask())).Should().Be("tabular_unreadable");

    [Fact]
    public async Task Xlsx_ShouldRefuseAnUnknownWorksheetAsARefusal()
        => (await Reason(() => Excel().ReadAsync<Item>(Stream(Workbook(rows: 1)), "Missing").ToListAsync().AsTask())).Should().Be("tabular_worksheet_missing");

    [Fact]
    public async Task Xlsx_ShouldStillReadAFileWithinTheLimits()
    {
        var read = await Excel().ReadAsync<Item>(Stream(Workbook(rows: 3))).ToListAsync();

        read.Select(item => item.Qty).Should().Equal(1, 2, 3);
    }

    [Fact]
    public async Task Csv_ShouldRefuseMoreRowsThanTheLimit()
    {
        var parser = Csv(options => options.MaxRows = 5);

        (await Reason(() => parser.ReadAsync<Item>(Stream(CsvText(rows: 10))).ToListAsync().AsTask())).Should().Be("tabular_too_large");
    }

    [Fact]
    public async Task Csv_ShouldRefuseAFieldOverTheLimit()
    {
        var parser = Csv(options => options.MaxFieldLength = 10);

        (await Reason(() => parser.ReadAsync<Item>(Stream(CsvText(rows: 1, name: new string('x', 100)))).ToListAsync().AsTask())).Should().Be("tabular_too_large");
    }

    [Fact]
    public async Task Csv_ShouldRefuseAFileOverTheInputLimit()
    {
        var parser = Csv(options => options.MaxInputBytes = 50);

        (await Reason(() => parser.ReadAsync<Item>(Stream(CsvText(rows: 100))).ToListAsync().AsTask())).Should().Be("tabular_too_large");
    }

    [Fact]
    public async Task Csv_ShouldRefuseMoreColumnsThanTheLimit()
    {
        var parser = Csv(options => options.MaxColumns = 1);

        (await Reason(() => parser.ReadAsync<Item>(Stream(CsvText(rows: 2))).ToListAsync().AsTask())).Should().Be("tabular_too_large");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Csv_ShouldRefuseAHugeLineOfDelimitersQuickly_WithoutAllocatingForEveryField(bool asHeader)
    {
        var commas = new string(',', 40_000_000);
        var bytes = Encoding.UTF8.GetBytes(asHeader ? $"{commas}\n1,2\n" : $"Name,Qty\n{commas}\n");
        var parser = Csv();
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var clock = Stopwatch.StartNew();

        var reason = await Reason(() => parser.ReadAsync<Item>(Stream(bytes)).ToListAsync().AsTask());

        reason.Should().Be("tabular_too_large");
        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(1));
        (GC.GetAllocatedBytesForCurrentThread() - allocated).Should().BeLessThan(64L * 1024 * 1024);
    }

    [Fact]
    public async Task Csv_ShouldCountAnUnquotedDelimiterAfterAQuoteThatOpensNoField()
    {
        var parser = Csv(options => options.MaxColumns = 100);
        var bytes = Encoding.UTF8.GetBytes("Name,Qty\na\"" + new string(',', 5000) + "\n");

        (await Reason(() => parser.ReadAsync<Item>(Stream(bytes)).ToListAsync().AsTask())).Should().Be("tabular_too_large");
    }

    [Fact]
    public async Task Csv_ShouldNotCountDelimitersInsideQuotes_EscapedQuotesIncluded()
    {
        var parser = Csv(options => options.MaxColumns = 3);
        var text = "\"Name\",\"Qty\"\n\"a,b,c,d,e,f\",1\n\"he said \"\"a,b,c,d,e\"\" ok\",2\n";

        var read = await parser.ReadAsync<Item>(Stream(Encoding.UTF8.GetBytes(text))).ToListAsync();

        read.Select(item => item.Name).Should().Equal("a,b,c,d,e,f", "he said \"a,b,c,d,e\" ok");
    }

    [Fact]
    public async Task Csv_ShouldRefuseAValueThatDoesNotConvertAsARefusal()
    {
        var text = "Name,Qty\nlamp,not-a-number\n";

        (await Reason(() => Csv().ReadAsync<Item>(Stream(Encoding.UTF8.GetBytes(text))).ToListAsync().AsTask())).Should().Be("tabular_csv_invalid");
    }

    [Fact]
    public async Task Csv_ShouldStillReadAFileWithinTheLimits()
    {
        var read = await Csv().ReadAsync<Item>(Stream(CsvText(rows: 3))).ToListAsync();

        read.Select(item => item.Qty).Should().Equal(1, 2, 3);
    }

    [Fact]
    public void ACsvOnlyHost_ShouldMapATabularRefusalToValidationWithItsReason()
    {
        using var provider = new ServiceCollection().AddCsvExport().BuildServiceProvider();
        var rules = provider.GetServices<IExceptionMappingRule>();

        var error = rules.Select(rule => rule.TryMap(new TabularRowException("tabular_too_large", "too big"))).First(mapped => mapped is not null)!;

        error.Type.Should().Be(AppErrorType.Validation);
        error.Metadata!["messageKey"].Should().Be("tabular_too_large");
    }

    [Theory]
    [InlineData("invalid_image", AppErrorType.Validation)]
    [InlineData("worker_unavailable", AppErrorType.ExternalUnavailable)]
    [InlineData("invalid_worker_output", AppErrorType.ExternalUnavailable)]
    public void ABackgroundRemovalFault_ShouldNotSurfaceAsUnexpected(string code, AppErrorType expected)
    {
        var error = new MediaExceptionMappingRule().TryMap(new BackgroundRemovalException(code, "refused"));

        error.Should().NotBeNull();
        error!.Type.Should().Be(expected);
    }

    private static async Task<string> Reason(Func<Task> act)
        => (await act.Should().ThrowAsync<TabularRowException>()).Which.Reason;

    private static IExcelParser Excel(Action<TabularOptions>? configure = null)
        => new ServiceCollection().AddExcelExport(configure).BuildServiceProvider().GetRequiredService<IExcelParser>();

    private static ICsvParser Csv(Action<TabularOptions>? configure = null)
        => new ServiceCollection().AddCsvExport(configure).BuildServiceProvider().GetRequiredService<ICsvParser>();

    private static MemoryStream Stream(byte[] bytes) => new(bytes);

    private static byte[] CsvText(int rows, string name = "lamp")
        => Encoding.UTF8.GetBytes("Name,Qty\n" + string.Concat(Enumerable.Range(1, rows).Select(row => $"{name},{row}\n")));

    /// <summary>A workbook of <paramref name="rows"/> data rows, optionally with a zip-bomb entry or many extra entries added to the package.</summary>
    private static byte[] Workbook(int rows, string name = "lamp", int bombBytes = 0, int extraEntries = 0)
    {
        using var buffer = new MemoryStream();
        using (var workbook = new XLWorkbook())
        {
            var sheet = workbook.AddWorksheet("Sheet1");
            sheet.Cell(1, 1).Value = "Name";
            sheet.Cell(1, 2).Value = "Qty";
            for (var row = 1; row <= rows; row++)
            {
                sheet.Cell(row + 1, 1).Value = name;
                sheet.Cell(row + 1, 2).Value = row;
            }

            workbook.SaveAs(buffer);
        }

        if (bombBytes == 0 && extraEntries == 0)
            return buffer.ToArray();

        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Update, leaveOpen: true))
        {
            if (bombBytes > 0)
            {
                using var bomb = archive.CreateEntry("xl/bomb.bin", CompressionLevel.SmallestSize).Open();
                bomb.Write(new byte[bombBytes]);
            }

            for (var entry = 0; entry < extraEntries; entry++)
                archive.CreateEntry($"xl/extra{entry}.bin").Open().Dispose();
        }

        return buffer.ToArray();
    }

    public sealed class Item
    {
        public string Name { get; set; } = string.Empty;

        public int Qty { get; set; }
    }
}
