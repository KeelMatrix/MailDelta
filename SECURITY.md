# Security Policy

## Reporting a Vulnerability

Report vulnerabilities privately to **keelmatrix@gmail.com**. Include the package version, target framework, runtime, impact and steps using synthetic data. Keep vulnerability reports out of public issues.

## Supported Versions

Security fixes are prioritized for the latest released version.

## Connection and storage

Create the client with `MailDeltaSession.CreateImapClient()` so that MailDelta can match each membership reply to its search. Give Prepare exclusive use of that client after awaiting any host command. Connect to a trusted IMAP service with TLS certificate verification and host-controlled authentication. MailKit can materialize server data before MailDelta applies accepted-state limits. Treat checkpoint bytes as sensitive input. Validate account bindings against your own authenticated account mapping. The format provides neither encryption nor integrity authentication. [Privacy and storage responsibilities](PRIVACY.md)
