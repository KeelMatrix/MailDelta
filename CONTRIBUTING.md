# Contributing

Install the SDK in `global.json`, the .NET 10 and 11 runtimes, PowerShell 7 and Git. Run the commands below from the repository root in PowerShell.

## Test a change

Run `dotnet restore --locked-mode --configfile NuGet.config` then `dotnet test -c Release --no-restore`. Use `--filter` to select tests for one behavior.

## Validate the package and run the sample

This command creates a local feed at `./artifacts/local-feed`. Start with a fresh output directory. The default strict validation checks formatting, builds the solution, runs both test suites, inspects the package and symbols, and runs the SQLite sample against the installed package. The Validate workflow runs these checks on Windows, Linux and macOS for every push to `main`. You can also run it manually with `strict` selected.

```powershell
pwsh ./build/Validate.ps1 -OutputDirectory ./artifacts/local-feed
```

To repeat just the consumer check using that feed, run the following command. It restores into a new cache, checks that the installed archive matches the local package, and exercises both library assets on .NET 10 and 11.

```powershell
pwsh ./build/Test-Consumer.ps1 -PackageDirectory ./artifacts/local-feed -ScratchDirectory ([IO.Path]::GetTempPath())
```

To run the sample with the package from NuGet.org, use `dotnet run --project samples/TransactionalInbox -f net10.0`. The sample uses a temporary database and prints the scenarios it verifies.

## Make a change

Keep product changes in the shipping library, storage examples in the sample, and synthetic loopback cases in the test project. Record new API in the unshipped baseline during development and move each shipping member into the shipped baseline for release. Keep the package README next to its project.

See the [security policy](SECURITY.md) for private reporting and the [code of conduct](CODE_OF_CONDUCT.md) for participation.
