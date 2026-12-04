# Security Policy

## Reporting a vulnerability

Please do **not** open a public issue for security problems.
Use GitHub's private vulnerability reporting ("Security" tab → "Report a vulnerability").

I will acknowledge the report as soon as possible and keep you informed about the fix.

## Scope

- This project is self-hosted: each instance is run by its own operator with their own credentials.
- No real personal data or credentials are stored in this repository. Demo data is fictitious.

## Practices

- Secrets live only in `.env` / `dotnet user-secrets` (never committed); Gitleaks runs on every commit and in CI.
- Third-party tokens (Rebase Jobs) are encrypted at rest and never returned by the API or written to logs.
- Every personal record is scoped by user; authorization is tested.
- Dependencies are monitored by Dependabot; code is scanned by CodeQL; images by Trivy.
