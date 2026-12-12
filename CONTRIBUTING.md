# Contributing

Install the SDK in `global.json`, the .NET 10 and 11 runtimes, PowerShell 7 and Git. Run the commands below from the repository root in PowerShell.

## Test a change

Run `dotnet restore --locked-mode --configfile NuGet.config` then `dotnet test -c Release --no-restore`. Use `--filter` to select tests for one behavior.

## Validate the package and run the sample

This command creates a local feed at `./artifacts/local-feed`. Start with a fresh output directory. The default strict validation checks formatting, builds the solution, runs both test suites, inspects the package and symbols, and runs the SQLite sample against the installed package. The Validate workflow runs these checks on Windows, Linux and macOS for every push to `main`. You can also run it manually with `strict` selected.

```powershell
pwsh ./build/Validate.ps1 -OutputDirectory ./artifacts/local-feed
```

To repeat just the consumer checks using that feed, run the following command. It restores into a new cache and checks that the installed archive matches the local package. Both the SQLite sample and the [installed tests](tests/InstalledConsumer) run against each library asset on .NET 10 and 11. The tests cover host and factory clients, folder selection, reconnects and preservation of committed state after failed polls.

```powershell
pwsh ./build/Test-Consumer.ps1 -PackageDirectory ./artifacts/local-feed -ScratchDirectory ([IO.Path]::GetTempPath())
```

After publication on NuGet.org, use `dotnet run --project samples/TransactionalInbox -f net10.0` to run the sample from the public feed. The sample uses a temporary database and prints the scenarios it verifies.

## Make a change

Keep product changes in the shipping library, storage examples in the sample, and synthetic loopback cases in the test project. Record new API in the unshipped baseline during development and move each shipping member into the shipped baseline for release. Keep the package README next to its project.

See the [security policy](SECURITY.md) for private reporting and the [code of conduct](CODE_OF_CONDUCT.md) for participation.

## Prepare the first release

Keep the unreleased badge, notice and installation heading in the root README throughout development and review. After the release candidate is accepted, remove the badge and notice, restore `## Install`, and finalize the dated version entry in `CHANGELOG.md` in the same commit. Check the install command and affected links. The project README ships in the NuGet package.

Before tagging, run strict validation and check both the source and the resulting archive. For version 0.1.0, use the following commands with the local feed created above.

```powershell
./build/Test-ReleaseVersion.ps1 -Tag v0.1.0
./build/Test-ReleaseReadme.ps1 -Package ./artifacts/local-feed/KeelMatrix.MailDelta.0.1.0.nupkg
```

Push the finalization commit, have it independently verified, and confirm CI passes on that commit before obtaining authorization to tag it. The tag workflow repeats the checks before upload. If publication stops, check NuGet.org. Restore the three markers on `main` if the package is still unpublished. If it is published but installation fails, document the installation problem.
