using System.Runtime.CompilerServices;

// The record projection (BuildRecordJson) is an implementation detail of the library; its
// contract tests live beside the CLI because that host is where export.json is consumed.
[assembly: InternalsVisibleTo("TPNA_V2.Cli.Tests")]

// Both desktop assemblies persist through the same injected-path reader/writer the CLI tests use;
// keeping LoadFrom/SaveTo internal keeps the public surface to "the file this machine remembers".
[assembly: InternalsVisibleTo("TPNA_V2.Desktop")]
[assembly: InternalsVisibleTo("TPNA_V2.Desktop.Tests")]
