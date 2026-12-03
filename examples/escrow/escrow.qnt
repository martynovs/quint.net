module escrow {
  // Keys are scoped to this escrow. Only an applied command claims a key;
  // subsequent uses must match its original operation and amount.
  type Event = Init | Command({ kind: str, key: int, amount: int })
  var available: int
  var reserved: int
  var captured: int
  var outcome: str
  var receipts: int -> (str, int)
  var event: Event

  pure val initialBalance = 10
  pure val kinds = Set("Reserve", "Capture", "Release")

  action init = all {
    available' = initialBalance,
    reserved' = 0,
    captured' = 0,
    outcome' = "Opened",
    receipts' = Map(),
    event' = Init,
  }

  action submit(kind, key, amount) = {
    val receipt = (kind, amount)
    val result = if (receipts.keys().contains(key))
      if (receipts.get(key) == receipt) "Replay" else "Conflict"
    else if (amount > (if (kind == "Reserve") available else reserved))
      "Insufficient"
    else
      "Applied"
    val debitsAvailable = result == "Applied" and kind == "Reserve"
    val debitsReserved = result == "Applied" and kind != "Reserve"
    all {
      available' = available + (if (debitsAvailable) -amount else if (debitsReserved and kind == "Release") amount else 0),
      reserved' = reserved + (if (debitsAvailable) amount else if (debitsReserved) -amount else 0),
      captured' = captured + (if (debitsReserved and kind == "Capture") amount else 0),
      receipts' = if (result == "Applied") receipts.put(key, receipt) else receipts,
      outcome' = result,
      event' = Command({ kind: kind, key: key, amount: amount }),
    }
  }

  action step = {
    nondet kind = kinds.oneOf()
    nondet key = 1.to(3).oneOf()
    nondet amount = Set(2, 4, 6, 8).oneOf()
    submit(kind, key, amount)
  }

  def total(kind) = receipts.keys().fold(0, (acc, key) => {
    val receipt = receipts.get(key)
    acc + (if (receipt._1 == kind) receipt._2 else 0)
  })

  val ledgerSafety = and {
    available >= 0 and reserved >= 0 and captured >= 0,
    available + reserved + captured == initialBalance,
    available == initialBalance - total("Reserve") + total("Release"),
    reserved == total("Reserve") - total("Release") - total("Capture"),
    captured == total("Capture"),
  }

  run partialSettlementTest =
    init.then(submit("Reserve", 1, 8)).expect(reserved == 8)
      .then(submit("Reserve", 1, 8)).expect(outcome == "Replay" and reserved == 8)
      .then(submit("Reserve", 1, 6)).expect(outcome == "Conflict" and reserved == 8)
      .then(submit("Capture", 2, 4)).expect(captured == 4 and reserved == 4)
      .then(submit("Release", 3, 6)).expect(outcome == "Insufficient" and reserved == 4)
      .then(submit("Release", 3, 4)).expect(outcome == "Applied" and reserved == 0)
      .then(submit("Capture", 2, 4)).expect(outcome == "Replay" and captured == 4)
}
