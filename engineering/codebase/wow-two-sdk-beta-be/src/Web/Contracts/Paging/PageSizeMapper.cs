using WoW.Two.Sdk.Beta.Be.Foundation.Paging;
using WoW.Two.Sdk.Beta.Be.Foundation.Paging.Models;

namespace WoW.Two.Sdk.Beta.Be.Web.Contracts.Paging;

/// <summary>Maps a requested page size to the one served: the default when absent, within the minimum and the cap.</summary>
public static class PageSizeMapper
{
    /// <summary>The page size to serve.</summary>
    /// <param name="requested">The requested size.</param>
    /// <param name="maxPageSize">The cap. Default <see cref="PagingConstants.MaxPageSize"/>.</param>
    public static int Clamp(int? requested, int maxPageSize = PagingConstants.MaxPageSize)
    {
        var cap = Math.Max(maxPageSize, PagingConstants.MinPageSize);
        return Math.Clamp(requested ?? PagingConstants.DefaultPageSize, PagingConstants.MinPageSize, cap);
    }

    internal static IndexedPaginationModel ClampPage(IIndexedPagination request, int maxPageSize)
    {
        return new IndexedPaginationModel
        {
            PageIndex = request.PageIndex,
            PageSize = Clamp(request.RequestedPageSize, maxPageSize),
        };
    }
}
