using System.Runtime.CompilerServices;

// Everything in AgentBar.Core is platform-neutral (net8.0): models, stores, rules, the
// ledger, history. It builds and its tests run on macOS and Linux as well as Windows;
// the WPF app (src/AgentBar) is the only part that needs Windows to run.
[assembly: InternalsVisibleTo("AgentBar.Core.Tests")]
