# KeelMatrix.MailDelta

Reconcile an IMAP folder into repeatable UID and flag deltas with caller-owned checkpoints. This library integrates with an existing MailKit 5.x client.

```sh
dotnet add package KeelMatrix.MailDelta --version 0.1.0
```

Give the call exclusive use of an authenticated client with its folder selected read-only and IDLE stopped.

```csharp
using KeelMatrix.MailDelta;

var session = new MailDeltaSession(folder, new MailboxBinding(accountKey, folder.FullName));
var previous = committedBytes is null ? null : MailCheckpointCodec.Decode(committedBytes);
var batch = await session.PrepareAsync(previous, cancellationToken);
if (batch.Kind != MailDeltaKind.Unchanged)
{
    byte[] next = MailCheckpointCodec.Encode(batch.NextCheckpoint);
    // Apply the projection and next in one host transaction, conditional on BaseRevision.
}
```

Build or replace the projection from `Current` on Initial or Reset. Apply additions, removals and flag changes on Delta. Retain the previous revision on failure and recover the connection before retrying. The 10,000-message envelope bounds accepted state. Polls can miss transient changes. Protect checkpoint bytes in storage.

The [SQLite transaction sample](https://github.com/KeelMatrix/MailDelta/tree/main/samples/TransactionalInbox) shows concurrency and recovery. See the [checkpoint reference](https://github.com/KeelMatrix/MailDelta/blob/main/docs/checkpoints.md) for limits and error categories.
