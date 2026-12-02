# Working on MailDelta

The shipping library and its public API baselines live in `src/KeelMatrix.MailDelta`. Start with the session for mailbox observation and the codec for checkpoint interchange. The SQLite sample demonstrates a host-owned atomic commit. The tests exercise a synthetic loopback server and the sample store.

Use targeted tests while editing. Run `pwsh ./build/Validate.ps1` for a Release build, locked restore, tests, package inspection and a clean package consumer. Keep changes focused on the affected contract. Update XML documentation, README, changelog, and the unshipped API baseline alongside public behavior.

See [Contributing](CONTRIBUTING.md) for consumer testing before the package icon is available.
