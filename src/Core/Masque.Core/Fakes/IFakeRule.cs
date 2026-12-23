namespace Masque.Core.Fakes;

/// <summary>How the <see cref="FakeMaker"/> keeps a rule's fakes consistent from run to run.</summary>
public enum FakeRuleKind
{
    /// <summary>
    /// The fake itself is stored in the fakes vault, and no two real values share one. For values a test system may
    /// join on or count (SSN, email, identifiers), so two people never merge into one.
    /// </summary>
    Stored,

    /// <summary>
    /// A random seed is stored per real value and the fake is computed from it, so many real values may share a fake
    /// (two people named Pat, two people in one city). For values that aren't keys.
    /// </summary>
    Seeded,

    /// <summary>
    /// The fake is computed from the real value alone, with no randomness and no vault: Safe Harbor's grouping of ages
    /// 90 and over. Only for values the privacy standards let stay once grouped.
    /// </summary>
    Computed,
}

/// <summary>
/// Makes realistic fakes for one <see cref="SensitiveDataType"/>, for a fake copy of a data file. A fake must pass the
/// format checks a downstream system runs on the real value, and must never be a value that could belong to a real
/// person.
/// </summary>
public interface IFakeRule
{
    /// <summary>The type this rule handles. A <see cref="FakeMaker"/> holds at most one rule per type.</summary>
    SensitiveDataType Category { get; }

    /// <summary>How the maker keeps this rule's fakes consistent.</summary>
    FakeRuleKind Kind { get; }

    /// <summary>
    /// Puts a real value in canonical form, so spellings of one value ("123-45-6789", "123456789") share one fake.
    /// The result is the fakes vault's key; the vault stores only its keyed hash and its ciphertext.
    /// </summary>
    /// <param name="rawValue">The value as it appears in the file. Never null or blank.</param>
    /// <returns>The canonical value.</returns>
    string Normalize(string rawValue);

    /// <summary>Creates a candidate fake. The maker rejects candidates that are the real value, a token or taken.</summary>
    /// <param name="rawValue">The value as it appears in the file.</param>
    /// <param name="random">
    /// For a <see cref="FakeRuleKind.Stored"/> rule, a strong random source. For a <see cref="FakeRuleKind.Seeded"/>
    /// rule, a source seeded from the value's stored seed, so the same draws come out every run.
    /// </param>
    /// <param name="attempt">Zero-based retry count, so a rule can widen its space after repeated collisions.</param>
    /// <returns>
    /// The candidate. A stored rule returns it in a canonical layout that <see cref="Reshape"/> adapts to each spelling;
    /// the other kinds return it already in the real value's layout.
    /// </returns>
    string CreateFake(string rawValue, IRandomSource random, int attempt);

    /// <summary>
    /// Lays a stored fake out like one spelling of the real value: dashes where it has dashes, capitals where it has
    /// capitals. Called for <see cref="FakeRuleKind.Stored"/> rules, and for a finished fake stored before its rule
    /// became <see cref="FakeRuleKind.Seeded"/>.
    /// </summary>
    /// <param name="storedFake">The fake as stored, in the rule's canonical layout.</param>
    /// <param name="rawValue">The spelling being replaced.</param>
    /// <returns>The fake in that spelling's layout.</returns>
    string Reshape(string storedFake, string rawValue);
}

/// <summary>
/// Splits a value made of parts (a whole address) so each part can be faked by its own rule and the value put back
/// together with its own punctuation. A value that can't be split is faked whole by the type's <see cref="IFakeRule"/>.
/// </summary>
public interface IFakeSplitter
{
    /// <summary>The composite type this splitter handles.</summary>
    SensitiveDataType Category { get; }

    /// <summary>Splits a value into its parts and the text between them.</summary>
    /// <param name="rawValue">The whole value.</param>
    /// <returns>The parts in order, or <see langword="null"/> when the value doesn't have the expected layout.</returns>
    IReadOnlyList<FakePart>? Split(string rawValue);
}

/// <summary>One piece of a split value.</summary>
/// <param name="Category">The part's type, or <see langword="null"/> for text kept as it is (commas, a state).</param>
/// <param name="Text">The piece's text.</param>
public sealed record FakePart(SensitiveDataType? Category, string Text);
