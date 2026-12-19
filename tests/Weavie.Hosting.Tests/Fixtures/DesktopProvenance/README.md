# Desktop provenance fixture

The checksum file and Sigstore bundle come from the [awslabs/aidlc-workflows v2.12.0 release](https://github.com/awslabs/aidlc-workflows/releases/tag/v2.12.0).
`provenance.json` is the single bundle from `aidlc-release.intoto.jsonl`.
The public Sigstore root snapshot comes from the first record returned by
[`gh attestation trusted-root`](https://docs.github.com/en/actions/how-tos/secure-your-work/use-artifact-attestations/verify-attestations-offline#step-2-download-trusted-roots).
The fixture uses public verification material and needs no network access.
