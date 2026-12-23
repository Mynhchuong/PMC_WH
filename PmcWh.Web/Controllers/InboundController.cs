using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using PmcWh.Web.Helpers;
using PmcWh.Web.Hubs;
using PmcWh.Web.Models;

namespace PmcWh.Web.Controllers;

public class InboundController : Controller
{
    private static readonly JsonSerializerOptions ApiJsonOptions = new(JsonSerializerDefaults.Web);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IHubContext<WarehouseHub> _hub;

    public InboundController(IHttpClientFactory httpClientFactory, IHubContext<WarehouseHub> hub)
    {
        _httpClientFactory = httpClientFactory;
        _hub = hub;
    }

    public async Task<IActionResult> Index(
        string? tab, string? field, string? q, string? field2, string? q2, string? field3, string? q3, int page = 1, int pageSize = 10)
    {
        var activeTab = tab == InboundViewModel.TabReturn ? InboundViewModel.TabReturn : InboundViewModel.TabNew;
        var isReturnTab = activeTab == InboundViewModel.TabReturn;
        var client = _httpClientFactory.CreateClient("PmcApi");
        var searchQuery = SearchFilterHelper.ToQueryString(field, q, field2, q2, field3, q3);

        const int fetchAllPageSize = 20000;
        var stagingTask = client.GetFromJsonAsync<PagedResultDto<MaterialListItem>>(
            $"api/Materials?status=Staging&page=1&pageSize={(isReturnTab ? 1 : fetchAllPageSize)}&{searchQuery}", ApiJsonOptions);
        var returnableTask = client.GetFromJsonAsync<PagedResultDto<MaterialListItem>>(
            $"api/Materials/returnable?page=1&pageSize={(isReturnTab ? fetchAllPageSize : 1)}&{searchQuery}", ApiJsonOptions);
        var locationsTask = client.GetFromJsonAsync<List<StorageLocationDto>>("api/StorageLocations", ApiJsonOptions);

        await Task.WhenAll(stagingTask, returnableTask, locationsTask);
        var stagingResult = await stagingTask;
        var returnableResult = await returnableTask;

        var activeItems = isReturnTab
            ? (returnableResult?.Items ?? new List<MaterialListItem>())
                .Select(m => new InboundQueueItem { Material = m, Kind = "Return", Outstanding = (m.ArrivalQty ?? 0) - (m.Balance ?? 0) })
            : (stagingResult?.Items ?? new List<MaterialListItem>())
                .Select(m => new InboundQueueItem { Material = m, Kind = "New", Outstanding = m.ArrivalQty ?? 0 });

        var allItems = activeItems
            .OrderByDescending(qi => qi.Material.ArrivalDate ?? DateTime.MinValue)
            .ThenByDescending(qi => qi.Material.CreatedAt)
            .ToList();
        if (page < 1) page = 1;
        var totalPages = pageSize > 0 ? (int)Math.Ceiling(allItems.Count / (double)pageSize) : 1;
        var pagedItems = pageSize > 0 ? allItems.Skip((page - 1) * pageSize).Take(pageSize).ToList() : allItems;

        var model = new InboundViewModel
        {
            Tab = activeTab,
            QueueItems = pagedItems,
            NewCount = stagingResult?.TotalCount ?? 0,
            ReturnCount = returnableResult?.TotalCount ?? 0,
            Locations = await locationsTask ?? new List<StorageLocationDto>(),
            Field = field,
            Q = q,
            Field2 = field2,
            Q2 = q2,
            Field3 = field3,
            Q3 = q3,
            Pagination = new PaginationViewModel
            {
                Page = page,
                PageSize = pageSize,
                TotalCount = allItems.Count,
                TotalPages = totalPages,
                Controller = "Inbound",
                Action = "Index",
                RouteValues = new Dictionary<string, string?>
                {
                    ["tab"] = activeTab,
                    ["field"] = field,
                    ["q"] = q,
                    ["field2"] = field2,
                    ["q2"] = q2,
                    ["field3"] = field3,
                    ["q3"] = q3,
                },
            },
        };

        if (TempData["FlashSuccess"] is string success) ViewData["FlashSuccess"] = success;
        if (TempData["FlashError"] is string error) ViewData["FlashError"] = error;

        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Scan(int materialId, int? locationId, string barcode, decimal? qty, string? returnUrl)
    {
        var userId = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);
        var client = _httpClientFactory.CreateClient("PmcApi");

        HttpResponseMessage response;
        string successMessage;
        string failMessage;

        if (qty.HasValue)
        {
            response = await client.PostAsJsonAsync($"api/Materials/{materialId}/return", new { locationId, qty = qty.Value, userId });
            successMessage = FlashHelper.Msg("returnedSuccess", qty.Value.ToString(), barcode);
            failMessage = FlashHelper.Msg("returnedFailFallback", barcode);
        }
        else
        {
            response = await client.PostAsJsonAsync($"api/Materials/{materialId}/inbound", new { locationId, userId });
            successMessage = FlashHelper.Msg("shelvedSuccess", barcode);
            failMessage = FlashHelper.Msg("shelvedFailFallback", barcode);
        }

        if (response.IsSuccessStatusCode)
        {
            TempData["FlashSuccess"] = successMessage;
            await _hub.Clients.All.SendAsync("warehouseChanged");
        }
        else
        {
            var problem = await response.Content.ReadFromJsonAsync<ApiMessage>(ApiJsonOptions);
            TempData["FlashError"] = problem?.Message ?? failMessage;
        }

        return RedirectToLocal(returnUrl);
    }

    
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> BulkScan(int[] materialIds, int locationId, string? returnUrl)
    {
        if (materialIds == null || materialIds.Length == 0)
        {
            return RedirectToLocal(returnUrl);
        }

        var userId = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);
        var client = _httpClientFactory.CreateClient("PmcApi");

