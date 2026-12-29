# Threat model: package registry server

Scope: `src/Vela.Registry.Server` and the parts of `src/Vela.Packages` it uses (archive inspection, names, TUF). The gallery
**website is a separate repository and out of scope**; it owns HTML rendering, the password field, browser storage and
the public TLS certificate. The [ASVS table](../asvs-registry.md) has every requirement of levels 1 and 2.

## What it protects
- **Package integrity and immutability** — once published, a name+version maps to fixed bytes; a TUF-signed `targets.json`
  (online P-256 key on the server, root key offline) plus per-archive SHA-256 let clients detect any change by a mirror,
  proxy or disk tamperer. A server compromise cannot forge a new root.
- **Namespace ownership** — only an owner, or an API key scoped to the name, may publish versions, manage or transfer a
  package; reserved prefixes grant verified namespaces.
- **Account credentials** — password hashes (PBKDF2-HMAC-SHA512, 210k iterations), opaque session/API-key tokens (stored only
  as SHA-256), TOTP secrets (encrypted at rest).
- **Availability** — pre-body size check and Kestrel limits, a slow-body data-rate floor (RegistryApplication.cs:41-42),
  upload slots, per-account quotas, per-client rate limits, and bounded search/paging.

## Who can attack and from where
| Entry point | Trust boundary | Actor |
| --- | --- | --- |
| `/api/v1/auth/*`, `/api/v1/account/*` (cookie) | Internet → app; browser same-origin (Origin + `X-Vela-Request`) | Anonymous / registered user |
| `PUT /api/v2/package`, `/packages/*/listing`, `deprecation`, `owners` | API key (scope+pattern+expiry) or session | Publisher / package owner |
| `/api/v1/admin/*`, moderation & trust CLI | Admin session; local process on the data dir | Registry operator |
| `/v3/*` restore + TUF, `/packages/*/{download,icon}` | Internet → app (read only) | Any client, mirror, MITM |
| `X-Forwarded-For/-Proto` | Reverse proxy → app (trusted only from configured proxies) | Network peer around the proxy |

