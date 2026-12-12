using System.Reflection;
using System.Text.RegularExpressions;

namespace DocDrop.Infrastructure.Tests;

internal static partial class Repository
{
    public static string Root { get; } = FindRoot();

    public static string Read(params string[] path) => File.ReadAllText(Path.Combine([Root, .. path]));

    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "DocDrop.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    /// <summary>Returns the body of the first HCL block that starts with <paramref name="header"/> (brace matching).</summary>
    public static string Block(string text, string header)
    {
        var start = text.IndexOf(header, StringComparison.Ordinal);
        Assert.That(start, Is.GreaterThanOrEqualTo(0), $"'{header}' not found");

        var open = text.IndexOf('{', start);
        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            depth += text[i] switch { '{' => 1, '}' => -1, _ => 0 };
            if (depth == 0)
            {
                return text[(open + 1)..i];
            }
        }

        throw new InvalidOperationException($"Unbalanced block '{header}'.");
    }

    /// <summary>Keys of a flat HCL map: <c>"Storage/BucketName" = ...</c> or <c>Storage__BucketName = ...</c>.</summary>
    public static IReadOnlyList<string> MapKeys(string block) =>
        MapKey().Matches(block).Select(m => m.Groups["key"].Value).ToList();

    [GeneratedRegex("""^\s*"?(?<key>[A-Za-z0-9_/]+)"?\s*=""", RegexOptions.Multiline)]
    private static partial Regex MapKey();

    /// <summary>Configuration keys an options type binds to, for example Storage:BucketName.</summary>
    public static IEnumerable<string> BindableKeys(Type optionsType, string section)
    {
        foreach (var property in optionsType.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanWrite))
        {
            var key = $"{section}:{property.Name}";
            var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;

            if (type.IsClass && type != typeof(string) && type != typeof(Uri) && !type.IsArray)
            {
                foreach (var nested in BindableKeys(type, key))
                {
                    yield return nested;
                }
            }
            else
            {
                yield return key;
            }
        }
    }
}
