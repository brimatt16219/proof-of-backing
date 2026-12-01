using System.Text;
using System.Text.RegularExpressions;

namespace Pob.DocsGen;

/// <summary>The docs folder. Generated files are ignored by Git and written again for every build.</summary>
internal sealed partial class Site(string root)
{
    private static readonly string[] GeneratedFolders = ["reference", "demo", "playground/sample"];

    public string Root { get; } = root;

    public string Docs { get; } = Path.Combine(root, "docs");

    /// <summary>Deletes what an earlier run generated.</summary>
    public void Reset()
    {
        foreach (var folder in GeneratedFolders.Select(f => Path.Combine(Docs, f)).Where(Directory.Exists))
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    public string ReadSource(params string[] parts) => File.ReadAllText(Path.Combine([Root, .. parts]), Encoding.UTF8).ReplaceLineEndings("\n");

    /// <summary>Writes a file under the docs folder.</summary>
    public void Write(string path, string content)
    {
        var target = Path.Combine(Docs, path);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, content.ReplaceLineEndings("\n").TrimEnd() + "\n");
    }

    /// <summary>Copies a file into the docs folder.</summary>
    public void Copy(string source, string path)
    {
        var target = Path.Combine(Docs, path);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(source, target, overwrite: true);
    }

    /// <summary>Text for a table cell.</summary>
    public static string Cell(string text) => AddressShape().Replace(text, "`$0`").Replace("|", "\\|", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);

    [GeneratedRegex(@"https?://[^\s|]*[^\s|.]")]
    private static partial Regex AddressShape();
}
