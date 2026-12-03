using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using NSubstitute;
using QuickCartApi.Common;
using QuickCartApi.DTOs.Users;
using QuickCartApi.Entities;
using QuickCartApi.Repositories.Interfaces;
using QuickCartApi.Services;
using QuickCartApi.Test.Unit.Auth;
using Xunit;

namespace QuickCartApi.Test.Unit.Users;

public class UserServiceTests
{
    private const string OldPassword = "Passw0rd!";
    private const string NewPassword = "N3wPassw0rd!";

    private readonly IUserRepository _users = Substitute.For<IUserRepository>();
    private readonly PasswordHasher<User> _hasher = new();
    private readonly UserService _sut;

    public UserServiceTests()
    {
        _sut = new UserService(_users, _hasher);
    }

    private User ExistingUser(string username = "juan")
    {
        var user = AuthTestData.NewUser(id: 5, username: username, password: OldPassword);
        _users.FindUserByIdAsync(5).Returns(user);
        return user;
    }

    private static ChangePasswordRequest PasswordRequest(
        string current = OldPassword, string next = NewPassword, string? confirm = null) => new()
        {
            CurrentPassword = current,
            NewPassword = next,
            ConfirmPassword = confirm ?? next
        };

    private static UpdateProfileRequest ProfileRequest(
        string username = "juan", string email = "juan@test.com", string fullName = "Juan Dela Cruz") => new()
        {
            Username = username,
            Email = email,
            FullName = fullName
        };

    private static void AssertFailed<T>(ServiceResult<T> result, ErrorKind kind, string message)
    {
        Assert.False(result.Success);
        Assert.Equal(kind, result.Kind);
        Assert.Contains(message, JsonSerializer.Serialize(result));
    }

    private bool PasswordIs(User user, string password) =>
        _hasher.VerifyHashedPassword(user, user.PasswordHash, password) != PasswordVerificationResult.Failed;

    // ======================= ChangePasswordAsync =======================

    [Fact]
    public async Task ChangePassword_ConfirmationDoesNotMatch_Fails()
    {
        var result = await _sut.ChangePasswordAsync(5, PasswordRequest(confirm: "different"));

        AssertFailed(result, ErrorKind.Validation, "The new passwords do not match.");
        await _users.DidNotReceive().UpdateUserAsync(Arg.Any<User>());
    }

    [Fact]
    public async Task ChangePassword_UnknownUser_ReturnsNotFound()
    {
        _users.FindUserByIdAsync(99).Returns((User?)null);

        var result = await _sut.ChangePasswordAsync(99, PasswordRequest());

        AssertFailed(result, ErrorKind.NotFound, "User not found.");
    }

    [Theory]
    [InlineData("qc.test")]
    [InlineData("adminqq")]
    [InlineData("QC.TEST")]
    public async Task ChangePassword_DemoAccount_IsBlocked(string username)
    {
        var user = ExistingUser(username);

        var result = await _sut.ChangePasswordAsync(5, PasswordRequest());

        AssertFailed(result, ErrorKind.Validation, "Password changes are disabled for demo accounts.");
        Assert.True(PasswordIs(user, OldPassword));
        await _users.DidNotReceive().UpdateUserAsync(Arg.Any<User>());
    }

    [Fact]
    public async Task ChangePassword_WrongCurrentPassword_Fails()
    {
        ExistingUser();

        var result = await _sut.ChangePasswordAsync(5, PasswordRequest(current: "wrong"));

        AssertFailed(result, ErrorKind.Validation, "Current password is incorrect.");
        await _users.DidNotReceive().UpdateUserAsync(Arg.Any<User>());
    }

    [Fact]
    public async Task ChangePassword_SameAsCurrent_Fails()
    {
        ExistingUser();

        var result = await _sut.ChangePasswordAsync(5, PasswordRequest(next: OldPassword));

        AssertFailed(result, ErrorKind.Validation, "The new password must be different from the current one.");
        await _users.DidNotReceive().UpdateUserAsync(Arg.Any<User>());
    }

    [Fact]
    public async Task ChangePassword_Valid_SavesTheNewHash()
    {
        var user = ExistingUser();

        var result = await _sut.ChangePasswordAsync(5, PasswordRequest());

        Assert.True(result.Success);
        Assert.True(PasswordIs(user, NewPassword));
        Assert.False(PasswordIs(user, OldPassword));
        await _users.Received(1).UpdateUserAsync(user);
    }

    // ======================= UpdateProfileAsync =======================

    [Fact]
    public async Task UpdateProfile_UnknownUser_ReturnsNotFound()
    {
        _users.FindUserByIdAsync(99).Returns((User?)null);

        var result = await _sut.UpdateProfileAsync(99, ProfileRequest());

        AssertFailed(result, ErrorKind.NotFound, "User not found.");
    }

    [Theory]
    [InlineData("hacker", "juan@test.com")]
    [InlineData("qc.test", "hacker@test.com")]
    public async Task UpdateProfile_DemoAccountChangingUsernameOrEmail_IsBlocked(string username, string email)
    {
        var user = ExistingUser("qc.test");

        var result = await _sut.UpdateProfileAsync(5, ProfileRequest(username, email));

        AssertFailed(result, ErrorKind.Validation, "The username and email of demo accounts cannot be changed.");
        Assert.Equal("qc.test", user.Username);
        Assert.Equal("juan@test.com", user.Email);
        await _users.DidNotReceive().UpdateUserAsync(Arg.Any<User>());
    }

    [Fact]
    public async Task UpdateProfile_DemoAccountChangingOnlyFullName_IsAllowed()
    {
        var user = ExistingUser("qc.test");

        var result = await _sut.UpdateProfileAsync(5, ProfileRequest("qc.test", fullName: "New Name"));

        Assert.True(result.Success);
        Assert.Equal("New Name", user.FullName);
        await _users.Received(1).UpdateUserAsync(user);
    }

    [Fact]
    public async Task UpdateProfile_TakenUsername_Fails()
    {
        ExistingUser();
        _users.UsernameTakenByOtherAsync("maria", 5).Returns(true);

        var result = await _sut.UpdateProfileAsync(5, ProfileRequest(username: "maria"));

        AssertFailed(result, ErrorKind.Validation, "That username is already taken.");
        await _users.DidNotReceive().UpdateUserAsync(Arg.Any<User>());
    }

    [Fact]
    public async Task UpdateProfile_TakenEmail_Fails()
    {
        ExistingUser();
        _users.EmailTakenByOtherAsync("maria@test.com", 5).Returns(true);

        var result = await _sut.UpdateProfileAsync(5, ProfileRequest(email: "maria@test.com"));

        AssertFailed(result, ErrorKind.Validation, "That email is already in use.");
        await _users.DidNotReceive().UpdateUserAsync(Arg.Any<User>());
    }

    [Fact]
    public async Task UpdateProfile_Valid_TrimsValuesAndLowercasesEmail()
    {
        var user = ExistingUser();

        var result = await _sut.UpdateProfileAsync(5,
            ProfileRequest("  maria  ", "  Maria@Test.COM  ", "  Maria Cruz  "));

        Assert.True(result.Success);
        Assert.Equal("maria", result.Value!.Username);
        Assert.Equal("maria@test.com", result.Value.Email);
        Assert.Equal("Maria Cruz", result.Value.FullName);
        await _users.Received(1).UpdateUserAsync(user);
    }
}