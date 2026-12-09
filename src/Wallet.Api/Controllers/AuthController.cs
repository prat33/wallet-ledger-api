using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Wallet.Api.Auth;
using Wallet.Api.Contracts;
using Wallet.Api.RateLimiting;
using Wallet.Application.Auth;

namespace Wallet.Api.Controllers;

[ApiController]
[Route("api/auth")]
[Produces("application/json")]
public sealed class AuthController(AuthService auth, TokenIssuer tokens, ICurrentUser currentUser) : ControllerBase
{
    /// <summary>Creates a user and signs them in.</summary>
    [HttpPost("register")]
    [AllowAnonymous]
    [AuthAttempt]
    [ProducesResponseType<TokenResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<TokenResponse>> Register(RegisterRequest request, CancellationToken cancellationToken)
    {
        var user = await auth.RegisterAsync(request.Email, request.DisplayName, request.Password, cancellationToken);
        return CreatedAtAction(nameof(Me), tokens.Issue(user));
    }

    /// <summary>Exchanges email and password for an access token.</summary>
    [HttpPost("login")]
    [AllowAnonymous]
    [AuthAttempt]
    [ProducesResponseType<TokenResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    public async Task<TokenResponse> Login(LoginRequest request, CancellationToken cancellationToken) =>
        tokens.Issue(await auth.SignInAsync(request.Email, request.Password, cancellationToken));

    /// <summary>The signed-in user.</summary>
    [HttpGet("me")]
    [ProducesResponseType<UserDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public Task<UserDto> Me(CancellationToken cancellationToken) =>
        auth.GetAsync(currentUser.RequireUserId(), cancellationToken);
}
