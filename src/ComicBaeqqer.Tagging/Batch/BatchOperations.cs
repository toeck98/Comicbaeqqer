using ComicBaeqqer.Core.Archives;
using ComicBaeqqer.Core.FilenameParsing;
using ComicBaeqqer.Core.FileSystem;
using ComicBaeqqer.Core.Renaming;
using ComicBaeqqer.Tagging.Services;

namespace ComicBaeqqer.Tagging.Batch;

/// <summary>Auto-tag batch (spec 09 §5/§7, spec 07 §6.9/§6.12; per file ITaggingService.AutoTagFileAsync). Summary counts all statuses incl. ReadFailed/Skipped (GD-14/15). Module tagging-services.</summary>
public interface IAutoTagOperation : IBatchOperation<AutoTagBatchOptions>
{
}

/// <summary>Convert/export batch (spec 07 §6.11, spec 08 §1.15, plan 01; per file IArchiveConverter). Module tagging-services.</summary>
public interface IConvertOperation : IBatchOperation<ConvertBatchOptions>
{
}

/// <summary>Remove-tags batch (spec 07 §6.7, spec 08 §1.15). Module tagging-services.</summary>
public interface IRemoveTagsOperation : IBatchOperation<RemoveTagsBatchOptions>
{
}

/// <summary>Copy-tags batch (spec 07 §6.8, spec 08 §1.15). Module tagging-services.</summary>
public interface ICopyTagsOperation : IBatchOperation<CopyTagsBatchOptions>
{
}

/// <summary>Parse-filenames batch: merge filename metadata into tags and write. Module tagging-services.</summary>
public interface IParseFilenamesOperation : IBatchOperation<ParseFilenamesBatchOptions>
{
}

/// <summary>Apply-CBL batch: read, CblTransformer.Apply, write. Module tagging-services.</summary>
public interface IApplyCblOperation : IBatchOperation<ApplyCblBatchOptions>
{
}

/// <summary>Apply-matches batch (review queue): ITaggingService.ApplyMatchAsync per path. Module tagging-services.</summary>
public interface IApplyMatchesOperation : IBatchOperation<ApplyMatchesBatchOptions>
{
}