## Threats and controls
| Threat | STRIDE | Control (file:line) | Test | State |
| --- | --- | --- | --- | --- |
| Publish/manage another's package | E of P | owner/prefix checks in the write txn — PackageManager.cs:18-31, PackagePublisher.cs:254-263 | OnlyOwnersPublishAndManageAPackage | covered |
| IDOR on keys/invitations/owners | I/E of P | per-object + per-user checks — PackageManager.cs:18-23,141-157; RequestGuard.cs:137-171 | KeysOfOtherAccountsAreInvisible | covered |
| Forged admin / privilege via body | E of P | admin gate + typed DTOs ignore unknown fields — RequestGuard.cs:127-130, Contracts.cs:134-193 | ReportsReachAdministratorsWhoCanUnlist; ARequestCannotChooseWhatOnlyTheServerDecides | covered |
| Tampered package served to clients | T | TUF-signed targets + per-archive SHA-256 — TargetsPublisher.cs:49-52, VelaPackageArchiveInspector.cs:84-88 | ALockedArchiveIsNotReplacedByAnotherThatTheRegistrySigned | covered |
| Rollback / stale signed list | T/D | monotone (seconds) version + re-sign on start — TargetsPublisher.cs:27-32, RegistryApplication.cs:64 | VersionsKeepIncreasingAfterAnOldBackupIsRestored; ARestartSignsExpiredTargetsBeforeServingThem | covered |
| CSRF on cookie writes | S | Origin allow-list + custom header + SameSite=Strict — RequestGuard.cs:64,177-187,287 | CrossSiteWritesAreRejected | covered |
| Password / 2FA brute force | S | PBKDF2 + per-network/global throttle + rate limits — AccountService.cs:43, FailureThrottle.cs:8-40 | RepeatedFailuresBlockAnAccountForAWhile; TwoFactorCodesKeepTheStrictLimitFromEveryNetwork | covered |
| Somebody blocks the account of another person with wrong passwords | D | the block is for the name and one network, ten attempts. A block for every network needs a hundred from ten networks and lasts 15 minutes — FailureThrottle.cs:18-22 | RepeatedFailuresBlockAnAccountForAWhile | partial: with ten networks it is possible, and the open sessions and the API keys keep working |
| Zip slip / bomb / device names | T/D | path+count+size checks while reading — VelaDependencyArchive.cs:85-130,156-208,252; VelaPackageArchiveInspector.cs:241-276 | UnsafeArchivePathsAreRejected; ArchiveLimitsAreEnforcedWithoutExtracting | covered |
| Stored XSS via README/icon/archive | T | README as JSON text; icon PNG + CSP sandbox; archive octet-stream+filename; nosniff — RegistryEndpoints.cs:95-108,353-367; RegistryApplication.cs:155 | IconIsServedAsAnInertImage | covered |
| SQL / FTS5 injection, unbounded results | T/D | bound parameters, quoted FTS terms, clamped skip/take — RegistryDatabase.cs:213-216, SearchFilter.cs:122, RegistryEndpoints.cs:398-400 | HostileQueriesAreOnlyText | covered |
| Quota/name races between requests | T | checks inside BEGIN IMMEDIATE, serialized writer — RegistryDatabase.cs:14,70; PublishQuota.cs:25-58 | ParallelUploadsCannotPassALimitTogether; TwoPushesOfOneVersionHaveOneWinner | covered |
| Oversized / slow uploads | D | pre-body 413 + null-out, timeout, min data rate, slots — RegistryEndpoints.cs:296-306, RegistryApplication.cs:41-42, UploadSlots.cs:15 | OversizedUploadsAnswer413; AnUploadThatDoesNotFinishInTimeIsGivenUp | covered |
| Secrets leak in logs/errors/headers | I | generic errors, no Server/version header, secrets never logged — RegistryApplication.cs:40,51-58 | DeletedKeysStopWorkingAndSecretsAreNeverStoredOrLogged | covered |
| Guessable passwords | S | the most used ones of breaches and the words of the account are refused — AccountService.cs:407-435, CommonPasswords.cs | EveryWayToSetAPasswordRefusesACommonOne | covered (REG-04) |
| Break-in survives account recovery, also through a request in progress | E of P | reset and change end sessions and keys, and each write checks that its credentials are still valid — AccountService.cs:164-206,483-489; RequestGuard.cs:42-49,208-222 | AResetRefusesTheAccountChangesInProgress; ASignInWithThePreviousPasswordDoesNotOutliveTheChange | covered (REG-01) |
| Name confusion with `-`, `_` and `.` | S | a new name that differs only in its separators is refused, and a prefix covers all of them — SimilarNames.cs, PackageManager.cs:35-67 | ANewIdCannotDifferFromAnotherOnlyInItsSeparators; ReservedPrefixesAlsoCoverOtherSeparators | covered (REG-02) |
| A browser runs or embeds an answer | I/T | CSP, `nosniff`, `no-referrer`, and HSTS over HTTPS — RegistryApplication.cs:17,149-178 | EveryAnswerHasTheHeadersThatProtectBrowsers | covered (REG-03) |
| A stolen session lasts forever, or nobody sees it | S | 14 days without use, 30 in total, 50 for each account; list and end; a sign-in ends the one of the browser — RequestGuard.cs:67-73,108-110,194-223; AccountService.cs:357-383 | ASessionEndsThirtyDaysAfterTheSignInHoweverMuchItIsUsed; SessionsAreListedAndEndWithThePassword; ASignInEndsTheSessionThatTheRequestHad | covered (REG-05) |
| Somebody with an open session starts 2FA and keeps the owner out | S/E of P | needs the password, and ends the other sessions — AccountService.cs:235-292 | ChangingTwoFactorNeedsThePasswordAndEndsOtherSessions | covered (REG-06) |
| Recovery codes found from a copy of the database | I | 140 random bits. The codes of older versions have 50, and the guide says how to replace them — Secrets.cs:101 | TwoFactorSignInAcceptsEachCodeOnce; ARecoveryCodeOfAnOlderVersionStillWorksOnce | covered (REG-09) |
| A copied cookie still works after the person types the password | S | the session gets a new token — AccountService.cs:466 | TypingThePasswordGivesTheSessionANewToken | covered (REG-12) |
| Reports fill the database, or hide the real ones | D | one for each account and package, 50 for an account, 5,000 in total, 180 days. A new one takes the place of the oldest of the account that has the most — PackageManager.cs:10 | ReportsHaveALimitAndAnAge; ManyReportsOfOneAccountDoNotCloseTheDoorToTheOthers | covered (REG-13) |
| An old key of `protection`, or a root key that somebody else had, is needed for ever | I/T | a sign-in with a code encrypts the secret with the current key, and `renew-trust --new-root-key` replaces the root — AccountService.cs:590, RegistryTrustCommands.cs:37 | ASignInEncryptsTheSecretOfTheSecondFactorWithTheCurrentKey; ANewRootKeyIsTrustedThroughTheOldOneAndReplacesIt | covered (REG-15) |
| Somebody in the network of the proxy reads the passwords | I | the proxy can reach the server through HTTPS, and the guide says when it must — RegistryApplication.cs:46 | TheConnectionOfTheProxyCanUseHttps | covered (REG-16) |
| Nobody can tell what an attacker did, or many requests push it out of the log | R | one entry with its time for each sign-in, change and refused change, without secrets, and ten a minute at most for the requests over the limits — SecurityLog.cs | SignInsAreRecordedWithTheirAddress; EveryRefusedChangeIsRecordedWithoutWhatWasTyped; RequestsOverTheLimitAreCountedAndNotAllWritten; AnEventIsOneLineWhateverTheRequestContains; EachLineHasItsTime | covered (REG-11, REG-14) |

## Accepted limits
- The operator's reverse proxy has the public certificate (`docs/guides/run-registry.md`). The server listens without encryption unless the
  operator gives it a certificate, and trusts `X-Forwarded-*` only from the configured proxies (RegistryApplication.cs:71-75).
- Trust is in accounts, not package review: no malware scanning (E2); MFA is offered, not required (E3). The
  [exceptions](../asvs-registry.md#exceptions) of the ASVS table have the reasons.
- A name without separators, such as `acmehttpclient`, or with a typing error is a different name.
- Refused reads are not in the log, because an account could repeat them until the older events are lost.
- The data-protection key that encrypts TOTP secrets lives unencrypted in the data dir — protect the dir and its backups
  (`docs/registry-security.md`).
- With open registration, somebody with many accounts can use all the space: only `MaxTotalBytes`, `MaxSignedListBytes` and the 5,000 reports
  stop them (`docs/registry-security.md`).
- No external security review has been done.
