# Changelog

User-visible changes to KeelMatrix.MailDelta are recorded here.

## [Unreleased]

## [0.1.0] - 2026-12-13

### Added

- Reports added and removed UIDs and changes to flags and keywords in a read-only IMAP folder of up to 10,000 messages, even when the message count stays the same.
- Returns a full snapshot on the first poll and a `Reset` with a replacement snapshot when `UIDVALIDITY` differs from the value in the saved checkpoint.
- Uses a caller-owned MailKit 5.x client created with `MailDeltaSession.CreateImapClient()` to distinguish an empty folder from a missing search reply.
- Encodes and validates immutable [schema v1 checkpoints](docs/checkpoints.md#schema-v1) so your application can save mailbox changes and the next checkpoint in one transaction and resume after a restart.
