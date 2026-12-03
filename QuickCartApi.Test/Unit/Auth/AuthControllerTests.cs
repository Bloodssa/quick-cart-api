using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using NSubstitute;
using QuickCartApi.Common;
using QuickCartApi.Controllers;
using QuickCartApi.DTOs.Auth;
using QuickCartApi.DTOs.Users;
using QuickCartApi.Extensions;
using QuickCartApi.Services.Interfaces;

namespace QuickCartApi.Test.Unit.Auth;

public class AuthControllerTests
{
    private readonly IAuthService _service = Substitute.For<IAuthService>();

    private AuthController CreateController(ClaimsPrincipal? user = null)
    {
        var http = new DefaultHttpContext();
        if (user is not null) http.User = user;

        return new AuthController(_service)
        {
            ControllerContext = new ControllerContext { HttpContext = http }
        };
    }

    private static ClaimsPrincipal PrincipalWith(params Claim[] claims) =>
        new(new ClaimsIdentity(claims, authenticationType: "Test"));

    private static string Json(object? value) => JsonSerializer.Serialize(value);

    // ---------- register ----------

    [Fact]
    public async Task Register_Success_Returns200WithTheNewUser()
    {
        var created = new UserResponse { Id = 1, Username = "juan" };
        _service.RegisterAsync(Arg.Any<RegisterRequest>()).Returns(Result.Ok(created));

        var result = await CreateController().Register(new RegisterRequest());

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        Assert.Same(created, ok.Value);
    }

    [Fact]
    public async Task Register_Conflict_Returns409WithTheFieldErrors()
    {
        var errors = new Dictionary<string, string[]> { ["username"] = ["Username already exists."] };
        _service.RegisterAsync(Arg.Any<RegisterRequest>())
            .Returns(Result.Fail<UserResponse>(ErrorKind.Conflict, "Registration failed.", errors));

        var result = await CreateController().Register(new RegisterRequest());

        var conflict = Assert.IsType<ConflictObjectResult>(result.Result);
        Assert.Contains("Registration failed.", Json(conflict.Value));
        Assert.Contains("Username already exists.", Json(conflict.Value));
    }

    // ---------- login ----------

    [Fact]
    public async Task Login_WrongCredentials_Returns401WithAMessage()
    {
        _service.LoginAsync(Arg.Any<LoginRequest>(), Arg.Any<HttpResponse>()).Returns((AuthResponse?)null);

        var result = await CreateController().Login(new LoginRequest());

        var unauthorized = Assert.IsType<UnauthorizedObjectResult>(result.Result);
        Assert.Contains("Invalid username or password", Json(unauthorized.Value));
    }

    [Fact]
    public async Task Login_Success_Returns200WithTheAccessToken()
    {
        var auth = new AuthResponse { AccessToken = "abc", AccessTokenExpiresAtUtc = DateTime.UtcNow.AddMinutes(15) };
        _service.LoginAsync(Arg.Any<LoginRequest>(), Arg.Any<HttpResponse>()).Returns(auth);

        var result = await CreateController().Login(new LoginRequest());

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        Assert.Same(auth, ok.Value);
    }

    // ---------- refresh ----------

    [Fact]
    public async Task Refresh_InvalidToken_Returns401()
    {
        _service.RefreshAsync(Arg.Any<HttpRequest>(), Arg.Any<HttpResponse>()).Returns((AuthResponse?)null);

        var result = await CreateController().Refrfesh();   // rename the action to Refresh, then update this call

        Assert.IsType<UnauthorizedObjectResult>(result.Result);
    }

    [Fact]
    public async Task Refresh_ValidToken_Returns200WithANewAccessToken()
    {
        var auth = new AuthResponse { AccessToken = "new" };
        _service.RefreshAsync(Arg.Any<HttpRequest>(), Arg.Any<HttpResponse>()).Returns(auth);

        var result = await CreateController().Refrfesh();

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        Assert.Same(auth, ok.Value);
    }

    // ---------- logout ----------

    [Fact]
    public async Task Logout_Returns204_AndAsksTheServiceToEndTheSession()
    {
        var result = await CreateController().Logout();

        Assert.IsType<NoContentResult>(result);
        await _service.Received(1).LogoutAsync(Arg.Any<HttpRequest>(), Arg.Any<HttpResponse>());
    }

    // ---------- me ----------

    [Fact]
    public async Task Me_WithoutAUserIdClaim_Returns401()
    {
        var result = await CreateController(PrincipalWith()).AuthenticatedOnlyEndPoint();

        Assert.IsType<UnauthorizedResult>(result);
        await _service.DidNotReceive().GetCurrentUserAsync(Arg.Any<int>());
    }

    [Fact]
    public async Task Me_WithANonNumericUserIdClaim_Returns401()
    {
        var result = await CreateController(PrincipalWith(new Claim(ClaimTypes.NameIdentifier, "abc")))
            .AuthenticatedOnlyEndPoint();

        Assert.IsType<UnauthorizedResult>(result);
    }

    [Fact]
    public async Task Me_WhenTheUserNoLongerExists_Returns404()
    {
        _service.GetCurrentUserAsync(7).Returns((UserResponse?)null);

        var result = await CreateController(PrincipalWith(new Claim(ClaimTypes.NameIdentifier, "7")))
            .AuthenticatedOnlyEndPoint();

        Assert.IsType<NotFoundObjectResult>(result);
    }

    [Fact]
    public async Task Me_Existing_Returns200WithTheUser()
    {
        var user = new UserResponse { Id = 7, Username = "juan" };
        _service.GetCurrentUserAsync(7).Returns(user);

        var result = await CreateController(PrincipalWith(new Claim(ClaimTypes.NameIdentifier, "7")))
            .AuthenticatedOnlyEndPoint();

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Same(user, ok.Value);
    }

    // ---------- protection that must not be removed by accident ----------

    [Fact]
    public void Me_RequiresASignedInUser()
    {
        var method = typeof(AuthController).GetMethod(nameof(AuthController.AuthenticatedOnlyEndPoint))!;

        Assert.NotNull(method.GetCustomAttribute<AuthorizeAttribute>());
    }

    public static TheoryData<string, string> RateLimitedActions => new()
    {
        { nameof(AuthController.Register), RateLimitingExtension.AuthPolicy },
        { nameof(AuthController.Login), RateLimitingExtension.AuthPolicy },
        { nameof(AuthController.Refrfesh), RateLimitingExtension.RefreshPolicy },
    };

    [Theory]
    [MemberData(nameof(RateLimitedActions))]
    public void CredentialEndpoints_AreRateLimited(string action, string policy)
    {
        var attribute = typeof(AuthController).GetMethod(action)!.GetCustomAttribute<EnableRateLimitingAttribute>();

        Assert.Equal(policy, attribute?.PolicyName);
    }
}