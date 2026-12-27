# 001 · Bind supervisor approval to the reviewed proposal revision

## Context

A representative may retry a tool call after losing a response. A supervisor may also resubmit a decision long after its five-minute grant expires. The first retry needs a stable receipt. The second must never silently extend consent.

## Decision

Keep the approval endpoint outside MCP. Tool calls require the Representative role and `Orders.Access`. Review and approval require the Supervisor role and `Orders.Approve`. Operators control client grants in Entra. The API checks the role, scope and object ID. An independent approver must have a different object ID from the requester.

Use the proposal ID to correlate approvals, refused issuance attempts and receipts. Logs can have gaps, and a retry can log the same receipt again. Count distinct receipts in the ledger when reconciling outcomes.

A supervisor retrieves the order and proposal directly, confirms the amount, and supplies the observed revision. Each accepted decision advances the revision. A stale write returns 409, including after expiry. To authorize a new grant, fetch the current revision and make a fresh decision.

Paying happens in another system. Save the attempt before calling billing, and call it without holding the lock. A timeout or a failed connection returns `confirmation pending`. After a saved attempt the desk only looks the proposal up, so an expired approval or a restart cannot lead to a second payment. The cost is that an attempt billing never received stays pending until someone checks billing. Billing is keyed on account and proposal ID and refuses different terms under the same key.

A single process serializes transitions. With a local snapshot configured, save the next immutable state before exposing it to readers. A write failure propagates and leaves the prior state intact.

Each snapshot entry pairs the proposal with the order as reviewed. Reject the whole file if an order is missing or changed, or if the proposal no longer qualifies. An older unbound record cannot establish its original account. Keep the file private and separate by tenant. This check detects configuration drift and does not authenticate file contents.

## Tradeoffs

A client-supplied request ID alone cannot establish which state a supervisor saw. A distributed ledger would add operational dependencies to a one-order exercise. The file option supports one process and a trusted directory. It cannot coordinate replicas or reverse an external payment. The fake billing ledger lives in memory, so after a restart it cannot confirm an attempt it saw before.

[Architecture overview](../README.md) · [Operations](operations.md)
