using Pob.DocsGen;

// Generates the parts of the docs site that must not drift from the code: reference pages, demo pages and copies of project files.
// Usage: Pob.DocsGen <repository root> [chain endpoint]. With an endpoint, the demo posts to that local Anvil chain.
if (args.Length is not (1 or 2) || !File.Exists(Path.Combine(args[0], "ProofOfBacking.slnx")))
{
    Console.Error.WriteLine("Usage: Pob.DocsGen <repository root> [chain endpoint]");
    return 64;
}

var site = new Site(Path.GetFullPath(args[0]));
site.Reset();
ReferencePages.Write(site);
ContractPage.Write(site);
ProjectPages.Write(site);
return await DemoPages.WriteAsync(site, args.Length > 1 ? args[1] : null).ConfigureAwait(false);
