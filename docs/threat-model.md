# Threat model

The example uses synthetic data. Treat caller input and responses from external services as untrusted. The operator controls deployment settings, infrastructure state and the local machine.

| Risk | Implemented control | Operator responsibility |
| --- | --- | --- |
| Rep submits their own approval | Separate role checks plus canonical object ID comparison | Test dual-role users and restrict supervisor clients |
| A supervisor signs in through the agent client and tries to approve with only `Orders.Access` | Review and approval require both the Supervisor role and `Orders.Approve` | Grant that scope only to the approval application |
| Someone reuses a valid supervisor bearer token from the approval application | Scope checks cannot prevent replay of a token that already carries approval permission | Keep approval tokens out of agent tools, prompts and logs |
| A decision cannot be traced afterward | One log line per proposal, approval, issue and business refusal | Set retention and restrict access to the logs |
| Old approval arrives after expiry | Compare proposal ID, amount and revision while holding the same lock | Refresh from the supervisor endpoint before deciding again |
| Client loses an issuance response | Return the original receipt to the requester | Use a transactional payment ledger for external effects |
| Billing pays and its reply is lost | Save the attempt first, then only look up the proposal ID | Give billing a unique key per account and proposal, and review credits that stay pending |
| Snapshot is copied or replaced | Optional, local, single-writer file | Restrict filesystem access and use separate directories for each tenant and demo |

## Verification

Run the [local checks](../README.md#run-locally) before deployment and follow the [sandbox runbook](operations.md) for live validation. Keep credentials and sensitive payloads out of logs, screenshots and public issues. On suspected exposure, stop the affected workflow, restrict access and reconcile outstanding operations before restarting.
