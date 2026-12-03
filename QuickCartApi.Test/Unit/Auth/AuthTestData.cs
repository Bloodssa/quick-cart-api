using Microsoft.Extensions.Options;
using QuickCartApi.Entities;
using QuickCartApi.Options;
using MsOptions = Microsoft.Extensions.Options.Options;
using Microsoft.AspNetCore.Identity;

namespace QuickCartApi.Test.Unit.Auth
{
    internal static class AuthTestData
    {
        // mock secret keyy
        public const string SecretKey = "unit-test-secret-key-that-is-long-enough-0123456789-abcdefghijklmnopqrstuvwxyz";

        public static JwtOptions Jwt() => new()
        {
            Issuer = "QuickCartApi",
            Audience = "QuickCartClient",
            SecretKey = SecretKey,
            AccessTokenMinutes = 15,
            RefreshTokenDays = 7,
        };

        public static IOptions<JwtOptions> JwtOptionsFor(JwtOptions? options = null) => MsOptions.Create(options ?? Jwt());

        public static User NewUser(int id = 5, string username = "juan", string password = "Passw0rd!", string role = "Customer")
        {
            var user = new User
            {
                Id = id,
                Username = username,
                Role = role,
                FullName = "Juan Dela Cruz",
                Email = "juan@test.com",
                Phone = "09123456789",
                CreatedAt = DateTime.UtcNow
            };
            user.PasswordHash = new PasswordHasher<User>().HashPassword(user, password);
            return user;
        }

        public static RefreshToken NewRefreshToken(User? user = null, DateTime? expiresAtUtc = null, DateTime? revokedAtUtc = null) => new()
        {
            UserId = user?.Id ?? 5,
            User = user!,
            TokenHash = "stored-hash",
            CreatedAtUtc = DateTime.UtcNow.AddMinutes(-5),
            ExpiresAtUtc = expiresAtUtc ?? DateTime.UtcNow.AddDays(1),
            RevokedAtUtc = revokedAtUtc
        };
    }
}
