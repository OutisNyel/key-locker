using System.Globalization;
using System.IO;
using System.Text;

namespace KeyLocker.Configuration;

internal sealed class ConfigurationStore
{
    private static readonly UTF8Encoding Utf8WithoutBom = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    internal ConfigurationStore()
        : this(GetDefaultConfigurationPath())
    {
    }

    internal ConfigurationStore(string configurationPath)
    {
        if (string.IsNullOrWhiteSpace(configurationPath))
        {
            throw new ArgumentException("A configuration path is required.", nameof(configurationPath));
        }

        ConfigurationPath = Path.GetFullPath(configurationPath);
    }

    internal string ConfigurationPath { get; }

    internal static string GetDefaultConfigurationPath()
    {
        var userProfile = Environment.GetEnvironmentVariable("USERPROFILE");
        if (string.IsNullOrWhiteSpace(userProfile))
        {
            userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }

        if (string.IsNullOrWhiteSpace(userProfile))
        {
            throw new ConfigurationException(
                "The current user profile directory could not be resolved.");
        }

        return Path.Combine(userProfile, ".key-locker", "config.toml");
    }

    internal KeyLockerConfiguration LoadOrCreate()
    {
        if (!File.Exists(ConfigurationPath))
        {
            var defaultConfiguration = KeyLockerConfiguration.Default;
            Save(defaultConfiguration);
            return defaultConfiguration;
        }

        try
        {
            var contents = File.ReadAllText(ConfigurationPath, Utf8WithoutBom);
            return Parse(contents);
        }
        catch (ConfigurationException)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or DecoderFallbackException)
        {
            throw new ConfigurationException(
                $"Could not read configuration file '{ConfigurationPath}': {exception.Message}",
                exception);
        }
    }

    internal void Save(string unlockString)
    {
        Save(new KeyLockerConfiguration(unlockString));
    }

    internal void Save(KeyLockerConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var validationError = UnlockStringRules.GetValidationError(configuration.UnlockString);
        if (validationError is not null)
        {
            throw new ConfigurationException($"Cannot save configuration: {validationError}");
        }

        var directory = Path.GetDirectoryName(ConfigurationPath);
        if (string.IsNullOrEmpty(directory))
        {
            throw new ConfigurationException(
                $"Configuration path '{ConfigurationPath}' has no parent directory.");
        }

        string? temporaryPath = null;

        try
        {
            Directory.CreateDirectory(directory);
            temporaryPath = Path.Combine(
                directory,
                $".{Path.GetFileName(ConfigurationPath)}.{Guid.NewGuid():N}.tmp");

            var serialized = Serialize(configuration);
            using (var stream = new FileStream(
                       temporaryPath,
                       FileMode.CreateNew,
                       FileAccess.Write,
                       FileShare.None,
                       bufferSize: 4096,
                       FileOptions.WriteThrough))
            using (var writer = new StreamWriter(stream, Utf8WithoutBom, bufferSize: 1024, leaveOpen: true))
            {
                writer.Write(serialized);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(ConfigurationPath))
            {
                File.Replace(
                    temporaryPath,
                    ConfigurationPath,
                    destinationBackupFileName: null,
                    ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(temporaryPath, ConfigurationPath);
            }

            temporaryPath = null;
        }
        catch (ConfigurationException)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or NotSupportedException)
        {
            throw new ConfigurationException(
                $"Could not save configuration file '{ConfigurationPath}': {exception.Message}",
                exception);
        }
        finally
        {
            if (temporaryPath is not null)
            {
                TryDeleteTemporaryFile(temporaryPath);
            }
        }
    }

    private KeyLockerConfiguration Parse(string contents)
    {
        string? unlockString = null;
        var lineNumber = 0;

        using var reader = new StringReader(contents);
        while (reader.ReadLine() is { } line)
        {
            lineNumber++;
            var parser = new LineParser(line, lineNumber, ConfigurationPath);
            if (parser.IsBlankOrComment)
            {
                continue;
            }

            var (key, value) = parser.ParseAssignment();
            if (!string.Equals(key, "unlock_string", StringComparison.Ordinal))
            {
                throw Invalid(
                    lineNumber,
                    $"unknown root key '{key}'; only unlock_string is supported.");
            }

            if (unlockString is not null)
            {
                throw Invalid(lineNumber, "unlock_string is assigned more than once.");
            }

            unlockString = value;
        }

        if (unlockString is null)
        {
            throw new ConfigurationException(
                $"Invalid configuration file '{ConfigurationPath}': "
                + "the required root key unlock_string is missing.");
        }

        var validationError = UnlockStringRules.GetValidationError(unlockString);
        if (validationError is not null)
        {
            throw new ConfigurationException(
                $"Invalid configuration file '{ConfigurationPath}': {validationError}");
        }

        return new KeyLockerConfiguration(unlockString);
    }

    private static string Serialize(KeyLockerConfiguration configuration)
    {
        var escapedValue = configuration.UnlockString
            .Replace(@"\", @"\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal);

        return $"unlock_string = \"{escapedValue}\"{Environment.NewLine}";
    }

    private ConfigurationException Invalid(int lineNumber, string detail)
    {
        return new ConfigurationException(
            $"Invalid configuration file '{ConfigurationPath}' at line {lineNumber}: {detail}");
    }

    private static void TryDeleteTemporaryFile(string temporaryPath)
    {
        try
        {
            File.Delete(temporaryPath);
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException)
        {
            // The original save failure is more useful than a cleanup failure.
        }
    }

    private sealed class LineParser
    {
        private readonly string _line;
        private readonly int _lineNumber;
        private readonly string _configurationPath;
        private int _position;

        internal LineParser(string line, int lineNumber, string configurationPath)
        {
            _line = line;
            _lineNumber = lineNumber;
            _configurationPath = configurationPath;
            SkipWhitespace();
        }

        internal bool IsBlankOrComment =>
            _position == _line.Length || _line[_position] == '#';

        internal (string Key, string Value) ParseAssignment()
        {
            var keyStart = _position;
            while (_position < _line.Length && IsBareKeyCharacter(_line[_position]))
            {
                _position++;
            }

            if (_position == keyStart)
            {
                throw Invalid("expected a bare root key.");
            }

            var key = _line[keyStart.._position];
            SkipWhitespace();
            Expect('=', "expected '=' after the key.");
            SkipWhitespace();

            var value = ParseString();
            SkipWhitespace();
            if (_position < _line.Length && _line[_position] != '#')
            {
                throw Invalid("unexpected content after the string value.");
            }

            return (key, value);
        }

        private string ParseString()
        {
            if (_position >= _line.Length)
            {
                throw Invalid("expected a quoted string value.");
            }

            return _line[_position] switch
            {
                '"' => ParseBasicString(),
                '\'' => ParseLiteralString(),
                _ => throw Invalid("expected a quoted string value."),
            };
        }

        private string ParseBasicString()
        {
            Expect('"', "expected a double-quoted basic string value.");
            var value = new StringBuilder();

            while (_position < _line.Length)
            {
                var character = _line[_position++];
                switch (character)
                {
                    case '"':
                        return value.ToString();
                    case '\\':
                        ParseEscape(value);
                        break;
                    case < '\u0020':
                        throw Invalid("basic strings cannot contain control characters.");
                    default:
                        value.Append(character);
                        break;
                }
            }

            throw Invalid("the basic string is missing its closing quote.");
        }

        private string ParseLiteralString()
        {
            Expect('\'', "expected a single-quoted literal string value.");
            var value = new StringBuilder();

            while (_position < _line.Length)
            {
                var character = _line[_position++];
                if (character == '\'')
                {
                    return value.ToString();
                }

                if (character < '\u0020')
                {
                    throw Invalid("literal strings cannot contain control characters.");
                }

                value.Append(character);
            }

            throw Invalid("the literal string is missing its closing quote.");
        }

        private void ParseEscape(StringBuilder value)
        {
            if (_position >= _line.Length)
            {
                throw Invalid("the basic string ends with an incomplete escape sequence.");
            }

            var escaped = _line[_position++];
            switch (escaped)
            {
                case 'b':
                    value.Append('\b');
                    break;
                case 't':
                    value.Append('\t');
                    break;
                case 'n':
                    value.Append('\n');
                    break;
                case 'f':
                    value.Append('\f');
                    break;
                case 'r':
                    value.Append('\r');
                    break;
                case '"':
                    value.Append('"');
                    break;
                case '\\':
                    value.Append('\\');
                    break;
                case 'u':
                    AppendUnicodeEscape(value, digitCount: 4);
                    break;
                case 'U':
                    AppendUnicodeEscape(value, digitCount: 8);
                    break;
                default:
                    throw Invalid($"unsupported escape sequence '\\{escaped}'.");
            }
        }

        private void AppendUnicodeEscape(StringBuilder value, int digitCount)
        {
            if (_line.Length - _position < digitCount)
            {
                throw Invalid("the basic string contains an incomplete Unicode escape.");
            }

            var digits = _line.AsSpan(_position, digitCount);
            if (!uint.TryParse(
                    digits,
                    NumberStyles.AllowHexSpecifier,
                    CultureInfo.InvariantCulture,
                    out var codePoint)
                || codePoint > 0x10FFFF
                || codePoint is >= 0xD800 and <= 0xDFFF)
            {
                throw Invalid($"'{digits.ToString()}' is not a valid Unicode scalar value.");
            }

            value.Append(char.ConvertFromUtf32((int)codePoint));
            _position += digitCount;
        }

        private void Expect(char expected, string error)
        {
            if (_position >= _line.Length || _line[_position] != expected)
            {
                throw Invalid(error);
            }

            _position++;
        }

        private void SkipWhitespace()
        {
            while (_position < _line.Length && _line[_position] is ' ' or '\t')
            {
                _position++;
            }
        }

        private ConfigurationException Invalid(string detail)
        {
            return new ConfigurationException(
                $"Invalid configuration file '{_configurationPath}' "
                + $"at line {_lineNumber}: {detail}");
        }

        private static bool IsBareKeyCharacter(char character)
        {
            return character is >= 'A' and <= 'Z'
                or >= 'a' and <= 'z'
                or >= '0' and <= '9'
                or '_'
                or '-';
        }
    }
}
