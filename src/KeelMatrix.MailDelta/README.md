# KeelMatrix.MailDelta

Reconcile an IMAP folder into repeatable UID and flag deltas with caller-owned checkpoints. Create a caller-owned MailKit 5.x client with `MailDeltaSession.CreateImapClient()` before connecting.

```sh
dotnet add package KeelMatrix.MailDelta --version 0.1.0
```

The host connects, authenticates, selects the folder read-only and stops IDLE. Give each call exclusive use of the entire client. Applications with a custom client or logger can use a separate factory-created client.

```csharp
using KeelMatrix.MailDelta;

using var client = MailDeltaSession.CreateImapClient();
await client.ConnectAsync(host, 993, MailKit.Security.SecureSocketOptions.SslOnConnect, cancellationToken);
await client.AuthenticateAsync(credentials, cancellationToken);
var folder = client.Inbox;
await folder.OpenAsync(MailKit.FolderAccess.ReadOnly, cancellationToken);
var session = new MailDeltaSession(folder, new MailboxBinding(accountKey, folder.FullName));
var previous = committedBytes is null ? null : MailCheckpointCodec.Decode(committedBytes);
var batch = await session.PrepareAsync(previous, cancellationToken);
if (batch.Kind != MailDeltaKind.Unchanged)
{
    byte[] next = MailCheckpointCodec.Encode(batch.NextCheckpoint);
    // Apply the projection and next in one host transaction, conditional on BaseRevision.
}
```

Build or replace the projection from `Current` on Initial or Reset. Apply additions, removals and flag changes on Delta. You can poll immediately after awaiting a host search on the same healthy client. Each of the two searches requires one reply of its own. An extended reply must identify the command tag and UIDs. Two confirmed empty replies can remove the last rows. MailDelta discards the attempt if a reply is ambiguous. Checkpoint messages, keywords and changes are immutable. The 10,000-message limit applies to distinct UIDs. Polls can miss transient changes. Protect checkpoint bytes in storage.

The [SQLite transaction sample](https://github.com/KeelMatrix/MailDelta/tree/main/samples/TransactionalInbox) shows concurrency and recovery. See the [checkpoint reference](https://github.com/KeelMatrix/MailDelta/blob/main/docs/checkpoints.md#observation-options) for observation limits.

## Troubleshooting

If a poll fails, keep the last committed checkpoint and projection. `MailDeltaException.Phase` identifies where the poll failed. Look up `MailDeltaException.Code` in the [recovery table](https://github.com/KeelMatrix/MailDelta/blob/main/docs/checkpoints.md#errors-and-storage) for the next step.
