namespace QuickCartApi.Common;

public static class DemoAccounts
{
    private static readonly HashSet<string> Usernames =
        new(StringComparer.OrdinalIgnoreCase) { "qc.test", "adminqq" };

    public static bool IsDemo(string username) => Usernames.Contains(username);
}