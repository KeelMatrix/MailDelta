# Privacy

MailDelta reads UID membership, system flags, keywords and folder generation from the selected folder. It uses the account key and folder name to bind a checkpoint. It sends no demand telemetry, writes no checkpoint files, and uses a caller-owned connection created with `MailDeltaSession.CreateImapClient()`. Its in-memory observer tracks response boundaries between commands. It checks the generated search tag and reply structure during each UID search. For other client writes it observes only that a write occurred. It uses bounded framing state and skips literal payload bytes. It writes no protocol transcript and exports no mail, credentials or connection details.

Checkpoint metadata can identify people, projects or folders. The host controls encryption, authentication, access, backups, retention and deletion. Product errors expose a category and phase. Host event handlers and operational exporters have separate disclosure risks. Use synthetic data when reporting problems.
