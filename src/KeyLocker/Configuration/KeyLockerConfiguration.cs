namespace KeyLocker.Configuration;

internal sealed record KeyLockerConfiguration(string UnlockString)
{
    internal const string DefaultUnlockString = "u";

    internal static KeyLockerConfiguration Default => new(DefaultUnlockString);
}
