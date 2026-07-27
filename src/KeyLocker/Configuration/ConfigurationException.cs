namespace KeyLocker.Configuration;

internal sealed class ConfigurationException : Exception
{
    internal ConfigurationException(string message)
        : base(message)
    {
    }

    internal ConfigurationException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
