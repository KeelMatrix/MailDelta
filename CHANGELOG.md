# Changelog

User-visible changes to KeelMatrix.MailDelta are recorded here.

## [Unreleased]

### Added

- Prepare initial snapshots, generation resets, UID membership differences and normalized flag changes from a read-only folder on a caller-owned client created with `MailDeltaSession.CreateImapClient()`. Both UID searches require explicit membership replies.
- Encode and validate immutable schema v1 checkpoints, including revision IDs and durable keywords, for caller-owned atomic storage and recovery.
- Bound message counts, FETCH batches, keyword metadata, retries and the total operation time.
