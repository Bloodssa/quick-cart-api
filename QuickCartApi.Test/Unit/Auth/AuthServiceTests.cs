using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Hosting;
using NSubstitute;
using QuickCartApi.Common;
using QuickCartApi.DTOs.Auth;
using QuickCartApi.Entities;
using QuickCartApi.Enums;
using QuickCartApi.Repositories.Interfaces;
using QuickCartApi.Services;
using QuickCartApi.Services.Interfaces;
using Xunit;

namespace QuickCartApi.Test.Unit.Auth;

public class AuthServiceTests
{
    private readonly IUserRepository _users = Substitute.For<IUserRepository>();
    private readonly ITokenService _tokens = Substitute.For<ITokenService>();
    private readonly IRefreshTokenRepository _refreshTokens = Substitute.For<IRefreshTokenRepository>();
    private readonly IHostEnvironment _environment = Substitute.For<IHostEnvironment>();
    private readonly DefaultHttpContext _http = new();
    private readonly AuthService _sut;

    public AuthServiceTests()
    {
        // fake token service: predictable values, and HashToken("x") = "hash:x"
        _tokens.CreateAccessToken(Arg.Any<User>()).Returns("access-token");
        _tokens.CreateRefreshToken().Returns("new-raw-refresh");
        _tokens.HashToken(Arg.Any<string>()).Returns(call => "hash:" + call.Arg<string>());

        _sut = CreateSut("Production");
    }

    private AuthService CreateSut(string environmentName)
    {
        _environment.EnvironmentName.Returns(environmentName);
        return new AuthService(_users, _tokens, _refreshTokens, AuthTestData.JwtOptionsFor(), _environment);
    }

    // ---------- helpers ----------

    private string SetCookie => _http.Response.Headers.SetCookie.ToString();

    private void SendRefreshCookie(string value) => _http.Request.Headers.Cookie = $"refresh_token={value}";

    private void AssertRefreshCookieDeleted()
    {
        Assert.Contains("refresh_token=;", SetCookie);
        Assert.Contains("1970", SetCookie);   // expires in the past
    }

    private static RegisterRequest ValidRegister() => new()
    {
        Username = "  juan  ",
        Email = "  juan@test.com  ",
        FullName = "Juan Dela Cruz",
        Phone = "09123456789",
        Password = "Passw0rd!"
    };

    // ======================= RegisterAsync =======================

    [Fact]
    public async Task Register_ValidRequest_CreatesACustomerWithTrimmedValues()
    {
        _users.FindUserNameExistAsync("juan").Returns(false);
        _users.FindEmailExistAsync("juan@test.com").Returns(false);

        User? saved = null;
        _users.AddUserAsync(Arg.Any<User>()).Returns(call =>
        {
            saved = call.Arg<User>();
            saved.Id = 9;
            return saved;
        });

        var result = await _sut.RegisterAsync(ValidRegister());

        Assert.True(result.Success);
        Assert.Equal(9, result.Value!.Id);
        Assert.Equal("juan", saved!.Username);              // spaces trimmed
        Assert.Equal("juan@test.com", saved.Email);
        Assert.Equal(UserRole.Customer.ToString(), saved.Role);   // nobody can register as an admin
        Assert.True(saved.CreatedAt > DateTime.UtcNow.AddMinutes(-1));
    }

    [Fact]
    public async Task Register_StoresAHashedPassword_NeverThePlainText()
    {
        User? saved = null;
        _users.AddUserAsync(Arg.Any<User>()).Returns(call => saved = call.Arg<User>());

        await _sut.RegisterAsync(ValidRegister());

        Assert.NotEqual("Passw0rd!", saved!.PasswordHash);
        Assert.Equal(
            PasswordVerificationResult.Success,
            new PasswordHasher<User>().VerifyHashedPassword(saved, saved.PasswordHash, "Passw0rd!"));
    }

