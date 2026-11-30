# Contributing

Install the SDK in `global.json`, the .NET 10 and 11 runtimes, PowerShell 7 and Git. Run `dotnet restore --locked-mode --configfile NuGet.config` then `dotnet test -c Release`. For one behavior, pass a test filter. Run `pwsh ./build/Validate.ps1` for formatting, both runtime suites, packing, artifact checks and clean package-consumer verification.

Keep product changes in the shipping library, storage examples in the sample, and synthetic loopback cases in the test project. Update the public API baseline with intentional API changes and keep the package README next to its project. Run the SQLite example with `dotnet run --project samples/TransactionalInbox`. It uses a temporary database and prints its verified scenarios.

See the [security policy](SECURITY.md) for private reporting and the [code of conduct](CODE_OF_CONDUCT.md) for participation.
