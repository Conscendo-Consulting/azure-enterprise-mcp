# Operating the sandbox

Use synthetic data only. The local walkthrough creates no cloud resources. The optional Azure path incurs charges until resources are removed.

## Prepare Azure

Use Terraform 1.12.2 and Azure CLI. Sign in with `az login`, select a dedicated subscription with `az account set --subscription <id>` and check the tenant. The deployer needs resource creation rights. Run from the repository root in Bash.

```bash
export ARM_SUBSCRIPTION_ID=$(az account show --query id -o tsv)
export TF_VAR_name=csdemo$RANDOM$RANDOM
terraform -chdir=infra init -lockfile=readonly
terraform -chdir=infra validate
```

Create a single-tenant Entra API registration that accepts v2 access tokens. Expose the delegated scope `Orders.Access` and user roles `Representative` and `Supervisor`. Assign different test users. Configure a client with delegated permission to the scope. Use its normal interactive sign-in for each user.

Build a Linux amd64 image from `src/Dockerfile` with `docker build --platform linux/amd64 -t "$TAG" src` and publish it to your sandbox registry. The example needs a publicly readable image. Supply the immutable reference returned by your registry.

```bash
export TF_VAR_audience='<API application GUID>'
export TF_VAR_image='<registry>/<image>@sha256:<digest>'
terraform -chdir=infra plan -out=sandbox.tfplan
# Review the plan and subscription before applying.
terraform -chdir=infra apply sandbox.tfplan
terraform -chdir=infra output -raw mcp_url
```

Connect a Streamable HTTP MCP client with the representative's bearer token. Propose 800 cents on ORD-42. Have the supervisor independently check the proposal and POST JSON to the same host at `/approvals` with their own bearer token and `{"orderId":"ORD-42","proposalId":"<returned GUID>","cents":800}`. Issue twice and compare receipt IDs.

## What changes in production?

| Azure Well-Architected pillar | Decision and operational check |
| --- | --- |
| Reliability | Use a transactional ledger with unique order and receipt keys. Commit an outbox entry with the grant consumption. Reconcile uncertain payment outcomes against the provider before retry. |
| Security | An agent could substitute an amount or order. Verify both at approval, bind the approving client separately, use per-account entitlements and restrict ingress. For 401 check issuer and audience. For 403 check scope and role. |
| Operational excellence | Trace proposal IDs across tool calls and approval. Alert on repeated denials. A 409 warrants review of the exact proposal and approver. Never log tokens or tool payloads. |
| Performance efficiency | The local lock covers only memory operations. Test hot orders and database contention before enabling replicas. |
| Cost optimization | One replica requests 0.25 vCPU and 0.5 GiB. For 30 days budget up to 648,000 vCPU-seconds and 1,296,000 GiB-seconds, plus requests, logs and egress. Apply regional active and idle rates separately. |

If a revision misbehaves, stop issuing credits, reconcile externally recorded outcomes, then restore the prior image digest through Terraform. A rollback cannot restore the sample ledger.

## Clean up

In the same shell and checkout, run `terraform -chdir=infra destroy`, inspect the resource group names, confirm removal and verify the group is gone. Remove any separately created registrations, grants or images. Retain state until cleanup succeeds. Treat state and saved plans as sensitive. Use encrypted remote state with restricted access and locking before sharing an environment.
