namespace WoD.Sdk.Beta.Be.Media.Tabular;

/// <summary>Holds the limits that bound CSV and XLSX imports, so an untrusted file cannot exhaust memory or time.</summary>
/// <remarks>Set in code with <c>AddCsvExport(o => …)</c> or <c>AddExcelExport(o => …)</c>, or in the host section <c>Media:Tabular</c>, which is applied last.</remarks>
public sealed record TabularOptions
{
    /// <summary>The host configuration section.</summary>
    public const string SectionName = "Media:Tabular";

    /// <summary>Gets or sets the largest file read, in bytes. Default 50 MB.</summary>
    public long MaxInputBytes { get; set; } = 50L * 1024 * 1024;

    /// <summary>Gets or sets the most bytes an XLSX package may expand to, counted as it is decompressed. Default 200 MB.</summary>
    public long MaxUncompressedBytes { get; set; } = 200L * 1024 * 1024;

    /// <summary>Gets or sets the most entries an XLSX package may hold. Default 1000.</summary>
    public int MaxZipEntries { get; set; } = 1000;

    /// <summary>Gets or sets the most rows a document may hold, header included. Default 500000.</summary>
    public int MaxRows { get; set; } = 500_000;

    /// <summary>Gets or sets the most columns a row may hold. Default 1000.</summary>
    public int MaxColumns { get; set; } = 1000;

    /// <summary>Gets or sets the longest text field or cell, in characters. Default 100000.</summary>
    public int MaxFieldLength { get; set; } = 100_000;
}
