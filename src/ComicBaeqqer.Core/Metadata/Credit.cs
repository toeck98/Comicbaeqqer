namespace ComicBaeqqer.Core.Metadata;

/// <summary>
/// A creator credit (docs/spec/01-metadata-and-tags.md §2.2). Mutable class with full value equality
/// (all four fields, ordinal/case-sensitive). The de-duplication key used by <see cref="GenericMetadata.AddCredit(Credit)"/>
/// is (NormFold(Person), NormFold(Role)); <see cref="Language"/> and <see cref="Primary"/> are not part of it.
/// </summary>
public sealed class Credit : IEquatable<Credit>
{
    /// <summary>Creates an empty credit.</summary>
    public Credit()
    {
    }

    /// <summary>Creates a credit.</summary>
    public Credit(string person, string role, bool primary = false, string language = "")
    {
        Person = person ?? "";
        Role = role ?? "";
        Primary = primary;
        Language = language ?? "";
    }

    /// <summary>Display name of the person. Empty persons are dropped by AddCredit.</summary>
    public string Person { get; set; } = "";

    /// <summary>Free-text role (not normalised), e.g. "Writer", "penciller", "Cover", "Translator". See <see cref="CreditRoles"/>.</summary>
    public string Role { get; set; } = "";

    /// <summary>Primary creator for this role. At most one primary per role in the editor (spec 08 §1.11).</summary>
    public bool Primary { get; set; }

    /// <summary>ISO 639 language code (should be alpha-2), "" when unknown.</summary>
    public string Language { get; set; } = "";

    /// <summary>Deep copy.</summary>
    public Credit Clone() => new(Person, Role, Primary, Language);

    /// <inheritdoc />
    public bool Equals(Credit? other) =>
        other is not null &&
        string.Equals(Person, other.Person, StringComparison.Ordinal) &&
        string.Equals(Role, other.Role, StringComparison.Ordinal) &&
        Primary == other.Primary &&
        string.Equals(Language, other.Language, StringComparison.Ordinal);

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as Credit);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Person, Role, Primary, Language);

    /// <summary>
    /// <c>"{Role}: {Person} [{Language}]"</c> – role part only if Role is non-empty, language part only if non-empty;
    /// <see cref="Primary"/> is NOT included (spec 01 §2.2; this string is the list-merge key, §4.2).
    /// </summary>
    public override string ToString()
    {
        var role = Role.Length > 0 ? Role + ": " : "";
        var lang = Language.Length > 0 ? " [" + Language + "]" : "";
        return role + Person + lang;
    }
}
