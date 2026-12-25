# Security policy

This package is a `dotnet new` template: it contains no code that runs on its own, only the project that `dotnet new worker-pro`
generates. A security issue here is a weakness in that generated project.

## Supported versions

| Version | Security fixes |
|---|---|
| 1.1.x (latest) | Yes |

A fix reaches only projects generated after it ships. Projects you already generated are your own code, so the release notes say
what to change by hand.

## Reporting a vulnerability

**Please don't open a public issue.** Report it privately through GitHub:
[Security → Report a vulnerability](https://github.com/dgrabowski-dev/worker-service-template/security/advisories/new).

Include the template version, the options you generated with, and what an attacker could do. I'll acknowledge the report
within 7 days, publish a fix and a GitHub security advisory, and credit you unless you'd rather not be named. This is a
one-person, spare-time project, so there's no bug bounty.

## In scope

- Insecure defaults in the generated project: the container image, the health endpoints, logging that could expose secrets or
  message contents, settings validation
- A package version in the generated project with a known vulnerability (Dependabot watches them weekly)

## Not in scope

- Your own handler and broker code, and how you expose the health port: the template binds it for probes inside your network,
  not for the internet.
- The documented at-least-once delivery: handlers must be idempotent.