        var successCount = 0;
        foreach (var materialId in materialIds)
        {
            var detailResponse = await client.GetAsync($"api/Materials/{materialId}");
            if (!detailResponse.IsSuccessStatusCode) continue;

            var detail = await detailResponse.Content.ReadFromJsonAsync<MaterialDetail>(ApiJsonOptions);
            // PMC yêu cầu (19/9): Lên kệ hàng loạt CHỈ áp dụng cho liệu Mới nhập (Staging) — giao diện
            // không còn cho chọn dòng Nhận lại nữa, nhưng vẫn chặn lại ở đây phòng request bị chỉnh tay.
            if (detail?.Status != "Staging") continue;

            var response = await client.PostAsJsonAsync($"api/Materials/{materialId}/inbound", new { locationId, userId });
            if (response.IsSuccessStatusCode) successCount++;
        }

        var failCount = materialIds.Length - successCount;
        if (successCount > 0)
        {
            TempData["FlashSuccess"] = failCount > 0
                ? FlashHelper.Msg("bulkShelvedPartial", successCount.ToString(), materialIds.Length.ToString())
                : FlashHelper.Msg("bulkShelvedSuccess", successCount.ToString());
            await _hub.Clients.All.SendAsync("warehouseChanged");
        }
        else
        {
            TempData["FlashError"] = FlashHelper.Msg("bulkShelvedFail");
        }

        return RedirectToLocal(returnUrl);
    }

    /// <summary>Redirect an toàn tới URL do client gửi lên (returnUrl) — chỉ chấp nhận local path,
    /// tránh open-redirect nếu returnUrl bị chỉnh thành 1 domain khác. Cùng pattern với
    /// MaterialsController.RedirectToLocal.</summary>
    private IActionResult RedirectToLocal(string? returnUrl)
    {
        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
        {
            return Redirect(returnUrl);
        }

        return RedirectToAction(nameof(Index));
    }

    private class PagedResultDto<T>
    {
        public List<T> Items { get; set; } = new();
        public int Page { get; set; }
        public int PageSize { get; set; }
        public int TotalCount { get; set; }
        public int TotalPages { get; set; }
    }

    private class ApiMessage
    {
        public string? Message { get; set; }
    }
}
