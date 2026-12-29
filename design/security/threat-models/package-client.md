# Threat model: package client

Scope: `src/Vela.Packages`, the package files of `src/Vela.Backend`, the `package` and `nuget-lock` commands of `vela`.

## What it protects

- The source code that enters a program: right publisher, right version, the same bytes for everybody.
- The API key of a publisher, the trust records in `~/.vela/trust` and the files outside the package cache.
- The promise that nothing runs code of a package while it is added, restored or checked.

## Who can attack and from where

| Entry point | Attacker | Trust boundary |
| --- | --- | --- |
| Metadata and archives over HTTPS | Registry operator, mirror, stolen registry key | TUF root that the user pinned by fingerprint |
| The same over the network | Network attacker | TLS, then TUF. Plain HTTP only on loopback or by opt-in |
| Content of a `.vpkg` or an older `.vlpkg`, names, manifest | Author of a direct or transitive package | Archive checks, name rules, package graph |
| `[nuget]` packages | Author of a NuGet package | `vela.nuget*.lock.json` with content hashes |
| `vela.toml` and `vela.lock` of a project | Author of a pull request | Review, then `--locked` |
| Service index of a registry | Registry operator | Same-origin rule for the publish address |
| `~/.vela` | Another local user | File permissions |

## Threats and controls

| Threat | STRIDE | Control | Test | State |
| --- | --- | --- | --- | --- |
| Registry without trust, or with another root | S | `VelaRestoreClient.cs:765-784`: explicit root, no silent first trust | `SignedRegistryRequiresAnOutOfBandRootEvenWithUnsignedOptIn` | covered |
| Older or replaced targets | T | `VelaRestoreClient.cs:806-834`: version floor and digest | `TargetsRejectRollbackAndSameVersionReplacementAcrossClients` | covered |
| Root rotation without the old keys, or a retired key used again | S | `VelaRestoreClient.WalkRootChainAsync`: each root needs the keys of the one before, and a new root is stored before its targets are read | `RootRotationRequiresBothOldAndNewSignatures`, `RootRotationChain_WithAnUnauthorizedStepInTheMiddle_IsRejected`, `ANewerRootCountsEvenWhenItsTargetsFail` | covered |
| Old but still valid metadata (freeze) | T | Only the expiry of root and targets. No timestamp role before phase 5 | `ExpiredTargets_AreRejected` | partial |
| Theft of the one targets key | S, E | Root rotation. No delegation: the key signs every package of every author | none for the effect | partial |
| Too few signatures | S | `TufVerifier.cs`: the threshold counts distinct keys, however each one is written | `LoadTrustedRoot_CountsDistinctKeysTowardTheThreshold` | covered (SUP-10) |
| Ambiguous JSON | T | `TufCanonicalJson.cs`, duplicates and lone surrogates refused | `VerifyTargets_RejectsDuplicateSignedMember`, `EncodeSignedPortion_RejectsLoneSurrogates` | covered |
| Signed trust turned off | S | An opt-in for unsigned sources cannot replace existing trust | `PinnedHttpRegistry_RequiresMetadata_EvenWhenUnsignedIsAllowed` | covered |
| One name in two registries | S, T | `VelaPackageGraphBuilder.SelectRegistryAsync`: a dependency comes from the registry of its package, and two registries for one name are an error. Only the application can choose | `TheSameNameFromTwoRegistriesIsAnError`, `TheApplicationMayChooseTheRegistryOfAPackage` | covered (SUP-01) |
| Registry package with a path or a foreign source | T, E | `VelaPackageGraphBuilder`: both are errors in a package that comes from a registry | `ARegistryPackageCannotUseAPath`, `ARegistryPackageCannotNameAnotherRegistry` | covered (SUP-02) |
| Changed lock file | T | `--locked`: source, hash, missing and extra packages, and versions outside the range. The file is not written through a link, and `check` does not write it | `TheLockCountsOnlyForTheSameRangeAndRegistry`, `TheLockCannotNameAVersionOutsideTheRange`, `ALockFileThatIsALinkIsNotWritten` | covered (SUP-03, COMP-02) |
| Archive that writes outside its folder | T, E | `VelaDependencyArchive.cs:157-286`: paths, links, device names, collisions | `Unpack_RejectsUnsafePathsBeforeWriting`, `Unpack_RejectsLinksAndSpecialEntries` | covered |
| Archive or metadata that uses up memory or disk | D | Limits for metadata, archive and content. The number of files is checked before the list is read | `Unpack_DoesNotWritePastForgedUncompressedLength`, `Unpack_RefusesTooManyRecordsBeforeReadingThem`, `Restore_RejectsOversizedArchiveFromRegistry` | covered (SUP-07) |
| Registry that answers very slowly | D | 30 s until the headers, then 64 KiB each 30 s. A restore that waits for another one says so | `ASlowArchiveEndsWithAnError`, `ARegistryThatDoesNotAnswerIsExplained`, `ABusyTrustRecordIsExplained` | covered (SUP-06) |
| Changed files in the cache | T | `VelaRestoreClient.cs:503-564` unpacks the verified archive again at each signed restore. A build does not hash again | `TrustPersistsAndCachedExtractionIsReconstructed` | partial |
| Code that runs during restore or check | E | No package code runs. `.props`, `.targets` and content files are excluded | the compiler tests of `[nuget]` | covered |
| Code of a NuGet package during a build | E | `VelaBuildService.cs`: no MSBuild files, analyzers or source generators of the packages in `[nuget]` | `AnAnalyzerOfAPackageDoesNotRun` | covered (SUP-05) |
| API key sent to another server | I | `VelaPackagePublishing.cs:471, 512, 610-622`: no redirects, same origin, HTTPS | `TheServiceIndexCannotSendTheApiKeyElsewhere` | covered |
| API key read by another user | I | Windows: DPAPI. Unix: mode 0600 | `CredentialStoreWritesOwnerOnlyFileWithoutLeftovers` | covered |
| Private files in a published package | I | `VelaPackageArchive.Pack` takes fixed folders and stops at a link, also in its output folder | `PackRefusesLinks`, `PackAcceptsAPackageThatIsOpenedThroughALink` | covered (SUP-04, COMP-N3) |
| Fake terminal output | S | Control characters of a registry, a manifest or a source are shown as visible characters | `PlainChangesOnlyWhatATerminalObeys`, `PushShowsTheReasonOfTheRegistryWhenItIsText` | covered (SUP-09) |
| Password in the address of a registry | I | An address with a user name or a password is refused, and no message repeats it | `AnAddressWithAPasswordIsRefusedWithoutRepeatingIt` | covered |

## Accepted limits

- `vela build`, `run` and `test` execute the build of the packages that a project names (`SECURITY.md`). There is no sandbox.
- A person who controls the user account of the developer controls `~/.vela` and the project.
- Until phase 5, TUF has the roles root and targets only. A registry, or a network attacker with a valid certificate, can keep a
  client on old metadata until it expires, and one targets key speaks for all authors.
- The documentation site and the public registry share one GitHub account. A fingerprint copied from that site proves less than one from an
  independent channel.
- Package sources are plain text. A signature proves who published a package, not that its code is good.
