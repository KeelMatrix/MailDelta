# Checkpoint and observation reference

A message key is the account key, folder name, UIDVALIDITY and UID together. The account key accepts 1–256 UTF-8 bytes and excludes control characters. Folder names accept 1–1,024 UTF-8 bytes and exclude NUL. Matching is ordinal except for the special name INBOX. Assigning the wrong account key can bind valid bytes to the wrong mailbox.

## Schema v1

```json
{"schema":1,"mailbox":{"account":"account-opaque-key","folder":"INBOX"},"uidValidity":7,"revision":"11111111-1111-4111-8111-111111111111","messages":[{"uid":2,"flags":1,"keywords":["FLAG"]}]}
```

The codec writes compact UTF-8 with default JSON escaping and stable property order. Revision is a random nonempty GUID for a changed observation, with 8-4-4-4-12 hexadecimal digits separated by hyphens. The decoder accepts either hex case. Encoding uses lowercase. Generation and UIDs are positive 32-bit unsigned integers. Messages sort by UID. Seen, Answered, Flagged, Deleted and Draft occupy bits 1, 2, 4, 8 and 16 respectively. None of the five system flag names may appear as keywords, in any case. The reserved tokens `\Recent` and `\*` are also excluded. Printable non-space ASCII keywords, including extension tokens, are uppercased, deduplicated and sorted ordinally.

The decoder accepts JSON whitespace and property reordering. It rejects extra, missing and duplicate fields, duplicate UIDs or normalized keywords, invalid tokens, invalid flags, malformed UTF-8, BOM, comments and trailing commas. The fixed caps are 16,777,216 bytes and JSON depth 6. Each published checkpoint and its nested collections are immutable.

For a format change, preserve the v1 example above and its [canonical round-trip tests](../tests/KeelMatrix.MailDelta.Tests/CodecTests.cs). Add a versioned example and fixtures for the new format, specify how existing bytes are migrated or rejected, and record the compatibility impact in the [changelog](../CHANGELOG.md).

## Observation options

Create the MailKit client with `MailDeltaSession.CreateImapClient()` and select its folder read-only before preparing an observation. A session rejects a folder from another client with `ArgumentException`. Each session validates and copies its options when constructed.

| Option | Default | Inclusive range |
| --- | ---: | --- |
| MaxTrackedMessages | 10,000 | 1–10,000 |
| FetchBatchSize | 200 | 1–500 |
| MaxAttempts | 2 | 1–2 |
| OperationTimeout | 30 s | 1 ms–5 min |
| MaxKeywordsPerMessage | 64 | 1–64 |
| MaxKeywordUtf8Bytes | 256 | 1–256 |
| MaxTotalKeywordUtf8Bytes | 1,048,576 | 1–1,048,576 |

The host can use the same client between polls. Await its last command before starting Prepare. Each basic UID search requires one SEARCH reply in its own command interval. Each extended UID search requires one ESEARCH with the exact command tag and UID marker. A populated extended reply supplies one ALL set. An empty one omits ALL. Matching empty results on both searches can remove all previously saved rows. A missing, duplicated or unattributable result leaves the saved revision, checkpoint bytes and projection intact. An incomplete first search or recheck discards the whole attempt. A retry repeats both searches and all required fetches. If the client loses framing, reconnect before retrying. The deadline covers validation, commands, any retry and publication. Stricter accepted-state limits also apply to a previously decoded checkpoint before network I/O. In a synthetic Windows x64 run (.NET 10, Ryzen 7 5800H), 10,000 messages with Seen and two keywords required 50 FETCH commands and two searches. The test process including the loopback server allocated about 85 MB in 395 ms. Run the capacity test to measure on your host. Network latency, IMAP parsing and server behavior affect production cost.

## Errors and storage

Invalid constructor arguments raise standard argument exceptions. `MailDeltaException.Code` gives a stable category, and `Phase` identifies Validation, Search, Fetch, Recheck, Publish or Codec. Caller cancellation raises an operation-cancelled exception with the caller’s token. An elapsed library deadline reports Timeout.

| Code | Recovery |
| --- | --- |
| Busy | Wait for the active call and protect exclusive connection ownership. |
| BindingMismatch | Load the checkpoint belonging to this account and folder. |
| SessionNotReady, GenerationChangedDuringRead | Inspect the client, reconnect or reselect read-only, then prepare from committed state. |
| IncompleteObservation | The bounded attempts could not establish complete, stable membership. Try a later poll. |
| CapacityExceeded, MetadataLimitExceeded | Inspect folder size, metadata and accepted limits. The old checkpoint remains authoritative. |
| ServerRejected, ProtocolError, TransportError, Timeout | Inspect host and server health, recover the connection as needed, and retry from committed state. |
| InvalidCheckpoint, UnsupportedCheckpointVersion | Recover a valid checkpoint or deliberately rebuild the projection. Preserve unknown-format data for migration. |

Initial insertion requires a unique mailbox key. Delta and Reset require a conditional update matching BaseRevision. Commit the new checkpoint and all projection changes together. If the condition fails, roll back, reload, and prepare again. A repeated operation whose next revision is already stored can be identified as already committed. Use a host-owned transactional outbox for external side effects. [SQLite implementation](../samples/TransactionalInbox/ProjectionStore.cs)
