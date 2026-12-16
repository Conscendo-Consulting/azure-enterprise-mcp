# Changelog

## 0.2.0

- Supervisors can read a proposal and approve its exact revision. Stale or active reapprovals return 409.
- A local snapshot can retain synthetic receipts between process runs.
- **Client change**. Include the required integer `revision` in approval requests. Read the proposal again before renewing an expired grant.
