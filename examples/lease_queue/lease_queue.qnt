module lease_queue {
  // A paused worker could resume long after its lease expires. All completion
  // requests carry the fencing token observed when the work started.
  type Event = Init | Claim({ worker: str }) | Expire | Complete({ worker: str, fence: int })
  var phase: str
  var owner: str
  var epoch: int
  var completedBy: str
  var completedFence: int
  var event: Event

  pure val workers = Set("A", "B")
  pure val maxEpoch = 3

  action init = all {
    phase' = "Ready",
    owner' = "",
    epoch' = 0,
    completedBy' = "",
    completedFence' = 0,
    event' = Init,
  }

  action claim(worker) = all {
    phase == "Ready",
    epoch < maxEpoch,
    phase' = "Leased",
    owner' = worker,
    epoch' = epoch + 1,
    completedBy' = completedBy,
    completedFence' = completedFence,
    event' = Claim({ worker: worker }),
  }

  action expire = all {
    phase == "Leased",
    phase' = "Ready",
    owner' = "",
    epoch' = epoch,
    completedBy' = completedBy,
    completedFence' = completedFence,
    event' = Expire,
  }

  // Rejected or duplicate completions are observable attempts, not transitions
  // in the job state. Completion never reopens a job.
  action complete(worker, fence) = {
    val accepted = phase == "Leased" and worker == owner and fence == epoch
    all {
      phase' = if (accepted) "Done" else phase,
      owner' = owner,
      epoch' = epoch,
      completedBy' = if (accepted) worker else completedBy,
      completedFence' = if (accepted) fence else completedFence,
      event' = Complete({ worker: worker, fence: fence }),
    }
  }

  action tryClaim = {
    nondet worker = workers.oneOf()
    claim(worker)
  }

  action tryComplete = {
    nondet worker = workers.oneOf()
    nondet fence = 1.to(maxEpoch).oneOf()
    complete(worker, fence)
  }

  action step = any { tryClaim, expire, tryComplete }

  val fencingSafety = and {
    epoch >= 0 and epoch <= maxEpoch,
    if (phase == "Ready") owner == "" else workers.contains(owner),
    if (phase == "Done")
      completedBy == owner and completedFence == epoch and epoch > 0
    else
      completedBy == "" and completedFence == 0,
  }

  run staleWorkerTest =
    init.then(claim("A"))
      .then(expire).then(claim("B"))
      .then(complete("A", 1)).expect(phase == "Leased")
      .then(expire).then(claim("A"))
      .then(complete("A", 1)).expect(phase == "Leased")
      .then(complete("A", 3)).expect(phase == "Done")
      .then(complete("B", 2)).expect(completedBy == "A" and completedFence == 3)
}
