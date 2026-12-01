namespace Pob.DocsGen;

/// <summary>Pages that are copies of files in the repository root.</summary>
internal static class ProjectPages
{
    private const string Generated = "<!-- Copied by tools/Pob.DocsGen. Do not edit by hand. -->\n\n";

    public static void Write(Site site)
    {
        site.Write("project/changelog.md", Generated + site.ReadSource("CHANGELOG.md"));
        site.Write("project/contributing.md", Generated + site.ReadSource("CONTRIBUTING.md"));
        site.Write("security/reporting.md", Generated + site.ReadSource("SECURITY.md"));
        site.Write("project/license.md", $"{Generated}# License\n\nProof of Backing is licensed under the Apache License 2.0.\n\n```text\n{site.ReadSource("LICENSE").Trim('\n')}\n```\n");
    }
}
