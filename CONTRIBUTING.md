# Contributing

Install the SDK in `global.json`, the .NET 10 and 11 runtimes, PowerShell 7 and Git. Run `dotnet restore --locked-mode --configfile NuGet.config` then `dotnet test -c Release`. For one behavior, pass a test filter. Run `pwsh ./build/Validate.ps1` for formatting, both runtime suites, packing, artifact checks and clean package-consumer verification.

When the repository root lacks `icon.png`, use `pwsh ./build/Validate.ps1 -PackageMode pre-icon` or select `pre-icon` in the manual Validate workflow. This builds an icon-free test package, checks its contents and symbols, and runs the clean consumers. Release packages require the default `strict` mode.

Keep product changes in the shipping library, storage examples in the sample, and synthetic loopback cases in the test project. Record new API in the unshipped baseline during development and move each shipping member into the shipped baseline for release. Keep the package README next to its project. The SQLite example references the package. To run it with a locally packed candidate, use `pwsh ./build/Test-Consumer.ps1 -PackageDirectory <feed> -ScratchDirectory <existing-directory>`. The check restores the sample project in an isolated cache and verifies the archive hash. Once the package is published, run `dotnet run --project samples/TransactionalInbox -f net10.0`. It uses a temporary database and prints its verified scenarios.

See the [security policy](SECURITY.md) for private reporting and the [code of conduct](CODE_OF_CONDUCT.md) for participation.
