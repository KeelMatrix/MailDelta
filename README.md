# KeelMatrix.MailDelta

![Status: Unreleased](https://img.shields.io/badge/Status-Unreleased-yellow)

Reconcile an IMAP folder into repeatable UID and flag deltas with caller-owned checkpoints. Use MailDelta with MailKit 5.x when an inbox projection must catch up after a restart or reconnect, including when deletions and arrivals leave the message count unchanged.

> [!IMPORTANT]
> This project is currently under active development and has not yet
> been released. The NuGet package is not available at this time.
> Installation instructions are provided in anticipation of the first
> public release.

## Installation (Coming Soon)

```sh
dotnet add package KeelMatrix.MailDelta --version 0.1.0
```

## Quick Start

Create the MailKit client with `MailDeltaSession.CreateImapClient()` before connecting. The host owns the client, TLS policy, credentials and folder selection. Open the folder read-only, exit IDLE, and give the session exclusive use of the entire client, including event handlers. Choose an opaque account key that stays unique to the authenticated account.

```csharp
using KeelMatrix.MailDelta;

using var client = MailDeltaSession.CreateImapClient();
await client.ConnectAsync(host, 993, MailKit.Security.SecureSocketOptions.SslOnConnect, cancellationToken);
await client.AuthenticateAsync(credentials, cancellationToken);
var folder = client.Inbox;
await folder.OpenAsync(MailKit.FolderAccess.ReadOnly, cancellationToken);
var binding = new MailboxBinding("account-opaque-key", folder.FullName);
var session = new MailDeltaSession(folder, binding);
MailCheckpoint? previous = savedBytes is null ? null : MailCheckpointCodec.Decode(savedBytes);
MailDeltaBatch batch = await session.PrepareAsync(previous, cancellationToken);

if (batch.Kind != MailDeltaKind.Unchanged)
{
    byte[] next = MailCheckpointCodec.Encode(batch.NextCheckpoint);
    // Application method: commit projection changes and next together.
    // Reject the transaction if the stored revision differs from BaseRevision.
    await store.ApplyAtomicallyAsync(binding, batch.BaseRevision, batch, next, cancellationToken);
}
```

Here `savedBytes` comes from the last committed transaction. The executable [SQLite example](samples/TransactionalInbox) implements that transaction, handles competing workers and restarts from the committed bytes. The [contributor instructions](CONTRIBUTING.md) show how to run the sample against a locally built package.

| Batch | What to apply |
| --- | --- |
| Initial | Insert the unique mailbox row and build the projection from `Current`, including an empty folder. |
| Delta | Add `Added`, update `FlagsChanged`, delete `Removed`. A message marked Deleted remains present until expunged. |
| Reset | Invalidate the entire old generation and replace it with `Current`, even when numeric UIDs repeat. |
| Unchanged | Keep the committed revision and skip the write. |

## Observation and recovery

MailDelta compares two UID searches around sequential UID/FLAGS fetches. Each search needs exactly one membership reply for its command. A basic search requires a SEARCH reply. An extended search requires ESEARCH with the matching command tag and UID marker. Two confirmed empty results can remove the last messages from your projection. One bounded retry starts the observation again if membership changes, a reply is incomplete or a requested summary is missing. The result describes an interval. Concurrent flag edits can straddle it, and a message that arrives and disappears between observations can go unseen. MailKit’s upstream sync example supplies the protocol primitives. MailDelta adds validated restart state, normalized deltas and an explicit commit boundary. [MailKit synchronization example](https://github.com/jstedfast/MailKit/blob/5.0.0/Documentation/Examples/ImapSyncExamples.cs)

Duplicate UIDs and overlapping ranges count once toward the 10,000-message limit. Results and checkpoint collections are immutable. Keyword count and size have separate limits. MailKit may allocate server responses before these limits apply. Use a trusted endpoint. The library downloads UID and flag data only. It targets `net8.0` and `netstandard2.0`. The host matrix is .NET 10 and 11 on Windows x64, Linux glibc x64 and macOS arm64.

You can poll on the same healthy client immediately after awaiting a host search. A cancelled MailKit command can disconnect the client. A folder from an ordinary or custom client is rejected when constructing the session. Hosts that supply a custom client or protocol logger can open a separate factory-created client for MailDelta. The host owns IDLE, credentials, selection and disposal. One session accepts one active call. The host must also prevent overlap across sessions sharing a client.

Checkpoints contain private mailbox metadata and require protected storage. The library emits no demand telemetry. See the [checkpoint and limits reference](docs/checkpoints.md), [privacy policy](PRIVACY.md), [security policy](SECURITY.md) and [changelog](CHANGELOG.md).

## Troubleshooting

If a poll fails, keep the last committed checkpoint and projection. For example, `MailDelta Search failed (IncompleteObservation).` means the search could not confirm mailbox membership. Use `MailDeltaException.Phase` to identify where the poll failed and look up `MailDeltaException.Code` in the [recovery table](docs/checkpoints.md#errors-and-storage) for the next step.

## License

MIT. [License text](LICENSE)
