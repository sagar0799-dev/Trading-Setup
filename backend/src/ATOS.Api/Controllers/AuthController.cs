using System.Security.Claims;
using ATOS.Application.Configuration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace ATOS.Api.Controllers;

[ApiController]
[Route("api/auth")]
public class AuthController : ControllerBase
{
    private readonly MicrosoftAuthOptions _auth;

    public AuthController(IOptions<MicrosoftAuthOptions> auth)
    {
        _auth = auth.Value;
    }

    [HttpGet("config")]
    [AllowAnonymous]
    public IActionResult GetConfig()
    {
        var configured = _auth.Enabled
            && !string.IsNullOrWhiteSpace(_auth.TenantId)
            && !string.IsNullOrWhiteSpace(_auth.ClientId);

        var authority = !string.IsNullOrWhiteSpace(_auth.TenantId)
            ? $"{_auth.Instance.TrimEnd('/')}/{_auth.TenantId.Trim()}"
            : string.Empty;

        var apiScope = !string.IsNullOrWhiteSpace(_auth.ClientId) && !string.IsNullOrWhiteSpace(_auth.Scope)
            ? $"api://{_auth.ClientId.Trim()}/{_auth.Scope.Trim()}"
            : string.Empty;

        return Ok(new
        {
            enabled = configured,
            tenantId = _auth.TenantId,
            clientId = _auth.ClientId,
            authority,
            scope = apiScope
        });
    }

    [HttpGet("me")]
    public IActionResult GetCurrentOperator()
    {
        if (!_auth.Enabled)
        {
            return Ok(new
            {
                authenticated = true,
                authEnabled = false,
                name = "Local Operator",
                email = string.Empty,
                objectId = string.Empty
            });
        }

        if (User.Identity?.IsAuthenticated != true)
        {
            return Unauthorized();
        }

        var email = User.FindFirstValue("preferred_username")
            ?? User.FindFirstValue(ClaimTypes.Email)
            ?? User.FindFirstValue("email")
            ?? User.FindFirstValue(ClaimTypes.Upn)
            ?? string.Empty;

        var name = User.FindFirstValue("name")
            ?? User.FindFirstValue(ClaimTypes.Name)
            ?? email;

        var objectId = User.FindFirstValue("oid")
            ?? User.FindFirstValue("http://schemas.microsoft.com/identity/claims/objectidentifier")
            ?? User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? string.Empty;

        return Ok(new
        {
            authenticated = true,
            authEnabled = true,
            name,
            email,
            objectId
        });
    }
}
