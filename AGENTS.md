# Engineering guide

Keep one end-to-end business scenario runnable from a clean checkout. Use synthetic fixtures and an offline test path. Keep network access, storage, identity and framework bindings at the edges. Introduce an interface only where it isolates a decision or a real integration boundary.

- Read README.md and docs/operations.md before editing. Update the decision record when a trust boundary or failure mode changes.
- Add a test that reproduces the failure before fixing it. Include denied operations, timeouts and repeat delivery where relevant. Control time explicitly in tests.
- Use nullable C#, immutable records and injected TimeProvider. Run `dotnet restore --locked-mode`, `dotnet format --verify-no-changes` and `dotnet test`.
- Run Terraform format, init without a backend, validate and test in infra. Review plans in a dedicated sandbox. Keep credentials, state, payloads and deployment output out of source control.
- Pull requests should describe the observable change, evidence, risk and rollback. Label simulated behavior explicitly. Tag releases using semantic versioning once the documented checks pass.
- After changing a package, run `dotnet restore --force-evaluate` at the repository root and commit both lock files. The test lock file also records the application packages.
