using System.Runtime.CompilerServices;

// The record projection (BuildRecordJson) is an implementation detail of the library; its
// contract tests live beside the CLI because that host is where export.json is consumed.
[assembly: InternalsVisibleTo("TPNA_V2.Cli.Tests")]
