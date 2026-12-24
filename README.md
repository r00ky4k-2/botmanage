# Isolated SafeStaging review

This orphan review branch contains only the standalone staging prototype, the
safe verifier copied from botmanage main e7221293e5bec5127892806803859ac9276c2e22,
and synthetic tests. It has no legacy application, assets, launch code or network
client. It is intentionally not a mergeable application release.

## Test

On Windows with the .NET 8 SDK and a user-writable NTFS temporary directory:

```powershell
dotnet run --project SafeStaging.Tests -c Release
```

Tests generate an ephemeral P-256 key in memory, create inert ZIP data in a
unique temporary directory, verify with the temporary public key, and clean up.
The default verifier remains pinned to the public publisher from main; tests
confirm it rejects the temporary signer. No production private key is used.

## Boundaries

`StageInstaller.Initialize` explicitly provisions a new, dedicated user-owned
directory with a trusted initial version. Never call it automatically to
recover missing state. `Install` verifies the signed manifest and exact staged
archive bytes, applies bounded ZIP extraction, and atomically replaces a
current-user DPAPI-protected state file containing both the active directory
pointer and high-water version. Existing version directories are retained.
Failure before the state replacement leaves the previous version active.
No file is executed, downloaded, or installed into the existing application.

The root must be on a local filesystem supporting atomic File.Replace, owned
and controlled by the current user. Reparse points, traversal, special ZIP
entries, duplicate names and excessive expansion are rejected. The prototype
has fixed conservative size limits. Interrupted work can leave inactive
orphan directories; cleanup is not required for recovery.

DPAPI detects modification and binds state to the Windows user. It cannot
prevent replay of an older valid state blob by an attacker controlling that
user or restoring the whole machine. Stronger rollback resistance requires a
separate trusted monotonic authority or hardware-backed design. The code is
not a security boundary against a hostile process running as the same user;
filesystem checks have unavoidable race windows. Do not use privileged roots.

Production integration requires a reviewed supported release, a trusted
bootstrap and state recovery/rotation policy, owner approval, and a separate
security review. There is no automatic update or execution path here.
