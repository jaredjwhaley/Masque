using Masque.Core.Fakes;

namespace Masque.Core.Tests.Fakes;

/// <summary>A fake rule that offers set candidates in order, so tests can force collisions and retries.</summary>
internal sealed class ScriptedFakeRule(SensitiveDataType category, params string[] candidates) : IFakeRule
{
    public SensitiveDataType Category { get; } = category;

    public FakeRuleKind Kind { get; init; } = FakeRuleKind.Stored;

    public string Normalize(string rawValue) => rawValue.Trim();

    public string CreateFake(string rawValue, IRandomSource random, int attempt) =>
        candidates[Math.Min(attempt, candidates.Length - 1)];

    public string Reshape(string storedFake, string rawValue) => storedFake;
}
