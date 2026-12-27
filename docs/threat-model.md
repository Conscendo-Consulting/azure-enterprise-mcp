# Threat model

The example uses synthetic data. Treat caller input and responses from external services as untrusted. The operator controls deployment settings, infrastructure state and the local machine.

| Risk | Implemented control | Operator responsibility |
| --- | --- | --- |
| Rep submits their own approval | Separate role checks plus canonical object ID comparison | Test dual-role users and restrict supervisor clients |
| An agent holding a supervisor's token approves a proposal | Approval requires the separate `Orders.Approve` scope | Grant that scope only to the approval application |
| A decision cannot be traced afterward | One log line per proposal, approval, issue and business refusal | Set retention and restrict access to the logs |
| Old approval arrives after expiry | Compare proposal ID, amount and revision while holding the same lock | Refresh from the supervisor endpoint before deciding again |
| Client loses an issuance response | Return the original receipt to the requester | Use a transactional payment ledger for external effects |
| Snapshot is copied or replaced | Optional, local, single-writer file | Restrict filesystem access and use separate directories for each tenant and demo |

## Verification

Run the [local checks](../README.md#run-locally) before deployment and follow the [sandbox runbook](operations.md) for live validation. Keep credentials and sensitive payloads out of logs, screenshots and public issues. On suspected exposure, stop the affected workflow, restrict access and reconcile outstanding operations before restarting.
