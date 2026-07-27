namespace KeyLocker.Configuration;

internal static class UnlockStringRules
{
    internal const int MaximumLength = 64;

    internal static string? GetValidationError(string? unlockString)
    {
        if (string.IsNullOrEmpty(unlockString))
        {
            return "unlock_string must contain between 1 and 64 characters.";
        }

        if (unlockString.Length > MaximumLength)
        {
            return "unlock_string must contain between 1 and 64 characters.";
        }

        for (var index = 0; index < unlockString.Length; index++)
        {
            var character = unlockString[index];
            if (character is < '\u0021' or > '\u007E')
            {
                return $"unlock_string contains an invalid character at position {index + 1}; "
                    + "only visible ASCII characters U+0021 through U+007E are allowed.";
            }
        }

        return null;
    }
}
