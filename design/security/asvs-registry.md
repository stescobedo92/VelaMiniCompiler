# ASVS 5.0.0, levels 1 and 2, for the package registry

The [Application Security Verification Standard](https://github.com/OWASP/ASVS/tree/v5.0.0) of OWASP has 253 requirements
in levels 1 and 2. Version 5.0.0, of 30 May 2025, was the latest stable one on 28 December 2026. Each requirement has one row
here, with the state of the server and where to check it.

**What it covers:** `src/Vela.Registry.Server` and the parts of `src/Vela.Packages` that it uses. The web site of the
gallery is another repository. A requirement about pages or forms is `Not applicable` for that reason.

**How it was done:** by reading the code, running the tests and sending requests to a server on this computer. It is a
review of the project itself. Nobody outside the project has audited it.

**The lines** are those of commit `343e0d6`. To see one, open `https://github.com/stescobedo92/VelaMiniCompiler/blob/343e0d6/`
and the path of the file. The files without a path are in `src/Vela.Registry.Server` or `src/Vela.Packages`, the tests in
`tests/Vela.Registry.Server.Tests` and the pages in `docs` and `docs/guides`.

| State | Meaning |
| --- | --- |
| Pass | The code does it. The evidence has the file and the test, or says that there is no test |
| Operator | It depends on who installs the server. The evidence has the page that says what to do |
| Exception | It is not done, or not completely. [Exceptions](#exceptions) has the reason and what reduces the risk |
| Not applicable | The registry does not have what the requirement is about |

## V1 Encoding and Sanitization

| Requirement | Topic | State | Evidence |
| --- | --- | --- | --- |
| v5.0.0-1.1.1 | Input decoded once into canonical form | Pass | ASP.NET Core routing/JSON decode once; names/versions re-validated not re-decoded, PackagePublisher.cs:136-144. no test |
| v5.0.0-1.1.2 | Output encoding at the interpreter | Pass | SQLite bound parameters RegistryDatabase.cs:213-223; JSON via source-gen serializer Contracts.cs:219. CatalogTests.HostileQueriesAreOnlyText |
| v5.0.0-1.2.1 | HTML/header output encoding | Not applicable | API emits only JSON and octet-stream; the names of files in headers are 5.4.1 and 5.4.2. |
| v5.0.0-1.2.2 | URL building encodes untrusted data | Pass | Download/project URLs built from validated names+PublicUrl, Contracts PackageVersion DownloadUrl PackageCatalog.cs:278; names validated VelaPackageName.cs:22. no test |
| v5.0.0-1.2.3 | JSON output encoding | Pass | System.Text.Json source-generated serialization, RegistryApplication.cs:50, Contracts.cs:219-252. EndToEndTests |
| v5.0.0-1.2.4 | Parameterized database queries | Pass | All SQL uses bound $parameters, RegistryDatabase.cs:213-223; no concatenated values. CatalogTests.HostileQueriesAreOnlyText |
| v5.0.0-1.2.5 | OS command injection | Not applicable | The registry starts no OS processes; Registry has no such surface (ASP.NET Core minimal API, cookie+opaque-key auth, SQLite, TUF). |
| v5.0.0-1.2.6 | LDAP injection | Not applicable | No LDAP; Registry has no such surface (ASP.NET Core minimal API, cookie+opaque-key auth, SQLite, TUF). |
| v5.0.0-1.2.7 | XPath injection | Not applicable | No XML/XPath; Registry has no such surface (ASP.NET Core minimal API, cookie+opaque-key auth, SQLite, TUF). |
| v5.0.0-1.2.8 | LaTeX injection | Not applicable | No LaTeX processing; Registry has no such surface (ASP.NET Core minimal API, cookie+opaque-key auth, SQLite, TUF). |
| v5.0.0-1.2.9 | Regex metacharacters escaped | Pass | FTS5 query terms quoted so no operator is reachable, SearchFilter.cs:122; no user-supplied regex. CatalogTests.HostileQueriesAreOnlyText |
| v5.0.0-1.3.1 | Sanitize WYSIWYG HTML | Not applicable | README stored and returned as raw text PackageCatalog.cs:267; HTML rendering is the out-of-scope gallery website. |
| v5.0.0-1.3.2 | Avoid eval/dynamic code | Pass | No eval or dynamic code; AOT-incompatible reflection not used. no test |
| v5.0.0-1.3.3 | Sanitize data for dangerous contexts | Pass | Lengths/char-sets enforced AccountService.cs:389-400, VelaPackageMetadata.cs:88-124. PublicationTests.InvalidManifestsAreRejected |
| v5.0.0-1.3.4 | Validate/sanitize user SVG | Not applicable | No SVG is accepted or served; icons are PNG-validated VelaPackageArchiveInspector.cs:280-329; the website owns any SVG. |
| v5.0.0-1.3.5 | Sanitize markdown/CSS templates | Not applicable | README returned as text, not rendered; markdown/CSS rendering is the out-of-scope website. |
| v5.0.0-1.3.6 | SSRF protection | Pass | Server makes no outbound request from user input; dependency sources must equal this registry PackagePublisher.cs:154-156. no test |
| v5.0.0-1.3.7 | Template injection | Not applicable | No server-side templating engine; Registry has no such surface (ASP.NET Core minimal API, cookie+opaque-key auth, SQLite, TUF). |
| v5.0.0-1.3.8 | JNDI injection | Not applicable | No Java/JNDI; Registry has no such surface (ASP.NET Core minimal API, cookie+opaque-key auth, SQLite, TUF). |
| v5.0.0-1.3.9 | memcache injection | Not applicable | No memcache; Registry has no such surface (ASP.NET Core minimal API, cookie+opaque-key auth, SQLite, TUF). |
| v5.0.0-1.3.10 | Format-string safety | Pass | All format strings are constants; user text passed as arguments only. no test |
| v5.0.0-1.3.11 | SMTP/IMAP injection | Not applicable | Server sends no mail (registration confirmation unsupported, registry-security.md). Registry has no such surface (ASP.NET Core minimal API, cookie+opaque-key auth, SQLite, TUF). |
| v5.0.0-1.4.1 | Memory-safe strings/copies | Pass | Managed C#; the one hand-written parser bounds its reads VelaPackageArchiveInspector.cs:296-329. no test |
| v5.0.0-1.4.2 | Prevent integer overflow | Pass | Signed-list version counts seconds, fits 32-bit until 2088, kept monotonic TargetsPublisher.cs:27-32. SignedMetadataTests.VersionsKeepIncreasingAfterAnOldBackupIsRestored |
| v5.0.0-1.4.3 | Dangling pointers / use-after-free | Not applicable | Garbage-collected managed runtime, no manual memory. Registry has no such surface (ASP.NET Core minimal API, cookie+opaque-key auth, SQLite, TUF). |
| v5.0.0-1.5.1 | XXE restrictive XML parser | Not applicable | No XML parsing; archives are ZIP, metadata is JSON. Registry has no such surface (ASP.NET Core minimal API, cookie+opaque-key auth, SQLite, TUF). |
| v5.0.0-1.5.2 | Safe deserialization of untrusted data | Pass | JSON only, source-generated typed contracts, no polymorphic type names Contracts.cs:219; TUF rejects duplicate members TufVerifier.cs:20. SignedMetadataTests |

## V2 Validation and Business Logic

| Requirement | Topic | State | Evidence |
| --- | --- | --- | --- |
| v5.0.0-2.1.1 | Documented input validation rules | Pass | Id/version/manifest rules documented registry-security.md#publish-an-immutable-version; field limits VelaPackageMetadata.cs. PublicationTests.InvalidManifestsAreRejected |
| v5.0.0-2.1.2 | Contextual consistency of combined fields | Pass | The name and the version of vela.toml and vpkg.json must agree, registry-security.md#publish-an-immutable-version. PublicationTests.InvalidManifestsAreRejected |
| v5.0.0-2.1.3 | Documented business-logic limits | Pass | Quota/limit table documented registry-security.md#quotas; enforced PublishQuota.cs:25-58. QuotaTests.AnAccountHasDailyLimitsThatResetAtMidnight |
| v5.0.0-2.2.1 | Allow-list input validation | Pass | Allow lists for names and versions VelaPackageName.cs:22-39, user names AccountService.cs:402-405, emails AccountService.cs:73-76 and the patterns of keys AccountService.cs:311-315. AccountTests.RegistrationValidatesItsFields, PublicationTests.InvalidManifestsAreRejected |
| v5.0.0-2.2.2 | Validation at a trusted service layer | Pass | All validation in the server services, not the client. PublicationTests.InvalidManifestsAreRejected |
| v5.0.0-2.2.3 | Reasonable combinations of related items | Pass | vela.toml and vpkg.json must agree on name/version VelaPackageArchiveInspector.cs:149-153. PublicationTests.InvalidManifestsAreRejected |
| v5.0.0-2.3.1 | Sequential multi-step flow order | Pass | Two-factor enable requires setup first AccountService.cs:238-241; invitation before ownership. AccountTests.TwoFactorSignInAcceptsEachCodeOnce, PackageManagementTests.OwnershipNeedsAnAcceptedInvitation |
| v5.0.0-2.3.2 | Business-logic limits enforced | Pass | Daily/total quotas enforced in the publish transaction PublishQuota.cs:25-58. QuotaTests.AnAccountHasDailyLimitsThatResetAtMidnight |
| v5.0.0-2.3.3 | Business operations are transactional | Pass | Publish/remove/sign in one SQLite transaction RegistryDatabase.cs:62-86, TargetsPublisher.cs:68-82. SignedMetadataTests.ConcurrentPushesOfDifferentPackagesKeepTheMetadataValid |
| v5.0.0-2.3.4 | Locking for limited resources | Pass | Quota+owner checks inside BEGIN IMMEDIATE; name first-come decided in-transaction PackagePublisher.cs:293-308. QuotaTests.ParallelUploadsCannotPassALimitTogether |
| v5.0.0-2.4.1 | Anti-automation on costly functions | Pass | Per-client rate limits + upload slots + failure throttle RegistryApplication.cs:126-146, UploadSlots.cs:15, FailureThrottle.cs:8-40. AccountTests.RateLimitsAnswer429WithRetryAfterAndSeparateClients, PublicationTests.ConcurrentUploadsAreLimited |

## V3 Web Frontend Security

| Requirement | Topic | State | Evidence |
| --- | --- | --- | --- |
| v5.0.0-3.2.1 | No wrong-context rendering of resources | Pass | Archive served application/octet-stream as a download RegistryEndpoints.cs:353-367; icon image/png + CSP default-src none; sandbox RegistryEndpoints.cs:104; nosniff global RegistryApplication.cs:155. PublicationTests.IconIsServedAsAnInertImage |
| v5.0.0-3.2.2 | Text rendered safely, not as HTML | Not applicable | Metadata and README returned as JSON text; DOM rendering is the out-of-scope gallery website. |
| v5.0.0-3.3.1 | Cookie Secure / prefix | Pass | __Host- session cookie, Secure+Path=/ RequestGuard.cs:76,286. AccountTests.CredentialsNeedHttpsAndForwardedHeadersCountOnlyFromTheProxy |
| v5.0.0-3.3.2 | Cookie SameSite set | Pass | SameSite=Strict RequestGuard.cs:287. AccountTests.CredentialsNeedHttpsAndForwardedHeadersCountOnlyFromTheProxy |
| v5.0.0-3.3.3 | __Host- cookie prefix | Pass | Cookie name `__Host-vela-session` over HTTPS RequestGuard.cs:76. AccountTests.CredentialsNeedHttpsAndForwardedHeadersCountOnlyFromTheProxy |
| v5.0.0-3.3.4 | Session cookie HttpOnly | Pass | `HttpOnly`, and the token is only in `Set-Cookie` RequestGuard.cs:286-287. AccountTests.CredentialsNeedHttpsAndForwardedHeadersCountOnlyFromTheProxy |
| v5.0.0-3.4.1 | HSTS header | Exception | Sent over HTTPS with `max-age=31536000` RegistryApplication.cs:167-171. It leaves out `includeSubDomains`, see E1. PublicationTests.EveryAnswerHasTheHeadersThatProtectBrowsers |
| v5.0.0-3.4.2 | CORS Access-Control-Allow-Origin fixed | Pass | No CORS headers emitted; cross-origin writes refused by origin+header check RequestGuard.cs:177-184. AccountTests.CrossSiteWritesAreRejected |
| v5.0.0-3.4.3 | Content-Security-Policy global policy | Pass | Every answer has `default-src 'none'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'` RegistryApplication.cs:17,157-160. PublicationTests.EveryAnswerHasTheHeadersThatProtectBrowsers |
| v5.0.0-3.4.4 | X-Content-Type-Options nosniff | Pass | Set on every response RegistryApplication.cs:155. PublicationTests.EveryAnswerHasTheHeadersThatProtectBrowsers |
| v5.0.0-3.4.5 | Referrer-Policy | Pass | `no-referrer` on every response RegistryApplication.cs:156. PublicationTests.EveryAnswerHasTheHeadersThatProtectBrowsers |
| v5.0.0-3.4.6 | frame-ancestors CSP | Pass | `frame-ancestors 'none'` on every response RegistryApplication.cs:17,157-160. PublicationTests.EveryAnswerHasTheHeadersThatProtectBrowsers |
| v5.0.0-3.5.1 | Anti-forgery for sensitive functions | Pass | Cookie writes require site Origin + X-Vela-Request header RequestGuard.cs:177-184. AccountTests.CrossSiteWritesAreRejected |
| v5.0.0-3.5.2 | No preflight-bypass of sensitive functions | Pass | Content-Type application/json + custom header required; simple requests rejected (text/plain gets 415). AccountTests.CrossSiteWritesAreRejected |
| v5.0.0-3.5.3 | Unsafe methods for state change | Pass | State changes use POST/PUT/DELETE; GET/HEAD are reads RegistryEndpoints.cs. tried on the running server, no test |
| v5.0.0-3.5.4 | Separate hostnames per app | Operator | The site and the API are one application and share the origin on purpose: the cookie has the prefix `__Host-` and `SameSite=Strict`, and a change must come from that origin RequestGuard.cs:180. The operator must not serve anything else under that name, registry-security.md#account-risks. AccountTests.CrossSiteWritesAreRejected |
| v5.0.0-3.5.5 | postMessage origin checks | Not applicable | No browser postMessage; server-side API. Registry has no such surface (ASP.NET Core minimal API, cookie+opaque-key auth, SQLite, TUF). |
| v5.0.0-3.7.1 | Supported client technologies | Not applicable | No client-side app shipped by the registry (website is separate repo). |
| v5.0.0-3.7.2 | Safe automatic redirects | Pass | The server issues no user redirects; client does not follow redirects on push (registry-security.md). no test |

## V4 API and Web Service

| Requirement | Topic | State | Evidence |
| --- | --- | --- | --- |
| v5.0.0-4.1.1 | Content-Type with charset | Pass | JSON answers are `application/json; charset=utf-8`. The errors are `application/problem+json` and the signed files `application/json`, both without the parameter: neither type defines it, and RFC 8259 says that JSON is always UTF-8. tried on the running server, no test |
| v5.0.0-4.1.2 | Only user endpoints auto-redirect HTTP->HTTPS | Pass | No transparent HTTP->HTTPS redirect; credentials simply refused over HTTP RequestGuard.cs:277-283. AccountTests.CredentialsNeedHttpsAndForwardedHeadersCountOnlyFromTheProxy |
| v5.0.0-4.1.3 | Intermediary headers not client-overridable | Pass | X-Forwarded-* trusted only from configured proxies RegistryApplication.cs:68-79; ClientNetwork from connection. AccountTests.CredentialsNeedHttpsAndForwardedHeadersCountOnlyFromTheProxy |
| v5.0.0-4.2.1 | HTTP request smuggling boundaries | Operator | Kestrel enforces request framing; the operator reverse proxy must too run-registry.md#server. no test |
| v5.0.0-4.3.1 | GraphQL/data-layer DoS | Not applicable | No GraphQL in the registry (separate runtime, out of scope); search is bounded SearchFilter.cs:8,139. |
| v5.0.0-4.3.2 | GraphQL introspection off | Not applicable | No GraphQL endpoint in the registry. |
| v5.0.0-4.4.1 | WSS for WebSockets | Not applicable | The registry exposes no WebSocket. Registry has no such surface (ASP.NET Core minimal API, cookie+opaque-key auth, SQLite, TUF). |
| v5.0.0-4.4.2 | WebSocket Origin check | Not applicable | No WebSocket. Registry has no such surface (ASP.NET Core minimal API, cookie+opaque-key auth, SQLite, TUF). |
| v5.0.0-4.4.3 | WebSocket session tokens | Not applicable | No WebSocket. Registry has no such surface (ASP.NET Core minimal API, cookie+opaque-key auth, SQLite, TUF). |
| v5.0.0-4.4.4 | WebSocket token from HTTPS session | Not applicable | No WebSocket. Registry has no such surface (ASP.NET Core minimal API, cookie+opaque-key auth, SQLite, TUF). |

## V5 File Handling

| Requirement | Topic | State | Evidence |
| --- | --- | --- | --- |
| v5.0.0-5.1.1 | Documented upload types/size/safety | Pass | Archive/icon/readme types, 32 MiB compressed, 256 MiB expanded documented registry-security.md#configuration,#publish-an-immutable-version. PublicationTests.ArchiveLimitsAreEnforcedWithoutExtracting |
| v5.0.0-5.2.1 | Reject files too large to process | Pass | Content-Length checked before the body is read, 413 + body null-out RegistryEndpoints.cs:296-306; Kestrel MaxRequestBodySize RegistryApplication.cs:41. PublicationTests.OversizedUploadsAnswer413 |
| v5.0.0-5.2.2 | File content matches extension | Exception | The archive must be a real ZIP, its two manifests must be valid and its icon must be a PNG. The type of the other files is not checked, see E6. PublicationTests.IconIsServedAsAnInertImage |
| v5.0.0-5.2.3 | Compressed-file size/count limits | Pass | Expanded bytes and entry count checked while reading VelaDependencyArchive.cs:156-208; inspector VelaPackageArchiveInspector.cs:241-276. PublicationTests.ArchiveLimitsAreEnforcedWithoutExtracting |
| v5.0.0-5.3.1 | Uploaded files not executed | Pass | Stored under the data dir, served only as octet-stream/png, never executed RegistryEndpoints.cs:95-109,353-367. PublicationTests.IconIsServedAsAnInertImage |
| v5.0.0-5.3.2 | Safe file paths from trusted data | Pass | Paths built from the validated name/version PackagePublisher.cs:56; zip entries path-checked VelaDependencyArchive.cs:85-130,252. PublicationTests.UnsafeArchivePathsAreRejected |
| v5.0.0-5.4.1 | Validated filename and Content-Disposition | Pass | Download filename built from the validated name/version, sent as an octet-stream attachment RegistryEndpoints.cs:353-367. PublicationTests.PublishedArchiveIsReadableEverywhereAndImmutable |
| v5.0.0-5.4.2 | Served file names encoded (RFC6266) | Pass | Results.File emits filename*=UTF-8; names are ASCII-validated. tried on the running server, no test |
| v5.0.0-5.4.3 | Antivirus scan of untrusted files | Exception | The registry does not scan packages, see E2. It says that trusting it means trusting its accounts, registry-security.md#trust-model |

## V6 Authentication

| Requirement | Topic | State | Evidence |
| --- | --- | --- | --- |
| v5.0.0-6.1.1 | Documented anti-bruteforce controls | Pass | Lockout/throttle documented registry-security.md#accounts; implemented FailureThrottle.cs:8-40. AccountTests.RepeatedFailuresBlockAnAccountForAWhile |
| v5.0.0-6.1.2 | Documented context-specific banned words | Pass | The handle, the email address, the name of the registry, `vela`, `registry` and `package(s)` are documented in registry-security.md#accounts. AccountTests.RegistrationValidatesItsFields |
| v5.0.0-6.1.3 | Documented multiple auth pathways | Pass | Two pathways (session cookie, API key) are documented registry-security.md#accounts and consistent RequestGuard.cs. no test |
| v5.0.0-6.2.1 | Minimum password length | Pass | Minimum 10 characters AccountService.cs:19,407-417. AccountTests.RegistrationValidatesItsFields |
| v5.0.0-6.2.2 | Users can change password | Pass | PUT /account/password AccountService.cs:164-182. AccountTests.ChangingThePasswordEndsOtherSessions |
| v5.0.0-6.2.3 | Change requires current+new password | Pass | ChangePasswordAsync verifies the current password, then sets the new one AccountService.cs:164-182. AccountTests.ChangingThePasswordEndsOtherSessions |
| v5.0.0-6.2.4 | Block top-3000 common passwords | Pass | Refuses the passwords of the list of the 100,000 most used in breaches that the other rules accept, about 8,900 CommonPasswords.cs, AccountService.cs:407-424. AccountTests.EveryWayToSetAPasswordRefusesACommonOne |
| v5.0.0-6.2.5 | No composition rules | Pass | Length, at least five different characters and the common list; no rule about classes of characters AccountService.cs:407-424. AccountTests.RegistrationValidatesItsFields |
| v5.0.0-6.2.6 | Password field masking | Not applicable | The password input field belongs to the out-of-scope gallery website form. |
| v5.0.0-6.2.7 | Allow paste/password managers | Pass | API accepts any password string; no paste restriction. no test |
| v5.0.0-6.2.8 | Verify password as received | Pass | Password verified verbatim (<=256 chars) AccountService.cs:518-519; no case/trim change. AccountTests.RegistrationValidatesItsFields |
| v5.0.0-6.2.9 | Allow >=64 character passwords | Pass | Maximum 256 characters AccountService.cs:20. tried on the running server, no test |
| v5.0.0-6.2.10 | No periodic rotation required | Pass | No password-expiry mechanism exists. no test |
| v5.0.0-6.2.11 | Use banned-word list | Pass | The words of 6.1.2 do not count towards the length or the different characters AccountService.cs:407-435. AccountTests.RegistrationValidatesItsFields |
| v5.0.0-6.2.12 | Check against breached passwords | Pass | The list comes from breaches: it is the one that the NCSC and Have I Been Pwned published, eng/registry/common-passwords.mjs. It is not the complete set of breached passwords. AccountTests.EveryWayToSetAPasswordRefusesACommonOne |
| v5.0.0-6.3.1 | Anti-bruteforce implemented | Pass | FailureThrottle per network and global + request rate limits FailureThrottle.cs, RegistryApplication.cs:126. AccountTests.RepeatedFailuresBlockAnAccountForAWhile |
| v5.0.0-6.3.2 | No default accounts | Pass | No seeded accounts; first admin created explicitly RegistryCommands.cs:49-55. AdministrationTests |
| v5.0.0-6.3.3 | MFA to access the application | Exception | Two-factor authentication exists and is optional AccountService.cs:211-274, see E3. AccountTests.TwoFactorSignInAcceptsEachCodeOnce |
| v5.0.0-6.3.4 | No undocumented auth pathways | Pass | Only the cookie and the API key, both in RequestGuard.cs:79-182. tried on the running server, no test |
| v5.0.0-6.4.1 | System-generated initial passwords | Not applicable | No system-generated passwords/activation codes; admin/reset passwords are chosen by the operator RegistryCommands.cs:228-237. |
| v5.0.0-6.4.2 | No password hints / secret questions | Pass | None implemented. no test |
| v5.0.0-6.4.3 | Secure forgotten-password reset | Operator | No self-service email reset (registry-security.md); reset is an operator CLI reset-password RegistryCommands.cs:56. AdministrationTests.ResetPasswordEndsSessionsAndKeysAndCanRemoveTwoFactor |
| v5.0.0-6.4.4 | Re-proof identity on lost MFA | Operator | registry-security.md#account-risks says how to check who asks, and `reset-password --disable-two-factor` then removes the factor run-registry.md#commands. AdministrationTests.ResetPasswordEndsSessionsAndKeysAndCanRemoveTwoFactor |
| v5.0.0-6.5.1 | One-time use of codes/TOTP | Pass | The step of a code only grows and a recovery code is deleted when used AccountService.cs:543-592, Secrets.cs:36-59. AccountTests.TwoFactorSignInAcceptsEachCodeOnce |
| v5.0.0-6.5.2 | Hash low-entropy lookup secrets with salt | Pass | A recovery code has 140 random bits, more than the 112 that allow a plain hash Secrets.cs:101. The codes of older versions have 50 until the account starts two-factor authentication again, registry-security.md#cryptography. AccountTests.TwoFactorSignInAcceptsEachCodeOnce, AccountTests.ARecoveryCodeOfAnOlderVersionStillWorksOnce |
| v5.0.0-6.5.3 | CSPRNG for codes/seeds | Pass | RandomNumberGenerator for the secret and the recovery codes AccountService.cs:213, Secrets.cs:101. AccountTests.TwoFactorSignInAcceptsEachCodeOnce |
| v5.0.0-6.5.4 | >=20 bits entropy for codes | Pass | 140 bits for a recovery code Secrets.cs:101, 50 for one of an older version and 20 for a six-digit code. AccountTests.TwoFactorSignInAcceptsEachCodeOnce |
| v5.0.0-6.5.5 | TOTP max lifetime 30 s | Exception | A code works in its step of 30 seconds and in the ones before and after Secrets.cs:47-59, see E4. AccountTests.OneTimeCodesMatchTheSpecification |
| v5.0.0-6.6.1 | PSTN/SMS OTP conditions | Not applicable | No SMS/phone OTP; TOTP only. |
| v5.0.0-6.6.2 | OOB code bound to its request | Pass | The code is checked against the account in the same sign-in AccountService.cs:105-133. AccountTests.TwoFactorSignInAcceptsEachCodeOnce |
| v5.0.0-6.6.3 | Rate-limit OOB codes | Pass | Strict per-account code throttle FailureThrottle Code counter AccountService.cs:543-546. AccountTests.TwoFactorCodesKeepTheStrictLimitFromEveryNetwork |
| v5.0.0-6.8.1 | Multiple IdP spoofing | Not applicable | No external identity providers. |
| v5.0.0-6.8.2 | Validate assertion signatures | Not applicable | No SAML/JWT auth assertions (sessions are opaque cookies). |
| v5.0.0-6.8.3 | SAML assertion single-use | Not applicable | No SAML or federated assertions are processed by the registry. |
| v5.0.0-6.8.4 | IdP auth strength claims | Not applicable | No external IdP. |

## V7 Session Management

| Requirement | Topic | State | Evidence |
| --- | --- | --- | --- |
| v5.0.0-7.1.1 | Documented session timeouts | Pass | 14 days without use and 30 days in total, registry-security.md#accounts; RequestGuard.cs:70-73,108-110. AccountTests.SessionsSlideWhileUsedAndExpireWhenIdle |
| v5.0.0-7.1.2 | Documented concurrent-session policy | Pass | 50 sessions for each account, and one more ends the oldest, registry-security.md#accounts; RequestGuard.cs:67,204. AccountTests.OneSessionTooManyEndsTheOldest |
| v5.0.0-7.1.3 | Federated session coordination | Not applicable | No federation/SSO. |
| v5.0.0-7.2.1 | Backend session verification | Pass | Sessions checked against the database RequestGuard.cs:94-105. AccountTests.EveryAccountRouteNeedsASession |
| v5.0.0-7.2.2 | Dynamic tokens, not static secrets | Pass | A random token for each sign-in RequestGuard.cs:194-223, Secrets.cs:16. AccountTests.RegistrationSignsInAndSessionsEnd |
| v5.0.0-7.2.3 | Unique CSPRNG >=128-bit tokens | Pass | 256-bit random tokens Secrets.cs:13-16; stored as SHA-256. AccountTests.RegistrationSignsInAndSessionsEnd |
| v5.0.0-7.2.4 | New token on auth, terminate current | Pass | A sign-in creates a new token and ends the session that the request had RequestGuard.cs:194-223. Typing the password again and changing the credentials also give a new one AccountService.cs:466. AccountTests.ASignInEndsTheSessionThatTheRequestHad, AccountTests.TypingThePasswordGivesTheSessionANewToken |
| v5.0.0-7.3.1 | Inactivity timeout | Pass | 14 days without use RequestGuard.cs:70,108-110. AccountTests.SessionsSlideWhileUsedAndExpireWhenIdle |
| v5.0.0-7.3.2 | Absolute maximum session lifetime | Pass | 30 days after the sign-in RequestGuard.cs:73,108-110. AccountTests.ASessionEndsThirtyDaysAfterTheSignInHoweverMuchItIsUsed |
| v5.0.0-7.4.1 | Session unusable after termination | Pass | Signing out deletes the row, and a request needs one that has not expired RequestGuard.cs:93-104,230-249. AccountTests.RegistrationSignsInAndSessionsEnd |
| v5.0.0-7.4.2 | Terminate sessions on account disable | Pass | disable-account deletes sessions+keys and sets disabled_at PackageRemover.cs:177-185; lookups require disabled_at IS NULL. RemovalTests.ADisabledAccountLosesItsAccessAndItsVersions |
| v5.0.0-7.4.3 | Terminate other sessions after factor change | Pass | A change of the password or of two-factor authentication ends the other sessions AccountService.cs:173,253,290,483-489. AccountTests.ChangingThePasswordEndsOtherSessions, AccountTests.ChangingTwoFactorNeedsThePasswordAndEndsOtherSessions |
| v5.0.0-7.4.4 | Visible logout on authenticated pages | Not applicable | Logout is POST /api/v1/auth/logout; the page UI is the out-of-scope website. |
| v5.0.0-7.4.5 | Admin can terminate user sessions | Pass | disable-account and reset-password delete the user sessions in-transaction AccountService.cs:198, PackageRemover.cs:180-181. AdministrationTests.ResetPasswordEndsSessionsAndKeysAndCanRemoveTwoFactor |
| v5.0.0-7.5.1 | Full re-auth before sensitive attribute change | Pass | Two-factor authentication needs the password, or a sign-in in the last ten minutes, to start, and the password and a code to stop AccountService.cs:243,278-292. The email address cannot change, and the profile only has public text. AccountTests.ChangingTwoFactorNeedsThePasswordAndEndsOtherSessions |
| v5.0.0-7.5.2 | View and terminate active sessions | Pass | GET /account/sessions and POST /account/sessions/ID/end, with the password after ten minutes AccountService.cs:357-383. AccountTests.SessionsAreListedAndEndWithThePassword |
| v5.0.0-7.6.1 | RP/IdP session coordination | Not applicable | No federation. |
| v5.0.0-7.6.2 | Session creation needs user action | Pass | Only registration and sign-in create a session RegistryEndpoints.cs:116-131. AccountTests.RegistrationSignsInAndSessionsEnd |

## V8 Authorization

| Requirement | Topic | State | Evidence |
| --- | --- | --- | --- |
| v5.0.0-8.1.1 | Documented authorization rules | Pass | Owner/admin/key-scope rules documented registry-security.md#configure-publication,#accounts; enforced PackageManager.cs:18-23, RequestGuard.cs:127-130. PackageManagementTests.OnlyOwnersPublishAndManageAPackage |
| v5.0.0-8.1.2 | Field-level access rules | Pass | Who reads each kind of data registry-security.md#stored-data, and what each scope of a key can change registry-security.md#configure-publication; enforced RequestGuard.cs:51-55,127-130. PublicationTests.KeyScopesPatternAndExpiryAreEnforced, AccountTests.ARequestCannotChooseWhatOnlyTheServerDecides |
| v5.0.0-8.2.1 | Function-level access control | Pass | Admin routes require admin, owner routes require owner RequestGuard.cs:127-130, PackageManager.cs:18-33. AdministrationTests |
| v5.0.0-8.2.2 | Object-level access (no IDOR/BOLA) | Pass | Ownership/invitation/key checks per object inside the transaction PackageManager.cs:18-23,137-193. PackageManagementTests.OnlyOwnersPublishAndManageAPackage |
| v5.0.0-8.2.3 | Field-level access (no BOPLA) | Pass | Mass assignment blocked: isAdmin/userId ignored, typed records Contracts.cs:134-193. AccountTests.ARequestCannotChooseWhatOnlyTheServerDecides |
| v5.0.0-8.3.1 | Authorization at trusted layer | Pass | All checks server-side in services, none client-trusted RequestGuard.cs, PackageManager.cs. tried on the running server, no test |
| v5.0.0-8.4.1 | Cross-tenant controls | Pass | Per-account ownership rows isolate publishers PackageManager.cs:18-23. PackageManagementTests.OnlyOwnersPublishAndManageAPackage |

## V9 Self-contained Tokens

| Requirement | Topic | State | Evidence |
| --- | --- | --- | --- |
| v5.0.0-9.1.1 | Validate token signature | Not applicable | Sessions and API keys are opaque random strings stored hashed, not self-contained tokens; RequestGuard.cs:137-154, Secrets.cs:25. |
| v5.0.0-9.1.2 | Algorithm allow-list | Not applicable | Sessions and API keys are opaque random strings stored hashed, not self-contained tokens; no JWT/JWS. |
| v5.0.0-9.1.3 | Trusted key source for tokens | Not applicable | Sessions and API keys are opaque random strings stored hashed, not self-contained tokens; no external key sources. |
| v5.0.0-9.2.1 | Token validity window honored | Pass | API keys and sessions carry expires_at checked on every request RequestGuard.cs:97,156. AccountTests.SessionsSlideWhileUsedAndExpireWhenIdle |
| v5.0.0-9.2.2 | Token type/purpose check | Not applicable | Sessions and API keys are opaque random strings stored hashed, not self-contained tokens; sessions and keys are distinct columns, not typed tokens. |
| v5.0.0-9.2.3 | Token audience check | Not applicable | Sessions and API keys are opaque random strings stored hashed, not self-contained tokens; single service, no audience claim. |
| v5.0.0-9.2.4 | Audience restriction per key | Not applicable | Sessions and API keys are opaque random strings stored hashed, not self-contained tokens; no shared issuer. |

## V10 OAuth and OIDC

| Requirement | Topic | State | Evidence |
| --- | --- | --- | --- |
| v5.0.0-10.1.1 | OAuth/OIDC requirement | Not applicable | The registry is not an OAuth/OIDC authorization server or client. |
| v5.0.0-10.1.2 | OAuth/OIDC requirement | Not applicable | The registry is not an OAuth/OIDC authorization server or client. |
| v5.0.0-10.2.1 | OAuth/OIDC requirement | Not applicable | The registry is not an OAuth/OIDC authorization server or client. |
| v5.0.0-10.2.2 | OAuth/OIDC requirement | Not applicable | The registry is not an OAuth/OIDC authorization server or client. |
| v5.0.0-10.3.1 | OAuth/OIDC requirement | Not applicable | The registry is not an OAuth/OIDC authorization server or client. |
| v5.0.0-10.3.2 | OAuth/OIDC requirement | Not applicable | The registry is not an OAuth/OIDC authorization server or client. |
| v5.0.0-10.3.3 | OAuth/OIDC requirement | Not applicable | The registry is not an OAuth/OIDC authorization server or client. |
| v5.0.0-10.3.4 | OAuth/OIDC requirement | Not applicable | The registry is not an OAuth/OIDC authorization server or client. |
| v5.0.0-10.4.1 | OAuth/OIDC requirement | Not applicable | The registry is not an OAuth/OIDC authorization server or client. |
| v5.0.0-10.4.2 | OAuth/OIDC requirement | Not applicable | The registry is not an OAuth/OIDC authorization server or client. |
| v5.0.0-10.4.3 | OAuth/OIDC requirement | Not applicable | The registry is not an OAuth/OIDC authorization server or client. |
| v5.0.0-10.4.4 | OAuth/OIDC requirement | Not applicable | The registry is not an OAuth/OIDC authorization server or client. |
| v5.0.0-10.4.5 | OAuth/OIDC requirement | Not applicable | The registry is not an OAuth/OIDC authorization server or client. |
| v5.0.0-10.4.6 | OAuth/OIDC requirement | Not applicable | The registry is not an OAuth/OIDC authorization server or client. |
| v5.0.0-10.4.7 | OAuth/OIDC requirement | Not applicable | The registry is not an OAuth/OIDC authorization server or client. |
| v5.0.0-10.4.8 | OAuth/OIDC requirement | Not applicable | The registry is not an OAuth/OIDC authorization server or client. |
| v5.0.0-10.4.9 | OAuth/OIDC requirement | Not applicable | The registry is not an OAuth/OIDC authorization server or client. |
| v5.0.0-10.4.10 | OAuth/OIDC requirement | Not applicable | The registry is not an OAuth/OIDC authorization server or client. |
| v5.0.0-10.4.11 | OAuth/OIDC requirement | Not applicable | The registry is not an OAuth/OIDC authorization server or client. |
| v5.0.0-10.5.1 | OAuth/OIDC requirement | Not applicable | The registry is not an OAuth/OIDC authorization server or client. |
| v5.0.0-10.5.2 | OAuth/OIDC requirement | Not applicable | The registry is not an OAuth/OIDC authorization server or client. |
| v5.0.0-10.5.3 | OAuth/OIDC requirement | Not applicable | The registry is not an OAuth/OIDC authorization server or client. |
| v5.0.0-10.5.4 | OAuth/OIDC requirement | Not applicable | The registry is not an OAuth/OIDC authorization server or client. |
| v5.0.0-10.5.5 | OAuth/OIDC requirement | Not applicable | The registry is not an OAuth/OIDC authorization server or client. |
| v5.0.0-10.6.1 | OAuth/OIDC requirement | Not applicable | The registry is not an OAuth/OIDC authorization server or client. |
| v5.0.0-10.6.2 | OAuth/OIDC requirement | Not applicable | The registry is not an OAuth/OIDC authorization server or client. |
| v5.0.0-10.7.1 | OAuth/OIDC requirement | Not applicable | The registry is not an OAuth/OIDC authorization server or client. |
| v5.0.0-10.7.2 | OAuth/OIDC requirement | Not applicable | The registry is not an OAuth/OIDC authorization server or client. |
| v5.0.0-10.7.3 | OAuth/OIDC requirement | Not applicable | The registry is not an OAuth/OIDC authorization server or client. |

## V11 Cryptography

| Requirement | Topic | State | Evidence |
| --- | --- | --- | --- |
| v5.0.0-11.1.1 | Documented key-management lifecycle | Pass | Root key offline, targets key on the server. `renew-trust` replaces each one with `--new-targets-key` or `--new-root-key`, run-registry.md#renew, registry-security.md#cryptography. SignedMetadataTests.RenewedRootIsServedAsAChainAndANewTargetsKeySignsAgain, SignedMetadataTests.ANewRootKeyIsTrustedThroughTheOldOneAndReplacesIt |
| v5.0.0-11.1.2 | Cryptographic inventory | Pass | Every key and certificate, its algorithm, its only use and how long it lasts, registry-security.md#cryptography. no test |
| v5.0.0-11.2.1 | Vetted crypto implementations | Pass | .NET ECDsa/PBKDF2/AES-CBC with HMAC/RandomNumberGenerator, no custom primitives TufDocuments.cs:30-68, AccountService.cs:42. no test |
| v5.0.0-11.2.2 | Crypto agility | Pass | A sign-in stores the password again with the current number of iterations, and the secret of the second factor with the current key. The root key and the targets key can be replaced. AccountTests.ASignInStoresThePasswordWithTheCurrentNumberOfIterations, AccountTests.ASignInEncryptsTheSecretOfTheSecondFactorWithTheCurrentKey, SignedMetadataTests.ANewRootKeyIsTrustedThroughTheOldOneAndReplacesIt |
| v5.0.0-11.2.3 | >=128-bit security | Pass | P-256 (~128-bit) signatures TufDocuments.cs:30; tokens of 256 bits Secrets.cs:16, SHA-256 digests. no test |
| v5.0.0-11.3.1 | No insecure block modes/padding | Pass | No ECB/PKCS#1v1.5; data-protection AES-CBC+HMAC, signatures ECDSA. no test |
| v5.0.0-11.3.2 | Approved ciphers and modes | Pass | PBKDF2-HMAC-SHA512 passwords AccountService.cs:43; ASP.NET Core Data Protection default AES-256-CBC+HMAC-SHA256 for TOTP secrets; ECDSA P-256 for TUF signing. no test |
| v5.0.0-11.3.3 | Authenticated encryption | Pass | ASP.NET DataProtection authenticates ciphertext; TOTP secret protected AccountService.cs:48,214. no test |
| v5.0.0-11.4.1 | Approved hash functions | Pass | SHA-256 for tokens/recovery codes Secrets.cs:25; HMAC-SHA-1 only for RFC 6238 TOTP, documented Secrets.cs:67. no test |
| v5.0.0-11.4.2 | Password stored with strong KDF | Pass | PBKDF2-HMAC-SHA512, 210000 iterations AccountService.cs:42-43. AccountTests.ASignInStoresThePasswordWithTheCurrentNumberOfIterations |
| v5.0.0-11.4.3 | Collision-resistant signature hash | Pass | SHA-256 for ECDSA signatures over canonical JSON TufDocuments.cs:68. SignedMetadataTests.RenewedRootIsServedAsAChainAndANewTargetsKeySignsAgain |
| v5.0.0-11.4.4 | KDF stretching for password-derived keys | Pass | PBKDF2 210k AccountService.cs:42-43; no other password-derived keys. no test |
| v5.0.0-11.5.1 | CSPRNG >=128-bit for non-guessable values | Pass | RandomNumberGenerator: 256 bits for a token Secrets.cs:16, 160 for the secret of the second factor and 140 for a recovery code Secrets.cs:101. AccountTests.TwoFactorSignInAcceptsEachCodeOnce |
| v5.0.0-11.6.1 | Approved key generation | Pass | ECDSA P-256 key pairs generated by the platform TufDocuments.cs:30 at init/renew (RegistryTrustCommands.cs:22-25). SignedMetadataTests.RenewedRootIsServedAsAChainAndANewTargetsKeySignsAgain |

## V12 Secure Communication

| Requirement | Topic | State | Evidence |
| --- | --- | --- | --- |
| v5.0.0-12.1.1 | Only TLS 1.2/1.3 enabled | Operator | The proxy of the operator has the public TLS connection run-registry.md#server. The container listens without encryption on port 8080, which the guide says not to publish. no test |
| v5.0.0-12.1.2 | Recommended cipher suites | Operator | Proxy-owned TLS configuration run-registry.md#server. no test |
| v5.0.0-12.1.3 | mTLS client-certificate trust | Not applicable | No mTLS client-certificate authentication. |
| v5.0.0-12.2.1 | TLS for external HTTP services | Operator | Credentials require HTTPS RequestGuard.cs:277-283; TLS provided by the proxy (run-registry.md). AccountTests.CredentialsNeedHttpsAndForwardedHeadersCountOnlyFromTheProxy |
| v5.0.0-12.2.2 | Publicly trusted certificates | Operator | Certificate issuance is the operator reverse proxy run-registry.md#server. no test |
| v5.0.0-12.3.1 | TLS for all inbound/outbound | Operator | The proxy has the public certificate. The connection between the proxy and the server can use HTTPS RegistryApplication.cs:46, and the guide says when it must, run-registry.md#internal-https. AdministrationTests.TheConnectionOfTheProxyCanUseHttps |
| v5.0.0-12.3.2 | TLS client certificate validation | Not applicable | Registry initiates no outbound TLS connections at runtime. |
| v5.0.0-12.3.3 | TLS between internal services | Operator | HTTPS between the proxy and the server, unless only their containers can see the network, run-registry.md#internal-https. AdministrationTests.TheConnectionOfTheProxyCanUseHttps |
| v5.0.0-12.3.4 | Trusted internal certificates | Operator | The guide creates a certificate for the server and tells the proxy to trust only that one, run-registry.md#internal-https. tried on the running server, no test |

## V13 Configuration

| Requirement | Topic | State | Evidence |
| --- | --- | --- | --- |
| v5.0.0-13.1.1 | Documented communication needs | Pass | Reverse-proxy and isolated-network topology documented run-registry.md#server. no test |
| v5.0.0-13.2.1 | Authenticated backend components | Not applicable | Single process + one SQLite file; the admin CLI shares the local data dir. No inter-service calls to authenticate. |
| v5.0.0-13.2.2 | Least-privilege backend accounts | Pass | The image runs as user 1654 and needs to write only to `/data` Dockerfile:29-34. The command of the guide adds a read-only root file system and no capabilities run-registry.md#server. no test |
| v5.0.0-13.2.3 | No default credentials | Pass | No default accounts/credentials RegistryCommands.cs:49. AdministrationTests |
| v5.0.0-13.2.4 | Outbound allow-list | Pass | Registry makes no outbound requests; dependencies must be same-source PackagePublisher.cs:154-156. no test |
| v5.0.0-13.2.5 | Server resource allow-list (egress) | Not applicable | The registry makes no server-side outbound request from user input PackagePublisher.cs:154-156; egress restriction is an operator network policy. |
| v5.0.0-13.3.1 | Secrets management solution | Operator | Targets key on disk (600), root key offline, data-protection key in data dir; operator protects these (registry-security.md, run-registry.md). SignedMetadataTests.ServerRefusesToStartWithoutUsableKeys |
| v5.0.0-13.3.2 | Least privilege to secrets | Pass | Keys dir read-only to the service, 600 perms; root key never on server Dockerfile, run-registry.md#keys. tried on the running server, no test |
| v5.0.0-13.4.1 | No source-control metadata deployed | Pass | Chiseled runtime image copies only /app build output Dockerfile:21-26. no test |
| v5.0.0-13.4.2 | Debug modes disabled | Pass | Production hosting, ASP.NET logs filtered to Warning RegistryApplication.cs:31; generic errors. tried on the running server, no test |
| v5.0.0-13.4.3 | No directory listings | Pass | No static-file middleware; only mapped routes RegistryEndpoints.cs. tried on the running server, no test |
| v5.0.0-13.4.4 | HTTP TRACE unsupported | Pass | No TRACE route; returns 405. tried on the running server, no test |
| v5.0.0-13.4.5 | No exposed docs/monitoring endpoints | Pass | Only /health (returns no DB contents) RegistryEndpoints.cs:28-32 and the documented API; no swagger/metrics endpoint. no test |

## V14 Data Protection

| Requirement | Topic | State | Evidence |
| --- | --- | --- | --- |
| v5.0.0-14.1.1 | Classify sensitive data | Pass | Four levels, from secret to public, registry-security.md#stored-data. no test |
| v5.0.0-14.1.2 | Documented protection requirements | Pass | Storage, hashing/encryption and backup handling documented registry-security.md#accounts, run-registry.md#backup. AdministrationTests.BackupRestoresEverythingButTheKeys |
| v5.0.0-14.2.1 | No sensitive data in URL/query | Pass | Keys sent in X-Vela-ApiKey header, sessions in cookie; never in query RequestGuard.cs:63,87. PublicationTests.MissingOrUnknownKeysAreRejected |
| v5.0.0-14.2.2 | No caching of sensitive data | Pass | Cache-Control no-store default; immutable only on public files RegistryApplication.cs:162-165. tried on the running server, no test |
| v5.0.0-14.2.3 | No sensitive data to third parties | Pass | Server contacts no third party; nothing exfiltrated. no test |
| v5.0.0-14.2.4 | Implement documented protections | Operator | Hashing/encryption/backup implemented as documented AccountService.cs, run-registry.md#backup. AdministrationTests.BackupRestoresEverythingButTheKeys |
| v5.0.0-14.3.1 | Clear client storage on logout | Not applicable | Client/browser storage is the out-of-scope website; the API clears the HttpOnly session cookie. |
| v5.0.0-14.3.2 | Anti-caching headers | Pass | Cache-Control: no-store on dynamic responses RegistryApplication.cs:162-165. tried on the running server, no test |
| v5.0.0-14.3.3 | No sensitive data in browser storage | Not applicable | Browser storage is the website; the API sets only the HttpOnly session cookie. |

## V15 Secure Coding and Architecture

| Requirement | Topic | State | Evidence |
| --- | --- | --- | --- |
| v5.0.0-15.1.1 | Documented remediation time frames | Pass | A package with a known vulnerability is updated before anything else, whatever its severity; the others are reviewed each week, docs/reference/security.md. NuGetAudit in Directory.Build.props and eng/tests/dependencies.mjs make the build fail |
| v5.0.0-15.1.2 | SBOM / trusted repositories | Pass | The projects name every direct package with its exact version, and `dotnet list package --include-transitive` gives the complete list, which eng/tests/dependencies.mjs reads on each change. |
| v5.0.0-15.1.3 | Document costly functionality | Pass | Signing cost/throughput and async download counting documented run-registry.md#capacity; DownloadCounter.cs. no test |
| v5.0.0-15.2.1 | Patch within remediation windows | Operator | A build fails with a package that has a known vulnerability (`NuGetAuditMode` in Directory.Build.props). The operator builds the image again each month for the fixes of its base run-registry.md#upgrade. no test |
| v5.0.0-15.2.2 | Defenses against resource exhaustion | Pass | Signing off the transaction, bounded search, async counts, rate limits TargetsPublisher.cs:9-12, SearchFilter.cs, DownloadCounter.cs. The reports of an account and of the registry have limits too PackageManager.cs:9-13,240-243. PackageManagementTests.ReportsHaveALimitAndAnAge, PackageManagementTests.ManyReportsOfOneAccountDoNotCloseTheDoorToTheOthers, QuotaTests, PublicationTests.ConcurrentUploadsAreLimited |
| v5.0.0-15.2.3 | No extraneous production functionality | Pass | Only the documented routes/commands; /health exposes no data RegistryEndpoints.cs:28-32, RegistryCommands.cs. tried on the running server, no test |
| v5.0.0-15.3.1 | Return only required fields | Pass | DTOs return curated fields; passwords/hashes/secrets never serialized Contracts.cs, AccountService.cs:136-139. AccountTests.KeysOfOtherAccountsAreInvisible |
| v5.0.0-15.3.2 | Backend does not follow redirects | Pass | Registry makes no outbound HTTP calls. no test |
| v5.0.0-15.3.3 | Mass-assignment countermeasures | Pass | Typed request records Contracts.cs:134-193. AccountTests.ARequestCannotChooseWhatOnlyTheServerDecides |
| v5.0.0-15.3.4 | Correct client IP via trusted fields | Pass | X-Forwarded-For trusted only from configured proxies RegistryApplication.cs:68-79, ClientNetwork.cs. AccountTests.CredentialsNeedHttpsAndForwardedHeadersCountOnlyFromTheProxy |
| v5.0.0-15.3.5 | Strict type/equality handling | Pass | Statically typed C# and ordinal comparisons. Tokens are found by their hash, and one-time codes are compared in constant time Secrets.cs:53. AccountTests.TwoFactorSignInAcceptsEachCodeOnce |
| v5.0.0-15.3.6 | JS prototype pollution | Not applicable | Server is C#, not JavaScript. |
| v5.0.0-15.3.7 | HTTP parameter pollution defense | Pass | Minimal-API binds single typed values; API key header must be exactly one value RequestGuard.cs:145. PublicationTests.SeveralKeysInOneRequestAreRejected |

## V16 Security Logging and Error Handling

| Requirement | Topic | State | Evidence |
| --- | --- | --- | --- |
| v5.0.0-16.1.1 | Documented logging inventory | Pass | Every event, its format, what it never contains and who has to keep it, registry-security.md#security-log and run-registry.md#log. SecurityLogTests.TheOperatorChoosesTheFormatOfTheLog |
| v5.0.0-16.2.1 | Log entry metadata | Pass | Each entry has the time, the event, the account, the key, the address and the subject SecurityLog.cs:121-125; the history of the commands has the date, the action and the subject PackageRemover.cs:97-102. SecurityLogTests.SignInsAreRecordedWithTheirAddress, SecurityLogTests.EachLineHasItsTime |
| v5.0.0-16.2.2 | Synchronized UTC timestamps | Pass | The log and the history have the time in UTC RegistryApplication.cs:117, PackageRemover.cs:101. SecurityLogTests.EachLineHasItsTime |
| v5.0.0-16.2.3 | Logs only to documented sinks | Pass | The standard output and the `audit_log` table, both documented in registry-security.md#security-log. SecurityLogTests.TheCommandsThatChangeAccountsAreInTheAuditLog |
| v5.0.0-16.2.4 | Correlatable log format | Pass | ILogger entries to stdout in the host standard format are readable and correlatable by the operator log processor; audit events in the DB. no test |
| v5.0.0-16.2.5 | Enforce logging rules for sensitive data | Pass | Passwords, codes, tokens, keys and email addresses never reach the log. A refused request has its route and not the values in it, and no detail when something does not exist or a package is not valid SecurityLog.cs:58,102. SecurityLogTests.ChangesOfAnAccountAreRecordedWithoutSecrets, SecurityLogTests.EveryRefusedChangeIsRecordedWithoutWhatWasTyped, PublicationTests.DeletedKeysStopWorkingAndSecretsAreNeverStoredOrLogged |
| v5.0.0-16.3.1 | Log authentication successes and failures | Pass | Sign-ins and sign-outs, and refused ones with their address and code RegistryEndpoints.cs:116-140, SecurityLog.cs:27-105. SecurityLogTests.SignInsAreRecordedWithTheirAddress |
| v5.0.0-16.3.2 | Log failed authorization attempts | Exception | Every refused change is recorded, and refused reads are not SecurityLog.cs:41-47, see E5. SecurityLogTests.EveryRefusedChangeIsRecordedWithoutWhatWasTyped |
| v5.0.0-16.3.3 | Log security events and bypass attempts | Pass | The events of registry-security.md#security-log, every refused change SecurityLog.cs:41-47, and the requests over the limits, ten for each minute and then their number SecurityLog.cs:66-75. SecurityLogTests.EveryRefusedChangeIsRecordedWithoutWhatWasTyped, SecurityLogTests.RequestsOverTheLimitAreCountedAndNotAllWritten |
| v5.0.0-16.3.4 | Log unexpected errors/control failures | Pass | Unhandled errors and maintenance/download failures logged RegistryApplication.cs:66, TargetsPublisher.cs:241, DownloadCounter.cs:123. no test |
| v5.0.0-16.4.1 | Encode log data (no log injection) | Pass | Control characters and line separators become spaces, so an event is always one line SecurityLog.cs:111-119. SecurityLogTests.AnEventIsOneLineWhateverTheRequestContains |
| v5.0.0-16.4.2 | Protect logs from tampering | Operator | The server only writes to the standard output. Who can read or change what the container keeps is the choice of the operator, run-registry.md#log. no test |
| v5.0.0-16.4.3 | Ship logs to a separate system | Operator | registry-security.md#security-log tells the operator to send the log to another system to keep it as evidence, and run-registry.md#log how to write it as JSON. SecurityLogTests.TheOperatorChoosesTheFormatOfTheLog |
| v5.0.0-16.5.1 | Generic error messages | Pass | 500 returns generic internal_error, no stack trace RegistryApplication.cs:51-58,182-218. tried on the running server, no test |
| v5.0.0-16.5.2 | Secure operation on resource failure | Pass | Download write failures retried in memory, maintenance retries DownloadCounter.cs:69-80, TargetsPublisher.cs:214-218. CatalogTests.DownloadsAreCountedOnceAndSurviveARestart |
| v5.0.0-16.5.3 | Fail gracefully and securely | Pass | Exceptions roll back the transaction and deny RegistryDatabase.cs:53-58,76-79; signing failure stops startup. SignedMetadataTests.ServerRefusesToStartWithoutUsableKeys |

## V17 WebRTC

| Requirement | Topic | State | Evidence |
| --- | --- | --- | --- |
| v5.0.0-17.1.1 | WebRTC/media requirement | Not applicable | The registry has no WebRTC, TURN, DTLS-SRTP or media server. |
| v5.0.0-17.2.1 | WebRTC/media requirement | Not applicable | The registry has no WebRTC, TURN, DTLS-SRTP or media server. |
| v5.0.0-17.2.2 | WebRTC/media requirement | Not applicable | The registry has no WebRTC, TURN, DTLS-SRTP or media server. |
| v5.0.0-17.2.3 | WebRTC/media requirement | Not applicable | The registry has no WebRTC, TURN, DTLS-SRTP or media server. |
| v5.0.0-17.2.4 | WebRTC/media requirement | Not applicable | The registry has no WebRTC, TURN, DTLS-SRTP or media server. |
| v5.0.0-17.3.1 | WebRTC/media requirement | Not applicable | The registry has no WebRTC, TURN, DTLS-SRTP or media server. |
| v5.0.0-17.3.2 | WebRTC/media requirement | Not applicable | The registry has no WebRTC, TURN, DTLS-SRTP or media server. |

## Totals

| Chapter | Pass | Operator | Exception | Not applicable | Total |
| --- | --- | --- | --- | --- | --- |
| V1 | 13 | 0 | 0 | 14 | 27 |
| V2 | 11 | 0 | 0 | 0 | 11 |
| V3 | 14 | 1 | 1 | 3 | 19 |
| V4 | 3 | 1 | 0 | 6 | 10 |
| V5 | 7 | 0 | 2 | 0 | 9 |
| V6 | 24 | 2 | 2 | 7 | 35 |
| V7 | 15 | 0 | 0 | 3 | 18 |
| V8 | 7 | 0 | 0 | 0 | 7 |
| V9 | 1 | 0 | 0 | 6 | 7 |
| V10 | 0 | 0 | 0 | 29 | 29 |
| V11 | 14 | 0 | 0 | 0 | 14 |
| V12 | 0 | 7 | 0 | 2 | 9 |
| V13 | 10 | 1 | 0 | 2 | 13 |
| V14 | 6 | 1 | 0 | 2 | 9 |
| V15 | 11 | 1 | 0 | 1 | 13 |
| V16 | 13 | 2 | 1 | 0 | 16 |
| V17 | 0 | 0 | 0 | 7 | 7 |
| **All** | **149** | **16** | **6** | **82** | **253** |

## Exceptions

The owner of the project accepted these six exceptions on 2026-12-28.

| Id | Requirement | What is missing, and why | What reduces the risk |
| --- | --- | --- | --- |
| E1 | v5.0.0-3.4.1 | `Strict-Transport-Security` does not have `includeSubDomains`. The server cannot know if other sites below its domain have HTTPS, and the header would make them unreachable for a year | The header protects the address of the registry. An operator who controls every subdomain can replace it in the proxy |
| E2 | v5.0.0-5.4.3 | Packages are not scanned for malware. A scanner needs its own service and its updates, and a registry that somebody hosts for a team has neither | The documentation says that the registry does not review packages. An operator can scan the `packages` directory, and `remove-version` removes one and blocks its number |
| E3 | v5.0.0-6.3.3 | Two-factor authentication is optional, as in most registries of packages. There is no setting that requires it | The most used passwords are refused, attempts are limited, and an API key has scopes, a pattern of names and an expiry date |
| E4 | v5.0.0-6.5.5 | A six-digit code also works 30 seconds before and after its own 30 seconds, because the clocks of phones are not exact. RFC 6238 recommends to accept one step at most for the delay | Each code works once, and ten wrong codes block the account |
| E5 | v5.0.0-16.3.2 | Refused reads are not in the log. One account could repeat them until the older events are lost | They change nothing, and only the routes of accounts, owners and administrators can refuse a read. The log of the proxy has them |
| E6 | v5.0.0-5.2.2 | The server does not check that the content of every file in a package matches its extension. A package can have files of any type, and most types have no signature to look for | The archive, its two manifests and its icon are checked. The rest is only inside the archive, which the server sends as `application/octet-stream`, and every file must match its SHA-256 |

## OWASP API Security Top 10 (2023)

| Risk | State | Evidence |
| --- | --- | --- |
| API1 Broken Object Level Authorization | Pass | Per-object owner/invitation/key checks inside the write transaction PackageManager.cs:18-23. PackageManagementTests.OnlyOwnersPublishAndManageAPackage |
| API2 Broken Authentication | Pass | Tokens of 256 random bits, PBKDF2, limits of attempts, common passwords refused, sessions of 30 days at most, two-factor authentication RequestGuard.cs, AccountService.cs. Two-factor authentication is optional, see E3. AccountTests, CredentialChangeTests |
| API3 Broken Object Property Level Authorization | Pass | Typed DTOs; isAdmin/userId not bindable; curated response fields Contracts.cs:134-193. AccountTests.ARequestCannotChooseWhatOnlyTheServerDecides |
| API4 Unrestricted Resource Consumption | Pass | Body limits before read, upload slots, quotas, rate limits, limits of reports RegistryEndpoints.cs:26-27,296-306, UploadSlots.cs, PublishQuota.cs. PublicationTests.OversizedUploadsAnswer413, QuotaTests.* |
| API5 Broken Function Level Authorization | Pass | Admin/owner/key-scope gates per route RequestGuard.cs:127-130, RegistryEndpoints.cs:264-286. AdministrationTests |
| API6 Unrestricted Access to Sensitive Business Flows | Pass | Publication guarded by keys+scopes+quotas+slots; registration is closed unless the operator opens it, and an account has 50 reports PackagePublisher.cs:162-308. QuotaTests, PublicationTests.ConcurrentUploadsAreLimited |
| API7 Server Side Request Forgery | Pass | Server issues no outbound request from user input; dependency source must equal this registry PackagePublisher.cs:154-156. |
| API8 Security Misconfiguration | Pass | Security headers on every answer, no version of the server, no caching of dynamic answers, settings that stop the server when they are wrong, log of events RegistryApplication.cs:149-178, SecurityLog.cs. PublicationTests.EveryAnswerHasTheHeadersThatProtectBrowsers, AdministrationTests.InvalidSettingsStopTheServer |
| API9 Improper Inventory Management | Operator | Single versioned API; /v3/index.json advertises resources; no OpenAPI/inventory doc. registry-security.md |
| API10 Unsafe Consumption of APIs | Pass | Only consumes its own uploaded archives, fully validated (size/paths/hashes/manifest) VelaPackageArchiveInspector.cs; same-source dependencies. PublicationTests.* |

