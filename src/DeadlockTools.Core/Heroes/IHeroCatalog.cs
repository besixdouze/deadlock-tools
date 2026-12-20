namespace DeadlockTools.Core.Heroes;

public interface IHeroCatalog
{
    /// <summary>Every hero record, released or not. Callers filter with <see cref="HeroSummary.IsReleased"/>.</summary>
    Task<IReadOnlyList<HeroSummary>> ListAsync(CancellationToken ct);

    Task<HeroDetail> LoadAsync(string heroId, CancellationToken ct);
}
