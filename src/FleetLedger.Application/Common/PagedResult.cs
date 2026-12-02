using System;
using System.Collections.Generic;
using System.Linq;

namespace FleetLedger.Application.Common;

public class PagedResult<T>
{
    public IReadOnlyList<T> Items { get; set; } = [];
    public int TotalCount { get; set; }
    public int PageNumber { get; set; }
    public int Page { get => PageNumber; init => PageNumber = value; }
    public int PageSize { get; set; }
    public int TotalPages => PageSize > 0 ? (int)Math.Ceiling((double)TotalCount / PageSize) : 0;
    public bool HasPreviousPage => PageNumber > 1;
    public bool HasNextPage => PageNumber < TotalPages;
    public bool HasPrevious => HasPreviousPage;
    public bool HasNext => HasNextPage;

    public static PagedResult<T> Create(IEnumerable<T> source, int page, int pageSize)
    {
        var list = source.ToList();
        var total = list.Count;
        var items = list.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        return new PagedResult<T> { Items = items, PageNumber = page, PageSize = pageSize, TotalCount = total };
    }
}
