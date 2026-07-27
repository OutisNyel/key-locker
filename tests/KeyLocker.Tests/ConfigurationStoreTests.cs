using System.IO;
using KeyLocker.Configuration;
using Xunit;

namespace KeyLocker.Tests;

public sealed class ConfigurationStoreTests
{
    [Fact]
    public void LoadOrCreate_WhenFileIsMissing_CreatesDefaultConfiguration()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "nested", "config.toml");
        var store = new ConfigurationStore(path);

        var configuration = store.LoadOrCreate();

        Assert.Equal("u", configuration.UnlockString);
        Assert.Equal(
            $"unlock_string = \"u\"{Environment.NewLine}",
            File.ReadAllText(path));
    }

    [Fact]
    public void LoadOrCreate_ReadsCommentsAndEscapedBasicString()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "config.toml");
        File.WriteAllText(
            path,
            """
            # Key Locker settings

            unlock_string = "a\"b\\c#d" # trailing comment
            """);
        var store = new ConfigurationStore(path);

        var configuration = store.LoadOrCreate();

        Assert.Equal("a\"b\\c#d", configuration.UnlockString);
    }

    [Fact]
    public void LoadOrCreate_ReadsTomlLiteralString()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "config.toml");
        File.WriteAllText(path, "unlock_string = 'a\\b#c' # trailing comment");
        var store = new ConfigurationStore(path);

        var configuration = store.LoadOrCreate();

        Assert.Equal("a\\b#c", configuration.UnlockString);
    }

    [Fact]
    public void Save_EscapesQuotesAndBackslashes_AndReplacesExistingFile()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "config.toml");
        File.WriteAllText(path, "unlock_string = \"old\"");
        var store = new ConfigurationStore(path);

        store.Save("a\"b\\c");

        Assert.Equal(
            $"unlock_string = \"a\\\"b\\\\c\"{Environment.NewLine}",
            File.ReadAllText(path));
        Assert.Equal("a\"b\\c", store.LoadOrCreate().UnlockString);
        Assert.Empty(Directory.EnumerateFiles(directory.Path, "*.tmp"));
    }

    [Theory]
    [MemberData(nameof(MalformedConfigurations))]
    public void LoadOrCreate_WhenTomlIsMalformed_ThrowsClearException(string contents)
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "config.toml");
        File.WriteAllText(path, contents);
        var store = new ConfigurationStore(path);

        var exception = Assert.Throws<ConfigurationException>(() => store.LoadOrCreate());

        Assert.Contains("Invalid configuration file", exception.Message);
        Assert.Contains(path, exception.Message);
    }

    [Theory]
    [MemberData(nameof(InvalidUnlockStrings))]
    public void Save_WhenUnlockStringIsInvalid_ThrowsConfigurationException(string unlockString)
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "config.toml");
        var store = new ConfigurationStore(path);

        var exception = Assert.Throws<ConfigurationException>(() => store.Save(unlockString));

        Assert.Contains("unlock_string", exception.Message);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void LoadOrCreate_PreservesCase()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "config.toml");
        File.WriteAllText(path, "unlock_string = \"AbC\"");
        var store = new ConfigurationStore(path);

        var configuration = store.LoadOrCreate();

        Assert.Equal("AbC", configuration.UnlockString);
    }

    [Fact]
    public void Save_AcceptsExactlySixtyFourVisibleAsciiCharacters()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "config.toml");
        var store = new ConfigurationStore(path);
        var unlockString = new string('~', 64);

        store.Save(unlockString);

        Assert.Equal(unlockString, store.LoadOrCreate().UnlockString);
    }

    public static TheoryData<string> MalformedConfigurations =>
        new()
        {
            "",
            "# only a comment",
            "other_key = \"u\"",
            "unlock_string = \"u\"\nunlock_string = \"v\"",
            "unlock_string = u",
            "unlock_string = \"unterminated",
            "unlock_string = \"bad\\q\"",
            "unlock_string = \"with space\"",
            "unlock_string = \"é\"",
        };

    public static TheoryData<string> InvalidUnlockStrings
    {
        get
        {
            var data = new TheoryData<string>
            {
                "",
                "contains space",
                "\t",
                "é",
            };
            data.Add(new string('x', 65));
            return data;
        }
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        internal TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "KeyLocker.Tests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        internal string Path { get; }

        public void Dispose()
        {
            Directory.Delete(Path, recursive: true);
        }
    }
}
