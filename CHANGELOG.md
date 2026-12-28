# Changelog

## 0.5.0 · 2026-12-27

- **Client change.** `issue_credit` can return `confirmation pending` with no receipt, and `propose_credit` can report that status. The reply adds `proposalId` and `status` and keeps `id`, `agent` and `issued`.
- Save each billing attempt before calling a fake billing service, and reconcile a lost reply without paying twice.
- `lookup_order` adds `deliveryDate`. A stored delivery date must match the configured order.
- Reconcile pending attempts before rolling back to 0.4.0. See [upgrade and recovery](docs/operations.md#upgrade-and-recovery).

## 0.4.0 · 2026-12-27

**Client migration.** Remove `account` from required `lookup_order` response fields. Read `maxCreditCents` and `policyVersion` instead of calculating eligibility locally. A retry can return `approved` or `issued`. An expired, unused approval returns to `awaiting approval`. Stored proposals need no migration.

- `lookup_order` returns the largest eligible credit and the policy version, and no longer returns the account name. `propose_credit` adds a `status` of `awaiting approval`, `approved` or `issued`.
- Register the Azure resource providers the deployment needs, which AzureRM 5 no longer does by default.
- Document the three proposal states and the client migration in the tool guide.
- Refresh the architecture diagram and link the walkthrough to related design guidance.
- Enable automatic squash merges for eligible Dependabot patch and minor updates after required checks pass.

## 0.3.0

**Before deployment**, configure both identity settings and the new approval grant. The Azure sandbox adds a billable Log Analytics workspace. [Upgrade and recovery](docs/operations.md#upgrade-and-recovery)

- **Action needed**. Approval now requires the `Orders.Approve` scope. Add it to the API registration and grant it only to the approval application.
- Return the reason for a refused tool call to the agent.
- Log proposals, approvals, issues and refusals, and keep them in Log Analytics in the Azure sandbox.
- Stop at startup when `TenantId` or `Audience` is missing, and start the container in CI.
- Added mock-provider Terraform tests for HTTPS ingress, the single replica and pinned images. Dependabot now watches the container base images.
- Update the MCP C# SDK from 2.4.1 to 2.5.0.

## 0.2.1

- Check the saved account, order, shipping fee and delay before restoring proposals.
- Preserve the prior revision when a snapshot write fails.
- **Local ledger upgrade**. Back up v0.2.0 files and reconcile receipts before starting with a new ledger. Older files lack the original order details and cannot be reopened by v0.2.1.

## 0.2.0

- Supervisors can read a proposal and approve its exact revision. Stale or active reapprovals return 409.
- A local snapshot can retain synthetic receipts between process runs.
- **Client change**. Include the required integer `revision` in approval requests. Read the proposal again before renewing an expired grant.
