namespace WoW.Two.Sdk.Beta.Be.Web.Contracts.Paging;

/// <summary>Holds the first page index and the page sizes a list read falls back to, is floored at and is capped at.</summary>
public static class PagingConstants
{
    /// <summary>Holds the index of the first page.</summary>
    public const int FirstPageIndex = 0;

    /// <summary>Holds the smallest page size a read serves.</summary>
    public const int MinPageSize = 1;

    /// <summary>Holds the page size when a request names none.</summary>
    public const int DefaultPageSize = 20;

    /// <summary>Holds the largest page size served unless a read raises it.</summary>
    public const int MaxPageSize = 100;
}
