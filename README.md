![conscendo](docs/conscendo.png)

# Who can approve a shipping credit?

[![Verify](https://github.com/Conscendo-Consulting/azure-enterprise-mcp/actions/workflows/verify.yml/badge.svg)](https://github.com/Conscendo-Consulting/azure-enterprise-mcp/actions/workflows/verify.yml) [![Terraform](https://github.com/Conscendo-Consulting/azure-enterprise-mcp/actions/workflows/infra.yml/badge.svg)](https://github.com/Conscendo-Consulting/azure-enterprise-mcp/actions/workflows/infra.yml)

A shipment arrived two days late. A representative asks an assistant for an $8 credit against a $12 shipping fee. The assistant can propose and issue a credit. A separate supervisor must authorize the exact amount before issuance. Approval lasts five minutes.

This .NET 10 sample uses the MCP C# SDK and ASP.NET Core. Issuance records a synthetic receipt in memory. No money moves.

![Bind supervisor approval to the reviewed proposal revision](docs/architecture.svg)

<details>
<summary>Follow the workflow step by step</summary>

```mermaid
sequenceDiagram
    accTitle: Independent approval of a shipping credit
    accDescr: The first issuance fails. A supervisor approves the reviewed revision and retrying issuance returns the original receipt.
    participant A as Representative via MCP
    participant S as Credit desk
    participant H as Supervisor via HTTP
    A->>S: propose_credit ORD-42, 800 cents
    S-->>A: Proposal ID
    A->>S: issue_credit
    S-->>A: Denied
    H->>S: GET proposal and order
    S-->>H: Shipping fee, requester, amount and revision
    H->>S: POST /approvals with reviewed revision
    A->>S: issue_credit
    S-->>A: Receipt
    A->>S: Retry after lost response
    S-->>A: Same receipt
```

</details>

**Upgrading to 0.3.0?** Grant `Orders.Approve` only to the supervisor application before deploying. [Upgrade and recovery](docs/operations.md#upgrade-and-recovery)

## Run locally

Install the .NET 10 SDK. No tenant or model is needed.

```bash
dotnet restore --locked-mode
dotnet test --no-restore
dotnet run --project src -- --demo
```

The console demo uses synthetic actors and bypasses HTTP authentication. It prints a proposal for 800 cents, an approval and a receipt. With the same `DEMO_LEDGER` on a second run, compare the receipt IDs. They should match. For the protocol walkthrough, run `dotnet test --filter TransportTests`. It uses a real MCP client against the in-process HTTP host with test-only identities. It checks the tool list, a premature issue attempt, role separation and a successful issue.

| Entry point | Input | Authority |
| --- | --- | --- |
| `lookup_order` | orderId | Representative with `Orders.Access` |
| `propose_credit` | orderId, cents | Representative with `Orders.Access` |
| `GET /proposals/{orderId}/{id}` | Order and proposal IDs | Supervisor with `Orders.Approve` |
| `POST /approvals` | orderId, proposalId, cents, revision | Supervisor with `Orders.Approve` |
| `issue_credit` | orderId, proposalId | Original representative with `Orders.Access` |

## Architecture decisions

**01 · Keep approval outside the tool catalog.** [OrderTools](src/OrderTools.cs) accepts business inputs. [The HTTP host](src/Program.cs) takes the actor from the validated token and binds this installation to one account. Approval needs the `Orders.Approve` scope, which the operator must withhold from the agent client. Even a user holding both roles cannot approve their own proposal. No prompt can extend the policy.

**02 · Serialize one transition at a time.** [CreditDesk](src/CreditDesk.cs) owns immutable snapshots, one proposal per order and a clock. Retrying approval cannot extend a live grant. Retrying issuance after expiry returns a completed receipt. The sample intentionally excludes cancellations, split credits and replacement proposals.

**03 · Keep deployment small.** A single Container App exposes stateless MCP over HTTPS and the supervisor endpoint. Session independence does not make the order book durable. The Azure sample resets on restart. For a local restart exercise, run the following in Bash and compare receipt IDs. Use a private local directory.

```bash
export DEMO_LEDGER="$(mktemp -d)/sample.ledger"
dotnet run --project src -- --demo
dotnet run --project src -- --demo
```

## What this sample leaves out

[Design an MCP tool around a business decision](https://conscendoconsulting.com/insights/mcp-business-actions/) describes the fuller design. This sample keeps the approval boundary and retry behavior. It does not include a billing API, a "confirmation pending" result for uncertain payments, or a way to reject or replace a proposal.

## Further reading

[Decision record](docs/decision-001.md) · [Threat model](docs/threat-model.md) · [GitHub releases](https://github.com/Conscendo-Consulting/azure-enterprise-mcp/releases) · [Changelog](CHANGELOG.md) · [Security policy](SECURITY.md) · [MIT and asset terms](NOTICE.md)

[Deploy, operate and tear down](docs/operations.md) · [Engineering guide](AGENTS.md) · [conscendo](https://conscendoconsulting.com/)
