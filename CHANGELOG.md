# Changelog

## Unreleased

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
