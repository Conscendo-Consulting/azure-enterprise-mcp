# Operating the sandbox

Use synthetic data only. The local walkthrough creates no cloud resources. The optional Azure path incurs charges until resources are removed.

## Prepare Azure

Use Terraform 1.12.2 and Azure CLI. Sign in with `az login`, select a dedicated subscription with `az account set --subscription <id>` and check the tenant. The deployer needs resource creation rights. Terraform registers `Microsoft.App` and `Microsoft.OperationalInsights` on the subscription, which needs the `*/register/action` permission that Contributor includes. Without it, have a subscription owner register both first. Run from the repository root in Bash.

```bash
export ARM_SUBSCRIPTION_ID=$(az account show --query id -o tsv)
export TF_VAR_name=csdemo$RANDOM$RANDOM
terraform -chdir=infra init -lockfile=readonly
terraform -chdir=infra validate
```

Create a single-tenant Entra API registration that accepts v2 access tokens. Expose the delegated scopes `Orders.Access` and `Orders.Approve`, and the user roles `Representative` and `Supervisor`. Assign different test users. Register two clients:

- The agent or MCP client, with delegated permission to `Orders.Access` only.
- The approval application, with delegated permission to `Orders.Approve`. Require admin consent for this scope so users cannot grant it to another client.

Use each client's normal interactive sign-in. Never grant `Orders.Approve` to a client that an agent controls.

Build a Linux amd64 image from `src/Dockerfile` with `docker build --platform linux/amd64 -t "$TAG" src` and publish it to your sandbox registry. The example needs a publicly readable image. Supply the immutable reference returned by your registry.

```bash
export TF_VAR_audience='<API application GUID>'
export TF_VAR_image='<registry>/<image>@sha256:<digest>'
terraform -chdir=infra plan -out=sandbox.tfplan
# Review the plan and subscription before applying.
terraform -chdir=infra apply sandbox.tfplan
terraform -chdir=infra output -raw mcp_url
```

Connect a Streamable HTTP MCP client with the representative's bearer token. Propose 800 cents on ORD-42. With a separate supervisor token from the approval application, call `GET /proposals/ORD-42/{proposalId}`. Compare the requester, shipping fee, delay and proposed amount with the order. After review, POST the following to `/approvals` using the returned ID and current integer revision.

```json
{"orderId":"ORD-42","proposalId":"<returned GUID>","cents":800,"revision":0}
```

Expect 200, then 409 for a repeated POST. Wait until expiry to verify that the old request still receives 409. Read again and make a fresh decision at the new revision. Issue twice as the original representative and compare receipt IDs.

For a local HTTP host, set `CREDIT_LEDGER` to a private file ending in `.ledger` before startup. The console demo uses `DEMO_LEDGER` separately. Never share their paths. Use one process per file and keep the same account, tenant and order configuration. Stop the process before backing up the snapshot. The Terraform example uses memory only.

## Read the audit trail

The server writes one line for each proposal, approval, issue and business refusal, with the caller ID and any proposal ID supplied or returned. Refused lookups and rejected proposals have no proposal ID in the request. It does not log tokens, request bodies or order contents. A retry writes another line with the same proposal or receipt ID. Requests rejected for a missing token, role or scope appear as ASP.NET Core authorization messages. In Azure, query the workspace a few minutes after the request:

```kusto
ContainerAppConsoleLogs_CL
| where Log_s has_any ("Proposal", "Receipt", "Refused")
| project TimeGenerated, Log_s
| order by TimeGenerated asc
```

The sandbox retains ingested logs for 30 days. The [1 GB daily cap](https://learn.microsoft.com/en-us/azure/azure-monitor/logs/daily-cap) can be exceeded before ingestion stops. Azure bills for excess ingestion, and the workspace can miss audit events until the daily reset. In production, alert on ingestion gaps and keep a separate, access-controlled audit record with a defined retention period.

## Upgrade and recovery

When upgrading from 0.2.1, grant `Orders.Approve` only to the approval application and obtain a fresh supervisor token. Set `TenantId` and `Audience` to the tenant and API application GUIDs. The HTTP host stops at startup if either setting is missing or malformed.

1. Review the Terraform plan for the new Log Analytics workspace and its ingestion costs. Preserve any required logs before removing a workspace.
2. Verify that a supervisor token with only `Orders.Access` receives 403 on both review and approval. With the approval application, confirm that a different supervisor can approve the current revision.
3. Issue the credit twice with the original representative. Check for one receipt ID across both responses and correlate it with the proposal in the [audit trail](#read-the-audit-trail).

If the grant is missing, pause approvals while correcting consent. Reverting to 0.2.1 restores the older shared scope and removes the separate approval check.

Stop the host and back up the ledger before upgrading. A nonempty v0.2.0 ledger lacks the original order details. Inspect it with v0.2.0 and reconcile any issued receipts before starting a fresh synthetic exercise at a new path. Never reissue a credit to reconstruct history. For rollback, use v0.2.0 with its original backup.

A proposal shown as `confirmation pending` has a saved billing attempt and no receipt. Check billing for the proposal ID before doing anything else. The supervisor endpoint shows the attempt time as `submitted`. This sample has no command to clear it.

A retry during billing can still return pending. After a process restart the in-memory billing simulator has lost its receipts. A pending proposal stays unresolved even after approval expires. Do not approve it again or create a replacement.

Snapshots from 0.4.0 can omit the delivery date. A saved date must match the configured order. A rollback to 0.4.0 ignores the saved attempt, so reconcile every pending proposal before rolling back.

If startup rejects a snapshot from v0.2.1 or later, preserve it and compare the order ID, account, fee and delay with the original configuration. Restore that configuration before retrying. A failed write leaves the prior revision in memory. Check directory permissions and disk capacity before retrying.

## What changes in production?

| Azure Well-Architected pillar | Decision and operational check |
| --- | --- |
| Reliability | Use a transactional ledger with unique order and receipt keys. Commit an outbox entry with the grant consumption. Reconcile uncertain payment outcomes against the provider before retry. |
| Security | An agent could substitute an amount or order. Verify both at approval, bind the approving client separately, use per-account entitlements and restrict ingress. For 401 check issuer and audience. For 403 check role, then `Orders.Access` for tools or `Orders.Approve` for approval. |
| Operational excellence | Trace proposal IDs across tool calls and approval. Alert on repeated denials. A 409 warrants review of the exact proposal and approver. Never log tokens or tool payloads. |
| Performance efficiency | With a local ledger, the lock covers serialization, disk flush and file replacement. Test hot orders and database contention before enabling replicas. |
| Cost optimization | One replica requests 0.25 vCPU and 0.5 GiB. For 30 days budget up to 648,000 vCPU-seconds and 1,296,000 GiB-seconds, plus requests, egress and Log Analytics ingestion. Apply regional active and idle rates separately. |

If a revision misbehaves, stop issuing credits, reconcile externally recorded outcomes, then restore the prior image digest through Terraform. A rollback cannot restore the sample ledger.

## Clean up

In the same shell and checkout, run `terraform -chdir=infra destroy`, inspect the resource group names, confirm removal and verify the group is gone. Remove any separately created registrations, grants or images. Retain state until cleanup succeeds. Treat state and saved plans as sensitive. Use encrypted remote state with restricted access and locking before sharing an environment.
