# Changelog

User-visible changes to KeelMatrix.MailDelta are recorded here.

## [Unreleased]

### Added

- Prepare initial snapshots, generation resets, UID membership differences and normalized flag changes from a read-only MailKit folder.
- Encode and validate schema v1 checkpoints for caller-owned atomic storage and recovery.
- Bound message counts, FETCH batches, keyword metadata, retries and the total operation time.
