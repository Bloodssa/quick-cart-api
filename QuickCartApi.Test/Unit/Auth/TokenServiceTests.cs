using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using QuickCartApi.Services;
using Xunit;

namespace QuickCartApi.Test.Unit.Auth;

public class TokenServiceTests
{
    private readonly TokenService _sut = new(AuthTestData.JwtOptionsFor());

    private static TokenValidationParameters Parameters(string key = AuthTestData.SecretKey) => new()
    {
        ValidateIssuer = true,
        ValidIssuer = "QuickCartApi",
        ValidateAudience = true,
        ValidAudience = "QuickCartClient",
        ValidateLifetime = true,
        ClockSkew = TimeSpan.Zero,
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key))
    };

    // ---------- access token ----------

    [Fact]
    public void CreateAccessToken_CanBeValidated_AndCarriesTheUsersIdNameAndRole()
    {
        var user = AuthTestData.NewUser(id: 42, username: "maria", role: "Admin");

        var token = _sut.CreateAccessToken(user);
        var principal = new JwtSecurityTokenHandler().ValidateToken(token, Parameters(), out _);

        Assert.Equal("42", principal.FindFirst(ClaimTypes.NameIdentifier)?.Value);
        Assert.Equal("maria", principal.FindFirst(ClaimTypes.Name)?.Value);
        Assert.Equal("Admin", principal.FindFirst(ClaimTypes.Role)?.Value);
    }

    [Fact]
    public void CreateAccessToken_UsesTheConfiguredIssuerAndAudience()
    {
        var token = new JwtSecurityTokenHandler().ReadJwtToken(_sut.CreateAccessToken(AuthTestData.NewUser()));

        Assert.Equal("QuickCartApi", token.Issuer);
        Assert.Contains("QuickCartClient", token.Audiences);
    }

    [Fact]
    public void CreateAccessToken_IsSignedWithHmacSha512()
    {
        var token = new JwtSecurityTokenHandler().ReadJwtToken(_sut.CreateAccessToken(AuthTestData.NewUser()));

        Assert.Equal(SecurityAlgorithms.HmacSha512, token.Header.Alg);
    }

    [Fact]
    public void CreateAccessToken_ExpiresAfterTheConfiguredNumberOfMinutes()
    {
        var token = new JwtSecurityTokenHandler().ReadJwtToken(_sut.CreateAccessToken(AuthTestData.NewUser()));

        Assert.InRange(token.ValidTo, DateTime.UtcNow.AddMinutes(14), DateTime.UtcNow.AddMinutes(16));
    }

    [Fact]
    public void CreateAccessToken_IsRejected_WhenCheckedWithAnotherKey()
    {
        var token = _sut.CreateAccessToken(AuthTestData.NewUser());
        var otherKey = "a-completely-different-secret-key-0123456789-abcdefghijklmnopqrstuvwxyz";

        Assert.ThrowsAny<SecurityTokenException>(() =>
            new JwtSecurityTokenHandler().ValidateToken(token, Parameters(otherKey), out _));
    }

    [Fact]
    public void CreateAccessToken_WithAnEmptySecret_Throws()
    {
        // the same failure you saw on Azure before Jwt__SecretKey was set
        var options = AuthTestData.Jwt();
        options.SecretKey = string.Empty;
        var sut = new TokenService(AuthTestData.JwtOptionsFor(options));

        Assert.Throws<ArgumentException>(() => sut.CreateAccessToken(AuthTestData.NewUser()));
    }

    // ---------- refresh token ----------

    [Fact]
    public void CreateRefreshToken_Is64RandomBytes_EncodedAsBase64()
    {
        var token = _sut.CreateRefreshToken();

        Assert.Equal(64, Convert.FromBase64String(token).Length);
    }

    [Fact]
    public void CreateRefreshToken_NeverRepeats()
    {
        var tokens = Enumerable.Range(0, 50).Select(_ => _sut.CreateRefreshToken()).ToHashSet();

        Assert.Equal(50, tokens.Count);
    }

    // ---------- hashing ----------

    [Fact]
    public void HashToken_MatchesTheKnownSha256OfAbc()
    {
        // SHA-256("abc") in base64
        Assert.Equal("ungWv48Bz+pBQUDeXa4iI7ADYaOWF3qctBD/YfIAFa0=", _sut.HashToken("abc"));
    }

    [Fact]
    public void HashToken_SameInput_GivesTheSameHash()
    {
        Assert.Equal(_sut.HashToken("token-1"), _sut.HashToken("token-1"));
    }

    [Fact]
    public void HashToken_DifferentInput_GivesADifferentHash()
    {
        Assert.NotEqual(_sut.HashToken("token-1"), _sut.HashToken("token-2"));
    }

    [Fact]
    public void HashToken_DoesNotReturnTheTokenItself()
    {
        var raw = _sut.CreateRefreshToken();

        Assert.NotEqual(raw, _sut.HashToken(raw));
    }
}