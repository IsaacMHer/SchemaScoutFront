namespace SchemaScout.Domain.Orchestration.Tests.Support;

/// <summary>
/// En memoria: guarda la MISMA referencia que se le pasó (AnalysisJob es una entidad mutable), así
/// que un test puede seguir observando <c>job</c> después de que el orquestador lo mute, igual que
/// haría un repositorio real que rehidrata el mismo estado lógico.
/// </summary>
internal sealed class FakeAnalysisJobRepository : IAnalysisJobRepository
{
    private readonly Dictionary<Guid, AnalysisJob> _jobs = [];

    public List<(AnalysisJobStatus Status, AnalysisJobPhase? Phase, double Percent)> SavedSnapshots { get; } = [];

    public Task SaveAsync(AnalysisJob job, CancellationToken cancellationToken = default)
    {
        _jobs[job.Id] = job;
        SavedSnapshots.Add((job.Status, job.Phase, job.ProgressPercent));
        return Task.CompletedTask;
    }

    public Task<AnalysisJob?> GetAsync(Guid jobId, CancellationToken cancellationToken = default) =>
        Task.FromResult(_jobs.GetValueOrDefault(jobId));

    public Task<IReadOnlyList<AnalysisJob>> ListInterruptedAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<AnalysisJob>>(_jobs.Values.Where(j => j.Status == AnalysisJobStatus.Running).ToList());

    public void Seed(AnalysisJob job) => _jobs[job.Id] = job;
}
