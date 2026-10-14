using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Metadata;
using ComicBaeqqer.Core.Templates;

namespace ComicBaeqqer.Core.Renaming;

/// <summary>
/// The rename template formatter (Python <c>MetadataFormatter</c>) = <see cref="TemplateEngine"/> in FileName mode over
/// <see cref="TemplateEngine.BuildMetadataFields"/> (spec 07 §1.5–§1.7, §1.10): case-insensitive fields,
/// conversions !u !l !c !S !t !j !R !C !0..!9, if-null/if-not-null replacements, unknown fields kept literally, smart
/// cleanup, replacement tables, Python format-spec subset. PURE: builds the field dictionary from a COPY of the metadata
/// (R-1/SRC-05); invalid dates become empty (R-2); path separators only split literal text (R-10).
/// Vectors: cli-rename-templates.json, cli-rename-extra.json, cli-formatter-helpers.json. Module core-templates-renamer.
/// </summary>
public interface IMetadataTemplateFormatter
{
    /// <summary>Renders <paramref name="template"/>.</summary>
    /// <exception cref="TemplateException">Syntax error, positional field, bad conversion/format spec.</exception>
    TemplateRenderResult Render(string template, GenericMetadata metadata, FileRenamerOptions options);

    /// <summary>Validates a template without metadata (settings page live validation); returns error messages (empty = valid).</summary>
    IReadOnlyList<string> Validate(string template);
}

/// <summary>Computed new name of one file.</summary>
/// <param name="RelativePath">New relative path incl. extension (directories only with Move/MoveOnly), '/' separated.</param>
/// <param name="Warnings">Template warnings.</param>
public sealed record RenameNameResult(string RelativePath, IReadOnlyList<string> Warnings);

/// <summary>Resolved rename target of one file (preview row).</summary>
/// <param name="SourcePath">Current absolute path.</param>
/// <param name="TargetPath">New absolute path (null on error).</param>
/// <param name="Unchanged">Ordinal-equal to the source ("Filename is already good").</param>
/// <param name="CaseOnly">Only the casing differs (two-step rename, SRC-07).</param>
/// <param name="Conflict">Target exists (the rename will use " (n)").</param>
/// <param name="Error">Why this row cannot be renamed ("Destination outside allowed folders", template error, too long, ...). Rows with errors are excluded (GD-32).</param>
/// <param name="Warnings">Template warnings.</param>
public sealed record RenameTarget(string SourcePath, string? TargetPath, bool Unchanged, bool CaseOnly, bool Conflict, string? Error, IReadOnlyList<string> Warnings);

/// <summary>
/// File renamer (Python <c>FileRenamer.determine_name</c> + <c>get_rename_dir</c>, spec 07 §1.4, §1.8, §1.9, §1.12).
/// Fixes: R-3 (empty/relative rename dir relative to the archive folder), R-4 (no '.'/'..' components, containment in the
/// target dir and the configured roots), R-8 (length budget: UTF-8 bytes of stem+ext ≤ 255 on Linux, UTF-16 units on Windows,
/// truncated on a grapheme boundary). Module core-templates-renamer.
/// </summary>
public interface IFileRenamer
{
    /// <summary>Computes the new relative name of one comic (no file system access).</summary>
    /// <param name="metadata">Metadata (not mutated).</param>
    /// <param name="originalFileName">Current file name incl. extension (used by MoveOnly).</param>
    /// <param name="extension">Extension to append incl. dot (archive's natural extension with auto_extension, else the current one).</param>
    /// <param name="options">Options.</param>
    /// <exception cref="TemplateException">Template invalid.</exception>
    RenameNameResult DetermineName(GenericMetadata metadata, string originalFileName, string extension, FileRenamerOptions options);

    /// <summary>
    /// Resolves the absolute target for a source file: target dir = source folder, or <paramref name="renameDirectory"/>
    /// (relative values resolved against the source folder) when moving; joins <paramref name="name"/>; checks policy
    /// (Create), containment, length; detects unchanged/case-only/conflict. Never throws (errors in <see cref="RenameTarget.Error"/>).
    /// </summary>
    RenameTarget ResolveTarget(string sourcePath, RenameNameResult name, string? renameDirectory, bool move);
}

/// <summary>Default <see cref="IMetadataTemplateFormatter"/> (module core-templates-renamer).</summary>
public sealed class MetadataTemplateFormatter : IMetadataTemplateFormatter
{
    /// <inheritdoc />
    public TemplateRenderResult Render(string template, GenericMetadata metadata, FileRenamerOptions options) =>
        throw new NotImplementedException("core-templates-renamer: see docs/spec/07-renamer-cbl-cli-settings.md §1.5-§1.7, §1.10, R-1, R-2, R-5..R-7, R-10");

    /// <inheritdoc />
    public IReadOnlyList<string> Validate(string template) =>
        throw new NotImplementedException("core-templates-renamer: see docs/spec/07-renamer-cbl-cli-settings.md §1.5, §1.12");
}

/// <summary>Default <see cref="IFileRenamer"/> (module core-templates-renamer).</summary>
public sealed class FileRenamer : IFileRenamer
{
    /// <summary>Creates the renamer.</summary>
    public FileRenamer(IMetadataTemplateFormatter formatter, IFileAccessPolicy policy)
    {
        Formatter = formatter;
        Policy = policy;
    }

    /// <summary>Template engine.</summary>
    public IMetadataTemplateFormatter Formatter { get; }

    /// <summary>File access policy.</summary>
    public IFileAccessPolicy Policy { get; }

    /// <inheritdoc />
    public RenameNameResult DetermineName(GenericMetadata metadata, string originalFileName, string extension, FileRenamerOptions options) =>
        throw new NotImplementedException("core-templates-renamer: see docs/spec/07-renamer-cbl-cli-settings.md §1.9, R-8, R-9");

    /// <inheritdoc />
    public RenameTarget ResolveTarget(string sourcePath, RenameNameResult name, string? renameDirectory, bool move) =>
        throw new NotImplementedException("core-templates-renamer: see docs/spec/07-renamer-cbl-cli-settings.md §1.4, §1.12, R-3, R-4, SRC-07; docs/spec/09-gui-dialogs.md §10.6");
}

/// <summary>
/// File name sanitiser replacing <c>pathvalidate.sanitize_filename</c> (spec 07 §1.9): removes invalid characters per
/// platform, reserved device names get "_" (CON -> CON_), trailing spaces/periods stripped on Windows, "." / ".." kept
/// (but rejected later by ResolveTarget). Module core-templates-renamer.
/// </summary>
public static class FileNameSanitizer
{
    /// <summary>Sanitises one path component (without length truncation; the renamer applies the budget).</summary>
    public static string Sanitize(string component, RenamePlatform platform) =>
        throw new NotImplementedException("core-templates-renamer: see docs/spec/07-renamer-cbl-cli-settings.md §1.9 (pathvalidate rules)");

    /// <summary>True for Windows and Universal (and Auto on a Windows server).</summary>
    public static bool IsStrict(RenamePlatform platform) =>
        platform is RenamePlatform.Windows or RenamePlatform.Universal || (platform == RenamePlatform.Auto && OperatingSystem.IsWindows());
}
