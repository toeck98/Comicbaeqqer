using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Text;

namespace ComicBaeqqer.Web.Components.Editor;

/// <summary>
/// Operations of the credit table (docs/spec/08-gui-main-window.md §1.11, §7). They work on object references, never on row
/// indices (GM-05), keep at most one primary credit per role and detect duplicates (person + role, normalised and case
/// folded, same rule as GenericMetadata.AddCredit) so that "Duplikat" is never offered (GM-39, GH #836).
/// </summary>
public static class CreditList
{
    /// <summary>The credit with the same person and role as <paramref name="candidate"/> (ignoring <paramref name="except"/>), or null.</summary>
    public static Credit? FindDuplicate(IEnumerable<Credit> credits, Credit candidate, Credit? except = null)
    {
        ArgumentNullException.ThrowIfNull(credits);
        ArgumentNullException.ThrowIfNull(candidate);
        var person = UnicodeText.NormFold(candidate.Person.Trim());
        var role = UnicodeText.NormFold(candidate.Role.Trim());
        return credits.FirstOrDefault(c => !ReferenceEquals(c, except) && UnicodeText.NormFold(c.Person.Trim()) == person && UnicodeText.NormFold(c.Role.Trim()) == role);
    }

    /// <summary>Appends <paramref name="credit"/>; a duplicate is NOT added (returns the existing credit instead, null when added).</summary>
    public static Credit? Add(List<Credit> credits, Credit credit)
    {
        var dupe = FindDuplicate(credits, credit);
        if (dupe is not null)
        {
            return dupe;
        }

        credits.Add(credit);
        EnforceSinglePrimary(credits, credit);
        return null;
    }

    /// <summary>
    /// Replaces the values of <paramref name="target"/> with those of <paramref name="edited"/>. When the result would equal another
    /// credit, the caller decides: <paramref name="mergeIntoDuplicate"/> = true merges (target is removed, the duplicate takes the
    /// new values, GM-05 safe because only references are used); false returns the duplicate untouched.
    /// </summary>
    /// <returns>The duplicate when one exists (and nothing was changed unless merged), else null.</returns>
    public static Credit? Replace(List<Credit> credits, Credit target, Credit edited, bool mergeIntoDuplicate)
    {
        var dupe = FindDuplicate(credits, edited, target);
        if (dupe is null)
        {
            Copy(edited, target);
            EnforceSinglePrimary(credits, target);
            return null;
        }

        if (mergeIntoDuplicate)
        {
            dupe.Primary |= edited.Primary;
            if (edited.Language.Length > 0)
            {
                dupe.Language = edited.Language;
            }

            credits.Remove(target);
            EnforceSinglePrimary(credits, dupe);
        }

        return dupe;
    }

    /// <summary>Merges <paramref name="credit"/> into the existing duplicate (flag and language of the new one win).</summary>
    public static void MergeInto(List<Credit> credits, Credit duplicate, Credit credit)
    {
        duplicate.Primary |= credit.Primary;
        if (credit.Language.Length > 0)
        {
            duplicate.Language = credit.Language;
        }

        EnforceSinglePrimary(credits, duplicate);
    }

    /// <summary>When <paramref name="credit"/> is primary, clears the flag of every other credit with the same role (case-insensitive).</summary>
    public static void EnforceSinglePrimary(IEnumerable<Credit> credits, Credit credit)
    {
        if (!credit.Primary)
        {
            return;
        }

        var role = UnicodeText.CaseFold(credit.Role.Trim());
        foreach (var other in credits)
        {
            if (!ReferenceEquals(other, credit) && other.Primary && UnicodeText.CaseFold(other.Role.Trim()) == role)
            {
                other.Primary = false;
            }
        }
    }

    private static void Copy(Credit from, Credit to)
    {
        to.Person = from.Person;
        to.Role = from.Role;
        to.Primary = from.Primary;
        to.Language = from.Language;
    }
}
