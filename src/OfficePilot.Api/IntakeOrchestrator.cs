namespace OfficePilot;

public sealed class IntakeOrchestrator(
    IntakeStore store,
    WorkflowExecutor executor,
    ILogger<IntakeOrchestrator> logger)
{
    private readonly HashSet<Guid> _running = [];
    private readonly object _gate = new();

    public bool Start(Guid intakeId)
    {
        lock (_gate)
        {
            if (!_running.Add(intakeId))
            {
                _ = QueueRestartAsync(intakeId);
                return false;
            }
        }
        _ = Task.Run(() => ProcessAsync(intakeId, CancellationToken.None));
        return true;
    }

    public async Task WaitForIdleAsync(TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            lock (_gate)
            {
                if (_running.Count == 0) return;
            }
            await Task.Delay(10);
        }
        throw new TimeoutException("NoonArch Office Hub workflows did not become idle before the timeout.");
    }

    private async Task QueueRestartAsync(Guid intakeId)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            await Task.Delay(10);
            lock (_gate)
            {
                if (_running.Contains(intakeId)) continue;
            }
            Start(intakeId);
            return;
        }
    }

    public bool Approve(Guid intakeId, Guid itemId, string actor)
    {
        var approved = false;
        var found = store.Mutate(intakeId, intake =>
        {
            var item = intake.Workflow.FirstOrDefault(candidate => candidate.Id == itemId);
            if (item?.Status != WorkItemStatus.AwaitingApproval) return;
            item.Status = WorkItemStatus.Pending;
            item.ApprovedAt = DateTimeOffset.UtcNow;
            item.ApprovedBy = actor;
            item.Detail = "Manual policy approved; execution queued";
            intake.Status = IntakeStatus.Processing;
            approved = true;
        });
        if (!found || !approved) return false;
        store.AddAudit(actor, "workflow.approved", intakeId, itemId.ToString(), "Manual action approved", "Approved");
        Start(intakeId);
        return true;
    }

    public bool Reject(Guid intakeId, Guid itemId, string actor, string? reason)
    {
        var rejected = false;
        var found = store.Mutate(intakeId, intake =>
        {
            var item = intake.Workflow.FirstOrDefault(candidate => candidate.Id == itemId);
            if (item?.Status != WorkItemStatus.AwaitingApproval) return;
            item.Status = WorkItemStatus.Rejected;
            item.CompletedAt = DateTimeOffset.UtcNow;
            item.Result = "Rejected";
            item.Detail = string.IsNullOrWhiteSpace(reason) ? "Rejected by administrator" : reason.Trim();
            intake.Status = IntakeStatus.Processing;
            rejected = true;
        });
        if (!found || !rejected) return false;
        store.AddAudit(actor, "workflow.rejected", intakeId, itemId.ToString(), reason ?? "Manual action rejected", "Rejected");
        Start(intakeId);
        return true;
    }

    public bool Retry(Guid intakeId, Guid itemId, string actor)
    {
        var retried = false;
        var found = store.Mutate(intakeId, intake =>
        {
            var item = intake.Workflow.FirstOrDefault(candidate => candidate.Id == itemId);
            if (item?.Status != WorkItemStatus.Failed) return;
            item.Status = WorkItemStatus.Pending;
            item.Result = null;
            item.Detail = "Retry queued";
            item.CompletedAt = null;
            ReopenDependencySkipped(intake, intake.Workflow.Where(candidate => candidate.Status == WorkItemStatus.Completed).Select(candidate => candidate.Action).Append(item.Action));
            intake.Status = IntakeStatus.Processing;
            intake.Failure = null;
            retried = true;
        });
        if (!found || !retried) return false;
        store.AddAudit(actor, "workflow.retry", intakeId, itemId.ToString(), "Failed action queued for retry", "Queued");
        Start(intakeId);
        return true;
    }

    public bool RecoverSkippedDependencies(Guid intakeId)
    {
        var recovered = false;
        store.Mutate(intakeId, intake =>
        {
            var completed = intake.Workflow.Where(item => item.Status == WorkItemStatus.Completed).Select(item => item.Action).ToHashSet(StringComparer.OrdinalIgnoreCase);
            recovered = ReopenDependencySkipped(intake, completed) > 0;
            if (recovered) { intake.Status = IntakeStatus.Processing; intake.CompletedAt = null; intake.Failure = null; }
        });
        return recovered;
    }

    private static int ReopenDependencySkipped(ProjectIntake intake, IEnumerable<string> recoveredActions)
    {
        var available = recoveredActions.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var count = 0;
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var dependent in intake.Workflow.Where(candidate =>
                candidate.Status == WorkItemStatus.Skipped &&
                string.Equals(candidate.Result, "Dependency did not complete", StringComparison.OrdinalIgnoreCase) &&
                candidate.DependsOn.All(available.Contains)))
            {
                dependent.Status = WorkItemStatus.Pending;
                dependent.Result = null;
                dependent.Detail = "Dependency recovered; action reopened";
                dependent.CompletedAt = null;
                available.Add(dependent.Action);
                count++;
                changed = true;
            }
        }
        return count;
    }

    public bool Pause(Guid intakeId, string actor)
    {
        var paused = false;
        var found = store.Mutate(intakeId, intake =>
        {
            if (intake.Status is not (IntakeStatus.Processing or IntakeStatus.AwaitingApproval)) return;
            intake.Status = IntakeStatus.Paused;
            intake.Failure = null;
            paused = true;
        });
        if (!found || !paused) return false;
        store.AddAudit(actor, "intake.paused", intakeId, intakeId.ToString(), "Remaining actions paused; an action already running may finish", "Paused");
        return true;
    }

    public bool Resume(Guid intakeId, string actor)
    {
        var resumed = false;
        var found = store.Mutate(intakeId, intake =>
        {
            if (intake.Status != IntakeStatus.Paused) return;
            intake.Status = IntakeStatus.Processing;
            intake.Failure = null;
            resumed = true;
        });
        if (!found || !resumed) return false;
        store.AddAudit(actor, "intake.resumed", intakeId, intakeId.ToString(), "Paused workflow continued", "Processing");
        Start(intakeId);
        return true;
    }

    public bool Stop(Guid intakeId, string actor, string? reason)
    {
        var stopped = false;
        var found = store.Mutate(intakeId, intake =>
        {
            if (intake.Status is IntakeStatus.Completed or IntakeStatus.Stopped) return;
            foreach (var item in intake.Workflow.Where(item => item.Status is WorkItemStatus.Pending or WorkItemStatus.AwaitingApproval))
            {
                item.Status = WorkItemStatus.Skipped;
                item.CompletedAt = DateTimeOffset.UtcNow;
                item.Result = "Stopped by administrator";
                item.Detail = string.IsNullOrWhiteSpace(reason) ? "Remaining workflow stopped by administrator" : reason.Trim();
            }
            intake.Status = IntakeStatus.Stopped;
            intake.CompletedAt = DateTimeOffset.UtcNow;
            intake.Failure = null;
            stopped = true;
        });
        if (!found || !stopped) return false;
        store.AddAudit(actor, "intake.stopped", intakeId, intakeId.ToString(), reason ?? "Remaining workflow stopped by administrator", "Stopped");
        return true;
    }

    public async Task ProcessAsync(Guid intakeId, CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var current = store.Get(intakeId);
                if (current is null || current.MissingFields.Count > 0 || current.Status is IntakeStatus.Paused or IntakeStatus.Stopped) return;

                NormalizeWaitingStates(intakeId, current);
                current = store.Get(intakeId)!;
                var runnable = current.Workflow
                    .Where(item => item.Status == WorkItemStatus.Pending)
                    .Where(item => DependenciesCompleted(current, item))
                    .Where(item => item.Mode == AutomationMode.Automatic || item.ApprovedAt is not null)
                    .OrderBy(item => item.Order)
                    .FirstOrDefault();

                if (runnable is null)
                {
                    FinalizeIntake(intakeId, current);
                    return;
                }

                var started = store.Mutate(intakeId, intake =>
                {
                    var item = intake.Workflow.First(candidate => candidate.Id == runnable.Id);
                    if (item.Status != WorkItemStatus.Pending) return;
                    item.Status = WorkItemStatus.Running;
                    item.StartedAt = DateTimeOffset.UtcNow;
                    item.CompletedAt = null;
                    item.Attempts++;
                    intake.Status = IntakeStatus.Processing;
                });
                if (!started) return;
                store.AddAudit(runnable.ApprovedBy ?? "Automation policy", "workflow.started", intakeId, runnable.Action, $"Mode={runnable.Mode}; Attempt={runnable.Attempts + 1}", "Running");

                try
                {
                    var fresh = store.Get(intakeId)!;
                    var freshItem = fresh.Workflow.First(item => item.Id == runnable.Id);
                    var result = await executor.ExecuteAsync(fresh, freshItem, cancellationToken);
                    store.Mutate(intakeId, intake =>
                    {
                        var item = intake.Workflow.First(candidate => candidate.Id == runnable.Id);
                        item.Status = WorkItemStatus.Completed;
                        item.CompletedAt = DateTimeOffset.UtcNow;
                        item.Result = result.Summary;
                        item.Detail = result.Detail;
                        item.Artifacts = [.. result.Artifacts];
                        if (result.ExternalReferences is not null)
                            foreach (var pair in result.ExternalReferences)
                            {
                                intake.ExternalReferences[pair.Key] = pair.Value;
                                if (pair.Key.Equals("contract.number", StringComparison.OrdinalIgnoreCase) &&
                                    !string.IsNullOrWhiteSpace(pair.Value))
                                    intake.ProjectCode = pair.Value;
                            }
                    });
                    store.AddAudit("Execution engine", "workflow.completed", intakeId, runnable.Action, result.Detail, "Succeeded");
                }
                catch (Exception exception)
                {
                    logger.LogError(exception, "Workflow action {Action} failed for intake {IntakeId}", runnable.Action, intakeId);
                    store.Mutate(intakeId, intake =>
                    {
                        var item = intake.Workflow.First(candidate => candidate.Id == runnable.Id);
                        item.Status = WorkItemStatus.Failed;
                        item.CompletedAt = DateTimeOffset.UtcNow;
                        item.Result = "Action failed";
                        item.Detail = exception.Message;
                    });
                    store.AddAudit("Execution engine", "workflow.failed", intakeId, runnable.Action, exception.Message, "Failed");
                    try
                    {
                        var failedSnapshot = store.Get(intakeId);
                        if (failedSnapshot is not null)
                            await executor.NotifyFailureAsync(failedSnapshot, runnable.Title, exception.Message, cancellationToken);
                    }
                    catch (Exception notificationError)
                    {
                        logger.LogWarning(notificationError, "Administrator failure notification could not be delivered for intake {IntakeId}", intakeId);
                    }
                }
            }
        }
        finally
        {
            lock (_gate) _running.Remove(intakeId);
        }
    }

    private void NormalizeWaitingStates(Guid intakeId, ProjectIntake snapshot)
    {
        store.Mutate(intakeId, intake =>
        {
            foreach (var item in intake.Workflow.OrderBy(item => item.Order))
            {
                if (item.Status != WorkItemStatus.Pending) continue;
                if (item.Mode == AutomationMode.Disabled)
                {
                    item.Status = WorkItemStatus.Skipped;
                    item.CompletedAt = DateTimeOffset.UtcNow;
                    item.Result = "Disabled by policy";
                    item.Detail = "Administrator policy omitted this action";
                    continue;
                }
                var dependencies = item.DependsOn.Select(action => intake.Workflow.First(candidate => candidate.Action == action)).ToArray();
                var blocked = dependencies.FirstOrDefault(dependency => dependency.Status is WorkItemStatus.Failed or WorkItemStatus.Rejected or WorkItemStatus.Skipped);
                if (blocked is not null)
                {
                    item.Status = WorkItemStatus.Skipped;
                    item.CompletedAt = DateTimeOffset.UtcNow;
                    item.Result = "Dependency did not complete";
                    item.Detail = $"{blocked.Title} ended as {blocked.Status}";
                    continue;
                }
                if (item.Mode == AutomationMode.Manual && item.ApprovedAt is null && dependencies.All(dependency => dependency.Status == WorkItemStatus.Completed))
                {
                    item.Status = WorkItemStatus.AwaitingApproval;
                    item.Detail = "Administrator approval required by policy";
                }
            }
        });
    }

    private void FinalizeIntake(Guid intakeId, ProjectIntake snapshot)
    {
        store.Mutate(intakeId, intake =>
        {
            if (intake.Status is IntakeStatus.Paused or IntakeStatus.Stopped) return;
            if (intake.Workflow.Any(item => item.Status == WorkItemStatus.AwaitingApproval))
            {
                intake.Status = IntakeStatus.AwaitingApproval;
                intake.Failure = null;
                return;
            }
            if (intake.Workflow.Any(item => item.Status == WorkItemStatus.Failed))
            {
                intake.Status = IntakeStatus.Failed;
                intake.Failure = string.Join("; ", intake.Workflow.Where(item => item.Status == WorkItemStatus.Failed).Select(item => $"{item.Title}: {item.Detail}"));
                return;
            }
            if (intake.Workflow.Any(item => item.Status is WorkItemStatus.Pending or WorkItemStatus.Running))
            {
                intake.Status = IntakeStatus.Processing;
                return;
            }
            intake.Status = IntakeStatus.Completed;
            intake.CompletedAt = DateTimeOffset.UtcNow;
            intake.Failure = null;
        });
        var completed = store.Get(intakeId)!;
        if (completed.Status == IntakeStatus.Completed)
            store.AddAudit("Execution engine", "intake.completed", intakeId, completed.IntakeNumber, $"{completed.Workflow.Count(item => item.Status == WorkItemStatus.Completed)} actions completed", "Completed");
    }

    private static bool DependenciesCompleted(ProjectIntake intake, WorkflowItem item) => item.DependsOn.All(action =>
        intake.Workflow.First(candidate => candidate.Action.Equals(action, StringComparison.OrdinalIgnoreCase)).Status == WorkItemStatus.Completed);
}
