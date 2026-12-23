namespace PmcWh.Web.Models;

public class RelocateViewModel : SearchFilterFields
{
    public List<MaterialListItem> Items { get; set; } = new();
    public List<StorageLocationDto> Locations { get; set; } = new();
    public PaginationViewModel Pagination { get; set; } = new();
}
