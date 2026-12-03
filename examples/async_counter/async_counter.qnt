module async_counter {
  type Event = Init | Begin({ amount: int }) | Finish
  var count: int
  // Zero means idle; a positive amount is in flight but not yet committed.
  var pending: int
  var event: Event

  action init = all {
    count' = 0,
    pending' = 0,
    event' = Init,
  }

  action beginWith(amount) = all {
    pending == 0,
    count' = count,
    pending' = amount,
    event' = Begin({ amount: amount }),
  }

  action begin = {
    nondet amount = Set(2, 4).oneOf()
    beginWith(amount)
  }

  action finish = all {
    pending > 0,
    count' = count + pending,
    pending' = 0,
    event' = Finish,
  }

  action step = any { begin, finish }
  run roundTripTest = init.then(beginWith(2)).then(finish).expect(count == 2)

  // Deliberately false: used to generate a replayable verifier counterexample.
  val noCommit = count == 0
}
