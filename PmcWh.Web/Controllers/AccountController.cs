using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PmcWh.Web.Models;

namespace PmcWh.Web.Controllers;

[AllowAnonymous]
public class AccountController : Controller
{
    private static readonly JsonSerializerOptions ApiJsonOptions = new(JsonSerializerDefaults.Web);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IAntiforgery _antiforgery;
    private readonly ILogger<AccountController> _logger;

    public AccountController(IHttpClientFactory httpClientFactory, IAntiforgery antiforgery, ILogger<AccountController> logger)
    {
        _httpClientFactory = httpClientFactory;
        _antiforgery = antiforgery;
        _logger = logger;
    }

    public IActionResult Login(string? returnUrl = null)
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            return LocalRedirect(returnUrl ?? Url.Action("Index", "Materials")!);
        }

        ViewData["ReturnUrl"] = returnUrl;
        return View(new LoginViewModel());
    }

    [HttpPost]
    public async Task<IActionResult> Login(LoginViewModel model, string? returnUrl = null)
    {
        ViewData["ReturnUrl"] = returnUrl;

        try
        {
            await _antiforgery.ValidateRequestAsync(HttpContext);
        }
        catch (AntiforgeryValidationException ex)
        {
            _logger.LogWarning(ex, "Login antiforgery validation failed");
            ModelState.Clear();
            ModelState.AddModelError(string.Empty, "Phiên đăng nhập đã hết hạn, vui lòng nhập lại và bấm Đăng nhập.");
            return View(new LoginViewModel { Username = model.Username });
        }

        if (!ModelState.IsValid)
        {
            return View(model);
        }

        var client = _httpClientFactory.CreateClient("PmcApi");
        LoginApiResult? result;
        try
        {
            var response = await client.PostAsJsonAsync("api/Users/authenticate", new { model.Username, model.Password });
            response.EnsureSuccessStatusCode();
            result = await response.Content.ReadFromJsonAsync<LoginApiResult>(ApiJsonOptions);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            _logger.LogError(ex, "Login: không gọi được PmcApi authenticate");
            ModelState.AddModelError(string.Empty, "Không kết nối được máy chủ, vui lòng thử lại sau ít phút.");
            return View(model);
        }

        if (result is not { Success: true })
        {
            ModelState.AddModelError(string.Empty, result?.Message ?? "Tên đăng nhập hoặc mật khẩu không đúng.");
            return View(model);
        }

        // Yêu cầu PMC: role Member chỉ dùng app di động (PDA), không được đăng nhập vào web.
        if (string.Equals(result.Role, "Member", StringComparison.OrdinalIgnoreCase))
        {
            ModelState.AddModelError(string.Empty, "Tài khoản này chỉ dùng được trên ứng dụng di động, không thể đăng nhập trên web.");
            return View(model);
        }

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, result.UserId.ToString()),
            new(ClaimTypes.Name, result.Username),
            new(ClaimTypes.GivenName, result.FullName ?? result.Username),
            new(ClaimTypes.Role, result.Role),
        };
        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        var principal = new ClaimsPrincipal(identity);

        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal, new AuthenticationProperties
        {
            IsPersistent = model.RememberMe,
        });

        return LocalRedirect(returnUrl ?? Url.Action("Index", "Materials")!);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return RedirectToAction(nameof(Login));
    }

    public IActionResult AccessDenied()
    {
        return View();
    }

    private class LoginApiResult
    {
        public bool Success { get; set; }
        public string? Message { get; set; }
        public int UserId { get; set; }
        public string Username { get; set; } = string.Empty;
        public string? FullName { get; set; }
        public string Role { get; set; } = string.Empty;
    }
}
