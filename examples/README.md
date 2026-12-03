# Original Quint examples

These are small, bounded models for behaviors that are easy to miss in isolated unit tests. They record explicit actions and inputs, so traces from simulation, named tests, and verification can use the same C# decoder. The [lease and escrow replay tests](../tests/Quint.Net.Tests/ExampleReplayTests.cs) and [async counter driver](../tests/Quint.Net.Tests/AsyncDriverTests.cs) compare implementation snapshots after every action.

| Model | Safety property | Regression scenario |
|---|---|---|
| [Lease queue](lease_queue/lease_queue.qnt) | Completion belongs to the worker holding the current fencing token. The model caps the job at three lease epochs. | Lease to A, expire, lease to B, reject A's stale completion, then lease to A again. A's old token is still stale, even though its worker ID matches. |
| [Escrow](escrow/escrow.qnt) | Funds are conserved and all three balances agree with the receipts keyed by idempotency key. | Reserve, retry the same command, reject a conflicting use of its key, capture part, reject an oversized release, and release the remainder. A failed command does not claim its key. |
| [Async counter](async_counter/async_counter.qnt) | Starting an increment leaves it pending; only finishing changes the count. The `noCommit` property is intentionally false, to demonstrate verifier replay. | Replay while an async operation stays in flight between actions, then commit it. The same driver handles simulation, a named test, and the verifier counterexample. |

From the repository root, with Quint 0.35.0:

```sh
mkdir -p tmp/examples
quint test examples/lease_queue/lease_queue.qnt --match '^staleWorkerTest$' --seed 42 --max-samples 1 --out-itf 'tmp/examples/lease_{seq}.itf.json'
quint test examples/escrow/escrow.qnt --match '^partialSettlementTest$' --seed 42 --max-samples 1 --out-itf 'tmp/examples/escrow_{seq}.itf.json'
quint test examples/async_counter/async_counter.qnt --match '^roundTripTest$' --seed 42 --max-samples 1 --out-itf 'tmp/examples/async_counter_{seq}.itf.json'

(cd tmp/examples && quint verify ../../examples/lease_queue/lease_queue.qnt --invariant fencingSafety --max-steps 7)
(cd tmp/examples && quint verify ../../examples/escrow/escrow.qnt --invariant ledgerSafety --max-steps 6)
```

The optional live CLI test suite also replays seeded simulations for all three models. See the [main README](../README.md) for running that suite.