    [Fact]
    public async Task Register_ResponseDoesNotContainTheUsersPasswordOrHash()
    {
        _users.AddUserAsync(Arg.Any<User>()).Returns(call => call.Arg<User>());

        var result = await _sut.RegisterAsync(ValidRegister());

        var json = System.Text.Json.JsonSerializer.Serialize(result.Value);
        Assert.DoesNotContain("Passw0rd!", json);
        Assert.DoesNotContain("PasswordHash", json, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Register_TakenUsernameOrEmail_ReturnsAConflictWithFieldErrors(bool usernameTaken, bool emailTaken)
    {
        _users.FindUserNameExistAsync("juan").Returns(usernameTaken);
        _users.FindEmailExistAsync("juan@test.com").Returns(emailTaken);

        var result = await _sut.RegisterAsync(ValidRegister());

        Assert.False(result.Success);
        Assert.Equal(ErrorKind.Conflict, result.Kind);
        Assert.Equal(usernameTaken, result.Errors!.ContainsKey("username"));
        Assert.Equal(emailTaken, result.Errors.ContainsKey("email"));
        await _users.DidNotReceive().AddUserAsync(Arg.Any<User>());
    }

    [Fact]
    public async Task Register_ReportsTheExactMessageForEachTakenField()
    {
        _users.FindUserNameExistAsync("juan").Returns(true);
        _users.FindEmailExistAsync("juan@test.com").Returns(true);

        var result = await _sut.RegisterAsync(ValidRegister());

        Assert.Equal(new[] { "Username already exists." }, result.Errors!["username"]);
        Assert.Equal(new[] { "Email already exists." }, result.Errors["email"]);
    }

    // ======================= LoginAsync =======================

    [Fact]
    public async Task Login_UnknownUser_ReturnsNullAndIssuesNothing()
    {
        _users.FindUserAsync("ghost").Returns((User?)null);

        var result = await _sut.LoginAsync(new LoginRequest { Username = "ghost", Password = "whatever" }, _http.Response);

        Assert.Null(result);
        await _refreshTokens.DidNotReceive().AddAsync(Arg.Any<RefreshToken>());
        Assert.Empty(SetCookie);
    }

    [Fact]
    public async Task Login_WrongPassword_ReturnsNullAndIssuesNothing()
    {
        _users.FindUserAsync("juan").Returns(AuthTestData.NewUser(password: "Passw0rd!"));

        var result = await _sut.LoginAsync(new LoginRequest { Username = "juan", Password = "wrong-password" }, _http.Response);

        Assert.Null(result);
        await _refreshTokens.DidNotReceive().AddAsync(Arg.Any<RefreshToken>());
        Assert.Empty(SetCookie);
    }

    [Fact]
    public async Task Login_CorrectPassword_ReturnsAnAccessTokenThatExpiresInFifteenMinutes()
    {
        _users.FindUserAsync("juan").Returns(AuthTestData.NewUser(password: "Passw0rd!"));

        var result = await _sut.LoginAsync(new LoginRequest { Username = "juan", Password = "Passw0rd!" }, _http.Response);

        Assert.NotNull(result);
        Assert.Equal("access-token", result!.AccessToken);
        Assert.InRange(result.AccessTokenExpiresAtUtc, DateTime.UtcNow.AddMinutes(14), DateTime.UtcNow.AddMinutes(16));
    }

    [Fact]
    public async Task Login_StoresOnlyTheHashOfTheRefreshToken_ForSevenDays()
    {
        var user = AuthTestData.NewUser(id: 5, password: "Passw0rd!");
        _users.FindUserAsync("juan").Returns(user);

        RefreshToken? stored = null;
        await _refreshTokens.AddAsync(Arg.Do<RefreshToken>(t => stored = t));

        await _sut.LoginAsync(new LoginRequest { Username = "juan", Password = "Passw0rd!" }, _http.Response);

        Assert.NotNull(stored);
        Assert.Equal(5, stored!.UserId);
        Assert.Equal("hash:new-raw-refresh", stored.TokenHash);       // the hash is saved...
        Assert.NotEqual("new-raw-refresh", stored.TokenHash);         // ...never the raw token
        Assert.InRange(stored.ExpiresAtUtc, DateTime.UtcNow.AddDays(6), DateTime.UtcNow.AddDays(8));
    }

    [Fact]
    public async Task Login_SendsTheRawRefreshTokenInASecureHttpOnlyCookie()
    {
        _users.FindUserAsync("juan").Returns(AuthTestData.NewUser(password: "Passw0rd!"));

        await _sut.LoginAsync(new LoginRequest { Username = "juan", Password = "Passw0rd!" }, _http.Response);

        Assert.Contains("refresh_token=new-raw-refresh", SetCookie);
        Assert.Contains("httponly", SetCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", SetCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=none", SetCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/api/v1/auth", SetCookie, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Production", true)]
    [InlineData("Development", false)]
    public async Task Login_PartitionedCookie_IsOnlyUsedOutsideDevelopment(string environmentName, bool partitioned)
    {
        var sut = CreateSut(environmentName);
        _users.FindUserAsync("juan").Returns(AuthTestData.NewUser(password: "Passw0rd!"));

        await sut.LoginAsync(new LoginRequest { Username = "juan", Password = "Passw0rd!" }, _http.Response);

        Assert.Equal(partitioned, SetCookie.Contains("partitioned", StringComparison.OrdinalIgnoreCase));
    }

    // ======================= RefreshAsync =======================

    [Fact]
    public async Task Refresh_WithoutACookie_ReturnsNullAndTouchesNothing()
    {
        var result = await _sut.RefreshAsync(_http.Request, _http.Response);

        Assert.Null(result);
        await _refreshTokens.DidNotReceive().FindByHashAsync(Arg.Any<string>());
    }

    [Fact]
    public async Task Refresh_WithABlankCookie_ReturnsNull()
    {
        SendRefreshCookie("   ");

        var result = await _sut.RefreshAsync(_http.Request, _http.Response);

        Assert.Null(result);
        await _refreshTokens.DidNotReceive().FindByHashAsync(Arg.Any<string>());
    }

    [Fact]
    public async Task Refresh_UnknownToken_ReturnsNullAndClearsTheCookie()
    {
        SendRefreshCookie("raw-cookie");
        _refreshTokens.FindByHashAsync("hash:raw-cookie").Returns((RefreshToken?)null);

        var result = await _sut.RefreshAsync(_http.Request, _http.Response);

        Assert.Null(result);
        AssertRefreshCookieDeleted();
    }

    [Fact]
    public async Task Refresh_ExpiredToken_ReturnsNullAndClearsTheCookie()
    {
        var token = AuthTestData.NewRefreshToken(AuthTestData.NewUser(), expiresAtUtc: DateTime.UtcNow.AddMinutes(-1));
        SendRefreshCookie("raw-cookie");
        _refreshTokens.FindByHashAsync("hash:raw-cookie").Returns(token);

        var result = await _sut.RefreshAsync(_http.Request, _http.Response);

        Assert.Null(result);
        AssertRefreshCookieDeleted();
        await _refreshTokens.DidNotReceive().AddAsync(Arg.Any<RefreshToken>());
    }

    [Fact]
    public async Task Refresh_ValidToken_RevokesTheOldOneAndIssuesANewPair()
    {
        var user = AuthTestData.NewUser();
        var token = AuthTestData.NewRefreshToken(user);
        SendRefreshCookie("raw-cookie");
        _refreshTokens.FindByHashAsync("hash:raw-cookie").Returns(token);

        var result = await _sut.RefreshAsync(_http.Request, _http.Response);

        Assert.NotNull(result);
        Assert.Equal("access-token", result!.AccessToken);
        await _refreshTokens.Received(1).RevokeAsync(token);                  // rotation: the old token dies
        await _refreshTokens.Received(1).AddAsync(Arg.Any<RefreshToken>());   // and a new one is saved
        Assert.Contains("refresh_token=new-raw-refresh", SetCookie);
    }

    [Fact]
    public async Task Refresh_RevokedTokenUsedAgainAfterTheGracePeriod_RevokesEverySessionOfTheUser()
    {
        // a stolen token being replayed: sign the user out everywhere
        var user = AuthTestData.NewUser(id: 5);
        var token = AuthTestData.NewRefreshToken(user, revokedAtUtc: DateTime.UtcNow.AddMinutes(-5));
        SendRefreshCookie("raw-cookie");
        _refreshTokens.FindByHashAsync("hash:raw-cookie").Returns(token);

        var result = await _sut.RefreshAsync(_http.Request, _http.Response);

        Assert.Null(result);
        await _refreshTokens.Received(1).RevokeAllForUserAsync(5);
        await _refreshTokens.DidNotReceive().AddAsync(Arg.Any<RefreshToken>());
        AssertRefreshCookieDeleted();
    }

    [Fact]
    public async Task Refresh_RevokedTokenUsedInsideTheGracePeriod_IsAcceptedWithoutRevokingAnythingElse()
    {
        // two browser tabs refreshing at the same moment must not log the user out
        var user = AuthTestData.NewUser();
        var token = AuthTestData.NewRefreshToken(user, revokedAtUtc: DateTime.UtcNow.AddSeconds(-5));
        SendRefreshCookie("raw-cookie");
        _refreshTokens.FindByHashAsync("hash:raw-cookie").Returns(token);

        var result = await _sut.RefreshAsync(_http.Request, _http.Response);

        Assert.NotNull(result);
        await _refreshTokens.DidNotReceive().RevokeAllForUserAsync(Arg.Any<int>());
        await _refreshTokens.DidNotReceive().RevokeAsync(Arg.Any<RefreshToken>());   // already revoked
        await _refreshTokens.Received(1).AddAsync(Arg.Any<RefreshToken>());
    }

    [Fact]
    public async Task Refresh_TokenWithoutALoadedUser_LooksTheUserUpById()
    {
        var user = AuthTestData.NewUser(id: 5);
        var token = AuthTestData.NewRefreshToken(user: null);   // User navigation not loaded
        token.UserId = 5;
        SendRefreshCookie("raw-cookie");
        _refreshTokens.FindByHashAsync("hash:raw-cookie").Returns(token);
        _users.FindUserByIdAsync(5).Returns(user);

        var result = await _sut.RefreshAsync(_http.Request, _http.Response);

        Assert.NotNull(result);
        await _users.Received(1).FindUserByIdAsync(5);
    }

    [Fact]
    public async Task Refresh_WhenTheUserNoLongerExists_ReturnsNull()
    {
        var token = AuthTestData.NewRefreshToken(user: null);
        token.UserId = 5;
        SendRefreshCookie("raw-cookie");
        _refreshTokens.FindByHashAsync("hash:raw-cookie").Returns(token);
        _users.FindUserByIdAsync(5).Returns((User?)null);

        var result = await _sut.RefreshAsync(_http.Request, _http.Response);

        Assert.Null(result);
    }

    // ======================= GetCurrentUserAsync =======================

    [Fact]
    public async Task GetCurrentUser_Existing_ReturnsTheProfileFields()
    {
        var user = AuthTestData.NewUser(id: 5, username: "juan");
        _users.FindUserByIdAsync(5).Returns(user);

        var result = await _sut.GetCurrentUserAsync(5);

        Assert.NotNull(result);
        Assert.Equal(5, result!.Id);
        Assert.Equal("juan", result.Username);
        Assert.Equal("Customer", result.Role);
        Assert.Equal("Juan Dela Cruz", result.FullName);
        Assert.Equal("juan@test.com", result.Email);
        Assert.Equal("09123456789", result.Phone);
    }

    [Fact]
    public async Task GetCurrentUser_Missing_ReturnsNull()
    {
        _users.FindUserByIdAsync(99).Returns((User?)null);

        Assert.Null(await _sut.GetCurrentUserAsync(99));
    }

    // ======================= LogoutAsync =======================

    [Fact]
    public async Task Logout_ActiveToken_IsRevokedAndTheCookieCleared()
    {
        var token = AuthTestData.NewRefreshToken(AuthTestData.NewUser());
        SendRefreshCookie("raw-cookie");
        _refreshTokens.FindByHashAsync("hash:raw-cookie").Returns(token);

        await _sut.LogoutAsync(_http.Request, _http.Response);

        await _refreshTokens.Received(1).RevokeAsync(token);
        AssertRefreshCookieDeleted();
    }

    [Fact]
    public async Task Logout_AlreadyRevokedToken_IsNotRevokedTwice()
    {
        var token = AuthTestData.NewRefreshToken(AuthTestData.NewUser(), revokedAtUtc: DateTime.UtcNow.AddMinutes(-1));
        SendRefreshCookie("raw-cookie");
        _refreshTokens.FindByHashAsync("hash:raw-cookie").Returns(token);

        await _sut.LogoutAsync(_http.Request, _http.Response);

        await _refreshTokens.DidNotReceive().RevokeAsync(Arg.Any<RefreshToken>());
        AssertRefreshCookieDeleted();
    }

    [Fact]
    public async Task Logout_UnknownToken_StillClearsTheCookie()
    {
        SendRefreshCookie("raw-cookie");
        _refreshTokens.FindByHashAsync("hash:raw-cookie").Returns((RefreshToken?)null);

        await _sut.LogoutAsync(_http.Request, _http.Response);

        await _refreshTokens.DidNotReceive().RevokeAsync(Arg.Any<RefreshToken>());
        AssertRefreshCookieDeleted();
    }

    [Fact]
    public async Task Logout_WithoutACookie_DoesNotFail_AndClearsTheCookieAnyway()
    {
        await _sut.LogoutAsync(_http.Request, _http.Response);

        await _refreshTokens.DidNotReceive().FindByHashAsync(Arg.Any<string>());
        AssertRefreshCookieDeleted();
    }
}