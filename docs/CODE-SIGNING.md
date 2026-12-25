# Code signing policy

**Atoll releases are not signed yet.** Windows may warn about an unrecognized app. Until they are, compare a download with `SHA256SUMS.txt` on its [release page](https://github.com/atoll-ide/atoll/releases). This page says how signing is meant to work, and will name the certificate once there is one.

## What gets signed

- Only Atoll's own programs and libraries and its installers, built from this repository. Libraries of other projects go into the packages as their authors published them.
- Only files built by the [Release workflow](../.github/workflows/release.yml) on GitHub from the `main` branch, never files built on someone's computer.

## Who decides

- **Authors and reviewers:** the [maintainers](https://github.com/atoll-ide/atoll/graphs/contributors) of this repository. Changes reach `main` through pull requests that pass the build and the tests; a maintainer reviews every change from outside.
- **Approver:** [@Buttsev](https://github.com/Buttsev). Every release is approved by hand before it is signed.

Two-factor authentication is required for everyone with these roles before signing starts.

## Privacy

What the program sends over the network, and when: [Privacy](PRIVACY.md).

## Something is wrong with a signed file?

Report it privately: [Security → Report a vulnerability](https://github.com/atoll-ide/atoll/security/advisories/new).
