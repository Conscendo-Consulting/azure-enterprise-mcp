![conscendo](docs/conscendo.png)

# Who can approve a shipping credit?

[![Verify](https://github.com/Conscendo-Consulting/azure-enterprise-mcp/actions/workflows/verify.yml/badge.svg)](https://github.com/Conscendo-Consulting/azure-enterprise-mcp/actions/workflows/verify.yml) [![Terraform](https://github.com/Conscendo-Consulting/azure-enterprise-mcp/actions/workflows/infra.yml/badge.svg)](https://github.com/Conscendo-Consulting/azure-enterprise-mcp/actions/workflows/infra.yml)

A shipment arrived two days late. A representative asks an assistant for an $8 credit against a $12 shipping fee. The assistant can propose and issue a credit. A separate supervisor must authorize the exact amount before issuance. Approval lasts five minutes.

This .NET 10 sample uses the MCP C# SDK and ASP.NET Core. Issuance records a synthetic receipt in memory. No money moves.

## At a glance

| | |
|---|---|
| **Decision** | Let the agent propose and issue a credit, and keep approval on a separate endpoint that no tool can reach. |
| **Tradeoff** | Supervisors need their own application and permission, which is more identity setup than a single client. |
| **How to check it** | Run `dotnet test`. An early issue is refused, the agent cannot approve and a lost billing reply ends in one credit. |
| **Left out** | A real billing API, a reconciliation job and replacing a proposal. |
| **Status** | An illustrative example with synthetic data, not client work. CI tests run offline and against mocks and do not deploy to Azure. |

[Design an MCP tool around a business decision](https://conscendoconsulting.com/insights/mcp-business-actions/) is the fuller design behind this sample.

![Bind supervisor approval to the reviewed proposal revision](docs/architecture.svg)

<details>
<summary>Follow the workflow step by step</summary>

```mermaid
sequenceDiagram
    accTitle: Independent approval of a shipping credit
    accDescr: The first issuance is refused. A supervisor approves, billing's reply is lost and the retry asks billing for the receipt instead of paying again.
    participant A as Representative via MCP
    participant S as Credit desk
    participant H as Supervisor via HTTP
    A->>S: propose_credit ORD-42, 800 cents
    S-->>A: Proposal ID, awaiting approval
    A->>S: issue_credit
    S-->>A: Denied
    H->>S: GET proposal and order
    S-->>H: Shipping fee, requester, amount and revision
    H->>S: POST /approvals with reviewed revision
    A->>S: issue_credit
    participant B as Billing (fake)
    S->>S: Record the attempt
    S->>B: Apply once per proposal ID
    B--xS: Reply lost after paying
    S-->>A: Confirmation pending
    A->>S: issue_credit
    S->>B: Look up the proposal ID
    B-->>S: Receipt
    S-->>A: Receipt, status issued
```

</details>

**Upgrading from a version before 0.3.0?** Grant `Orders.Approve` only to the supervisor application before deploying. [Upgrade and recovery](docs/operations.md#upgrade-and-recovery)

## Run locally

Install the .NET 10 SDK. No tenant or model is needed.

```bash
dotnet restore --locked-mode
dotnet test --no-restore
dotnet run --project src -- --demo
```

The console demo uses synthetic actors and bypasses HTTP authentication. It prints a proposal for 800 cents and an approval, loses billing's first reply, then fetches the receipt and reports one credit. With the same `DEMO_LEDGER` on a second run, compare the receipt IDs. They should match. For the protocol walkthrough, run `dotnet test --filter TransportTests`. It uses a real MCP client against the in-process HTTP host with test-only identities. It checks the tool list, a premature issue attempt, role separation and a successful issue.

| Entry point | Input | Authority |
| --- | --- | --- |
| `lookup_order` returns the delivery date, shipping fee, days late, maximum credit and policy version | orderId | Representative with `Orders.Access` |
| `propose_credit` returns `awaiting approval`, `approved`, `confirmation pending` or `issued` | orderId, cents | Representative with `Orders.Access` |
| `GET /proposals/{orderId}/{id}` | Order and proposal IDs | Supervisor with `Orders.Approve` |
| `POST /approvals` | orderId, proposalId, cents, revision | Supervisor with `Orders.Approve` |
| `issue_credit` returns `issued` with the receipt, or `confirmation pending` | orderId, proposalId | Original representative with `Orders.Access` |

**Upgrading an MCP client?** Remove `account` from the required fields in your `lookup_order` response schema. The server still checks the account. Use `maxCreditCents` for the eligible amount and `policyVersion` to identify the rule. An identical `propose_credit` retry returns the current status. An expired approval returns to `awaiting approval` unless the credit was already issued.

## Architecture decisions

**01 · Keep approval outside the tool catalog.** [OrderTools](src/OrderTools.cs) accepts business inputs. [The HTTP host](src/Program.cs) takes the actor from the validated token and binds this installation to one account. Approval needs the `Orders.Approve` scope, which the operator must withhold from the agent client. Even a user holding both roles cannot approve their own proposal. No prompt can extend the policy.

**02 · Serialize one transition at a time.** [CreditDesk](src/CreditDesk.cs) owns immutable snapshots, one proposal per order and a clock. Retrying approval cannot extend a live grant. Retrying issuance after expiry returns a completed receipt. The sample intentionally excludes cancellations, split credits and replacement proposals.

**03 · Never pay twice on an unknown outcome.** The desk saves the attempt before it calls [billing](src/Billing.cs). If the reply is lost, the tool says `confirmation pending`, and every later call only asks billing what happened. If billing never recorded the credit, the proposal stays pending until a person checks. The agent cannot resubmit it.

**04 · Keep deployment small.** A single Container App exposes stateless MCP over HTTPS and the supervisor endpoint. Session independence does not make the order book durable. The Azure sample resets on restart. For a local restart exercise, run the following in Bash and compare receipt IDs. Use a private local directory.

```bash
export DEMO_LEDGER="$(mktemp -d)/sample.ledger"
dotnet run --project src -- --demo
dotnet run --project src -- --demo
```

## What this sample leaves out

This sample keeps the approval boundary and retry behavior of [the fuller design](https://conscendoconsulting.com/insights/mcp-business-actions/). It does not include:

- A real billing API. The ledger is a fake in memory. It does not recheck access or approval, or lock a credit total across proposals. The order book holds one proposal per order.
- A background reconciliation job, or a reviewer's screen for credits that stay pending.
- A signed approval. Approval is held by the server and checked against the proposal, amount, revision and expiry.
- Currency handling beyond US cents, or a way to reject or replace a proposal.

## From conscendo

- [An enterprise agent with delegated tools](https://conscendoconsulting.com/insights/enterprise-agents/) applies the same rule: the system that owns the transaction authorizes it.
- [MCP server development](https://conscendoconsulting.com/services/business-mcp-servers/) and [AI application security](https://conscendoconsulting.com/services/ai-security/) describe how we deliver it.

## Further reading

[Decision record](docs/decision-001.md) · [Threat model](docs/threat-model.md) · [GitHub releases](https://github.com/Conscendo-Consulting/azure-enterprise-mcp/releases) · [Changelog](CHANGELOG.md) · [Security policy](SECURITY.md) · [MIT and asset terms](NOTICE.md)

[Deploy, operate and tear down](docs/operations.md) · [Engineering guide](AGENTS.md) · [conscendo](https://conscendoconsulting.com/)
