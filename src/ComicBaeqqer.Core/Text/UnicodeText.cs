namespace ComicBaeqqer.Core.Text;

/// <summary>
/// Unicode normalisation helpers (module core-metadata). All functions are pure, culture-invariant and thread-safe.
/// </summary>
public static class UnicodeText
{
    /// <summary>
    /// Full Unicode case folding (CaseFolding.txt status C + F) per code point – Python <c>str.casefold()</c>.
    /// NOT <c>ToLowerInvariant</c>: "ß"->"ss", "ẞ"->"ss", "ς"->"σ", "ﬁ" stays (needs NFKD first), Cherokee small letters fold to capitals.
    /// Implementation advice: generated static FrozenDictionary from CaseFolding.txt (spec 01 §4.4, spec 02 §1.7). Vectors: utils-casefold.json.
    /// </summary>
    public static string CaseFold(string value) =>
        throw new NotImplementedException("core-metadata: see docs/spec/02-utils-issuestring-publishers.md §1.7");

    /// <summary>
    /// <c>CaseFold(value.Normalize(FormKD))</c> – Python <c>norm_fold</c>. De-dup key of credits and list merges
    /// ("Straße"=="STRASSE", "ﬁre"=="fire", composed/decomposed "Café" equal, "Søren"!="Soren").
    /// </summary>
    public static string NormFold(string value) =>
        throw new NotImplementedException("core-metadata: see docs/spec/01-metadata-and-tags.md §4.4");

    /// <summary>
    /// One normalisation for search queries and comparisons (KI-REQ-09, #318): NFKD, remove Mn marks, case fold,
    /// transliterate Latin special letters/ligatures without decomposition (æ->ae, ø->o, ł->l, đ->d, œ->oe, ß->ss),
    /// normalise punctuation/whitespace to single spaces, trim.
    /// </summary>
    public static string NormalizeForSearch(string value) =>
        throw new NotImplementedException("core-metadata: see docs/spec/10-known-github-issues.md #318, KI-REQ-09");

    /// <summary>
    /// Removes characters that are not allowed in XML 1.0 (control chars except TAB/LF/CR, lone surrogates, U+FFFE/U+FFFF)
    /// – used before writing ComicInfo (B-26).
    /// </summary>
    public static string RemoveInvalidXmlChars(string value) =>
        throw new NotImplementedException("core-metadata: see docs/spec/01-metadata-and-tags.md §6.10, B-26");

    /// <summary>
    /// Python <c>str.title()</c> with the port fix that a letter following an apostrophe which itself follows a letter is
    /// lower-cased ("inker's" -> "Inker's", "co-writer" -> "Co-Writer", "3d artist" -> "3D Artist"). Spec 05 §7.14, T24.
    /// Vectors: talker-cv-role-titlecase.json (<c>expected_roles_port</c>).
    /// </summary>
    public static string PyTitle(string value) =>
        throw new NotImplementedException("core-metadata: see docs/spec/05-talkers-cache-images.md §7.14, T24");
}
